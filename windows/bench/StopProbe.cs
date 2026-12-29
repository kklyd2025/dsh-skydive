using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

// Compare acoustic review with the observed timing of ambiguous partials.
// This never maps a transcript to a stop or runs the UI/command dispatcher.
sealed partial class Offline {
 public static int ProbeStops(string basic,int[] cases,Action<Random,string,int,int,int> seek){
   int hits=0,falseStops=0,comparisons=0;
   var elapsed=Stopwatch.StartNew();
   using(var engine=new Offline()){
     engine.Load();
     Func<string,int,int,string,bool> probe=(dir,count,number,label)=>{
       var random=new Random(1729);
       int source=number-1;
       seek(random,dir,0,source,count);
       var pcm=File.ReadAllBytes(Path.Combine(dir,(source%count)+".pcm"));
       int noise=new[]{0,140,300,480}[source/count%4];
       // The two recorded stop partials first arrived near 1050 ms.
       // Compare once after 600 ms of subsequent steady background.
       int end=Math.Max(1650,((pcm.Length+1599)/1600)*50+600);
       engine.recentPos=engine.recentSize=0;
       string partial="",main="";
       int firstAt=-1;
       for(int time=-1200;time<end;time+=50){
         var buf=new byte[1600];
         for(int i=0;i<buf.Length;i+=2){
           int at=time*32+i;
           int value=at<0||at>=pcm.Length?0:BitConverter.ToInt16(pcm,at);
           value=Math.Max(-32768,Math.Min(32767,value+random.Next(-noise,noise+1)));
           buf[i]=(byte)value;buf[i+1]=(byte)(value>>8);
         }
         engine.RememberAudio(buf);
         var pin=GCHandle.Alloc(buf,GCHandleType.Pinned);
         try{
           int state=vosk_recognizer_accept_waveform(engine.rec,pin.AddrOfPinnedObject(),buf.Length);
           if(state<0)throw new Exception("probe decode failed");
           if(state==1)main+=engine.Decode(vosk_recognizer_result(engine.rec),true);
           else {
             string word=engine.Decode(vosk_recognizer_partial_result(engine.rec),false);
             if(word.Length>0&&word!=partial){partial=word;firstAt=time+50;}
           }
         }finally{pin.Free();}
       }
       var review=Stopwatch.StartNew();
       var check=engine.ReviewShortAudio();
       string result=check.Control("-");
       int words=check.Words;
       double score=check.Score;
       main+=engine.Decode(vosk_recognizer_final_result(engine.rec),true);
       Console.WriteLine("sample={0} sourceRound={1} noise={2} cutPcmMs={3} review={4} words={5} confidence={6:F3} reviewMs={7} partial={8} atMs={9} main={10} mainScore={11:F3}",
         label,number,noise,end,result,words,score,review.ElapsedMilliseconds,partial,firstAt,main,engine.confidence);
       return result=="停止"&&words==1&&score>=.99&&main=="停止";
     };
     foreach(int number in cases)if(probe(basic,3,number,"停止"))hits++;
     foreach(var name in new[]{"windows-rc","rc-negative"}){
       var dir=Path.Combine(Path.GetDirectoryName(basic),name);
       var labels=File.ReadAllLines(Path.Combine(dir,"labels.txt"));
       for(int i=0;i<labels.Length;i++){
         if(probe(dir,labels.Length,3*labels.Length+i+1,labels[i]))falseStops++;
         comparisons++;
       }
     }
   }
   Console.WriteLine("probe={0}/{1} falseStops={2} controls={3} elapsedMs={4}",hits,cases.Length,falseStops,comparisons,elapsed.ElapsedMilliseconds);
   return hits==cases.Length&&falseStops==0?0:1;
 }
}
