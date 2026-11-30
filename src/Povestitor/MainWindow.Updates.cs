using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using Povestitor.Services;

namespace Povestitor;

/// <summary>
/// New versions: looked for at start-up only when turned on in Settings, shown as a dot on the Settings key and an UPDATE TO
/// key in Settings. The installed copy downloads, checks and runs the installer, then closes; the portable copy opens the page.
/// </summary>
public partial class MainWindow
{
    private Updates.Release? _update;

    private async Task CheckForUpdateAsync(bool announce)
    {
        if (!Settings.CheckUpdates) return;
        UpdateInfo.Text = "Looking for a new version…";
        try { _update = await Updates.NewerAsync(CancellationToken.None); }
        catch (Exception ex) { UpdateInfo.Text = "Couldn't reach GitHub: " + ex.Message; return; }
        ShowUpdate();
        if (_update != null && announce) ShowToast($"Povestitor {_update.Version} is out: open Settings to update.");
    }

    private void ShowUpdate()
    {
        var ready = _update != null;
        UpdateDot.Visibility = UpdateNowButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(SettingsButton, ready ? "Settings and shortcuts, a new version is ready" : "Settings and shortcuts");
        if (_update is not { } release) { UpdateInfo.Text = $"You have the newest version ({Updates.Current})."; return; }
        UpdateNowButton.Content = $"UPDATE TO {release.Version}";
        UpdateInfo.Text = LibraryStore.Installed
            ? "Downloads the installer from GitHub, checks it, runs it and closes Povestitor. Your library stays."
            : "Opens the Releases page: download the new zip and copy your Data folder into it.";
    }

    /// <summary>For --updatetest: a found version shows the dot on the Settings key and the UPDATE TO key.</summary>
    internal bool ShowsFoundUpdate(Updates.Release release)
    {
        _update = release;
        ShowUpdate();
        return UpdateDot.Visibility == Visibility.Visible && (string)UpdateNowButton.Content == $"UPDATE TO {release.Version}"
            && AutomationProperties.GetName(SettingsButton).Contains("new version");
    }

    private void Updates_Click(object sender, RoutedEventArgs e)
    {
        Settings.CheckUpdates = UpdatesCheck.IsChecked == true;
        MarkDirty();
        if (Settings.CheckUpdates) { _ = CheckForUpdateAsync(false); return; }
        _update = null;
        ShowUpdate();
        UpdateInfo.Text = "";
    }

    private async void UpdateNow_Click(object sender, RoutedEventArgs e)
    {
        if (_update is not { } release) return;
        if (!LibraryStore.Installed || release.SetupUrl == null)
        {
            Process.Start(new ProcessStartInfo(release.Page) { UseShellExecute = true });
            return;
        }

        UpdateNowButton.IsEnabled = false;
        var progress = new Progress<double>(f => UpdateInfo.Text = $"Downloading the installer… {f:0%}");
        try
        {
            var setup = await Updates.DownloadSetupAsync(release, progress, CancellationToken.None);
            SaveNow();
            Process.Start(new ProcessStartInfo(setup) { UseShellExecute = true });
            Close();
        }
        catch (Exception ex)
        {
            UpdateInfo.Text = "The update failed: " + ex.Message;
            UpdateNowButton.IsEnabled = true;
        }
    }
}
