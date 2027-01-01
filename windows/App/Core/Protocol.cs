using System.Text.Json;

namespace Squeeze7z;

public abstract record EngineEvent;
public sealed record PhaseEvent(string Name) : EngineEvent;
public sealed record TrialsEvent(int Done, int Total) : EngineEvent;
public sealed record LogEvent(string Message) : EngineEvent;
public sealed record StepEvent(string Step, string Name, double Fraction, int? FilesDone, int? FilesTotal,
    string? CurrentFile, double? EstimatedSaving) : EngineEvent;
public sealed record ErrorEvent(string Code, string Message) : EngineEvent;
public sealed record ResultEvent(bool Optimized, string? Output, string Format, long OriginalBytes, long OptimizedBytes,
    long SavedBytes, double Seconds, string Strategy, int TrialCount, IReadOnlyList<GroupInfo> Groups) : EngineEvent;
public sealed record GroupInfo(string Id, string Category, int Files, long Bytes, string Method);

public sealed record ScanItem(string Path, bool IsFolder, long Bytes);
public sealed record ScanResult(IReadOnlyList<ScanItem> Items, int Ignored);

/// <summary>The JSON lines of squeeze7z-cli. Unknown events and keys are ignored.</summary>
public static class Protocol
{
    /// <summary>Null for a line that is not a known event.</summary>
    public static EngineEvent? ParseEvent(string line)
    {
        using var document = ParseObject(line);
        if (document is null) return null;
        var e = document.RootElement;
        switch (Text(e, "event"))
        {
            case "phase":
                return new PhaseEvent(Text(e, "name") ?? Text(e, "phase") ?? "Working");
            case "trials":
                return new TrialsEvent(Int(e, "done") ?? 0, Int(e, "total") ?? 0);
            case "log":
                return new LogEvent(Text(e, "message") ?? "");
            case "step":
                var step = Text(e, "step") ?? "";
                return new StepEvent(step, Text(e, "name") ?? step, Math.Clamp(Number(e, "fraction") ?? 0, 0, 1),
                    Int(e, "filesDone"), Int(e, "filesTotal"), Text(e, "currentFile"), Number(e, "estimatedSaving"));
            case "error":
                return new ErrorEvent(Text(e, "code") ?? "failed", Text(e, "message") ?? "Unknown error.");
            case "result":
                var groups = new List<GroupInfo>();
                foreach (var g in Array(e, "groups"))
                    groups.Add(new GroupInfo(Text(g, "id") ?? "?", Text(g, "category") ?? "", Int(g, "files") ?? 0,
                        Long(g, "bytes") ?? 0, Text(g, "method") ?? ""));
                long original = Long(e, "originalBytes") ?? 0, optimized = Long(e, "optimizedBytes") ?? 0;
                return new ResultEvent(Text(e, "outcome") == "optimized", Text(e, "output"), Text(e, "format") ?? "?",
                    original, optimized, Long(e, "savedBytes") ?? original - optimized, Number(e, "seconds") ?? 0,
                    Text(e, "strategy") ?? "", Int(e, "trialCount") ?? 0, groups);
            default:
                return null;
        }
    }

    /// <summary>Null when the line is not the answer of `scan`.</summary>
    public static ScanResult? ParseScan(string line)
    {
        using var document = ParseObject(line);
        if (document is null || !document.RootElement.TryGetProperty("items", out _)) return null;
        var items = new List<ScanItem>();
        foreach (var item in Array(document.RootElement, "items"))
            if (Text(item, "path") is { Length: > 0 } path)
                items.Add(new ScanItem(path, Text(item, "kind") == "folder", Long(item, "bytes") ?? 0));
        return new ScanResult(items, Int(document.RootElement, "ignored") ?? 0);
    }

    private static JsonDocument? ParseObject(string line)
    {
        line = line.Trim('\uFEFF', ' ', '\t', '\r', '\n');
        if (!line.StartsWith('{')) return null;
        try { return JsonDocument.Parse(line); } catch (JsonException) { return null; }
    }

    private static string? Text(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static double? Number(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetDouble(out var d) ? d : null;

    private static long? Long(JsonElement e, string key) =>
        Number(e, key) is { } d && Math.Abs(d) < 9e18 ? (long)d : null;

    private static int? Int(JsonElement e, string key) =>
        Long(e, key) is { } n ? (int)Math.Clamp(n, int.MinValue, int.MaxValue) : null;

    private static IEnumerable<JsonElement> Array(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();
}
