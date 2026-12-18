using System.Windows;
using LaunchFlow.UI.ViewModels;

namespace LaunchFlow;

public partial class WorkspaceStudio : Window
{
    public bool RunRequested { get; private set; }

    public WorkspaceStudio(StudioViewModel model)
    {
        InitializeComponent();
        DataContext = model;
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
    }

    private bool _identifying;

    private async void Identify(object sender, RoutedEventArgs e)
    {
        if (_identifying) return;
        _identifying = true;
        var labels = new List<Window>();
        try
        {
            foreach (var tile in ((StudioViewModel)DataContext).Displays)
            {
                var label = new Window
                {
                    Owner = this, ShowActivated = false, ShowInTaskbar = false, Topmost = true,
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                    Width = 180, Height = 110, Background = Background,
                    Content = new System.Windows.Controls.TextBlock
                    {
                        Text = tile.Label, FontSize = 48,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                labels.Add(label);
                var b = tile.Screen.Bounds;
                label.SourceInitialized += (_,_) => SetWindowPos(
                    new System.Windows.Interop.WindowInteropHelper(label).Handle, 0,
                    b.Left + 32, b.Top + 32, 0, 0, 0x15);
                label.Show();
            }
            await Task.Delay(2500);
        }
        finally
        {
            foreach (var label in labels.Where(l => l.IsVisible)) label.Close();
            _identifying = false;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);

    private SitePlacement? _dragged;

    private void DragSite(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed &&
            sender is FrameworkElement { DataContext: SitePlacement site } source)
        {
            _dragged = site;
            try { System.Windows.DragDrop.DoDragDrop(source, "LaunchFlow site", System.Windows.DragDropEffects.Move); }
            finally { _dragged = null; }
        }
    }

    private void DropSite(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DisplayTile tile } &&
            _dragged is { } site)
            ((StudioViewModel)DataContext).Assign(site,tile.Screen);
    }

    private void Save(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Run(object sender, RoutedEventArgs e) { RunRequested = true; DialogResult = true; }
}
