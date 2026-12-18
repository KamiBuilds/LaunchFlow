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
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nConnection: close\r\n\r\n<title>Test</title>"u8.ToArray(),limit.Token);
                }
            }
        });
        try
        {
            await using var engine=new AutomationEngine(new CredentialVault());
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
