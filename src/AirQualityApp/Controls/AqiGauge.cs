using System;
using AirQualityApp.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace AirQualityApp.Controls
{
    /// <summary>270-degree AQI gauge with category segments, an animated progress arc and a count-up number.</summary>
    public sealed class AqiGauge : Control
    {
        public static readonly StyledProperty<double> ValueProperty =
            AvaloniaProperty.Register<AqiGauge, double>(nameof(Value));

        public static readonly StyledProperty<Color> AccentProperty =
            AvaloniaProperty.Register<AqiGauge, Color>(nameof(Accent), Colors.LimeGreen);

        public static readonly StyledProperty<string> CaptionProperty =
            AvaloniaProperty.Register<AqiGauge, string>(nameof(Caption), "US AQI");

        private const double StartAngle = 135, Sweep = 270;
        private readonly Tween value, colorMix;
        private Color fromColor = Colors.LimeGreen, toColor = Colors.LimeGreen;

        static AqiGauge()
        {
            AffectsRender<AqiGauge>(CaptionProperty);
            ValueProperty.Changed.AddClassHandler<AqiGauge>((g, e) => g.value.AnimateTo((double)e.NewValue!));
            AccentProperty.Changed.AddClassHandler<AqiGauge>((g, e) =>
            {
                g.fromColor = g.CurrentColor;
                g.toColor = (Color)e.NewValue!;
                g.colorMix.Jump(0);
                g.colorMix.AnimateTo(1);
            });
        }

        public AqiGauge()
        {
            value = new Tween(InvalidateVisual, 1100);
            colorMix = new Tween(InvalidateVisual, 800, 1);
        }

        public double Value
        {
            get => GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        public Color Accent
        {
            get => GetValue(AccentProperty);
            set => SetValue(AccentProperty, value);
        }

        public string Caption
        {
            get => GetValue(CaptionProperty);
            set => SetValue(CaptionProperty, value);
        }

        private Color CurrentColor => Lerp(fromColor, toColor, colorMix.Value);

        public override void Render(DrawingContext context)
        {
            double size = Math.Min(Bounds.Width, Bounds.Height);
            if (size < 40)
                return;
            double thickness = size * 0.075;
            double r = size / 2 - thickness;
            var c = new Point(Bounds.Width / 2, Bounds.Height / 2 + size * 0.04);

            // Category track: six faint segments
            for (int i = 0; i < 6; i++)
            {
                double a0 = StartAngle + Sweep * i / 6 + 1.2, a1 = StartAngle + Sweep * (i + 1) / 6 - 1.2;
                var track = Color.FromUInt32(Aqi.Color(i));
                context.DrawGeometry(null, new Pen(new SolidColorBrush(track, 0.22), thickness, lineCap: PenLineCap.Flat), Arc(c, r, a0, a1));
            }

            double aqi = value.Value;
            double position = Aqi.GaugePosition((int)Math.Round(aqi));
            var accent = CurrentColor;
            if (position > 0.002)
            {
                double end = StartAngle + Sweep * position;
                var arc = Arc(c, r, StartAngle, end);
                context.DrawGeometry(null, new Pen(new SolidColorBrush(accent, 0.18), thickness * 2.2, lineCap: PenLineCap.Round), arc); // glow
                context.DrawGeometry(null, new Pen(new SolidColorBrush(accent), thickness, lineCap: PenLineCap.Round), arc);

                var knob = Polar(c, r, end);
                context.DrawGeometry(Brushes.White, new Pen(new SolidColorBrush(accent), thickness * 0.35),
                    new EllipseGeometry(new Rect(knob.X - thickness * 0.55, knob.Y - thickness * 0.55, thickness * 1.1, thickness * 1.1)));
            }

            // Ticks at the category borders
            var tickPen = new Pen(new SolidColorBrush(Colors.White, 0.35), 1.5);
            for (int i = 0; i <= 6; i++)
            {
                double a = StartAngle + Sweep * i / 6;
                context.DrawLine(tickPen, Polar(c, r - thickness * 1.1, a), Polar(c, r - thickness * 1.6, a));
            }

            var number = Text(((int)Math.Round(aqi)).ToString(), size * 0.27, FontWeight.Bold);
            context.DrawText(Brushes.White, new Point(c.X - number.Bounds.Width / 2, c.Y - number.Bounds.Height * 0.62), number);
            var caption = Text(Caption, size * 0.065, FontWeight.Normal);
            context.DrawText(new SolidColorBrush(Colors.White, 0.6), new Point(c.X - caption.Bounds.Width / 2, c.Y + number.Bounds.Height * 0.42), caption);
        }

        private static FormattedText Text(string text, double fontSize, FontWeight weight) => new FormattedText
        {
            Text = text,
            Typeface = new Typeface(FontFamily.Default, FontStyle.Normal, weight),
            FontSize = fontSize,
        };

        private static Point Polar(Point c, double r, double deg)
        {
            double rad = deg * Math.PI / 180;
            return new Point(c.X + r * Math.Cos(rad), c.Y + r * Math.Sin(rad));
        }

        private static StreamGeometry Arc(Point c, double r, double a0, double a1)
        {
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(Polar(c, r, a0), false);
                ctx.ArcTo(Polar(c, r, a1), new Size(r, r), 0, a1 - a0 > 180, SweepDirection.Clockwise);
                ctx.EndFigure(false);
            }
            return geometry;
        }

        internal static Color Lerp(Color a, Color b, double t)
        {
            t = Math.Clamp(t, 0, 1);
            return Color.FromArgb((byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t),
                (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }
    }
}
