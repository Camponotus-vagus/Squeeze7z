using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Squeeze7z;

public enum Mode { Fast, Smart, Normal, Good, Best, Ultra, Extreme, Extreme2 }

/// <summary>Everything that is kept between launches, in settings.json.</summary>
public sealed class AppSettings
{
    // Engine options. The defaults are those of the engine.
    public Mode Mode { get; set; } = Mode.Smart;
    public int LzmaDictionaryMB { get; set; } = 128;
    public int PpmdMemoryMB { get; set; } = 256;
    public int LzmaWordSize { get; set; } = 64;
    public int SamplingLevel { get; set; }
    public int SolidBlockSizeMB { get; set; }
    public int MinGroupKB { get; set; } = 64;
    public bool HybridGroups { get; set; } = true;
    public bool KeepMacOSMetadata { get; set; }
    public bool DisablePPMd { get; set; }
    public bool DisableBZip2 { get; set; }
    /// <summary>Null = no limit.</summary>
    public int? NoPPMdAboveMB { get; set; }
    public bool AllowModernFilters { get; set; } = true;
    public bool ParallelMediaBlocks { get; set; } = true;
    public int ConcurrentTrials { get; set; } = 2;
    /// <summary>0 = automatic.</summary>
    public int ThreadsPerTrial { get; set; }
    public bool LowCPU { get; set; }
    public bool KeepTempFiles { get; set; }
    public bool ReplaceOriginal { get; set; }
    /// <summary>Null = same folder as the source.</summary>
    public string? OutputDirectory { get; set; }

    /// <summary>A folder is searched for archives instead of being compressed.</summary>
    public bool ScanFoldersForArchives { get; set; }

    // State of the app, not touched by Reset to defaults.
    public bool BackupWarningDismissed { get; set; }
    public int TotalOptimized { get; set; }
    public long TotalSavedBytes { get; set; }
    public int LaunchCount { get; set; }
    /// <summary>Null until the user has answered.</summary>
    public bool? CheckForUpdates { get; set; }
    public DateTimeOffset? LastUpdateCheck { get; set; }
    public string? SkippedVersion { get; set; }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>A missing file, key or unusable value keeps the default.</summary>
    public static AppSettings Load(string file)
    {
        var settings = new AppSettings();
        JsonObject? root = null;
        try { root = JsonNode.Parse(File.ReadAllText(file)) as JsonObject; } catch (Exception) { }
        if (root is null) return settings;
        foreach (var property in typeof(AppSettings).GetProperties())
        {
            try
            {
                if (root[property.Name] is { } node)
                    property.SetValue(settings, node.Deserialize(property.PropertyType, Json));
            }
            catch (Exception) { }
        }
        settings.Clamp();
        return settings;
    }

    public void Save(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = $"{file}.{Environment.ProcessId}.tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void Clamp()
    {
        if (!Enum.IsDefined(Mode)) Mode = Mode.Smart;
        LzmaDictionaryMB = Math.Clamp(LzmaDictionaryMB, 16, 1536);
        PpmdMemoryMB = Math.Clamp(PpmdMemoryMB, 16, 2048);
        LzmaWordSize = Math.Clamp(LzmaWordSize, 32, 273);
        SamplingLevel = Math.Clamp(SamplingLevel, 0, 6);
        SolidBlockSizeMB = Math.Clamp(SolidBlockSizeMB, 0, 4096);
        MinGroupKB = Math.Clamp(MinGroupKB, 0, 16384);
        if (NoPPMdAboveMB is { } limit) NoPPMdAboveMB = Math.Clamp(limit, 1, 16384);
        ConcurrentTrials = Math.Clamp(ConcurrentTrials, 1, 8);
        ThreadsPerTrial = Math.Clamp(ThreadsPerTrial, 0, 64);
        if (string.IsNullOrWhiteSpace(OutputDirectory)) OutputDirectory = null;
    }

    /// <summary>Puts the engine options back to their defaults.</summary>
    public void ResetOptions()
    {
        var defaults = new AppSettings
        {
            ScanFoldersForArchives = ScanFoldersForArchives,
            BackupWarningDismissed = BackupWarningDismissed,
            TotalOptimized = TotalOptimized,
            TotalSavedBytes = TotalSavedBytes,
            LaunchCount = LaunchCount,
            CheckForUpdates = CheckForUpdates,
            LastUpdateCheck = LastUpdateCheck,
            SkippedVersion = SkippedVersion,
        };
        foreach (var property in typeof(AppSettings).GetProperties()) property.SetValue(this, property.GetValue(defaults));
    }

    /// <summary>The arguments of squeeze7z-cli for one job.</summary>
    public List<string> OptimizeArguments(string path)
    {
        List<string> a = ["optimize", "--events", "--cancel-on-stdin-close", "--mode", Mode.ToString().ToLowerInvariant()];
        void Number(string flag, int value) => a.AddRange([flag, value.ToString(CultureInfo.InvariantCulture)]);
        void Flag(string flag, bool on) { if (on) a.Add(flag); }

        Number("--sampling", SamplingLevel);
        Number("--dict", LzmaDictionaryMB);
        Number("--ppmd-mem", PpmdMemoryMB);
        Number("--word-size", LzmaWordSize);
        Number("--solid", SolidBlockSizeMB);
        Number("--min-group", MinGroupKB);
        Number("--trials", ConcurrentTrials);
        Number("--threads", ThreadsPerTrial);
        Flag("--no-ppmd", DisablePPMd);
        Flag("--no-bzip2", DisableBZip2);
        if (NoPPMdAboveMB is { } limit && !DisablePPMd) Number("--no-ppmd-above", limit);
        Flag("--no-hybrid", !HybridGroups);
        Flag("--keep-macosx", KeepMacOSMetadata);
        Flag("--no-modern-filters", !AllowModernFilters);
        Flag("--single-stream", !ParallelMediaBlocks);
        Flag("--low-cpu", LowCPU);
        Flag("--keep-temp", KeepTempFiles);
        if (ReplaceOriginal) a.Add("--replace");
        else if (OutputDirectory is { } directory) a.AddRange(["--out", directory]);
        a.Add(path);
        return a;
    }

    /// <summary>The arguments of `scan`, in as many calls as the length limit of a command line asks for.</summary>
    public static List<List<string>> ScanArguments(IEnumerable<string> paths, bool archivesInFolders)
    {
        var calls = new List<List<string>>();
        var length = 24_000;
        foreach (var path in paths)
        {
            if (length + path.Length + 3 > 24_000)
            {
                calls.Add(archivesInFolders ? ["scan", "--archives-in-folders"] : ["scan"]);
                length = 0;
            }
            calls[^1].Add(path);
            length += path.Length + 3;
        }
        return calls;
    }
}
