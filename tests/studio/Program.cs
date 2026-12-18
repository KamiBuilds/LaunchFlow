using LaunchFlow.Models;
using LaunchFlow.Services;
using LaunchFlow.UI.ViewModels;

static void Check(bool ok) { if (!ok) throw new Exception("Studio assertion failed"); }
var screens = Enumerable.Range(0,6).Select(i => new MonitorChoice {
    Index=i, DeviceName=$"d{i}", Bounds=new((i%3-1)*1920, (i/3-1)*1080,1920,1040)
}).ToArray();
var config = new Configuration { StartupAdapter="missing", Workflows={new WebsiteWorkflow { MonitorDeviceName="missing" }} };
var vm = new StudioViewModel(config,screens,[]);
Check(vm.Adapter.Id=="missing" && vm.Sites.Single().Screen==null);
Check(vm.Displays.All(d=>d.Left>=0 && d.Top>=0) && vm.Displays.Select(d=>(d.Left,d.Top)).Distinct().Count()==6);
vm.Assign(vm.Sites[0],screens[5]);
Check(vm.Sites[0].Screen==screens[5] && config.Workflows[0].MonitorDeviceName=="missing");
Check(vm.Displays[5].CountLabel=="1 site");
Check(!vm.CanApply(config,screens[..5]));
Check(vm.CanApply(config,screens));
vm.Apply(config);
Check(config.Workflows[0].MonitorDeviceName=="d5" && config.Workflows[0].MonitorIndex==5);
Check(!StartupNetwork.Ready("vpn",[new("wifi","WiFi",true),new("vpn","VPN",false)]));
Check(StartupNetwork.Ready("vpn",[new("vpn","VPN",true)]));
Check(!StartupNetwork.Ready("*",[]) && StartupNetwork.Ready("",[]));
for(int i=0;i<60;i++) config.AddReceipt(new(DateTimeOffset.UtcNow,1,i,0,0));
Check(config.History.Count==50 && config.History[0].Finished==59);
var clear = new StudioViewModel(config,screens,[]);
clear.ClearHistory.Execute(null);
Check(config.History.Count==50);
clear.Apply(config);
Check(config.History.Count==0);
Console.WriteLine("Studio checks passed");
if (!args.Contains("--kdbx")) return;
var directory = Directory.CreateTempSubdirectory();
try
{
    var db = Path.Combine(directory.FullName,"Disposable test.kdbx");
    var key = Guid.NewGuid().ToString("N");
    var secret = Guid.NewGuid().ToString("N");
    async Task Cli(string input, params string[] arguments)
    {
        var start=new System.Diagnostics.ProcessStartInfo("keepassxc-cli") {
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false };
        foreach(var arg in arguments) start.ArgumentList.Add(arg);
        using var process=System.Diagnostics.Process.Start(start)!;
        await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        Check(process.ExitCode==0);
    }
    await Cli($"{key}\n{key}\n","db-create","-p",db);
    await Cli($"{key}\n{secret}\n","add","-u","fixture","-p",db,"Test Site");
    var entry=(await KeePassXcService.ListEntriesAsync(db,null,key)).Single(p=>p.EndsWith("Test Site"));
    Check(KeePassXcService.ReadEntry(db,entry,null,key)==new SiteCredential("fixture",secret));
    try { await KeePassXcService.ListEntriesAsync(db,null,"wrong"); throw new Exception("Accepted wrong key"); }
    catch (InvalidOperationException) {}
    Console.WriteLine("Disposable KDBX checks passed");
}
finally { directory.Delete(true); }
