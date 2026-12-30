using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using DFRobot.AirQuality;

namespace AirQualityApp.Services
{
    public enum MonitorState
    {
        Stopped,
        WarmingUp,
        Running,
        SensorError,
    }

    /// <summary>One accepted sensor sample (atmospheric-environment values, ug/m3; counts per 0.1 L).</summary>
    public sealed record AirSample(DateTime Time, int Pm1, int Pm25, int Pm10, int[] Counts);

    /// <summary>Immutable view of the monitor state for the UI.</summary>
    public sealed class AirSnapshot
    {
        public MonitorState State { get; init; }
        public TimeSpan WarmupLeft { get; init; }
        public string SourceName { get; init; } = "";
        public int SensorVersion { get; init; }

        // Live values: median of the last samples
        public int Pm1 { get; init; }
        public int Pm25 { get; init; }
        public int Pm10 { get; init; }
        public int[] Counts { get; init; } = new int[6];
        public int Trend { get; init; } // -1 falling, 0 steady, 1 rising (PM2.5)

        // Index from averaged data
        public int Aqi { get; init; }
        public int AqiCategory { get; init; }
        public bool AqiFromPm10 { get; init; }
        public bool AqiNowCast { get; init; }
        public int AqiMinutes { get; init; }
        public double Avg1hPm25 { get; init; }

        public int ValidSamples { get; init; }
        public int RejectedFrames { get; init; }
        public int BusErrors { get; init; }
        public TimeSpan RunTime { get; init; }
        public DateTime? LastSample { get; init; }
    }

    /// <summary>
    /// Samples the sensor once a second on a background thread, rejects invalid frames, filters spikes and keeps the
    /// history needed for charts and for the AQI (rolling hour, then EPA NowCast once two full hours exist).
    /// Same rules as the TinyCLR firmware in NF.AirQuality.
    /// </summary>
    public sealed class AirMonitor : IDisposable
    {
        private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1);
        public static readonly TimeSpan Warmup = TimeSpan.FromSeconds(30); // Plantower fan/laser need ~30 s to stabilise
        private static readonly TimeSpan HistoryKept = TimeSpan.FromHours(13);
        private const int MedianWindow = 5;
        private const int FailuresForError = 5;
        private const int MaxPlausibleUgM3 = 6000;
        private const int NowCastHours = 12;
        private const int MinSamplesPerHour = 2700; // 75 % completeness, as required by EPA

        private readonly IAirSource source;
        private readonly object sync = new();
        private readonly LinkedList<AirSample> samples = new(); // accepted samples after warm-up, oldest first
        private readonly Queue<AirSample> recent = new();      // last few samples for the median (also during warm-up)

        private Thread? thread;
        private CancellationTokenSource? cancel;
        private MonitorState state = MonitorState.Stopped;
        private DateTime startTime, warmupEnd;
        private int consecutiveFailures, validSamples, rejectedFrames, busErrors;
        private double emaFast = -1, emaSlow = -1;

        public AirMonitor(IAirSource source)
        {
            this.source = source;
        }

        public bool IsRunning => thread != null;

        public string SourceName => source.Name;

        public void Start()
        {
            if (thread != null)
                return;
            source.Wake();
            lock (sync)
            {
                startTime = DateTime.Now;
                warmupEnd = startTime + Warmup;
                state = MonitorState.WarmingUp;
                consecutiveFailures = 0;
                recent.Clear();
                emaFast = emaSlow = -1;
            }
            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            thread = new Thread(() => Run(token)) { IsBackground = true, Name = "AirMonitor" };
            thread.Start();
        }

        public void Stop()
        {
            if (thread == null)
                return;
            cancel!.Cancel();
            thread.Join(2000);
            thread = null;
            source.Sleep(); // fan and laser off: saves the laser's lifetime while not measuring
            lock (sync)
                state = MonitorState.Stopped;
        }

        public void Dispose() => Stop();

