using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LaunchFlow.Models;
using LaunchFlow.Services;
using LaunchFlow.UI.ViewModels;

namespace LaunchFlow;

public sealed partial class Shell : Window
{
    private readonly VaultDatabase vault;
    private readonly AutomationEngine engine = new(new CredentialVault());
    private Configuration config = new();
    private readonly ContentControl page = new() { HorizontalContentAlignment=HorizontalAlignment.Stretch };
    private readonly TextBlock notice = Text("",13,"#95E4D9");
    private readonly Button stop = new() { Content="Cancel run", IsVisible=false };
    private readonly Button secure = new() { Content="Lock", IsVisible=false };
    private CancellationTokenSource? active;
    private bool readyToClose, closing, working, firstUnlock=true;
    private readonly DispatcherTimer idle = new() { Interval=TimeSpan.FromSeconds(15) };
    private DateTime lastInput = DateTime.UtcNow;
    private readonly IBrush panel = Brush.Parse("#182639");

    private readonly CancellationTokenSource lifetime=new();
    private readonly SessionEdges session=new();
    private bool? sessionAvailable;
    private bool shouldResume;
    private volatile bool placementFailed;

    private void SessionChanged(bool? state)
    {
        if (closing) return;
        sessionAvailable=state.HasValue;
        if (!session.Observe(state)) return;
        if (session.Locked)
        {
            shouldResume=active!=null && config.RunOnUnlock;
            _=LockAsync();
        }
        else
        {
            if (shouldResume) { Show(); WindowState=WindowState.Normal; Activate(); }
            if (!locking) UnlockPage();
        }
    }

    public Shell(VaultDatabase database,bool watchSession=false)
    {
        vault=database;
        Title="LaunchFlow";
        Width=940; Height=720; MinWidth=560; MinHeight=460;
        Background=Brush.Parse("#0B1321");
        var root=new DockPanel { Margin=new Thickness(26,20) };
        var top=new DockPanel { Margin=new Thickness(0,0,0,18) };
        DockPanel.SetDock(top,Dock.Top);
        var actions=Row(stop,secure);
        DockPanel.SetDock(actions,Dock.Right);
        top.Children.Add(actions);
        top.Children.Add(Text("LaunchFlow",24,"#66E0CF"));
        root.Children.Add(top);
        notice.Margin=new Thickness(0,12,0,0);
        DockPanel.SetDock(notice,Dock.Bottom);
        root.Children.Add(notice);
        root.Children.Add(new ScrollViewer { Content=page });
        Content=root;
        stop.Click+=(_,_)=>runCancellation?.Cancel();
        secure.Click+=async (_,_)=>await LockAsync();
        Closing+=async (_,e)=>{
            if (readyToClose) return;
            e.Cancel=true;
            if (closing) return;
            closing=true;
            if (await LockAsync())
            {
                await engine.DisposeAsync();
                readyToClose=true;
                Dispatcher.UIThread.Post(Close);
            }
            else closing=false;
        };
        PointerMoved+=(_,_)=>lastInput=DateTime.UtcNow;
        KeyDown+=(_,_)=>lastInput=DateTime.UtcNow;
        idle.Tick+=async (_,_)=>{
            if (active!=null && DateTime.UtcNow-lastInput>=TimeSpan.FromMinutes(Math.Clamp(config.VaultLockMinutes,1,120)))
                await LockAsync();
        };
        engine.OnWorkflowStatus+=(site,status)=>Dispatcher.UIThread.Post(()=>{
            if (active!=null && working) notice.Text=$"{site}   ·   {status}";
        });
        engine.ApproveCredentialOriginAsync=ApproveOrigin;
        engine.PlacementUnavailable+=()=>placementFailed=true;
        UnlockPage();
        if (watchSession)
        {
            AttachShortcuts();
            Opened+=(_,_)=>_ = SessionProbe.Watch(SessionChanged,lifetime.Token);
            Closed+=(_,_)=>lifetime.Cancel();
        }
    }

