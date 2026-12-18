using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using LaunchFlow.Models;
using LaunchFlow.Services;

namespace LaunchFlow.UI.ViewModels;

public sealed record DisplayTile(MonitorChoice Screen, double Left, double Top, double Width, double Height) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string CountLabel { get; private set; } = "";
    public string Description { get; private set; } = "";
    public void Refresh(IEnumerable<SitePlacement> sites)
    {
        var assigned = sites.Where(s => s.CanPlace && s.Screen == Screen).Select(s => s.Name).ToList();
        CountLabel = assigned.Count == 1 ? "1 site" : $"{assigned.Count} sites";
        Description = string.Join(Environment.NewLine, assigned.Prepend(Screen.Name));
        PropertyChanged?.Invoke(this,new(nameof(CountLabel)));
        PropertyChanged?.Invoke(this,new(nameof(Description)));
    }
    public string Label => $"{Screen.Index + 1}" + (Screen.IsPrimary ? "  ★" : "");
}

public sealed class SitePlacement(WebsiteWorkflow site, MonitorChoice? initial) : INotifyPropertyChanged
{
    public Guid Id { get; } = site.Id;
    public string Name { get; } = site.Name;
    public string Detail { get; } = site.Browser + (site.Enabled ? "" : " · Disabled");
    public bool CanPlace { get; } = !site.Browser.Contains("Default", StringComparison.OrdinalIgnoreCase);
    private MonitorChoice? _screen = initial;
    public MonitorChoice? Screen
    {
        get => _screen;
        set
        {
            if (value is null || !CanPlace || value == _screen) return;
            _screen = value;
            PropertyChanged?.Invoke(this, new(nameof(Screen)));
        }
    }
    private readonly MonitorChoice? _original = initial;
    public bool Changed => _screen != _original;
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class StudioViewModel
{
    public IReadOnlyList<MonitorChoice> Screens { get; }
    public List<DisplayTile> Displays { get; } = [];
    public List<SitePlacement> Sites { get; }
    public List<AdapterOption> Options { get; }
    public AdapterOption Adapter { get; set; }
    public ObservableCollection<RunReceipt> History { get; }
    public bool RecordHistory { get; set; }
    public ICommand ClearHistory { get; }
    public string Overview { get; }
    public double MapWidth { get; }
    public double MapHeight { get; }

    public StudioViewModel(Configuration config, IReadOnlyList<MonitorChoice> screens, AdapterOption[] adapters)
    {
        Screens = screens;
        int left = screens.Min(m => m.Bounds.Left), top = screens.Min(m => m.Bounds.Top);
        MapWidth = screens.Max(m => m.Bounds.Right) - left;
        MapHeight = screens.Max(m => m.Bounds.Bottom) - top;
        foreach (var m in screens)
            Displays.Add(new(m, m.Bounds.Left-left, m.Bounds.Top-top, m.Bounds.Width, m.Bounds.Height));
        Sites = config.Workflows.Select(w => new SitePlacement(w, screens.FirstOrDefault(m =>
            string.IsNullOrWhiteSpace(w.MonitorDeviceName) ? m.Index == w.MonitorIndex :
            string.Equals(m.DeviceName,w.MonitorDeviceName,StringComparison.OrdinalIgnoreCase)))).ToList();
        void RefreshTiles()
        {
            foreach (var display in Displays) display.Refresh(Sites);
        }
        foreach (var site in Sites) site.PropertyChanged += (_,_) => RefreshTiles();
        RefreshTiles();
        Options = [new("", "Run immediately", true), new("*", "Any active adapter with an IP", false), .. adapters];
        Adapter = Options.FirstOrDefault(a => a.Id == (config.StartupAdapter ?? ""))
            ?? new(config.StartupAdapter!, "Saved adapter unavailable · will wait", false);
        if (!Options.Contains(Adapter)) Options.Add(Adapter);
        History = new(config.History);
        RecordHistory = config.RecordHistory;
        ClearHistory = new ClearCommand(History.Clear);
        Overview = $"{config.Workflows.Count(w=>w.Enabled)} of {Sites.Count} sites enabled     /     {screens.Count} screens     /     {config.Workspaces.Count} workspaces";
    }

    public void Assign(SitePlacement site, MonitorChoice screen)
    {
        if (Sites.Contains(site) && Screens.Contains(screen)) site.Screen = screen;
    }

    public bool CanApply(Configuration config, IReadOnlyList<MonitorChoice> screens) =>
        Sites.Where(s => s.Changed).All(s =>
            screens.Any(m => m.DeviceName == s.Screen!.DeviceName && m.Index == s.Screen.Index) &&
            config.Workflows.Count(w => w.Id == s.Id) == 1);

    public void Apply(Configuration target)
    {
        target.StartupAdapter = Adapter.Id;
        target.RecordHistory = RecordHistory;
        target.History = History.ToList();
        foreach (var site in Sites.Where(s => s.Changed))
        {
            var workflow = target.Workflows.Single(w => w.Id == site.Id);
            workflow.MonitorIndex = site.Screen!.Index;
            workflow.MonitorDeviceName = site.Screen.DeviceName;
        }
    }

    private sealed class ClearCommand(Action clear) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add {} remove {} }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => clear();
    }
}