        private void Run(CancellationToken token)
        {
            var frame = new int[AirQualitySensor.FrameValues];
            var next = DateTime.UtcNow;
            while (!token.IsCancellationRequested)
            {
                bool read = source.TryRead(frame);
                lock (sync)
                {
                    if (!read)
                    {
                        busErrors++;
                        Fail();
                    }
                    else if (!IsPlausible(frame))
                    {
                        rejectedFrames++;
                        Fail();
                    }
                    else
                    {
                        Accept(frame, DateTime.Now);
                    }
                }

                next += SampleInterval;
                var wait = next - DateTime.UtcNow;
                if (wait < TimeSpan.FromMilliseconds(10))
                {
                    next = DateTime.UtcNow;
                    wait = TimeSpan.FromMilliseconds(10);
                }
                token.WaitHandle.WaitOne(wait);
            }
        }

        private void Fail()
        {
            if (++consecutiveFailures >= FailuresForError)
                state = MonitorState.SensorError;
        }

        public static bool IsPlausible(int[] f)
        {
            if (f.Any(v => v >= 0xFFFF))
                return false; // bus returned 0xFF bytes
            // The sensor sometimes answers with an all-zero frame while it updates; real air always has 0.3 um particles.
            if (f[AirQualitySensor.Count03] == 0)
                return false;
            int p1 = f[AirQualitySensor.Pm1Atmosphere], p25 = f[AirQualitySensor.Pm25Atmosphere], p10 = f[AirQualitySensor.Pm10Atmosphere];
            if (p1 > p25 || p25 > p10 || p10 > MaxPlausibleUgM3)
                return false; // mass fractions are cumulative: PM1 <= PM2.5 <= PM10
            for (int i = AirQualitySensor.Count03; i < AirQualitySensor.Count100; i++)
                if (f[i] < f[i + 1])
                    return false; // counts are "greater than x um", so they cannot grow with size
            return true;
        }

        private void Accept(int[] f, DateTime now)
        {
            consecutiveFailures = 0;
            validSamples++;

            // Atmospheric-environment values are meant for ambient air; the CF=1 "standard" values are for
            // factory calibration conditions.
            var counts = new int[6];
            Array.Copy(f, AirQualitySensor.Count03, counts, 0, 6);
            var sample = new AirSample(now, f[AirQualitySensor.Pm1Atmosphere], f[AirQualitySensor.Pm25Atmosphere],
                f[AirQualitySensor.Pm10Atmosphere], counts);

            recent.Enqueue(sample);
            while (recent.Count > MedianWindow)
                recent.Dequeue();

            if (now < warmupEnd)
            {
                state = MonitorState.WarmingUp;
                return;
            }
            state = MonitorState.Running;

            if (emaFast < 0)
            {
                emaFast = emaSlow = sample.Pm25;
            }
            else
            {
                emaFast += (sample.Pm25 - emaFast) * 0.1;  // ~10 s
                emaSlow += (sample.Pm25 - emaSlow) * 0.01; // ~100 s
            }

            samples.AddLast(sample);
            while (samples.First != null && now - samples.First.Value.Time > HistoryKept)
                samples.RemoveFirst();
        }

        public AirSnapshot GetSnapshot()
        {
            lock (sync)
            {
                var now = DateTime.Now;
                int Median(Func<AirSample, int> pick)
                {
                    if (recent.Count == 0)
                        return 0;
                    var values = recent.Select(pick).OrderBy(v => v).ToArray();
                    return values[values.Length / 2];
                }

                int trend = 0;
                if (emaSlow >= 0)
                {
                    double diff = emaFast - emaSlow, threshold = Math.Max(2, emaSlow * 0.15);
                    trend = diff > threshold ? 1 : diff < -threshold ? -1 : 0;
                }

                int pm25 = Median(s => s.Pm25), pm10 = Median(s => s.Pm10);
                var aqi = ComputeAqi(now, pm25, pm10);
                var last = recent.Count > 0 ? recent.Last() : null;

                return new AirSnapshot
                {
                    State = state,
                    WarmupLeft = state == MonitorState.WarmingUp && warmupEnd > now ? warmupEnd - now : TimeSpan.Zero,
                    SourceName = source.Name,
                    SensorVersion = source.Version,
                    Pm1 = Median(s => s.Pm1),
                    Pm25 = pm25,
                    Pm10 = pm10,
                    Counts = last?.Counts ?? new int[6],
                    Trend = trend,
                    Aqi = aqi.Aqi,
                    AqiCategory = Services.Aqi.Category(aqi.Aqi),
                    AqiFromPm10 = aqi.FromPm10,
                    AqiNowCast = aqi.NowCast,
                    AqiMinutes = aqi.Minutes,
                    Avg1hPm25 = aqi.Avg1h,
                    ValidSamples = validSamples,
                    RejectedFrames = rejectedFrames,
                    BusErrors = busErrors,
                    RunTime = thread != null ? now - startTime : TimeSpan.Zero,
                    LastSample = last?.Time,
                };
            }
        }

