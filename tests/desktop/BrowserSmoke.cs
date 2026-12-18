using System.Net;
using System.Net.Sockets;
using LaunchFlow.Models;
using LaunchFlow.Services;

internal static class BrowserSmoke
{
    internal static async Task Run(bool checkSandbox)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        var url=$"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/";
        var hits=new System.Collections.Concurrent.ConcurrentDictionary<string,bool>();
        var requests=Task.Run(async ()=>{
            while (!limit.IsCancellationRequested)
            {
                var client=await server.AcceptTcpClientAsync(limit.Token);
                _=Serve(client);
                async Task Serve(TcpClient connection)
                {
                    using var owned=connection;
                    using var stream=connection.GetStream();
                    using var reader=new StreamReader(stream);
                    var path=(await reader.ReadLineAsync(limit.Token))?.Split(' ').ElementAtOrDefault(1);
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(limit.Token))) {}
                    if (path!=null) hits[path]=true;
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nConnection: close\r\n\r\n<title>Test</title><button onclick='document.title=String(++window.hits)'>Next</button><script>window.hits=0</script>"u8.ToArray(),limit.Token);
                }
            }
        });
        try
        {
            await using var engine=new AutomationEngine(new CredentialVault());
            var placementFailed=false;
            engine.PlacementUnavailable+=()=>placementFailed=true;
            MonitorService.SetMonitors([new MonitorChoice { IsPrimary=true,Bounds=new(100,90,900,650) }]);
            foreach (var browser in new[]{"Firefox","Chromium"})
            {
                var site=new WebsiteWorkflow { Browser=browser,StartUrl=url+browser,AutoLogin=false,LoginMode="None" };
                var result=await engine.RunAsync([site],limit.Token,configuration:new Configuration { Workflows={site} });
                if (checkSandbox && browser=="Chromium" && result.Failures.SingleOrDefault()?.Reason==RunIssueNotice.SandboxUnavailable)
                {
                    if (hits.ContainsKey("/Chromium")) throw new Exception("Unexpected navigation after sandbox failure");
                    Console.WriteLine("::warning::Chromium sandbox unavailable on this host. Firefox passed. Chromium navigation was NOT verified.");
                    continue;
                }
                if (result.FinishedCount!=1 || !hits.ContainsKey("/"+browser))
                    throw new Exception(browser+" failed to open the test page: "+result.Failures.FirstOrDefault()?.Reason);
                var page=await engine.GetPageForRecorderAsync(site);
                if (browser=="Firefox" && OperatingSystem.IsLinux() && !checkSandbox)
                {
                    if (placementFailed) throw new Exception("Managed Firefox placement could not be verified.");
                    var x=await page.EvaluateAsync<int>("() => window.screenX");
                    var y=await page.EvaluateAsync<int>("() => window.screenY");
                    if (Math.Abs(x-100)>8 || Math.Abs(y-90)>8)
                        throw new Exception($"Firefox at unexpected coordinates {x},{y}");
                    Console.WriteLine("PASS Firefox native X11 coordinates");
                }
                using (var recorder=new TeachRecorder(page))
                {
                    await recorder.SynchronizeAsync();
                    await page.Locator("button").ClickAsync();
                    for (int i=0;i<30 && site.Steps.Count==0;i++)
                    {
                        await Task.Delay(100);
                        foreach (var action in recorder.DrainActions())
                            site.Steps.Add(new WorkflowStep { Type=action.Type,Target=action.Target });
                    }
                    if (site.Steps.Single().Type!="Click") throw new Exception("Click missing");
                    recorder.Pause();
                    await recorder.SynchronizeAsync();
                    await page.Locator("button").ClickAsync();
                    if (recorder.DrainActions().Count!=0) throw new Exception("Captured while paused");
                }
                await page.EvaluateAsync("() => {window.hits=0;}");
                var replay=await engine.RunAsync([site],limit.Token,configuration:new Configuration {Workflows={site}});
                if (replay.FinishedCount!=1 || await page.EvaluateAsync<int>("() => window.hits")!=1)
                    throw new Exception("Recorded click replay failed");
                Console.WriteLine("PASS "+browser+" Teach capture, pause and replay");
                await engine.CloseSessionsAsync();
                Console.WriteLine("PASS "+browser+" local page and cleanup");
            }
        }
        finally
        {
            limit.Cancel();
            try { await requests; } catch (OperationCanceledException) {}
        }
    }
}
