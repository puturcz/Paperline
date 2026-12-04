using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using static Paperline.Localization;

namespace Paperline;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource _updateLifetime = new();
    private readonly GitHubUpdater _updater = GitHubUpdater.Shared;
    private readonly PortableExecutable? _updateExecutable = GitHubUpdater.RunningExecutable;
    private UpdatePreferences _updatePreferences = UpdatePreferences.Load();
    private CancellationTokenSource? _activeUpdate;
    private Task? _updateTask;
    private bool _restartForUpdate;
    private bool _automaticRestartPending;
    private Window? _aboutDialog;
    private UiMessage? _updateStatus;
    private event Action? UpdateStatusChanged;

    private async Task RunAutomaticUpdatesAsync()
    {
        var cancellation = _updateLifetime.Token;
        try
        {
            if (_updateExecutable is { } executable)
                _ = CleanUpdateFilesAsync(executable, cancellation);
            await CheckForUpdatesAsync();
            using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
            while (await timer.WaitForNextTickAsync(cancellation))
                await CheckForUpdatesAsync();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    private static async Task CleanUpdateFilesAsync(PortableExecutable executable, CancellationToken cancellation)
    {
        try
        {
            // An older Windows process may still hold the backup open during startup.
            for (var attempt = 0; attempt < 20; attempt++)
            {
                if (await Task.Run(executable.CleanBackups, cancellation)) return;
                await Task.Delay(TimeSpan.FromSeconds(1), cancellation);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    private Task CheckForUpdatesAsync(bool manual = false)
    {
        if (_updateLifetime.IsCancellationRequested || _restartForUpdate
            || _updatePreferences.Repository is not { } repository || (!manual && !_updatePreferences.Automatic))
            return Task.CompletedTask;
        if (_updateTask is { IsCompleted: false } current) return current;
        return _updateTask = PerformUpdateAsync(repository);
    }

    private async Task PerformUpdateAsync(string repository)
    {
        using var check = CancellationTokenSource.CreateLinkedTokenSource(_updateLifetime.Token);
        _activeUpdate = check;
        var token = check.Token;
        var status = DialogText(Translate("CheckingUpdates"));
        var progress = new ProgressBar { Height = 8, Minimum = 0, Maximum = 100, IsIndeterminate = true };
        AutomationProperties.SetName(progress, Translate("UpdateProgress"));
        var cancel = DialogButton(Translate("Cancel"));
        var window = Dialog(Translate("UpdatingPaperline"), new StackPanel
        {
            Spacing = 12,
            Children = { status, progress }
        }, cancel);
        cancel.IsCancel = true;
        cancel.Click += (_, _) => window.Close();
        var finished = false;
        window.Closing += (_, _) => { if (!finished) check.Cancel(); };
        try
        {
            window.Show(_aboutDialog is { IsVisible: true } about ? about : this);
            SetUpdateStatus(new("CheckingUpdates"));
            var release = await _updater.FindUpdateAsync(repository, token);
            token.ThrowIfCancellationRequested();
            if (release is null)
            {
                SetUpdateStatus(new("UpToDate", GitHubUpdater.VersionText));
                return;
            }

            var version = GitHubUpdater.FormatVersion(release.Version);
            if (_updateExecutable is not { } executable)
            {
                SetUpdateStatus(new("UpdateAvailable", version));
                return;
            }
            if (!executable.IsCurrent() && File.Exists(executable.Path))
            {
                MarkUpdateInstalled(new("UpdateNeedsRestart"));
                return;
            }

            SetUpdateStatus(new("DownloadingUpdate", version));
            status.Text = Translate("DownloadingUpdate", version);
            progress.IsIndeterminate = false;
            var report = new Progress<double>(value =>
            {
                if (finished || token.IsCancellationRequested) return;
                progress.Value = value;
                status.Text = value < 100 ? Translate("UpdateDownloadPercent", version, value / 100)
                    : Translate("InstallingUpdate", version);
            });
            await _updater.InstallAsync(executable, release, token, report);
            if (!_updateLifetime.IsCancellationRequested)
                MarkUpdateInstalled(new("UpdateInstalled", version));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_updateLifetime.IsCancellationRequested) SetUpdateStatus(new("UpdateCancelled"));
        }
        catch (OperationCanceledException) { SetUpdateStatus(new("UpdateTimeout")); }
        catch (Exception exception)
        {
            if (!token.IsCancellationRequested) SetUpdateStatus(new("UpdateFailed", exception.Message));
        }
        finally
        {
            finished = true;
            if (window.IsVisible) window.Close();
            _activeUpdate = null;
            if (_automaticRestartPending && _aboutDialog is { IsVisible: true } about) about.Close(false);
            ScheduleUpdateRestart();
        }
    }

    private void MarkUpdateInstalled(UiMessage message)
    {
        _restartForUpdate = true;
        _automaticRestartPending = true;
        UpdateAboutMenu();
        SetUpdateStatus(message);
    }

    private void ScheduleUpdateRestart()
    {
        if (!_automaticRestartPending || _busy || _updateLifetime.IsCancellationRequested) return;
        Dispatcher.UIThread.Post(async () =>
        {
            if (!_automaticRestartPending || _busy || _updateLifetime.IsCancellationRequested) return;
            _automaticRestartPending = false;
            await CommandAsync(RestartForUpdateAsync);
        });
    }

    private void UpdateAboutMenu() => AboutMenu.Header = Translate(_restartForUpdate ? "AboutUpdateReady" : "About");

    private void SetUpdateStatus(UiMessage? message)
    {
        _updateStatus = message;
        UpdateStatusChanged?.Invoke();
    }

    private async Task ShowAboutAsync()
    {
        var heading = new TextBlock { Text = "Paperline PDF", FontSize = 23, FontWeight = FontWeight.SemiBold };
        var platform = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : Translate("Desktop");
        var version = DialogText(Translate("VersionPlatform", GitHubUpdater.VersionText, platform,
            RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()));
        version.Classes.Add("muted");

        var source = new TextBox
        {
            Text = _updatePreferences.Repository is { } current ? $"https://github.com/{current}" : "",
            Watermark = "https://github.com/owner/repository"
        };
        AutomationProperties.SetName(source, Translate("ReleaseRepository"));
        var automatic = new CheckBox { Content = Translate("AutoInstallUpdates"), IsChecked = _updatePreferences.Automatic };
        var status = DialogText("");
        status.Classes.Add("muted");
        var save = DialogButton(Translate("SaveSettings"));
        var check = DialogButton(Translate("CheckAndInstall"));
        var releases = DialogButton(Translate("ViewReleases"));
        var restart = DialogButton(Translate("RestartPaperline"), primary: true);
        var close = DialogButton(Translate("Close"));
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Children = { save, check, releases }
        };
        var updates = new StackPanel
        {
            Spacing = 7,
            Children =
            {
                new TextBlock { Text = Translate("GitHubUpdates"), FontWeight = FontWeight.SemiBold },
                source, automatic, actions, status
            }
        };
        var content = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new StackPanel { Spacing = 3, Children = { heading, version } },
                new StackPanel { Spacing = 2, Children = { DialogText(Translate("Author")), DialogText(Translate("CodexCredit")) } },
                new Separator(),
                updates
            }
        };

        var dialog = Dialog(Translate("About"), content, restart, close);
        close.IsCancel = true;
        close.Click += (_, _) => dialog.Close(false);
        restart.Click += (_, _) => dialog.Close(true);
        releases.Click += async (_, _) =>
        {
            if (_updatePreferences.Repository is { } repository)
                await Launcher.LaunchUriAsync(new Uri($"https://github.com/{repository}/releases"));
        };

        void Refresh()
        {
            status.Text = _updateStatus?.Text ?? (_updatePreferences.Repository is null
                ? Translate("EnterReleaseRepository")
                : _updatePreferences.Automatic ? Translate("AutoUpdatesEnabled") : Translate("AutoUpdatesPaused"));
            releases.IsVisible = _updatePreferences.Repository is not null;
            restart.IsVisible = _restartForUpdate;
        }

        async Task ApplyInputsAsync(bool manual)
        {
            if (!GitHubUpdater.TryNormalizeRepository(source.Text, out var repository))
            {
                status.Text = Translate("RepositoryInputHint");
                source.Focus();
                return;
            }

            save.IsEnabled = check.IsEnabled = false;
            try
            {
                var preferences = new UpdatePreferences(repository, automatic.IsChecked == true);
                if (preferences != _updatePreferences)
                {
                    preferences.Save();
                    _updatePreferences = preferences;
                    _activeUpdate?.Cancel();
                    if (_updateTask is { } task) await task;
                    if (!_restartForUpdate) SetUpdateStatus(null);
                }
                if (manual && repository is null)
                    status.Text = Translate("RepositoryRequired");
                else
                    _ = CheckForUpdatesAsync(manual);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                status.Text = Translate("SaveUpdateSettingsFailed", exception.Message);
            }
            finally { save.IsEnabled = check.IsEnabled = true; }
        }

        save.Click += async (_, _) => await ApplyInputsAsync(manual: false);
        check.Click += async (_, _) => await ApplyInputsAsync(manual: true);

        UpdateStatusChanged += Refresh;
        Refresh();
        _aboutDialog = dialog;
        try
        {
            if (await dialog.ShowDialog<bool>(this)) await RestartForUpdateAsync();
        }
        finally
        {
            _aboutDialog = null;
            UpdateStatusChanged -= Refresh;
        }
    }

    private async Task RestartForUpdateAsync()
    {
        if (!_restartForUpdate || _updateExecutable is not { } executable || !await MayCloseAllTabsAsync()) return;

        SetUpdateStatus(new("RestartingPaperline"));
        var start = executable.PrepareRestart();
        foreach (var tab in _tabs)
        {
            if (tab.Target?.LocalPath is { } documentPath && File.Exists(documentPath))
                start.ArgumentList.Add(documentPath);
        }

        using var process = Process.Start(start) ?? throw new IOException(Translate("RestartFailed"));
        _canClose = true;
        Close();
    }
}
