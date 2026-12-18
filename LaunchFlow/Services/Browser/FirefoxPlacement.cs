#if WINDOWS
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LaunchFlow.Services;

internal static class FirefoxPlacement
{
    // Do not infer ownership from a title, foreground window or enumeration order.
    public static async Task<bool> TryPlaceAsync(Guid id, Rectangle target, CancellationToken token)
    {
        if (PlaywrightFirefoxSupport.InstalledBrowsersPath is not { } root) return false;
        var image = Path.Combine(root, "firefox-" + PlaywrightFirefoxSupport.RequiredFirefoxRevision,
            "firefox", "firefox.exe");
        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LaunchFlow", "profiles-v2", id.ToString("N"));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        var ct = limit.Token;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            // A blocked WMI provider must never move a window after timeout.
            var match = await Task.Run(() => FindWindow(image, profile, ct), ct).WaitAsync(ct);
            if (match is { } window)
            {
                bool Owns()
                {
                    GetWindowThreadProcessId(window.Handle, out var owner);
                    if (ct.IsCancellationRequested || owner != window.Pid) return false;
                    using var process = Process.GetProcessById(owner);
                    return process.StartTime == window.Start && !process.HasExited;
                }
                if (!Owns()) return false;
                ShowWindowAsync(window.Handle, 9); // SW_RESTORE
                for (int i = 0; i < 15 && (IsZoomed(window.Handle) || IsIconic(window.Handle)); i++)
                    await Task.Delay(50, ct);
                if (!Owns() || IsZoomed(window.Handle) || IsIconic(window.Handle)) return false;
                if (!SetWindowPos(window.Handle, 0, target.Left, target.Top, target.Width, target.Height,
                    0x4014)) return false; // async, no activation or Z-order change
                for (int i = 0; i < 20; i++)
                {
                    await Task.Delay(50,ct);
                    if (!Owns()) return false;
                    if (!GetWindowRect(window.Handle,out var r) ||
                        !target.Contains((r.Left+r.Right)/2,(r.Top+r.Bottom)/2)) continue;
                    if (IsZoomed(window.Handle)) return true;
                    ShowWindowAsync(window.Handle, 3);
                }
                return false;
            }
            await Task.Delay(150,ct);
        }
        return false;
    }

    private sealed record Candidate(nint Handle, int Pid, DateTime Start);

    private static Candidate? FindWindow(string image, string profile, CancellationToken ct)
    {
        var windows = new List<nint>();
        if (!EnumWindows((hwnd, _) =>
        {
            var name = new StringBuilder(128);
            if (IsWindowVisible(hwnd) && GetClassName(hwnd,name,name.Capacity)>0 &&
                name.ToString()=="MozillaWindowClass") windows.Add(hwnd);
            return !ct.IsCancellationRequested;
        },0)) return null;

        Candidate? result = null;
        foreach (var hwnd in windows)
        {
            ct.ThrowIfCancellationRequested();
            GetWindowThreadProcessId(hwnd,out var pid);
            using var process = Process.GetProcessById(pid);
            var start = process.StartTime;
            if (!string.Equals(process.MainModule?.FileName,image,StringComparison.OrdinalIgnoreCase)) continue;
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true)!)!;
            dynamic service = locator.ConnectServer(".", @"root\cimv2");
            dynamic item = service.Get($"Win32_Process.Handle='{pid}'");
            string? command = item.CommandLine;
            if (command is null || !MatchesProfile(command,profile) || process.HasExited) continue;
            if (result is not null) return null;
            result = new(hwnd,pid,start);
        }
        return result;
    }

    private static bool MatchesProfile(string command,string profile)
    {
        var argv = CommandLineToArgvW(command,out var count);
        if (argv == 0) return false;
        try
        {
            string? Arg(int index) => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv,index*IntPtr.Size));
            for (var i=1;i<count-1;i++)
                if (Arg(i) is "-profile" or "--profile")
                    return string.Equals(Arg(i+1),profile,StringComparison.OrdinalIgnoreCase);
            return false;
        }
        finally { LocalFree(argv); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left,Top,Right,Bottom; }
    private delegate bool Callback(nint hwnd,nint arg);
    [DllImport("user32")] private static extern bool EnumWindows(Callback callback,nint arg);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32",CharSet=CharSet.Unicode)] private static extern int GetClassName(nint hwnd,StringBuilder name,int size);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd,out int pid);
    [DllImport("user32")] private static extern bool ShowWindowAsync(nint hwnd,int command);
    [DllImport("user32")] private static extern bool GetWindowRect(nint hwnd,out Rect rect);
    [DllImport("user32")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int w,int h,uint flags);
    [DllImport("shell32",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern nint CommandLineToArgvW(string command,out int count);
    [DllImport("kernel32")] private static extern nint LocalFree(nint memory);
}
#endif
