using DumpDebugger.Analysis.Heap;
using DumpDebugger.Core.Contracts;
using Microsoft.Diagnostics.Runtime;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>
/// Duplicate strings: the same text held in thousands of separate string objects, which is
/// what a data reader or deserializer produces when a column or property repeats across rows.
/// Strings are grouped by size and a hash of their first and last characters; on very large heaps a
/// regular sample is read and the totals are scaled, and the finding says so.
/// </summary>
public sealed class DuplicateStringsAnalyzer : IFindingAnalyzer
{
    private const long MinWastedBytes = 16L * 1024 * 1024;
    private const double MinShare = 0.10;
    private const int MaxSampled = 400_000;
    private const int CompareChars = 256;

    public string Name => "duplicate-strings";

    public AnalyzerStage Stage => AnalyzerStage.Heap;

    public IEnumerable<AnalyzerResult> Analyze(AnalysisContext context)
    {
        if (context.Heap is not { } heap || context.Explorer is not { } explorer)
        {
            yield break;
        }

        // Cheap exit: strings can't waste more than they occupy.
        var strings = heap.Types.FirstOrDefault(t => t.Name == "System.String");
        if (strings is null || (strings.LiveSize ?? strings.Size) < MinWastedBytes)
        {
            yield break;
        }

        var index = explorer.Index;
        var stringType = index.Types.FindIndex(t => t.IsString);
        if (stringType < 0)
        {
            yield break;
        }

        var clr = context.Runtime.Heap;
        var stride = (int)Math.Max(1, strings.Live / MaxSampled);
        var groups = new Dictionary<(long Size, ulong Hash), (int Count, ulong Sample)>();
        var seen = 0L;
        for (var i = 0; i < index.Count; i++)
        {
            // Garbage strings (formatted log lines, request headers) cost nothing once collected.
            if (index.TypeIds[i] != stringType || !index.IsLive(i) || seen++ % stride != 0)
            {
                continue;
            }

            var text = clr.GetObject(index.Addresses[i], index.Types[stringType]).AsString(CompareChars);
            if (text is null)
            {
                continue;
            }

            // The sample moves on at each power of two, so it ends up a typical copy from deep in
            // the run rather than the first one, which is often the original (a literal or a constant).
            var key = (index.Sizes[i], Fnv(text + Ending(context.Runtime.DataTarget.DataReader, index.Addresses[i], text.Length)));
            groups[key] = groups.TryGetValue(key, out var g)
                ? (g.Count + 1, System.Numerics.BitOperations.IsPow2(g.Count + 1) ? index.Addresses[i] : g.Sample)
                : (1, index.Addresses[i]);
        }

        long wasted = 0;
        var repeated = 0;
        ((long Size, ulong Hash) Key, (int Count, ulong Sample) Value)? top = null;
        long topWaste = 0;
        foreach (var (key, value) in groups)
        {
            if (value.Count < 2)
            {
                continue;
            }

            // One copy is needed; the rest are waste. A sampled count stands for `stride` times as many.
            var waste = (((long)value.Count * stride) - 1) * key.Size;
            wasted += waste;
            repeated++;
            if (waste > topWaste)
            {
                topWaste = waste;
                top = (key, value);
            }
        }

        var heapBytes = heap.LiveBytes ?? heap.Overview.TotalBytes;
        var share = heapBytes == 0 ? 0 : (double)wasted / heapBytes;
        if (top is not { } worst || wasted < MinWastedBytes || share < MinShare)
        {
            yield break;
        }

        var copies = (long)worst.Value.Count * stride;
        var sample = clr.GetObject(worst.Value.Sample).AsString(CompareChars) ?? "";
        var holder = HeapOwner.FieldHolding(explorer, worst.Value.Sample);
        var severity = share >= 0.25 || wasted >= 256L * 1024 * 1024 ? Severity.Warning : Severity.Info;
        var confidence = stride > 1 ? Confidence.Medium : Confidence.High;
        var approx = stride > 1 ? "about " : "";
        yield return new AnalyzerResult(new Finding(
            "strings.duplicates", Name, severity, confidence,
            $"{approx}{Bytes(wasted)} of duplicate strings ({Percent(share)} of the heap)" + (holder is null ? "" : $", mostly in {Code(holder)}"),
            $"{Count(copies)} copies of \"{Clip(sample, 60)}\" · {Count(repeated)} distinct values repeated"
                + (stride > 1 ? $" · estimated from 1 string in {stride}" : ""),
            "The same text is stored over and over as separate string objects. Readers and deserializers create a new string for every value they read, so a column or property with few distinct values (a status, a category, a description) costs memory per row instead of once.",
            [
                holder is null
                    ? "Share one instance per distinct value where the strings are created: look them up in a small `Dictionary<string, string>` pool as they are read."
                    : $"Share one instance per distinct value where {Code(holder)} is filled: look each value up in a small `Dictionary<string, string>` pool as it is read.",
                "For a fixed set of values, store an enum or an ID instead of the text. `string.Intern` also works, but interned strings are never freed.",
                $"Open {Chip(EntityUri.Object(worst.Value.Sample))} and check its path to a GC root to see which collection holds the copies.",
            ],
            [Symptom.HighMemory],
            [
                EntityUri.ObjectRef(worst.Value.Sample, $"\"{Clip(sample, 40)}\"", $"one of {Count(copies)} copies · {Bytes(worst.Key.Size)} each"),
                EntityUri.TypeRef("System.String", "String", $"{Bytes(strings.LiveSize ?? strings.Size)} · {Count(strings.Live)} instances"),
            ],
            Scores.For(severity, confidence, share),
            FindingVisual.Heap));
    }

    /// <summary>The last characters of a string longer than what was read of it. Long texts often share an opening: XML, SQL, log lines.</summary>
    private static string Ending(IDataReader reader, ulong address, int alreadyRead)
    {
        // A string is its method table, an int length, then the characters.
        var lengthAt = address + (ulong)reader.PointerSize;
        var length = alreadyRead < CompareChars ? 0 : reader.Read<int>(lengthAt);
        if (length <= CompareChars)
        {
            return "";
        }

        var chars = new char[Math.Min(CompareChars, length - CompareChars)];
        reader.Read(lengthAt + sizeof(int) + ((ulong)(length - chars.Length) * sizeof(char)), System.Runtime.InteropServices.MemoryMarshal.AsBytes(chars.AsSpan()));
        return new string(chars);
    }

    private static ulong Fnv(string s)
    {
        var hash = 14695981039346656037UL;
        foreach (var c in s)
        {
            hash = (hash ^ c) * 1099511628211UL;
        }

        return hash;
    }
}
