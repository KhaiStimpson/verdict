using DumpDebugger.Analysis.Frames;
using DumpDebugger.Analysis.Heap;
using DumpDebugger.Core.Contracts;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>LOH fragmentation: lots of free space between live large objects that the GC won't compact by default.</summary>
public sealed class LohFragmentationAnalyzer : IFindingAnalyzer
{
    private const long MinLohBytes = 64L * 1024 * 1024;

    public string Name => "loh-fragmentation";

    public AnalyzerStage Stage => AnalyzerStage.Heap;

    public IEnumerable<AnalyzerResult> Analyze(AnalysisContext context)
    {
        if (context.Heap is not { } heap)
        {
            yield break;
        }

        long total = heap.LohBytes + heap.LohFreeBytes;
        double share = total == 0 ? 0 : (double)heap.LohFreeBytes / total;
        if (total < MinLohBytes || share < 0.25)
        {
            yield break;
        }

        Severity severity = share >= 0.4 ? Severity.Warning : Severity.Info;
        List<TypeAggregate> topTypes = heap.Types.Where(t => t.LohSize > 0).OrderByDescending(t => t.LohSize).Take(3).ToList();
        yield return new AnalyzerResult(new Finding(
            "loh.fragmentation", Name, severity, Confidence.High,
            $"Large Object Heap is {Percent(share)} free space (fragmented)",
            $"{Bytes(heap.LohFreeBytes)} free between {Bytes(heap.LohBytes)} of live large objects",
            "Objects of 85 KB or more go on the Large Object Heap, which the GC doesn't compact by default. When large buffers are allocated and dropped in mixed order, the gaps they leave are often too small or badly placed for the next allocation, so the process holds memory it isn't using.",
            [
                "Reuse large buffers instead of allocating new ones: `ArrayPool<byte>.Shared`, or `RecyclableMemoryStream` for streams.",
                "Keep buffers under 85 KB where you can (chunk large payloads).",
                "As a stopgap, set `GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce` before a full GC to compact it once.",
            ],
            [Symptom.HighMemory],
            topTypes.Select(t => EntityUri.TypeRef(t.Name, FrameClassifier.ShortTypeName(t.Name), $"{Bytes(t.LohSize)} on the LOH")).ToList(),
            Scores.For(severity, Confidence.High, share),
            FindingVisual.Heap));
    }
}
