using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

partial class Dive {
 // A stalled read can be polled by more than one caller. Register one
 // fault observer for the task, without retaining any caller's UI or
 // execution context. The weak key must not keep an abandoned read alive.
 static readonly ConditionalWeakTable<Task,Task> lateReadObservers=new ConditionalWeakTable<Task,Task>();
 static Task ObserveReadFault(Task work){
   return work.ContinueWith(t=>{var ignored=t.Exception;},CancellationToken.None,
     TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
 }
 // Speculative work may be abandoned before it is awaited. A later
 // timeout must not register a second observer or keep a UI call open.
 static void ObserveLateProvider(Task work){
   if(work.IsCompleted){
     if(work.IsFaulted){var ignored=work.Exception;}
     return;
   }
   lock(lateReadObservers){
     Task observer;
     if(lateReadObservers.TryGetValue(work,out observer))return;
     if(ExecutionContext.IsFlowSuppressed())observer=ObserveReadFault(work);
     else using(ExecutionContext.SuppressFlow())observer=ObserveReadFault(work);
     lateReadObservers.Add(work,observer);
   }
 }
 // Do not leave a timer running for the full timeout on every fast result.
 // A timeout abandons delivery. It cannot stop a native provider call.
 static async Task<bool> ProviderReady(Task work,int timeoutMs){
   if(work.IsCompleted)return true;
   if(timeoutMs==0){ObserveLateProvider(work);return false;}
   using(var timer=new CancellationTokenSource()){
     var timeout=Task.Delay(timeoutMs,timer.Token);
     if(await Task.WhenAny(work,timeout).ConfigureAwait(false)==work){
       timer.Cancel();
       return true;
     }
     ObserveLateProvider(work);
     return false;
   }
 }
 // Page observations, speculative scans and control lookups share the
 // same budget. One wedged window must leave room for another application.
 // No pending queue: never run a superseded read when a slot reopens.
 static readonly Dictionary<IntPtr,int> readingWindows=new Dictionary<IntPtr,int>();
 static int activeReads;
 static Task<T> WindowRead<T>(IntPtr handle,Func<T> read){
   return WindowReadAsync(handle,()=>Task.FromResult(read()));
 }
 static Task<View> ReadPage(IntPtr handle,int process,int mode){
   int token=seq;
   bool watch=mode>0&&WatchPixels();
   if(mode==LocalVisualProbe&&!watch)throw new OperationCanceledException();
   bool document=mode==0&&publicRead!=null&&publicRead==activeLookup&&answerOnly&&
     launchPage!=null&&launchPage.handle==handle&&launchPage.process==process&&launchQuestion==task;
   var link=document?publicRead.observedUrl:null;
   var excerpt=document?publicRead.publicExcerpt:null;
   return ReadForRequest(handle,()=>Observe(handle,process,mode,token,watch,document,link,excerpt),token);
 }
 static Task<T> WindowReadAsync<T>(IntPtr handle,Func<Task<T>> read){
   return ReadForRequest(handle,read,seq);
 }
 static async Task<T> ReadForRequest<T>(IntPtr handle,Func<Task<T>> read,int token){
   lock(readingWindows){
     if(token!=seq)throw new OperationCanceledException();
     int count;
     readingWindows.TryGetValue(handle,out count);
     if(count>=2||activeReads>=4)
       throw new InvalidOperationException("之前的窗口读取仍未返回，请稍后重试");
     readingWindows[handle]=count+1;
     activeReads++;
   }
   T result;
   try{
     result=await Task.Run(async ()=>{
       if(token!=seq)throw new OperationCanceledException();
       return await read().ConfigureAwait(false);
     }).ConfigureAwait(false);
   }catch(Exception){
     // A late fault belongs to the same abandoned request as a late result.
     if(token!=seq)throw new OperationCanceledException();
     throw;
   }finally{
     lock(readingWindows){
       if(--readingWindows[handle]==0)readingWindows.Remove(handle);
       activeReads--;
     }
   }
   if(token!=seq)throw new OperationCanceledException();
   return result;
 }
 static async Task<T> CheckWindowRead<T>(IntPtr handle,Func<T> read){
   int token=seq;
   var work=ReadForRequest(handle,()=>Task.FromResult(read()),token);
   T result;
   try{
     if(!await ProviderReady(work,3200).ConfigureAwait(false))
       throw new TimeoutException("读取控件超时，已停止后续操作，请核对窗口");
     result=await work.ConfigureAwait(false);
   }catch(Exception){
     if(token!=seq)throw new OperationCanceledException();
     throw;
   }
   if(token!=seq)throw new OperationCanceledException();
   return result;
 }
}
