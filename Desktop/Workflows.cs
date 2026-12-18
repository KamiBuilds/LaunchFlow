using Avalonia.Controls;
using Avalonia.Layout;
using LaunchFlow.Models;
using LaunchFlow.Services;

namespace LaunchFlow;

public sealed partial class Shell
{
    private CancellationTokenSource? runCancellation;
    private Button Back() => Button("Back",()=>Dashboard());
    private static ComboBox Choose<T>(IEnumerable<T> choices,int index) => new()
    { ItemsSource=choices.ToArray(), SelectedIndex=index, HorizontalAlignment=HorizontalAlignment.Stretch };

    private void Save(Configuration draft,string message="Saved to this vault.")
    {
        vault.SaveConfiguration(draft,vault.SessionGeneration);
        config=draft;
        Dashboard(message);
    }

    private async Task Run(List<WebsiteWorkflow> sites,bool automatic=false,string? master=null,int delay=0)
    {
        if (sites.Count==0) { notice.Text="Select at least one enabled site."; return; }
        if (sites.Any(s=>!DesktopData.SafeUrl(s.StartUrl,s.AutoLogin)))
        { notice.Text="Review site addresses. Automatic sign-in requires HTTPS."; return; }
        if (master==null && sites.Any(s=>s.AutoLogin && !string.IsNullOrEmpty(s.KeepassEntryPath) && !vault.HasCredential(s.Id)))
        {
            var key=Field("KeePassXC master password",secret:true);
            ShowPage(Card(Stack(Text("Unlock KeePassXC for this run",22),key,Row(
                Command("Continue",()=>{
                    var secret=key.Text??""; key.Clear();
                    Dashboard();
                    return Run(sites,automatic,secret,delay);
                },true),Back()))));
            return;
        }
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(active!.Token);
        runCancellation=cancel;
        var token=cancel.Token;
        stop.IsVisible=true;
        try
        {
            if (automatic && delay>0)
            {
                notice.Text="Waiting after OS unlock…";
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(delay,0,300)),token);
            }
            if (automatic && !string.IsNullOrEmpty(config.StartupAdapter))
            {
                notice.Text="Waiting for the selected network…";
                var timer=System.Diagnostics.Stopwatch.StartNew();
                while (!StartupNetwork.Ready(config.StartupAdapter,await Task.Run(StartupNetwork.Read,token)))
                {
                    if (timer.Elapsed.TotalSeconds>=90) { notice.Text="Network unavailable. Automatic run skipped."; return; }
                    await Task.Delay(1500,token);
                }
            }
            token.ThrowIfCancellationRequested();
            RefreshScreens();
            var session=vault.SessionGeneration;
            var watch=System.Diagnostics.Stopwatch.StartNew();
            placementFailed=false;
            var result=await engine.RunAsync(sites,token,includeDisabled:!automatic,configuration:config,keepassMasterPassword:master);
            token.ThrowIfCancellationRequested();
            var receipt=new RunReceipt(DateTimeOffset.UtcNow,watch.ElapsedMilliseconds,result.FinishedCount,
                result.FailedCount,result.LoginNeedsAttention.Count+result.StepsNeedAttention.Count);
            if (config.RecordHistory) config.AddReceipt(receipt);
            vault.SaveConfiguration(config,session);
            failedDashboards=result.Failures.Select(f=>f.WorkflowId).ToHashSet();
            Dashboard();
            notice.Text=receipt.Summary + (result.Failures.FirstOrDefault() is { } problem ?
                $"   ·   {problem.WorkflowName} — {problem.Reason}" : result.LoginNeedsAttention.Count>0 ?
                "   ·   Complete sign-in in the browser." : "");
            if (placementFailed) notice.Text+="   ·   Firefox could not move. Check Accessibility or XWayland.";
        }
        finally { runCancellation=null; }
    }

    private void Edit(WebsiteWorkflow? original)
    {
        var draft=DesktopData.Copy(config);
        var site=original==null ? new WebsiteWorkflow { Name="", StartUrl="", Browser=OperatingSystem.IsLinux()?"Firefox":"Chromium", AutoLogin=false,LoginMode="None" }
            : draft.Workflows.Single(w=>w.Id==original.Id);
        if (original==null) draft.Workflows.Add(site);
        var name=Field("Site name",site.Name);
        var address=Field("https://",site.StartUrl);
        var destination=Field("Optional destination after sign-in",site.DestinationUrl);
        var enabled=Check("Include in enabled runs",site.Enabled);
        var browsers=new List<string>{"Chromium","Firefox","Default browser (open only)"};
        if (site.Browser=="Chrome" || File.Exists(OperatingSystem.IsMacOS()?
            "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome":"/opt/google/chrome/chrome")) browsers.Add("Chrome");
        var browser=Choose(browsers,browsers.IndexOf(site.Browser));
        var forgetProvider=Check("Forget approved sign-in providers",false);
        forgetProvider.IsVisible=site.ApprovedLoginOrigins.Count>0 || site.PasswordCredentialOrigin!="" || site.CredentialOrigin!="";
        var mode=Choose(new[]{"Saved sign-in","Open only","Browser SSO"},WebsiteLoginMode.Index(WebsiteLoginMode.Resolve(site.LoginMode,site.AutoLogin)));
        var screens=RefreshScreens();
        var monitor=Choose(screens,Array.IndexOf(screens,MonitorService.Resolve(site,screens)));
        var changedMonitor=false;
        monitor.SelectionChanged+=(_,_)=>changedMonitor=true;
        var login=Field("Username");
        var pass=Field("New password",secret:true);
        var entry=Field("KeePassXC entry path",site.KeepassEntryPath);
        var has=vault.HasCredential(site.Id);
        var remove=Check("Remove saved username and password",false);
        remove.IsVisible=has;
        var clearSteps=Check($"Remove {site.Steps.Count} recorded actions",false);
        clearSteps.IsVisible=site.Steps.Count>0;
        var save=Command("Save site",async ()=>{
            var url=address.Text?.Trim()??"";
            var target=destination.Text?.Trim()??"";
            var usePassword=mode.SelectedIndex==0;
            var replace=!string.IsNullOrEmpty(pass.Text);
            var forget=remove.IsChecked==true;
            var path=entry.Text?.Trim();
            if (string.IsNullOrWhiteSpace(name.Text) || browser.SelectedIndex<0 ||
                !DesktopData.SafeUrl(url,usePassword || replace) ||
                (target!="" && !DesktopData.SafeUrl(target,usePassword)))
            { notice.Text="Enter a name and a valid URL. Use HTTPS for sign-in."; return; }
            if (browser.SelectedIndex==2 && (mode.SelectedIndex!=1 || target!="" || (site.Steps.Count>0 && clearSteps.IsChecked!=true)))
            { notice.Text="Default browser requires Open only with no destination or actions."; return; }
            if (replace && (forget || !string.IsNullOrEmpty(path) || !usePassword) || (!replace && !string.IsNullOrEmpty(login.Text)))
            { notice.Text="Enter credentials together using Saved sign-in, or choose KeePassXC."; return; }
            if (!string.IsNullOrEmpty(path) && (has && !forget || string.IsNullOrWhiteSpace(config.KeePassDatabasePath)))
            { notice.Text="Set the database in Settings first and remove any local login."; return; }
            if (original!=null && !string.Equals(new Uri(original.StartUrl).GetLeftPart(UriPartial.Authority),
                new Uri(url).GetLeftPart(UriPartial.Authority),StringComparison.OrdinalIgnoreCase))
            {
                if ((has && !forget && !replace) || !string.IsNullOrEmpty(path) || (site.Steps.Count>0 && clearSteps.IsChecked!=true))
                { notice.Text="Remove the previous login and actions before changing domains."; return; }
                DesktopData.ResetTrust(site);
            }
            if (forgetProvider.IsChecked==true) DesktopData.ResetTrust(site);
            site.Name=name.Text.Trim(); site.StartUrl=url; site.DestinationUrl=target;
            site.Enabled=enabled.IsChecked==true; site.Browser=browsers[browser.SelectedIndex];
            site.LoginMode=WebsiteLoginMode.FromIndex(mode.SelectedIndex); site.AutoLogin=usePassword;
            site.KeepassEntryPath=path;
            if (clearSteps.IsChecked==true) site.Steps.Clear();
            if ((original==null || changedMonitor) && monitor.SelectedItem is MonitorChoice m)
            { site.MonitorDeviceName=m.DeviceName; site.MonitorIndex=m.Index; }
            var session=vault.SessionGeneration;
            if (original!=null && (url!=original.StartUrl || replace || forget || path!=original.KeepassEntryPath))
                await engine.CloseSessionsAsync();
            if (active==null) return;
            if (replace) vault.SaveCredentialAndConfiguration(site.Id,new(login.Text??"",pass.Text!),draft,session);
            else if (forget) vault.DeleteCredentialAndConfiguration(site.Id,draft,session);
            else vault.SaveConfiguration(draft,session);
            pass.Clear(); login.Clear();
            config=draft; Dashboard("Website saved.");
        },true);
        var actions=Row(save,Back());
        if (original!=null) actions.Children.Add(Button("Delete…",()=>ShowPage(Card(Stack(
            Text($"Delete {original.Name} and its saved login?",20),Row(Command("Confirm deletion",async ()=>{
                var clean=DesktopData.Copy(config);
                clean.Workflows.RemoveAll(w=>w.Id==original.Id);
                foreach (var group in clean.Workspaces) group.WorkflowIds.RemoveAll(id=>id==original.Id);
                var session=vault.SessionGeneration;
                await engine.CloseSessionsAsync();
                if (active==null) return;
                vault.DeleteWorkflowAndCredential(original.Id,clean,session);
                config=clean; Dashboard("Website deleted.");
            }),Back()))))));
        ShowPage(Stack(Text(original==null?"New website":"Edit website",26),
            Card(Stack(name,address,destination,enabled,Text("Browser"),browser,Text("Screen preference · Chromium and Firefox"),monitor)),
            Card(Stack(Text("Sign-in"),mode,Text(has?"A login is saved. Leave fields blank to keep it.":"Optional local login or KeePassXC entry"),
                login,pass,remove,entry,forgetProvider,clearSteps)),actions));
    }
}
