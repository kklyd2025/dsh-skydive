using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

partial class Dive {
 sealed class ReadProbeContext : SynchronizationContext {
   internal int started;
   public override void OperationStarted(){Interlocked.Increment(ref started);}
 }
 static void CheckReadPolling(){
   var signal=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
   var context=new ReadProbeContext();
   var previous=SynchronizationContext.Current;
   Task first;
   try{
     SynchronizationContext.SetSynchronizationContext(context);
     ObserveLateProvider(signal.Task);
     if(ProviderReady(signal.Task,0).GetAwaiter().GetResult()||
        !lateReadObservers.TryGetValue(signal.Task,out first))throw new Exception("missing delayed fault observer");
     for(int i=0;i<1024;i++){
       ObserveLateProvider(signal.Task);
       Task observer;
       if(ProviderReady(signal.Task,0).GetAwaiter().GetResult()||
          !lateReadObservers.TryGetValue(signal.Task,out observer)||observer!=first)
         throw new Exception("stalled provider acquired another observer");
     }
     if(context.started!=0)throw new Exception("polling retained pending UI operations");
   }finally{SynchronizationContext.SetSynchronizationContext(previous);}
   Task afterTimeout;
   if(ProviderReady(signal.Task,1).GetAwaiter().GetResult()||
      !lateReadObservers.TryGetValue(signal.Task,out afterTimeout)||afterTimeout!=first)
     throw new Exception("ordinary timeout did not reuse the poll observer");
   var fault=new InvalidOperationException("synthetic late fault");
   signal.SetException(fault);
   if(!first.Wait(3000)||!ProviderReady(signal.Task,0).GetAwaiter().GetResult())
     throw new Exception("late failure left a pending observer");
   try{signal.Task.GetAwaiter().GetResult();throw new Exception("late fault disappeared");}
   catch(InvalidOperationException e){if(e!=fault)throw;}
   var cancelled=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
   using(ExecutionContext.SuppressFlow()){
     if(ProviderReady(cancelled.Task,0).GetAwaiter().GetResult()||!ExecutionContext.IsFlowSuppressed())
       throw new Exception("poll changed caller context flow");
   }
   Task onFault;
   if(!lateReadObservers.TryGetValue(cancelled.Task,out onFault))throw new Exception("missing cancellation probe");
   cancelled.SetCanceled();
   if(!SpinWait.SpinUntil(()=>onFault.IsCanceled,3000)||!cancelled.Task.IsCanceled)
     throw new Exception("cancelled provider fault observer did not retire");
   Console.WriteLine("PASS speculative observer, 1024 stalled polls and timed wait share one observer, no pending UI operations, late fault and cancellation");
 }
 // Integer keys only. Providers wait on synthetic tasks, never on windows.
 public static void CheckReadGuard(){
   CheckReadPolling();
   var a=new IntPtr(101);var b=new IntPtr(102);var c=new IntPtr(103);
   int original=seq,unexpected=0;
   var calls=new List<Task<int>>();
   var pendingReads=new List<TaskCompletionSource<int>>();
   Action<int,int> counts=(active,windows)=>{
     lock(readingWindows){
       if(activeReads!=active||readingWindows.Count!=windows)
         throw new Exception("incorrect synthetic read reservations");
     }
   };
   Action<IntPtr> refused=key=>{
     var work=WindowRead(key,()=>Interlocked.Increment(ref unexpected));
     if(!work.IsFaulted||!(work.Exception.InnerException is InvalidOperationException))
       throw new Exception("read queued or admitted over budget");
   };
   counts(0,0);
   try{
     foreach(var key in new[]{a,a,b,b}){
       var signal=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
       var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
       pendingReads.Add(signal);
       var work=WindowReadAsync(key,()=>{entered.TrySetResult(true);return signal.Task;});
       calls.Add(work);
       if(!entered.Task.Wait(3000))throw new Exception("synthetic provider failed to start");
       if(ProviderReady(work,0).GetAwaiter().GetResult())throw new Exception("blocked provider delivered early");
       if(calls.Count==2){
         counts(2,1);refused(a);
         if(WindowRead(c,()=>17).GetAwaiter().GetResult()!=17)throw new Exception("other window starved");
       }
     }
     counts(4,2);refused(c);
     Console.WriteLine("PASS timed-out reads retain actual reservations, per-window limit preserves capacity, no excess queue");
     seq=unchecked(original+1);
     pendingReads[0].SetException(new InvalidOperationException("abandoned provider"));
     for(int i=1;i<calls.Count;i++)pendingReads[i].SetResult(i);
     foreach(var work in calls){
       if(!ProviderReady(work,3000).GetAwaiter().GetResult())throw new Exception("slot not released after return");
       try{work.GetAwaiter().GetResult();throw new Exception("delivered stale read");}
       catch(OperationCanceledException){}
     }
     counts(0,0);
     if(unexpected!=0)throw new Exception("rejected provider ran later");
     Console.WriteLine("PASS late failures and values both cancel after a request change and release all reservations");
     var failure=new InvalidOperationException("current provider");
     try{
       CheckWindowRead<int>(a,()=>{throw failure;}).GetAwaiter().GetResult();
       throw new Exception("current failure lost");
     }catch(InvalidOperationException e){if(e!=failure)throw;}
     for(int i=0;i<32;i++)
       if(CheckWindowRead(new IntPtr(500+i),()=>19).GetAwaiter().GetResult()!=19)
         throw new Exception("failed to reuse provider capacity");
     counts(0,0);
     Console.WriteLine("PASS current failure preserved and 32 distinct synthetic handles leave no gate entries");
   }finally{
     foreach(var signal in pendingReads)signal.TrySetCanceled();
     try{Task.WaitAll(calls.ToArray(),3000);}catch(AggregateException){}
     seq=original;
   }
 }
}
