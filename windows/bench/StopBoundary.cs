using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

// Feed synthetic PCM through the actual portable decoder and control gate.
// Never dispatch the surviving text, open an audio device or show a window.
partial class Dive {
 public static int CheckStopBoundary(string dir,int[] cases,int packetMs){
   var stop=File.ReadAllBytes(Path.Combine(dir,"0.pcm"));
   var next=File.ReadAllBytes(Path.Combine(dir,"1.pcm"));
   var clock=Stopwatch.StartNew();
   int passed=0;
   using(var engine=new Offline()){
     engine.Load();
     foreach(int id in cases){
       if(id<1||id>7)throw new ArgumentException("Boundary case must be 1..7");
       int gap=new[]{150,900,1600,150,900,1600,450}[id-1],noise=id<=3||id==7?480:0;
       var random=new Random(1729);
       int tail=(stop.Length+31)/32,start=tail+gap;
       int now=-1200,seen=-1,finalAt=-1,previous=-1,stopStamp=-1,actions=0;
       int conflicts=0,conflictAt=-1;
       var gate=new VoiceGate();
       var finals=new List<string>();
       var partials=new List<string>();
       engine.Transcript=(text,final,stamp)=>{
         if(stamp!=previous){gate=new VoiceGate();previous=stamp;}
         bool blocked=gate.Consume(text,final);
         if(blocked&&seen<0)seen=now;
         if(!final){partials.Add(text);return;}
         finals.Add(text);
         if(blocked){
           if(finalAt<0){finalAt=now;stopStamp=stamp;}
         }else actions++;
       };
       engine.Uncertain=(text,stamp)=>finals.Add("HOLD:"+text);
       engine.RejectedStop=stamp=>{
         conflicts++;
         if(previous==stamp&&gate.PendingControl&&seen>=0&&seen<start&&
            partials.Count>0&&partials[partials.Count-1]=="停止")conflictAt=now;
       };
       for(int t=-1200;t<start+next.Length/32+2400;t+=packetMs){
         byte[] packet=new byte[packetMs*32];
         for(int i=0;i<packet.Length;i+=2){
           int at=t*32+i,second=at-start*32;
           int value=at>=0&&at<stop.Length?BitConverter.ToInt16(stop,at):
             second>=0&&second<next.Length?BitConverter.ToInt16(next,second):0;
           value=Math.Max(-32768,Math.Min(32767,value+random.Next(-noise,noise+1)));
           packet[i]=(byte)value;packet[i+1]=(byte)(value>>8);
         }
         now=t+packetMs;
         engine.Feed(packet);
       }
       if(!engine.ReviewsDone().Wait(5000))throw new TimeoutException("review");
       // The close join must not launch a residual command. With a clear gap,
       // require one standalone stop followed by one fresh navigation result.
       bool joined=gap<600&&actions==0&&seen>=0&&seen<start&&(
         conflicts==0&&finalAt>=seen&&finals.Count==1&&ExactStop(finals[0])||
         conflicts==1&&conflictAt>=start&&finalAt<0&&finals.Count==0);
       bool separate=gap>=600&&conflicts==0&&seen>=0&&finalAt>=seen&&
         finalAt<=start&&actions==1&&finals.Count==2&&finals[0]=="停止"&&
         finals[1]=="打开设置"&&previous!=stopStamp;
       bool ok=joined||separate;
       Console.WriteLine("case={0} noise={1} gapMs={2} packetMs={3} stopPcmMs={4} finalTailPcmMs={5} actions={6} finals={7} partials={8} conflicts={9} conflictPcmMs={10} ok={11}",
         id,noise,gap,packetMs,seen,finalAt<0?-1:finalAt-tail,actions,String.Join("|",finals),String.Join("|",partials),
         conflicts,conflictAt,ok);
       if(ok)passed++;
     }
   }
   Console.WriteLine("boundary={0}/{1} elapsedMs={2}",passed,cases.Length,clock.ElapsedMilliseconds);
   return passed==cases.Length?0:1;
 }
}
