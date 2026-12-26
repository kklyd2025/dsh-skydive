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
 int revision,resetRequested,captureGeneration;
 public Action EarlyVoice;
 public Action<int> DelayedReview;
 int backlogEpoch;
 public int BacklogEpoch {get{return Volatile.Read(ref backlogEpoch);}}
 public volatile bool CatchingUp;
 public int PeakFrames;
 internal void BeginBacklog(){
   if(CatchingUp)return;
   CatchingUp=true;
   Interlocked.Increment(ref backlogEpoch);
   if(EarlyVoice!=null)EarlyVoice();
 }
 // Capture never calls Vosk. At 16 kHz mono each packet spans 50 ms.
 public sealed class CaptureQueue : IDisposable {
   readonly Offline owner;
   readonly System.Collections.Concurrent.BlockingCollection<Tuple<int,byte[]>> frames=
     new System.Collections.Concurrent.BlockingCollection<Tuple<int,byte[]>>(64);
   readonly Task worker;
   double floor=90;
   int loud,quiet;
   bool voiced;
   public CaptureQueue(Offline engine,Action beforeDecode=null){
     owner=engine;
     worker=Task.Factory.StartNew(()=>{
       foreach(var item in frames.GetConsumingEnumerable()){
         if(engine.stopped)break;
         if(beforeDecode!=null)beforeDecode();
         engine.Feed(item.Item2,item.Item1);
         if(frames.Count<=3)engine.CatchingUp=false;
       }
     },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
   }
   public void CheckWorker(){if(worker.IsFaulted)worker.GetAwaiter().GetResult();}
   public void Accept(byte[] pcm){
     CheckWorker();
     int generation=Volatile.Read(ref owner.captureGeneration);
     double power=0;
     for(int j=0;j+1<pcm.Length;j+=2){double n=BitConverter.ToInt16(pcm,j);power+=n*n;}
     double rms=Math.Sqrt(power/Math.Max(1,pcm.Length/2));
     if(rms>Math.Max(340,floor*3.5)){
       quiet=0;
       if(++loud>=2&&!voiced){
         voiced=true;
         if(owner.EarlyVoice!=null)owner.EarlyVoice();
       }
     }else{
       loud=0;floor=floor*.95+rms*.05;
       if(++quiet>=6)voiced=false;
     }
     int depth=frames.Count+1;
     owner.PeakFrames=Math.Max(owner.PeakFrames,depth);
     if(depth>=16)owner.BeginBacklog();
     if(!frames.TryAdd(Tuple.Create(generation,pcm))){
       owner.Interrupt();owner.Stop();
       throw new InvalidOperationException("识别积压，已停止，重新打开麦克风后请重说");
     }
   }
   public void Dispose(){
     frames.CompleteAdding();
     try{worker.GetAwaiter().GetResult();}finally{frames.Dispose();}
   }
 }
 bool draining,atBoundary;
 int drainQuiet;
 Task review=Task.FromResult(0);
 readonly object reviewLock=new object();
 public void Interrupt(bool discardTail=false){
   lock(reviewLock){
     Interlocked.Increment(ref captureGeneration);
     Interlocked.Increment(ref revision);
     if(discardTail)Interlocked.Exchange(ref resetRequested,2);
     else Interlocked.CompareExchange(ref resetRequested,1,0);
   }
 }
 void ResetInput(bool discardTail){
   previous="";utterance.SetLength(0);above=0;quiet=0;
   draining=discardTail||draining||talking&&!atBoundary;drainQuiet=0;talking=false;atBoundary=false;
   vosk_recognizer_free(rec);
   rec=vosk_recognizer_new(model,16000);
   if(rec==IntPtr.Zero)throw new Exception("语音识别重置失败");
 }
 bool NewSegment(ref int stamp){
   lock(reviewLock){
     if(Revision!=stamp||resetRequested!=0)return false;
     if(atBoundary){stamp=Interlocked.Increment(ref revision);atBoundary=false;}
     return true;
   }
 }
 void Publish(string text,bool final,int stamp){
   if(stopped||stamp!=Revision)return;
   if(Transcript!=null)Transcript(text,final,stamp);
   else if(Result!=null)Result(text,final);
 }
 void FinishSegment(byte[] pcm,string first,int stamp){
   int epoch=BacklogEpoch;
   bool delayed=CatchingUp;
   if(Transcript==null){Publish(Refine(pcm,first),true,stamp);return;}
   if(Immediate!=null&&Immediate(first)){Publish(first,true,stamp);return;}
   // Keep only the newest queued segment while a slow local decode finishes.
   lock(reviewLock){
     if(stopped||stamp!=Revision)return;
     pendingReview=()=>{
       if(stopped||stamp!=Revision)return;
       var answer=Refine(pcm,first);
       if(ReviewReady!=null)ReviewReady();
       if(stopped||stamp!=Revision)return;
       // The queue may have filled AND drained while the second pass ran.
       // Control words can still cancel, but never dispatch a stale command.
       if((delayed||epoch!=BacklogEpoch||CatchingUp)&&(Immediate==null||!Immediate(answer))){
         if(DelayedReview!=null)DelayedReview(stamp);
         return;
       }
       Publish(answer,true,stamp);
     };
     if(!workerActive){
       workerActive=true;
       review=Task.Run((Action)ReviewLoop);
     }
   }
 }
 Action pendingReview;
 bool workerActive;
 void ReviewLoop(){
   for(;;){
     Action next;
     lock(reviewLock){
       next=pendingReview;pendingReview=null;
       if(stopped||next==null){workerActive=false;return;}
     }
     try{next();}
     catch(Exception e){
       stopped=true;
       if(Failed!=null)Failed(e);
       return;
     }
   }
 }
 public Task ReviewsDone(){lock(reviewLock)return review;}
}
