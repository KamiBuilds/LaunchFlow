using System.Security;
using System.Text;

namespace LaunchFlow;

internal static class LoginStartup
{
    internal static string FilePath => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Library","LaunchAgents","com.kamibuilds.launchflow.plist")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"autostart","com.kamibuilds.launchflow.desktop");

    public static void Set(bool enabled)
    {
        var path=FilePath;
        var exe=Environment.ProcessPath??throw new InvalidOperationException();
        if (!Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(exe) || exe.Any(char.IsControl))
            throw new InvalidOperationException();
        if (!enabled) { File.Delete(path); return; }
        var escaped=exe.Replace("\\","\\\\\\\\").Replace("\"","\\\\\"").Replace("$","\\\\$").Replace("`","\\\\`").Replace("%","%%");
        var content=OperatingSystem.IsMacOS() ? $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><dict>
            <key>Label</key><string>com.kamibuilds.launchflow</string>
            <key>ProgramArguments</key><array><string>{SecurityElement.Escape(exe)}</string></array>
            <key>RunAtLoad</key><true/>
            </dict></plist>
            """ : $"""
            [Desktop Entry]
            Version=1.0
            Type=Application
            Name=LaunchFlow
            Terminal=false
            Exec="{escaped}"
            """;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp=path+"."+Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp,content,new UTF8Encoding(false));
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }
}
