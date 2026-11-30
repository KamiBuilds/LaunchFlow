using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using LaunchFlow.Models;
using LaunchFlow.Services;
using Microsoft.Win32;
using Microsoft.Playwright;
using Forms = System.Windows.Forms;
using ComboBox = System.Windows.Controls.ComboBox;
using MessageBox = System.Windows.MessageBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace LaunchFlow;

/// <summary>Keyboard shortcuts, navigation state and authorized Settings selection.</summary>
public partial class MainWindow
{
    /// <summary>
    /// Keep the primary Run / Stop group centered at compact window widths.
    /// The Save button still indicates unsaved changes through its weight and
    /// tooltip, even when the longer status caption has to be hidden.
    /// </summary>
    private void ActionToolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (SaveStatusLabel is null) return; // Resize can fire during XAML construction.
        SaveStatusLabel.Visibility =
            e.NewSize.Width < 940 ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool TrySetShortcut(string shortcut)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (!_shortcuts.TrySet(handle, shortcut, HotkeyId))
        {
            AppendLog($"Shortcut {shortcut} is reserved or already in use by another app.");
            return false;
        }
        ShortcutBox.Text = shortcut;
        ShortcutHelpLabel.Text = $"{shortcut} is active even while LaunchFlow is hidden in the tray.";
        ShortcutHelpLabel.Foreground = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromRgb(0x86, 0xDB, 0xF3));
        AppendLog($"Global shortcut activated: {shortcut}.");
        return true;
    }

    private void CaptureShortcut_Click(object sender, RoutedEventArgs e)
    {
        _capturingShortcut = true;
        CaptureButton.Content = "Press keys…";
        ShortcutHelpLabel.Text = "Press Ctrl, Alt or Shift together with a letter or function key. Esc cancels.";
        Focus();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_capturingShortcut) return;
        if (e.Key == Key.Escape)
        {
            _capturingShortcut = false;
            CaptureButton.Content = "Change shortcut";
            RestoreShortcutHelp();
            e.Handled = true;
            return;
        }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        var modifiers = Keyboard.Modifiers;
        var bits = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) bits.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) bits.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) bits.Add("Shift");
        if (bits.Count == 0) { ShortcutHelpLabel.Text = "A modifier (Ctrl, Alt or Shift) is required."; return; }
        bits.Add(key.ToString());
        var requested = string.Join("+", bits);
        _capturingShortcut = false;
        CaptureButton.Content = "Change shortcut";
        e.Handled = true;
        var ownedVaultSession = VaultDatabase.Current.SessionGeneration;
        var ownedConfig = _configuration;
        if (!VaultDatabase.Current.IsUnlocked || _windowsLocked ||
            _vaultLockInProgress || _exiting)
        {
            RestoreShortcutHelp();
            MessageBox.Show(this, "Unlock the vault before changing the shortcut.",
                "Shortcut not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var oldActive = _shortcuts.ActiveShortcut;
        var registered = false;
        try
        {
            if (!TrySetShortcut(requested))
            {
                RestoreShortcutHelp();
                MessageBox.Show(this, $"The shortcut {requested} is unavailable. Try another.",
                    "Shortcut unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            registered = true;
            if (VaultDatabase.Current.SessionGeneration != ownedVaultSession ||
                !VaultDatabase.Current.IsUnlocked || _windowsLocked ||
                _vaultLockInProgress || _exiting ||
                !ReferenceEquals(ownedConfig, _configuration))
                throw new InvalidOperationException("Vault or settings changed during shortcut update.");

            // Never update the in-memory saved shortcut until the encrypted
            // commit succeeds. Revert OS registration if it fails.
            var snapshot = System.Text.Json.JsonSerializer.Deserialize<Configuration>(
                System.Text.Json.JsonSerializer.Serialize(ownedConfig))
                ?? throw new InvalidOperationException("Could not snapshot shortcut settings.");
            snapshot.GlobalShortcut = requested;
            _store.SaveDurable(snapshot, ownedVaultSession);
            ownedConfig.GlobalShortcut = requested;
        }
        catch (Exception ex)
        {
            AppendLog("Shortcut save not confirmed: " + ex.GetType().Name);
            if (registered)
            {
                var handle = new WindowInteropHelper(this).Handle;
                if (string.IsNullOrEmpty(oldActive)) _shortcuts.Clear(handle, HotkeyId);
                else if (!_shortcuts.TrySet(handle, oldActive, HotkeyId))
                {
                    _shortcuts.Clear(handle, HotkeyId);
                    AppendLog("Previous global shortcut could not be restored.");
                }
            }
            RestoreShortcutHelp();
            MessageBox.Show(this,
                "The shortcut change could not be saved. The previous shortcut was restored where possible. " +
                "If a storage error occurred, restart LaunchFlow to confirm your saved setting.",
                "Shortcut not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RestoreShortcutHelp()
    {
        var active = _shortcuts.ActiveShortcut;
        ShortcutBox.Text = string.IsNullOrEmpty(active)
            ? (string.IsNullOrWhiteSpace(_configuration.GlobalShortcut)
                ? "Ctrl+M" : _configuration.GlobalShortcut)
            : active;
        ShortcutHelpLabel.Text = string.IsNullOrEmpty(active)
            ? "This shortcut is not active. Choose another in Settings → Shortcuts."
            : $"{active} is active even while LaunchFlow is hidden in the tray.";
        ShortcutHelpLabel.Foreground = new System.Windows.Media.SolidColorBrush(
            string.IsNullOrEmpty(active)
                ? System.Windows.Media.Color.FromRgb(0xFF, 0xA9, 0x89)
                : System.Windows.Media.Color.FromRgb(0x86, 0xDB, 0xF3));
    }

    private bool ConfirmDiscardPendingCredentialEntry()
    {
        if (_windowsLocked || _vaultLockInProgress || _exiting ||
            (UsernameBox.Text.Length == 0 && PasswordInput.Password.Length == 0))
            return true;
        var config = _configuration;
        var workflow = _editorSession.Selection;
        var revision = _workspaceRevision;
        var vaultSession = VaultDatabase.Current.SessionGeneration;
        var answer = MessageBox.Show(this,
            "You have entered credentials that have not been saved. Discard them and leave Passwords?",
            "Discard unsaved login details?", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        return answer == MessageBoxResult.Yes &&
            ReferenceEquals(config, _configuration) &&
            ReferenceEquals(workflow, _editorSession.Selection) &&
            revision == _workspaceRevision &&
            vaultSession == VaultDatabase.Current.SessionGeneration &&
            VaultDatabase.Current.IsUnlocked && !_windowsLocked &&
            !_vaultLockInProgress && !_exiting;
    }

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        SidebarPanel.Visibility = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarColumn.Width = new GridLength(_sidebarCollapsed ? 0 : 245);
        SidebarToggleButton.Content = _sidebarCollapsed ? "❯" : "❮";
    }

    // The navigation controls use the same MainTabs content and auth flow.
    private void TopNavigation_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, WorkflowsNav)) MainTabs.SelectedIndex = 0;
        else if (ReferenceEquals(sender, SettingsNav)) MainTabs.SelectedIndex = 1;
        SyncTopNavigation();
    }

    private void SyncTopNavigation()
    {
        WorkflowsNav.IsChecked = MainTabs.SelectedIndex == 0;
        SettingsNav.IsChecked = MainTabs.SelectedIndex == 1;
    }

    private void EditSelectedWebsiteLogin_Click(object sender, RoutedEventArgs e)
    {
        if (_editorSession.Selection is null || _vaultLockInProgress ||
            _windowsLocked || _exiting || !VaultDatabase.Current.IsUnlocked ||
            !SaveAll()) return;

        // Keep existing password-session gating and exact selected-site ownership.
        MainTabs.SelectedIndex = 1;
        SettingsTabs.SelectedIndex = 1;
        if (PasswordSessionIsValid())
        {
            SyncPasswordWebsiteSelector();
            UsernameBox.Focus();
        }
    }

    // The password editor is a secured Settings category, not a separate
    // top-level workspace. Authorization is required before showing it; leaving
    // the category clears pending secret inputs but retains the one-hour session.
    private void SettingsTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_configuration is null || SettingsTabs is null || MainTabs is null ||
            UsernameBox is null || PasswordInput is null || _revertingTab ||
            !ReferenceEquals(e.OriginalSource, SettingsTabs) || MainTabs.SelectedIndex != 1)
            return;
        if (e.RemovedItems.Contains(SettingsTabs.Items[1]) &&
            SettingsTabs.SelectedIndex != 1 && !ConfirmDiscardPendingCredentialEntry())
        {
            _revertingTab = true;
            try { SettingsTabs.SelectedIndex = 1; }
            finally { _revertingTab = false; }
            return;
        }
        UpdatePasswordSettingsAccess();
    }

    private void UpdatePasswordSettingsAccess()
    {
        if (SettingsTabs.SelectedIndex == 1)
        {
            if (!PasswordSessionIsValid() && !RequireMasterPassword())
            {
                _revertingTab = true;
                try { SettingsTabs.SelectedIndex = 0; }
                finally { _revertingTab = false; }
                ClearCredentialEditor();
                return;
            }
            if (_editorSession.Selection is not null) LoadCredentialEditor(_editorSession.Selection);
            PasswordSessionTimer_Tick(null, EventArgs.Empty);
        }
        else
        {
            // Never leave unsaved credential input values in inactive tabs.
            ClearCredentialEditor();
        }
    }

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_configuration is null || MainTabs is null || SettingsTabs is null ||
            WorkflowsNav is null || SettingsNav is null ||
            UsernameBox is null || PasswordInput is null) return;
        if (!ReferenceEquals(e.OriginalSource, MainTabs)) return;
        if (_revertingTab) { SyncTopNavigation(); return; }
        if (MainTabs.SelectedIndex != 1 && SettingsTabs.SelectedIndex == 1 &&
            !ConfirmDiscardPendingCredentialEntry())
        {
            _revertingTab = true;
            try { MainTabs.SelectedIndex = 1; }
            finally { _revertingTab = false; }
            SyncTopNavigation();
            return;
        }
        // Preserve pending website edits before navigating away, including
        // navigation into Settings. Password inputs are still explicit-save only.
        try { ApplyCurrentEditor(); }
        catch (Exception ex) { AppendLog("Could not preserve website edits during navigation: " + ex.GetType().Name); }
        if (MainTabs.SelectedIndex == 1)
            UpdatePasswordSettingsAccess();
        else
            ClearCredentialEditor();
        SyncTopNavigation();
    }

}
