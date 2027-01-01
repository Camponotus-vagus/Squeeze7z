using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Squeeze7z;

/// <summary>The settings page, built in code: every row is a label, a control and how to read and write its value.</summary>
public sealed class SettingsView
{
    private readonly AppSettings settings;
    private readonly Action save;
    private readonly StackPanel page = new() { MaxWidth = 760, Margin = new Thickness(24, 8, 24, 32), Spacing = 6 };
    /// <summary>Brings every row in line with the settings.</summary>
    private readonly List<Action> refreshers = [];
    private bool refreshing;

    public UIElement Content => page;

    public SettingsView(AppSettings settings, Action save, Func<Task<string?>> pickFolder, Updater updater)
    {
        this.settings = settings;
        this.save = save;
        var s = settings;

        Header("Output");
        Choice("Result", ["New file (_optimized.7z)", "Replace original (move to Recycle Bin)"],
            () => s.ReplaceOriginal ? 1 : 0, i => s.ReplaceOriginal = i == 1);
        var outputFolder = new TextBlock { Style = Resource("HintTextStyle"), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, MaxWidth = 320 };
        var choose = Button("Choose…", async () =>
        {
            if (await pickFolder() is { } folder) Change(() => s.OutputDirectory = folder);
        });
        var sameFolder = Button("Reset", () => Change(() => s.OutputDirectory = null));
        Row("Output folder", Line(outputFolder, choose, sameFolder));
        refreshers.Add(() =>
        {
            outputFolder.Text = s.OutputDirectory ?? "Same folder as the source";
            ToolTipService.SetToolTip(outputFolder, outputFolder.Text);
            sameFolder.Visibility = Show(s.OutputDirectory is not null);
            choose.IsEnabled = sameFolder.IsEnabled = !s.ReplaceOriginal;
        });
        Hint(() => s.ReplaceOriginal
            ? "The source archive is moved to the Recycle Bin only after the new archive has been verified. Folders are not replaced."
            : "");

        Header("Folders");
        Choice("When adding a folder", ["Compress the folder", "Optimize the archives inside it"],
            () => s.ScanFoldersForArchives ? 1 : 0, i => s.ScanFoldersForArchives = i == 1);
        Hint(() => s.ScanFoldersForArchives
            ? "Folders are searched recursively for archives; files ending in _optimized.7z are skipped."
            : "A folder becomes one 7z named after it, next to the folder or in the output folder. The folder itself is never moved to the Recycle Bin.");

        Header("Safety");
        Toggle("Verify result (test + file-by-file CRC comparison)", () => true, _ => { }, () => false);
        Toggle("Keep temporary files (debugging)", () => s.KeepTempFiles, v => s.KeepTempFiles = v);

        Header("Compression");
        Choice("Mode", Enum.GetValues<Mode>().Select(ModeName), () => (int)s.Mode, i => s.Mode = (Mode)i);
        Hint(() => ModeHint(s.Mode));
        Number("LZMA dictionary (MB)", 16, 1536, 16, () => s.LzmaDictionaryMB, v => s.LzmaDictionaryMB = v);
        Number("PPMd memory (MB)", 16, 2048, 16, () => s.PpmdMemoryMB, v => s.PpmdMemoryMB = v);
        Number("LZMA word size", 32, 273, 1, () => s.LzmaWordSize, v => s.LzmaWordSize = v);
        Choice("Sampling level", Enumerable.Range(0, 7).Select(n =>
                n == 0 ? "0 (trials on full data)" : $"{n} (sample up to {n * 5} MB per group)"),
            () => s.SamplingLevel, i => s.SamplingLevel = i);
        Number("Solid block size (MB, 0 = unlimited)", 0, 4096, 16, () => s.SolidBlockSizeMB, v => s.SolidBlockSizeMB = v);
        Number("Merge groups smaller than (KiB)", 0, 16384, 16, () => s.MinGroupKB, v => s.MinGroupKB = v);
        Toggle("Hybrid groups (one solid block per file family when smaller)", () => s.HybridGroups, v => s.HybridGroups = v);
        Toggle("Keep __MACOSX metadata folders from zip files", () => s.KeepMacOSMetadata, v => s.KeepMacOSMetadata = v,
            help: "Zip files made on a Mac often hold this folder. It has Finder tags and other attributes that only macOS uses.");

        Header("Method filters");
        Toggle("Disable PPMd", () => s.DisablePPMd, v => s.DisablePPMd = v);
        Toggle("Disable BZip2", () => s.DisableBZip2, v => s.DisableBZip2 = v);
        Toggle("Skip PPMd for large groups", () => s.NoPPMdAboveMB is not null, v => s.NoPPMdAboveMB = v ? s.NoPPMdAboveMB ?? 256 : null,
            () => !s.DisablePPMd);
        Number("No PPMd above (MB)", 1, 16384, 16, () => s.NoPPMdAboveMB ?? 256,
            v => { if (s.NoPPMdAboveMB is not null) s.NoPPMdAboveMB = v; },
            () => s.NoPPMdAboveMB is not null && !s.DisablePPMd);
        Toggle("Use ARM64/RISC-V filters for executables", () => s.AllowModernFilters, v => s.AllowModernFilters = v,
            help: "On: smaller archives of ARM64 programs, readable by 7-Zip 23 or later. Off: readable by older 7-Zip and p7zip.");
        Toggle("Compress photos, videos and zips on all cores", () => s.ParallelMediaBlocks, v => s.ParallelMediaBlocks = v,
            help: "Fast and Smart modes. Several times faster on folders of photos and videos, a few KB larger at most.");

        Header("Performance");
        Number("Concurrent trials per archive", 1, 8, 1, () => s.ConcurrentTrials, v => s.ConcurrentTrials = v, () => !s.LowCPU);
        Number("Threads per trial (0 = automatic)", 0, 64, 1, () => s.ThreadsPerTrial, v => s.ThreadsPerTrial = v, () => !s.LowCPU);
        Toggle("Low CPU usage", () => s.LowCPU, v => s.LowCPU = v, help: "One thread, one trial at a time.");
        Hint(MemoryHint);

        Header("Updates");
        Toggle("Check for updates automatically", () => s.CheckForUpdates == true, v => s.CheckForUpdates = v);
        var lastCheck = new TextBlock { Style = Resource("HintTextStyle"), VerticalAlignment = VerticalAlignment.Center };
        Row($"Squeeze7z {Program.Version}", Line(lastCheck, Button("Check now", async () =>
        {
            lastCheck.Text = "Checking…";
            await updater.CheckNowAsync();
            Refresh();
        })));
        refreshers.Add(() => lastCheck.Text = s.LastUpdateCheck is { } date
            ? $"Last check: {date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}" : "Never checked");

        Header("About");
        Row("All settings", Button("Reset to defaults", () => Change(s.ResetOptions)));
        var about = new StackPanel { Spacing = 8 };
        about.Children.Add(new TextBlock { Style = Resource("BodyStrongTextBlockStyle"), Text = $"Squeeze7z {Program.Version}" });
        about.Children.Add(new TextBlock
        {
            Style = Resource("SecondaryTextStyle"),
            Text = "Repacks archives into standard 7z, choosing the best compression method for each file type, and keeps the result only if it is smaller.\n\n"
                + "The idea is inspired by Ultra7z Archive Optimizer. Squeeze7z is an independent implementation and shares no code or branding with it.\n\n"
                + "7-Zip Copyright (C) 1999-2026 Igor Pavlov. 7-Zip is distributed under the GNU LGPL, with the unRAR restriction: the unRAR code may not be used to re-create the RAR compression algorithm.",
        });
        var links = Line(
            Link("Squeeze7z on GitHub", () => Native.Open(UpdateFeed.Project)),
            Link("7-Zip", () => Native.Open("https://www.7-zip.org")),
            Link("7-Zip license", () => Native.Open(Engine.LicenseFile)));
        links.Margin = new Thickness(-12, 0, 0, 0);
        about.Children.Add(links);
        page.Children.Add(new Border { Style = Resource("CardStyle"), Child = about });
    }

