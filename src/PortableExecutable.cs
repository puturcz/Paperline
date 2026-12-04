using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using static Paperline.Localization;

namespace Paperline;

internal sealed record PortableExecutable(string Path, long Size, DateTime WrittenAt)
{
    private const string RestartArgument = "--paperline-update-parent";
    private string BackupPrefix => $".{System.IO.Path.GetFileName(Path)}.paperline-backup-";
    private string DownloadPrefix => $".{System.IO.Path.GetFileName(Path)}.paperline-download-";
    private string MutexName
    {
        get
        {
            var normalized = OperatingSystem.IsWindows() ? Path.ToUpperInvariant() : Path;
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
            return $"Paperline.Update.{key}";
        }
    }

    internal static PortableExecutable? CaptureRunning()
    {
        // A DLL launched through the dotnet host must never replace that host.
#pragma warning disable IL3000
        if (typeof(PortableExecutable).Assembly.Location.Length != 0 || Environment.ProcessPath is not { } path)
            return null;
#pragma warning restore IL3000
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? new PortableExecutable(file.FullName, file.Length, file.LastWriteTimeUtc) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return null; }
    }

    internal bool IsCurrent()
    {
        var file = new FileInfo(Path);
        return file.Exists && file.Length == Size && file.LastWriteTimeUtc == WrittenAt;
    }

    internal string CreateDownloadPath() =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, $"{DownloadPrefix}{Guid.NewGuid():N}.tmp");

    internal ProcessStartInfo PrepareRestart()
    {
        using var current = Process.GetCurrentProcess();
        var start = new ProcessStartInfo(Path) { UseShellExecute = false };
        start.ArgumentList.Add(RestartArgument);
        start.ArgumentList.Add(current.Id.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
        return start;
    }

    internal static string[] WaitForPreviousProcess(string[] args)
    {
        if (args.Length < 3 || args[0] != RestartArgument
            || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var processId)
            || !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var startedAt)) return args;

        if (processId > 0 && processId != Environment.ProcessId)
        {
            try
            {
                using var previous = Process.GetProcessById(processId);
                if (previous.StartTime.ToUniversalTime().Ticks == startedAt) previous.WaitForExit(10000);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                or System.ComponentModel.Win32Exception) { }
        }
        return args[3..];
    }

    internal void Install(string downloaded, CancellationToken cancellation)
    {
        using var mutex = new Mutex(false, MutexName);
        var ownsMutex = false;
        try
        {
            try { ownsMutex = mutex.WaitOne(TimeSpan.FromSeconds(4)); }
            catch (AbandonedMutexException) { ownsMutex = true; }
            if (!ownsMutex) throw new IOException(Translate("AnotherWindowUpdating"));
            cancellation.ThrowIfCancellationRequested();
            if (!IsCurrent()) throw new IOException(Translate("ExecutableChanged"));

            if (OperatingSystem.IsWindows())
                ReplaceWindowsExecutable(downloaded);
            else if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(downloaded, File.GetUnixFileMode(Path));
                File.Move(downloaded, Path, overwrite: true);
            }
            else throw new PlatformNotSupportedException(Translate("AutomaticInstallUnsupported"));
        }
        finally
        {
            if (ownsMutex) mutex.ReleaseMutex();
        }
    }

    private void ReplaceWindowsExecutable(string downloaded)
    {
        var backup = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, BackupPrefix + $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.Replace(downloaded, Path, backup, ignoreMetadataErrors: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!File.Exists(downloaded)) throw;
            if (File.Exists(Path))
            {
                if (!IsCurrent()) throw;
                File.Move(Path, backup);
            }
            else if (!File.Exists(backup)) throw;

            try { File.Move(downloaded, Path); }
            catch
            {
                if (!File.Exists(Path) && File.Exists(backup)) File.Move(backup, Path);
                throw;
            }
        }
        TryDelete(backup);
    }

    internal bool CleanBackups()
    {
        using var mutex = new Mutex(false, MutexName);
        var ownsMutex = false;
        try
        {
            try { ownsMutex = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { ownsMutex = true; }
            if (!ownsMutex || !IsCurrent()) return false;

            var directory = System.IO.Path.GetDirectoryName(Path)!;
            var allRemoved = CleanFiles(directory, BackupPrefix, DateTime.MaxValue);
            var stale = DateTime.UtcNow.AddDays(-1);
            CleanFiles(directory, DownloadPrefix, stale);
            CleanFiles(directory, ".paperline-download-", stale);
            return allRemoved;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
        finally
        {
            if (ownsMutex) mutex.ReleaseMutex();
        }
    }

    private static bool CleanFiles(string directory, string prefix, DateTime olderThan)
    {
        var allRemoved = true;
        foreach (var file in Directory.EnumerateFiles(directory, prefix + "*.tmp"))
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(file);
            if (name.StartsWith(prefix, StringComparison.Ordinal)
                && Guid.TryParseExact(name[prefix.Length..], "N", out _) && File.GetLastWriteTimeUtc(file) < olderThan)
            {
                TryDelete(file);
                allRemoved &= !File.Exists(file);
            }
        }
        return allRemoved;
    }

    internal static string? ReleaseAsset =>
        RuntimeInformation.ProcessArchitecture != Architecture.X64 ? null :
        OperatingSystem.IsWindows() ? "Paperline-windows-x64.exe" :
        OperatingSystem.IsLinux() ? "Paperline-linux-x64" : null;

    internal static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }
}
