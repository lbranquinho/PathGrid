using System;
using System.Globalization;

namespace PathGrid.Core
{
    // Sempre pt-BR (vírgula decimal, ponto de milhar), qualquer que seja a cultura da máquina.
    public static class Format
    {
        static readonly NumberFormatInfo Nfi = new NumberFormatInfo
        {
            NumberDecimalSeparator = ",",
            NumberGroupSeparator = ".",
            NumberGroupSizes = new[] { 3 }
        };

        static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

        public static string Size(long bytes)
        {
            double v = bytes < 0 ? 0 : bytes;
            int u = 0;
            while ((v >= 1024 || Math.Round(v) >= 1024) && u < Units.Length - 1) { v /= 1024; u++; }
            string num = (u > 0 && Math.Round(v, 1) < 10)
                ? v.ToString("0.0", Nfi)
                : Math.Round(v).ToString("0", Nfi);
            return num + " " + Units[u];
        }

        public static string Speed(double bytesPerSec)
        {
            if (double.IsNaN(bytesPerSec) || double.IsInfinity(bytesPerSec) || bytesPerSec < 0) bytesPerSec = 0;
            return Size((long)bytesPerSec) + "/s";
        }

        public static string Eta(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "";
            double s = Math.Round(seconds);
            if (s < 60) return "~" + s.ToString("0", Nfi) + " s";
            long min = (long)Math.Round(s / 60);
            if (min < 60) return "~" + min + " min";
            return "~" + (min / 60) + "h" + (min % 60).ToString("00", Nfi);
        }

        public static string Count(long n)
        {
            return n.ToString("#,##0", Nfi);
        }
    }
}
