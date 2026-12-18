using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using Microsoft.Playwright;

namespace LaunchFlow;

public sealed class SessionEdges
{
    private bool? locked;
    private bool pending;
    public bool Locked => locked==true;
    public bool Observe(bool? state)
    {
        if (state==null || state==locked) return false;
        pending=locked==true && state==false;
        locked=state;
        return Locked || pending;
    }
    public bool ConsumeUnlock()
    {
        var result=pending;
        pending=false;
        return result;
    }
}

public static class SessionProbe
{
    public static bool? Parse(string? state) => state?.Trim() switch
    {
        "yes" or "(true,)" or "locked"=>true,
        "no" or "(false,)" or "unlocked"=>false,
        _=>null
    };

    internal static string Helper => Path.Combine(AppContext.BaseDirectory,"LaunchFlowNative");
    private static Process Start(string file,params string[] args)
    {
        var start=new ProcessStartInfo(file) { UseShellExecute=false,RedirectStandardOutput=true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException();
    }

    internal static async Task<string?> Call(CancellationToken token,string file,params string[] args)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            token.ThrowIfCancellationRequested();
            using var child=Start(file,args);
            try
            {
                var output=await child.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false);
                await child.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                return child.ExitCode==0 ? output.Trim() : null;
            }
            finally { if (!child.HasExited) child.Kill(); }
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
        { return null; }
    }

    internal static async Task Watch(Action<bool?> changed,CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (OperatingSystem.IsMacOS())
                {
                    using var child=Start(Helper,"watch");
                    try
                    {
                        while (await child.StandardOutput.ReadLineAsync(token) is { } line)
                            changed(Parse(line));
                    }
                    finally { if (!child.HasExited) child.Kill(); }
                    changed(null);
                }
                else
                {
                    var screen=Parse(await Call(token,"/usr/bin/gdbus","call","--session","--dest",
                        "org.freedesktop.ScreenSaver","--object-path","/ScreenSaver","--method",
                        "org.freedesktop.ScreenSaver.GetActive"));
                    var session=Parse(await Call(token,"/usr/bin/loginctl","show-session","self","--property=LockedHint","--value"));
                    changed(screen==true || session==true ? true : screen??session);
                }
            }
            catch (Exception) when (!token.IsCancellationRequested) { changed(null); }
            await Task.Delay(1500,token);
        }
    }

    public static async Task<bool> PlaceFirefox(IPage page,Rectangle bounds,CancellationToken token)
    {
        if (!File.Exists(Helper) || page.IsClosed) return false;
        var marker="LaunchFlow-"+Guid.NewGuid().ToString("N");
        var prior=await page.EvaluateAsync<string>("marker => {const old=document.title;document.title=marker;return old;}",marker);
        try
        {
            var bundle=Path.Combine(AppContext.BaseDirectory,"browsers");
            static string Number(int n)=>n.ToString(CultureInfo.InvariantCulture);
            return await Call(token,Helper,marker,bundle,Number(bounds.X),Number(bounds.Y),
                Number(bounds.Width),Number(bounds.Height))!=null;
        }
        finally
        {
            if (!page.IsClosed)
                await page.EvaluateAsync("([marker,old]) => { if(document.title===marker) document.title=old; }",new[]{marker,prior});
        }
    }
}
