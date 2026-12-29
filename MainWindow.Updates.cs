using System;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace Monana;

public partial class MainWindow
{
    private static readonly HttpClient VersionHttp = new() { Timeout = TimeSpan.FromSeconds(15) };

    // Optional overrides (useful for testing or mirrors); default to github.com/NotMonk1/Monana.
    public static string? UpdateApiBaseUrlOverride { get; set; }
    public static string? UpdateRepoUrlOverride { get; set; }

    private string _latestReleaseUrl = VersionChecker.RepoUrl + "/releases";
    private string _latestTag = "";
    private string? _dismissedTag;
    private bool _versionCheckRunning;
    private bool _versionCheckStarted;

    private void StartVersionCheck()
    {
        if (_versionCheckStarted) return;
        _versionCheckStarted = true;

        if (CurrentVersionText is not null)
            CurrentVersionText.Text = "v" + VersionChecker.GetCurrentVersion();

        _ = RunVersionCheckAsync(manual: false);
    }

    private async Task RunVersionCheckAsync(bool manual)
    {
        if (_versionCheckRunning) return;
        _versionCheckRunning = true;

        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                CheckUpdatesButton.IsEnabled = false;
                UpdateStatusText.Text = "Checking for updates...";
                if (manual)
                    StatusText.Text = $"Checking {VersionChecker.RepoUrl} for a newer version...";
            });

            var current = VersionChecker.GetCurrentVersion();
            var result = await VersionChecker.CheckAsync(
                VersionHttp,
                current,
                UpdateApiBaseUrlOverride ?? VersionChecker.ApiBaseUrl,
                UpdateRepoUrlOverride ?? VersionChecker.RepoUrl);

            await Dispatcher.UIThread.InvokeAsync(() => ApplyUpdateResult(result, manual));
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                UpdateBadgeButton.Background = Brush.Parse("#3A3018");
                UpdateBadgeButton.BorderBrush = Brush.Parse("#F5C542");
                UpdateStatusText.Foreground = Brush.Parse("#F5C542");
                UpdateStatusText.Text = "Update check failed";
                if (manual) StatusText.Text = "Update check failed: " + ex.Message;
            });
        }
        finally
        {
            _versionCheckRunning = false;
            await Dispatcher.UIThread.InvokeAsync(() => CheckUpdatesButton.IsEnabled = true);
        }
    }

    private void ApplyUpdateResult(UpdateCheckResult result, bool manual)
    {
        CurrentVersionText.Text = "v" + result.CurrentVersion;
        _latestReleaseUrl = string.IsNullOrWhiteSpace(result.ReleaseUrl)
            ? VersionChecker.RepoUrl + "/releases"
            : result.ReleaseUrl;
        _latestTag = result.TagName;

        UpdateStatusText.Text = result.Message;
        ToolTip.SetTip(UpdateBadgeButton, "Open " + _latestReleaseUrl);

        switch (result.Status)
        {
            case UpdateStatus.UpToDate:
                UpdateBadgeButton.Background = Brush.Parse("#0D3B22");
                UpdateBadgeButton.BorderBrush = Brush.Parse("#1BD96A");
                UpdateStatusText.Foreground = Brush.Parse("#1BD96A");
                UpdateBanner.IsVisible = false;
                if (manual)
                    StatusText.Text = $"Monana is up to date (v{result.CurrentVersion}).";
                break;

            case UpdateStatus.UpdateAvailable:
                UpdateBadgeButton.Background = Brush.Parse("#1BD96A");
                UpdateBadgeButton.BorderBrush = Brush.Parse("#1BD96A");
                UpdateStatusText.Foreground = Brush.Parse("#0B0D10");
                UpdateStatusText.Text = $"{result.TagName} available";

                if (manual || _dismissedTag != result.TagName)
                {
                    UpdateBannerTitle.Text = $"Monana {result.TagName} is available!";
                    UpdateBannerSubtitle.Text =
                        $"You are running v{result.CurrentVersion}. Download the latest release from GitHub ({VersionChecker.RepoUrl}).";
                    UpdateBanner.IsVisible = true;
                }

                StatusText.Text = $"A new version of Monana is available: {result.TagName} (you have v{result.CurrentVersion}). " +
                                  "Click Download or the green update badge to get it.";
                break;

            case UpdateStatus.NoPublicRelease:
                UpdateBadgeButton.Background = Brush.Parse("#27292E");
                UpdateBadgeButton.BorderBrush = Brush.Parse("#34363C");
                UpdateStatusText.Foreground = Brush.Parse("#B0BAC5");
                UpdateBanner.IsVisible = false;
                StatusText.Text = $"Checked {VersionChecker.RepoUrl}: no public releases found yet. " +
                                  $"You are running v{result.CurrentVersion}.";
                break;

            default:
                UpdateBadgeButton.Background = Brush.Parse("#3A3018");
                UpdateBadgeButton.BorderBrush = Brush.Parse("#F5C542");
                UpdateStatusText.Foreground = Brush.Parse("#F5C542");
                if (manual)
                    StatusText.Text = $"Version check failed ({result.Message}). Visit {VersionChecker.RepoUrl}/releases to check manually.";
                break;
        }
    }

    private void OpenLatestRelease()
    {
        _ = OpenExternalUrlAsync(_latestReleaseUrl);
    }

    private void DismissUpdateBanner()
    {
        _dismissedTag = _latestTag;
        UpdateBanner.IsVisible = false;
    }

    private async Task OpenExternalUrlAsync(string url)
    {
        try
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                await Launcher.LaunchUriAsync(uri);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Couldn't open link: " + ex.Message;
        }
    }
}
