using System.Globalization;

namespace DumpDebugger.Core;

public static class ByteSize
{
    /// <summary>A size as it reads in findings and comparisons: three significant figures, such as "1.48 GB".</summary>
    public static string Format(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1)
        {
            v /= 1024;
            u++;
        }

        return u == 0 ? $"{bytes} B" : $"{v.ToString(v >= 100 ? "F0" : v >= 10 ? "F1" : "F2", CultureInfo.InvariantCulture)} {units[u]}";
    }
}
