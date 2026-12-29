using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

// Linked only into an ephemeral worker test. No capture device or WPF.
sealed partial class Offline {
 const string faultKey="SKYDIVE_BENCH_FAULT";
 static bool FaultReply(BinaryReader input,BinaryWriter output){
   var mode=Environment.GetEnvironmentVariable(faultKey);
   if(String.IsNullOrEmpty(mode))return false;
   if(mode=="integrity"){output.Write(-2);output.Flush();return true;}
   if(mode=="startup"){Thread.Sleep(20000);return true;}
   output.Write(decoderProtocol);output.Write(0L);output.Flush();
   if(input.ReadByte()!=(byte)Operation.Packet)return true;
   byte[] pcm;
   int size=ReadAudio(input,new byte[deviceBytes],maxAudio,out pcm);
   Array.Clear(pcm,0,size);
   if(mode=="stall"||mode=="cancel")Thread.Sleep(20000);
   if(mode=="malformed"){
     output.Write((byte)1);output.Write(1);output.Write(1.0);output.Write(maxText+1);output.Flush();
   }
   return true;
 }
 public static int CheckWorkerFaults(string dir){
   if(!SpeechAssets.Portable)throw new Exception("Test assets only");
   foreach(string fault in new[]{"integrity","startup","exit","malformed","stall","cancel"}){
     Environment.SetEnvironmentVariable(faultKey,fault);
     var engine=new Offline();
     int callbacks=0,notified=0,initialRevision=engine.Revision;
     bool queued=fault=="stall"||fault=="exit"||fault=="malformed";
     bool retired=false;
     Exception reported=null;
     engine.Failed=e=>{reported=e;Interlocked.Increment(ref notified);};
     engine.Transcript=(word,final,stamp)=>Interlocked.Increment(ref callbacks);
     engine.Uncertain=(word,stamp)=>Interlocked.Increment(ref callbacks);
     engine.RejectedStop=stamp=>Interlocked.Increment(ref callbacks);
     var clock=Stopwatch.StartNew();
     Exception error=null;
     try{
       if(fault!="startup")engine.LoadForCapture();
       clock.Restart();
       var task=Task.Run(()=>{
         if(fault=="startup")engine.LoadForCapture();
         else if(queued){
           using(var queue=new CaptureQueue(engine)){
             queue.Accept(new byte[1600]);
             // No new packet or call to CheckWorker may be needed for this.
             retired=SpinWait.SpinUntil(()=>Volatile.Read(ref notified)>0,6500)&&
               engine.Stopped&&engine.Revision==initialRevision+1;
           }
         }
         else engine.Feed(new byte[1600]);
       });
       if(fault=="startup"||fault=="cancel"){
         if(!SpinWait.SpinUntil(()=>engine.workerDecoder!=null&&engine.workerDecoder.Child!=null,4000))
           throw new Exception("Missing test worker");
         Thread.Sleep(150);engine.Stop();
       }
       if(!SpinWait.SpinUntil(()=>task.IsCompleted,8000))throw new Exception("unbounded wait");
       task.GetAwaiter().GetResult();
     }catch(Exception ex){error=ex;}
     finally{engine.Dispose();}
     bool ok=fault=="integrity"?error is VoiceIntegrityException:
       fault=="stall"?error is TimeoutException&&clock.ElapsedMilliseconds>=3200:
       fault=="cancel"||fault=="startup"?engine.Stopped&&clock.ElapsedMilliseconds<2800&&
          (error is OperationCanceledException||error is IOException):
       error is IOException||error is InvalidDataException;
     if(queued&&(!retired||reported!=error||notified!=1)||!queued&&notified!=0)ok=false;
     string timing="";
     if(fault=="stall"&&ok){
       if(!Object.Equals(error.Data["operation"],"Packet")||!Object.Equals(error.Data["limitMs"],3200)||
          !Object.Equals(error.Data["deadlineSource"],"watchdog")||(uint)error.Data["expiredMs"]<3200||
          (uint)error.Data["requestMs"]<(uint)error.Data["expiredMs"])ok=false;
       timing=" operation="+error.Data["operation"]+" deadlineSource="+error.Data["deadlineSource"]+
         " expiredMs="+error.Data["expiredMs"]+" requestMs="+error.Data["requestMs"];
     }
     if(!ok||callbacks!=0||!engine.DecoderExitCode.HasValue||engine.DecoderExitCode==0)
       throw new Exception("Fault failed "+fault+" ms="+clock.ElapsedMilliseconds+" exit="+engine.DecoderExitCode,error);
     Console.WriteLine("PASS fault={0} elapsedMs={1} callbacks={2} childExit={3} notifications={4}{5}",fault,clock.ElapsedMilliseconds,callbacks,engine.DecoderExitCode,notified,timing);
   }
   Environment.SetEnvironmentVariable(faultKey,null);
   var next=new Offline();
   using(next){
     next.LoadForCapture();
     next.Feed(new byte[1600]);next.Interrupt();
     next.Feed(new byte[1600]);
     next.recentSize=next.recentPos=0;
     next.RememberAudio(File.ReadAllBytes(Path.Combine(dir,"0.pcm")));
     var unarmed=next.ReviewShortAudio(false,true);
     if(!String.IsNullOrEmpty(unarmed.Text)||unarmed.Words!=0||unarmed.Score!=0)
       throw new Exception("Correction review accepted without an aligned primary final");
     var review=next.ReviewShortAudio();
     if(review.Text!="停止"||review.Words!=1||review.Score<.95)throw new Exception("short stop after reset "+review.Text);
     next.recentSize=next.recentPos=0;
     next.RememberAudio(File.ReadAllBytes(Path.Combine(dir,"2.pcm")));
     review=next.ReviewShortAudio(true);
     if(review.Text!="关闭麦克风"||review.Words!=2||review.Score<.95)throw new Exception("mute after reset "+review.Text);
     Console.WriteLine("PASS fresh decoder, reset, unarmed correction rejected and two acoustic reviews");
   }
   if(next.DecoderExitCode!=0)throw new Exception("normal exit after fault");
   Console.WriteLine("PASS decoder faults and recovery");
   return 0;
 }
}
