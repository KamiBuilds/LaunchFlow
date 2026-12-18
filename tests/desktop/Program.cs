using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Headless;
using LaunchFlow;
using LaunchFlow.Models;
using LaunchFlow.Services;

if (args.Contains("--browsers")) { BrowserSmoke.Run(args.Contains("--check-sandbox")).GetAwaiter().GetResult(); return; }
AppBuilder.Configure<DesktopApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
// macOS TMPDIR often begins with /var, a symlink. Exercise a regular
// parent like the production vault under the user's home directory.
var edges = new SessionEdges();
if (edges.Observe(false) || edges.Observe(false) || !edges.Observe(true) || edges.Observe(true)
    || edges.Observe(null) || !edges.Observe(false) || edges.Observe(false))
    throw new Exception("Duplicate or unknown session events triggered automation.");
if (!edges.ConsumeUnlock() || edges.ConsumeUnlock()) throw new Exception("Stale unlock replay");
if (SessionProbe.Parse("(false,)")!=false || SessionProbe.Parse("yes")!=true ||
    SessionProbe.Parse("failure")!=null) throw new Exception("Unsafe session parsing");
var tmp = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid().ToString("N")));
try
{
    var vault = new VaultDatabase(Path.Combine(tmp.FullName,"test.db"));
    if (vault.InspectStorage()!=VaultStorageState.Absent) throw new Exception("Test directory is not an ordinary directory");
    if (!OperatingSystem.IsWindows())
    {
        var link=Path.Combine(tmp.FullName,"linked");
        Directory.CreateSymbolicLink(link,tmp.FullName);
        if (new VaultDatabase(Path.Combine(link,"other.db")).InspectStorage()!=VaultStorageState.IncompleteOrUnsupported)
            throw new Exception("Linked parent accepted");
        Directory.Delete(link);
    }
    var key = Guid.NewGuid().ToString("N") + "Aa1!";
    var window = new Shell(vault);
    window.Show();
    if (window.Title != "LaunchFlow") throw new Exception("Window failed");
    var site = new WebsiteWorkflow { Browser="Chromium", Name="Demo", AutoLogin=false, LoginMode="None" };
    var config = new Configuration { Workflows={site} };
    vault.Initialize(key,config);
    vault.Lock();
    if (vault.InspectStorage()!=VaultStorageState.PresentNeedsAuthentication) throw new Exception("Invalid storage after creation");
    if (vault.Unlock("wrong")) throw new Exception("Wrong password accepted");
    if (!vault.Unlock(key)) throw new Exception("Correct password refused");
    window.DisplayVault();
    void Click(string caption)
    {
        var button=window.GetVisualDescendants().OfType<Button>().Single(b=>Equals(b.Content,caption));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
    }
    window.UpdateLayout();
    foreach (var caption in new[]{"Edit","+ Add website","Layout","Workspaces","Settings","Transfer","History"})
    {
        Click(caption);
        Click("Back");
    }
    var exportPath=Path.Combine(tmp.FullName,"test.launchflow");
    var credential=new SiteCredential("demo",Guid.NewGuid().ToString("N"));
    var package=new PortableExport.PortablePackage { Config=config,Credentials={ [site.Id]=credential } };
    PortableExport.Write(exportPath,key,package);
    var imported=SecureTransferService.Read(exportPath,key);
    if (imported.Credentials[site.Id]!=credential || imported.Config.Workflows.Single().Id!=site.Id)
        throw new Exception("Encrypted transfer lost data");
    var saved = vault.LoadConfiguration().Workflows.Single();
    if (saved.Id != site.Id || saved.Browser!="Chromium") throw new Exception("Lost identity");
    var draft = DesktopData.Copy(config);
    draft.Workflows[0].Name="Unsaved";
    if (site.Name!="Demo") throw new Exception("Shared edits");
    DesktopData.PrepareImport(draft);
    if (draft.Workflows.Single().Enabled || draft.RunOnAppStart) throw new Exception("Unexpected automatic run");
    vault.Lock();
    Console.WriteLine("PASS desktop startup, dashboard, vault, draft and safe import");
}
finally { tmp.Delete(true); }
