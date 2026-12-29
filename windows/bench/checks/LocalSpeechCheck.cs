using System;
using System.Threading;
using System.Threading.Tasks;

partial class Dive {
 // No process, speech service, audio device or production playback state.
 public static void CheckLocalSpeech(){
   var output=new LocalSpeech.Readbacks();
   var first=output.Begin();
   var token=first.Token;
   var pipe=new TaskCompletionSource<string>();
   var entered=new TaskCompletionSource<bool>();
   var waiting=Task.Run(()=>{
     entered.SetResult(true);
     try{LocalSpeech.WaitForPipe(pipe.Task,token);return false;}
     catch(OperationCanceledException){return token.IsCancellationRequested;}
   });
   try{
     if(!entered.Task.Wait(3000))throw new Exception("pipe fixture unavailable");
     var next=output.Begin();
     try{
       if(!waiting.Wait(3000)||!waiting.Result||pipe.Task.IsCompleted||next.IsCancellationRequested)
         throw new Exception("new readback blocked by old response");
       pipe.SetException(new InvalidOperationException("late reply"));
       output.Finish(first);first=null;
       output.Cancel();
       if(!next.IsCancellationRequested)throw new Exception("old completion retired new readback");
     }finally{output.Finish(next);}
   }finally{
     pipe.TrySetResult("done");
     if(first!=null)output.Finish(first);
   }
   int calls=0;
   Func<Task<byte[]>> unused=()=>{calls++;return Task.FromResult(new byte[]{7});};
   foreach(var phase in new[]{"queued","local","native","fallback"}){
     var request=output.Begin();
     try{
       if(phase=="queued")output.Cancel();
       Func<Task<byte[]>> failed=()=>{throw new InvalidOperationException("fixture unavailable");};
       Func<Task<byte[]>> interrupted=()=>{output.Cancel();return Task.FromResult(new byte[]{9});};
       Func<Task<byte[]>> cancelled=()=>{output.Cancel();throw new OperationCanceledException();};
       var work=LocalSpeech.Prepare(request.Token,
         phase=="queued"?unused:phase=="local"?cancelled:failed,
         phase=="native"?interrupted:phase=="fallback"?failed:unused,
         phase=="fallback"?interrupted:unused);
       if(!work.IsCanceled||calls!=0)throw new Exception("cancelled readback advanced "+phase);
     }finally{output.Finish(request);}
   }
   var normal=LocalSpeech.Prepare(CancellationToken.None,()=>{throw new Exception();},unused,unused);
   if(!normal.IsCompleted||normal.Result[0]!=7||calls!=1)throw new Exception("ordinary fallback lost");
   Console.WriteLine("PASS local readback cancellation releases blocked pipe, isolates replacement and rejects late fallback");

   var owner=output.Begin();
   CancellationTokenSource nested=null,outer=null;
   try{
     using(owner.Token.Register(()=>nested=output.Begin()))outer=output.Begin();
     if(nested==null||nested.IsCancellationRequested||!outer.IsCancellationRequested)
       throw new Exception("older begin displaced a readback started from a cancellation callback");
     output.Finish(outer);outer=null;
     output.Cancel();
     if(!nested.IsCancellationRequested)throw new Exception("latest nested readback orphaned");
   }finally{
     output.Finish(owner);
     if(outer!=null)output.Finish(outer);
     if(nested!=null)output.Finish(nested);
   }
   Console.WriteLine("PASS synchronous cancellation reentry keeps the latest readback cancellable");

   var sync=new object();
   using(var cancelled=new CancellationTokenSource()){
     var arrived=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
     lock(sync){
       var queued=Task.Run(()=>{
         arrived.SetResult(true);
         try{return LocalSpeech.WithWorkerLock(sync,cancelled.Token,()=>false);}
         catch(OperationCanceledException){return true;}
       });
       if(!arrived.Task.Wait(3000))throw new Exception("queued readback never started");
       cancelled.Cancel();
       if(!queued.Wait(3000)||!queued.Result)throw new Exception("cancelled readback blocked on previous worker");
     }
   }
   if(!LocalSpeech.WithWorkerLock(sync,CancellationToken.None,()=>true))throw new Exception("worker gate not reusable");
   Console.WriteLine("PASS queued synthesis cancels before a held synthetic gate opens");

   // Keep the fixture independent of any dispatcher on the calling thread.
   var late=Task.Run(async ()=>{
     foreach(var phase in new[]{"local","native","fallback"}){
       foreach(bool fault in new[]{false,true}){
         var provider=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
         var request=output.Begin();
         int started=0,advanced=0;
         Func<Task<byte[]>> skip=()=>Task.FromResult<byte[]>(null);
         Func<Task<byte[]>> wait=()=>{started++;return provider.Task;};
         Func<Task<byte[]>> extra=()=>{advanced++;return Task.FromResult(new byte[]{1});};
         try{
           var work=LocalSpeech.Prepare(request.Token,phase=="local"?wait:skip,
             phase=="native"?wait:phase=="fallback"?skip:extra,phase=="fallback"?wait:extra);
           if(started!=1||work.IsCompleted)throw new Exception("wrong pending provider "+phase);
           output.Cancel();
           try{await work.ConfigureAwait(false);throw new Exception("cancelled audio delivered "+phase);}
           catch(OperationCanceledException){}
           if(provider.Task.IsCompleted||advanced!=0)throw new Exception("cancelled request advanced "+phase);
         }finally{
           output.Finish(request);
           if(fault)provider.TrySetException(new InvalidOperationException("late synthetic fault"));
           else provider.TrySetResult(new byte[]{3});
         }
       }
     }
   });
   if(!late.Wait(5000))throw new Exception("abandoned audio provider retained readback");
   Console.WriteLine("PASS cancelled local, native and fallback reads detach before six late synthetic results or faults");
 }
}