    private static TextBlock Text(string value,int size=14,string color="#DFEAF4") => new()
    {
        Text=value, FontSize=size, TextWrapping=TextWrapping.Wrap, Foreground=Brush.Parse(color),
        VerticalAlignment=VerticalAlignment.Center
    };
    private static StackPanel Stack(params Control[] items)
    {
        var stack=new StackPanel { Spacing=12 };
        foreach (var item in items) stack.Children.Add(item);
        return stack;
    }
    private static WrapPanel Row(params Control[] items)
    {
        var row=new WrapPanel();
        foreach (var item in items) { item.Margin=new Thickness(0,0,8,5); row.Children.Add(item); }
        return row;
    }
    private Border Card(Control content) => new()
    { Background=panel,Padding=new Thickness(18),CornerRadius=new CornerRadius(12),Child=content };
    private static TextBox Field(string hint,string? value=null,bool secret=false) => new()
    { Watermark=hint, Text=value??"", PasswordChar=secret?'●':'\0', MinHeight=38 };
    private static CheckBox Check(string label,bool value) => new() { Content=label, IsChecked=value };
    private static Button Button(string label,Action action,bool accent=false)
    {
        var b=new Button { Content=label, Padding=new Thickness(15,9), CornerRadius=new CornerRadius(7) };
        if (accent) { b.Background=Brush.Parse("#64DBCA"); b.Foreground=Brush.Parse("#102031"); }
        b.Click+=(_,_)=>action();
        return b;
    }
    private void ShowPage(Control body,string message="")
    {
        onDashboard=false;
        page.Content=body;
        notice.Text=message;
        lastInput=DateTime.UtcNow;
        if (page.Parent is ScrollViewer scroll) scroll.ScrollToHome();
    }
    private Button Command(string label,Func<Task> action,bool accent=false) =>
        Button(label,()=>_ = Perform(action),accent);

    private Task? operation;
    private async Task Perform(Func<Task> action)
    {
        if (working || closing || locking || session.Locked) return;
        working=true;
        page.IsEnabled=false;
        secure.IsEnabled=active!=null;
        notice.Text="Working…";
        try { operation=action(); await operation; }
        catch (OperationCanceledException) { notice.Text="Cancelled."; }
        catch (Exception ex) { notice.Text=$"Could not finish ({ex.GetType().Name}). Check the settings and try again."; }
        finally
        {
            operation=null; working=false; page.IsEnabled=true; secure.IsEnabled=true;
            stop.IsVisible=false;
        }
    }

    private async Task<bool> LockAsync()
    {
        if (locking) return false;
        locking=true;
        idle.Stop();
        secure.IsEnabled=false;
        var old=active;
        active=null;
        failedDashboards.Clear();
        onDashboard=false;
        stopTeaching?.Invoke();
        old?.Cancel();
        if (old!=null) vault.Lock();
        page.Content=null;
        notice.Text="Closing controlled browsers…";
        try
        {
            if (operation is { } pending) { try { await pending; } catch (Exception) { } }
            vault.Lock();
            config=new();
            await engine.CloseSessionsAsync();
            UnlockPage();
            return true;
        }
        catch (Exception)
        {
            secure.IsVisible=true;
            notice.Text="Vault locked. Close remaining browser windows and press Lock to retry cleanup.";
            return false;
        }
        finally { old?.Dispose(); locking=false; secure.IsEnabled=true; }
    }
    private bool locking;

    private void UnlockPage()
    {
        secure.IsVisible=false;
        if (session.Locked)
        {
            ShowPage(Card(Text("Session locked. Unlock the operating system to continue.")));
            return;
        }
        var state=vault.InspectStorage();
        if (state is not (VaultStorageState.Absent or VaultStorageState.PresentNeedsAuthentication))
        {
            ShowPage(Card(Stack(Text("Cannot open this vault",22),
                Text("Check the vault location for linked directories, an incomplete setup or an unsupported version. Preserve the existing files."),
                Button("Check again",UnlockPage))));
            return;
        }
        var create=state==VaultStorageState.Absent;
        var password=Field("Master password",secret:true);
        var repeat=Field("Repeat master password",secret:true);
        repeat.IsVisible=create;
        var submit=Command(create?"Create encrypted vault":"Unlock", async ()=>{
            var key=password.Text??"";
            if (create && (key!=repeat.Text || !PasswordStrength.MeetsMinimum(key)))
            { notice.Text="Use a strong password of at least 12 characters and enter it twice."; return; }
            password.Clear(); repeat.Clear();
            if (create) await Task.Run(()=>vault.Initialize(key,new Configuration()));
            else if (!await Task.Run(()=>vault.Unlock(key))) { notice.Text="Unable to unlock this vault."; return; }
            if (closing || locking || session.Locked) { vault.Lock(); return; }
            DisplayVault();
            var resume=session.ConsumeUnlock() && shouldResume && config.RunOnUnlock;
            shouldResume=false;
            var auto=resume || (firstUnlock && config.RunOnAppStart);
            firstUnlock=false;
            if (auto) await Run(config.Workflows.Where(w=>w.Enabled).ToList(),true,delay:resume?config.UnlockDelaySeconds:0);
        },true);
        submit.IsDefault=true;
        var box=Card(Stack(Text(create?"Set up this device":"Welcome back",26),
            Text(create?"Your master password protects this local vault. Keep a safe copy.":"Unlock your sites and workspaces."),
            password,repeat,submit));
        box.MaxWidth=470; box.Margin=new Thickness(0,75,0,0);
        ShowPage(box);
    }

