using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

partial class Dive {
 // One interruptible timer on the drag worker. No polling loop, changes
 // to system timer resolution, or timer retained between gestures.
 sealed class DragClock : WaitHandle {
   [DllImport("kernel32.dll",ExactSpelling=true)]
   static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes,IntPtr name,uint flags,uint access);
   [DllImport("kernel32.dll",ExactSpelling=true)]
   static extern bool SetWaitableTimer(SafeWaitHandle timer,ref long due,int period,IntPtr callback,IntPtr context,bool resume);
   readonly CancellationToken stop;
   readonly CancellationTokenRegistration registration;
   readonly TaskCompletionSource<bool> interrupted=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
   readonly WaitHandle[] waits;
   internal bool Precise{get;private set;}
   internal Task Interrupted{get{return interrupted.Task;}}
   internal DragClock(int duration,CancellationToken stop,bool precise=true){
     this.stop=stop;
     stop.ThrowIfCancellationRequested();
     if(duration>0&&precise){
       const uint highResolution=2,modifyAndSync=0x00100002;
       try{
         var timer=CreateWaitableTimerExW(IntPtr.Zero,IntPtr.Zero,highResolution,modifyAndSync);
         if(timer.IsInvalid)timer.Dispose();
         else{SafeWaitHandle=timer;Precise=true;}
       }catch(EntryPointNotFoundException){}
     }
     waits=new WaitHandle[]{stop.WaitHandle,this};
     // Cancellation may originate on the WPF dispatcher. Never run the
     // continuation that sends cancel/button-up inline on that thread.
     registration=stop.Register(()=>interrupted.TrySetResult(true));
   }
   internal void Check(){stop.ThrowIfCancellationRequested();}
   internal CancellationTokenSource Deadline(){return CancellationTokenSource.CreateLinkedTokenSource(stop);}
   internal Task<Task> Race(Task work,Task timeout){
     // Cancellation can complete the timeout, UI frame or contact inline.
     // Resume on a worker so the cancelling thread never sends button-up.
     return Task.WhenAny(work,Interrupted,timeout).ContinueWith(t=>t.Result,
       CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
   }
   internal void Wait(int ms){
     Check();
     if(ms<=0)return;
     if(Precise){
       long due=-10000L*ms;
       if(SetWaitableTimer(SafeWaitHandle,ref due,0,IntPtr.Zero,IntPtr.Zero,false)){
         int index=WaitAny(waits,ms+400);
         Check();
         if(index!=1)throw new TimeoutException("拖动计时超时，已停止");
         return;
       }
       Precise=false;
     }
     if(stop.WaitHandle.WaitOne(ms))Check();
   }
   internal async Task<bool> Contact(Func<bool,CancellationToken,Task<bool>> verify,bool dropping,int remaining=2400){
     Check();
     if(remaining<=0)throw new TimeoutException("拖动核对超时，请检查落点");
     var elapsed=System.Diagnostics.Stopwatch.StartNew();
     using(var deadline=Deadline()){
       var timeout=Task.Delay(remaining,deadline.Token);
       try{
         var work=verify(dropping,deadline.Token);
         if(!work.IsCompleted){
           if(elapsed.ElapsedMilliseconds>=remaining||await Race(work,timeout).ConfigureAwait(false)!=work){
             ObserveLateProvider(work);
             Check();
             throw new TimeoutException("拖动核对超时，请检查落点");
           }
         }
         bool result=await work.ConfigureAwait(false);
         Check();
         // A provider can block before returning an already completed
         // task, or win WhenAny before the worker resumes.
         if(elapsed.ElapsedMilliseconds>=remaining)throw new TimeoutException("拖动核对超时，请检查落点");
         return result;
       }finally{deadline.Cancel();}
     }
   }
   protected override void Dispose(bool disposing){
     if(disposing)registration.Dispose();
     base.Dispose(disposing);
   }
 }
 // Published and cleared while holding the exclusive drag gate. The UI can
 // revoke a pending inspection or frame without waiting for a provider.
 static readonly object motionLock=new object();
 static CancellationTokenSource moving;
 static int movingToken;
 static bool inspectingMotion;
 static int? interruptedByVoice;
 // A worker may release the button before the dispatcher receives the
 // result. A pause in this interval must not make the gesture resumable.
 static int? awaitingMotion;
 static Task CommitMotion(int token,Func<CancellationToken,Task> action){
   if(!busy||paused||!CanCommit(token)||awaitingMotion==token)throw new OperationCanceledException();
   awaitingMotion=token;
   return TrackDrag(action);
 }
 static void RetireMotion(int token){
   if(awaitingMotion==token)awaitingMotion=null;
 }
 static void WakeDragForSpeech(int request){
   lock(motionLock){
     if(moving==null||movingToken!=seq||request!=requestGeneration||!SpeechNotice.Waiting())return;
     // The worker may finish before the dispatcher reaches Pause. Retain
     // the interruption so Continue cannot replay a partially sent gesture.
     if(!inspectingMotion)interruptedByVoice=movingToken;
     moving.Cancel();
   }
 }
 static bool InterruptDrag(){
   lock(motionLock){
     bool revoked=interruptedByVoice==seq||awaitingMotion==seq;
     interruptedByVoice=null;
     if(moving==null||movingToken!=seq)return revoked;
     bool dispatched=!inspectingMotion;
     moving.Cancel();return revoked||dispatched;
   }
 }
 // Preview and preflight reads can be cancelled without marking a drag
 // as dispatched. The provider gate stays held until the native call exits.
 static async Task<T> ReadMotion<T>(int token,Func<CancellationToken,Task<T>> inspect){
   T result=default(T);
   await TrackDrag(async stop=>{
     if(token!=seq||!busy||paused||!CanCommit(token))throw new OperationCanceledException();
     result=await inspect(stop).ConfigureAwait(false);
     stop.ThrowIfCancellationRequested();
   },true).ConfigureAwait(false);
   return result;
 }
 static async Task TrackDrag(Func<CancellationToken,Task> action,bool inspecting=false){
   using(var signal=new CancellationTokenSource()){
     lock(motionLock){
       if(moving!=null)throw new InvalidOperationException("上次拖动尚未结束");
       movingToken=seq;moving=signal;inspectingMotion=inspecting;
     }
     try{await action(signal.Token).ConfigureAwait(false);}
     finally{lock(motionLock){moving=null;inspectingMotion=false;}}
   }
 }
}
