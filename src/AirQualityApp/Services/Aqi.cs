using System;

namespace AirQualityApp.Services
{
    /// <summary>
    /// US EPA Air Quality Index for particulate matter, with the PM2.5 breakpoints revised on 2024-05-06
    /// (Good is now 0.0-9.0 ug/m3 instead of 0.0-12.0).
    /// </summary>
    public static class Aqi
    {
        public const int Good = 0, Moderate = 1, UnhealthySensitive = 2, Unhealthy = 3, VeryUnhealthy = 4, Hazardous = 5;
        public const int Max = 500;

        private static readonly int[] IndexLow = { 0, 51, 101, 151, 201, 301 };
        private static readonly int[] IndexHigh = { 50, 100, 150, 200, 300, 500 };

        // Concentration breakpoints. PM2.5 is truncated to 0.1 ug/m3 and PM10 to 1 ug/m3 before lookup.
        private static readonly double[] Pm25Low = { 0.0, 9.1, 35.5, 55.5, 125.5, 225.5 };
        private static readonly double[] Pm25High = { 9.0, 35.4, 55.4, 125.4, 225.4, 325.4 };
        private static readonly double[] Pm10Low = { 0, 55, 155, 255, 355, 425 };
        private static readonly double[] Pm10High = { 54, 154, 254, 354, 424, 604 };

        private static readonly string[] Names = { "Good", "Moderate", "Unhealthy (SG)", "Unhealthy", "Very Unhealthy", "Hazardous" };
        private static readonly string[] ShortNames = { "GOOD", "MODERATE", "SENSITIVE", "UNHEALTHY", "V.UNHEALTHY", "HAZARDOUS" };
        private static readonly string[] Advice =
        {
            "Air quality is satisfactory. Enjoy the fresh air!",
            "Acceptable. Unusually sensitive people should limit long exertion.",
            "Sensitive groups (asthma, kids, elderly) should reduce outdoor exertion.",
            "Everyone should reduce exertion. Close windows, consider a mask.",
            "Health alert! Avoid outdoor activity. Use an air purifier.",
            "EMERGENCY! Stay indoors, keep windows shut, wear an N95 mask.",
        };

        public static int FromPm25(double ugm3) =>
            Compute(Math.Floor(ugm3 * 10) / 10, Pm25Low, Pm25High);

        public static int FromPm10(double ugm3) =>
            Compute(Math.Floor(ugm3), Pm10Low, Pm10High);

        public static int Category(int aqi)
        {
            for (int i = 0; i < IndexHigh.Length; i++)
                if (aqi <= IndexHigh[i])
                    return i;
            return Hazardous;
        }

        /// <summary>Position of an AQI value on a 0..1 scale where every category gets the same share (for gauges).</summary>
        public static double GaugePosition(int aqi)
        {
            if (aqi <= 0)
                return 0;
            int c = Category(aqi);
            double low = c == 0 ? 0 : IndexLow[c] - 1, high = IndexHigh[c];
            double fraction = (aqi - low) / (high - low);
            if (fraction > 1)
                fraction = 1;
            return (c + fraction) / IndexHigh.Length;
        }

        // EPA category colours, slightly lifted so they read well on a dark background
        private static readonly uint[] Colors = { 0xFF2ECC71, 0xFFF4D03F, 0xFFFF9F43, 0xFFFF5252, 0xFFA55EEA, 0xFFD63031 };

        /// <summary>Category colour as 0xAARRGGBB.</summary>
        public static uint Color(int category) => Colors[category];

        public static string Name(int category) => Names[category];

        public static string ShortName(int category) => ShortNames[category];

        public static string AdviceFor(int category) => Advice[category];

        /// <summary>Upper PM2.5 concentration of a category, in ug/m3 (used for chart guide lines).</summary>
        public static double Pm25UpperBound(int category) => Pm25High[category];

        private static int Compute(double c, double[] low, double[] high)
        {
            if (c < 0)
                c = 0;
            int last = low.Length - 1;
            if (c > high[last])
                return Max; // beyond the index
            for (int i = 0; i <= last; i++)
            {
                if (c <= high[i])
                {
                    // Truncation guarantees c is never between high[i - 1] and low[i].
                    double value = (IndexHigh[i] - IndexLow[i]) / (high[i] - low[i]) * (c - low[i]) + IndexLow[i];
                    return (int)(value + 0.5);
                }
            }
            return Max;
        }
    }
}
