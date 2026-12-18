using System.Text.Json;
using LaunchFlow.Models;
using LaunchFlow.Services;

namespace LaunchFlow;

public static class DesktopData
{
    public static Configuration Copy(Configuration source) =>
        JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(source))!;

    public static void PrepareImport(Configuration config)
    {
        config.RunOnAppStart = config.RunOnUnlock = config.StartWithWindows = false;
        config.KeePassDatabasePath = config.KeePassKeyFilePath = null;
        foreach (var site in config.Workflows)
        {
            site.Enabled = false;
            site.KeepassEntryPath = null;
            site.Browser = site.Browser.Contains("Firefox", StringComparison.OrdinalIgnoreCase) ? "Firefox" :
                site.Browser.Contains("Default", StringComparison.OrdinalIgnoreCase) ? "Default browser (open only)" : "Chromium";
            site.MonitorDeviceName = "";
            site.MonitorIndex = -1;
            ResetTrust(site);
        }
    }

    public static void ResetTrust(WebsiteWorkflow site)
    {
        site.CredentialOrigin = site.PasswordCredentialOrigin = "";
        site.ApprovedLoginOrigins.Clear();
    }

    public static bool SafeUrl(string url, bool login) =>
        Uri.TryCreate(url,UriKind.Absolute,out var uri) && (uri.Scheme=="https" || (!login && uri.Scheme=="http"))
        && string.IsNullOrEmpty(uri.UserInfo) && EnterprisePolicy.Current.IsUrlAllowed(url);
}
