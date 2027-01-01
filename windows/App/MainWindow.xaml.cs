using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;

namespace Squeeze7z;

public sealed partial class MainWindow : Window
{
    private static readonly string SettingsFile = Path.Combine(Program.DataFolder, "settings.json");

    private readonly AppSettings settings = AppSettings.Load(SettingsFile);
    private readonly JobQueue queue;
    private readonly Updater updater;
    private readonly nint handle;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer noticeTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly SemaphoreSlim dialogGate = new(1);
    private ContentDialog? openDialog;
    private SettingsView? settingsView;
    private bool closing, mayClose;

    private static bool IsScreenshotRun => Program.Options.Screenshot is not null;

    public MainWindow()
    {
        queue = new JobQueue(settings, SaveSettings);
        updater = new Updater(settings, SaveSettings, ShowDialogAsync, () => queue.IsActive || queue.Running is not null, CloseForUpdate);
        InitializeComponent();
        handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        SetSize();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        AppWindow.Closing += AppWindow_Closing;

        JobList.ItemsSource = queue.Jobs;
        foreach (var mode in Enum.GetValues<Mode>()) ModeBox.Items.Add(SettingsView.ModeName(mode));
        EngineBar.IsOpen = !Engine.IsInstalled;
        BackupBar.IsOpen = !settings.BackupWarningDismissed && !IsScreenshotRun;
        queue.Changed += Refresh;
        queue.Drained += () => { if (!IsScreenshotRun) Native.RequestAttention(handle); };
        // The elapsed time and the time left move between two events of the engine.
        clock.Tick += (_, _) => queue.Running?.Refresh();
        clock.Start();
        noticeTimer.Tick += (_, _) => { noticeTimer.Stop(); NoticeBar.IsOpen = false; };
        Refresh();
    }

