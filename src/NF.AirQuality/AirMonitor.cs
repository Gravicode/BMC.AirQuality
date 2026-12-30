using System;
using System.Threading;

namespace NF.AirQuality
{
    public static class Clock
    {
        public static long NowMs => DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
    }

    public enum MonitorState
    {
        Starting,
        WarmingUp,
        Running,
        SensorError,
    }

    /// <summary>A copy of the monitor state for the UI thread (preallocated, filled by <see cref="AirMonitor.GetSnapshot"/>).</summary>
    public sealed class AirSnapshot
    {
        public MonitorState State;
        public int WarmupLeftMs;
        public int SensorVersion;

        // Live values: median of the last valid samples, ug/m3.
        public int Pm1, Pm25, Pm10;
        public readonly int[] Counts = new int[6]; // particles >= 0.3, 0.5, 1.0, 2.5, 5.0, 10 um per 0.1 L
        public int Trend; // -1 falling, 0 steady, 1 rising (PM2.5)

        // Index computed from averaged data.
        public int Aqi, AqiCategory;
        public bool AqiFromPm10;
        public bool AqiNowCast;
        public int AqiMinutes; // averaging window when not NowCast
        public double AqiPm25, AqiPm10; // the concentrations the index was computed from

        public double Avg1hPm25;
        public int ValidSamples, BusErrors, RejectedFrames;
        public long UptimeMs;
    }

    /// <summary>
    /// Samples the sensor once a second on its own thread, rejects invalid frames, filters spikes and keeps
    /// the averages needed for the AQI (rolling hour, then EPA NowCast once two full hours are available).
    /// </summary>
    public sealed class AirMonitor
    {
        // Tuning
        private const int SampleIntervalMs = 1000;
        private const int WarmupMs = 30_000;          // Plantower fan/laser need ~30 s to give stable readings
        private const int MedianWindow = 5;           // samples (spike filter for the live values)
        private const int FailuresForError = 5;       // consecutive bad reads before reporting a sensor error
        private const int MaxPlausibleUgM3 = 6000;
        public const int HistoryStepMs = 5000;        // chart resolution
        public const int HistoryLength = 120;         // 120 x 5 s = 10 min
        private const int NowCastHours = 12;
        private const int MinSamplesPerHour = 2700;   // 75 % data completeness, as required by EPA

        private readonly AirQualitySensor sensor;
        private readonly object sync = new object();
        private readonly int[] frame = new int[AirQualitySensor.FrameValues];

        private MonitorState state = MonitorState.Starting;
        private long startMs, warmupEndMs;
        private int sensorVersion = -1;
        private int consecutiveFailures;
        private int validSamples, busErrors, rejectedFrames;

        // Median filter rings
        private readonly int[] ring1 = new int[MedianWindow], ring25 = new int[MedianWindow], ring10 = new int[MedianWindow];
        private readonly int[] sortBuffer = new int[MedianWindow];
        private int ringCount, ringIndex;
        private int pm1, pm25, pm10;
        private readonly int[] counts = new int[6];

        // Trend (exponential moving averages of PM2.5)
        private double emaFast = -1, emaSlow = -1;

        // Chart history (PM2.5, 5 s means)
        private readonly short[] history = new short[HistoryLength];
        private int historyCount, historyHead;
        private double bucketSum;
        private int bucketCount;
        private long bucketStartMs;

        // Minute buckets for the rolling hour
        private readonly int[] minuteId = new int[60];
        private readonly double[] minuteSum25 = new double[60], minuteSum10 = new double[60];
        private readonly int[] minuteCount = new int[60];

        // Hour buckets for NowCast
        private readonly int[] hourId = new int[NowCastHours + 1];
        private readonly double[] hourSum25 = new double[NowCastHours + 1], hourSum10 = new double[NowCastHours + 1];
        private readonly int[] hourCount = new int[NowCastHours + 1];
        private readonly double[] hourly = new double[NowCastHours];

        // Derived values, recomputed after every sample (the UI only copies them)
        private readonly AirSnapshot derived = new AirSnapshot();

        public AirMonitor(AirQualitySensor sensor)
        {
            this.sensor = sensor;
            for (int i = 0; i < minuteId.Length; i++)
                minuteId[i] = -1;
            for (int i = 0; i < hourId.Length; i++)
                hourId[i] = -1;
        }

        public void Start()
        {
            startMs = Clock.NowMs;
            warmupEndMs = startMs + WarmupMs;
            new Thread(Run).Start();
        }

        private void Run()
        {
            sensorVersion = sensor.GainVersion();
            lock (sync)
                state = MonitorState.WarmingUp;

            long next = Clock.NowMs;
            while (true)
            {
                bool read = sensor.TryReadFrame(frame);
                long now = Clock.NowMs;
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
                        Accept(now);
                    }
                    ComputeDerived(now);
                }

