using System;
using System.Collections.Generic;
using Avalonia.Threading;

namespace AirQualityApp.Controls
{
    /// <summary>
    /// Eased transition of a value, driven by one shared ~60 fps timer that only runs while something animates
    /// (keeps the Raspberry Pi idle when the screen is static).
    /// </summary>
    public sealed class Tween
    {
        private static readonly List<Tween> Active = new();
        private static readonly DispatcherTimer Timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };

        private readonly Action onFrame;
        private readonly TimeSpan duration;
        private double from, to;
        private DateTime start;

        static Tween()
        {
            Timer.Tick += (_, _) =>
            {
                for (int i = Active.Count - 1; i >= 0; i--)
                {
                    var tween = Active[i];
                    if (tween.Progress >= 1)
                        Active.RemoveAt(i);
                    tween.onFrame();
                }
                if (Active.Count == 0)
                    Timer.Stop();
            };
        }

        public Tween(Action onFrame, double durationMs = 900, double initial = 0)
        {
            this.onFrame = onFrame;
            duration = TimeSpan.FromMilliseconds(durationMs);
            from = to = initial;
            start = DateTime.MinValue;
        }

        public double Target => to;

        private double Progress => duration <= TimeSpan.Zero ? 1 : Math.Min(1, (DateTime.UtcNow - start) / duration);

        /// <summary>Current eased value (ease-out cubic).</summary>
        public double Value
        {
            get
            {
                double t = 1 - Progress;
                return from + (to - from) * (1 - t * t * t);
            }
        }

        public void AnimateTo(double target)
        {
            if (Math.Abs(target - to) < 1e-9)
                return;
            from = Value;
            to = target;
            start = DateTime.UtcNow;
            if (!Active.Contains(this))
                Active.Add(this);
            if (!Timer.IsEnabled)
                Timer.Start();
        }

        public void Jump(double value)
        {
            from = to = value;
            start = DateTime.MinValue;
            onFrame();
        }
    }
}
