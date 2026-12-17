using System.Windows;
using LaunchFlow.Models;
using LaunchFlow.Services;

namespace LaunchFlow;

public partial class WorkspacePreviewWindow : Window
{
    private sealed record PreviewRow(string Name, string Monitor, string Browser, string Status);

    public WorkspacePreviewWindow(WorkspaceProfile profile, Configuration config)
    {
        InitializeComponent();
        Heading.Text = profile.Name;
        var monitors = MonitorService.GetMonitors();
        var policy = EnterprisePolicy.Current;
        WorkflowRows.ItemsSource = profile.Resolve(config).Select(workflow =>
        {
            var monitor = MonitorService.Resolve(workflow, monitors);
            var ready = !policy.DisableAutomation && policy.IsUrlAllowed(workflow.StartUrl);
            var available = BrowserInstallations.IsInstalled(workflow.Browser);
            var placement = !workflow.Browser.Contains("Firefox", StringComparison.OrdinalIgnoreCase) &&
                workflow.Browser != BrowserInstallations.DefaultBrowser;
            var fallback = !string.IsNullOrWhiteSpace(workflow.MonitorDeviceName) &&
                !string.Equals(workflow.MonitorDeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase);
            var status = !ready ? "Policy blocked" : !available ? "Browser setup" :
                !placement ? "Browser chooses screen" : fallback ? "Primary fallback" : "Ready";
            return new PreviewRow(workflow.Name, placement ? monitor.Name : "Automatic", workflow.Browser, status);
        }).ToArray();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