                next += SampleIntervalMs;
                int wait = (int)(next - Clock.NowMs);
                if (wait < 10)
                {
                    next = Clock.NowMs; // fell behind (e.g. long bus timeout), resync
                    wait = 10;
                }
                Thread.Sleep(wait);
            }
        }

        private void Fail()
        {
            if (++consecutiveFailures >= FailuresForError)
                state = MonitorState.SensorError;
        }

        private static bool IsPlausible(int[] f)
        {
            bool allZero = true;
            for (int i = 0; i < f.Length; i++)
            {
                if (f[i] == 0xFFFF || f[i] > 65000)
                    return false; // bus returned 0xFF bytes
                if (f[i] != 0)
                    allZero = false;
            }

            // The sensor sometimes answers with an all-zero frame while it is updating. Real air always has
            // 0.3 um particles, so a zero count means the frame is empty.
            if (allZero || f[AirQualitySensor.Count03] == 0)
                return false;

            int p1 = f[AirQualitySensor.Pm1Atmosphere], p25 = f[AirQualitySensor.Pm25Atmosphere], p10 = f[AirQualitySensor.Pm10Atmosphere];
            if (p1 > p25 || p25 > p10 || p10 > MaxPlausibleUgM3)
                return false; // mass fractions are cumulative: PM1 <= PM2.5 <= PM10

            for (int i = AirQualitySensor.Count03; i < AirQualitySensor.Count100; i++)
                if (f[i] < f[i + 1])
                    return false; // particle counts are cumulative ("greater than x um"), must not increase

            return true;
        }

        private void Accept(long now)
        {
            consecutiveFailures = 0;
            validSamples++;

            // Atmospheric-environment values are the ones intended for ambient air; the "standard" (CF=1)
            // values are for factory calibration conditions and over-read at higher concentrations.
            int raw1 = frame[AirQualitySensor.Pm1Atmosphere];
            int raw25 = frame[AirQualitySensor.Pm25Atmosphere];
            int raw10 = frame[AirQualitySensor.Pm10Atmosphere];

            ring1[ringIndex] = raw1;
            ring25[ringIndex] = raw25;
            ring10[ringIndex] = raw10;
            ringIndex = (ringIndex + 1) % MedianWindow;
            if (ringCount < MedianWindow)
                ringCount++;
            pm1 = Median(ring1);
            pm25 = Median(ring25);
            pm10 = Median(ring10);
            for (int i = 0; i < 6; i++)
                counts[i] = frame[AirQualitySensor.Count03 + i];

            if (now < warmupEndMs)
            {
                state = MonitorState.WarmingUp;
                return;
            }
            state = MonitorState.Running;

            if (emaFast < 0)
            {
                emaFast = emaSlow = raw25;
            }
            else
            {
                emaFast += (raw25 - emaFast) * 0.1;   // ~10 s
                emaSlow += (raw25 - emaSlow) * 0.01;  // ~100 s
            }

            // 5 s chart buckets
            if (bucketCount == 0)
                bucketStartMs = now;
            bucketSum += pm25;
            bucketCount++;
            if (now - bucketStartMs >= HistoryStepMs - SampleIntervalMs / 2)
            {
                history[historyHead] = (short)(bucketSum / bucketCount + 0.5);
                historyHead = (historyHead + 1) % HistoryLength;
                if (historyCount < HistoryLength)
                    historyCount++;
                bucketSum = 0;
                bucketCount = 0;
            }

            // Averages use every valid raw sample (the median is only a display filter).
            long sinceStart = now - warmupEndMs;
            int minute = (int)(sinceStart / 60_000);
            int m = minute % 60;
            if (minuteId[m] != minute)
            {
                minuteId[m] = minute;
                minuteSum25[m] = minuteSum10[m] = 0;
                minuteCount[m] = 0;
            }
            minuteSum25[m] += raw25;
            minuteSum10[m] += raw10;
            minuteCount[m]++;

            int hour = (int)(sinceStart / 3_600_000);
            int h = hour % hourId.Length;
            if (hourId[h] != hour)
            {
                hourId[h] = hour;
                hourSum25[h] = hourSum10[h] = 0;
                hourCount[h] = 0;
            }
            hourSum25[h] += raw25;
            hourSum10[h] += raw10;
            hourCount[h]++;
        }

        private int Median(int[] ring)
        {
            int n = ringCount;
            for (int i = 0; i < n; i++)
            {
                int v = ring[i], j = i - 1;
                while (j >= 0 && sortBuffer[j] > v)
                {
                    sortBuffer[j + 1] = sortBuffer[j];
                    j--;
                }
                sortBuffer[j + 1] = v;
            }
            return n == 0 ? 0 : sortBuffer[n / 2];
        }

        public void GetSnapshot(AirSnapshot s)
        {
            lock (sync)
            {
                long now = Clock.NowMs;
                s.State = state;
                s.WarmupLeftMs = now < warmupEndMs ? (int)(warmupEndMs - now) : 0;
                s.SensorVersion = sensorVersion;
                s.Pm1 = pm1;
                s.Pm25 = pm25;
                s.Pm10 = pm10;
                for (int i = 0; i < 6; i++)
                    s.Counts[i] = counts[i];
                s.ValidSamples = validSamples;
                s.BusErrors = busErrors;
                s.RejectedFrames = rejectedFrames;
                s.UptimeMs = now - startMs;
                s.Trend = derived.Trend;
                s.Aqi = derived.Aqi;
                s.AqiCategory = derived.AqiCategory;
                s.AqiFromPm10 = derived.AqiFromPm10;
                s.AqiNowCast = derived.AqiNowCast;
                s.AqiMinutes = derived.AqiMinutes;
                s.AqiPm25 = derived.AqiPm25;
                s.AqiPm10 = derived.AqiPm10;
                s.Avg1hPm25 = derived.Avg1hPm25;
            }
        }

        private void ComputeDerived(long now)
        {
            if (emaSlow < 0)
            {
                derived.Trend = 0;
            }
            else
            {
                double diff = emaFast - emaSlow, threshold = emaSlow * 0.15;
                if (threshold < 2)
                    threshold = 2;
                derived.Trend = diff > threshold ? 1 : diff < -threshold ? -1 : 0;
            }
            ComputeAqi(derived, now);
        }

        private void ComputeAqi(AirSnapshot s, long now)
        {
            // Rolling hour from the minute buckets
            int currentMinute = now < warmupEndMs ? -1 : (int)((now - warmupEndMs) / 60_000);
            double sum25 = 0, sum10 = 0;
            int n = 0, minutes = 0;
            for (int i = 0; i < 60; i++)
            {
                int id = minuteId[i];
                if (id >= 0 && id > currentMinute - 60 && minuteCount[i] > 0)
                {
                    sum25 += minuteSum25[i];
                    sum10 += minuteSum10[i];
                    n += minuteCount[i];
                    minutes++;
                }
            }

            if (n == 0)
            {
                // Still warming up: show an indicative index from the live values.
                s.Avg1hPm25 = pm25;
                s.AqiPm25 = pm25;
                s.AqiPm10 = pm10;
                s.AqiNowCast = false;
                s.AqiMinutes = 0;
            }
            else
            {
                s.Avg1hPm25 = sum25 / n;
                s.AqiMinutes = minutes;
                s.AqiNowCast = false;
                s.AqiPm25 = sum25 / n;
                s.AqiPm10 = sum10 / n;

                int currentHour = (int)((now - warmupEndMs) / 3_600_000);
                double nc25 = NowCast(currentHour, hourSum25), nc10 = NowCast(currentHour, hourSum10);
                if (nc25 >= 0 && nc10 >= 0)
                {
                    s.AqiNowCast = true;
                    s.AqiPm25 = nc25;
                    s.AqiPm10 = nc10;
                }
            }

            int a25 = Aqi.FromPm25(s.AqiPm25), a10 = Aqi.FromPm10(s.AqiPm10);
            s.AqiFromPm10 = a10 > a25;
            s.Aqi = a10 > a25 ? a10 : a25;
            s.AqiCategory = Aqi.Category(s.Aqi);
        }

        /// <summary>EPA NowCast over the completed hours before <paramref name="currentHour"/>, or -1 if not enough data.</summary>
        private double NowCast(int currentHour, double[] sums)
        {
            double min = double.MaxValue, max = 0;
            int recent = 0;
            for (int i = 0; i < NowCastHours; i++)
            {
                int hour = currentHour - 1 - i;
                hourly[i] = -1;
                if (hour < 0)
                    continue;
                int slot = hour % hourId.Length;
                if (hourId[slot] != hour || hourCount[slot] < MinSamplesPerHour)
                    continue;
                double c = sums[slot] / hourCount[slot];
                hourly[i] = c;
                if (i < 3)
                    recent++;
                if (c < min)
                    min = c;
                if (c > max)
                    max = c;
            }

            if (recent < 2)
                return -1; // EPA: two of the three most recent hours are required

            double w = max <= 0 ? 1 : min / max;
            if (w < 0.5)
                w = 0.5;

            double num = 0, den = 0, weight = 1;
            for (int i = 0; i < NowCastHours; i++)
            {
                if (hourly[i] >= 0)
                {
                    num += weight * hourly[i];
                    den += weight;
                }
                weight *= w;
            }
            return den > 0 ? num / den : -1;
        }

        /// <summary>Copies the PM2.5 chart history (oldest first). Returns the number of points.</summary>
        public int CopyHistory(short[] destination)
        {
            lock (sync)
            {
                int start = (historyHead - historyCount + HistoryLength) % HistoryLength;
                for (int i = 0; i < historyCount; i++)
                    destination[i] = history[(start + i) % HistoryLength];
                return historyCount;
            }
        }
    }
}
