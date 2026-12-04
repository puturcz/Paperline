using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using static Paperline.Localization;

namespace Paperline;

internal sealed record PortableExecutable(string Path, long Size, DateTime WrittenAt)
{
    private string BackupPrefix => $".{System.IO.Path.GetFileName(Path)}.paperline-backup-";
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
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, $".paperline-download-{Guid.NewGuid():N}.tmp");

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

    internal void CleanBackups()
    {
        using var mutex = new Mutex(false, MutexName);
        var ownsMutex = false;
        try
        {
            try { ownsMutex = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { ownsMutex = true; }
            if (!ownsMutex || !IsCurrent()) return;

            var directory = System.IO.Path.GetDirectoryName(Path)!;
            foreach (var file in Directory.EnumerateFiles(directory, BackupPrefix + "*.tmp"))
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(file);
                if (name.StartsWith(BackupPrefix, StringComparison.Ordinal)
                    && Guid.TryParseExact(name[BackupPrefix.Length..], "N", out _)) TryDelete(file);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        finally
        {
            if (ownsMutex) mutex.ReleaseMutex();
        }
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
