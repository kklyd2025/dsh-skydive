using System;
using System.IO;
using System.Linq;

partial class Dive {
 public static void CheckHostGuard(){
   HostChannel.CheckStopQueue();
   Console.WriteLine("PASS host stop at full output capacity, ordered cancel, idle and receipt, bounded recovery");
   HostChannel.CheckStopDeadlines();
   Console.WriteLine("PASS host cancellation and receipt deadlines include queue and flush, stale callbacks, no retry, queued resources released");
 }
 sealed partial class HostChannel {
   sealed partial class Deadline {
     internal void SimulateTimeout(){Expire(null);}
     internal bool Retired{get{return System.Threading.Volatile.Read(ref settled)!=0;}}
   }
   sealed class StopWriter:StringWriter {
     internal Action flushed;
     public override void Flush(){flushed();}
   }
   internal static void CheckStopDeadlines(){
     // Hold the drain manually. Invoke the real timeout callback at a
     // known boundary, without a blocked pipe, sleeping or opening a UI.
     const string cancel="{\"cancel\":true}",idle="{\"nativeBusy\":false}",receipt="{\"stopped\":123}";
     foreach(string mode in new[]{"cancel","queued","flush","success","disconnect"}){
       using(var sink=new StopWriter()){
         var channel=new HostChannel(null,sink,null){draining=true};
         try{
           channel.Send(cancel);channel.Send(idle);channel.Send(receipt);
           var cancelLimit=channel.outgoing.First.Value.deadline;
           var stopLimit=channel.outgoing.Last.Value.deadline;
           if(cancelLimit==null||cancelLimit.limit!=10000||stopLimit==null||stopLimit.limit!=3000||
              channel.outgoing.First.Next.Value.deadline!=null)throw new Exception("missing queued stop budget");
           int flushed=0;
           channel.sent=new object();
           sink.flushed=()=>{
             flushed++;
             var active=channel.activeWrite;
             if(active==null||active.Retired||flushed==1&&active!=cancelLimit||flushed==3&&active!=stopLimit)
               throw new Exception("host queue deadline replaced before flush");
             if(flushed==1&&mode=="queued")stopLimit.SimulateTimeout();
             if(flushed==3&&mode=="flush")stopLimit.SimulateTimeout();
           };
           if(mode=="cancel"||mode=="disconnect"){
             channel.Send("private-page",seq);
             if(mode=="cancel")cancelLimit.SimulateTimeout();else channel.Disconnect();
           }else channel.Drain();
           if(!cancelLimit.Retired||!stopLimit.Retired||channel.activeWrite!=null||
              channel.outgoing.Count!=0||channel.pendingPage!=null)throw new Exception("host retained pending output "+mode);
           // Timer.Dispose cannot retract an already queued callback.
           cancelLimit.SimulateTimeout();stopLimit.SimulateTimeout();
           int expected=mode=="cancel"||mode=="disconnect"?0:mode=="queued"?1:3;
           if(channel.Closed!=(mode!="success")||channel.Closed&&channel.sent!=null||flushed!=expected||
              sink.ToString()!=String.Concat(new[]{cancel,idle,receipt}.Take(expected).Select(x=>x+sink.NewLine)))
             throw new Exception("stale host callback, duplicate or missing frame "+mode);
         }finally{channel.Disconnect();}
       }
     }
   }
   internal static void CheckStopQueue(){
     // Model a blocked writer by never dequeuing until every frame is
     // pending. No dispatcher, timer, stream I/O or application state.
     var channel=new HostChannel(null,TextWriter.Null,null);
     var queue=channel.outgoing;
     var normal=json.Serialize(new{visible=true});
     var controls=new[]{json.Serialize(new{cancel=true}),json.Serialize(new{nativeBusy=false}),
       json.Serialize(new{stopped=9007199254740991L})};
     lock(queue){
       for(int i=0;i<MaxPending;i++)
         if(!channel.Enqueue(normal,null,null))throw new Exception("early host queue saturation");
       foreach(var invalid in new[]{normal,"{\"stopped\":0}","{\"stopped\":1,\"task\":\"x\"}",
         "{\"nativeBusy\":true}","{\"cancel\":false}"})
         if(channel.Enqueue(invalid,null,null))throw new Exception("normal frame consumed stop reserve");
       if(channel.Enqueue(controls[0],seq,null))throw new Exception("page consumed stop reserve");
       foreach(var frame in controls){
         if(!channel.Enqueue(frame,null,null)||channel.Enqueue(frame,null,null))
           throw new Exception("missing or unbounded stop slot "+frame);
       }
       if(queue.Count!=MaxPending+3||!queue.Select(m=>m.text).SequenceEqual(
          Enumerable.Repeat(normal,MaxPending).Concat(controls)))
         throw new Exception("stop output dropped or reordered");
       queue.RemoveFirst();
       if(!channel.Enqueue(normal,null,null)||channel.Enqueue(normal,null,null))
         throw new Exception("ordinary capacity did not recover independently");
       for(int i=0;i<MaxPending-1;i++)queue.RemoveFirst();
       for(int i=1;i<MaxPending;i++)channel.Enqueue(normal,null,null);
       foreach(var frame in controls){
         if(queue.First.Value.text!=frame)throw new Exception("stale receipt before cancellation");
         queue.RemoveFirst();
         if(!channel.Enqueue(frame,null,null)||channel.Enqueue(frame,null,null))
           throw new Exception("stop reserve leaked after drain");
       }
     }
   }
 }
}
