using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DumpDebugger.Core.Contracts;
using ModelContextProtocol;

namespace DumpDebugger.Mcp;

/// <summary>Small text helpers for tool output: plain lines a model reads well, with sizes and caps.</summary>
internal static partial class Fmt
{
    /// <summary>Longest run of text taken from dump memory (a string value, a field preview) in one place.</summary>
    public const int MaxValueLength = 300;

    public static string Bytes(long bytes)
    {
        string sign = bytes < 0 ? "-" : "";
        double value = Math.Abs(bytes);
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return sign + (unit == 0 ? $"{value:0} B" : string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}"));
    }

    public static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Signed(long value) => (value > 0 ? "+" : "") + Count(value);

    public static string SignedBytes(long bytes) => bytes > 0 ? "+" + Bytes(bytes) : Bytes(bytes);

    public static string Percent(double share) => string.Create(CultureInfo.InvariantCulture, $"{share * 100:0.#}%");

    public static string Hex(ulong address) => $"0x{address:x}";

    /// <summary>Text read out of the dump: single line, capped, so one huge string can't flood the reply.</summary>
    public static string Value(string? text, int max = MaxValueLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        string flat = text.Replace("\r", "\\r").Replace("\n", "\\n");
        return flat.Length <= max ? flat : $"{flat[..max]}… (+{Count(flat.Length - max)} chars)";
    }

    /// <summary>Finding text marks: <c>{{uri}}</c> becomes the entity's label followed by its URI; <c>`code`</c> stays.</summary>
    public static string Marks(string text, IReadOnlyList<EntityRef> entities) =>
        MarkPattern().Replace(text, m =>
        {
            string uri = m.Groups[1].Value;
            string? label = entities.FirstOrDefault(e => e.Uri == uri)?.Label;
            return label is null || label == uri ? uri : $"{label} ({uri})";
        });

    public static string Entity(EntityRef e) =>
        e.Detail is { Length: > 0 } ? $"{e.Label} ({e.Uri}; {Value(e.Detail, 120)})" : $"{e.Label} ({e.Uri})";

    /// <summary>Accepts <c>0x1f3a</c>, <c>1f3a</c>, or an <c>object/0x1f3a</c> / <c>lock/0x1f3a</c> URI.</summary>
    public static ulong Address(string address)
    {
        string text = address.Trim();
        int slash = text.LastIndexOf('/');
        if (slash >= 0)
        {
            text = text[(slash + 1)..];
        }

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            text = text[2..];
        }

        return ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong value) && value != 0
            ? value
            : throw new McpException($"'{address}' isn't an object address. Pass a hex address such as 0x1f3a5c8 or a URI such as object/0x1f3a5c8.");
    }

    public static T Choice<T>(string? value, T fallback, string parameter)
        where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        string normalized = value.Replace("-", "").Replace("_", "").Replace(" ", "");
        return Enum.TryParse<T>(normalized, ignoreCase: true, out T parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new McpException($"`{parameter}` must be one of: {string.Join(", ", Enum.GetNames<T>().Select(n => char.ToLowerInvariant(n[0]) + n[1..]))}.");
    }

    public static string Lower<T>(T value)
        where T : struct, Enum
    {
        string name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    public static void Paging(StringBuilder sb, int offset, int shown, int total, string what)
    {
        if (total == 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"No {what}.");
        }
        else if (shown == 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"No more {what}: offset {offset} is past the last of {Count(total)}.");
        }
        else if (offset + shown < total)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Showing {offset + 1}-{offset + shown} of {Count(total)} {what}. Pass offset={offset + shown} for the next page.");
        }
        else
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Showing {offset + 1}-{offset + shown} of {Count(total)} {what} (end of list).");
        }
    }

    /// <summary>The heading over a page of array elements.</summary>
    public static string Elements(int offset, int shown, int total) =>
        shown == 0 ? "ELEMENTS none" + (offset > 0 ? $" at offset {offset} of {Count(total)}" : "")
        : $"ELEMENTS {offset}-{offset + shown - 1} of {Count(total)}" + (offset + shown < total ? $" (pass elementOffset={offset + shown} for more)" : "");

    [GeneratedRegex(@"\{\{([^}]+)\}\}")]
    private static partial Regex MarkPattern();
}
