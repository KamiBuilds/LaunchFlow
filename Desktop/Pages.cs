using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LaunchFlow.Models;
using LaunchFlow.Services;
using LaunchFlow.UI.ViewModels;

namespace LaunchFlow;

public sealed partial class Shell
{
    private void Groups()
    {
        var name=Field("New workspace name");
        var list=Stack(Text("Workspaces",26),Text("Save the currently enabled websites as a group. Disabled sites are skipped."),
            name,Row(Command("Save group",()=>{
                var draft=DesktopData.Copy(config);
                if (WorkspaceCatalog.FindByName(draft,name.Text??"")!=null || !draft.Workflows.Any(w=>w.Enabled))
                { notice.Text="Use a new name and enable at least one website."; return Task.CompletedTask; }
                WorkspaceProfile.Capture(draft,name.Text??"");
                Save(draft);
                return Task.CompletedTask;
            },true),Back()));
        foreach (var group in config.Workspaces)
            list.Children.Add(Card(Stack(Text(group.Name,18),Text(string.Join("   ·   ",group.Resolve(config).Select(s=>s.Name))),
                Row(Command("Run group",()=>Run(group.Resolve(config).ToList())),Command("Remove group",()=>{
                    var draft=DesktopData.Copy(config);
                    draft.Workspaces.RemoveAll(g=>g.Id==group.Id);
                    Save(draft); return Task.CompletedTask;
                })))));
        ShowPage(list);
    }

    private void History()
    {
        var record=Check("Save the last 50 run summaries in the encrypted vault",config.RecordHistory);
        var clear=Check("Clear all history when saving",false);
        var list=Stack(Text("Run history",26),record,clear,Row(Command("Save",()=>{
            var draft=DesktopData.Copy(config);
            draft.RecordHistory=record.IsChecked==true;
            if (clear.IsChecked==true) draft.History.Clear();
            Save(draft); return Task.CompletedTask;
        },true),Back()));
        foreach (var receipt in config.History) list.Children.Add(Card(Text(receipt.Summary)));
        ShowPage(list);
    }

    private void Settings()
    {
        var installed=File.Exists(LoginStartup.FilePath);
        var login=Check("Start LaunchFlow when I log in",installed);
        var unlock=Check("Run after OS unlock and vault authentication",config.RunOnUnlock);
        var delay=new NumericUpDown { Minimum=0, Maximum=300, Value=Math.Clamp(config.UnlockDelaySeconds,0,300) };
        var access=Command("Request Firefox placement access",async ()=>{
            var result=await SessionProbe.Call(active!.Token,SessionProbe.Helper,"access");
            notice.Text=result!=null?"Accessibility permission is available.":"Review System Settings → Privacy & Security → Accessibility.";
        });
        access.IsVisible=OperatingSystem.IsMacOS();
        var parallel=Check("Open up to three independent dashboards at once",config.ParallelOpenOnly);
        var preserve=Check("Keep the current dashboard page on repeat runs",config.PreserveDashboardPage);
        var auto=Check("Run enabled sites after the first unlock on startup",config.RunOnAppStart);
        var model=new StudioViewModel(config,RefreshScreens(),StartupNetwork.Read());
        var network=Choose(model.Options.Select(a=>a.Name),model.Options.IndexOf(model.Adapter));
        var db=Field("Absolute path to database.kdbx",config.KeePassDatabasePath);
        var key=Field("Optional key file path",config.KeePassKeyFilePath);
        var minutes=new NumericUpDown { Minimum=1,Maximum=120,Value=Math.Clamp(config.VaultLockMinutes,1,120),Increment=1 };
        ShowPage(Stack(Text("Settings",26),Card(Stack(login,auto,unlock,
            Text(sessionAvailable==true?"OS lock detection active.":"OS lock detection unavailable or still connecting. Use Lock manually."),
            Text("Delay after unlocking (seconds)"),delay,access,Text("Wait up to 90 seconds for an IP on this adapter"),network,
            Text("Manual runs start immediately. VPN adapter state cannot confirm access to a site."),
            Text("Lock and close controlled browsers after inactivity in LaunchFlow (minutes)"),minutes)),
            Card(Stack(parallel,preserve,Button("Change master password",ChangePassword))),
            Card(Stack(Text("KeePassXC",19),Text(KeePassXcService.IsCliAvailable()?"CLI found":"Install KeePassXC to use external entries."),db,key)),
            Row(Command("Save settings",()=>{
                var draft=DesktopData.Copy(config);
                draft.ParallelOpenOnly=parallel.IsChecked==true;
                draft.PreserveDashboardPage=preserve.IsChecked==true;
                draft.RunOnAppStart=auto.IsChecked==true;
                draft.RunOnUnlock=unlock.IsChecked==true;
                draft.UnlockDelaySeconds=(int)(delay.Value??5);
                draft.StartupAdapter=model.Options[network.SelectedIndex].Id;
                draft.VaultLockMinutes=(int)(minutes.Value??10);
                draft.KeePassDatabasePath=db.Text?.Trim();
                draft.KeePassKeyFilePath=key.Text?.Trim();
                foreach (var path in new[]{draft.KeePassDatabasePath,draft.KeePassKeyFilePath})
                    if (!string.IsNullOrEmpty(path) && (!Path.IsPathFullyQualified(path) || !File.Exists(path)))
                    { notice.Text="Choose an existing file by its full path."; return Task.CompletedTask; }
                var register=login.IsChecked==true;
                if (register!=installed) LoginStartup.Set(register);
                try { Save(draft); }
                catch { if (register!=installed) LoginStartup.Set(installed); throw; }
                return Task.CompletedTask;
            },true),Back())));
    }

