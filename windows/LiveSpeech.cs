using System;
using System.Threading;
using System.Threading.Tasks;

// Feed owns the recognizer. Only the worker below touches the second-pass pipe.
sealed partial class Offline {
 public Action<string,bool,int> Transcript;
 public Action<int> Started;
 public Action<Exception> Failed;
 public Func<string,bool> Immediate;
 public Action ReviewReady;
 public int Revision {get{return Volatile.Read(ref revision);}}
 // Invalidate a held UI approval as soon as speech arrives. A queued
 // onset must also prevent a new press until the UI has processed it.
 int inputEpoch,onsets;
 internal int InputEpoch{get{return Volatile.Read(ref inputEpoch);}}
 internal bool OnsetQueued{get{return Volatile.Read(ref onsets)!=0;}}
 internal void HeardInput(){Interlocked.Increment(ref inputEpoch);}
 internal void QueueOnset(bool heard){Interlocked.Increment(ref onsets);if(!heard)HeardInput();}
 internal void FinishOnset(){Interlocked.Decrement(ref onsets);}
 sealed class Candidate {
   internal int request,choices,generation;
 }
 volatile Candidate candidate;
 internal bool MayStart(int request,int choices){
   var first=candidate;
   return first!=null&&first.request==request&&first.choices==choices&&SameCapture(first.generation);
 }
 internal void UpdateCandidate(bool possible,int generation,int request,int choices){
   if(!possible){candidate=null;return;}
   var first=candidate;
   if(first==null||first.generation!=generation)
     candidate=new Candidate{generation=generation,request=request,choices=choices};
 }
 int revision,captureGeneration;
 // Only the capture FIFO subscribes. Never run user callbacks under reviewLock.
 event Action captureRetired;
 // Ordered by strength. Never let a review downgrade an explicit stop.
 enum InputReset {None,Completed,Rebuild,DiscardTail}
 InputReset resetRequested;
 int endpointZeros=-1;
 // A natural final in the FIFO is already a decoder boundary. The UI
 // may retire its text, but does not own the packets behind that boundary.
 enum QueuedFinal {None,Pending,Closed}
 volatile QueuedFinal queuedFinal;
 internal bool CurrentTranscript(int stamp){
   return !stopped&&queuedFinal!=QueuedFinal.Closed&&Revision==stamp;
 }
 int? segmentRequest,segmentInput,segmentMark;
 // Queue recovery does not cut an utterance. A second burst or a final
 // decoded after recovery still belongs to the first packet's backlog epoch.
 int? segmentEpoch;
 bool segmentStartedLate;
 internal bool SegmentDelayed(int stamp){
   lock(reviewLock){
     return stamp==revision&&(CatchingUp||segmentStartedLate||
       segmentEpoch.HasValue&&segmentEpoch.Value!=BacklogEpoch);
   }
 }
 // Same ownership as the request, but editing the bar need not submit a
 // new request. Never read a WPF control on the audio or decoder thread.
 internal int InputAt(int stamp){
   int mark;
   return InputAt(stamp,out mark);
 }
 internal int InputAt(int stamp,out int mark){
   lock(reviewLock){
     if(stamp!=revision){mark=Dive.SpeechMarkId;return Dive.SpeechInputId;}
     if(!segmentMark.HasValue)segmentMark=Dive.SpeechMarkId;
     mark=segmentMark.Value;
     if(!segmentInput.HasValue)segmentInput=Dive.SpeechInputId;
     return segmentInput.Value;
   }
 }
 // NewSegment advances a transcript revision, but a manual interruption
 // invalidates the entire capture. Read both under the same lock at posting.
 internal bool TryCaptureStamp(int stamp,out int generation){
   int? request;
   return TrySegmentOwner(stamp,out generation,out request);
 }
 internal bool TrySegmentOwner(int stamp,out int generation,out int? request){
   lock(reviewLock){
     generation=captureGeneration;
     request=segmentRequest;
     return !stopped&&stamp==revision;
   }
 }
 internal bool SameCapture(int generation){
   return !stopped&&Volatile.Read(ref captureGeneration)==generation;
 }
 // True marks a backlog transition. An onset can occur while the queue is
 // already catching up, so consumers cannot infer the cause from CatchingUp.
 public Action<bool> CaptureSignal;
 // One timestamp per confirmed burst, shared with the UI. No PCM, window
 // snapshots or per-packet callbacks are retained by the stop affordance.
 internal sealed class SpeechPulse {
   readonly Func<int> ticks;
   volatile int last;
   internal SpeechPulse(Func<int> clock,int arrival){ticks=clock;last=arrival;}
   internal void Heard(int arrival){
     if(unchecked((uint)(arrival-last))<0x80000000u)last=arrival;
   }
   internal bool Recent(){
     int stamp=last;
     return unchecked((uint)(ticks()-stamp))<3200;
   }
 }
 internal SpeechPulse SignalPulse;
 internal int? SignalChoices{get;private set;}
 internal int? SignalRequest{get;private set;}
 internal int? SignalGeneration{get;private set;}
 internal Func<Dive.SpeechWindow,Dive.SpeechWindow> ReadWindow;
 internal volatile Dive.SpeechWindow LatestWindow;
 internal Dive.SpeechWindow SampleWindow(){
   return SampleWindow(Volatile.Read(ref captureGeneration));
 }
 Dive.SpeechWindow SampleWindow(int generation){
   var read=ReadWindow;
   if(read==null||!SameCapture(generation))return null;
   var window=read(LatestWindow);
   // A stop can retire the packet while the window provider is blocked.
   // Never carry that old observation into the next capture.
   lock(reviewLock){
     if(!SameCapture(generation))return null;
     return LatestWindow=window;
   }
 }
 public Action<int> DelayedReview;
 int backlogEpoch;
 public int BacklogEpoch {get{return Volatile.Read(ref backlogEpoch);}}
 public volatile bool CatchingUp;
 public int PeakFrames;
 public int PeakQueueMs;
 internal const int DelayLimitMs=800;
 internal static bool Late(int start,int now){return unchecked((uint)(now-start))>=DelayLimitMs;}
 bool MarkBacklog(){
   if(CatchingUp)return false;
   CatchingUp=true;
   Interlocked.Increment(ref backlogEpoch);
   return true;
 }
 internal void BeginBacklog(){
   if(MarkBacklog()&&CaptureSignal!=null)CaptureSignal(true);
 }
 // Partial waveIn buffers can be shorter than 50 ms. Both paths debounce
 // by elapsed samples (100 ms onset, 300 ms release) at 16 kHz mono.
 internal sealed class Activity {
   int high,low,dips;
   double floor=90;
   public bool Talking{get;private set;}
   internal bool Rising{get{return !Talking&&high>0;}}
   public int? StartChoices{get;private set;}
   public int? StartRequest{get;private set;}
   public int? StartInput{get;private set;}
   internal int? StartMark{get;private set;}
   internal int StartEpoch{get;private set;}
   internal bool StartDelayed{get;private set;}
   public Dive.SpeechWindow StartWindow{get;private set;}
   public bool Loud(double rms){return rms>Math.Max(340,floor*3.5);}
   void ForgetStart(){StartChoices=StartRequest=StartInput=StartMark=null;StartWindow=null;StartEpoch=0;StartDelayed=false;}
   public void Reset(){high=low=dips=0;Talking=false;ForgetStart();}
   public bool Update(double rms,int count,int? choices=null,Dive.SpeechWindow window=null,int? request=null,int? edits=null,
                      int epoch=0,bool delayed=false,int? mark=null){
     if(count<=0)return false;
     if(Loud(rms)){
       // Debounce over multiple packets, but keep the choices from the
       // first voiced packet, even across a brief dip before the threshold.
       if(high==0&&!Talking){
         StartChoices=choices;StartWindow=window;StartRequest=request;StartInput=edits;StartMark=mark;
         StartEpoch=epoch;StartDelayed=delayed;
       }
       low=0;high=Math.Min(1600,high+count);
       if(high>=1600&&!Talking){dips=0;Talking=true;return true;}
     }else{
       // A short packet may catch the dip between two voiced peaks that
       // a 50 ms buffer averages together. Retain up to 20 ms total above
       // the floor, but never credit that time toward the 100 ms onset.
       if(!Talking&&high>0&&count<=320-dips&&rms>Math.Max(340,floor*2.4)){
         dips+=count;return false;
       }
       high=dips=0;low=Math.Min(4800,low+count);
       double keep=count==800?.95:Math.Pow(.95,count/800.0);
       // A soft syllable at the end of speech must not raise the threshold
       // for the next interruption. Still follow a falling background.
       if(!Talking||rms<floor)floor=floor*keep+rms*(1-keep);
       if(low>=4800)Talking=false;
       if(!Talking)ForgetStart();
     }
     return false;
   }
 }
 // waveIn can return several already-completed buffers after the producer
 // was descheduled. Preserve the age of that audio when handing it off.
 internal sealed class CaptureTimeline {
   int previous;
   long lateSamples;
   public CaptureTimeline(int started){previous=started;}
   // The next buffer is still being recorded. Drop accumulated clock drift,
   // but retain the last arrival time so a subsequent long gap is visible.
   public void WaitingForDevice(){lateSamples=0;}
   public int Arrival(int now,int samples){
     var elapsed=unchecked((uint)(now-previous));
     previous=now;
     lateSamples=Math.Max(0,lateSamples+16L*elapsed-samples);
     return unchecked(now-(int)Math.Min(int.MaxValue,lateSamples/16));
   }
 }
 // One idle decoder thread can cover a rapid close/reopen. Never queue
 // behind another session's blocked decoder. Each capture gets a new
 // Task and execution context, with no session stored while idle.
 sealed partial class CaptureThread {
   static readonly object gate=new object();
   static CaptureThread idle;
   const int idleMs=10000;
   Task next;
   internal static Task Start(Action consume){
     // A task created under suppressed flow may run without a context
     // boundary. Keep that work on a disposable thread.
     if(ExecutionContext.IsFlowSuppressed())
       return Task.Factory.StartNew(consume,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
     var work=new Task(consume,CancellationToken.None,TaskCreationOptions.DenyChildAttach);
     lock(gate){
       if(idle!=null){
         idle.next=work;
         idle=null;
         Monitor.Pulse(gate);
         return work;
       }
     }
     var slot=new CaptureThread{next=work};
     var thread=new Thread(slot.Run){IsBackground=true,Name="Skydive voice queue"};
     // The task already captured the caller's context. Do not also bind
     // the lifetime of the first caller to the reusable thread.
     using(ExecutionContext.SuppressFlow())thread.Start();
     return work;
   }
   [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
   void Execute(){
     var work=next;
     next=null;
     // As for StartNew, faults are observed via CheckWorker and Dispose.
     work.RunSynchronously(TaskScheduler.Default);
   }
   void Run(){
     for(;;){
       Execute();
       lock(gate){
         if(idle!=null)return;
         idle=this;
         Monitor.Wait(gate,idleMs);
         // A handoff may win the lock just after the timeout.
         if(next==null){idle=null;return;}
       }
     }
   }
 }
 // Capture never calls Vosk.
 public sealed class CaptureQueue : IDisposable {
   readonly Offline owner;
   // Match the original 16/3/64 full-buffer thresholds at 16 kHz.
   // Keep a packet cap as well so tiny buffers cannot grow the queue unbounded.
   const int recoverMs=150,limitMs=3200,limitSamples=limitMs*16;
   // One producer, one decoder. Change the FIFO and its sample count under
   // the same lock so cancellation can remove pending audio atomically.
   struct Packet {
     public Dive.SpeechWindow window;
     public double rms;
     public int peak;
     public int generation,arrival,choices,request,edits,mark;
     public byte[] pcm;
     public bool owned,discontinuous;
   }
   // Only the device producer transfers ownership. Replay and caller buffers
   // passed to AcceptPacket must never be cleared or reused by this queue.
   const int spareLimit=8;
   readonly byte[][] spares=new byte[spareLimit][];
   int spareCount;
   internal byte[] Rent(int bytes){
     if(bytes<=0||bytes>deviceBytes||(bytes&1)!=0)throw new InvalidOperationException("录音缓冲区长度无效");
     lock(spares){
       if(complete)throw new ObjectDisposedException("CaptureQueue");
       for(int i=spareCount-1;i>=0;i--){
         var available=spares[i];
         if(available.Length!=bytes)continue;
         --spareCount;
         if(i<spareCount)Array.Copy(spares,i+1,spares,i,spareCount-i);
         spares[spareCount]=null;
         return available;
       }
     }
     return new byte[bytes];
   }
   internal void Return(byte[] pcm){
     Array.Clear(pcm,0,pcm.Length);
     lock(spares){
       if(complete)return;
       // Retire the oldest idle buffer. Replacing slot zero forever
       // pins seven obsolete sizes when packet lengths change.
       if(spareCount==spareLimit){
         Array.Copy(spares,1,spares,0,spareLimit-1);
         spareCount--;
       }
       spares[spareCount++]=pcm;
     }
   }
   void DiscardQueued(){
     while(frames.Count!=0){
       var item=frames.Dequeue();
       if(item.owned)Return(item.pcm);
     }
     queuedSamples=0;fullWindow.Reset();
   }
   void RetirePending(){
     // The producer may be waiting on capacity or a device that went
     // silent. Neither it nor the in-flight decoder has to make progress.
     // Read the generation under the FIFO lock: fresh PCM may already have
     // arrived. Only the producer resets its own onset and pulse state.
     lock(frames){
       if(!owner.stopped&&queueGeneration==Volatile.Read(ref owner.captureGeneration))return;
       int count=frames.Count;
       DiscardQueued();
       if(!missingAudio)owner.CatchingUp=false;
       Interlocked.Add(ref processed,count);
       Monitor.PulseAll(frames);
     }
   }
   // Reserve a short capture burst before recording. Leave the 3.2 s
   // recovery capacity lazy for sessions that never accumulate backlog.
   readonly System.Collections.Generic.Queue<Packet> frames=new System.Collections.Generic.Queue<Packet>(spareLimit);
   readonly Func<int> ticks;
   int lastPacket;
   int? previousArrival;
   bool missingAudio;
   // Protected by frames. A dequeued packet can still be blocked in the
   // native recognizer even when the FIFO is empty or entirely fresh.
   int? decodingGeneration;
   int decodingArrival;
   bool DecoderLate(int now){
     return decodingGeneration==Volatile.Read(ref owner.captureGeneration)&&Late(decodingArrival,now);
   }
   public uint PeakWaitMs;
   uint Age(int arrival){return unchecked((uint)(ticks()-arrival));}
   // An optional early check must not compete with the main decoder while
   // it is still working through more than the normal recovery window.
   internal bool TimelyForReview(int arrival){return Age(arrival)<=recoverMs;}
   internal bool ReadyForEndpoint(int arrival){
     lock(frames)return !complete&&!missingAudio&&frames.Count==0&&TimelyForReview(arrival);
   }
   internal bool StillQuiet(int arrival,NavigationTail tail){
     return tail!=null&&ContinuousCapture(arrival,tail);
   }
   // Only the stop-only segment close may precede queued speech. The
   // timestamps must still be continuous through the newest packet.
   internal bool ReadyForStop(int arrival){return ContinuousCapture(arrival,null);}
   bool ContinuousCapture(int arrival,NavigationTail tail){
     lock(frames){
       if(complete||missingAudio||owner.stopped||owner.CatchingUp||Age(arrival)>=DelayLimitMs)return false;
       // During the final decode the capture thread keeps submitting PCM.
       // Require continuous quiet through the newest packet, never assume
       // a long wait or a gap in delivery means the speaker stayed silent.
       int last=arrival;
       foreach(var item in frames){
         if(unchecked((uint)(item.arrival-last))>recoverMs||tail!=null&&!tail.Matches(item.rms,item.peak))return false;
         last=item.arrival;
       }
       return TimelyForReview(last);
     }
   }
   InvalidOperationException CaptureLost(){
     var error=new InvalidOperationException("语音采集中断，已停止，请重新打开麦克风后重说");
     owner.Fail(error);
     return error;
   }
   // Called by the producer while waveIn has no completed buffer. Silence
   // still delivers PCM. A disconnected or wedged device may deliver none.
   internal void CheckDevice(){
     if(owner.stopped)return;
     int now=ticks();
     uint gap=unchecked((uint)(now-lastPacket));
     if(gap>limitMs)throw CaptureLost();
     bool alert;
     lock(frames){
       if(owner.stopped||complete||missingAudio||owner.CatchingUp&&gap<DelayLimitMs)return;
       if(gap>=DelayLimitMs)missingAudio=true;
       else if(!DecoderLate(now))return;
       alert=owner.MarkBacklog();
     }
     if(alert&&owner.CaptureSignal!=null)owner.CaptureSignal(true);
   }
   // The last packet may spend seconds inside the decoder without a single
   // further enqueue. Check it again before its partial or final is delivered.
   internal void CheckDecodedAge(int generation,int arrival){
     if(!Late(arrival,ticks()))return;
     lock(frames){
       if(owner.stopped||generation!=Volatile.Read(ref owner.captureGeneration)||!owner.MarkBacklog())return;
     }
     if(owner.CaptureSignal!=null)owner.CaptureSignal(true);
   }
   int queuedSamples,queueGeneration;
   volatile bool complete;
   bool consumerReady,devicePrepared;
   readonly System.Diagnostics.Stopwatch fullWindow=new System.Diagnostics.Stopwatch();
   public int CapacityWaits,CapacityWindows;
   public long FirstDecodeMs=-1;
   readonly Task worker;
   readonly Activity activity=new Activity();
   SpeechPulse pulse;
   long processed;
   public long ProcessedFrames{get{return Interlocked.Read(ref processed);}}
   public CaptureQueue(Offline engine,Action beforeDecode=null):this(engine,beforeDecode,()=>Environment.TickCount){}
   internal CaptureQueue(Offline engine,Action beforeDecode,Func<int> clock){
     ticks=clock;lastPacket=ticks();
     owner=engine;queueGeneration=Volatile.Read(ref engine.captureGeneration);
     // Subscribe before the consumer can sleep. A stop concurrent with
     // startup must wake it even if the producer never submits a packet.
     owner.captureRetired+=RetirePending;
     try{worker=CaptureThread.Start(()=>{
       try{Consume(engine,beforeDecode);}
       catch(Exception error){
         // The producer can itself be stalled. Retire the capture before
         // publishing the faulted task, without waiting for another poll.
         try{engine.Fail(error);}
         finally{
           lock(frames){
             DiscardQueued();
             Monitor.PulseAll(frames);
           }
         }
         throw;
       }
     });}catch{
       owner.captureRetired-=RetirePending;
       throw;
     }
   }
   // Called once by the producer before waveInStart. Device preparation
   // and worker startup are not gaps in a live PCM stream.
   internal bool PrepareDevice(){
     var wait=System.Diagnostics.Stopwatch.StartNew();
     lock(frames){
       while(!consumerReady&&!owner.stopped&&!complete){
         long remaining=limitMs-wait.ElapsedMilliseconds;
         if(remaining<=0)throw new TimeoutException("语音处理线程未就绪，请重试");
         Monitor.Wait(frames,(int)remaining);
       }
       if(owner.stopped||complete)return false;
       if(devicePrepared)throw new InvalidOperationException("语音采集已准备");
       devicePrepared=true;
       lastPacket=ticks();
       return true;
     }
   }
   void Consume(Offline engine,Action beforeDecode){
       lock(frames){
         consumerReady=true;
         Monitor.PulseAll(frames);
       }
       for(;;){
         Packet item;
         bool alert;
         lock(frames){
           while(frames.Count==0&&!complete&&!engine.stopped)Monitor.Wait(frames);
           if(frames.Count==0||engine.stopped)return;
           item=frames.Dequeue();
           decodingGeneration=item.generation;
           decodingArrival=item.arrival;
           queuedSamples-=item.pcm.Length/2;
           uint age=Age(item.arrival);
           PeakWaitMs=Math.Max(PeakWaitMs,age);
           alert=age>=DelayLimitMs&&item.generation==Volatile.Read(ref engine.captureGeneration)&&engine.MarkBacklog();
           if(fullWindow.IsRunning)Monitor.Pulse(frames);
         }
         try{
           if(alert&&engine.CaptureSignal!=null)engine.CaptureSignal(true);
           if(beforeDecode!=null)beforeDecode();
           if(item.discontinuous)engine.BreakActivity(item.generation);
           var first=FirstDecodeMs<0?System.Diagnostics.Stopwatch.StartNew():null;
           try{engine.Feed(item.pcm,item.generation,this,item.arrival,item.choices,item.rms,item.peak,item.window,item.request,item.edits,item.mark);}
           catch(OperationCanceledException){
             if(!engine.stopped||engine.workerDecoder==null)throw;
             return;
           }
           if(first!=null)FirstDecodeMs=first.ElapsedMilliseconds;
         }finally{if(item.owned)Return(item.pcm);}
         lock(frames){
           decodingGeneration=null;
           // A short tail can still be seconds old after a stall. Keep
           // rejecting delayed actions until both measurements recover.
           if(!missingAudio&&queuedSamples<=recoverMs*16&&(frames.Count==0||Age(frames.Peek().arrival)<=recoverMs)){
             engine.CatchingUp=false;fullWindow.Reset();
           }
         }
         Interlocked.Increment(ref processed);
       }
   }
   public void CheckWorker(){if(worker.IsFaulted)worker.GetAwaiter().GetResult();}
   bool Fits(int samples){return frames.Count<640&&samples<=limitSamples-queuedSamples;}
   internal static int RemainingWait(long elapsedMs){return elapsedMs>=50?0:50-(int)elapsedMs;}
   public void Accept(byte[] pcm){AcceptPacket(pcm,ticks());}
   public void AcceptPacket(byte[] pcm,int arrival){
     bool owned=false;
     SubmitPacket(pcm,arrival,ref owned);
   }
   internal void AcceptOwned(byte[] pcm,int arrival){
     bool owned=true;
     try{SubmitPacket(pcm,arrival,ref owned);}
     finally{if(owned)Return(pcm);}
   }
   void RetireIncoming(byte[] pcm,ref bool owned){
     // A drain barrier can observe processed immediately, before the
     // producer's finally runs. Erase transferred audio before publication.
     if(owned){owned=false;Return(pcm);}
     Interlocked.Increment(ref processed);
   }
   void SubmitPacket(byte[] pcm,int arrival,ref bool owned){
     if(complete)throw new ObjectDisposedException("CaptureQueue");
     int request=Dive.SpeechRequestId,choices=Dive.ChoiceRevision,edits=Dive.SpeechInputId,mark=Dive.SpeechMarkId;
     CheckWorker();
     if(pcm.Length==0){CheckDevice();return;}
     if((pcm.Length&1)!=0)throw new ArgumentException("PCM 样本不完整","pcm");
     if(owner.stopped){RetireIncoming(pcm,ref owned);return;}
     int generation=Volatile.Read(ref owner.captureGeneration);
     int received=ticks();
     uint gap=unchecked((uint)(received-lastPacket));
     if(unchecked((uint)(received-arrival))>limitMs||gap>limitMs){
       // A chunk older than the entire safety window cannot establish
       // continuity. Invalidate prior callbacks before any onset or decode.
       throw CaptureLost();
     }
     // A descheduled producer can wake up with a completed packet, with
     // no intervening empty-buffer poll to trigger CheckDevice.
     if(gap>=DelayLimitMs)CheckDevice();
     lastPacket=received;
     // The backlog callback can have stopped or retired this capture.
     if(!owner.SameCapture(generation)){RetireIncoming(pcm,ref owned);return;}
     if(generation!=queueGeneration){
       lock(frames){
         // The in-flight packet is still guarded by Feed's generation check.
         // Account for discarded packets so drain barriers cannot hang.
         int discarded=frames.Count;
         DiscardQueued();if(!missingAudio)owner.CatchingUp=false;
         pulse=null;activity.Reset();previousArrival=null;queueGeneration=generation;
         // Publish completion only once all owned samples are erased.
         Interlocked.Add(ref processed,discarded);
       }
     }
     // A late waveIn burst can still contain contiguous samples. Only
     // separate the onsets when their estimated capture times have a gap.
     bool discontinuous=previousArrival.HasValue&&Late(previousArrival.Value,arrival);
     previousArrival=arrival;
     if(discontinuous){
       pulse=null;activity.Reset();
       owner.UpdateCandidate(false,generation,request,choices);
     }
     int peak;
     double rms=PacketLevel(pcm,out peak);
     var started=activity.Update(rms,pcm.Length/2,choices,null,request);
     if(owner.CaptureSignal!=null){
       // Publish the definite onset before clearing a provisional one.
       if(started){
         pulse=owner.SignalPulse=new SpeechPulse(ticks,arrival);
         owner.SignalChoices=activity.StartChoices;owner.SignalGeneration=generation;
         owner.SignalRequest=activity.StartRequest;
         try{owner.CaptureSignal(false);}finally{
           owner.SignalChoices=owner.SignalRequest=null;owner.SignalGeneration=null;owner.SignalPulse=null;
         }
       }else if(!activity.Talking)pulse=null;
       else if(pulse!=null&&activity.StartRequest==request&&activity.StartChoices==choices&&activity.Loud(rms))
         pulse.Heard(arrival);
       owner.UpdateCandidate(activity.Rising,generation,request,choices);
     }
     // Publish the provisional or confirmed interruption before asking
     // Windows about focus. The lookup cannot authorize a delayed packet.
     var window=owner.SampleWindow(generation);
     if(!owner.SameCapture(generation)){RetireIncoming(pcm,ref owned);return;}
     if(Age(arrival)>limitMs)throw CaptureLost();
     bool added,expired,alert=false;
     lock(frames){
       missingAudio=false;
       if(complete)throw new ObjectDisposedException("CaptureQueue");
       int samples=pcm.Length/2;
       // A descheduled producer can return with many completed waveIn buffers.
       // A single dequeue may free less than the incoming packet size.
       // All packets share one deadline until the queue fully recovers.
       while(!Fits(samples)&&samples<=limitSamples&&!owner.stopped&&!complete&&
             generation==Volatile.Read(ref owner.captureGeneration)){
         if(!fullWindow.IsRunning){fullWindow.Start();CapacityWindows++;}
         int remaining=RemainingWait(fullWindow.ElapsedMilliseconds);
         if(remaining==0)break;
         Interlocked.Increment(ref CapacityWaits);
         if(!Monitor.Wait(frames,remaining))break;
         CheckWorker();
       }
       if(complete)throw new ObjectDisposedException("CaptureQueue");
       if(owner.stopped||generation!=Volatile.Read(ref owner.captureGeneration)){
         RetireIncoming(pcm,ref owned);return;
       }
       // Lock contention and capacity waits also age the packet. Fail
       // outside the queue lock so failure handlers can drain the worker.
       int now=ticks();
       expired=unchecked((uint)(now-arrival))>limitMs;
       added=!expired&&Fits(samples);
       if(added){
         frames.Enqueue(new Packet{generation=generation,pcm=pcm,owned=owned,arrival=arrival,choices=choices,request=request,edits=edits,mark=mark,rms=rms,peak=peak,window=window,discontinuous=discontinuous});
         owned=false;
         if(frames.Count==1)Monitor.Pulse(frames);
         queuedSamples+=samples;
         owner.PeakFrames=Math.Max(owner.PeakFrames,frames.Count);
         owner.PeakQueueMs=Math.Max(owner.PeakQueueMs,queuedSamples/16);
         if(queuedSamples>=DelayLimitMs*16||Late(frames.Peek().arrival,now)||DecoderLate(now))alert=owner.MarkBacklog();
       }
     }
     if(expired)throw CaptureLost();
     if(!added){
       var error=new InvalidOperationException("识别积压，已停止，重新打开麦克风后请重说");
       owner.Fail(error);
       throw error;
     }
     if(alert&&owner.CaptureSignal!=null)owner.CaptureSignal(true);
   }
   public void Dispose(){
     lock(frames){complete=true;Monitor.PulseAll(frames);}
     try{worker.GetAwaiter().GetResult();}
     finally{
       owner.captureRetired-=RetirePending;
       lock(frames)DiscardQueued();
       lock(spares){Array.Clear(spares,0,spares.Length);spareCount=0;}
     }
   }
 }
 bool draining,atBoundary;
 int drainQuiet;
 Task review=Task.FromResult(0);
 readonly object reviewLock=new object();
 // Run on the consumer in FIFO order. A gap cannot contribute to the
 // debounce or quiet tail, nor make an interrupted phrase timely again.
 void BreakActivity(int generation){
   lock(reviewLock){
     if(!SameCapture(generation)||resetRequested!=InputReset.None)return;
     if(!atBoundary&&(activity.Rising||activity.Talking))segmentStartedLate=true;
     activity.Reset();silentSamples=0;
     stopTail.Reset();shortStop.Reset();navigationTail.Reset();
   }
 }
 void Fail(Exception error){
   lock(reviewLock){
     if(stopped)return;
     Stop();Interrupt(true);
   }
   if(Failed!=null)Failed(error);
 }
 public void Interrupt(bool discardTail=false){
   TryInterrupt(null,discardTail);
 }
 internal bool TryInterrupt(int? expected,bool discardTail){
   return RetireCapture(expected,discardTail?InputReset.DiscardTail:InputReset.Rebuild);
 }
 internal bool CloseUncertain(int expected){
   bool retained;
   return CloseUncertain(expected,out retained);
 }
 internal bool CloseUncertain(int expected,out bool retained){
   lock(reviewLock){
     retained=false;
     if(expected!=revision||queuedFinal==QueuedFinal.Closed||stopped)return false;
     if(queuedFinal==QueuedFinal.Pending&&!CatchingUp&&resetRequested==InputReset.None){
       queuedFinal=QueuedFinal.Closed;
       retained=true;
       return true;
     }
     return RetireCapture(expected,InputReset.Completed);
   }
 }
 // For direct (non-queued) feeds retain the stricter reset rule. Only
 // one buffer of all-zero samples can intervene before the UI callback.
 void MarkUncertainEndpoint(int stamp,bool queued=false){
   lock(reviewLock){
     if(stamp!=revision||stopped||CatchingUp||resetRequested!=InputReset.None)return;
     if(queued){
       if(queuedFinal==QueuedFinal.None)queuedFinal=QueuedFinal.Pending;
     }else endpointZeros=800;
   }
 }
 bool RetireCapture(int? expected,InputReset requested){
   lock(reviewLock){
     if(expected.HasValue&&expected.Value!=revision)return false;
     if(requested==InputReset.Completed&&(endpointZeros<0||CatchingUp||stopped))requested=InputReset.Rebuild;
     endpointZeros=-1;
     Interlocked.Increment(ref captureGeneration);
     Interlocked.Increment(ref revision);
     DropPendingReview();
     queuedFinal=QueuedFinal.None;
     segmentRequest=segmentInput=segmentMark=segmentEpoch=null;segmentStartedLate=false;
     if(requested>resetRequested)resetRequested=requested;
     var retire=captureRetired;
     if(retire!=null)retire();
     return true;
   }
 }
 bool LearnBackground(){
   return !activity.Talking&&!activity.Rising&&previous.Length==0&&!CatchingUp;
 }
 void ResetInput(InputReset reset){
   ForgetCorrection();
   speechFilter.Reset();
   ForgetPartial();
   previous="";partialSource=partialCommand=null;ClearUtterance();silentSamples=0;stopTail.Reset();shortStop.Reset();navigationTail.Reset();
   ForgetAudio();
   draining=reset==InputReset.DiscardTail||draining||activity.Talking&&!atBoundary;drainQuiet=0;activity.Reset();atBoundary=false;
   if(workerDecoder!=null){
     if(reset!=InputReset.Completed){workerDecoder.Reset();stopEndpointReady=false;}
     return;
   }
   ResetRecognizer();
 }
 void ResetRecognizer(){
   correctionEligible=false;
   // A retired or uninitialized decoder cannot be rebuilt. Never pass
   // an absent model to native code or retain a freed handle on failure.
   if(model==IntPtr.Zero||rec==IntPtr.Zero)throw new InvalidOperationException("语音识别器未就绪，无法重置");
   var old=rec;rec=IntPtr.Zero;
   vosk_recognizer_free(old);
   rec=vosk_recognizer_new(model,16000);
   if(rec==IntPtr.Zero)throw new Exception("语音识别重置失败");
   if(portable)vosk_recognizer_set_words(rec,1);
 }
 bool NewSegment(ref int stamp,int? request=null,int? edits=null,int? epoch=null,bool delayed=false,int? mark=null){
   lock(reviewLock){
     if(Revision!=stamp||resetRequested!=InputReset.None)return false;
     if(atBoundary){
       DropPendingReview();
       stamp=Interlocked.Increment(ref revision);atBoundary=false;segmentRequest=segmentInput=segmentMark=segmentEpoch=null;endpointZeros=-1;
       segmentStartedLate=false;
       queuedFinal=QueuedFinal.None;
     }
     // Several bursts may belong to the same sentence. A keyboard submit
     // between them must never give the old sentence a new owner.
     if(!segmentRequest.HasValue)segmentRequest=request;
     if(!segmentInput.HasValue)segmentInput=edits??Dive.SpeechInputId;
     if(!segmentMark.HasValue)segmentMark=mark??Dive.SpeechMarkId;
     if(!segmentEpoch.HasValue)segmentEpoch=epoch??BacklogEpoch;
     segmentStartedLate|=delayed||CatchingUp;
     return true;
   }
 }
 void Publish(string text,bool final,int stamp){
   if(stopped||stamp!=Revision)return;
   if(Transcript!=null)Transcript(text,final,stamp);
   else if(Result!=null)Result(text,final);
 }
 void PublishReviewed(string answer,int stamp,int epoch,bool delayed){
   if(stopped||stamp!=Revision)return;
   // The queue may have filled AND drained since the final was decoded.
   // Control words can still cancel, but never dispatch a stale command.
   if((delayed||epoch!=BacklogEpoch||CatchingUp)&&(Immediate==null||!Immediate(answer))){
     if(DelayedReview!=null)DelayedReview(stamp);
     return;
   }
   Publish(answer,true,stamp);
 }
 void FinishSegment(string first,int stamp,bool withAudio=false){
     if(stopped||stamp!=Revision)return;
     int epoch=BacklogEpoch;
     bool delayed=SegmentDelayed(stamp);
     if(Transcript==null){Publish(Refine(utterance.GetBuffer(),first,(int)utterance.Length),true,stamp);return;}
     if(Immediate!=null&&Immediate(first)){Publish(first,true,stamp);return;}
     if(portable&&ReviewReady==null){PublishReviewed(first,stamp,epoch,delayed);return;}
     lock(reviewLock){
       if(stopped||stamp!=Revision)return;
       DropPendingReview();
       // Transfer only after the immediate-control and revision checks.
       // Feed can now clear or refill its next sentence independently.
       pendingReview=new ReviewWork{sentence=withAudio?TakeSentence():null,first=first,stamp=stamp,epoch=epoch,delayed=delayed};
       if(!workerActive){
         workerActive=true;
         review=Task.Run((Action)ReviewLoop);
       }
     }
 }
 sealed class ReviewWork {
   internal System.IO.MemoryStream sentence;
   internal string first;
   internal int stamp,epoch;
   internal bool delayed;
 }
 ReviewWork pendingReview;
 // Only the owner of a detached work item can release it. Once the
 // synchronous write finishes the reply no longer needs any PCM.
 void ReleaseReviewAudio(ReviewWork work){
   if(work==null||work.sentence==null)return;
   var sentence=work.sentence;
   work.sentence=null;
   ReturnSentence(sentence);
 }
 void DropPendingReview(){
   ReleaseReviewAudio(pendingReview);
   pendingReview=null;
 }
 bool workerActive;
 void ReviewLoop(){
   for(;;){
     ReviewWork next;
     lock(reviewLock){
       if(stopped||pendingReview==null){DropPendingReview();workerActive=false;return;}
       next=pendingReview;pendingReview=null;
     }
     try{
       if(stopped||next.stamp!=Revision)continue;
       var audio=next.sentence;
       var answer=Refine(audio==null?null:audio.GetBuffer(),next.first,audio==null?0:(int)audio.Length,next);
       ReleaseReviewAudio(next);
       if(stopped||next.stamp!=Revision)continue;
       if(ReviewReady!=null)ReviewReady();
       PublishReviewed(answer,next.stamp,next.epoch,next.delayed);
     }
     catch(Exception e){
       ReleaseReviewAudio(next);
       try{Fail(e);}
       finally{lock(reviewLock){workerActive=false;DropPendingReview();}}
       return;
     }finally{ReleaseReviewAudio(next);}
   }
 }
 public Task ReviewsDone(){lock(reviewLock)return review;}
}
