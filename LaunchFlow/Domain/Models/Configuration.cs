using System.Text.Json;
using System.Text.Json.Serialization;

namespace LaunchFlow.Models;

public sealed class Configuration
{
    public string StartupAdapter { get; set; } = "";
    public bool RecordHistory { get; set; } = true;
    private List<RunReceipt> _history = new();
    public List<RunReceipt> History
    {
        get => _history;
        set => _history = value?.Where(r => r is not null).Take(50).ToList() ?? new();
    }
    public void AddReceipt(RunReceipt receipt) => History = History.Prepend(receipt).Take(50).ToList();

    public List<WebsiteWorkflow> Workflows { get; set; } = new();
    private List<WorkspaceProfile> _workspaces = new();
    public List<WorkspaceProfile> Workspaces { get => _workspaces; set => _workspaces = value ?? new(); }
    public string UiLanguage { get; set; } = "auto";
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalSettings { get; set; }
    public bool StartWithWindows { get; set; }
    public bool RunOnUnlock { get; set; }
    public bool RunOnAppStart { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public int UnlockDelaySeconds { get; set; } = 5;
    public int VaultLockMinutes { get; set; } = 10;
    public string GlobalShortcut { get; set; } = "Ctrl+M";
    public bool ShortcutTipShown { get; set; }
    // Encrypted, persistent one-time guidance for the first website.
    public bool FirstWebsiteGuidanceShown { get; set; }
    public bool TrayNotificationsEnabled { get; set; } = true;
    public bool WelcomeChecklistShown { get; set; }
    public bool DiagnosticsLogEnabled { get; set; }
    public bool SealBrowserProfilesOnLock { get; set; } = true;
    public bool PreferTaskSchedulerAutostart { get; set; }
    public bool WindowsHelloUnlockEnabled { get; set; }
    public bool CheckUpdatesOnStartup { get; set; }
    public bool PreserveDashboardPage { get; set; }
    public bool ParallelOpenOnly { get; set; }
    public string? UpdateFeedUrl { get; set; }
    public string? KeePassDatabasePath { get; set; }
    public string? KeePassKeyFilePath { get; set; }
}

public sealed record RunReceipt(DateTimeOffset Ended, long Milliseconds, int Finished, int Failed, int Alerts)
{
    [JsonIgnore] public string Summary =>
        $"{Ended.LocalDateTime:g}   ·   {Milliseconds / 1000.0:0.0}s     {Finished} finished     {Failed} failed     {Alerts} alerts";
}
