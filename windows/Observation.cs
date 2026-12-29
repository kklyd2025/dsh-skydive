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
     Next(null,snapshot);
   }catch(Exception){if(token==seq)End("无法重新核对页面，已停止等待");}
 }
}