        private (int Aqi, bool FromPm10, bool NowCast, int Minutes, double Avg1h) ComputeAqi(DateTime now, int livePm25, int livePm10)
        {
            var hour = samples.Where(s => now - s.Time <= TimeSpan.FromHours(1)).ToList();
            double c25, c10, avg1h;
            bool nowCast = false;
            int minutes = 0;
            if (hour.Count == 0)
            {
                c25 = avg1h = livePm25; // warming up: indicative index from live values
                c10 = livePm10;
            }
            else
            {
                c25 = avg1h = hour.Average(s => s.Pm25);
                c10 = hour.Average(s => s.Pm10);
                minutes = (int)Math.Ceiling((now - hour[0].Time).TotalMinutes);
                double? n25 = NowCast(now, s => s.Pm25), n10 = NowCast(now, s => s.Pm10);
                if (n25.HasValue && n10.HasValue)
                {
                    nowCast = true;
                    c25 = n25.Value;
                    c10 = n10.Value;
                }
            }

            int a25 = Services.Aqi.FromPm25(c25), a10 = Services.Aqi.FromPm10(c10);
            return (Math.Max(a25, a10), a10 > a25, nowCast, minutes, avg1h);
        }

        /// <summary>EPA NowCast over complete clock hours before the current one, or null with too little data.</summary>
        private double? NowCast(DateTime now, Func<AirSample, int> pick)
        {
            var currentHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);
            var hourly = new double?[NowCastHours];
            foreach (var group in samples.GroupBy(s => new DateTime(s.Time.Year, s.Time.Month, s.Time.Day, s.Time.Hour, 0, 0)))
            {
                int index = (int)Math.Round((currentHour - group.Key).TotalHours) - 1; // 0 = previous full hour
                if (index < 0 || index >= NowCastHours)
                    continue;
                var list = group.ToList();
                if (list.Count >= MinSamplesPerHour)
                    hourly[index] = list.Average(pick);
            }

            if (hourly.Take(3).Count(h => h.HasValue) < 2)
                return null; // two of the three most recent hours are required

            var valid = hourly.Where(h => h.HasValue).Select(h => h!.Value).ToList();
            double max = valid.Max(), min = valid.Min();
            double w = max <= 0 ? 1 : Math.Max(0.5, min / max);
            double num = 0, den = 0, weight = 1;
            foreach (var c in hourly)
            {
                if (c.HasValue)
                {
                    num += weight * c.Value;
                    den += weight;
                }
                weight *= w;
            }
            return num / den;
        }

        /// <summary>Accepted samples from the last <paramref name="window"/>, oldest first.</summary>
        public IReadOnlyList<AirSample> GetHistory(TimeSpan window)
        {
            lock (sync)
            {
                var from = DateTime.Now - window;
                return samples.Where(s => s.Time >= from).ToList();
            }
        }

        /// <summary>Writes every kept sample as CSV and returns the number of rows.</summary>
        public int ExportCsv(string path)
        {
            List<AirSample> copy;
            lock (sync)
                copy = samples.ToList();

            var sb = new StringBuilder("time,pm1_ugm3,pm2_5_ugm3,pm10_ugm3,n0_3,n0_5,n1_0,n2_5,n5_0,n10,aqi_pm2_5_instant\n");
            foreach (var s in copy)
            {
                sb.Append(s.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
                  .Append(s.Pm1).Append(',').Append(s.Pm25).Append(',').Append(s.Pm10);
                foreach (var c in s.Counts)
                    sb.Append(',').Append(c);
                sb.Append(',').Append(Services.Aqi.FromPm25(s.Pm25)).Append('\n');
            }
            File.WriteAllText(path, sb.ToString());
            return copy.Count;
        }
    }
}
