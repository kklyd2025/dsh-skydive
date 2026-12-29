using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Threading;

partial class Dive {
 // Producer-side interruption. No dispatcher access or desktop sampling in
 // the predicate: provider threads check it immediately before committing.
 internal static int SpeechRequestId{get{return requestGeneration;}}
 sealed class SpeechNotice {
   Offline engine;
   Action delivery;
   DispatcherOperation operation;
   bool guarded,retireOnHold;
   // Only count notices which opted in. An uninterrupted sequence of
   // controls should not keep rescanning every earlier control.
   static int stopCandidates,holdCandidates;
   // Written only under posted. Zero avoids taking the lock when idle.
   static volatile int captures;
   long replaceableOrder;
   readonly int? generation;
   readonly int request;
   readonly int? revision,choices,edits;
   static readonly LinkedList<SpeechNotice> posted=new LinkedList<SpeechNotice>();
   LinkedListNode<SpeechNotice> node;
   SpeechNotice(Offline source,int? capture,int command,int? segment,int? list,int? input){
     engine=source;generation=capture;request=command;revision=segment;choices=list;edits=input;
   }
   internal static bool Waiting(){
     for(;;){
       List<DispatcherOperation> cancel=null;
       bool waiting=FindGuard(ref cancel);
       if(cancel==null)return waiting;
       AbortPending(cancel);
       // Dispatcher hooks may have posted a new guard during Abort.
       // Recheck before allowing any write to proceed.
       if(waiting)return true;
     }
   }
   // Post validates capture identity under the same lock, so obsolete
   // entries for this listener form a prefix, ignoring device callbacks.
   static void Prune(Offline source,ref List<DispatcherOperation> cancel){
     for(var cursor=posted.First;cursor!=null;){
       var n=cursor.Value;
       cursor=cursor.Next;
       if(n.engine!=source||!n.generation.HasValue)continue;
       if(source.SameCapture(n.generation.Value))break;
       n.RetireOperation(ref cancel);
     }
   }
   static bool FindGuard(ref List<DispatcherOperation> cancel){
     if(HostStopPending)return true;
     var source=listener;
     if(source==null)return false;
     if(source.Stopped)return true;
     if(captures==0&&!source.OnsetQueued)return false;
     lock(posted){
       Prune(source,ref cancel);
       if(!source.OnsetQueued)return false;
       // New capture events are behind any undrained captions. Retire
       // obsolete capture guards once, without running their UI actions.
       for(var cursor=posted.Last;cursor!=null;){
         var n=cursor.Value;
         cursor=cursor.Previous;
         if(n.engine!=source||!n.generation.HasValue)continue;
         if(!source.SameCapture(n.generation.Value)){n.RetireOperation(ref cancel);continue;}
         if(!n.guarded)continue;
         if(n.request==requestGeneration&&
            (!n.revision.HasValue||n.revision==source.Revision)&&
            (!n.edits.HasValue||n.edits==inputChanges)&&
            (!n.choices.HasValue||n.choices==ChoiceRevision))return true;
       }
     }
     return false;
   }
   void Detach(){
     if(node==null)return;
     posted.Remove(node);node=null;
     if(generation.HasValue)--captures;
     if(replaceableOrder>0){
       --stopCandidates;
       if(retireOnHold)--holdCandidates;
     }
     if(guarded)engine.FinishOnset();
     PendingPartial.Release(delivery);
     engine=null;delivery=null;operation=null;
   }
   void Remove(){lock(posted)Detach();}
   void Deliver(){
     Action run;
     lock(posted)run=engine!=null&&(!generation.HasValue||engine.SameCapture(generation.Value))?delivery:null;
     try{if(run!=null)run();}finally{Remove();}
   }
   internal static void Retire(Offline source){
     Retire(source,null,0,0);
   }
   // Only results which already check the matching cutoff on delivery
   // opt in. A pause or mute must never prune a safety rejection.
   static void Retire(Offline source,int? capture,int command,long before,bool hold=false){
     List<DispatcherOperation> cancel=null;
     lock(posted){
       if(capture.HasValue&&(hold?holdCandidates:stopCandidates)==0)return;
       for(var cursor=posted.First;cursor!=null;){
         var notice=cursor.Value;
         cursor=cursor.Next;
         if(notice.engine!=source)continue;
         if(capture.HasValue&&(notice.generation!=capture||notice.request!=command||
            notice.replaceableOrder<=0||notice.replaceableOrder>=before||hold&&!notice.retireOnHold))continue;
         notice.RetireOperation(ref cancel);
       }
     }
     AbortPending(cancel);
   }
   void RetireOperation(ref List<DispatcherOperation> cancel){
     if(operation!=null){
       if(cancel==null)cancel=new List<DispatcherOperation>();
       cancel.Add(operation);
     }
     Detach();
   }
   static void AbortPending(List<DispatcherOperation> cancel){
     // Abort can invoke dispatcher hooks. Never hold the producer lock.
     if(cancel!=null)foreach(var op in cancel)if(op.Status==DispatcherOperationStatus.Pending)op.Abort();
   }
   // A quiet segment can reach the decoder without a capture onset.
   // Protect the pending write without reordering captions or counting
   // the same decoded input twice. A paused task has no write to revoke
   // and must still accept its own spoken resume.
   internal static void Result(Offline engine,int request,int revision,int choices,int edits,
      DispatcherPriority priority,Action action,bool heard=true,long replaceableOrder=0){
     int generation;
     if(!engine.TryCaptureStamp(revision,out generation)){PendingPartial.Release(action);return;}
     if(!busy||paused||edits!=inputChanges||choices!=ChoiceRevision||request!=requestGeneration){
       Post(engine,generation,request,revision,choices,action,priority,edits,heard,false,replaceableOrder,retireOnHold:true);return;
     }
     Post(engine,generation,request,revision,choices,action,priority,edits,heard,replaceableOrder:replaceableOrder,retireOnHold:true);
   }
   // Device notifications belong to the listener, not one phrase. Fail()
   // stops capture before posting its error, so it must survive that reset.
   internal static void Device(Offline engine,Action action){
     Post(engine,null,0,null,null,action,guard:false);
   }
   internal static void Post(Offline engine,int? generation,int request,int? revision,int? choices,Action action,
       DispatcherPriority priority=DispatcherPriority.Send,int? edits=null,bool heard=false,bool guard=true,
       long replaceableOrder=0,long stopOrder=0,long holdOrder=0,bool retireOnHold=false){
     var notice=new SpeechNotice(engine,generation,request,revision,choices,edits){
       delivery=action,guarded=guard,replaceableOrder=replaceableOrder,retireOnHold=retireOnHold};
     lock(posted){
       if(listener!=engine||generation.HasValue&&!engine.SameCapture(generation.Value)){
         PendingPartial.Release(action);return;
       }
       notice.node=posted.AddLast(notice);
       if(generation.HasValue)++captures;
       if(replaceableOrder>0){
         ++stopCandidates;
         if(retireOnHold)++holdCandidates;
       }
       if(guard)engine.QueueOnset(heard);
     }
     try{
       if(guard)WakeDragForSpeech(request);
       var op=bar.Dispatcher.BeginInvoke(priority,new Action(notice.Deliver));
       op.Aborted+=(s,e)=>notice.Remove();
       List<DispatcherOperation> cancel=null;
       bool retired;
       lock(posted){
         retired=notice.node==null;
         if(!retired)notice.operation=op;
         // A paused listener may never reach a write check. Prune after
         // the new guard is installed, then abort outside the lock.
         if(generation.HasValue&&captures>1)Prune(engine,ref cancel);
       }
       AbortPending(cancel);
       if(retired&&op.Status==DispatcherOperationStatus.Pending)op.Abort();
       if(op.Status==DispatcherOperationStatus.Aborted){notice.Remove();return;}
     }catch{notice.Remove();throw;}
     // Install the new control guard before retiring older results.
     if(stopOrder>0&&generation.HasValue)Retire(engine,generation,request,stopOrder);
     else if(holdOrder>0&&generation.HasValue)Retire(engine,generation,request,holdOrder,true);
   }
 }
 // A provider can reach its last write check while capture is still
 // debouncing. Do not wait or retry a potentially non-idempotent operation.
 // Capture publishes the confirmed notice before clearing the candidate.
 static bool CanCommit(int token){
   // Waiting can abort stale dispatcher operations. A new first packet
   // can arrive inside those hooks before there is a confirmed notice.
   return seq==token&&!PossibleOnset()&&!SpeechNotice.Waiting()&&!PossibleOnset()&&seq==token;
 }
 // UI thread only. Pause owns the single cancellation and invalidates
 // work already queued for this request. The original stop still arrives.
 static bool YieldToSpeech(){
   if(!SpeechNotice.Waiting())return false;
   if(busy&&!paused)Pause("听到新的语音，已暂停");
   return true;
 }
 static bool PossibleOnset(){
   var source=listener;
   return source!=null&&source.MayStart(requestGeneration,ChoiceRevision);
 }
 // Hold a reply while the first loud packets are still being debounced.
 // A short knock releases it. A missing packet must not authorize it.
 static async Task<bool> WaitForOnset(int token){
   int start=Environment.TickCount;
   while(token==seq&&busy&&!paused){
     if(YieldToSpeech())return false;
     if(!PossibleOnset()){
       if(YieldToSpeech()||token!=seq||!busy||paused)return false;
       if(!PossibleOnset())return true;
     }
     if(unchecked((uint)(Environment.TickCount-start))>=180){
       Pause("语音输入尚未稳定，请核对后继续");return false;
     }
     await Task.Delay(10);
   }
   return false;
 }
}
