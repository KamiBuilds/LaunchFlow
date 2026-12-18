using MessageBox = System.Windows.MessageBox;
using System.Windows;
using LaunchFlow.Models;
using LaunchFlow.Services;
using LaunchFlow.UI.ViewModels;

namespace LaunchFlow;

public partial class MainWindow
{
    private WorkspaceStudio? _studio;
    private long _networkTicket;

    private async Task RunWhenReadyAsync()
    {
        var ticket = ++_networkTicket;
        var session = VaultDatabase.Current.SessionGeneration;
        var config = _configuration;
        var revision = _workspaceRevision;
        var adapter = config.StartupAdapter;
        bool Current() => ticket == _networkTicket && !_exiting && !_windowsLocked &&
            !_vaultLockInProgress && _studio is null && ReferenceEquals(config, _configuration) &&
            session == VaultDatabase.Current.SessionGeneration && revision == _workspaceRevision;
        if (!string.IsNullOrEmpty(adapter))
        {
            AppendLog("Waiting up to 90 seconds for the selected network before automatic launch.");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (Current())
            {
                AdapterOption[] options;
                try { options = await Task.Run(StartupNetwork.Read); }
                catch (Exception) { AppendLog("Network check failed. Automatic launch skipped."); return; }
                if (!Current()) return;
                if (clock.Elapsed >= TimeSpan.FromSeconds(90))
                {
                    AppendLog("Network unavailable. Automatic launch skipped. Use Run all when ready.");
                    return;
                }
                if (StartupNetwork.Ready(adapter, options)) break;
                await Task.Delay(2000);
            }
        }
        if (Current()) await RunEnabledAsync();
    }

    private void RecordRun(RunReceipt receipt)
    {
        if (!_configuration.RecordHistory || !VaultDatabase.Current.IsUnlocked || _windowsLocked ||
            _vaultLockInProgress || _exiting) return;
        _configuration.AddReceipt(receipt);
        if (_editorSession.IsDirty || _saveInProgress) return; // Included in the next editor commit.
        try
        {
            _store.SaveDurable(_configuration, VaultDatabase.Current.SessionGeneration);
            _store.NoteCommittedExternally();
        }
        catch (Exception) { AppendLog("Run history could not be saved to the vault."); }
    }

    private void OpenStudio_Click(object sender, RoutedEventArgs e)
    {
        bool Busy() => _windowsLocked || _vaultLockInProgress || _exiting || _runUi.IsRunning ||
            _runner.IsRunning || _teachUi.IsBusy || _studio is not null;
        if (Busy()) { AppendLog("Finish the current operation before opening the dashboard."); return; }
        if (!RequireMasterPassword() || Busy() || !SaveAll() || Busy()) return;
        _networkTicket++;
        var session = VaultDatabase.Current.SessionGeneration;
        var config = _configuration;
        var revision = _workspaceRevision;
        var model = new StudioViewModel(config, MonitorService.GetMonitors(), StartupNetwork.Read());
        var dialog = new WorkspaceStudio(model) { Owner = this };
        _studio = dialog;
        try { if (dialog.ShowDialog() != true) return; }
        finally { _studio = null; }
        if (Busy() || !ReferenceEquals(config,_configuration) || _editorSession.IsDirty ||
            revision != _workspaceRevision || !VaultDatabase.Current.IsUnlocked ||
            session != VaultDatabase.Current.SessionGeneration) return;

        var screens = MonitorService.GetMonitors();
        if (!model.CanApply(config, screens))
        {
            MessageBox.Show(this, "Displays or sites changed. Reopen the dashboard to review the layout.");
            return;
        }
        try
        {
            var candidate = System.Text.Json.JsonSerializer.Deserialize<Configuration>(
                System.Text.Json.JsonSerializer.Serialize(config))!;
            model.Apply(candidate);
            _store.SaveDurable(candidate,session);
        }
        catch (Exception)
        {
            MessageBox.Show(this,"Dashboard changes could not be saved. Your previous settings are unchanged.");
            return;
        }
        model.Apply(config);
        _store.NoteCommittedExternally();
        if (model.Sites.Any(s => s.Changed))
        {
            _workspaceRevision++;
            if (_editorSession.Selection is { } selected)
            {
                _loadingEditor = true;
                try
                {
                    MonitorCombo.ItemsSource = screens;
                    MonitorCombo.SelectedItem = MonitorService.Resolve(selected, screens);
                    _monitorSelectionChanged = false;
                }
                finally { _loadingEditor = false; }
            }
            UpdateRunButtons();
        }
        AppendLog("Workspace dashboard saved.");
        if (dialog.RunRequested) _ = RunEnabledAsync();
    }
}