    private void LayoutPage()
    {
        var screens=RefreshScreens();
        var model=new StudioViewModel(config,screens,[]);
        var scale=Math.Min(720/model.MapWidth,220/model.MapHeight);
        var map=new Canvas { Width=model.MapWidth*scale,Height=model.MapHeight*scale };
        var list=Stack(Text("Screen layout",26),
            Text("Drag a Chromium or Firefox site onto a display or choose a screen below. Window managers may override placement."),
            new Viewbox { Child=map,MaxHeight=220,StretchDirection=Avalonia.Media.StretchDirection.DownOnly });
        foreach (var tile in model.Displays)
        {
            var box=new Border { Width=Math.Max(1,tile.Width*scale-4),Height=Math.Max(1,tile.Height*scale-4),
                CornerRadius=new CornerRadius(8),Background=Brush.Parse("#214257"),
                Child=new Viewbox { Margin=new Thickness(10),Child=Text(tile.Label,26,"#70E3D5") }};
            Canvas.SetLeft(box,tile.Left*scale);
            Canvas.SetTop(box,tile.Top*scale);
            map.Children.Add(box);
        }
        foreach (var site in model.Sites.Where(s=>s.CanPlace))
        {
            var choice=Choose(screens,Array.IndexOf(screens,site.Screen));
            choice.SelectionChanged+=(_,_)=>site.Screen=choice.SelectedItem as MonitorChoice;
            var drag=Card(Text(site.Name));
            drag.PointerPressed+=(_,e)=>{ if(e.GetCurrentPoint(drag).Properties.IsLeftButtonPressed) e.Pointer.Capture(drag); };
            drag.PointerReleased+=(_,e)=>{
                if (e.Pointer.Captured!=drag) return;
                e.Pointer.Capture(null);
                var p=e.GetPosition(map);
                var tile=model.Displays.FirstOrDefault(t=>new Rect(t.Left*scale,t.Top*scale,t.Width*scale,t.Height*scale).Contains(p));
                if (tile!=null) choice.SelectedItem=tile.Screen;
            };
            var line=new DockPanel();
            choice.Width=290;
            DockPanel.SetDock(choice,Dock.Right);
            line.Children.Add(choice); line.Children.Add(drag); list.Children.Add(line);
        }
        list.Children.Add(Row(Command("Save layout",()=>{
            var draft=DesktopData.Copy(config);
            if (!model.CanApply(draft,RefreshScreens())) { notice.Text="Displays changed. Reopen Layout."; return Task.CompletedTask; }
            model.Apply(draft); Save(draft); return Task.CompletedTask;
        },true),Back()));
        ShowPage(list);
    }

    private void Transfer()
    {
        var key=Field("Backup password",secret:true);
        var current=Field("Current vault master password",secret:true);
        var include=Check("Include saved site passwords in export",false);
        var import=Command("Import into empty vault",async ()=>{
            if (config.Workflows.Count!=0 || config.Workspaces.Count!=0 || vault.ExportCredentials().Count!=0)
            { notice.Text="Import is only available in an empty vault."; return; }
            var input=await StorageProvider.OpenFilePickerAsync(new() { Title="Choose encrypted LaunchFlow backup",AllowMultiple=false });
            if (input.FirstOrDefault()?.TryGetLocalPath() is not { } path || active==null) return;
            var session=vault.SessionGeneration;
            var password=key.Text??""; key.Clear();
            var package=await Task.Run(()=>SecureTransferService.Read(path,password));
            if (active==null) return;
            var draft=ImportConfigurationProjection.ForThisDevice(package.Config,config,config.GlobalShortcut);
            DesktopData.PrepareImport(draft);
            vault.ReplaceSnapshot(draft,package.Credentials,session);
            config=draft;
            Dashboard("Imported sites are disabled. Review addresses, actions, browsers and screens before running.");
        });
        var export=Command("Export encrypted backup",async ()=>{
            var secret=current.Text??""; current.Clear();
            if (!await Task.Run(()=>vault.ConfirmPassword(secret)) || active==null)
            { notice.Text="Confirm your current vault password to export."; return; }
            var password=key.Text??""; key.Clear();
            if (!PasswordStrength.MeetsMinimum(password)) { notice.Text="Choose a strong backup password with at least 12 characters."; return; }
            var file=await StorageProvider.SaveFilePickerAsync(new() { Title="Export encrypted backup",SuggestedFileName="Backup.launchflow" });
            if (file?.TryGetLocalPath() is not { } path || active==null) return;
            if (File.Exists(path)) { notice.Text="Choose a new file name."; return; }
            var session=vault.SessionGeneration;
            var passwords=include.IsChecked==true;
            await Task.Run(()=>SecureTransferService.Export(path,password,config,new CredentialVault(),passwords,session));
            if (active!=null) Dashboard("Encrypted backup saved.");
        },true);
        ShowPage(Stack(Text("Transfer",26),Text("Use an encrypted .launchflow backup from a trusted device. Import keeps sites disabled and clears origin approvals. Review imported actions before running."),
            Card(Stack(key,import)),Card(Stack(Text("Export uses the backup password above."),current,include,export)),Back()));
    }
}
