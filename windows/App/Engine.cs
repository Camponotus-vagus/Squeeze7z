using System.Diagnostics;
using System.Text;

namespace Squeeze7z;

/// <summary>Runs engine\squeeze7z-cli.exe: one process per call.</summary>
public static class Engine
{
    private static readonly TimeSpan KillDelay = TimeSpan.FromSeconds(15);
    /// <summary>While the archive is put in place, which may be a long copy to another drive.</summary>
    private static readonly TimeSpan FinishingKillDelay = TimeSpan.FromMinutes(30);
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "engine");
    private static readonly string Executable = Path.Combine(Folder, "squeeze7z-cli.exe");

    public static string LicenseFile { get; } = Path.Combine(Folder, "7zip", "License.txt");

    public static bool IsInstalled => File.Exists(Executable) && File.Exists(Path.Combine(Folder, "7zip", "7z.exe"));

    /// <summary>What can be added to the queue. Throws an IOException with a readable message.</summary>
    public static Task<ScanResult> ScanAsync(IReadOnlyList<string> paths, bool archivesInFolders) => Task.Run(async () =>
    {
        var items = new List<ScanItem>();
        var ignored = 0;
        foreach (var arguments in AppSettings.ScanArguments(paths, archivesInFolders))
        {
            using var process = Start(arguments);
            process.StandardInput.Close();
            var errors = process.StandardError.ReadToEndAsync();
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            var part = output.Split('\n').Select(Protocol.ParseScan).FirstOrDefault(r => r is not null)
                ?? throw new IOException(Died(process.ExitCode, await errors));
            items.AddRange(part.Items);
            ignored += part.Ignored;
        }
        return new ScanResult(items, ignored);
    });

    /// <summary>
    /// Runs one job and reports its events on the calling thread. Always ends with a <see cref="ResultEvent"/> or an
    /// <see cref="ErrorEvent"/>, whatever happens to the process.
    /// </summary>
    public static async Task<EngineEvent> OptimizeAsync(List<string> arguments, Action<EngineEvent> report,
        CancellationToken cancel)
    {
        if (!IsInstalled) return new ErrorEvent("failed", "The compression engine is missing. Reinstall Squeeze7z.");
        try
        {
            using var process = await Task.Run(() => Start(arguments));
            var lastError = "";
            process.ErrorDataReceived += (_, data) => { if (!string.IsNullOrWhiteSpace(data.Data)) lastError = data.Data; };
            process.BeginErrorReadLine();

            // Closing stdin asks the engine to stop and clean up.
            var finishing = false;
            using var registration = cancel.Register(() => _ = StopAsync(process, () => Volatile.Read(ref finishing)));
            EngineEvent? outcome = null;
            while (outcome is null && await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
            {
                var e = Protocol.ParseEvent(line);
                if (e is ResultEvent or ErrorEvent) outcome = e;
                else if (e is not null)
                {
                    if (e is PhaseEvent phase) Volatile.Write(ref finishing, phase.Name == "Finishing");
                    report(e);
                }
            }
            if (!await ExitedAsync(process)) Kill(process);
            await ExitedAsync(process);
            if (outcome is not null) return outcome;
            return cancel.IsCancellationRequested
                ? new ErrorEvent("cancelled", "Cancelled.")
                : new ErrorEvent("failed", Died(process.HasExited ? process.ExitCode : -1, lastError));
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return new ErrorEvent("failed", $"The compression engine could not be run: {error.Message}");
        }
    }

    private static Process Start(IEnumerable<string> arguments)
    {
        var utf8 = new UTF8Encoding(false);
        var info = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
            WorkingDirectory = Folder,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new IOException("no process was started");
    }

    private static async Task StopAsync(Process process, Func<bool> isFinishing)
    {
        try { process.StandardInput.Close(); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
        if (await ExitedAsync(process)) return;
        if (isFinishing() && await ExitedAsync(process, FinishingKillDelay)) return;
        Kill(process);
    }

    /// <summary>Waits up to 15 s, or <paramref name="limit"/>. True as well when the process has been disposed, which is after its end.</summary>
    private static async Task<bool> ExitedAsync(Process process, TimeSpan? limit = null)
    {
        using var timeout = new CancellationTokenSource(limit ?? KillDelay);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (InvalidOperationException) { return true; }
    }

    private static void Kill(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or AggregateException
            or System.ComponentModel.Win32Exception) { }
    }

    private static string Died(int exitCode, string errors)
    {
        // STATUS_DLL_NOT_FOUND, STATUS_ENTRYPOINT_NOT_FOUND
        if (unchecked((uint)exitCode) is 0xC0000135 or 0xC0000139)
            return "The compression engine cannot start because one of its files is missing. Reinstall Squeeze7z.";
        var last = errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        var code = exitCode is >= 0 and < 1000 ? exitCode.ToString() : $"0x{exitCode:X8}";
        return $"The compression engine stopped unexpectedly (exit code {code})." + (last is null ? "" : $" {last}");
    }
}
