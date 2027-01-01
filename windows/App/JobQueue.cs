using System.Collections.ObjectModel;

namespace Squeeze7z;

/// <summary>The jobs and the loop that runs them one at a time. Used on the UI thread only.</summary>
public sealed class JobQueue(AppSettings settings, Action saveSettings)
{
    private CancellationTokenSource? cancel;
    private bool looping;

    public ObservableCollection<Job> Jobs { get; } = [];
    /// <summary>True between Start and the moment the queue drains or Stop is pressed.</summary>
    public bool IsActive { get; private set; }
    public bool IsScanning => scans > 0;
    public int SessionOptimized { get; private set; }
    public long SessionSavedBytes { get; private set; }

    private int scans;

    /// <summary>Something the toolbar or the footer shows has changed.</summary>
    public event Action? Changed;
    /// <summary>The queue has run all its jobs.</summary>
    public event Action? Drained;

    public Job? Running => Jobs.FirstOrDefault(j => j.IsRunning);
    public int Pending => Jobs.Count(j => j.Status is JobStatus.Queued or JobStatus.Running);
    public bool CanStart => !IsActive && Jobs.Any(j => j.IsStartable);
    public bool CanStop => IsActive || Running is { CancelRequested: false };

    /// <summary>Adds archives and folders; returns what to tell the user, if anything.</summary>
    public async Task<string?> AddAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return null;
        ScanResult scan;
        scans++;
        Changed?.Invoke();
        try
        {
            // Without an engine the rows are added anyway, and fail with the reason when started.
            scan = Engine.IsInstalled
                ? await Engine.ScanAsync(paths, settings.ScanFoldersForArchives)
                : new ScanResult(paths.Select(p => new ScanItem(p, Directory.Exists(p), 0)).ToList(), 0);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"Nothing was added. {e.Message}";
        }
        finally
        {
            scans--;
            Changed?.Invoke();
        }
        var known = Jobs.Select(j => j.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var item in scan.Items)
        {
            var path = Path.TrimEndingDirectorySeparator(item.Path);
            if (!known.Add(path)) continue;
            Jobs.Add(new Job(path, item.IsFolder, item.Bytes));
            added++;
        }
        Changed?.Invoke();
        if (scan.Items.Count == 0)
            return settings.ScanFoldersForArchives
                ? "No supported archives found in the selected items."
                : "Nothing to add: the selected items are not archives or folders.";
        if (added == 0) return "The selected items are already in the queue.";
        return scan.Ignored switch
        {
            0 => null,
            1 => "1 item skipped: not an archive.",
            _ => $"{scan.Ignored} items skipped: not archives.",
        };
    }

    public async void Start()
    {
        foreach (var job in Jobs)
        {
            if (job.Status == JobStatus.Cancelled) job.Reset();
            // Still winding down after Stop: back to the queue as soon as it has stopped.
            else if (job is { IsRunning: true, CancelRequested: true }) job.RequeueAfterCancel = true;
        }
        IsActive = Jobs.Any(j => j.Status == JobStatus.Queued || j.RequeueAfterCancel);
        Changed?.Invoke();
        if (looping || !IsActive) return;
        looping = true;
        Native.KeepAwake(true);
        try
        {
            while (IsActive && Jobs.FirstOrDefault(j => j.Status == JobStatus.Queued) is { } next) await RunAsync(next);
        }
        finally
        {
            looping = false;
            Native.KeepAwake(false);
        }
        var drained = IsActive;
        IsActive = false;
        Changed?.Invoke();
        if (drained) Drained?.Invoke();
    }

    public void Stop()
    {
        IsActive = false;
        Running?.RequestCancel();
        cancel?.Cancel();
        Changed?.Invoke();
    }

    public async Task WaitUntilIdleAsync(TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (looping && DateTime.UtcNow < end) await Task.Delay(50);
    }

    private async Task RunAsync(Job job)
    {
        job.Begin(DateTime.UtcNow);
        Changed?.Invoke();
        EngineEvent outcome;
        using (cancel = new CancellationTokenSource())
        {
            outcome = await Engine.OptimizeAsync(settings.OptimizeArguments(job.FilePath),
                e => job.Apply(e, DateTime.UtcNow), cancel.Token);
        }
        cancel = null;
        var requeue = job.RequeueAfterCancel;
        job.RequeueAfterCancel = false;
        job.Finish(outcome, DateTime.UtcNow);
        if (job.Status == JobStatus.Cancelled && requeue && IsActive) job.Reset();
        // A folder stays where it is: the archive is a copy, so nothing was saved.
        if (outcome is ResultEvent { Optimized: true, Format: not "folder" } result)
        {
            SessionOptimized++;
            SessionSavedBytes += result.SavedBytes;
            settings.TotalOptimized++;
            settings.TotalSavedBytes += result.SavedBytes;
            saveSettings();
        }
        Changed?.Invoke();
    }

    /// <summary>Running jobs stay.</summary>
    public void Remove(IEnumerable<Job> jobs)
    {
        foreach (var job in jobs.Where(j => !j.IsRunning).ToList()) Jobs.Remove(job);
        Changed?.Invoke();
    }

    public void ClearFinished() => Remove(Jobs.Where(j => j.IsFinished));

    /// <summary>Failed and no-gain jobs go back to the queue, and run when it is (or gets) started.</summary>
    public void Retry(IEnumerable<Job> jobs)
    {
        foreach (var job in jobs.Where(j => j.CanRetry).ToList()) job.Reset();
        Changed?.Invoke();
    }
}
