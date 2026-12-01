using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using Taletape.Services;

namespace Taletape;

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
        UpdateInfo.Text = Loc.T("s.Updates.Looking");
        try { _update = await Updates.NewerAsync(CancellationToken.None); }
        catch (Exception ex) { UpdateInfo.Text = Loc.F("s.Updates.CantReach", ex.Message); return; }
        ShowUpdate();
        if (_update != null && announce) ShowToast(Loc.F("s.Updates.IsOut", _update.Version));
    }

    private void ShowUpdate()
    {
        var ready = _update != null;
        UpdateDot.Visibility = UpdateNowButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        // The XAML's own name, or the one that mentions the update; both follow a language change.
        SettingsButton.SetResourceReference(AutomationProperties.NameProperty, ready ? "s.Updates.SettingsReady" : "s.Ui.SettingsAndShortcuts");
        if (_update is not { } release) { UpdateInfo.Text = Loc.F("s.Updates.Newest", Updates.Current); return; }
        UpdateNowButton.Content = Loc.F("s.Updates.UpdateTo", release.Version);
        UpdateInfo.Text = LibraryStore.Installed
            ? Loc.T("s.Updates.InstalledInfo")
            : Loc.T("s.Updates.PortableInfo");
    }

    /// <summary>For --updatetest: a found version shows the dot on the Settings key and the UPDATE TO key.</summary>
    internal bool ShowsFoundUpdate(Updates.Release release)
    {
        _update = release;
        ShowUpdate();
        return UpdateDot.Visibility == Visibility.Visible && (string)UpdateNowButton.Content == Loc.F("s.Updates.UpdateTo", release.Version)
            && AutomationProperties.GetName(SettingsButton) == Loc.T("s.Updates.SettingsReady");
    }

    /// <summary>After a language change: the UPDATE TO key, the line under it and the Settings key's name.</summary>
    private void RelabelUpdates()
    {
        ShowUpdate();
        if (!Settings.CheckUpdates) UpdateInfo.Text = "";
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
        var progress = new Progress<double>(f => UpdateInfo.Text = Loc.F("s.Updates.Downloading", f));
        try
        {
            var setup = await Updates.DownloadSetupAsync(release, progress, CancellationToken.None);
            SaveNow();
            Process.Start(new ProcessStartInfo(setup) { UseShellExecute = true });
            Close();
        }
        catch (Exception ex)
        {
            UpdateInfo.Text = Loc.F("s.Updates.Failed", ex.Message);
            UpdateNowButton.IsEnabled = true;
        }
    }
}
