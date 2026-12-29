using System;
using System.Diagnostics;
using System.Text;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

static class LocalSpeech {
 static Process worker;
 static readonly object gate=new object();
 static int generation;
 static System.Threading.Timer expiry;
 // The UI owns the current readback. Each Speak finally disposes only
 // its own source, even if a newer readback has already taken over.
 internal sealed class Readbacks {
   CancellationTokenSource pending;
   internal CancellationTokenSource Begin(){
     var next=new CancellationTokenSource();
     // Cancel runs registered callbacks synchronously. A callback may
     // start another readback or stop this one before Begin returns.
     try{Replace(next);return next;}
     catch{Finish(next);throw;}
   }
   void Replace(CancellationTokenSource next){
     var old=Interlocked.Exchange(ref pending,next);
     if(old!=null)try{old.Cancel();}catch(ObjectDisposedException){}
   }
   internal void Cancel(){Replace(null);}
   internal void Finish(CancellationTokenSource request){
     Interlocked.CompareExchange(ref pending,null,request);
     request.Dispose();
   }
 }
 internal static readonly Readbacks Playback=new Readbacks();
 static void Retire(bool interrupted=false){
   if(expiry!=null){expiry.Dispose();expiry=null;}
   var old=worker;worker=null;
   if(old==null)return;
   // Detach before waiting for Python. Never wait on the WPF dispatcher.
   Task.Run(()=>{
     using(old){
       // A partially written request or a late reply cannot be reused.
       // Unblock pending pipe operations before closing their handles.
       if(interrupted)try{if(!old.HasExited)old.Kill();}catch{}
       try{old.StandardInput.Close();}catch{}
       try{if(!old.WaitForExit(2000))old.Kill();}catch{}
     }
   });
 }
 static void ScheduleRelease(int ticket,int delay){
   if(expiry!=null)expiry.Dispose();
   expiry=new System.Threading.Timer(_=>{
     lock(gate){if(ticket==generation)Retire();}
   },null,delay,System.Threading.Timeout.Infinite);
 }
 public static void ReleaseOnHide(){
   int ticket=System.Threading.Volatile.Read(ref generation);
   Playback.Cancel();
   Task.Run(()=>{lock(gate){if(ticket==generation)Retire();}});
 }
 internal static int WorkerId{get{lock(gate){return worker==null?0:worker.Id;}}}
 static void ObserveFailure(Task operation){
   operation.ContinueWith(t=>{var ignored=t.Exception;},CancellationToken.None,
     TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
 }
 // A provider may have no cancellation API. Drop its result immediately
 // on interruption without retaining a continuation that owns playback.
 static async Task<byte[]> AwaitAudio(Task<byte[]> operation,CancellationToken token){
   if(token.CanBeCanceled&&!operation.IsCompleted){
     var stopped=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
     using(token.Register(()=>stopped.TrySetResult(true))){
       if(await Task.WhenAny(operation,stopped.Task).ConfigureAwait(false)!=operation){
         ObserveFailure(operation);
         throw new OperationCanceledException(token);
       }
     }
   }
   return await operation.ConfigureAwait(false);
 }
 internal static async Task<byte[]> Prepare(CancellationToken token,Func<Task<byte[]>> local,
     Func<Task<byte[]>> native,Func<Task<byte[]>> fallback){
   token.ThrowIfCancellationRequested();
   byte[] bytes;
   try{bytes=await AwaitAudio(local(),token);}catch{bytes=null;}
   if(bytes==null){
     token.ThrowIfCancellationRequested();
     try{bytes=await AwaitAudio(native(),token);}catch{bytes=null;}
     token.ThrowIfCancellationRequested();
     if(bytes==null){
       try{bytes=await AwaitAudio(fallback(),token);}
       catch{token.ThrowIfCancellationRequested();throw;}
     }
   }
   token.ThrowIfCancellationRequested();
   return bytes;
 }
 internal static void WaitForPipe(Task operation,CancellationToken token,Stopwatch elapsed=null){
   try{
     int remaining=elapsed==null?20000:(int)Math.Max(0L,20000L-elapsed.ElapsedMilliseconds);
     if(remaining==0||!operation.Wait(remaining,token))throw new TimeoutException();
     token.ThrowIfCancellationRequested();
   }catch{
     // Retiring the worker can fault an abandoned read or write later.
     ObserveFailure(operation);
     throw;
   }
 }
 internal static T WithWorkerLock<T>(object sync,CancellationToken token,Func<T> run){
   // A superseded request need not wait out another call's pipe deadline.
   if(!token.CanBeCanceled)Monitor.Enter(sync);
   else do{token.ThrowIfCancellationRequested();}while(!Monitor.TryEnter(sync,40));
   try{token.ThrowIfCancellationRequested();return run();}
   finally{Monitor.Exit(sync);}
 }
 public static byte[] Synthesize(string text,CancellationToken token=default(CancellationToken)){
   return WithWorkerLock(gate,token,()=>{
    var ticket=System.Threading.Interlocked.Increment(ref generation);
    try{
     if(worker==null||worker.HasExited){
       Retire();
       var root=SpeechAssets.Root;
       var python=File.ReadAllText(Path.Combine(root,"python.txt")).Trim();
       var start=new ProcessStartInfo(python,"-I -B speak.py"){
         UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
         RedirectStandardOutput=true,WorkingDirectory=root
       };
       worker=Process.Start(start);
     }
     token.ThrowIfCancellationRequested();
     var elapsed=Stopwatch.StartNew();
     WaitForPipe(worker.StandardInput.WriteLineAsync(Convert.ToBase64String(Encoding.UTF8.GetBytes(text))),token,elapsed);
     WaitForPipe(worker.StandardInput.FlushAsync(),token,elapsed);
     var response=worker.StandardOutput.ReadLineAsync();
     WaitForPipe(response,token,elapsed);
     var bytes=Convert.FromBase64String(response.Result);
     if(bytes.Length<=44)throw new Exception("空语音");
     token.ThrowIfCancellationRequested();
     ScheduleRelease(ticket,45000);
     return bytes;
    }catch{Retire(true);throw;}
   });
 }
}
