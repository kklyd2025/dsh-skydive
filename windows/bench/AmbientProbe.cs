using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

// Only compiled in the disposable comparison build. Keep the input to
// onset detection and the independent short-command review unmodified.
sealed partial class Offline {
 bool reduceIdle;
 bool renewAfterFinal;
 int rebuilds;
 long rebuildMs;
 void ProbeReset(){
   if(!renewAfterFinal)return;
   var timer=Stopwatch.StartNew();
   vosk_recognizer_free(rec);
   rec=vosk_recognizer_new(model,16000);
   if(rec==IntPtr.Zero)throw new Exception("decoder allocation");
   vosk_recognizer_set_words(rec,1);
   rebuilds++;rebuildMs+=timer.ElapsedMilliseconds;
 }
 int steady,changed;
 double level;
 byte[] ProbeInput(byte[] data,double rms,int peak){
   if(!reduceIdle)return data;
   if(peak>=650||rms<205||rms>=340||steady>0&&Math.Abs(rms-level)>level*.12){
     steady=0;return data;
   }
   steady=Math.Min(4800,steady+data.Length/2);
   level=steady==data.Length/2?rms:level*.8+rms*.2;
   if(steady<4800)return data;
   var copy=new byte[data.Length];
   for(int i=0;i<data.Length;i+=2){
     int value=BitConverter.ToInt16(data,i)/2;
     copy[i]=(byte)value;copy[i+1]=(byte)(value>>8);
   }
   changed+=copy.Length/2;
   return copy;
 }
 sealed class NoiseSample {
   public int number;
   public string label,set;
   public List<byte[]> packets=new List<byte[]>();
 }
 public static int CompareAmbient(string dir,int[] selected,Action<Random,string,int,int,int> seek){
   var samples=new List<NoiseSample>();
   Action<string,int[],string[]> collect=(path,numbers,labels)=>{
     var random=new Random(1729);
     int next=0;
     foreach(int number in numbers){
       int source=number-1,index=source%labels.Length;
       if(source/labels.Length%4!=3)throw new Exception("Expected highest noise setting");
       seek(random,path,next,source,labels.Length);next=source+1;
       var sample=new NoiseSample{number=number,label=labels[index],set=Path.GetFileName(path)};
       var pcm=File.ReadAllBytes(Path.Combine(path,index+".pcm"));
       for(int start=-38400;start<pcm.Length+64000;start+=1600){
         var packet=new byte[1600];
         for(int i=0;i<packet.Length;i+=2){
           int at=start+i;
           int original=at<0||at>=pcm.Length?0:BitConverter.ToInt16(pcm,at);
           int value=Math.Max(-32768,Math.Min(32767,original+random.Next(-480,481)));
           packet[i]=(byte)value;packet[i+1]=(byte)(value>>8);
         }
         sample.packets.Add(packet);
       }
       samples.Add(sample);
     }
   };
   collect(dir,selected,new[]{"停止","打开设置","关闭麦克风"});
   string root=Path.GetDirectoryName(dir);
   foreach(string set in new[]{"rc-mic","windows-rc"}){
     string path=Path.Combine(root,set);
     string[] labels=File.ReadAllLines(Path.Combine(path,"labels.txt"));
     string[] controls=set=="rc-mic"?new[]{"我的麦克风","不要关闭麦克风","请别关闭麦克风","不要给我关闭麦克风",
       "打开麦克风","输入关闭麦克风","点击关闭麦克风","搜索关闭麦克风","关闭麦克风设置"}:new[]{"点击停止"};
     var numbers=new List<int>();
     foreach(string phrase in controls){
       int index=Array.IndexOf(labels,phrase);
       if(index<0)throw new Exception("Missing control "+phrase);
       numbers.Add(labels.Length*3+index+1);
     }
     numbers.Sort();collect(path,numbers.ToArray(),labels);
   }
   bool reset=Environment.GetEnvironmentVariable("SKYDIVE_COMPARE_RESET")=="1";
   int[] hits=new int[2];int unexpected=0;
   for(int pass=0;pass<2;pass++){
     using(var engine=new Offline{reduceIdle=!reset&&pass==1,renewAfterFinal=reset&&pass==1}){
       engine.Load();
       var clock=Stopwatch.StartNew();
       for(int j=0;j<samples.Count;j++){
         var sample=samples[j];
         var finals=new List<string>();var partials=new List<string>();
         int now=-1200,first=-1,at=-1,altered=engine.changed;
         int before=engine.rebuilds;
         long spent=engine.rebuildMs;
         bool falseControl=false;
         engine.Transcript=(s,final,stamp)=>{
           if(final){finals.Add(s);at=now;}
           else partials.Add(s);
           if(s==sample.label&&first<0)first=now;
           if((s=="停止"||s=="取消"||s=="暂停"||final&&(s=="静音"||s=="关闭麦克风"))&&
              (j>=selected.Length||s!=sample.label))falseControl=true;
         };
         engine.Uncertain=(s,stamp)=>{finals.Add("HOLD:"+s);at=now;};
         engine.RejectedStop=stamp=>{finals.Add("CONFLICT");at=now;if(j>=selected.Length)falseControl=true;};
         foreach(var packet in sample.packets){now+=50;engine.Feed(packet);}
         if(!engine.ReviewsDone().Wait(10000))throw new TimeoutException("review");
         if(falseControl||finals.Count>1)unexpected++;
         if(j<selected.Length&&finals.Count==1&&finals[0]==sample.label)hits[pass]++;
         Console.WriteLine((reset?"reset":"idle")+"={0} set={1} sample={2} label={3} final={4} partials={5} firstPcmMs={6} finalPcmMs={7} reducedMs={8} unexpected={9} elapsedMs={10} rebuilds={11} rebuildMs={12}",
           pass,sample.set,sample.number,sample.label,String.Join("|",finals),String.Join("|",partials),
           first,at,(engine.changed-altered)/16,falseControl,clock.ElapsedMilliseconds,engine.rebuilds-before,engine.rebuildMs-spent);
       }
     }
   }
   Console.WriteLine("contrast={0} controls={1} original={2} "+(reset?"reset":"reduced")+"={3} unexpected={4}",
     selected.Length,samples.Count-selected.Length,hits[0],hits[1],unexpected);
   return unexpected==0?0:1;
 }
}
