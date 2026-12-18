using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using LaunchFlow.Services;

namespace LaunchFlow;

public sealed partial class Shell
{
    private bool onDashboard;
    private HashSet<Guid> failedDashboards=[];

    private void AttachShortcuts()
    {
        void Restore()
        {
            if (closing) return;
            Show();
            WindowState=WindowState.Normal;
            Activate();
        }
        void Launch()
        {
            Restore();
            if (onDashboard && active!=null && !locking && !working)
                _=Perform(()=>Run(config.Workflows.Where(w=>w.Enabled).ToList()));
        }
        KeyDown+=(_,e)=>{
            if (e.Key==Key.M && e.KeyModifiers==KeyModifiers.Control && onDashboard)
            {
                e.Handled=true;
                Launch();
            }
        };
        try
        {
            using var png=File.OpenRead(Path.Combine(AppContext.BaseDirectory,"LaunchFlow.png"));
            Icon=new WindowIcon(png);
            var menu=new NativeMenu();
            void Add(string caption,Action action)
            {
                var item=new NativeMenuItem(caption);
                item.Click+=(_,_)=>action();
                menu.Items.Add(item);
            }
            Add("Open LaunchFlow",Restore);
            Add("Run enabled from dashboard",Launch);
            Add("Lock vault",()=>{ if (active!=null) _=LockAsync(); });
            Add("Quit",Close);
            var tray=new TrayIcon { Icon=Icon,Menu=menu,ToolTipText="LaunchFlow",IsVisible=true };
            tray.Clicked+=(_,_)=>Restore();
            TrayIcon.SetIcons(Application.Current!,new TrayIcons { tray });
            Closed+=(_,_)=>tray.Dispose();
        }
        catch (Exception) { notice.Text="Tray unavailable. Use the LaunchFlow window."; }
    }

    private void ChangePassword()
    {
        var current=Field("Current password",secret:true);
        var next=Field("New password",secret:true);
        var repeat=Field("Repeat new password",secret:true);
        ShowPage(Card(Stack(Text("Change master password",22),current,next,repeat,
            Row(Command("Change password",async ()=>{
                var oldKey=current.Text??"";
                var newKey=next.Text??"";
                if (!PasswordStrength.MeetsMinimum(newKey) || newKey!=repeat.Text || newKey==oldKey)
                { notice.Text="Enter a strong, different password twice (minimum 12 characters)."; return; }
                current.Clear(); next.Clear(); repeat.Clear();
                await Task.Run(()=>vault.ChangeMasterPassword(oldKey,newKey));
                if (active!=null) Dashboard("Master password changed. Keep a safe copy.");
            },true),Back()))));
    }
}
