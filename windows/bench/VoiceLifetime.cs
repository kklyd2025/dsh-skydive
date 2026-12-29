using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

// Only linked into the isolated offline bench. No hardware capture, playback,
// application entry point, or calls into the WPF dispatcher.
sealed partial class Offline {
 internal Action<string> LifetimePhase;
 // Diagnostic builds only. The main process measures the full handshake,
 // including time spent before the child reaches the model loader.
 readonly Stopwatch stageClock=new Stopwatch();
 long lastWall,lastCpu;
 internal string LoadTrace="";
 internal void LoadStage(string name){
   long wall=stageClock.ElapsedMilliseconds;
   long cpu;
   using(var p=Process.GetCurrentProcess())cpu=(long)p.TotalProcessorTime.TotalMilliseconds;
   if(name=="start")stageClock.Start();
   else LoadTrace+=" "+name+"Ms="+(wall-lastWall)+" "+name+"CpuMs="+(cpu-lastCpu);
   lastWall=wall;lastCpu=cpu;
 }
 // Keep references, not duplicate handles. Verify the actual parent-side
 // process and pipe resources are closed before any finalizer can help.
 internal Func<int> CheckDecoderResources(){
   var p=workerDecoder.Child;
   var process=p.SafeHandle;
   var input=p.StandardInput.BaseStream;
   var output=p.StandardOutput.BaseStream;
   var errors=p.StandardError.BaseStream;
   if(process.IsClosed||!input.CanWrite||!output.CanRead||!errors.CanRead)
     throw new Exception("missing decoder resource");
   return ()=>(process.IsClosed?1:0)+(input.CanWrite?0:1)+(output.CanRead?0:1)+(errors.CanRead?0:1);
 }
 internal bool LifetimeReleased(){
   return stopped&&pass==null&&rec==IntPtr.Zero&&controls==IntPtr.Zero&&model==IntPtr.Zero&&workerDecoder==null&&
     recent.All(x=>x==0)&&ReviewsDone().IsCompleted;
 }
}
partial class Dive {
 public static int CheckVoiceLifetimePcm(string dir,int rounds,Func<Process,string> resources){
   if(!SpeechAssets.Portable||rounds<1||rounds>32)throw new ArgumentException("isolated lifetime rounds");
   var pcm=File.ReadAllBytes(Path.Combine(dir,"0.pcm"));
   var clock=Stopwatch.StartNew();
   int started=0,closed=0,exact=0;
   bool worker=Environment.GetEnvironmentVariable("SKYDIVE_TEST_WORKER")=="1";
   Func<string> stats=()=>"";
   string startup="";
   Func<int> closedResources=null;
   Action<int,string> sample=(cycle,phase)=>{
     string released="";
     if(worker&&phase=="disposed"){
       int count=closedResources();
       released=" closedResources="+count;
       if(count!=4)throw new Exception("Decoder resources still open at cycle "+cycle);
       closedResources=null;
     }
     using(var p=Process.GetCurrentProcess()){
       Console.WriteLine("cycle={0} phase={1} elapsedMs={2} cpuMs={3} privateMiB={4} handles={5} threads={6}{7}",
         cycle,phase,clock.ElapsedMilliseconds,(long)p.TotalProcessorTime.TotalMilliseconds,
         p.PrivateMemorySize64/1048576,p.HandleCount,p.Threads.Count,resources(p)+stats()+released+(phase=="loaded"?startup:""));
     }
   };
   for(int i=1;i<=rounds;i++){
     var engine=new Offline();
     if(worker)stats=(Func<string>)Delegate.CreateDelegate(typeof(Func<string>),engine,typeof(Offline).GetMethod("WorkerMeasurements"));
     engine.LifetimePhase=phase=>sample(i,phase);
     int count=0;
     string last=null;
     engine.Transcript=(word,final,stamp)=>{if(final){last=word;count++;}};
     engine.RejectedStop=stamp=>{last="CONFLICT";count++;};
     engine.Uncertain=(word,stamp)=>{last="HOLD:"+word;count++;};
     sample(i,"before");
     RunVoiceSession(engine,()=>{
       if(worker)engine.LoadForCapture();else engine.Load();
       if(worker){closedResources=engine.CheckDecoderResources();startup=engine.LoadTrace;}
       started++;
       sample(i,"loaded");
       for(int pos=-38400;pos<pcm.Length+64000;pos+=1600){
         var packet=new byte[1600];
         if(pos>=0&&pos<pcm.Length)Buffer.BlockCopy(pcm,pos,packet,0,Math.Min(1600,pcm.Length-pos));
         engine.Feed(packet);
       }
       if(!engine.ReviewsDone().Wait(10000))throw new TimeoutException("offline review");
       sample(i,"decoded");
       engine.Stop();
     },()=>{engine.Dispose();closed++;}).GetAwaiter().GetResult();
     sample(i,"disposed");
     if(!engine.LifetimeReleased()||voiceSlot.CurrentCount!=1||started!=i||closed!=i||worker&&engine.DecoderExitCode!=0)
       throw new Exception("incomplete disposal at "+i);
     if(count==1&&last=="停止")exact++;
     Console.WriteLine("cycle={0} released=True finals={1} actual={2}",i,count,last);
   }
   Console.WriteLine("lifetime={0}/{1} exact={2}/{1}",closed,rounds,exact);
   return exact==rounds?0:1;
 }
}
