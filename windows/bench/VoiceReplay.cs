using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using System.Diagnostics;

// Load the packaged helper directly. Never call Run, which would open the microphone.
class VoiceReplay {
 [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
 struct IoCounters {public ulong reads,writes,other,readBytes,writeBytes,otherBytes;}
 [System.Runtime.InteropServices.DllImport("kernel32.dll")]
 static extern bool GetProcessIoCounters(IntPtr handle,out IoCounters counters);
 [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
 struct MemoryStatus {
   public uint length,load;
   public ulong physical,free,pageFile,freePageFile,virtualBytes,freeVirtual,extended;
 }
 [System.Runtime.InteropServices.DllImport("kernel32.dll")]
 static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
 static long FreeMiB(){
   var status=new MemoryStatus();
   status.length=(uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(MemoryStatus));
   return GlobalMemoryStatusEx(ref status)?(long)(status.free/1048576):-1;
 }
 // Windows counts pipe transfers as well as file I/O. Keep these separate
 // from actual on-disk log length. Do not force a GC or inspect other PIDs.
 static string Resources(Process process){
   IoCounters io;
   bool available=GetProcessIoCounters(process.Handle,out io);
   return " workingMiB="+process.WorkingSet64/1048576+" managedKiB="+GC.GetTotalMemory(false)/1024+
     " fullGC="+GC.CollectionCount(2)+(available?" readBytes="+io.readBytes+" writeBytes="+io.writeBytes:"");
 }
 static readonly int[] noiseLevels={0,140,300,480};
 static int Noise(int round,int labels){return noiseLevels[round/labels%noiseLevels.Length];}
 // One draw per signed sample, including the pre-roll, padded end and tail.
 // Skipping draws preserves fixture bytes, not prior recognizer state.
 static void SeekNoise(Random random,string dir,int from,int until,int labels){
   if(until==from)return;
   if(until<from)throw new ArgumentException("Cases must be strictly increasing");
   var sizes=new int[labels];
   for(int i=0;i<labels;i++){
     var bytes=checked((int)new FileInfo(Path.Combine(dir,i+".pcm")).Length);
     sizes[i]=checked(((bytes+1599)/1600+24+40)*800);
   }
   for(int i=from;i<until;i++){
     int noise=Noise(i,labels);
     for(int j=sizes[i%labels];j>0;j--)random.Next(-noise,noise+1);
   }
 }
 public static void CheckSeek(string dir){
   CheckSeekSet(dir,3,new[]{107,204,305,338,438,445,446,447,448,449,450,451,452,453,454,455,456,512,515,554,560,2001,2002,2004,2112,2120,4096});
   string root=Path.GetDirectoryName(dir);
   foreach(var name in new[]{"windows-rc","rc-negative"}){
     string fixtures=Path.Combine(root,name);
     int count=File.ReadAllLines(Path.Combine(fixtures,"labels.txt")).Length;
     CheckSeekSet(fixtures,count,name=="windows-rc"?new[]{12,24,36,46,48}:new[]{1,8,16,17,24,32});
   }
 }
 static void CheckSeekSet(string dir,int labels,int[] cases){
   var sequential=new Random(1729);
   var sought=new Random(1729);
   int compared=0,next=0;
   for(int i=0;i<cases[cases.Length-1];i++){
     int round=i+1;
     bool selected=Array.IndexOf(cases,round)>=0;
     if(selected)SeekNoise(sought,dir,next,i,labels);
     int bytes=checked((int)new FileInfo(Path.Combine(dir,(i%labels)+".pcm")).Length);
     int noise=new[]{0,140,300,480}[i/labels%4];
     // Original replay loop, deliberately independent of the skip formula.
     for(int frame=-24;frame*1600<bytes+64000;frame++)
       for(int k=0;k<1600;k+=2){
         int value=sequential.Next(-noise,noise+1);
         if(!selected)continue;
         if(value!=sought.Next(-Noise(i,labels),Noise(i,labels)+1))throw new Exception("noise mismatch at "+round);
         compared++;
       }
     if(selected)next=round;
   }
   Console.WriteLine("PASS replay noise seek set="+Path.GetFileName(dir)+" rounds="+String.Join(",",cases)+" samples="+compared);
 }
 static long CpuMs(){
   using(var p=Process.GetCurrentProcess())return (long)p.TotalProcessorTime.TotalMilliseconds;
 }
 [STAThread]
 static int Main(string[] args){
  try{
   if(Console.IsOutputRedirected)Console.OutputEncoding=new System.Text.UTF8Encoding(false);
   var asm=Assembly.Load(File.ReadAllBytes(args[0]));
   var type=asm.GetType("Offline");
   int rounds=int.Parse(args[2]);
   if(args.Length>4&&args[4]=="faults")
     return (int)type.GetMethod("CheckWorkerFaults").Invoke(null,new object[]{args[1]});
   if(args.Length>4&&args[4]=="lifetime")
     return (int)asm.GetType("Dive").GetMethod("CheckVoiceLifetimePcm").Invoke(null,
       new object[]{args[1],rounds,(Func<Process,string>)Resources});
   if(args.Length>4&&args[4]=="controls"){
     int[] selected=Array.ConvertAll(args[6].Split(','),int.Parse);
     return (int)asm.GetType("Dive").GetMethod("CheckControlDispatch").Invoke(null,
       new object[]{args[1],selected,(Action<Random,string,int,int,int>)SeekNoise});
   }
   if(args.Length>4&&(args[4]=="probe"||args[4]=="contrast")){
     int[] selected=Array.ConvertAll(args[6].Split(','),int.Parse);
     return (int)type.GetMethod(args[4]=="probe"?"ProbeStops":"CompareAmbient").Invoke(null,
       new object[]{args[1],selected,(Action<Random,string,int,int,int>)SeekNoise});
   }
   if(args.Length>4&&args[4]=="boundary"){
     int[] selected=Array.ConvertAll(args[6].Split(','),int.Parse);
     return (int)asm.GetType("Dive").GetMethod("CheckStopBoundary").Invoke(null,
       new object[]{args[1],selected,int.Parse(args[5])});
   }
   if(args.Length>4&&args[4]=="dispatch"){
     int[] selected=args.Length>6?Array.ConvertAll(args[6].Split(','),s=>int.Parse(s)-1):null;
     string fixture=args.Length>7?args[7]:"stop";
     Action<Random,int,int> seek=(rng,from,until)=>SeekNoise(rng,args[1],from,until,fixture=="stop"?1:3);
     return (int)asm.GetType("Dive").GetMethod("CheckStopDispatch").Invoke(null,
       new object[]{args[1],rounds,args.Length>5?int.Parse(args[5]):50,selected,seek,fixture});
   }
   var random=new Random(1729);
   bool queued=args.Length>4&&args[4]=="queue";
   bool paced=queued||args.Length>4&&args[4]=="paced";
   string[] expected=args.Length>3&&args[3]!="basic"?File.ReadAllLines(args[3]):new[]{"停止","打开设置","关闭麦克风"};
   int offsetRounds=args.Length>5?int.Parse(args[5])-1:0;
   if(offsetRounds<0||offsetRounds>=4096)throw new ArgumentOutOfRangeException("StartRound");
   if(rounds<1||rounds>2000||offsetRounds+rounds>4096)throw new ArgumentOutOfRangeException("Rounds");
   int[] cases=args.Length>6?Array.ConvertAll(args[6].Split(','),s=>int.Parse(s)-1):null;
   if(cases!=null&&(cases.Length!=rounds||cases[0]<0||cases[rounds-1]>=4096))throw new ArgumentException("Cases");
   SeekNoise(random,args[1],0,cases==null?offsetRounds:cases[0],expected.Length);
   int hits=0,duplicates=0;
   bool worker=Environment.GetEnvironmentVariable("SKYDIVE_TEST_WORKER")=="1";
   var o=(IDisposable)Activator.CreateInstance(type,true);
   long elapsed;
   var joining=new Stopwatch();
   using(o){
    var loading=Stopwatch.StartNew();
    type.GetMethod(worker?"LoadForCapture":"Load").Invoke(o,null);
    Func<string> stats=()=>"";
    if(worker)stats=(Func<string>)Delegate.CreateDelegate(typeof(Func<string>),o,type.GetMethod("WorkerMeasurements"));
    loading.Stop();
    var parser=type.GetProperty("ParserSetupMs");
    var parserMs=parser==null?null:parser.GetValue(o,null);
    var feed=(Action<byte[]>)Delegate.CreateDelegate(typeof(Action<byte[]>),o,type.GetMethod("Feed",new[]{typeof(byte[])}));
    Action<byte[],int> enqueue=null;
    var q=new ConcurrentQueue<string>();
    int frame=0,finalFrame=0;
    long first=-1,last=-1;
    var control=(Func<string,string>)Delegate.CreateDelegate(typeof(Func<string,string>),
      asm.GetType("Dive").GetMethod("SpokenControl",BindingFlags.Static|BindingFlags.NonPublic));
    // Parse the final only. Never submit, inspect a window or call the launcher.
    Func<string,string> browser=null;
    if(Path.GetFileName(args[1])=="rc-browser")
      browser=(Func<string,string>)Delegate.CreateDelegate(typeof(Func<string,string>),
        asm.GetType("Dive").GetMethod("BrowserTail",BindingFlags.Static|BindingFlags.NonPublic));
    string firstControl="-";
    var partials=new System.Collections.Generic.List<string>();
    long controlAt=-1;
    var clock=new Stopwatch();
    var reviews=(Func<Task>)Delegate.CreateDelegate(typeof(Func<Task>),o,type.GetMethod("ReviewsDone"));
    long early=-1,started=-1,submitted=0;
    int delayed=0;
    Exception failure=null;
    Func<long> processed=null;
    var gate=new object();
    var guard=type.GetField("Uncertain");
    var rejected=type.GetField("RejectedStop");
    int stopConflicts=0;
    long conflictAt=-1;
    var maskCounter=type.GetField("MaskedStops");
    var muteCounter=type.GetField("MaskedMute");
    var muteProbe=type.GetField("MuteProbe");
    var trace=type.GetField("ControlTrace");
    var timing=type.GetField("SearchTiming");
    bool webTiming=Path.GetFileName(args[1])=="rc-web-search"&&
      (Environment.GetEnvironmentVariable("SKYDIVE_BENCH_WEB_ENDPOINT")=="trial"||
       Environment.GetEnvironmentVariable("SKYDIVE_BENCH_WEB_ENDPOINT")=="natural");
    if(webTiming&&timing==null)throw new Exception("Missing search timing probe");
    var times=new System.Collections.Generic.List<long>();
    var timedPackets=type.GetField("TimedPackets");
    var prefixAge=type.GetField("PrefixAgeMs");
    var forcedStop=type.GetField("ForcedStopFinal");
    var repeats=type.GetProperty("VerifiedRepeats");
    if(guard!=null)guard.SetValue(o,new Action<string,int>((s,r)=>{last=clock.ElapsedMilliseconds;finalFrame=frame;q.Enqueue("HOLD:"+s);}));
    // Keep the strict transcript score. Record which safety callback fired
    // separately, without assuming the UI received or acted on it.
    if(rejected!=null)rejected.SetValue(o,new Action<int>(r=>{
      lock(gate){
        last=clock.ElapsedMilliseconds;finalFrame=frame;
        if(stopConflicts++==0)conflictAt=last;
        q.Enqueue("HOLD:");
      }
    }));
    type.GetField("Transcript").SetValue(o,new Action<string,bool,int>((s,f,r)=>{
     lock(gate){
      if(!f&&first<0&&s.Length>0)first=clock.ElapsedMilliseconds;
      if(!f&&partials.Count<32){
        partials.Add(s);
        if(webTiming)times.Add(clock.ElapsedMilliseconds-1200);
      }
      if(controlAt<0){
        var kind=control(s);
        if(kind.Length>0){controlAt=clock.ElapsedMilliseconds;firstControl=kind+(f?"Final":"Partial");}
      }
      if(f){last=clock.ElapsedMilliseconds;finalFrame=frame;q.Enqueue(s);}
     }
    }));
    var captureType=type.GetNestedType("CaptureQueue");
    var watch=Stopwatch.StartNew();
    long decodeAt=-1;
    Action decodeStart=()=>System.Threading.Interlocked.Exchange(ref decodeAt,watch.ElapsedMilliseconds);
    using(var capture=queued?(IDisposable)Activator.CreateInstance(captureType,new object[]{o,decodeStart}):null){
    if(queued){
      enqueue=(Action<byte[],int>)Delegate.CreateDelegate(typeof(Action<byte[],int>),capture,captureType.GetMethod("AcceptPacket"));
      processed=(Func<long>)Delegate.CreateDelegate(typeof(Func<long>),capture,captureType.GetProperty("ProcessedFrames").GetGetMethod());
      type.GetField("CaptureSignal").SetValue(o,new Action<bool>(backlog=>{
        if(early<0&&!backlog)early=clock.ElapsedMilliseconds;
      }));
      type.GetField("Started").SetValue(o,new Action<int>(stamp=>{if(started<0)started=clock.ElapsedMilliseconds;}));
      type.GetField("Immediate").SetValue(o,new Func<string,bool>(s=>control(s)!=""||s=="静音"||s=="关闭麦克风"));
      type.GetField("DelayedReview").SetValue(o,new Action<int>(stamp=>System.Threading.Interlocked.Increment(ref delayed)));
      type.GetField("Failed").SetValue(o,new Action<Exception>(e=>failure=e));
    }
    for(int i=0;i<rounds;i++){
     if(muteProbe!=null)muteProbe.SetValue(o,null);
     if(trace!=null)trace.SetValue(o,null);
     if(timing!=null)timing.SetValue(o,null);
     times.Clear();
     if(timedPackets!=null)timedPackets.SetValue(o,0);
     if(prefixAge!=null)prefixAge.SetValue(o,-1);
     if(forcedStop!=null)forcedStop.SetValue(o,null);
     int beforeReview=repeats==null?0:(int)repeats.GetValue(o,null);
     int source=cases==null?i+offsetRounds:cases[i],index=source%expected.Length;
     if(cases!=null&&i>0)SeekNoise(random,args[1],cases[i-1]+1,source,expected.Length);
     var data=File.ReadAllBytes(Path.Combine(args[1],index+".pcm"));
     // Insert a pause in the low-energy interval before the correction.
     // Separate RNG for the extra packets preserves the noise on all words.
     bool gapTest=Environment.GetEnvironmentVariable("SKYDIVE_BENCH_GAPS")=="1";
     int gapMs=0,split=1300*32;
     Random extra=null;
     if(webTiming&&((source>=12&&source<36)&&(index==4||index==9||index==10))){
       if(data.Length!=(index==4?165358:index==9?124386:123722))throw new Exception("Search fixture changed");
       // A pause within the spoken command. Preserve all the original PCM
       // and the same random stream for the rest of this and later cases.
       gapTest=true;gapMs=source<24?700:950;
       split=(index==4?2520:index==9?2430:2500)*32;
     }else if(gapTest){
       if(expected[index]!="打开设置不对改成打开帮助"||data.Length!=115384||rounds!=5)
         throw new Exception("Unexpected correction fixture");
       gapMs=new[]{0,200,450,650,750}[i];
     }
     if(gapTest){
       var expanded=new byte[data.Length+gapMs*32];
       Buffer.BlockCopy(data,0,expanded,0,split);
       Buffer.BlockCopy(data,split,expanded,split+gapMs*32,data.Length-split);
       data=expanded;extra=new Random(1729+source);
     }
     first=last=early=started=-1;
     partials.Clear();
     firstControl="-";controlAt=-1;
     stopConflicts=0;conflictAt=-1;
     int maxLate=0;
     long previousSend=0,sendGap=0,slept=0;
     long maxGap=0,maxOversleep=0,maxWorkGap=0,freeStart=queued?FreeMiB():-1;
     int gapFrame=-24,requestedAtGap=0;
     Func<string> pacing=()=>" maxGapMs="+maxGap+" gapFrame="+gapFrame+" requestedAtGapMs="+requestedAtGap+
       " maxOversleepMs="+maxOversleep+" maxWorkGapMs="+maxWorkGap+" freeStartMiB="+freeStart+" freeEndMiB="+FreeMiB();
     int requestedSleep=0;
     int gen2Before=GC.CollectionCount(2);
     long cpuBefore=queued?CpuMs():0;
     long drainingAt=-1,pendingAtTail=-1,drainMs=-1;
     long cpuAtTail=-1,drainCpuMs=-1;
     int gcAtTail=0;
     Action<string,Exception> abort=(phase,ex)=>{
       long at=System.Threading.Interlocked.Read(ref decodeAt);
       long now=watch.ElapsedMilliseconds;
       Console.WriteLine("aborted={0} expected={1} frame={2} elapsedMs={3} maxLateMs={4} lastDecodeStartAgoMs={5} outstanding={6} peakQueueMs={7} capacityWaits={8} reason={9} phase={10} pendingAtTail={11} sinceTailMs={12} capacityWindows={13} loadMs={14} parserMs={15} firstDecodeMs={16} peakWaitMs={17} sourceRound={18} drainCpuMs={19} fullGcDuringDrain={20}",
         i,expected[index],frame,now,maxLate,at<0?-1:now-at,submitted-processed(),
         type.GetField("PeakQueueMs").GetValue(o),captureType.GetField("CapacityWaits").GetValue(capture),
         ex.GetBaseException().GetType().Name,phase,pendingAtTail,drainingAt<0?-1:now-drainingAt,
         captureType.GetField("CapacityWindows").GetValue(capture),loading.ElapsedMilliseconds,parserMs,
         captureType.GetField("FirstDecodeMs").GetValue(capture),captureType.GetField("PeakWaitMs").GetValue(capture),
         source+1,cpuAtTail<0?-1:CpuMs()-cpuAtTail,cpuAtTail<0?-1:GC.CollectionCount(2)-gcAtTail);
       var cause=ex.GetBaseException();
       string details=pacing();
       foreach(var field in new[]{"operation","deadlineSource","limitMs","expiredMs","requestMs"})
         if(cause.Data.Contains(field))details+=" "+field+"="+cause.Data[field];
       try{details+=stats();}catch(InvalidOperationException){details+=" workerStats=unavailable";}
       catch(System.ComponentModel.Win32Exception){details+=" workerStats=unavailable";}
       Console.WriteLine("producer sourceRound={0} gapMs={1} requestedSleepMs={2} sleepElapsedMs={3} roundCpuMs={4} roundGen2={5} roundWallMs={6}{7}",
         source+1,sendGap,requestedSleep,slept,CpuMs()-cpuBefore,GC.CollectionCount(2)-gen2Before,clock.ElapsedMilliseconds,details);
     };
     clock.Restart();
     int noise=Noise(source,expected.Length);
     // Pre-roll 1.2s, trailing 2s, bounded white noise in signed PCM units.
     for(frame=-24;frame*1600<data.Length+64000;frame++){
      var buf=new byte[1600];
      for(int k=0;k<1600;k+=2){
       int offset=frame*1600+k;
       int x=offset<0||offset>=data.Length?0:BitConverter.ToInt16(data,offset);
       var rng=gapTest&&offset>=split&&offset<split+gapMs*32?extra:random;
       int v=Math.Max(-32768,Math.Min(32767,x+rng.Next(-noise,noise+1)));
       buf[k]=(byte)v;buf[k+1]=(byte)(v>>8);
      }
      long beforeSleep=clock.ElapsedMilliseconds;
      int delay=(frame+25)*50-(int)beforeSleep;
      requestedSleep=paced?Math.Max(0,delay):0;
      if(requestedSleep>0)System.Threading.Thread.Sleep(requestedSleep);
      int late=0;
      if(paced){
        long sent=clock.ElapsedMilliseconds;
        slept=sent-beforeSleep;
        maxWorkGap=Math.Max(maxWorkGap,beforeSleep-previousSend);
        if(requestedSleep>0)maxOversleep=Math.Max(maxOversleep,slept-requestedSleep);
        sendGap=sent-previousSend;previousSend=sent;
        if(sendGap>maxGap){maxGap=sendGap;gapFrame=frame;requestedAtGap=requestedSleep;}
        late=Math.Max(0,(int)sent-(frame+25)*50);
        maxLate=Math.Max(maxLate,late);
      }
      try{
        if(queued)enqueue(buf,unchecked(Environment.TickCount-late));
        else feed(buf);
      }
      catch(Exception ex){if(queued)abort("capture",ex);throw;}
      submitted++;
      if(!queued&&!reviews().Wait(10000))throw new TimeoutException("Review");
     }
     if(queued){
       // Drain only between fixtures. Never synchronize capture to the decoder per packet.
       drainingAt=watch.ElapsedMilliseconds;
       pendingAtTail=submitted-processed();
       cpuAtTail=CpuMs();gcAtTail=GC.CollectionCount(2);
       try{
         while(processed()<submitted){
           captureType.GetMethod("CheckWorker").Invoke(capture,null);
           if(watch.ElapsedMilliseconds-drainingAt>=10000)throw new TimeoutException("Capture drain");
           System.Threading.Thread.Sleep(2);
         }
         drainMs=watch.ElapsedMilliseconds-drainingAt;
         drainCpuMs=CpuMs()-cpuAtTail;
         if(!reviews().Wait(10000))throw new TimeoutException("Review");
         if(failure!=null)throw failure;
       }catch(Exception ex){abort(drainMs<0?"drain":"review",ex);throw;}
     }
     string[] all=q.ToArray();string s;
     while(q.TryDequeue(out s)){}
     if(all.Length==1&&all[0]==expected[index])hits++;
     if(all.Length>1)duplicates++;
     string route=browser!=null&&all.Length==1?browser(all[0]):null;
     using(var process=Process.GetCurrentProcess())
       Console.WriteLine("{0} noise={1} expected={2} actual={3} pcmTailMs={4} privateMB={5} handles={6} cpuMs={7} elapsedMs={8} firstPartialMs={9} finalTailMs={10} firstControl={11} controlMs={12} partials={13} earlyMs={14} startedMs={15} peakFrames={16} backlogEpoch={17} delayed={18} maxLateMs={19} peakQueueMs={20} capacityWaits={21} loadMs={22} threads={23} parserMs={24} firstDecodeMs={25} pendingAtTail={26} peakWaitMs={27} sourceRound={29} drainCpuMs={30}{31} drainMs={28}",
         i,noise,expected[index],String.Join("|",all),queued||all.Length==0?-1:50*(finalFrame+1)-data.Length/32,
         process.PrivateMemorySize64/1048576,process.HandleCount,(long)process.TotalProcessorTime.TotalMilliseconds,
         watch.ElapsedMilliseconds,paced&&first>=0?first-1200:-1,paced&&last>=0?last-1200-data.Length/32:-1,
         firstControl,paced&&controlAt>=0?controlAt-1200:-1,String.Join("|",partials),
         early<0?-1:early-1200,started<0?-1:started-1200,queued?type.GetField("PeakFrames").GetValue(o):null,
         queued?type.GetProperty("BacklogEpoch").GetValue(o,null):null,delayed,paced?maxLate:-1,
         queued?type.GetField("PeakQueueMs").GetValue(o):null,queued?captureType.GetField("CapacityWaits").GetValue(capture):null,
         loading.ElapsedMilliseconds,process.Threads.Count,parserMs,queued?captureType.GetField("FirstDecodeMs").GetValue(capture):null,
         pendingAtTail,queued?captureType.GetField("PeakWaitMs").GetValue(capture):null,drainMs,source+1,drainCpuMs,
         (queued?Resources(process)+pacing():"")+stats()+" pcmBytes="+data.Length+(gapTest?" gapMs="+gapMs:"")+
         (rejected==null?"":" stopConflicts="+stopConflicts+" conflictMs="+(paced&&conflictAt>=0?conflictAt-1200:-1))+
         (cases==null?"":" selected=1")+(repeats==null||cases==null?"":" verifiedRepeat="+((int)repeats.GetValue(o,null)-beforeReview))+
         (browser==null?"":" browser="+(route==null?"-":route==""?"launch":route))+
         (muteCounter==null?"":" maskedMute="+muteCounter.GetValue(o)+" muteReview="+type.GetField("MuteReview").GetValue(o))+
         (muteProbe==null?"":(string)muteProbe.GetValue(o))+
         (trace==null?"":" trace="+(trace.GetValue(o)??"-"))+
         (!webTiming?"":" searchEnd="+(timing.GetValue(o)??"-")+" partialMs="+String.Join(",",times))+
         (prefixAge==null?"":" prefixAgeMs="+prefixAge.GetValue(o))+
         (forcedStop==null?"":" forcedStop="+(forcedStop.GetValue(o)??"-"))+
         (maskCounter==null?"":" maskedStops="+maskCounter.GetValue(o)+
           " maskedChecks="+type.GetField("MaskedChecks").GetValue(o)+" maskedMode="+type.GetField("MaskedMode").GetValue(o)));
    }
    elapsed=watch.ElapsedMilliseconds;
    }
    joining.Start();
   }
   joining.Stop();
   // No successful footer until the queue drains AND the owned child exits.
   if(worker){
     var exit=(int?)type.GetProperty("DecoderExitCode",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(o,null);
     var forced=(bool)type.GetProperty("ForcedDecoderClose",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(o,null);
     if(exit!=0||forced)throw new Exception("Missing clean decoder exit: "+exit+" forcedClose="+forced+" workerJoinMs="+joining.ElapsedMilliseconds);
   }
   Console.WriteLine("matched={0}/{1} duplicates={2} elapsedMs={3}{4}",hits,rounds,duplicates,elapsed,
     worker?" workerExit=0 workerJoinMs="+joining.ElapsedMilliseconds:"");
   return duplicates==0&&hits==rounds?0:1;
  }catch(Exception e){Console.WriteLine(e.GetBaseException());return 2;}
 }
}

