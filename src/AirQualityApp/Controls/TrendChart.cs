using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace AirQualityApp.Controls
{
    /// <summary>Area/line chart for PM2.5 history with category guide lines; morphs smoothly between updates.</summary>
    public sealed class TrendChart : Control
    {
        public static readonly StyledProperty<IReadOnlyList<double>?> PointsProperty =
            AvaloniaProperty.Register<TrendChart, IReadOnlyList<double>?>(nameof(Points));

        public static readonly StyledProperty<Color> AccentProperty =
            AvaloniaProperty.Register<TrendChart, Color>(nameof(Accent), Colors.DeepSkyBlue);

        public static readonly StyledProperty<string> WindowLabelProperty =
            AvaloniaProperty.Register<TrendChart, string>(nameof(WindowLabel), "-5 min");

        // PM2.5 upper bounds of Good and Moderate (EPA 2024)
        private static readonly (double Value, string Label)[] Guides = { (9.0, "Good"), (35.4, "Moderate") };

        private readonly Tween morph, scale;
        private double[] from = Array.Empty<double>(), to = Array.Empty<double>();

        static TrendChart()
        {
            AffectsRender<TrendChart>(AccentProperty, WindowLabelProperty);
            PointsProperty.Changed.AddClassHandler<TrendChart>((c, _) => c.OnPointsChanged());
        }

        public TrendChart()
        {
            morph = new Tween(InvalidateVisual, 450, 1);
            scale = new Tween(InvalidateVisual, 700, 20);
        }

        public IReadOnlyList<double>? Points
        {
            get => GetValue(PointsProperty);
            set => SetValue(PointsProperty, value);
        }

        public Color Accent
        {
            get => GetValue(AccentProperty);
            set => SetValue(AccentProperty, value);
        }

        public string WindowLabel
        {
            get => GetValue(WindowLabelProperty);
            set => SetValue(WindowLabelProperty, value);
        }

        private void OnPointsChanged()
        {
            from = Current();
            to = Points?.ToArray() ?? Array.Empty<double>();
            morph.Jump(0);
            morph.AnimateTo(1);
            double max = to.Length > 0 ? to.Max() : 0;
            scale.AnimateTo(NiceCeiling(Math.Max(10, max * 1.15)));
        }

        /// <summary>The curve as currently shown, resampled to the length of the target.</summary>
        private double[] Current()
        {
            double t = morph.Value;
            var result = new double[to.Length];
            for (int i = 0; i < to.Length; i++)
            {
                double old = from.Length == 0 ? to[i] : from[Math.Min(from.Length - 1, (int)((double)i / Math.Max(1, to.Length - 1) * (from.Length - 1) + 0.5))];
                result[i] = old + (to[i] - old) * t;
            }
            return result;
        }

        /// <summary>Smallest 4 x (1, 2, 2.5 or 5 x 10^n) that is >= v, so the four grid steps are round numbers.</summary>
        private static double NiceCeiling(double v)
        {
            double raw = v / 4, magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            foreach (double m in new[] { 1, 2, 2.5, 5, 10 })
                if (m * magnitude >= raw)
                    return 4 * m * magnitude;
            return 40 * magnitude;
        }

        public override void Render(DrawingContext context)
        {
            const double left = 34, bottom = 20, top = 8, right = 8;
            var plot = new Rect(left, top, Math.Max(10, Bounds.Width - left - right), Math.Max(10, Bounds.Height - top - bottom));
            var dim = new SolidColorBrush(Colors.White, 0.45);
            var gridPen = new Pen(new SolidColorBrush(Colors.White, 0.07), 1);
            double max = Math.Max(1, scale.Value);

            for (int i = 0; i <= 4; i++)
            {
                double y = plot.Bottom - plot.Height * i / 4;
                context.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
                var label = Text((max * i / 4).ToString("0.#"), 11);
                context.DrawText(dim, new Point(left - 6 - label.Bounds.Width, y - label.Bounds.Height / 2), label);
            }
            var start = Text(WindowLabel, 11);
            context.DrawText(dim, new Point(plot.Left, plot.Bottom + 4), start);
            var now = Text("now", 11);
            context.DrawText(dim, new Point(plot.Right - now.Bounds.Width, plot.Bottom + 4), now);

            foreach (var (value, name) in Guides)
            {
                if (value >= max)
                    continue;
                double y = plot.Bottom - value / max * plot.Height;
                context.DrawLine(new Pen(new SolidColorBrush(Colors.White, 0.25), 1, new DashStyle(new double[] { 4, 4 }, 0)),
                    new Point(plot.Left, y), new Point(plot.Right, y));
                var label = Text(name, 10);
                context.DrawText(dim, new Point(plot.Left + 4, y - label.Bounds.Height - 1), label);
            }

            var points = Current();
            if (points.Length < 2)
            {
                var wait = Text("Collecting data...", 14);
                context.DrawText(dim, new Point(plot.Center.X - wait.Bounds.Width / 2, plot.Center.Y - wait.Bounds.Height / 2), wait);
                return;
            }

            Point At(int i) => new Point(plot.Left + plot.Width * i / (points.Length - 1),
                plot.Bottom - Math.Clamp(points[i] / max, 0, 1) * plot.Height);

            var area = new StreamGeometry();
            using (var ctx = area.Open())
            {
                ctx.BeginFigure(new Point(plot.Left, plot.Bottom), true);
                for (int i = 0; i < points.Length; i++)
                    ctx.LineTo(At(i));
                ctx.LineTo(new Point(plot.Right, plot.Bottom));
                ctx.EndFigure(true);
            }
            var accent = Accent;
            var fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, plot.Top, RelativeUnit.Absolute),
                EndPoint = new RelativePoint(0, plot.Bottom, RelativeUnit.Absolute),
            };
            fill.GradientStops.Add(new GradientStop(Color.FromArgb(120, accent.R, accent.G, accent.B), 0));
            fill.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1));
            context.DrawGeometry(fill, null, area);

            var line = new StreamGeometry();
            using (var ctx = line.Open())
            {
                ctx.BeginFigure(At(0), false);
                for (int i = 1; i < points.Length; i++)
                    ctx.LineTo(At(i));
                ctx.EndFigure(false);
            }
            context.DrawGeometry(null, new Pen(new SolidColorBrush(accent), 2.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), line);

            var last = At(points.Length - 1);
            context.DrawGeometry(new SolidColorBrush(accent, 0.25), null, new EllipseGeometry(new Rect(last.X - 8, last.Y - 8, 16, 16)));
            context.DrawGeometry(Brushes.White, new Pen(new SolidColorBrush(accent), 2), new EllipseGeometry(new Rect(last.X - 4, last.Y - 4, 8, 8)));
        }

        private static FormattedText Text(string text, double size) => new FormattedText
        {
            Text = text,
            Typeface = new Typeface(FontFamily.Default),
            FontSize = size,
        };
    }
}
