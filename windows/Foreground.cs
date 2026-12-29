using System;
using System.Linq;
using System.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

partial class Dive {
 [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window,out int process);
 [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window,StringBuilder text,int length);
 [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window,StringBuilder text,int length);
 [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr window,int attr,out int value,int size);
 static readonly int ownPid=System.Diagnostics.Process.GetCurrentProcess().Id;
 static IntPtr recent,diagnosticTarget;
 static int recentProcess;
 static void RememberHandle(IntPtr h){
   recent=h;recentProcess=0;
   if(h!=IntPtr.Zero)GetWindowThreadProcessId(h,out recentProcess);
 }
 static volatile bool pinned;
 // Sample only the handle and process on the audio producer. Reuse the
 // same object until the foreground changes, so A -> B -> A still counts.
 internal sealed class SpeechWindow {
   readonly IntPtr handle;
   readonly int process;
   public SpeechWindow(IntPtr h,int p){handle=h;process=p;}
   public bool Matches(IntPtr h,int p){return handle==h&&process==p;}
 }
 static SpeechWindow ReadSpeechWindow(SpeechWindow previous){
   if(pinned||hwnd==IntPtr.Zero)return null;
   var h=GetForegroundWindow();
   if(h==hwnd)h=recent;
   int process=0;
   if(h!=IntPtr.Zero)GetWindowThreadProcessId(h,out process);
   return previous!=null&&previous.Matches(h,process)?previous:new SpeechWindow(h,process);
 }
 // A provider can outlive the caller's timeout. Never queue focus behind
 // it or treat a late success as permission to continue a different task.
 static readonly SemaphoreSlim focusProvider=new SemaphoreSlim(1,1);
 // Require two consecutive observations of the requested foreground.
 // If it appeared and vanished, a background fallback is no longer safe.
 enum FocusResult {Waiting,Arrived,Denied,Interrupted}
 sealed class FocusProbe {
   internal const int limit=1120;
   readonly IntPtr origin,wanted;
   long first=-1;
   internal FocusProbe(IntPtr before,IntPtr destination){origin=before;wanted=destination;}
   internal FocusResult Observe(IntPtr active,long elapsed,int deadline=limit){
     if(elapsed<0||elapsed>deadline+150||wanted==IntPtr.Zero)return FocusResult.Interrupted;
     if(active==wanted&&wanted!=IntPtr.Zero){
       if(first<0)first=elapsed;
       else if(elapsed-first>=40)return FocusResult.Arrived;
     }else if(first>=0||active!=IntPtr.Zero&&active!=origin)return FocusResult.Interrupted;
     if(elapsed<deadline||first>=0)return FocusResult.Waiting;
     return active==origin&&active!=IntPtr.Zero&&active!=wanted?FocusResult.Denied:FocusResult.Interrupted;
   }
 }
 static async Task<bool?> RequestFocus(int limitMs,Func<bool> current,Func<Func<bool>,bool> focus){
   if(!current()||!focusProvider.Wait(0))return null;
   int expired=0;
   var elapsed=System.Diagnostics.Stopwatch.StartNew();
   Func<bool> valid=()=>Volatile.Read(ref expired)==0&&elapsed.ElapsedMilliseconds<limitMs&&current();
   Task<bool> worker;
   try{
     worker=Task.Run(()=>{
       try{return valid()&&focus(valid);}
       finally{focusProvider.Release();}
     });
   }catch{focusProvider.Release();throw;}
   using(var timeout=new CancellationTokenSource()){
     if(await Task.WhenAny(worker,Task.Delay(limitMs,timeout.Token)).ConfigureAwait(false)!=worker){
       Interlocked.Exchange(ref expired,1);
       ObserveLateProvider(worker);
       return null;
     }
     timeout.Cancel();
     var accepted=await worker.ConfigureAwait(false);
     return valid()?(bool?)accepted:null;
   }
 }
 // Only an explicitly named destination may request accessibility focus.
 // Provider queries can block, so repeat the input and task checks after them.
 static bool FocusNamedWindow(Shared destination,IntPtr origin,uint stamp,Func<bool> current){
   Func<bool> safe=()=>origin!=IntPtr.Zero&&GetForegroundWindow()==origin&&
     LastInput()==stamp&&!MousePressed()&&current();
   if(!safe())return false;
   try{
     var root=System.Windows.Automation.AutomationElement.FromHandle(destination.handle);
     if(root==null||root.Current.ProcessId!=destination.process||root.Current.IsOffscreen||
        !root.Current.IsEnabled||root.Current.NativeWindowHandle!=destination.handle.ToInt32()||
        !ValidWindow(destination)||!safe())return false;
     root.SetFocus();
     return GetForegroundWindow()==destination.handle;
   }catch(System.Windows.Automation.ElementNotAvailableException){return false;}
   catch(InvalidOperationException){return false;}
   catch(System.Runtime.InteropServices.COMException){return false;}
   catch(ArgumentException){return false;}
 }
 static Shared waitingFocus;
 static string focusTail;
 static DateTime focusUntil;
 // Track only uninterrupted typing of a resume command. Erasing a draft
 // or editing a different instruction must not restore the original consent.
 sealed class ResumeInput {
   int clean=inputChanges,seen=inputChanges;
   string prefix="";
   int typed=inputChanges;
   bool erased;
   internal bool Editing{get{return !erased&&typed==inputChanges&&input.Text.Length>0;}}
   internal bool Clean{get{return clean==inputChanges;}}
   internal void Changed(){
     var text=input.Text;
     erased|=text.Length==0||inputChanges!=unchecked(typed+1);
     typed=inputChanges;
     if(prefix==null||inputChanges!=unchecked(seen+1)||text.Length<=prefix.Length||text.Length>12||
        !text.StartsWith(prefix,StringComparison.Ordinal)){
       prefix=null;return;
     }
     prefix=text;seen=inputChanges;
   }
   internal void ClearResume(){
     int before=inputChanges;
     bool exact=seen==before&&prefix==input.Text&&IsResume(prefix);
     input.Clear();
     if(exact&&inputChanges==unchecked(before+1)&&input.Text.Length==0){
       clean=seen=inputChanges;prefix="";erased=false;
     }
   }
 }
 // Bind the individual Continue gesture, not the whole pause. Speaking
 // or typing Continue is allowed before the gesture. Another one during
 // a lookup must not re-authorize the first, even if the box is empty again.
 sealed class FocusAttempt {
   readonly LaunchAudio audio=new LaunchAudio();
   readonly int ticket=seq,request=requestGeneration,edits=inputChanges,speech=speechEpoch;
   internal bool Current(bool selected=false){
     return seq==ticket&&requestGeneration==request&&inputChanges==edits&&input.Text.Length==0&&
       speechEpoch==(selected?unchecked(speech+1):speech)&&audio.Current();
   }
   internal bool StagedFor(Shared expected,string tail,Func<IntPtr,Shared> identity,Func<IntPtr> front){
     Func<bool> valid=()=>!pinned&&target==expected.handle&&pid==expected.process&&
       shared.Count==1&&SameWindow(expected,shared[0])&&ReleasedState(tail);
     return StableFocus(expected,identity,front,valid)==FocusResult.Arrived&&CanCommit(seq)&&valid();
   }
   // End retires the old request, CancelSpeech resets the utterance.
   // Staging the remaining text should produce exactly one TextChanged.
   internal bool Released(string staged=null){
     return ReleasedState(staged)&&CanCommit(seq)&&ReleasedState(staged);
   }
   bool ReleasedState(string staged){
     return !busy&&!paused&&focusWait==null&&seq==unchecked(ticket+1)&&requestGeneration==request&&
       speechEpoch==unchecked(speech+1)&&inputChanges==(staged==null?edits:unchecked(edits+1))&&
       input.Text==(staged??"")&&audio.Current();
   }
 }
 // A foreground query can outlive the window it sampled. Confirm both
 // identity and focus again only on the path that would run the next step.
 static FocusResult StableFocus(Shared expected,Func<IntPtr,Shared> identity,Func<IntPtr> front,Func<bool> valid){
   for(int i=0;i<2;i++){
     if(!valid()||!SameWindow(expected,identity(expected.handle))||!valid())return FocusResult.Interrupted;
     var active=front();
     if(!valid())return FocusResult.Interrupted;
     if(active!=expected.handle)return i==0?FocusResult.Waiting:FocusResult.Interrupted;
   }
   return FocusResult.Arrived;
 }
 sealed class FocusWait {
   readonly ReadSettings settings=new ReadSettings();
   readonly Shared destination=CopyWindow(waitingFocus);
   internal Shared Destination{get{return CopyWindow(destination);}}
   readonly Shared[] windows=shared.Select(CopyWindow).ToArray();
   readonly string[] path=(string[])route.Clone();
   readonly string tail=focusTail,command=task;
   readonly IntPtr source=target;
   readonly int token=seq,request=requestGeneration,process=pid,step=leg;
   readonly bool scope=pinned;
   readonly int started;
   internal readonly ResumeInput edits=new ResumeInput();
   internal FocusWait(int now){started=now;}
   internal bool Expired(int now){
     return DateTime.UtcNow>=focusUntil||unchecked((uint)(now-started))>=60000;
   }
   internal bool Valid(){
     return focusWait==this&&busy&&paused&&token==seq&&request==requestGeneration&&scope==pinned&&
       edits.Clean&&input.Text.Length==0&&source==target&&process==pid&&command==task&&
       step==leg&&path.SequenceEqual(route)&&windows.Length==shared.Count&&
       !windows.Where((w,i)=>!SameWindow(w,shared[i])).Any()&&
       settings.Current()&&!Expired(Environment.TickCount)&&SameWindow(destination,waitingFocus)&&tail==focusTail;
   }
   // Either lookup may dispatch a new command. Never borrow its wait,
   // even if the replacement names exactly the same destination.
   internal FocusResult CheckFocus(Func<IntPtr,Shared> identity,Func<IntPtr> front,FocusAttempt attempt=null){
     if(attempt==null)attempt=new FocusAttempt();
     var result=StableFocus(destination,identity,front,()=>Valid()&&attempt.Current());
     if(result!=FocusResult.Arrived)return result;
     if(!CanCommit(token))return FocusResult.Denied;
     return Valid()&&attempt.Current()?FocusResult.Arrived:FocusResult.Interrupted;
   }
 }
 static FocusWait focusWait;
 static void AwaitFocus(Shared w,string tail){
   routeFocus=null;
   if(!ValidWindow(w)){End("目标窗口已改变，请重新下达指令");return;}
   CancelSpeech();background=null;indicated=null;
   waitingFocus=w;focusTail=tail;focusUntil=DateTime.UtcNow.AddSeconds(60);
   busy=true;paused=false;Panel("stop",true);
   Pause("请先切到「"+w.name+"」，60 秒内点继续或说继续");
   if(busy&&paused&&waitingFocus==w)focusWait=new FocusWait(Environment.TickCount);
 }
 static void ResumeFocus(){
   if(input.Text.Length!=0)return;
   var wait=focusWait;
   if(wait==null||!wait.Valid()){
     End("等待已超时、输入或目标窗口已改变，请重新下达指令");return;
   }
   if(routeFocus!=null){
     var owner=routeFocus;
     int token=seq;
     try{owner.Resume();}
     catch(Exception e){if(seq==token&&routeFocus==owner&&wait==focusWait)End(e.Message);}
     return;
   }
   var w=CopyWindow(waitingFocus);
   var attempt=new FocusAttempt();
   var result=pinned?FocusResult.Interrupted:wait.CheckFocus(TrailIdentity,FrontApp,attempt);
   if(wait!=focusWait||routeFocus!=null)return;
   if(result==FocusResult.Interrupted){
     End("等待已超时或目标窗口已改变，请重新下达指令");return;
   }
   if(result==FocusResult.Waiting){status.Text="已暂停 · 请先切到「"+w.name+"」再继续";return;}
   if(result!=FocusResult.Arrived)return;
   var tail=focusTail;
   End("");CancelSpeech();RememberHandle(w.handle);
   if(!attempt.Released())return;
   shared.Clear();shared.Add(w);target=w.handle;pid=w.process;last="";view=null;
   if(tail.Length==0){End("已切换到 "+w.name);return;}
   input.Text=tail;
   // TextChanged may have pumped another command. Do not follow a new
   // foreground window or silently redirect the old remainder.
   if(attempt.StagedFor(wait.Destination,tail,TrailIdentity,FrontApp))Submit(null,true);
   else if(attempt.Released(tail))status.Text="目标窗口已变化，后续指令已保留，请核对后再发送";
 }
 static bool Eligible(IntPtr h){
   if(h==IntPtr.Zero||h==hwnd||!IsWindowVisible(h)||IsIconic(h))return false;
   int p,cloaked;
   if(GetWindowThreadProcessId(h,out p)==0||(p==ownPid&&h!=diagnosticTarget))return false;
   if(DwmGetWindowAttribute(h,14,out cloaked,4)==0&&cloaked!=0)return false;
   var c=new StringBuilder(128);GetClassName(h,c,c.Capacity);
   switch(c.ToString()){
     case "Shell_TrayWnd":case "Shell_SecondaryTrayWnd":case "Progman":case "WorkerW":case "#32768":return false;
   }
   Box b;return GetWindowRect(h,out b)&&b.right-b.left>=100&&b.bottom-b.top>=65;
 }
 static IntPtr FrontApp(){
   var foreground=GetForegroundWindow();
   if(Eligible(foreground))return foreground;
   int process;
   if(foreground==hwnd&&Eligible(recent)&&GetWindowThreadProcessId(recent,out process)!=0&&process==recentProcess)return recent;
   return IntPtr.Zero;
 }
 static Shared WindowIdentity(IntPtr h){
   int process;
   var title=new StringBuilder(512);
   if(h==IntPtr.Zero||GetWindowThreadProcessId(h,out process)==0||
      GetWindowText(h,title,title.Capacity)<=0||title.Length==title.Capacity-1)return null;
   return new Shared{handle=h,process=process,name=title.ToString()};
 }
 static void RememberApp(){
   RememberHandle(FrontApp());
 }
 static void FollowApp(){
   if(pinned)return;
   RememberApp();
   var h=recent;
   if(!Eligible(h))h=IntPtr.Zero;
   int process=0;
   if(h!=IntPtr.Zero)GetWindowThreadProcessId(h,out process);
   if(h!=target||pid!=process){indicated=null;foundFiles=null;last="";view=null;ClearMarkers();}
   shared.Clear();target=h;pid=process;
   if(h!=IntPtr.Zero){
     var title=new StringBuilder(150);if(diagnosticTarget==IntPtr.Zero||diagnosticTarget==h)GetWindowText(h,title,title.Capacity);
     var name=title.Length==0?"当前应用":title.ToString();
     shared.Add(new Shared{handle=h,process=pid,name=name});
     input.ToolTip="当前应用 · "+name+"\n"+Scope();
   }else input.ToolTip="当前没有可用窗口，可直接提问";
   choose.Content="跟随当前应用 ▾";
 }
 static bool SpeechTargetMatches(){
   if(spokenFocus!=null)return spokenFocus.Accepts(GetForegroundWindow());
   if(pinned)return true;
   if(spokenWindow!=null){
     var current=GetForegroundWindow();
     if(current==spokenWindow.handle)switchOrigin=current;
     return (current==spokenWindow.handle||current==switchOrigin)&&ValidWindow(spokenWindow);
   }
   if(!followingSpeech)return true;
   int process;
   return FrontApp()==target&&(target==IntPtr.Zero||
     (GetWindowThreadProcessId(target,out process)!=0&&process==pid));
 }
}
