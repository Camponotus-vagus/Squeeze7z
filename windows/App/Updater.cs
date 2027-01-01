using System.Diagnostics;
using System.Net;
using System.Xml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Squeeze7z;

/// <summary>
/// Software updates, like Sparkle on the Mac: a feed on GitHub, a Setup signed with the key of the project, and a
/// dialog that asks before anything is downloaded.
/// </summary>
public sealed class Updater(AppSettings settings, Action saveSettings,
    Func<ContentDialog, Task<ContentDialogResult>> show, Func<bool> isBusy, Action closeApp)
{
    private static readonly string Folder = Path.Combine(Program.DataFolder, "Updates");
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromHours(1) };
    private bool working;

    /// <summary>A portable copy has no uninstaller beside it: Setup would install a second copy.</summary>
    private static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    /// <summary>To be called once, when the window is up.</summary>
    public async Task RunAutomaticallyAsync()
    {
        await Task.Run(DeleteLeftovers);
        if (settings.CheckForUpdates is null && settings.LaunchCount >= 2)
        {
            var answer = await show(new ContentDialog
            {
                Title = "Check for updates automatically?",
                Content = Text("Squeeze7z can look for a new version on GitHub once a day. You can change this in Settings, and check by hand there."),
                PrimaryButtonText = "Check automatically",
                CloseButtonText = "Don’t check",
                DefaultButton = ContentDialogButton.Primary,
            });
            settings.CheckForUpdates = answer == ContentDialogResult.Primary;
            saveSettings();
        }
        timer.Tick += async (_, _) => await CheckIfDueAsync();
        timer.Start();
        await CheckIfDueAsync();
    }

    private async Task CheckIfDueAsync()
    {
        if (settings.CheckForUpdates != true || working || isBusy()) return;
        if (settings.LastUpdateCheck is { } last && DateTimeOffset.Now - last is var age && age >= TimeSpan.Zero && age < Interval) return;
        await CheckAsync(byHand: false);
    }

    public Task CheckNowAsync() => working ? Task.CompletedTask : CheckAsync(byHand: true);

    private async Task CheckAsync(bool byHand)
    {
        working = true;
        try
        {
            var update = await FindAsync();
            settings.LastUpdateCheck = DateTimeOffset.Now;
            saveSettings();
            if (update is null)
            {
                if (byHand) await TellAsync("No update", $"Squeeze7z {Program.Version} is the newest version.");
            }
            else if (byHand || settings.SkippedVersion != update.Version)
            {
                await OfferAsync(update);
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or XmlException or OperationCanceledException)
        {
            if (byHand) await TellAsync("Could not check for updates", e.Message);
        }
        finally { working = false; }
    }

    private static HttpClient Client()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Squeeze7z-Updater");
        return client;
    }

    private static async Task<Update?> FindAsync()
    {
        using var client = Client();
        client.Timeout = TimeSpan.FromSeconds(30);
        client.MaxResponseContentBufferSize = 4 << 20;
        using var response = await client.GetAsync(UpdateFeed.FeedUrl);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return UpdateFeed.Newest(await response.Content.ReadAsStringAsync(), Program.Version);
    }

    private async Task OfferAsync(Update update)
    {
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(Text($"Squeeze7z {update.Version} is available. You have {Program.Version}."
            + (IsInstalled ? "" : " This is a portable copy: download the new one from the releases page.")));
        content.Children.Add(new ScrollViewer { MaxHeight = 260, Padding = new Thickness(0, 0, 16, 0), Content = Text(update.Notes) });
        var answer = await show(new ContentDialog
        {
            Title = "Update available",
            Content = content,
            PrimaryButtonText = IsInstalled ? "Install" : "Open releases page",
            SecondaryButtonText = "Skip this version",
            CloseButtonText = "Later",
            DefaultButton = ContentDialogButton.Primary,
        });
        if (answer == ContentDialogResult.Secondary)
        {
            settings.SkippedVersion = update.Version;
            saveSettings();
        }
        else if (answer == ContentDialogResult.Primary)
        {
            if (!IsInstalled) Native.Open(UpdateFeed.Project + "/releases");
            else if (isBusy()) await TellBusyAsync();
            else if (IsOpenTwice()) await TellOpenTwiceAsync();
            else await InstallAsync(update);
        }
    }

    private async Task InstallAsync(Update update)
    {
        var bar = new ProgressBar { Maximum = update.Length };
        var status = Text($"0 of {Fmt.Bytes(update.Length)}");
        var content = new StackPanel { Spacing = 12, MinWidth = 360 };
        content.Children.Add(bar);
        content.Children.Add(status);
        var dialog = new ContentDialog { Title = $"Downloading Squeeze7z {update.Version}", Content = content, CloseButtonText = "Cancel" };
        using var cancel = new CancellationTokenSource();
        var progress = new Progress<long>(done =>
        {
            bar.Value = done;
            status.Text = $"{Fmt.Bytes(done)} of {Fmt.Bytes(update.Length)}";
        });

        var folder = Path.Combine(Folder, Guid.NewGuid().ToString("N"));
        var shown = show(dialog);
        _ = shown.ContinueWith(_ => { try { cancel.Cancel(); } catch (ObjectDisposedException) { } }, TaskScheduler.Default);
        string? problem = null;
        var started = false;
        try
        {
            // The file stays open, closed to writers, from the check to the start: it cannot be swapped.
            using var setup = await Task.Run(() => DownloadAsync(update, folder, progress, cancel.Token));
            dialog.Hide();
            await shown;
            if (isBusy()) await TellBusyAsync();
            else if (IsOpenTwice()) await TellOpenTwiceAsync();
            else
            {
                StartSetup(setup.Name);
                started = true;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException
            or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            problem = e.Message;
        }
        if (started)
        {
            closeApp();
            return;
        }
        dialog.Hide();
        await shown;
        await Task.Run(DeleteLeftovers);
        if (problem is not null) await TellAsync("The update was not installed", problem);
    }

    /// <summary>Downloads and checks the Setup. Returns it open, or throws and leaves nothing that could be run.</summary>
    private static async Task<FileStream> DownloadAsync(Update update, string folder, IProgress<long> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"Squeeze7z-{update.Version}-Setup.exe");
        using (var client = Client())
        using (var response = await client.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead, cancel))
        {
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(cancel);
            await using var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[128 * 1024];
            long done = 0;
            var lastReport = 0L;
            int count;
            while ((count = await source.ReadAsync(buffer, cancel)) > 0)
            {
                done += count;
                if (done > update.Length) break;
                await target.WriteAsync(buffer.AsMemory(0, count), cancel);
                if (done == update.Length || Environment.TickCount64 - lastReport > 100)
                {
                    lastReport = Environment.TickCount64;
                    progress.Report(done);
                }
            }
            if (done != update.Length) throw new IOException("The download does not have the expected size.");
        }

        var setup = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (setup.Length != update.Length || !UpdateFeed.Verify(setup, update.Signature))
                throw new IOException("The download is not signed with the key of Squeeze7z, so it was deleted.");
            // Inno Setup pads its version texts with spaces.
            if (FileVersionInfo.GetVersionInfo(file).ProductVersion?.Trim() != update.Version)
                throw new IOException("The download is not the announced version, so it was deleted.");
            cancel.ThrowIfCancellationRequested();
            return setup;
        }
        catch
        {
            setup.Dispose();
            try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void StartSetup(string file)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() };
        foreach (var argument in new[] { "/SILENT", "/SP-", "/SUPPRESSMSGBOXES", "/NORESTART", "/RELAUNCH=1",
                     "/DIR=" + Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory) })
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new IOException("Setup did not start.");
    }

    private static void DeleteLeftovers()
    {
        // A Setup that is still running, or checked by another copy of the app, is open and stays for the next time.
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Setup cannot replace files that another copy of the app uses, and that copy may be working.</summary>
    private static bool IsOpenTwice()
    {
        var processes = Process.GetProcessesByName("Squeeze7z");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 1;
    }

    private Task TellOpenTwiceAsync() =>
        TellAsync("Squeeze7z is open twice", "Close the other Squeeze7z windows, then install the update from Settings with “Check now”.");

    private Task TellBusyAsync() =>
        TellAsync("The queue is running", "Stop it or let it finish, then install the update from Settings with “Check now”.");

    private Task TellAsync(string title, string message) =>
        show(new ContentDialog { Title = title, Content = Text(message), CloseButtonText = "OK", DefaultButton = ContentDialogButton.Close });

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}
