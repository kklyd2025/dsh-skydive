using System;
using System.Threading.Tasks;

partial class Dive {
 // One reply belongs to exactly one observation of a specific window.
 // Keep only its identity. Images and control trees must never be retained
 // by the delay or considered evidence that the following page has loaded.
 internal sealed class Observation {
   readonly AppHost host=appHost;
   readonly BrowserHost foreground=browserHost;
   readonly bool fixedScope=pinned;
   readonly int process=pid,request=requestGeneration,mode=Combo("vision").SelectedIndex;
   readonly IntPtr handle=target;
   readonly Shared window;
   Shared Read(){
     return fixedScope?host.identity(handle):foreground.front();
   }
   public Observation(){
     var seen=Read();
     if(seen!=null)window=CopyWindow(seen);
   }
   internal Shared Binding(){return Bound()?CopyWindow(window):null;}
   internal Shared Source(){return Current()?CopyWindow(window):null;}
   internal bool Bound(){
     return host==appHost&&foreground==browserHost&&fixedScope==pinned&&mode==Combo("vision").SelectedIndex&&
       request==requestGeneration&&handle==target&&process==pid&&window!=null&&
       window.handle==handle&&window.process==process;
   }
   public bool Current(){return Bound()&&SameWindow(window,Read())&&Bound();}
   internal bool EditedNote(Shared before,Shared after){
     return Bound()&&SameWindow(window,before)&&after.handle==handle&&after.process==process&&
       after.name=="*"+window.name&&SameWindow(after,Read())&&Bound();
   }
   internal Shared Renamed(){
     if(fixedScope||!Bound()||launchPage!=null&&!SameWindow(launchPage,window))return null;
     var next=Read();
     return next!=null&&next.handle==handle&&next.process==process&&next.name!=window.name&&
       !String.IsNullOrWhiteSpace(next.name)?CopyWindow(next):null;
   }
 }
 const int maxReloads=3;
 static int reloads;
 static Observation modelView,pausedView;
 // Only Next can route a command. Waiting for evidence, reviewing a
 // changed page and reading a confirmed handoff must not replay it.
 enum ObservationCause { initial, wait, refresh, handoff }
 // Only a completed control read can be retried. Never treat access
 // denial, cancellation, or a timed-out outstanding read as UI churn.
 static bool TransientControlRead(Exception error){
   if(error is System.Windows.Automation.ElementNotAvailableException)return true;
   var com=error as System.Runtime.InteropServices.COMException;
   return com!=null&&(com.HResult==unchecked((int)0x8001010A)||com.HResult==unchecked((int)0x80010001));
 }
 static async Task Reobserve(int token,Observation snapshot,PageRead read,ObservationCause cause){
   var host=appHost;
   var question=launchQuestion;
   bool source=question!=null;
   bool scoped=answerOnly;
   int completed=steps.Count,step=leg;
   Func<bool> owns=()=>token==seq&&busy&&!paused;
   Func<bool> unchanged=()=>read.Valid()&&read.command==task&&launchQuestion==question&&
     host==appHost&&scoped==answerOnly&&completed==steps.Count&&step==leg&&pending==null&&draft==null;
   try{
     if(!owns())return;
     if(snapshot==null||host==null||!unchanged()||
        source&&(!scoped||launchPage==null||question!=task||completed!=0||!DraftQuery.ReadOnly(question))){
       End("查看请求已改变，未继续");return;
     }
     if(!LaunchPageCurrent()||!owns())return;
     var window=snapshot.Source();
     if(!owns())return;
     if(window==null||source&&!SameWindow(launchPage,window)||!unchanged()){
       End("窗口或共享方式已变化，未发送页面");return;
     }
     pausedView=snapshot;
     status.Text=source?"正在查看已确认的页面…":"正在重新查看当前窗口…";
     int mode=source?launchMode:Combo("vision").SelectedIndex;
     ExecutionTrail.Record(source?"读取已确认页面":"重新观察");
     var elapsed=System.Diagnostics.Stopwatch.StartNew();
     Task<View> work;
     View page;
     try{
       work=host.inspect(target,pid,mode);
       if(!await ProviderReady(work,9000)){
         if(owns())End("重新查看超时，未发送页面");return;
       }
       page=await work;
     }catch(Exception error){
       if(mode!=0||!TransientControlRead(error))throw;
       page=new View{unstable=true};
     }
     if(!owns())return;
     if(page!=null&&page.unstable&&mode==0&&elapsed.ElapsedMilliseconds<8700){
       ExecutionTrail.Record("控件更新，重新读取");
       await host.delay(150);
       if(!owns())return;
       if(!unchanged()||!snapshot.Current()||!owns()||!LaunchPageCurrent()||!owns()||!unchanged()||elapsed.ElapsedMilliseconds>=9000){
         if(owns())End("页面或任务已变化，未继续读取");return;
       }
       work=host.inspect(target,pid,mode);
       if(!await ProviderReady(work,Math.Max(0,9000-(int)elapsed.ElapsedMilliseconds))){
         if(owns())End("重新查看超时，未发送页面");return;
       }
       page=await work;
       if(owns()&&elapsed.ElapsedMilliseconds>=9000){End("重新查看超时，未发送页面");return;}
     }
     if(owns()&&page!=null&&page.unstable){End("窗口控件仍在变化，未发送页面");return;}
     if(!owns())return;
     bool current=snapshot.Current();
     if(!owns())return;
     if(page==null){HandoffTrace.Mark("read-no-view");End("未获得页面内容，未发送");return;}
     if(!current||!unchanged()){
       if(!owns())return;
       HandoffTrace.Mark(!read.Valid(false)?"read-scope-changed":!current?"read-focus-changed":"read-input-changed");
       if(ReviewInterruptedRead(snapshot,read))return;
       End("页面、输入或共享方式已改变，未发送页面");return;
     }
     view=page;pausedView=null;
     await SendObservation(token,snapshot,read,cause);
   }catch(Exception){if(owns())End("无法重新查看当前窗口，已停止");}
 }
 static async Task Reload(Observation snapshot){
   int owner=seq;
   var before=new PageRead();
   bool allowed=snapshot!=null&&reloads<maxReloads&&snapshot.Current();
   if(seq!=owner||!busy||paused)return;
   if(!allowed||!before.Valid()||before.command!=task){
     End("无法继续等待，请核对当前页面");return;
   }
   int token=++seq;
   try{
     var read=new PageRead();
     pausedView=snapshot;
     ExecutionTrail.Record("等待更新 "+(reloads+1)+"/"+maxReloads);
     int delay=350<<reloads++;
     status.Text="正在等待页面更新 · "+reloads+" / "+maxReloads;
     await appHost.delay(delay);
     if(!busy||paused||seq!=token)return;
     bool same=read.command==task&&read.Valid()&&snapshot.Current();
     if(!busy||paused||seq!=token)return;
     if(!read.Valid()||read.command!=task){End("等待页面时模型、输入或共享条件已改变，未重新读取");return;}
     if(!same){
       if(!OfferChangedPage(snapshot,null)&&seq==token&&busy&&!paused)End("窗口、共享方式或指令已变化，已停止等待");
       return;
     }
     // Draft sources have their own destination and revision checks.
     if(draft!=null){Next(null,snapshot);return;}
     await Reobserve(token,snapshot,new PageRead(browserHost.inputStamp()),ObservationCause.wait);
   }catch(Exception){if(token==seq)End("无法重新核对页面，已停止等待");}
 }
}
