using System.ComponentModel;
using System.Globalization;

namespace Squeeze7z;

public enum JobStatus { Queued, Running, Done, NoGain, Failed, Cancelled }

/// <summary>One archive or folder in the queue, with the texts its row shows. Used on the UI thread only.</summary>
public sealed partial class Job(string path, bool isFolder, long bytes) : INotifyPropertyChanged
{
    private const int MaxLogLines = 5000;
    private static readonly PropertyChangedEventArgs Everything = new(string.Empty);

    public event PropertyChangedEventHandler? PropertyChanged;

    public string FilePath { get; } = path;
    public long OriginalBytes { get; private set; } = bytes;
    public JobStatus Status { get; private set; }
    public ResultEvent? Result { get; private set; }
    public string? ErrorMessage { get; private set; }
    public List<string> Log { get; } = [];
    /// <summary>Set by Stop while the engine is still winding down.</summary>
    public bool CancelRequested { get; private set; }
    /// <summary>Start was pressed while the job was winding down after Stop: run it again once it has stopped.</summary>
    public bool RequeueAfterCancel { get; set; }

    private string? phase;
    private StepEvent? step;
    private TrialsEvent? trials;
    private DateTime startedAt;
    private DateTime? finishedAt;
    private DateTime stepStartedAt;
    // Seconds left in the step as last estimated, and when.
    private double? stepRemaining;
    private DateTime stepRemainingAt;

    public bool IsFinished => Status is JobStatus.Done or JobStatus.NoGain or JobStatus.Failed or JobStatus.Cancelled;
    public bool IsStartable => Status is JobStatus.Queued or JobStatus.Cancelled || (IsRunning && CancelRequested);
    public bool CanRetry => Status is JobStatus.Failed or JobStatus.NoGain;

    // MARK: changes

    public void Begin(DateTime now)
    {
        Reset();
        Status = JobStatus.Running;
        startedAt = now;
        Refresh();
    }

    public void Reset()
    {
        Status = JobStatus.Queued;
        Result = null;
        ErrorMessage = null;
        CancelRequested = RequeueAfterCancel = false;
        phase = null;
        trials = null;
        finishedAt = null;
        ClearStep();
        Log.Clear();
        Refresh();
    }

    public void RequestCancel()
    {
        CancelRequested = true;
        Refresh();
    }

    public void Apply(EngineEvent e, DateTime now)
    {
        switch (e)
        {
            case PhaseEvent p:
                phase = p.Name;
                ClearStep();
                AppendLog($"Phase: {p.Name}");
                break;
            case TrialsEvent t:
                trials = t;
                break;
            case LogEvent l:
                AppendLog(l.Message);
                return; // no row shows the log
            case StepEvent s:
                UpdateStep(s, now);
                break;
        }
        Refresh();
    }

    /// <summary>Ends the run with a <see cref="ResultEvent"/> or an <see cref="ErrorEvent"/>.</summary>
    public void Finish(EngineEvent outcome, DateTime now)
    {
        finishedAt = now;
        phase = null;
        ClearStep();
        switch (outcome)
        {
            case ResultEvent r:
                Result = r;
                if (r.OriginalBytes > 0) OriginalBytes = r.OriginalBytes;
                Status = r.Optimized ? JobStatus.Done : JobStatus.NoGain;
                AppendLog(r.Optimized
                    ? $"Saved {Fmt.Saved(r.SavedBytes, r.OriginalBytes)} using {r.Strategy}."
                    : "No gain: the optimized archive was not smaller. Source left untouched.");
                break;
            case ErrorEvent { Code: "cancelled" }:
                Status = JobStatus.Cancelled;
                AppendLog("Cancelled.");
                break;
            case ErrorEvent error:
                Status = JobStatus.Failed;
                ErrorMessage = error.Message;
                AppendLog($"Failed: {error.Message}");
                break;
        }
        Refresh();
    }

    /// <summary>Redraws the row; also called every second while the job runs.</summary>
    public void Refresh() => PropertyChanged?.Invoke(this, Everything);

    private void AppendLog(string line)
    {
        Log.Add(line);
        if (Log.Count > MaxLogLines) Log.RemoveRange(0, Log.Count - MaxLogLines);
    }

    private void UpdateStep(StepEvent s, DateTime now)
    {
        if (step?.Step != s.Step)
        {
            stepStartedAt = now;
            stepRemaining = null;
        }
        step = s;
        var elapsed = (now - stepStartedAt).TotalSeconds;
        // Too early, the rate says little: wait for 2% of the step and 8 seconds.
        if (s.Fraction < 0.02 || s.Fraction >= 1 || elapsed < 8) return;
        var measured = elapsed * (1 - s.Fraction) / s.Fraction;
        // Smoothed against the previous estimate, carried forward to now.
        stepRemaining = Remaining(now) is { } previous ? 0.7 * previous + 0.3 * measured : measured;
        stepRemainingAt = now;
    }

