using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;

namespace AirQualityApp.Controls
{
    /// <summary>A TextBlock that counts up/down to its <see cref="Value"/>.</summary>
    public sealed class AnimatedNumber : TextBlock, IStyleable
    {
        public static readonly StyledProperty<double> ValueProperty =
            AvaloniaProperty.Register<AnimatedNumber, double>(nameof(Value));

        private readonly Tween tween;
        private bool first = true;

        Type IStyleable.StyleKey => typeof(TextBlock);

        static AnimatedNumber()
        {
            ValueProperty.Changed.AddClassHandler<AnimatedNumber>((n, e) =>
            {
                double v = (double)e.NewValue!;
                if (n.first)
                {
                    n.first = false;
                    n.tween.Jump(v); // no count-up from 0 on start
                }
                else
                {
                    n.tween.AnimateTo(v);
                }
            });
        }

        public AnimatedNumber()
        {
            tween = new Tween(() => Text = ((int)Math.Round(tween!.Value)).ToString(), 700);
            Text = "0";
        }

        public double Value
        {
            get => GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }
    }
}
