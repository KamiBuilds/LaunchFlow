using Avalonia.Controls;
using Avalonia.Threading;
using LaunchFlow.Models;
using LaunchFlow.Services;

namespace LaunchFlow;

public sealed partial class Shell
{
    private Action? stopTeaching;

    private async Task Teach(WebsiteWorkflow site)
    {
        if (site.Browser is not ("Firefox" or "Chromium" or "Chrome"))
        {
            notice.Text="Select Firefox or Chromium before recording.";
            return;
        }
        var owner=active;
        var source=config;
        var generation=vault.SessionGeneration;
        bool Current()=>owner!=null && owner==active && !closing && !locking && source==config &&
            vault.IsUnlocked && vault.SessionGeneration==generation &&
            source.Workflows.Any(w=>ReferenceEquals(site,w));
        if (!Current()) return;
        RefreshScreens();
        notice.Text="Opening the controlled browser…";
        var browser=await engine.GetPageForRecorderAsync(site);
        if (!Current() || browser.IsClosed) return;
        var recorder=new TeachRecorder(browser);
        var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(350) };
        var draft=DesktopData.Copy(source);
        var target=draft.Workflows.Single(w=>w.Id==site.Id);
        var steps=target.Steps;
        var list=new ListBox { Height=242 };
        var status=Text("");
        var closed=false;
        Button? pause=null;
        pause=Command("Pause",async ()=>{
            if (!Valid()) return;
            Drain();
            if (recorder.IsCapturing) recorder.Pause(); else recorder.Resume();
            await recorder.SynchronizeAsync().WaitAsync(owner!.Token);
            if (Valid()) Refresh();
        });
        void Finish()
        {
            if (closed) return;
            closed=true;
            timer.Stop();
            recorder.Dispose();
            stopTeaching=null;
        }
        bool Valid()
        {
            if (closed) return false;
            if (Current() && !browser.IsClosed && recorder.CheckPolicy(site.StartUrl)) return true;
            Finish();
            if (Current()) Dashboard("Recording stopped because the page closed or access changed. No edits were saved.");
            return false;
        }
        void Refresh(int? index=null)
        {
            var selected=index??list.SelectedIndex;
            list.ItemsSource=steps.Select((s,i)=>$"{i+1}.   {s}").ToArray();
            list.SelectedIndex=Math.Min(selected,steps.Count-1);
            pause!.Content=recorder.IsCapturing?"Pause":"Resume";
            status.Text=(recorder.IsCapturing?"Recording":"Paused")+$"   ·   {steps.Count} actions"+
                (recorder.UnsupportedTargetObserved?"   ·   Some targets cannot be recorded.":"");
        }
        void Drain()
        {
            if (!Valid()) return;
            var actions=recorder.DrainActions();
            if (!Valid() || actions.Count==0) return;
            foreach (var a in actions.Take(Math.Max(0,500-steps.Count)))
                steps.Add(new WorkflowStep { Type=a.Type, Target=a.Target });
            if (steps.Count>=500) { recorder.Pause(); notice.Text="500 action limit reached. Remove actions before resuming."; }
            Refresh(steps.Count-1);
        }
        Button Modify(string caption,Action<int> change)=>Button(caption,()=>{
            Drain();
            if (Valid() && list.SelectedIndex>=0) change(list.SelectedIndex);
        });
        stopTeaching=Finish;
        try
        {
            await recorder.SynchronizeAsync().WaitAsync(owner!.Token);
            if (!Valid()) return;
            timer.Tick+=(_,_)=>{ if (!working) Drain(); };
            timer.Start();
            Refresh();
            ShowPage(Stack(Text($"Teach  ·  {site.Name}",23),status,
                Text("Use the browser to click through the workflow. Pause for sign-in. Existing actions are kept until you remove them."),
                list, Row(pause,Button("Wait 1 second",()=>{
                    Drain();
                    if (Valid() && steps.Count<500) { steps.Add(new WorkflowStep { Type="Wait",Target="1000" }); Refresh(steps.Count-1); }
                }),Modify("Move up",i=>{ if(i>0){(steps[i],steps[i-1])=(steps[i-1],steps[i]);Refresh(i-1);} }),
                Modify("Move down",i=>{ if(i+1<steps.Count){(steps[i],steps[i+1])=(steps[i+1],steps[i]);Refresh(i+1);} }),
                Modify("Remove",i=>{steps.RemoveAt(i);Refresh(i);})),
                Row(Command("Save actions",async ()=>{
                    if (!Valid()) return;
                    Drain();
                    recorder.Pause();
                    await recorder.SynchronizeAsync().WaitAsync(owner!.Token);
                    if (!Valid()) return;
                    Drain();
                    if (!Valid()) return;
                    Refresh();
                    PortableImportValidation.Validate(new PortableExport.PortablePackage { Config=draft });
                    if (!Valid()) return;
                    vault.SaveConfiguration(draft,generation);
                    Finish(); config=draft; Dashboard("Actions saved. Use Run to replay.");
                },true),Button("Discard",()=>{Finish(); if (Current()) Dashboard();}))));
        }
        catch { Finish(); throw; }
    }
}