    /// <summary>Seconds left in the current step, once there is enough of it to tell.</summary>
    public double? Remaining(DateTime now) =>
        stepRemaining is { } left ? Math.Max(0, left - (now - stepRemainingAt).TotalSeconds) : null;

    private void ClearStep()
    {
        step = null;
        stepRemaining = null;
    }

    // MARK: texts of the row

    public string Name { get; } = Path.GetFileName(path) is { Length: > 0 } name ? name : path;
    public string Glyph { get; } = isFolder ? "\uE8B7" : "\uF012";
    public string Format => (Result?.Format ?? (isFolder ? "folder" : GuessFormat(Name))).ToUpperInvariant();
    public string OriginalText => OriginalBytes > 0 ? Fmt.Bytes(OriginalBytes) : "-";
    public string OptimizedText => Result is { } r ? Fmt.Bytes(r.OptimizedBytes) : "-";
    public string SavedText => IsDone && Result is { } r ? Fmt.Saved(r.SavedBytes, r.OriginalBytes) : "";
    /// <summary>A live estimate. Below zero would only mean "no gain", so 0% says it plainly.</summary>
    public string EstimateText => IsActive && step?.EstimatedSaving is { } saving
        ? "≈ " + Fmt.Percent(Math.Max(0, saving)) : IsDone ? "" : "-";

    public string TimeText => Status == JobStatus.Queued ? "-"
        : Fmt.Duration(Result?.Seconds ?? ((finishedAt ?? DateTime.UtcNow) - startedAt).TotalSeconds);

    public bool IsRunning => Status == JobStatus.Running;
    public bool IsNotRunning => !IsRunning;
    public bool IsDone => Status == JobStatus.Done;
    public bool IsFailed => Status == JobStatus.Failed;
    public bool IsNeutral => Status is JobStatus.Queued or JobStatus.NoGain or JobStatus.Cancelled;
    private bool IsActive => IsRunning && !CancelRequested;

    public string NeutralGlyph => Status switch
    {
        JobStatus.Queued => "\uE823",    // clock
        JobStatus.Cancelled => "\uE711", // cross
        _ => "\uE946",                   // info
    };

    public string StatusText => Status switch
    {
        JobStatus.Queued => "Queued",
        JobStatus.Done => "Optimized",
        JobStatus.NoGain => "No gain",
        JobStatus.Failed => $"Failed: {ErrorMessage}",
        JobStatus.Cancelled => "Cancelled",
        _ when CancelRequested => "Stopping…",
        _ when step is not null => $"{Fmt.Percent(step.Fraction, 0)} · {step.Name}",
        _ when trials is { Total: > 0 } => $"{phase ?? "Trials"} · trial {trials.Done}/{trials.Total}",
        _ => phase ?? "Starting",
    };

    public bool IsIndeterminate => IsRunning && (CancelRequested || (step is null && trials is not { Total: > 0 }));
    public double Progress => !IsActive ? 0 : step?.Fraction
        ?? (trials is { Total: > 0 } t ? Math.Clamp((double)t.Done / t.Total, 0, 1) : 0);

    /// <summary>"1,234/20,535 files · about 12 min left"</summary>
    public string DetailText
    {
        get
        {
            if (!IsActive || step is null) return "";
            var files = step.FilesTotal is > 0 and { } total
                ? string.Create(CultureInfo.CurrentCulture, $"{Math.Min(step.FilesDone ?? 0, total):N0}/{total:N0} files · ") : "";
            return files + (Remaining(DateTime.UtcNow) is { } left ? Fmt.Remaining(left) : "estimating time…");
        }
    }

    /// <summary>The file being worked on, without its folders.</summary>
    public string CurrentFile => IsActive && step?.CurrentFile is { } file ? file[(file.LastIndexOfAny(['/', '\\']) + 1)..] : "";
    public bool HasCurrentFile => CurrentFile.Length > 0;

    public string StatusHelp => !IsActive || step is null ? StatusText
        : $"{step.Name}: {Fmt.Percent(step.Fraction)} of this step"
          + (step.CurrentFile is { } file ? $"\nNow: {file}" : "")
          + "\nThe time left is for this step; verification follows the compression.";

    /// <summary>What a screen reader says for the row.</summary>
    public string AccessibleName => $"{Name}, {Format}, {OriginalText}, {StatusText}"
        + (SavedText.Length > 0 ? $", saved {SavedText}" : "");

    public override string ToString() => AccessibleName;

    private static string GuessFormat(string name)
    {
        name = name.ToLowerInvariant();
        // Volumes: "x.7z.001", "x.part1.rar".
        var extension = Path.GetExtension(name);
        if (extension.Length > 1 && extension.Skip(1).All(char.IsAsciiDigit)) name = Path.GetFileNameWithoutExtension(name);
        if (name.EndsWith(".tar.gz") || name.EndsWith(".tgz")) return "TGZ";
        extension = Path.GetExtension(name).TrimStart('.');
        return extension.Length > 0 ? extension : "?";
    }
}
