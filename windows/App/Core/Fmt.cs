using System.Globalization;

namespace Squeeze7z;

/// <summary>Small formatting helpers shared by the views.</summary>
public static class Fmt
{
    /// <summary>Decimal units, as the engine writes them in its log: 735 KB, 1.9 MB, 3.12 GB.</summary>
    public static string Bytes(long n)
    {
        if (Math.Abs(n) < 1000) return n == 1 ? "1 byte" : $"{n} bytes";
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        int[] decimals = [0, 1, 2, 2, 2];
        double value = n / 1000.0;
        int unit = 0;
        while (unit < units.Length - 1 && Math.Abs(Math.Round(value, decimals[unit])) >= 1000) { value /= 1000; unit++; }
        return Math.Round(value, decimals[unit]).ToString("0.##", CultureInfo.CurrentCulture) + " " + units[unit];
    }

    public static string Percent(double fraction, int decimals = 1) =>
        (fraction * 100).ToString("F" + decimals, CultureInfo.CurrentCulture) + "%";

    public static string Duration(double seconds)
    {
        var total = (long)Math.Round(Math.Max(0, seconds));
        long h = total / 3600, m = total % 3600 / 60, s = total % 60;
        if (h > 0) return $"{h}h {m:00}m {s:00}s";
        if (m > 0) return $"{m}m {s:00}s";
        return seconds is > 0 and < 10 ? seconds.ToString("0.0", CultureInfo.CurrentCulture) + "s" : $"{s}s";
    }

    /// <summary>"about 12 min left", rounded the way a person would say it.</summary>
    public static string Remaining(double seconds)
    {
        if (seconds < 50) return "under a minute left";
        var minutes = (int)Math.Round(seconds / 60);
        if (minutes < 60) return $"about {Math.Max(1, minutes)} min left";
        int h = minutes / 60, m = minutes % 60 / 5 * 5;
        return m == 0 ? $"about {h} h left" : $"about {h} h {m} min left";
    }

    /// <summary>"12.3 MB (24.5%)"</summary>
    public static string Saved(long saved, long original) =>
        original > 0 ? $"{Bytes(saved)} ({Percent((double)saved / original)})" : Bytes(saved);
}
