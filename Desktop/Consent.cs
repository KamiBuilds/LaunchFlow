using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using LaunchFlow.Models;
using LaunchFlow.Services;

namespace LaunchFlow;

public sealed partial class Shell
{
    private Task<bool> ApproveOrigin(WebsiteWorkflow site,string origin,bool password,CancellationToken token)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return Dispatcher.UIThread.InvokeAsync(()=>ApproveOrigin(site,origin,password,token));
        return ConfirmAsync();

        async Task<bool> ConfirmAsync()
        {
            var owner=active;
            var run=runCancellation;
            var generation=vault.SessionGeneration;
            var source=site.StartUrl;
            var prior=site.PasswordCredentialOrigin;
            var approved=site.ApprovedLoginOrigins.ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool Current()
            {
                var policy=EnterprisePolicy.Current;
                return !token.IsCancellationRequested && engine.OwnsRunCancellation(token) &&
                    run!=null && run==runCancellation && !run.IsCancellationRequested &&
                    owner!=null && active==owner && !closing && !locking && !session.Locked &&
                    vault.IsUnlocked && vault.SessionGeneration==generation &&
                    config.Workflows.Contains(site) && source==site.StartUrl &&
                    prior==site.PasswordCredentialOrigin && approved.SetEquals(site.ApprovedLoginOrigins) &&
                    !policy.DisableAutomation && !policy.DisableCredentialFill && !policy.DisableCredentialStorage &&
                    DesktopData.SafeUrl(source,true) && DesktopData.SafeUrl(origin,true);
            }
            if (!Current()) return false;
            var dialog=new Window { Title="Verify sign-in provider",Width=540,SizeToContent=SizeToContent.Height,
                WindowStartupLocation=WindowStartupLocation.CenterOwner };
            var destination=new Uri(origin);
            var label=destination.IdnHost+(destination.IsDefaultPort?"":$":{destination.Port}");
            var purpose=password?"password":"username";
            dialog.Content=new Border { Padding=new Thickness(24),Child=Stack(
                Text($"Allow this {purpose} to be sent to another site?",19),
                Text($"From   {new Uri(source).IdnHost}"),Text($"To   https://{label}",18,"#71E7D6"),
                Text("Choose Allow only if this is your trusted sign-in provider. This decision is saved for this website."),
                Row(Button("Deny",()=>dialog.Close(false)),Button("Allow and remember",()=>dialog.Close(true)))) };
            using var registration=token.Register(()=>Dispatcher.UIThread.Post(()=>{
                if (dialog.IsVisible) dialog.Close(false);
            }));
            if (!await dialog.ShowDialog<bool>(this) || !Current()) return false;
            var draft=DesktopData.Copy(config);
            var candidate=draft.Workflows.Single(w=>w.Id==site.Id);
            void Apply(WebsiteWorkflow workflow)
            {
                workflow.ApprovedLoginOrigins.Add(origin);
                if (password) workflow.PasswordCredentialOrigin=origin;
            }
            Apply(candidate);
            if (!Current()) return false;
            vault.SaveConfiguration(draft,generation);
            if (!Current()) return false;
            Apply(site);
            return true;
        }
    }
}
