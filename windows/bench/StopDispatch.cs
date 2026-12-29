using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;

// Test build only. Never show the bar, create a tray, load settings or open audio devices.
partial class Dive {
 public static int CheckStopDispatch(string pcmDir,int rounds,int packetMs,int[] selected,Action<Random,int,int> seek,string fixture){
   if(selected!=null&&selected.Length!=rounds)throw new ArgumentException("Cases");
   bool basic=fixture!="stop",rescore=fixture=="rescore",conflict=fixture=="conflict"||rescore;
   if(basic&&(selected==null||!conflict&&fixture!="basic"))throw new ArgumentException("fixture");
   if(packetMs!=5&&packetMs!=10&&packetMs!=25&&packetMs!=50)throw new ArgumentOutOfRangeException("packetMs");
   bar=(Window)XamlReader.Parse(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Bar.xaml")));
   input=(TextBox)bar.FindName("input");status=(TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;input.Text="验收草稿";
   var pcm=File.ReadAllBytes(Path.Combine(pcmDir,"0.pcm"));
   var random=new Random(1729);
   int hits=0;
   var total=Stopwatch.StartNew();
   var engine=new Offline();
   using(engine){
     if(Environment.GetEnvironmentVariable("SKYDIVE_TEST_WORKER")=="1")engine.LoadForCapture();else engine.Load();
     var timer=new Stopwatch();
     long early=-1,pausedAt=-1,recognized=-1,stoppedAt=-1;
     int finals=0,conflicts=0,otherFinals=0;
     long rejected=-1;
     WireVoice(engine,(text,final)=>{
       if(SpokenControl(text)!="stop"){if(final)otherFinals++;return;}
       if(recognized<0)recognized=timer.ElapsedMilliseconds;
       if(final)finals++;
       bar.Dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(()=>{
         if(!busy&&pending==null&&indicated==null&&status.Text=="已停止"&&stoppedAt<0)
           stoppedAt=timer.ElapsedMilliseconds;
       }));
     });
     // Observe, never replace, the production controller and its cleanup.
     var onReject=engine.RejectedStop;
     engine.RejectedStop=stamp=>{
       rejected=timer.ElapsedMilliseconds;
       Interlocked.Increment(ref conflicts);
       onReject(stamp);
       bar.Dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(()=>{
         if(!busy&&!paused&&pending==null&&indicated==null&&status.Text.StartsWith("停止口令未确认")&&stoppedAt<0)
           stoppedAt=timer.ElapsedMilliseconds;
       }));
     };
     var onEarly=engine.CaptureSignal;
     engine.CaptureSignal=backlog=>{
       if(!backlog&&early<0)early=timer.ElapsedMilliseconds;
       onEarly(backlog);
       bar.Dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(()=>{
         if(paused&&pending==null&&pausedAt<0)pausedAt=timer.ElapsedMilliseconds;
       }));
     };
     using(var capture=new Offline.CaptureQueue(engine)){
       long submitted=0;
       int next=0;
       for(int i=0;i<rounds;i++){
         int source=selected==null?i:selected[i];
         if(source<next||source>=4096||basic&&source%3!=0)throw new ArgumentException("Cases");
         seek(random,next,source);next=source+1;
         int noise=new[]{0,140,300,480}[(basic?source/3:source)%4];
         var checks=conflict?typeof(Offline).GetField("MaskedChecks"):null;
         int previousChecks=conflict?(int)checks.GetValue(engine):0;
         busy=true;paused=false;pending=new Reply{action="fill"};indicated=new Reference();
         status.Text="等待确认";Panel("controls",true);
         early=pausedAt=recognized=stoppedAt=rejected=-1;finals=conflicts=otherFinals=0;
         timer.Restart();
         var feed=Task.Run(()=>{
           // Keep the same pre-roll and noise sequence for every packet size.
           int bytes=packetMs*32;
           int extent=((pcm.Length+1599)/1600)*1600+64000;
           for(int offset=-38400;offset<extent;offset+=bytes){
             var packet=new byte[bytes];
             for(int k=0;k<packet.Length;k+=2){
               int at=offset+k;
               int sample=at<0||at>=pcm.Length?0:BitConverter.ToInt16(pcm,at);
               int value=Math.Max(-32768,Math.Min(32767,sample+random.Next(-noise,noise+1)));
               packet[k]=(byte)value;packet[k+1]=(byte)(value>>8);
             }
             int wait=1200+offset/32+packetMs-(int)timer.ElapsedMilliseconds;
             if(wait>0)Thread.Sleep(wait);
             capture.Accept(packet);submitted++;
           }
           while(capture.ProcessedFrames<submitted){
             capture.CheckWorker();
             if(timer.ElapsedMilliseconds>16000)throw new TimeoutException("capture");
             Thread.Sleep(2);
           }
           if(!engine.ReviewsDone().Wait(10000))throw new TimeoutException("review");
         });
         while(!feed.IsCompleted)LayoutPump(15);
         feed.GetAwaiter().GetResult();LayoutPump(40);
         int injected=conflict?(int)checks.GetValue(engine)-previousChecks:0;
         bool cleared=otherFinals==0&&!busy&&!paused&&pending==null&&indicated==null&&
           !bar.IsVisible&&input.Text=="验收草稿"&&early>=0&&pausedAt>=early;
         bool normal=cleared&&status.Text=="已停止"&&recognized>=0&&stoppedAt>=recognized&&finals==1&&conflicts==0;
         bool conflictHandled=rescore?status.Text=="已停止"&&recognized>=0&&stoppedAt>=recognized:
           status.Text.StartsWith("停止口令未确认")&&recognized<0&&stoppedAt>=rejected;
         bool ok=conflict?cleared&&conflictHandled&&rejected>=0&&conflicts==1&&finals==0&&injected==1:normal;
         if(ok)hits++;
         Console.WriteLine("round={0} noise={1} earlyMs={2} pausedMs={3} recognizedMs={4} stoppedMs={5} finals={6} ok={7} peakFrames={8} backlogEpoch={9} packetMs={10} peakQueueMs={11} sourceRound={12} selected={13} fixture={14} stopConflicts={15} conflictMs={16} injected={17} cleared={18}",
           i,noise,early<0?-1:early-1200,pausedAt<0?-1:pausedAt-1200,recognized<0?-1:recognized-1200,
           stoppedAt<0?-1:stoppedAt-1200,finals,ok,engine.PeakFrames,engine.BacklogEpoch,packetMs,engine.PeakQueueMs,source+1,selected==null?0:1,
           fixture,conflicts,rejected<0?-1:rejected-1200,injected,cleared);
         // Under backlog the real decoder can stop before the test hook.
         // Keep collecting the remaining cases, but never count that as a hit.
         // A genuine disagreement remains a recognition failure. Only
         // continue when the hidden controller actually cancelled and
         // cleared the command, so the next utterance can test recovery.
         bool rejectedCleanly=fixture=="basic"&&cleared&&conflictHandled&&conflicts==1&&
           rejected>=0&&finals==0&&injected==0;
         if(!ok&&!rejectedCleanly&&!(conflict&&normal&&injected==0))throw new Exception("stop dispatch failed");
       }
     }
     Mute();
   }
   if(Environment.GetEnvironmentVariable("SKYDIVE_TEST_WORKER")=="1"&&
      (engine.DecoderExitCode!=0||engine.ForcedDecoderClose))throw new Exception("stop decoder shutdown failed");
   Console.WriteLine("matched={0}/{1} duplicates=0 elapsedMs={2}",conflict?0:hits,rounds,total.ElapsedMilliseconds);
   return hits==rounds?0:1;
 }
}
