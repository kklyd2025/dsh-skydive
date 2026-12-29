using System;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;
using F=System.Windows.Forms;
partial class Dive {
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern IntPtr GetCapture();
 [System.Runtime.InteropServices.DllImport("kernel32.dll")]static extern uint GetCurrentThreadId();
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool PostThreadMessage(uint id,uint message,IntPtr w,IntPtr l);
 static void CheckFiles(Transfer job,Action check=null){
   foreach(var before in job.files){
     if(check!=null)check();
     var now=LocalFile(before.FullName);
     if(!before.Matches(now))
       throw new Exception("文件已变化，请重新确认");
   }
 }
 // The wake messages below carry two signed 16-bit screen coordinates.
 // Reject a large virtual-desktop offset instead of wrapping to another pixel.
 static bool OlePointFits(POINT at){
   return at.x>=Int16.MinValue&&at.x<=Int16.MaxValue&&at.y>=Int16.MinValue&&at.y<=Int16.MaxValue;
 }
 static bool OleTarget(Transfer job,POINT at){
   var w=job.window;
   return OlePointFits(at)&&ValidWindow(w)&&Bounds(w.handle)==job.area&&WindowFromPoint(at)==job.hit&&SameClient(job.hit,w.handle,w.process)&&
     ClientPoint(job.hit,at)==job.hitOffset;
 }
 static bool OleReady(Transfer job,int token,POINT at){
   return busy&&!paused&&seq==token&&confirmingWrite&&GetForegroundWindow()==job.window.handle&&OleTarget(job,at)&&
     !MousePressed()&&!new[]{16,17,18,27,91,92}.Any(k=>GetAsyncKeyState(k)<0);
 }
 // OLE polls this synchronously inside a nested message loop. File and
 // shell checks must never hold up Escape, stop or a target change.
 sealed class OleRelease {
   Task<bool> review;
   bool finished,querying;
   internal bool Feedback(F.DragDropEffects effect){
     bool copy=(effect&~F.DragDropEffects.Scroll)==F.DragDropEffects.Copy;
     if((review!=null||querying)&&!copy)finished=true;
     return copy;
   }
   public F.DragAction Query(bool interrupted,bool accepted,long elapsed,Func<bool> ready,Func<Task<bool>> verify,Func<bool> dispatch=null,Action preflight=null){
     // Calls into shell or window providers may pump a nested drag query.
     // A cancellation there must also revoke the suspended outer decision.
     if(finished||querying){finished=true;return F.DragAction.Cancel;}
     querying=true;
     try{
       if(interrupted||elapsed>=1600||!ready()||finished||review!=null&&!accepted){
         finished=true;return F.DragAction.Cancel;
       }
       if(!accepted||elapsed<160)return F.DragAction.Continue;
       if(review==null){
         review=verify();
         ObserveLateProvider(review);
         if(finished)return F.DragAction.Cancel;
       }
       if(!review.IsCompleted)return F.DragAction.Continue;
       if(review.Status!=TaskStatus.RanToCompletion||!review.Result){finished=true;return F.DragAction.Cancel;}
       if(preflight!=null)preflight();
       bool commit=!finished&&ready()&&!finished;
       finished=true;
       return commit&&(dispatch==null||dispatch())?F.DragAction.Drop:F.DragAction.Cancel;
     }catch{finished=true;return F.DragAction.Cancel;}
     finally{querying=false;}
   }
 }
 // Timer.Dispose alone leaves already queued callbacks free to post to a
 // subsequent drag. Close the gate before leaving the nested message loop.
 sealed class OleWake:IDisposable {
   readonly object gate=new object();
   Action<bool> post;
   internal OleWake(Action<bool> send){post=send;}
   internal void Tick(long elapsed){
     lock(gate){if(post!=null)post(elapsed>=160);}
   }
   public void Dispose(){lock(gate){post=null;}}
 }
 static async Task OleCopy(Transfer job,int token,uint stamp){
   ClearCursor();
   var pt=job.destination;
   if(GetCapture()!=IntPtr.Zero)throw new Exception("请先结束其他拖动");
   if(!OleTarget(job,pt)||Receiver(job.window)!=IntPtr.Zero||!DropStillApproved(job,token,stamp))
     throw new OperationCanceledException();
   if(GetForegroundWindow()!=job.window.handle)SetForegroundWindow(job.window.handle);
   await Task.Delay(160);
   if(!DropStillApproved(job,token,stamp))throw new OperationCanceledException();
   await VerifyDrop(job,token);
   if(!DropStillApproved(job,token,stamp))throw new OperationCanceledException();
   CheckDropTarget(job);
   POINT saved,current;
   bool testing=Environment.GetCommandLineArgs().Contains("--ole-only");
   if(testing)Record("OLE preflight foreground="+(GetForegroundWindow()==job.window.handle)+" ready="+OleReady(job,token,pt)+" input="+(LastInput()==baseline));
   if(!OleReady(job,token,pt)||Receiver(job.window)!=IntPtr.Zero||
      LastInput()!=baseline||!GetCursorPos(out saved))throw new Exception("投放位置或输入已变化");
   var data=new F.DataObject();
   data.SetData(F.DataFormats.FileDrop,false,job.files.Select(x=>x.FullName).ToArray());
   var desired=pt;
   uint placed=stamp;
   bool accepted=false;
   var release=new OleRelease();
   var elapsed=Stopwatch.StartNew();
   using(var control=new F.Control()){
     Func<uint,bool> atTarget=expected=>{
       POINT pos;
       return GetForegroundWindow()==job.window.handle&&GetCursorPos(out pos)&&!Movement(pos,desired)&&DropInput(expected);
     };
     Func<bool> ready=()=>{
       try{return elapsed.ElapsedMilliseconds<1600&&OleReady(job,token,desired)&&
         DropStillApproved(job,token,placed,atTarget)&&elapsed.ElapsedMilliseconds<1600;}
       catch{return false;}
     };
     uint source=GetCurrentThreadId();
     var packed=new IntPtr((pt.y<<16)|(pt.x&65535));
     using(var signal=new OleWake(up=>{
       PostThreadMessage(source,0x200,IntPtr.Zero,packed);
       if(up)PostThreadMessage(source,0x202,IntPtr.Zero,packed);
     })){
     control.QueryContinueDrag+=(s,e)=>{
       if(testing&&elapsed.ElapsedMilliseconds>=160&&elapsed.ElapsedMilliseconds<250)Record("OLE queried accepted="+accepted);
       e.Action=release.Query(e.EscapePressed||e.KeyState!=0,accepted,elapsed.ElapsedMilliseconds,ready,
         ()=>VerifyDrop(job,token),()=>accepted&&job.DispatchVerified(Environment.TickCount),()=>CheckDropTarget(job));
       if(e.Action!=F.DragAction.Continue)signal.Dispose();
     };
     control.GiveFeedback+=(s,e)=>{
       e.UseDefaultCursors=true;
       accepted=release.Feedback(e.Effect);
     };
     // DoDragDrop has a nested message pump. Only wake this source thread,
     // never send a click to the destination or inject global button input.
     if(!OleReady(job,token,pt)||!GetCursorPos(out current)||Movement(current,saved)||
        !DropStillApproved(job,token,stamp)||!job.VerifiedAt(Environment.TickCount)||elapsed.ElapsedMilliseconds>=1600)
       throw new OperationCanceledException();
     if(!SetCursorPos(desired.x,desired.y))throw new Exception("无法定位鼠标");
     placed=baseline=LastInput();
     try{
       if(!ready())throw new Exception("投放目标已变化");
       if(testing)Record("OLE starting");
       F.DragDropEffects effect;
       using(var wake=new System.Threading.Timer(_=>signal.Tick(elapsed.ElapsedMilliseconds),null,50,70)){
         try{effect=control.DoDragDrop(data,F.DragDropEffects.Copy);}
         catch(Exception){
           if(job.dispatched)throw new InvalidOperationException("投放请求已发出，目标应用未返回结果，请先核对文件");
           throw;
         }
         finally{signal.Dispose();}
       }
       if(testing)Record("OLE finished "+effect);
       FinishDropResult(job,token,effect==F.DragDropEffects.Copy);
     }finally{
       if(GetCursorPos(out current)&&!Movement(current,desired)&&DropInput(placed))
         SetCursorPos(saved.x,saved.y);
     }
     }
   }
 }
}
