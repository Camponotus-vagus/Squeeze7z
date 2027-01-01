using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Squeeze7z;

// Not records: the code generated for x:DataType assigns every property that has an init accessor.
public sealed partial class ReportRow(string label, string value)
{
    public string Label { get; } = label;
    public string Value { get; } = value;
}

public sealed partial class GroupRow(string title, string category, string files, string size, string method)
{
    public string Title { get; } = title;
    public string Category { get; } = category;
    public string Files { get; } = files;
    public string Size { get; } = size;
    public string Method { get; } = method;
}

/// <summary>What was done to one job: summary, method of each group of files, log.</summary>
public sealed partial class ReportDialog : ContentDialog
{
    public Job Job { get; }
    public List<ReportRow> Summary { get; }
    public List<GroupRow> Groups { get; } = [];
    public bool HasGroups => Groups.Count > 0;
    public string LogTitle => $"Log ({Job.Log.Count} lines)";
    public string LogText { get; }

    public ReportDialog(Job job)
    {
        Job = job;
        // A TextBox breaks lines at \r.
        LogText = job.Log.Count == 0 ? "No log output." : string.Join("\r\n", job.Log);
        Summary = [new("Source", job.FilePath), new("Status", job.IsFailed ? "Failed" : job.StatusText)];
        if (job.Result is { } r)
        {
            Summary.AddRange([
                new("Outcome", r.Optimized ? "Optimized" : "No gain (source untouched)"),
                new("Source format", r.Format),
                new("Original", Fmt.Bytes(r.OriginalBytes)),
                new("Best archive", Fmt.Bytes(r.OptimizedBytes))]);
            if (r.Optimized) Summary.Add(new("Saved", Fmt.Saved(r.SavedBytes, r.OriginalBytes)));
            Summary.AddRange([
                new("Strategy", r.Strategy switch
                {
                    "per-group" => "Per-group methods",
                    "hybrid" => "Hybrid (one block per file family where smaller)",
                    _ => r.Strategy,
                }),
                new("Trials", r.TrialCount.ToString()),
                new("Duration", Fmt.Duration(r.Seconds))]);
            if (r.Output is { } output) Summary.Add(new("Output", output));
            foreach (var g in r.Groups)
                Groups.Add(new(GroupTitle(g.Id), g.Category, $"{g.Files:N0} {(g.Files == 1 ? "file" : "files")}",
                    Fmt.Bytes(g.Bytes), g.Method));
        }
        InitializeComponent();
        Title = job.Name;
    }

    /// <summary>".txt" for "ext:txt", "compressed (merged)" for "cat:compressed".</summary>
    private static string GroupTitle(string id) => id.Split(':', 2) switch
    {
        ["ext", var name] => "." + name,
        ["cat", var name] => name + " (merged)",
        ["fam", var name] => name + " (family)",
        ["smart", var name] => name,
        _ => id,
    };

    private void CopyLog_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true; // stay open
        var package = new DataPackage();
        package.SetText(LogText);
        Clipboard.SetContent(package);
        PrimaryButtonText = "Copied";
    }

    private void Show_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        Native.ShowInExplorer(Job.Result?.Output ?? Job.FilePath);
    }
}
