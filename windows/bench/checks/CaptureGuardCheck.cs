using System;
using System.Linq;
using System.Threading;

partial class Dive {
 public static void CheckCaptureGuard(){
   foreach(int start in new[]{0,Int32.MaxValue-80}){
     foreach(int delta in new[]{0,179,180,349,350,351}){
       int now=unchecked(start+delta);
       if(MicClickAllowed(false,start,now)!=(delta>=350)||!MicClickAllowed(true,start,now)||
          !MicClickAllowed(false,null,now))throw new Exception("mic layout change "+delta);
     }
   }
   Console.WriteLine("PASS 12 mic layout boundaries, live mute and stable clicks available, no microphone");
   Offline.CheckGapOnsets();
   Console.WriteLine("PASS synthetic capture gaps, contiguous late burst, independent speech pulses and retirement during backlog notice");
 }
}

sealed partial class Offline {
 // The consumer takes the drain path. Simulate its activity detector in
 // Volume so we can check both sides of the FIFO without a recognizer.
 internal static void CheckGapOnsets(){
   const int start=int.MaxValue-80;
   var loud=new byte[1600];
   for(int j=1;j<loud.Length;j+=2)loud[j]=8;
   foreach(string mode in new[]{"poll","resume","burst","pulse"}){
     int now=start,packets=0,alerts=0,onsets=0,decoded=0;
     using(var engine=PreviewOnlyEngine())
     using(var queue=new CaptureQueue(engine,engine.SkipLiveDecoder,()=>Volatile.Read(ref now))){
       SpeechPulse old=null,latest=null;
       engine.CaptureSignal=late=>{
         if(late){alerts++;return;}
         latest=engine.SignalPulse;onsets++;
       };
       engine.Volume=level=>{if(engine.activity.Update(2048,800))decoded++;};
       Action<int> send=arrival=>{
         queue.AcceptPacket(loud,arrival);packets++;
         if(!SpinWait.SpinUntil(()=>queue.ProcessedFrames==packets,3000))throw new Exception("capture guard timeout "+mode);
         if(decoded!=onsets||engine.Stopped||engine.CatchingUp)throw new Exception("capture disagreement "+mode);
       };
       send(now);
       if(mode=="pulse"){
         now=unchecked(start+50);send(now);old=latest;
         if(onsets!=1||old==null)throw new Exception("missing initial pulse");
       }
       int before=onsets,previous=now;
       now=unchecked(previous+(mode=="resume"?3200:900));
       if(mode=="poll"||mode=="pulse")queue.CheckDevice();
       send(mode=="burst"?unchecked(previous+50):now);
       if(alerts!=1||onsets!=before+(mode=="burst"?1:0))throw new Exception("joined unrelated capture "+mode);
       if(mode=="burst")continue;
       if(!engine.SegmentDelayed(engine.Revision))throw new Exception("old phrase became current "+mode);
       now=unchecked(now+50);send(now);
       if(onsets!=before+1||latest==null)throw new Exception("fresh onset lost "+mode);
       if(old!=null){
         now=unchecked(previous+3200);
         if(old.Recent()||!latest.Recent())throw new Exception("gap renewed stale pulse");
       }
     }
   }
   foreach(bool stop in new[]{false,true}){
     int now=start,alerts=0,onsets=0;
     using(var engine=PreviewOnlyEngine())
     using(var queue=new CaptureQueue(engine,engine.SkipLiveDecoder,()=>now)){
       engine.CaptureSignal=late=>{
         if(!late){onsets++;return;}
         alerts++;
         if(stop)engine.Stop();else engine.Interrupt(true);
       };
       var owned=queue.Rent(1600);Array.Copy(loud,owned,loud.Length);
       queue.AcceptOwned(owned,now);
       if(!SpinWait.SpinUntil(()=>queue.ProcessedFrames==1,3000))throw new Exception("capture retirement timeout");
       now=unchecked(start+800);
       owned=queue.Rent(1600);Array.Copy(loud,owned,loud.Length);
       queue.AcceptOwned(owned,unchecked(start+50));
       if(alerts!=1||onsets!=0||engine.Stopped!=stop||queue.ProcessedFrames!=2||owned.Any(x=>x!=0))
         throw new Exception("retired backlog packet published or retained");
     }
   }
 }
}