    public void DisplayVault()
    {
        config=vault.LoadConfiguration();
        active=new();
        secure.IsVisible=true;
        idle.Start();
        Dashboard();
    }

    private MonitorChoice[] RefreshScreens()
    {
        var screens=Screens.All.Select((s,i)=>new MonitorChoice {
            Index=i, IsPrimary=s.IsPrimary, DeviceName=!string.IsNullOrWhiteSpace(s.DisplayName) && Screens.All.Count(other=>other.DisplayName==s.DisplayName)==1
                ? s.DisplayName : $"Screen-{i}",
            Name=$"{i+1}   {s.DisplayName}   {s.Bounds.Width}×{s.Bounds.Height}"+(s.IsPrimary?"  ★":""),
            Bounds=new(s.WorkingArea.X,s.WorkingArea.Y,s.WorkingArea.Width,s.WorkingArea.Height)
        }).ToArray();
        if (screens.Length==0) screens=[new MonitorChoice { Name="Primary", IsPrimary=true, Bounds=new(0,0,1280,720) }];
        MonitorService.SetMonitors(screens);
        return screens;
    }

    private void Dashboard(string message="")
    {
        var screens=RefreshScreens();
        var summary=new StudioViewModel(config,screens,[]);
        var list=Stack(Text("Your workspace",28),Text(summary.Overview,14,"#A3BCCF"),
            Row(Command("Run enabled",()=>Run(config.Workflows.Where(w=>w.Enabled).ToList()),true),
                Button("+ Add website",()=>Edit(null)), Button("Layout",LayoutPage),
                Button("Workspaces",Groups),Button("History",History),Button("Settings",Settings),
                Button("Transfer",Transfer)));
        var retry=config.Workflows.Where(w=>failedDashboards.Contains(w.Id) && w.Enabled &&
            !w.AutoLogin && w.LoginMode=="None" && w.Steps.Count==0 && string.IsNullOrEmpty(w.DestinationUrl)).ToList();
        if (retry.Count>0) list.Children.Add(Command("Retry failed dashboards",()=>Run(retry)));
        if (config.Workflows.Count==0)
            list.Children.Add(Card(Stack(Text("Start with a website",21),
                Text("Choose Add website or use Transfer to import an encrypted LaunchFlow backup."))));
        foreach (var site in config.Workflows)
        {
            var buttons=Row(Button("Edit",()=>Edit(site)),Command("Teach",()=>Teach(site)),
                Command("Duplicate",()=>{
                    var draft=DesktopData.Copy(config);
                    draft.Workflows.Add(site.CloneWithoutCredential());
                    Save(draft,"Disabled copy created without saved credentials.");
                    return Task.CompletedTask;
                }),Command("Run",()=>Run([site])));
            var line=new DockPanel();
            DockPanel.SetDock(buttons,Dock.Right);
            line.Children.Add(buttons);
            var screen=MonitorService.Resolve(site,screens);
            var target=site.Browser is "Chromium" or "Firefox" or "Chrome"?$"Screen {screen.Index+1}":"Automatic screen";
            line.Children.Add(Stack(Text(site.Name,18),Text($"{site.Browser}   ·   {target}   ·   {(site.Enabled?"Enabled":"Off")}",13,"#A3BCCF")));
            list.Children.Add(Card(line));
        }
        ShowPage(list,message);
        onDashboard=true;
    }
}
