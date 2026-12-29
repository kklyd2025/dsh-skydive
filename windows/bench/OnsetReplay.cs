using System;
using System.IO;
using System.Reflection;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Security.Cryptography;

// No device, UI or host. The reference build owns the queue and Feed.
// The isolated web fixture supplies only its child --voice-decoder.
class OnsetReplay {
 const BindingFlags instance=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance;
 static string Hash(byte[] data){
   using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","");
 }
 static byte[] Sample(string root,int noise,string selected="rc-web-search/0"){
   var rng=new Random(1729);
   // onset-profile.ps1 consumes RNG draws for the *noisy* rows only.
   foreach(string name in new[]{"silence","knock","voice-fix/0","voice-fix/1","voice-fix/2","rc-browser/0","rc-browser/4","rc-web-search/0","rc-web-search/4","rc-revision/0","rc-revision/4"}){
     var raw=name.Contains("/")?File.ReadAllBytes(Path.Combine(root,name+".pcm")):new byte[32000];
     var pcm=new byte[((raw.Length+1599)/1600)*1600+102400];
     Buffer.BlockCopy(raw,0,pcm,38400,raw.Length);
     if(noise!=0)for(int i=0;i<pcm.Length;i+=2){
       int v=Math.Min(32767,Math.Max(-32768,BitConverter.ToInt16(pcm,i)+rng.Next(-noise,noise+1)));
       pcm[i]=(byte)v;pcm[i+1]=(byte)(v>>8);
     }
     if(name==selected){
       if(name=="voice-fix/0"&&Hash(raw)!="0A3315B868CB7E25450EC859779FE86CAFD4B1DBB669E3ADDDAB3743024E326A")
         throw new InvalidDataException("changed stop sample");
       return pcm;
     }
   }
   throw new InvalidOperationException();
 }
 static int Main(string[] args){
   try{
     Console.OutputEncoding=new System.Text.UTF8Encoding(false);
     var bytes=File.ReadAllBytes(Path.Combine(args[0],bool.Parse(args[5])?"retry-before.exe":"reference-check/Skydive.exe"));
     if(Hash(bytes)!=args[1])throw new Exception("Reference changed");
     var engine=Assembly.Load(bytes).GetType("Offline",true);
     if(args[2]=="retry")return Retry(engine,args[0]);
     if(args[2]=="paced-retry"){
       int errors=Series(engine,Sample(args[0],0),0,true,false,args[0]);
       Console.WriteLine("pacedRetryChecks=3 failed="+errors);
       return errors==0?0:1;
     }
     int failures=0;
     if(args[2]=="timing"){
       var search=Sample(args[0],480);
       Console.WriteLine("sample=rc-web-search/0 sha256="+Hash(search));
       foreach(int threads in new[]{1,2,2,1}){
         // Scoped to this disposable driver and its next decoder child.
         Environment.SetEnvironmentVariable("OPENBLAS_NUM_THREADS",threads.ToString());
         Console.WriteLine("requestedThreads="+threads);
         if(!Run(engine,search,50,480,true,false,false,"timing"))failures++;
       }
       Console.WriteLine("timingChecks=4 failed="+failures);
       return failures==0?0:1;
     }
     if(args[2]=="opening"){
       foreach(string sample in new[]{"rc-revision/4","voice-fix/0","rc-web-search/0"}){
         var audio=Sample(args[0],480,sample);
         Console.WriteLine("sample="+sample+" sha256="+Hash(audio));
         foreach(int ms in sample=="rc-revision/4"?new[]{50,20,10}:new[]{50}){
           if(!Run(engine,audio,ms,480,true,false,sample=="rc-revision/4",sample))failures++;
         }
       }
       Console.WriteLine("openingChecks=5 failed="+failures);
       return failures==0?0:1;
     }
     if(args[2]=="soft"){
       foreach(string sample in new[]{"rc-revision/4","rc-web-search/0"}){
         var audio=Sample(args[0],480,sample);
         Console.WriteLine("sample="+sample+" sha256="+Hash(audio));
         if(!Run(engine,audio,50,480,true,false,sample=="rc-revision/4"))failures++;
       }
       return failures==0?0:1;
     }
     if(args[2]=="stop-gaps"||args[2]=="noise-gaps"){
       int amplitude=args[2]=="noise-gaps"?480:0;
       var stop=Sample(args[0],amplitude,"voice-fix/0");
       var search=Sample(args[0],amplitude);
       foreach(int gap in new[]{950,650,350}){
         int prefix=stop.Length-64000+gap*32;
         var pair=new byte[prefix+search.Length-38400];
         Buffer.BlockCopy(stop,0,pair,0,prefix);
         Buffer.BlockCopy(search,38400,pair,prefix,search.Length-38400);
         Console.WriteLine("gapMs="+gap+" bytes="+pair.Length+" sha256="+Hash(pair));
         if(!Run(engine,pair,50,amplitude,true,true))failures++;
       }
       Console.WriteLine("gapChecks=3 failed="+failures);
       return failures==0?0:1;
     }
     foreach(int noise in new[]{480,0}){
       var pcm=Sample(args[0],noise);
       Console.WriteLine("noise="+noise+" bytes="+pcm.Length+" sha256="+Hash(pcm));
       if(args[2]=="stop-series"){
         var stop=Sample(args[0],noise,"voice-fix/0");
         Console.WriteLine("stopBytes="+stop.Length+" sha256="+Hash(stop));
         failures+=Series(engine,pcm,noise,true,false,null,-1,stop);
         continue;
       }
       if(args[2]=="cold"){
         // Reverse the order on the second fixture to vary cache effects.
         foreach(int prep in noise==0?new[]{1600,0}:new[]{0,1600}){
           try{failures+=Series(engine,pcm,noise,true,false,null,prep);}
           catch(Exception e){Console.WriteLine("cold error="+e);failures++;}
         }
         continue;
       }
       if(args[2]=="series"){
         try{failures+=Series(engine,pcm,noise,bool.Parse(args[3]),bool.Parse(args[4]));}
         catch(Exception e){Console.WriteLine("noise="+noise+" series aborted: "+e);return 2;}
         continue;
       }
       foreach(int ms in new[]{10,20,50}){
         try{if(!Run(engine,pcm,ms,noise,args[2]=="queued"))failures++;}
         catch(Exception e){failures++;Console.WriteLine("noise="+noise+" packetMs="+ms+" error="+e);}
       }
     }
     Console.WriteLine((args[2]=="cold"?"coldRuns=4":args[2].EndsWith("series")?"seriesChecks=8":"cases=6")+" failed="+failures);
     return failures==0?0:1;
   }catch(Exception e){Console.WriteLine(e);return 2;}
 }
 static void StartFixture(Type engine,object o){
   // The reference build has no voice assets. Do not use its Load or Run.
   var client=engine.GetNestedType("DecoderClient",BindingFlags.NonPublic);
   var child=Activator.CreateInstance(client,instance,null,new object[]{o},null);
   engine.GetField("portable",instance).SetValue(o,true);
   engine.GetField("workerDecoder",instance).SetValue(o,child);
   client.GetMethod("Start",instance).Invoke(child,null);
 }
 // Instrument the isolated parent's existing pipe, with no new wire messages.
 // All operations are synchronous on the same decoder thread. Startup is over.
 sealed class Calls {
   public int Frame,Count,Packets,Peak,At,Last,Total,Resets,ResetCost;
   readonly Stopwatch timer=new Stopwatch();
   public readonly List<string> Slow=new List<string>();
   int op;
   public void Clear(){
     Frame=Count=Packets=Peak=At=Last=Total=Resets=ResetCost=0;Slow.Clear();
   }
   public void Begin(byte code){
     if(timer.IsRunning)throw new InvalidDataException("nested request");
     op=code;timer.Restart();
   }
   public void End(){
     if(!timer.IsRunning)throw new InvalidDataException("unmatched response");
     timer.Stop();Count++;
     Last=(int)timer.ElapsedMilliseconds;
     Total+=Last;
     if(op==1)Packets++;
     if(op==3){Resets++;ResetCost+=Last;}
     if(Last>Peak){Peak=Last;At=Frame;}
     if(Last>=90)Slow.Add(Frame+"/"+op+"/"+Last);
   }
   sealed class Sender:BinaryWriter {
     readonly Calls calls;
     public Sender(Stream stream,Calls log):base(stream){calls=log;}
     public override void Write(byte code){calls.Begin(code);base.Write(code);}
     public override void Write(byte[] bytes,int offset,int count){
       if(!calls.timer.IsRunning)calls.Begin(bytes[offset]);
       base.Write(bytes,offset,count);
     }
   }
   sealed class Receiver:BinaryReader {
     readonly Calls calls;
     public Receiver(Stream stream,Calls log):base(stream){calls=log;}
     int fields,left;
     public override byte ReadByte(){
       var code=base.ReadByte();
       fields=left=0;
       if(calls.op==3)calls.End();
       return code;
     }
     public override int ReadInt32(){
       int value=base.ReadInt32();
       if(++fields==2){
         left=value;
         if(left==0)calls.End();
       }
       return value;
     }
     public override int Read(byte[] bytes,int offset,int count){
       int n=base.Read(bytes,offset,count);
       if(n>0&&left>0&&(left-=n)==0)calls.End();
       return n;
     }
     public override byte[] ReadBytes(int n){
       var data=base.ReadBytes(n);
       if(calls.timer.IsRunning)calls.End();
       return data;
     }
   }
   public Process Attach(Type engine,object o){
     var child=engine.GetField("workerDecoder",instance).GetValue(o);
     var t=child.GetType();
     var writer=t.GetField("input",instance);
     var reader=t.GetField("output",instance);
     writer.SetValue(child,new Sender(((BinaryWriter)writer.GetValue(child)).BaseStream,this));
     reader.SetValue(child,new Receiver(((BinaryReader)reader.GetValue(child)).BaseStream,this));
     return (Process)t.GetProperty("Child",instance).GetValue(child,null);
   }
 }
 // Replay at decoder speed. Deliver the uncertain callback immediately or
 // one packet later. The real boundary handler still invalidates the stamp.
 static int Retry(Type engine,string root){
   int failed=0;
   var o=(IDisposable)Activator.CreateInstance(engine,true);
   using(o){
     StartFixture(engine,o);
     var log=new Calls();
     var child=log.Attach(engine,o);
     var b=engine.Assembly.GetType("Dive+SpeechBoundary",true);
     var boundary=Activator.CreateInstance(b,instance,null,new object[]{o,new Func<int>(()=>Environment.TickCount)},null);
     var flush=b.GetMethod("FlushUncertain",instance);
     var manual=engine.GetMethod("Interrupt");
     var feed=(Action<byte[]>)Delegate.CreateDelegate(typeof(Action<byte[]>),o,engine.GetMethod("Feed",new[]{typeof(byte[])}));
     var finals=new List<string>();
     int held=-1;
     engine.GetField("Uncertain").SetValue(o,new Action<string,int>((s,r)=>{held=r;finals.Add("HOLD:"+s);}));
     engine.GetField("Transcript").SetValue(o,new Action<string,bool,int>((s,f,r)=>{if(f)finals.Add(s);}));
     foreach(string mode in new[]{"prompt","late","manual","veto","stop","zero","excess"}){
       manual.Invoke(o,new object[]{false});
       for(int turn=0;turn<2;turn++){
         string clip=turn==0?"rc-web-search/1":mode=="veto"?"rc-web-search/6":mode=="stop"?"voice-fix/0":"rc-web-search/0";
         byte[] raw=File.ReadAllBytes(Path.Combine(root,clip+".pcm"));
         var data=new byte[((raw.Length+1599)/1600)*1600+102400];
         Buffer.BlockCopy(raw,0,data,38400,raw.Length);
         finals.Clear();held=-1;log.Clear();
         double cpu=child.TotalProcessorTime.TotalMilliseconds;
         var clock=Stopwatch.StartNew();
         int wait=mode=="excess"?2:mode=="late"||mode=="zero"?1:0,closed=0;
         for(int i=0;i<data.Length;i+=1600){
           var packet=new byte[1600];
           Buffer.BlockCopy(data,i,packet,0,1600);
           if(turn==0&&held!=-1&&closed==0&&mode=="late")packet[1598]=1;
           log.Frame++;feed(packet);
           if(turn==0&&held!=-1&&closed==0&&wait--==0){
             if(!(bool)flush.Invoke(boundary,new object[]{held}))throw new Exception("lost uncertain callback");
             if((bool)flush.Invoke(boundary,new object[]{held}))throw new Exception("duplicate closure");
             if(mode=="manual")manual.Invoke(o,new object[]{false});
             closed=log.Frame;
           }
         }
         string expected=turn==0?"HOLD:用必应搜索青岛地铁":mode=="veto"?"不要用百度搜索上海天气":mode=="stop"?"停止":"用百度搜索上海天气";
         bool reuse=mode!="late"&&mode!="manual"&&mode!="excess";
         bool ok=finals.Count==1&&finals[0]==expected&&
           (turn==0?closed>0&&log.Resets==(reuse?1:2):log.Resets==0);
         if(!ok)failed++;
         Console.WriteLine("case="+mode+" turn="+turn+" clip="+clip+" hash="+Hash(raw)+" frames="+log.Frame+
           " closed="+closed+" resets="+log.Resets+" resetMs="+log.ResetCost+" peakMs="+log.Peak+
           " elapsedMs="+clock.ElapsedMilliseconds+" cpuMs="+Math.Round(child.TotalProcessorTime.TotalMilliseconds-cpu)+
           " finals="+String.Join("|",finals)+" ok="+ok);
       }
     }
   }
   int exit=(int)engine.GetProperty("DecoderExitCode",instance).GetValue(o,null);
   if(exit!=0)failed++;
   Console.WriteLine("retryChecks=15 workerExit="+exit+" failed="+failed);
   return failed==0?0:1;
 }
 // Same worker and queue for three turns. Optional explicit interruption
 // exercises the actual next-packet reset path in the isolated decoder.
 // Measure scheduling separately from the age of each packet at dequeue.
 // An interval between decoder starts also includes wait for the next packet.
 static void Prime(Type engine,object o,int ms){
   // Never feed the queue, activity detector or transcript callbacks.
   // A fresh recognizer after priming is mandatory, even for all-zero PCM.
   var client=engine.GetField("workerDecoder",instance).GetValue(o);
   var type=client.GetType();
   var accept=type.GetMethod("Accept",instance);
   object[] packet={new byte[1600],0};
   for(int i=0;i<ms;i+=50)
     if((string)accept.Invoke(client,packet)!=""||(int)packet[1]!=0)throw new InvalidDataException("unexpected silence output");
   type.GetMethod("Reset",instance).Invoke(client,null);
 }
 static int Series(Type engine,byte[] pcm,int noise,bool trace,bool reset,string retryRoot=null,int prep=-1,byte[] stop=null){
   const int ms=50,n=ms*32;
   if(pcm.Length!=195200)throw new Exception("Unexpected search fixture length");
   var o=(IDisposable)Activator.CreateInstance(engine,true);
   var queue=engine.GetNestedType("CaptureQueue");
   int failures=0,submitted=0;
   using(var notice=new AutoResetEvent(false))
   using(o){
     var clock=Stopwatch.StartNew();
     StartFixture(engine,o);
     long loaded=clock.ElapsedMilliseconds;
     if(prep>0)Prime(engine,o,prep);
     long ready=clock.ElapsedMilliseconds;
     Console.WriteLine("noise="+noise+" loadMs="+loaded+" primeAudioMs="+prep+" prepMs="+(ready-loaded)+" readyMs="+ready);
     var log=new Calls();
     var child=trace?log.Attach(engine,o):null;
     bool retry=retryRoot!=null;
     byte[] retryClip=pcm;
     int ticket=-1,reviewAt=-1,closedAt=-1;
     Action close=null;
     if(retry){
       byte[] raw=File.ReadAllBytes(Path.Combine(retryRoot,"rc-web-search/1.pcm"));
       if(raw.Length!=91948)throw new InvalidDataException("changed retry sample");
       pcm=new byte[195200];
       Buffer.BlockCopy(raw,0,pcm,38400,raw.Length);
       Console.WriteLine("holdHash="+Hash(pcm)+" retryHash="+Hash(retryClip));
       var b=engine.Assembly.GetType("Dive+SpeechBoundary",true);
       var boundary=Activator.CreateInstance(b,instance,null,new object[]{o,new Func<int>(()=>Environment.TickCount)},null);
       var flush=b.GetMethod("FlushUncertain",instance);
       close=()=>{
         if(!(bool)flush.Invoke(boundary,new object[]{ticket}))throw new Exception("stale review");
         closedAt=(int)clock.ElapsedMilliseconds-1200;
       };
     }
     int lastFrame=0,finalCost=0;
     int frame=0,age=0,ageAt=0,gap=0,gapAt=0,prior=0,alerts=0,delayed=0,first=-1,final=-1,signal=-1,start=-1;
     var results=new List<string>();
     var partials=new List<string>();
     Func<int> at=()=>checked((int)clock.ElapsedMilliseconds)-1200;
     Action before=()=>{
       int now=at()+1200;
       if(frame>0&&now-prior>gap){gap=now-prior;gapAt=frame*ms-1200;}
       prior=now;frame++;log.Frame=frame;
       if(now-frame*ms>age){age=now-frame*ms;ageAt=frame*ms-1200;}
     };
     engine.GetField("CaptureSignal").SetValue(o,new Action<bool>(late=>{
       if(late)Interlocked.Increment(ref alerts);else if(signal<0)signal=at();
     }));
     engine.GetField("Started").SetValue(o,new Action<int>(r=>{if(start<0)start=at();}));
     engine.GetField("Uncertain").SetValue(o,new Action<string,int>((s,r)=>{
       results.Add("HOLD:"+s);
       if(retry&&r==0){ticket=r;reviewAt=at();notice.Set();}
     }));
     engine.GetField("DelayedReview").SetValue(o,new Action<int>(r=>delayed++));
     engine.GetField("RejectedStop").SetValue(o,new Action<int>(r=>results.Add("REJECT#"+r)));
     engine.GetField("Transcript").SetValue(o,new Action<string,bool,int>((s,f,r)=>{
       if(f){final=at();lastFrame=frame;finalCost=log.Last;results.Add(s+"#"+r);}
       else{if(first<0)first=at();partials.Add(s+"@"+at());}
     }));
     using(var q=(IDisposable)Activator.CreateInstance(queue,new object[]{o,before})){
       var accept=(Action<byte[],int>)Delegate.CreateDelegate(typeof(Action<byte[],int>),q,queue.GetMethod("AcceptPacket"));
       var processed=(Func<long>)Delegate.CreateDelegate(typeof(Func<long>),q,queue.GetProperty("ProcessedFrames").GetGetMethod());
       var check=(Action)Delegate.CreateDelegate(typeof(Action),q,queue.GetMethod("CheckWorker"));
       for(int turn=0;turn<(prep>=0?1:retry?2:3);turn++){
         bool stopping=stop!=null&&turn!=1;
         if(stop!=null)pcm=stopping?stop:retryClip;
         if(retry&&turn==1)pcm=retryClip;
         bool interrupt=reset&&turn>0;
         if(interrupt)engine.GetMethod("Interrupt").Invoke(o,new object[]{false});
         results.Clear();partials.Clear();
         log.Clear();lastFrame=finalCost=0;
         double cpu=trace?child.TotalProcessorTime.TotalMilliseconds:0;
         frame=age=ageAt=gap=gapAt=prior=alerts=delayed=0;
         first=final=signal=start=-1;
         int sendLate=0;
         clock.Restart();
         for(int i=0;i<pcm.Length;i+=n){
           var packet=new byte[n];
           Buffer.BlockCopy(pcm,i,packet,0,n);
           int due=i/32+ms,wait=due-(at()+1200);
           if(retry&&turn==0){
             while(wait>0&&notice.WaitOne(wait)){close();wait=due-(at()+1200);}
           }else if(wait>0)Thread.Sleep(wait);
           int late=Math.Max(0,at()+1200-due);
           sendLate=Math.Max(sendLate,late);
           accept(packet,unchecked(Environment.TickCount-late));submitted++;
         }
         while(processed()<submitted){
           check();
           if(clock.ElapsedMilliseconds>14000)throw new TimeoutException("turn drain");
           Thread.Sleep(2);
         }
         bool hold=retry&&turn==0;
         if(hold)Console.WriteLine("reviewMs="+reviewAt+" closedMs="+closedAt);
         bool ok=frame==pcm.Length/n&&alerts==0&&delayed==0&&signal>=0&&start>=0&&first>=0&&
           results.Count==1&&(hold?closedAt>=reviewAt&&reviewAt>=0&&results[0]=="HOLD:用必应搜索青岛地铁":
             results[0]==(stopping?"停止#":"用百度搜索上海天气#")+turn);
         if(trace){
           ok=ok&&log.Packets==frame&&log.Resets==(interrupt?1:0);
           Console.WriteLine("calls noise="+noise+" turn="+turn+" packets="+log.Packets+" requests="+log.Count+
             " resets="+log.Resets+" resetMs="+log.ResetCost+" peakMs="+log.Peak+" peakFrame="+log.At+
             " summedMs="+log.Total+" workerCpuMs="+Math.Round(child.TotalProcessorTime.TotalMilliseconds-cpu)+
             " finalPacketMs="+(lastFrame==0?-1:lastFrame*ms-1200)+" finalRequestMs="+finalCost+
             " slowFrameOpMs="+String.Join(",",log.Slow));
         }
         if(!ok)failures++;
         if(prep>=0)Console.WriteLine("cold noise="+noise+" primeAudioMs="+prep+" prepMs="+(ready-loaded)+
           " firstMs="+first+" finalMs="+final+" readyToFirstMs="+(first<0?-1:1200+first)+
           " totalFirstMs="+(first<0?-1:ready+1200+first)+" totalFinalMs="+(final<0?-1:ready+1200+final)+
           " peakRequestMs="+log.Peak+" peakAgeMs="+age+" ok="+ok);
         Console.WriteLine("noise="+noise+" turn="+turn+" packetMs="+ms+" lateSendMs="+sendLate+
           " peakAgeMs="+age+" ageAtMs="+ageAt+" maxIntervalMs="+gap+" intervalAfterMs="+gapAt+
           " signalMs="+signal+" startMs="+start+" firstMs="+first+" finalMs="+final+
           " backlog="+alerts+" delayed="+delayed+" results="+String.Join("|",results)+
           " partials="+String.Join("|",partials)+" ok="+ok);
       }
     }
   }
   int exit=(int)engine.GetProperty("DecoderExitCode",instance).GetValue(o,null);
   Console.WriteLine("noise="+noise+" workerExit="+exit);
   return failures+(exit==0?0:1);
 }
 static bool Run(Type engine,byte[] pcm,int ms,int noise,bool queued,bool pair=false,bool dictation=false,string opening=null){
   var o=(IDisposable)Activator.CreateInstance(engine,true);
   var early=new List<int>();
   var starts=new List<string>();
   var words=new List<string>();
   var finals=new List<string>();
   int backlog=0,delays=0;
   var rescored=new List<string>();
   int decoded=-1200,peakAge=0;
   int peakAt=0,lateSend=0,submitPeak=0;
   var calls=opening=="timing"?new Calls():null;
   var events=new List<string>();
   var clock=new Stopwatch();
   var queue=engine.GetNestedType("CaptureQueue");
   using(o){
     var load=Stopwatch.StartNew();
     StartFixture(engine,o);
     load.Stop();
     var child=calls==null?null:calls.Attach(engine,o);
     double initialCpu=child==null?0:child.TotalProcessorTime.TotalMilliseconds;
     int offset=0;
     Func<int> at=()=>queued?checked((int)clock.ElapsedMilliseconds)-1200:offset;
     Action<string,int> finish=(s,r)=>finals.Add(s+"@"+at()+"#"+r);
     engine.GetField("Immediate").SetValue(o,new Func<string,bool>(s=>{rescored.Add(s);return false;}));
     engine.GetField("CaptureSignal").SetValue(o,new Action<bool>(late=>{
       if(late)Interlocked.Increment(ref backlog);else early.Add(offset);
     }));
     engine.GetField("Started").SetValue(o,new Action<int>(r=>starts.Add(at()+"#"+r)));
     engine.GetField("Transcript").SetValue(o,new Action<string,bool,int>((s,f,r)=>{
       if(pair&&(f||words.Count==0))events.Add((f?"final":"partial")+"#"+r+"@"+decoded);
       if(f)finish(s,r);else words.Add(s+"@"+at()+"#"+r);
     }));
     engine.GetField("Uncertain").SetValue(o,new Action<string,int>((s,r)=>finish("HOLD:"+s,r)));
     engine.GetField("RejectedStop").SetValue(o,new Action<int>(r=>finish("REJECT",r)));
     engine.GetField("DelayedReview").SetValue(o,new Action<int>(r=>delays++));
     Action before=()=>{
       decoded=Math.Min(decoded+ms,pcm.Length/32-1200);
       if(calls!=null)calls.Frame++;
       int age=at()-decoded;
       if(age>peakAge){peakAge=age;peakAt=calls==null?0:calls.Frame;}
     };
     var q=queued?(IDisposable)Activator.CreateInstance(queue,new object[]{o,pair||opening!=null?before:null}):null;
     using(q){
       var accept=queued?(Action<byte[],int>)Delegate.CreateDelegate(typeof(Action<byte[],int>),q,queue.GetMethod("AcceptPacket")):null;
       var feed=(Action<byte[]>)Delegate.CreateDelegate(typeof(Action<byte[]>),o,engine.GetMethod("Feed",new[]{typeof(byte[])}));
       int n=ms*32;
       clock.Start();
       for(int i=0;i<pcm.Length;i+=n){
         byte[] frame=new byte[Math.Min(n,pcm.Length-i)];
         Buffer.BlockCopy(pcm,i,frame,0,frame.Length);
         int due=(i+frame.Length)/32;
         int wait=due-(int)clock.ElapsedMilliseconds;
         if(queued&&wait>0)Thread.Sleep(wait);
         offset=due-1200;
         int sent=(int)clock.ElapsedMilliseconds;
         lateSend=Math.Max(lateSend,sent-due);
         if(queued)accept(frame,Environment.TickCount);else feed(frame);
         submitPeak=Math.Max(submitPeak,(int)clock.ElapsedMilliseconds-sent);
       }
     }
     if(calls!=null){
       if(calls.Packets!=pcm.Length/(ms*32))throw new InvalidDataException("missing packet responses");
       Console.WriteLine("child="+child.Id+" loadMs="+load.ElapsedMilliseconds+" parserSetupMs="+engine.GetProperty("ParserSetupMs",instance).GetValue(o,null)+
         " submitPeakMs="+submitPeak+" lateSendMs="+lateSend+
         " queuePeakMs="+queue.GetField("PeakWaitMs").GetValue(q)+" agePeakFrame="+peakAt+
         " packets="+calls.Packets+" requestPeakMs="+calls.Peak+" requestPeakFrame="+calls.At+
         " requestTotalMs="+calls.Total+" childCpuMs="+(int)(child.TotalProcessorTime.TotalMilliseconds-initialCpu)+
         " slowFrameOpMs="+String.Join(",",calls.Slow));
     }
   }
   int exit=(int)engine.GetProperty("DecoderExitCode",instance).GetValue(o,null);
   bool ok=starts.Count==1&&(!queued||starts.Count==early.Count)&&starts.TrueForAll(s=>s.EndsWith("#0"))&&
     finals.Count==1&&finals[0].StartsWith("用百度搜索上海天气@")&&finals[0].EndsWith("#0")&&backlog==0&&delays==0&&exit==0;
   if(dictation){
     bool exact=finals.Count==1&&finals[0].StartsWith("输入打开设置不对改成打开帮助@");
     bool held=finals.Count==1&&finals[0].StartsWith("HOLD:");
     Console.WriteLine("dictationExact="+exact+" held="+held);
     // The independent activity profile of this fixture has two rises
     // at 50 ms, one at 10/20 ms. All must own the same decoder segment.
     int expectedStarts=ms==50?2:1;
     ok=starts.Count==expectedStarts&&early.Count==starts.Count&&starts.TrueForAll(s=>s.EndsWith("#0"))&&
       (exact||held||finals.Count==1&&finals[0].StartsWith("输入打开设置部队改成打开帮助@"))&&
       finals[0].EndsWith("#0")&&backlog==0&&delays==0&&exit==0;
     if(opening!=null){
       bool prefix=finals.Count==1&&finals[0].StartsWith("输入打开设置");
       Console.WriteLine("openingPreserved="+prefix);
       ok=ok&&prefix;
     }
   }
   if(opening=="voice-fix/0")ok=starts.Count>=1&&early.Count==starts.Count&&finals.Count==1&&
     finals[0].StartsWith("停止@")&&finals[0].EndsWith("#0")&&backlog==0&&delays==0&&exit==0;
   if(opening!=null){
     Console.WriteLine("decodedMs="+decoded+" peakAgeMs="+peakAge);
     ok=ok&&decoded==pcm.Length/32-1200;
   }
   if(pair)Console.WriteLine("decodedMs="+decoded+" peakAgeMs="+peakAge+" packetEvents="+String.Join(",",events));
   if(pair)ok=decoded==pcm.Length/32-1200&&starts.Count>=2&&early.Count==starts.Count&&starts[0].EndsWith("#0")&&starts[starts.Count-1].EndsWith("#1")&&
     finals.Count==2&&finals[0].StartsWith("停止@")&&finals[0].EndsWith("#0")&&finals[1].StartsWith("用百度搜索上海天气@")&&
     finals[1].EndsWith("#1")&&backlog==0&&delays==0&&exit==0;
   Console.WriteLine("noise="+noise+" packetMs="+ms+" onsetMs="+String.Join(",",early)+" startedMs="+String.Join(",",starts)+
     " partials="+String.Join("|",words)+" finals="+String.Join("|",finals)+" scoresChecked="+String.Join("|",rescored)+
     " backlog="+backlog+" delays="+delays+" exit="+exit+" ok="+ok);
   return ok;
 }
}
