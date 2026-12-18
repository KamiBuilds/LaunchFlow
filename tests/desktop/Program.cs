using Avalonia;
using Avalonia.Headless;
using LaunchFlow;
using LaunchFlow.Models;
using LaunchFlow.Services;

if (args.Contains("--browsers")) { BrowserSmoke.Run().GetAwaiter().GetResult(); return; }
AppBuilder.Configure<DesktopApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
var tmp = Directory.CreateTempSubdirectory();
try
{
    var vault = new VaultDatabase(Path.Combine(tmp.FullName,"test.db"));
    var key = Guid.NewGuid().ToString("N") + "Aa1!";
    var window = new Shell(vault);
    window.Show();
    if (window.Title != "LaunchFlow") throw new Exception("Window failed");
    var site = new WebsiteWorkflow { Browser="Chromium", Name="Demo", AutoLogin=false, LoginMode="None" };
    var config = new Configuration { Workflows={site} };
    vault.Initialize(key,config);
    vault.Lock();
    if (vault.Unlock("wrong") || !vault.Unlock(key)) throw new Exception("Unlock boundary");
    window.DisplayVault();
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
