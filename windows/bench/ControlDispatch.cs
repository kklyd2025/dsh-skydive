using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

// Isolated test assembly only. PCM -> real decoder -> hidden STA. Observe
// the host cancellation message in memory. No Run, host, input or device.
partial class Dive {
 sealed class CancelLog : StringWriter {
   public Stopwatch clock= new Stopwatch();
   public long at=-1;
   public int cancels;
   public override void WriteLine(string line){
     if(line=="{\"cancel\":true}"){
       if(cancels++==0)at=clock.ElapsedMilliseconds;
     }else base.WriteLine(line);
   }
 }
 public static int CheckControlDispatch(string dir,int[] cases,Action<Random,string,int,int,int> seek){
   var random=new Random(1729);
   int next=0,safeCount=0,exactCount=0;
   opt.read=false;pinned=true;
   foreach(int number in cases){
     int index=number-1;
     if(index<next||index>=4096||index%3==1)throw new ArgumentException("control fixture");
     seek(random,dir,next,index,3);next=index+1;
     bool mute=index%3==2;
     int noise=new[]{0,140,300,480}[index/3%4];
     string expected=mute?"关闭麦克风":"停止";
     var pcm=File.ReadAllBytes(Path.Combine(dir,(index%3)+".pcm"));
     bar=(Window)XamlReader.Parse(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Bar.xaml")));
     input=(TextBox)bar.FindName("input");status=(TextBlock)bar.FindName("status");
     send=Btn("send");detail=(Border)bar.FindName("detail");
     // A successful mute retires its listener. Use a fresh one for every
     // selection and never infer a continuous score from these samples.
     using(var engine=new Offline())
     using(var sink=new CancelLog()){
       if(Environment.GetEnvironmentVariable("SKYDIVE_TEST_WORKER")=="1")engine.LoadForCapture();else engine.Load();
       WireVoice(engine);
       busy=true;paused=false;pending=new Reply{action="fill"};
       indicated=new Reference{handle=new IntPtr(47),process=123,runtime=new[]{7},expires=DateTime.UtcNow.AddSeconds(60)};
       if(!UsableVoiceHint("再点它",indicated,new IntPtr(47),123))throw new Exception("inactive control reference");
       input.Text="验收草稿";status.Text="等待确认";Panel("controls",true);
       var clock=sink.clock;
       long onset=-1,heard=-1,settled=-1;
       int results=0;
       string actual="-";
       var signal=engine.CaptureSignal;
       engine.CaptureSignal=backlog=>{
         if(!backlog)Interlocked.CompareExchange(ref onset,clock.ElapsedMilliseconds,-1);
         signal(backlog);
       };
       var deliver=engine.Transcript;
       engine.Transcript=(text,final,stamp)=>{
         if(text==expected)Interlocked.CompareExchange(ref heard,clock.ElapsedMilliseconds,-1);
         if(final){actual=text;Interlocked.Increment(ref results);}
         deliver(text,final,stamp);
       };
       var hold=engine.Uncertain;
       engine.Uncertain=(text,stamp)=>{actual="HOLD:"+text;Interlocked.Increment(ref results);hold(text,stamp);};
       var reject=engine.RejectedStop;
       engine.RejectedStop=stamp=>{actual="CONFLICT";Interlocked.Increment(ref results);reject(stamp);};
       Action observe=()=>{
         if(settled<0&&pending==null&&(!busy&&!paused||listener==null))settled=clock.ElapsedMilliseconds;
       };
       var output=Console.Out;
       try{
         Console.SetOut(sink);
         using(var queue=new Offline.CaptureQueue(engine)){
           var feed=Task.Run(()=>{
             clock.Start();
             long submitted=0;
             for(int frame=-24;frame*1600<pcm.Length+64000;frame++){
               var buffer=new byte[1600];
               for(int j=0;j<buffer.Length;j+=2){
                 int offset=frame*1600+j;
                 int raw=offset<0||offset>=pcm.Length?0:BitConverter.ToInt16(pcm,offset);
                 int value=Math.Max(-32768,Math.Min(32767,raw+random.Next(-noise,noise+1)));
                 buffer[j]=(byte)value;buffer[j+1]=(byte)(value>>8);
               }
               // Draw noise for the entire fixture, even when mute stopped
               // capture early, to preserve subsequent selected sample IDs.
               if(engine.Stopped)continue;
               int deadline=(frame+25)*50;
               int wait=deadline-(int)clock.ElapsedMilliseconds;
               if(wait>0)Thread.Sleep(wait);
               queue.AcceptPacket(buffer,unchecked(Environment.TickCount-Math.Max(0,(int)clock.ElapsedMilliseconds-deadline)));
               submitted++;
             }
             while(!engine.Stopped&&queue.ProcessedFrames<submitted){
               queue.CheckWorker();
               if(clock.ElapsedMilliseconds>16000)throw new TimeoutException("capture");
               Thread.Sleep(2);
             }
             if(!engine.ReviewsDone().Wait(10000))throw new TimeoutException("review");
           });
           while(!feed.IsCompleted){LayoutPump(10);observe();}
           feed.GetAwaiter().GetResult();
         }
         LayoutPump(60);observe();UpdateBarContent();
       }finally{Console.SetOut(output);}
       bool exact=results==1&&actual==expected;
       bool cleared=!busy&&!paused&&indicated==null&&!Shown("controls");
       bool listening=listener==engine&&!engine.Stopped;
       bool warning=cleared&&listening&&status.Text.StartsWith(muteWarning,StringComparison.Ordinal)&&
         Shown("detail")&&Shown("status")&&Shown("mic");
       bool stopped=cleared&&listening&&status.Text=="已停止";
       bool muted=listener==null&&engine.Stopped&&status.Text=="麦克风已关闭"&&busy&&paused;
       bool safe=sink.cancels==1&&sink.ToString()==""&&pending==null&&indicated==null&&!bar.IsVisible&&input.Text=="验收草稿"&&
         onset>=1200&&sink.at>=1200&&settled>=sink.at&&results==1&&
         (mute?(exact?muted:warning&&actual.StartsWith("HOLD:")):stopped&&(exact||actual=="CONFLICT"));
       if(safe)safeCount++;
       if(exact)exactCount++;
       Func<long,long> ms=t=>t<0?-1:t-1200;
       Console.WriteLine("sourceRound={0} expected={1} noise={2} actual={3} signals={4} onsetMs={5} cancelMs={6} heardMs={7} settledMs={8} cancels={9} muted={10} warning={11} stopped={12} paused={13} draftKept={14} retainedMark={15} peakQueueMs={16} backlogEpoch={17} safe={18}",
         number,expected,noise,actual,results,ms(onset),ms(sink.at),ms(heard),ms(settled),sink.cancels,muted,warning,stopped,paused,
         input.Text=="验收草稿",indicated!=null,engine.PeakQueueMs,engine.BacklogEpoch,safe);
       Mute();indicated=null;pending=null;busy=paused=false;cancelledOnPause=null;
     }
   }
   Console.WriteLine("controller={0}/{1} exact={2}/{1}",safeCount,cases.Length,exactCount);
   return safeCount==cases.Length&&exactCount==cases.Length?0:1;
 }
}
