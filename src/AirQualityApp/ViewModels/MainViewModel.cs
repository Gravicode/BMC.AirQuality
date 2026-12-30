using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using AirQualityApp.Services;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AirQualityApp.ViewModels
{
    public sealed partial class ParticleBin : ObservableObject
    {
        public const double MaxBarWidth = 150;

        public ParticleBin(string label) => Label = label;

        public string Label { get; }

        [ObservableProperty] private int count;
        [ObservableProperty] private double barWidth;
    }

    public sealed partial class PmReading : ObservableObject
    {
        public PmReading(string name, string limitText)
        {
            Name = name;
            LimitText = limitText;
        }

        public string Name { get; }
        public string LimitText { get; }

        [ObservableProperty] private double value;
        [ObservableProperty] private string trendGlyph = "";
        [ObservableProperty] private string category = "";
        [ObservableProperty] private IBrush accent = Brushes.Gray;
        [ObservableProperty] private double barWidth;
    }

    public sealed partial class MainViewModel : ObservableObject, IDisposable
    {
        private static readonly string[] SizeLabels = { "≥0.3 µm", "≥0.5 µm", "≥1.0 µm", "≥2.5 µm", "≥5.0 µm", "≥10 µm" };
        private const double PmBarWidth = 170;

        private readonly AirMonitor monitor;
        private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
        private DateTime toastUntil;

        public MainViewModel(AirMonitor monitor)
        {
            this.monitor = monitor;
            SourceName = monitor.SourceName;
            foreach (var label in SizeLabels)
                Particles.Add(new ParticleBin(label));
            timer.Tick += (_, _) => Refresh();
            timer.Start();
            ToggleRun(); // start measuring right away
        }

        public PmReading Pm1 { get; } = new("PM1.0", "no AQI limit");
        public PmReading Pm25 { get; } = new("PM2.5", "Good ≤ 9.0");
        public PmReading Pm10 { get; } = new("PM10", "Good ≤ 54");
        public ObservableCollection<ParticleBin> Particles { get; } = new();
        public IReadOnlyList<PmReading> Readings => new[] { Pm1, Pm25, Pm10 };

        [ObservableProperty] private string sourceName = "";
        [ObservableProperty] private bool isRunning;
        [ObservableProperty] private string runButtonText = "Start";
        [ObservableProperty] private string statusText = "Stopped";
        [ObservableProperty] private bool isWarmingUp;
        [ObservableProperty] private double warmupProgress;
        [ObservableProperty] private string warmupText = "";
        [ObservableProperty] private bool hasSensorError;

        [ObservableProperty] private double aqi;
        [ObservableProperty] private Color aqiColor = Color.FromUInt32(Services.Aqi.Color(0));
        [ObservableProperty] private IBrush aqiBrush = new SolidColorBrush(Color.FromUInt32(Services.Aqi.Color(0)));
        [ObservableProperty] private string aqiCategory = "—";
        [ObservableProperty] private string aqiAdvice = "Press Start to begin measuring.";
        [ObservableProperty] private string aqiBasis = "";

        [ObservableProperty] private IReadOnlyList<double> chartPoints = Array.Empty<double>();
        [ObservableProperty] private int chartMinutes = 5;
        [ObservableProperty] private string chartWindowLabel = "-5 min";
        [ObservableProperty] private string chartStats = "";

        [ObservableProperty] private string counters = "";
        [ObservableProperty] private string lastUpdate = "";

        [ObservableProperty] private string toastText = "";
        [ObservableProperty] private bool isToastVisible;

        public bool IsRange1 => ChartMinutes == 1;
        public bool IsRange5 => ChartMinutes == 5;
        public bool IsRange15 => ChartMinutes == 15;
        public bool IsRange60 => ChartMinutes == 60;

        [RelayCommand]
        private void ToggleRun()
        {
            if (monitor.IsRunning)
                monitor.Stop();
            else
                monitor.Start();
            IsRunning = monitor.IsRunning;
            RunButtonText = IsRunning ? "Stop" : "Start";
            Refresh();
        }

        [RelayCommand]
        private void SetRange(string minutes)
        {
            ChartMinutes = int.Parse(minutes);
            ChartWindowLabel = "-" + ChartMinutes + " min";
            OnPropertyChanged(nameof(IsRange1));
            OnPropertyChanged(nameof(IsRange5));
            OnPropertyChanged(nameof(IsRange15));
            OnPropertyChanged(nameof(IsRange60));
            UpdateChart();
        }

        [RelayCommand]
        private void ExportCsv()
        {
            try
            {
                string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                    folder = AppContext.BaseDirectory;
                string path = Path.Combine(folder, "airquality-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv");
                int rows = monitor.ExportCsv(path);
                ShowToast($"Saved {rows} samples to {path}");
            }
            catch (Exception ex)
            {
                ShowToast("Export failed: " + ex.Message);
            }
        }

        private void ShowToast(string text)
        {
            ToastText = text;
            IsToastVisible = true;
            toastUntil = DateTime.Now.AddSeconds(4);
        }

        private void Refresh()
        {
            if (IsToastVisible && DateTime.Now > toastUntil)
                IsToastVisible = false;

            var s = monitor.GetSnapshot();
            IsWarmingUp = s.State == MonitorState.WarmingUp;
            HasSensorError = s.State == MonitorState.SensorError;
            WarmupProgress = 100 * (1 - s.WarmupLeft.TotalSeconds / AirMonitor.Warmup.TotalSeconds);
            WarmupText = $"Warming up the sensor fan and laser… {Math.Ceiling(s.WarmupLeft.TotalSeconds)} s";
            StatusText = s.State switch
            {
                MonitorState.Stopped => "Stopped",
                MonitorState.WarmingUp => "Warming up",
                MonitorState.Running => "Live",
                _ => "Sensor error",
            };

            if (s.State == MonitorState.Stopped && s.ValidSamples == 0)
                return;

            int category = s.AqiCategory;
            var color = Color.FromUInt32(Services.Aqi.Color(category));
            Aqi = s.Aqi;
            AqiColor = color;
            AqiBrush = new SolidColorBrush(color);
            AqiCategory = Services.Aqi.Name(category);
            AqiAdvice = Services.Aqi.AdviceFor(category);
            AqiBasis = s.AqiNowCast ? "EPA NowCast (12 h)"
                : s.AqiMinutes > 0 ? $"{s.AqiMinutes}-min average · {(s.AqiFromPm10 ? "PM10" : "PM2.5")}"
                : "indicative (warming up)";

            UpdateReading(Pm1, s.Pm1, -1, 0, s.Pm10);
            UpdateReading(Pm25, s.Pm25, Services.Aqi.Category(Services.Aqi.FromPm25(s.Pm25)), s.Trend, s.Pm10);
            UpdateReading(Pm10, s.Pm10, Services.Aqi.Category(Services.Aqi.FromPm10(s.Pm10)), 0, s.Pm10);

            double logMax = Math.Max(3, Math.Ceiling(Math.Log10(Math.Max(1, s.Counts.Max()) + 1)));
            for (int i = 0; i < 6; i++)
            {
                Particles[i].Count = s.Counts[i];
                Particles[i].BarWidth = Math.Max(2, Math.Log10(s.Counts[i] + 1) / logMax * ParticleBin.MaxBarWidth);
            }

            Counters = $"{s.ValidSamples} samples · {s.RejectedFrames} rejected · {s.BusErrors} bus errors · run {s.RunTime:hh\\:mm\\:ss}";
            LastUpdate = s.LastSample.HasValue ? "Updated " + s.LastSample.Value.ToString("HH:mm:ss") : "";
            UpdateChart();
        }

        private static void UpdateReading(PmReading reading, int value, int category, int trend, int scaleMax)
        {
            reading.Value = value;
            reading.TrendGlyph = trend > 0 ? "▲" : trend < 0 ? "▼" : "";
            reading.Category = category < 0 ? "" : Services.Aqi.Name(category);
            reading.Accent = category < 0 ? new SolidColorBrush(Color.FromRgb(0x7F, 0x8C, 0xFF)) : new SolidColorBrush(Color.FromUInt32(Services.Aqi.Color(category)));
            double max = Math.Max(40, scaleMax * 1.25);
            reading.BarWidth = Math.Max(3, Math.Min(1, value / max) * PmBarWidth);
        }

        private void UpdateChart()
        {
            var history = monitor.GetHistory(TimeSpan.FromMinutes(ChartMinutes));
            // At most ~150 points: average into buckets so long windows stay smooth and cheap to draw
            int buckets = Math.Min(150, history.Count);
            var points = new double[buckets];
            for (int b = 0; b < buckets; b++)
            {
                int from = b * history.Count / buckets, to = (b + 1) * history.Count / buckets;
                if (to <= from)
                    to = from + 1;
                double sum = 0;
                for (int i = from; i < to; i++)
                    sum += history[i].Pm25;
                points[b] = sum / (to - from);
            }
            ChartPoints = points;
            ChartStats = history.Count == 0 ? "No data yet"
                : $"min {history.Min(x => x.Pm25)}   avg {history.Average(x => x.Pm25):F1}   max {history.Max(x => x.Pm25)} µg/m³";
        }

        public void Dispose()
        {
            timer.Stop();
            monitor.Dispose();
        }
    }
}
