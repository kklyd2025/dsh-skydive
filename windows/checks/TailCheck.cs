using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

partial class Dive {
 static async Task VerifySpeechIdle(){
   Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
   LocalSpeech.Synthesize("第一句");
   using(var first=Process.GetProcessById(LocalSpeech.WorkerId)){
     LocalSpeech.Synthesize("第二句");
     if(first.Id!=LocalSpeech.WorkerId)throw new Exception("worker not reused");
     Console.WriteLine("reuse working set bytes="+first.WorkingSet64);
     LocalSpeech.ReleaseOnHide();
     if(!first.WaitForExit(5000)||LocalSpeech.WorkerId!=0)throw new Exception("hide release failed");
     Console.WriteLine("PASS hide released worker");
   }
   var audio=LocalSpeech.Synthesize("重新打开");
   using(var next=Process.GetProcessById(LocalSpeech.WorkerId)){
     if(audio.Length<=44)throw new Exception("restart failed");
     var watch=Stopwatch.StartNew();
     await Task.Delay(42000);
     if(next.HasExited)throw new Exception("premature retirement");
     if(!next.WaitForExit(10000)||LocalSpeech.WorkerId!=0)throw new Exception("idle leak");
     Console.WriteLine("PASS restarted and exited after idle ms="+watch.ElapsedMilliseconds);
   }
 }
 static async Task VerifyDiscardTail(){
   Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
   var fragment=LocalSpeech.Synthesize("多少");
   var command=LocalSpeech.Synthesize("请打开设置");
   using(var engine=new Offline()){
     engine.Load();
     var events=new ConcurrentQueue<string>();
     var finals=new ConcurrentQueue<string>();
     Exception failure=null;
     engine.Failed=e=>failure=e;
     engine.Transcript=(text,final,revision)=>{
       events.Enqueue(text);
       if(final)finals.Enqueue(text);
     };
     // Hold a packet in the real capture queue across both cancellation paths.
     using(var entered=new ManualResetEventSlim())
     using(var release=new ManualResetEventSlim())
     using(var capture=new Offline.CaptureQueue(engine,()=>{
       entered.Set();release.Wait(4000);
     })){
       try{
         capture.Accept(new byte[1600]);
         if(!entered.Wait(3000))throw new Exception("capture stalled");
         int alerts=0;
         engine.CaptureSignal=backlog=>{if(backlog)alerts++;};
         for(int i=0;i<40;i++)capture.Accept(new byte[1600]);
         if(!engine.CatchingUp||engine.PeakFrames!=40||alerts!=1)throw new Exception("queue alert");
         engine.Interrupt(true);
         engine.Interrupt();
       }finally{release.Set();}
     }
     if(engine.CatchingUp)throw new Exception("queue did not recover");
     Console.WriteLine("PASS blocked decoder 40 frames, one alert, cancelled and drained");
     for(int i=0;i<12;i++)engine.Feed(new byte[160]); // only 60 ms
     await FeedSpeech(engine,fragment,false);
     await engine.ReviewsDone();
     if(failure!=null)throw failure;
     if(!events.IsEmpty)throw new Exception("tail escaped: "+String.Join(",",events));
     Console.WriteLine("PASS interrupted tail suppressed");
     await FeedSpeech(engine,command,false);
     await engine.ReviewsDone();
     if(failure!=null)throw failure;
     string next;
     if(!finals.TryDequeue(out next)||!next.Contains("打开设置")||!finals.IsEmpty)
       throw new Exception("next command: "+String.Join(",",events));
     Console.WriteLine("PASS one new command: "+next);
     // Finish an actual second pass, then stall the decoder until 20 more
     // packets arrive. Release the reviewed result only after full recovery.
     int delayed=0;
     engine.DelayedReview=stamp=>Interlocked.Increment(ref delayed);
     using(var reviewed=new ManualResetEventSlim())
     using(var publish=new ManualResetEventSlim()){
       engine.ReviewReady=()=>{reviewed.Set();publish.Wait(20000);};
       try{
         await FeedSpeech(engine,command,false);
         if(!reviewed.Wait(13500))throw new Exception("missing delayed review");
         int epoch=engine.BacklogEpoch;
         using(var blocked=new ManualResetEventSlim())
         using(var resume=new ManualResetEventSlim())
         using(var queue=new Offline.CaptureQueue(engine,()=>{blocked.Set();resume.Wait(5000);})){
           try{
             queue.Accept(new byte[1600]);
             if(!blocked.Wait(3000))throw new Exception("decoder did not block");
             for(int i=0;i<20;i++)queue.Accept(new byte[1600]);
             if(!engine.CatchingUp)throw new Exception("backlog not detected");
           }finally{resume.Set();}
         }
         if(engine.CatchingUp||engine.BacklogEpoch!=epoch+1)throw new Exception("backlog did not drain");
       }finally{publish.Set();engine.ReviewsDone().GetAwaiter().GetResult();engine.ReviewReady=null;}
     }
     if(failure!=null)throw failure;
     if(delayed!=1||!finals.IsEmpty)throw new Exception("stale review escaped");
     Console.WriteLine("PASS stale second pass blocked after queue drained");
     await FeedSpeech(engine,command,false);
     await engine.ReviewsDone();
     if(failure!=null)throw failure;
     if(!finals.TryDequeue(out next)||!next.Contains("打开设置")||!finals.IsEmpty||delayed!=1)
       throw new Exception("fresh command missing after recovery");
     Console.WriteLine("PASS recovered command once: "+next);
   }
 }
}