    public void Refresh()
    {
        refreshing = true;
        foreach (var refresh in refreshers) refresh();
        refreshing = false;
    }

    /// <summary>Applies an edit made by the user. Ignored while the controls are being filled.</summary>
    private void Change(Action edit)
    {
        if (refreshing) return;
        edit();
        save();
        Refresh();
    }

    // MARK: rows

    private static Style Resource(string key) => (Style)Application.Current.Resources[key];
    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void Header(string text) => page.Children.Add(new TextBlock
    {
        Text = text,
        Style = Resource("BodyStrongTextBlockStyle"),
        Margin = new Thickness(0, page.Children.Count == 0 ? 0 : 18, 0, 2),
    });

    private void Hint(Func<string> text)
    {
        var hint = new TextBlock { Style = Resource("HintTextStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 4, 0) };
        page.Children.Add(hint);
        refreshers.Add(() =>
        {
            hint.Text = text();
            hint.Visibility = Show(hint.Text.Length > 0);
        });
    }

    private void Row(string title, FrameworkElement control, string? help = null, Func<bool>? enabled = null)
    {
        control.VerticalAlignment = VerticalAlignment.Center;
        if (control is not Microsoft.UI.Xaml.Controls.Button) AutomationProperties.SetName(control, title);
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (help is not null) label.Children.Add(new TextBlock { Text = help, Style = Resource("HintTextStyle") });
        var grid = new Grid { ColumnSpacing = 16, MinHeight = 40 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(control, 1);
        grid.Children.Add(label);
        grid.Children.Add(control);
        page.Children.Add(new Border { Style = Resource("CardStyle"), Child = grid });
        if (enabled is not null && control is Control c) refreshers.Add(() => c.IsEnabled = enabled());
    }

    private void Toggle(string title, Func<bool> get, Action<bool> set, Func<bool>? enabled = null, string? help = null)
    {
        // Without texts and the width kept for them, the switch sits at the right edge.
        var control = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0 };
        control.Toggled += (_, _) => Change(() => set(control.IsOn));
        refreshers.Add(() => control.IsOn = get());
        Row(title, control, help, enabled);
    }

    private void Choice(string title, IEnumerable<string> options, Func<int> get, Action<int> set)
    {
        var control = new ComboBox { MinWidth = 220 };
        foreach (var option in options) control.Items.Add(option);
        control.SelectionChanged += (_, _) => { if (control.SelectedIndex >= 0) Change(() => set(control.SelectedIndex)); };
        refreshers.Add(() => control.SelectedIndex = get());
        Row(title, control);
    }

    private void Number(string title, int min, int max, int step, Func<int> get, Action<int> set, Func<bool>? enabled = null)
    {
        var control = new NumberBox
        {
            Minimum = min,
            Maximum = max,
            SmallChange = step,
            LargeChange = step * 4,
            Width = 150,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };
        control.ValueChanged += (_, e) => Change(() =>
        {
            // An emptied box gives NaN: the old value comes back.
            if (!double.IsNaN(e.NewValue)) set(Math.Clamp((int)Math.Round(e.NewValue), min, max));
        });
        refreshers.Add(() => { if (control.Value != get()) control.Value = get(); });
        Row(title, control, null, enabled);
    }

    private static Button Button(string text, Action action)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => action();
        return button;
    }

    private static HyperlinkButton Link(string text, Action action)
    {
        var link = new HyperlinkButton { Content = text };
        link.Click += (_, _) => action();
        return link;
    }

    private static StackPanel Line(params FrameworkElement[] items)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var item in items) line.Children.Add(item);
        return line;
    }

    // MARK: texts

    public static string ModeName(Mode mode) => mode == Mode.Extreme2 ? "Extreme 2" : mode.ToString();

    private static string ModeHint(Mode mode) => mode switch
    {
        Mode.Fast => "Whole archive with one LZMA2 pass. No per-group trials.",
        Mode.Smart => "About 7-Zip -mx9 speed and size, plus PPMd for the text files when there are enough of them. No trials.",
        Mode.Normal => "LZMA2 and PPMd per file group.",
        Mode.Good => "Adds LZMA, delta and executable filters, whole-archive baseline.",
        Mode.Best => "Adds more PPMd orders, BZip2 and LZMA variants.",
        Mode.Ultra => "Adds wider delta, Deflate64 and match-finder variants.",
        Mode.Extreme => "Adds LZMA parameter sweeps for binary data.",
        _ => "Exhaustive sweeps. Very slow.",
    };

    private string MemoryHint()
    {
        // LZMA with bt4 needs roughly 11.5x the dictionary size per compressor.
        var peak = (long)(settings.LzmaDictionaryMB * 11.5 * (settings.LowCPU ? 1 : settings.ConcurrentTrials) * 1_048_576);
        var installed = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var text = $"Worst-case LZMA memory: about {Fmt.Bytes(peak)} (dictionary × concurrent trials). This PC has {Fmt.Bytes(installed)}.";
        return peak > installed / 2 ? text + " Consider lowering the dictionary or the trials." : text;
    }
}