    private void SetSize()
    {
        var scale = Native.Scale(handle);
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        AppWindow.Resize(new SizeInt32(Math.Min((int)(1120 * scale), area.Width), Math.Min((int)(680 * scale), area.Height)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min((int)(960 * scale), area.Width);
            presenter.PreferredMinimumHeight = Math.Min((int)(480 * scale), area.Height);
        }
    }

    private void SaveSettings() => settings.Save(SettingsFile);

    private async void Root_Loaded(object sender, RoutedEventArgs e)
    {
        var options = Program.Options;
        await LoadIconAsync();
        var notice = await queue.AddAsync(options.Paths);
        if (notice is not null) ShowNotice(notice);
        if (options.Start) queue.Start();
        if (options.Screenshot is { } file)
        {
            await TakeScreenshotAsync(file, options);
            return;
        }
        settings.LaunchCount++;
        SaveSettings();
        await updater.RunAutomaticallyAsync();
    }

    /// <summary>The largest picture of AppIcon.ico (an Image shows the first, 16 pixels wide).</summary>
    private async Task LoadIconAsync()
    {
        try
        {
            var ico = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
            int last = 6 + 16 * (BitConverter.ToUInt16(ico, 4) - 1);
            int size = BitConverter.ToInt32(ico, last + 8), offset = BitConverter.ToInt32(ico, last + 12);
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(ico.AsBuffer(offset, size));
            stream.Seek(0);
            var bitmap = new BitmapImage { DecodePixelWidth = 64 };
            await bitmap.SetSourceAsync(stream);
            TitleIcon.Source = bitmap;
        }
        catch (Exception) { } // only decoration
    }

    /// <summary>Brings the toolbar, the footer and the empty state in line with the queue and the settings.</summary>
    private void Refresh()
    {
        var empty = queue.Jobs.Count == 0;
        EmptyView.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ListCard.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        StartButton.IsEnabled = queue.CanStart;
        StopButton.IsEnabled = queue.CanStop;
        ClearButton.IsEnabled = queue.Jobs.Any(j => j.IsFinished);
        ModeBox.SelectedIndex = (int)settings.Mode;
        FolderHint.Text = settings.ScanFoldersForArchives
            ? "Folders are searched for archives. Files ending in _optimized.7z are skipped."
            : "A folder is compressed into a 7z of its own. Change this in Settings.";
        QueueStat.Text = $"Queue {queue.Pending}";
        OptimizedStat.Text = $"Optimized {queue.SessionOptimized} session · {settings.TotalOptimized} total";
        SavedStat.Text = $"Saved {Fmt.Bytes(queue.SessionSavedBytes)} session · {Fmt.Bytes(settings.TotalSavedBytes)} total";
        var activity = queue.IsScanning ? "Scanning…" : queue.Running is not null ? "1 running" : "";
        ActivityText.Text = activity;
        ActivityPanel.Visibility = activity.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowNotice(string text)
    {
        NoticeBar.Message = text;
        NoticeBar.IsOpen = true;
        noticeTimer.Stop();
        noticeTimer.Start();
    }

    /// <summary>Only one ContentDialog may be open in a window: the others wait for their turn.</summary>
    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        await dialogGate.WaitAsync();
        try
        {
            openDialog = dialog;
            dialog.XamlRoot = Root.XamlRoot;
            return await dialog.ShowAsync();
        }
        finally
        {
            openDialog = null;
            dialogGate.Release();
        }
    }

    // MARK: adding

    private async void Add(IReadOnlyList<string> paths)
    {
        ShowQueue();
        if (await queue.AddAsync(paths) is { } notice) ShowNotice(notice);
    }

    private async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0) Add(files.Select(f => f.Path).Where(p => p.Length > 0).ToList());
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync() is { } folder) Add([folder]);
    }

    private async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
        return (await picker.PickSingleFolderAsync())?.Path is { Length: > 0 } path ? path : null;
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        if (e.DragUIOverride is { } ui) ui.Caption = "Add to the queue";
        DropOverlay.Visibility = Visibility.Visible;
    }

    private void Root_DragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        List<string> paths;
        try
        {
            paths = (await e.DataView.GetStorageItemsAsync()).Select(i => i.Path).Where(p => p.Length > 0).ToList();
        }
        catch (Exception error)
        {
            ShowNotice($"The dropped items could not be read. {error.Message}");
            return;
        }
        finally { deferral.Complete(); }
        if (paths.Count > 0) Add(paths);
        else ShowNotice("Nothing to add: the dropped items are not files on a disk.");
    }

    // MARK: toolbar

    private void Start_Click(object sender, RoutedEventArgs e) => queue.Start();
    private void Stop_Click(object sender, RoutedEventArgs e) => queue.Stop();
    private void Clear_Click(object sender, RoutedEventArgs e) => queue.ClearFinished();
    private void Back_Click(object sender, RoutedEventArgs e) => ShowQueue();

    private void ModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModeBox.SelectedIndex < 0 || ModeBox.SelectedIndex == (int)settings.Mode) return;
        settings.Mode = (Mode)ModeBox.SelectedIndex;
        SaveSettings();
    }

    private void BackupGotIt_Click(object sender, RoutedEventArgs e)
    {
        BackupBar.IsOpen = false;
        settings.BackupWarningDismissed = true;
        SaveSettings();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        settingsView ??= new SettingsView(settings, SaveSettings, PickFolderAsync, updater);
        settingsView.Refresh();
        SettingsHost.Content = settingsView.Content;
        SetPage(settingsOpen: true);
    }

    private void ShowQueue()
    {
        if (SettingsHost.Visibility == Visibility.Collapsed) return;
        SetPage(settingsOpen: false);
        Refresh();
    }

    private void SetPage(bool settingsOpen)
    {
        SettingsHost.Visibility = BackButton.Visibility = settingsOpen ? Visibility.Visible : Visibility.Collapsed;
        QueueView.Visibility = settingsOpen ? Visibility.Collapsed : Visibility.Visible;
        TitleText.Text = settingsOpen ? "Squeeze7z settings" : "Squeeze7z";
    }

    // MARK: list

    private List<Job> Selected => JobList.SelectedItems.OfType<Job>().ToList();

    private Job? JobAt(object? source)
    {
        for (var e = source as DependencyObject; e is not null; e = VisualTreeHelper.GetParent(e))
            if (e is ListViewItem item) return JobList.ItemFromContainer(item) as Job;
        return null;
    }

    private async void ShowReport(Job job)
    {
        if (openDialog is null) await ShowDialogAsync(new ReportDialog(job));
    }

    private void JobList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (JobAt(e.OriginalSource) is { } job) ShowReport(job);
    }

    private void JobList_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var selected = Selected;
        if (selected.Count == 0) return;
        if (e.Key == VirtualKey.Delete) queue.Remove(selected);
        else if (e.Key == VirtualKey.Enter) ShowReport(selected[0]);
        else return;
        e.Handled = true;
    }

    private void JobList_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (JobAt(e.OriginalSource) is not { } job) return;
        e.Handled = true;
        if (!JobList.SelectedItems.Contains(job)) JobList.SelectedItem = job;
        var selected = Selected;

        var menu = new MenuFlyout();
        void Item(string text, string glyph, bool enabled, Action action)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Item("Show in Explorer", "\uE838", true, () =>
        {
            foreach (var j in selected.Take(10)) Native.ShowInExplorer(j.Result?.Output ?? j.FilePath);
        });
        Item("Show report", "\uE9F9", true, () => ShowReport(job));
        Item("Retry", "\uE72C", selected.Any(j => j.CanRetry), () => queue.Retry(selected));
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Remove", "\uE74D", selected.Any(j => !j.IsRunning), () => queue.Remove(selected));

        var options = new FlyoutShowOptions();
        if (e.TryGetPosition(JobList, out var point)) options.Position = point;
        menu.ShowAt(e.TryGetPosition(JobList, out _) ? JobList : (FrameworkElement)JobList.ContainerFromItem(job), options);
    }

    // MARK: closing

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (mayClose || queue.Running is null) return;
        args.Cancel = true;
        if (closing) return;
        closing = true;
        openDialog?.Hide();
        var answer = await ShowDialogAsync(new ContentDialog
        {
            Title = "Stop compressing and quit?",
            Content = "A job is still running. Its unfinished archive is discarded; the original stays as it is.",
            PrimaryButtonText = "Stop and quit",
            CloseButtonText = "Keep running",
            DefaultButton = ContentDialogButton.Close,
        });
        if (answer == ContentDialogResult.Primary)
        {
            queue.Stop();
            // An engine that needs longer finishes its clean-up by itself after the app has gone.
            await queue.WaitUntilIdleAsync(TimeSpan.FromSeconds(20));
            CloseForUpdate();
        }
        closing = false;
    }

    private void CloseForUpdate()
    {
        mayClose = true;
        Close();
    }

    // MARK: screenshot

    /// <summary>Renders the content to a file once the queue has finished, then ends the process.</summary>
    private async Task TakeScreenshotAsync(string file, LaunchOptions options)
    {
        var code = 1;
        try
        {
            while (queue.IsActive || queue.Running is not null) await Task.Delay(100);
            // Mica is drawn by the system and is not part of the picture.
            Root.Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorBaseBrush"];
            await Task.Delay(1000);
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(Root);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
            await encoder.FlushAsync();
            stream.Seek(0);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using (var output = File.Create(file)) await stream.AsStreamForRead().CopyToAsync(output);

            var expected = options.Paths.Count == 0 || queue.Jobs.Count > 0;
            if (expected && queue.Jobs.All(j => j.Status is JobStatus.Done or JobStatus.NoGain)) code = 0;
            else Program.LogCrash("Screenshot run: " + (queue.Jobs.Count == 0 ? NoticeBar.Message
                : string.Join("; ", queue.Jobs.Select(j => j.AccessibleName))));
        }
        catch (Exception e)
        {
            Program.LogCrash(e);
            code = 3;
        }
        Environment.Exit(code);
    }
}
