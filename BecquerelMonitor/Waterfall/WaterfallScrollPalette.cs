using System;
using System.Drawing;

namespace BecquerelMonitor
{
    /// <summary>Colors the waterfall scroll bars from the user's spectrum palette.</summary>
    internal sealed class WaterfallScrollPalette
    {
        public Color Track { get; private set; }
        public Color Thumb { get; private set; }
        public Color Hover { get; private set; }
        public Color Drag { get; private set; }
        public Color Border { get; private set; }
        public Color Arrow { get; private set; }

        WaterfallScrollPalette(Color track, Color thumb, Color hover, Color drag,
            Color border, Color arrow)
        {
            Track = track;
            Thumb = thumb;
            Hover = hover;
            Drag = drag;
            Border = border;
            Arrow = arrow;
        }

        public static WaterfallScrollPalette Current()
        {
            var manager = GlobalConfigManager.GetInstance();
            var colors = manager == null || manager.GlobalConfig == null
                ? null : manager.GlobalConfig.ColorConfig;
            if (colors == null)
            {
                Color track = SystemColors.Control;
                return new WaterfallScrollPalette(track, SystemColors.Highlight,
                    SystemColors.Highlight, SystemColors.Highlight, SystemColors.ControlDark,
                    SystemColors.ControlText);
            }

            Color background = Pick(colors.AxisBackgroundColor, colors.BackgroundColor, SystemColors.Control);
            Color thumb = ContrastColor(Pick(colors.SelectionBorderColor, colors.CursorColor, SystemColors.Highlight), background, 3.0);
            Color hover = ContrastColor(Pick(colors.PeakLineColor, colors.SelectionNetColor, SystemColors.Highlight), background, 3.0);
            Color drag = ContrastColor(Pick(colors.SelectionNetColor, colors.SelectionBorderColor, SystemColors.Highlight), background, 3.0);
            Color border = ContrastColor(Pick(colors.AxisDivisionColor, colors.SelectionBorderColor, SystemColors.ControlDark), background, 1.5);
            Color arrow = ContrastColor(Pick(colors.AxisFigureColor, colors.CursorColor, SystemColors.ControlText), background, 3.0);
            return new WaterfallScrollPalette(background, thumb, hover, drag, border, arrow);
        }

        static Color Pick(SerializableColor first, SerializableColor second, Color fallback)
        {
            if (first != null && !first.Color.IsEmpty && first.Color.A != 0) return first.Color;
            if (second != null && !second.Color.IsEmpty && second.Color.A != 0) return second.Color;
            return fallback;
        }

        static Color ContrastColor(Color color, Color background, double minimum)
        {
            if (Contrast(color, background) >= minimum) return color;
            Color target = Contrast(Color.White, background) > Contrast(Color.Black, background)
                ? Color.White : Color.Black;
            double low = 0, high = 1;
            for (int i = 0; i < 12; i++)
            {
                double amount = (low + high) / 2;
                Color mixed = Mix(color, target, amount);
                if (Contrast(mixed, background) >= minimum) high = amount;
                else low = amount;
            }
            return Mix(color, target, high);
        }

        static Color Mix(Color color, Color target, double amount)
        {
            return Color.FromArgb(
                (int)Math.Round(color.R + (target.R - color.R) * amount),
                (int)Math.Round(color.G + (target.G - color.G) * amount),
                (int)Math.Round(color.B + (target.B - color.B) * amount));
        }

        static double Contrast(Color a, Color b)
        {
            double first = Luminance(a), second = Luminance(b);
            return (Math.Max(first, second) + .05) / (Math.Min(first, second) + .05);
        }

        static double Luminance(Color color)
        {
            return .2126 * Linear(color.R / 255.0) + .7152 * Linear(color.G / 255.0) +
                .0722 * Linear(color.B / 255.0);
        }

        static double Linear(double value)
        {
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
    }
}
