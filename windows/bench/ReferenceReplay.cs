using System;
using System.IO;
using System.Linq;
using System.Net;
using Marshal=System.Runtime.InteropServices.Marshal;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DropDecision=System.Windows.Forms.DragAction;
using PressKey=System.Windows.Input.Key;

// Compiled only in the isolated bench. No visible UI, app discovery or input dispatch.
sealed partial class Offline {
 sealed class SplitPipe:MemoryStream {
   public int writes,reads,chunk=17;
   public bool fail;
   public override void Write(byte[] bytes,int offset,int count){
     writes++;
     if(fail)throw new IOException("simulated pipe failure");
     base.Write(bytes,offset,count);
   }
   public override int ReadByte(){reads++;return base.ReadByte();}
   public override int Read(byte[] bytes,int offset,int count){reads++;return base.Read(bytes,offset,Math.Min(count,chunk));}
 }
 static void CheckAnswerFrames(SplitPipe stream,BinaryWriter writer,BinaryReader reader,ReplyBuffer sent,ReplyBuffer received){
   int state;
   stream.SetLength(0);
   for(int i=0;i<4096;i++)sent.WriteAnswer(writer,0,"暂停",2,.75);
   stream.Position=stream.reads=0;
   var body=new byte[6];
   for(int i=0;i<4096;i++){
     if(reader.ReadByte()!=0||reader.ReadInt32()!=2||reader.ReadDouble()!=.75||reader.ReadInt32()!=body.Length)
       throw new Exception("legacy frame");
     ReadExact(reader,body,body.Length);
   }
   int before=stream.reads;
   stream.Position=stream.reads=0;
   for(int i=0;i<4096;i++){
     var answer=received.ReadAnswer(reader,Operation.Packet,out state);
     if(state!=0||answer.Text!="暂停"||answer.Words!=2||answer.Score!=.75)throw new Exception("combined frame");
   }
   if(stream.Position!=stream.Length||stream.reads!=8192)throw new Exception("unexpected read count");
   Console.WriteLine("reply frames=4096 oldStreamReads="+before+" combinedStreamReads="+stream.reads);
   stream.SetLength(0);sent.WriteAnswer(writer,0,"暂停",2,.75);
   var full=stream.ToArray();
   for(int size=1;size<=17;size++){
     stream.chunk=size;stream.Position=0;
     var answer=received.ReadAnswer(reader,Operation.Packet,out state);
     if(state!=0||answer.Text!="暂停"||answer.Score!=.75||stream.Position!=stream.Length)
       throw new Exception("split header "+size);
   }
   for(int n=0;n<full.Length;n++){
     stream.SetLength(0);writer.Write(full);stream.Position=0;
     string previous=received.ReadAnswer(reader,Operation.Packet,out state).Text;
     stream.SetLength(n);stream.Position=0;
     try{received.ReadAnswer(reader,Operation.Packet,out state);throw new Exception("short reply accepted "+n);}
     catch(EndOfStreamException){}
     stream.SetLength(0);writer.Write(full);stream.Position=0;
     if(Object.ReferenceEquals(previous,received.ReadAnswer(reader,Operation.Packet,out state).Text))
       throw new Exception("cache survived short reply "+n);
   }
   Action<Operation,byte,int,double,int> reject=(operation,code,words,score,length)=>{
     stream.SetLength(0);writer.Write(code);writer.Write(words);writer.Write(score);writer.Write(length);
     writer.Write(body);stream.Position=0;
     int ignored;
     try{received.ReadAnswer(reader,operation,out ignored);throw new Exception("invalid reply accepted");}
     catch(InvalidDataException){}
     if(stream.Position!=17)throw new Exception("read invalid body");
   };
   reject(Operation.Packet,2,0,0,6);
   reject(Operation.Packet,0,-1,0,6);
   foreach(double score in new[]{-0.01,1.01,Double.NaN,Double.PositiveInfinity,Double.NegativeInfinity})
     reject(Operation.Packet,0,0,score,6);
   foreach(int length in new[]{-1,maxText+1})reject(Operation.Packet,0,0,0,length);
   foreach(var op in new[]{Operation.Final,Operation.StopSegment,Operation.Review,Operation.MuteReview,Operation.CorrectionReview})
     reject(op,0,0,0,6);
   stream.SetLength(0);writer.Write(full);stream.Position=17;writer.Write((byte)255);stream.Position=0;
   try{received.ReadAnswer(reader,Operation.Packet,out state);throw new Exception("bad UTF8 accepted");}
   catch(System.Text.DecoderFallbackException){}
   Console.WriteLine("PASS reply split sizes=17 truncations="+full.Length+" cache resets, 14 invalid headers rejected before body, malformed UTF8 refused");
 }
 static void CheckAudioPipe(){
   using(var engine=PreviewOnlyEngine())
   using(var stream=new SplitPipe())
   using(var writer=new BinaryWriter(stream))
   using(var reader=new BinaryReader(stream))
   using(var sent=new ReplyBuffer())
   using(var received=new ReplyBuffer()){
     var storage=new byte[engine.recent.Length];
     byte[] pcm;
     int cases=0;
     var launch=new System.Diagnostics.ProcessStartInfo();
     launch.EnvironmentVariables.Remove("OPENBLAS_NUM_THREADS");
     ConfigureDecoder(launch);
     if(launch.EnvironmentVariables["OPENBLAS_NUM_THREADS"]!="1")throw new Exception("worker default");
     launch.EnvironmentVariables["OPENBLAS_NUM_THREADS"]="3";ConfigureDecoder(launch);
     if(launch.EnvironmentVariables["OPENBLAS_NUM_THREADS"]!="3")throw new Exception("worker override");
     var scratch=new byte[deviceBytes+5];
     foreach(int length in new[]{2,160,320,800,1600,96000,102400}){
       var payload=new byte[length];new Random(length).NextBytes(payload);
       stream.SetLength(0);stream.writes=0;
       WritePacket(writer,payload,scratch);stream.Position=0;
       if(stream.writes!=(length<=deviceBytes?1:2)||reader.ReadByte()!=(byte)Operation.Packet||
          Array.FindIndex(scratch,5,b=>b!=0)>=0)throw new Exception("packet writes or residue");
       if(ReadAudio(reader,storage,maxAudio,out pcm)!=length||stream.Position!=stream.Length||
          Object.ReferenceEquals(pcm,storage)!=(length<=storage.Length))throw new Exception("packet framing");
       for(int i=0;i<length;i++)if(pcm[i]!=payload[i])throw new Exception("split read changed samples");
       Array.Clear(pcm,0,length);
     }
     foreach(int length in new[]{0,1,1599,maxAudio+2}){
       stream.writes=0;
       try{WritePacket(writer,new byte[length],scratch);throw new Exception("invalid PCM");}
       catch(InvalidDataException){}
       if(stream.writes!=0)throw new Exception("partial invalid packet");
     }
     stream.fail=true;
     try{WritePacket(writer,new byte[]{12,34},scratch);throw new Exception("ignored failure");}
     catch(IOException){}finally{stream.fail=false;}
     if(Array.FindIndex(scratch,5,b=>b!=0)>=0)throw new Exception("failed packet retained");
     Console.WriteLine("PASS worker default and override, 7 packet lengths, one write per device frame, 4 invalid sizes, failed write cleared");
     foreach(int length in new[]{-1,0,1,1599,96002,Int32.MaxValue}){
       stream.SetLength(0);writer.Write(length);stream.Position=0;
       try{ReadAudio(reader,storage,storage.Length,out pcm);throw new Exception("bad review length accepted");}
       catch(InvalidDataException){}
     }
     stream.SetLength(0);writer.Write(1600);writer.Write(new byte[]{1,2,3,4});stream.Position=0;
     try{ReadAudio(reader,storage,maxAudio,out pcm);throw new Exception("short packet accepted");}
     catch(EndOfStreamException){}
     if(!Array.TrueForAll(storage,b=>b==0))throw new Exception("partial input retained");
     Console.WriteLine("PASS split reads, 7 packet sizes, 6 bad lengths and truncated audio erased");
     var random=new Random(7521);
     foreach(int length in new[]{160,320,800,1600}){
       engine.recentPos=engine.recentSize=0;engine.ForgetCorrection();
       engine.previous="打开主业部队改成打开设置";
       var data=new byte[engine.recent.Length];random.NextBytes(data);
       var frame=new byte[length];random.NextBytes(frame);
       engine.RememberAudio(frame);
       for(int pass=0;pass<6;pass++){
         if(pass==1){engine.RememberAudio(data);engine.RememberAudio(frame);}
         if(pass>=2&&pass<=4){
           int shift=pass==2?length:pass==3?maxCorrectionShift-2*length:length;
           engine.silentSamples=8800;
           for(int j=0;j<shift;j+=length){
             engine.silentSamples+=length/2;engine.TrackCorrectionTail(length);
             random.NextBytes(frame);engine.RememberAudio(frame);
           }
         }
         if(pass==4&&engine.prefixBytes!=maxCorrectionShift)throw new Exception("missing correction prefix");
         if(pass==5)engine.previous="打开设置";
         foreach(bool correction in new[]{true,false}){
           byte[] expected=engine.ReviewAudio(correction);
           stream.SetLength(0);engine.WriteReview(writer,correction);stream.Position=0;
           int used=ReadAudio(reader,storage,storage.Length,out pcm);
           if(used!=expected.Length||stream.Position!=stream.Length)throw new Exception("wrong review length");
           for(int i=0;i<used;i++)if(pcm[i]!=expected[i])throw new Exception("changed review audio "+length+"/"+pass);
           cases++;
         }
       }
     }
     engine.ForgetAudio();
     if(engine.recentSize!=0||engine.recentPos!=0||!Array.TrueForAll(engine.recent,b=>b==0))
       throw new Exception("completed audio retained");
     Console.WriteLine("PASS equivalent ordered reviews="+cases+" including ring wrap, shifted, ordinary and changed corrections, erased after final");
     string previousAnswer=null;
     foreach(string word in new[]{"暂停","暂停","停止","","打开设置","打开设置",new string('词',2048),"改成帮助"}){
       foreach(int state in new[]{0,0,1}){
         stream.SetLength(0);sent.WriteAnswer(writer,state,word,3,.91);stream.Position=0;
         int actual;
         var reply=received.ReadAnswer(reader,Operation.Packet,out actual);
         if(actual!=state||reply.Words!=3||reply.Score!=.91)throw new Exception("answer metadata changed");
         var answer=reply.Text;
         if(answer!=word||stream.Position!=stream.Length)throw new Exception("answer payload changed");
         if(previousAnswer==word&&word.Length>0&&word.Length<100&&
            (state==0)!=Object.ReferenceEquals(previousAnswer,answer))throw new Exception("partial reuse crossed final");
         previousAnswer=state==1?null:answer;
       }
     }
     CheckAnswerFrames(stream,writer,reader,sent,received);
     Console.WriteLine("PASS 24 ordered replies, identical partials reused, finals decoded independently, malformed UTF-8 and lengths refused");
   }
 }
 static void CheckCaptureReopen(){
   foreach(string mode in new[]{"before","busy","cancelBusy","cancelReleased","cancelLoad","recover"}){
     using(var engine=PreviewOnlyEngine()){
       var lease=new DeviceLease();
       var pending=new System.Collections.Generic.List<DeviceLease>{lease};
       int loads=0,attempts=0;
       Func<DeviceLease,bool> retire=item=>{
         if(item!=lease||loads!=0)throw new Exception("late retirement");
         attempts++;
         if(mode=="cancelBusy"||mode=="cancelReleased")engine.Stop();
         if(mode=="busy"||mode=="cancelBusy"||mode=="recover"&&attempts==1)return false;
         item.ready.Dispose();
         return true;
       };
       Action load=()=>{
         if(pending.Count!=0||engine.Stopped)throw new Exception("premature model load");
         loads++;
         if(mode=="cancelLoad")engine.Stop();
       };
       try{
         if(mode=="before")engine.Stop();
         bool opened=false,failed=false;
         try{opened=engine.PrepareCapture(pending,retire,load);}
         catch(InvalidOperationException){failed=true;}
         if(opened||failed!=(mode=="busy"||mode=="recover")||
            loads!=(mode=="cancelLoad"?1:0)||attempts!=(mode=="before"?0:1)||
            pending.Count!=(mode=="cancelReleased"||mode=="cancelLoad"?0:1))
           throw new Exception("incorrect capture preflight "+mode);
         if(mode=="recover"&&(!engine.PrepareCapture(pending,retire,load)||attempts!=2||loads!=1||pending.Count!=0))
           throw new Exception("failed reopen after retirement");
         Console.WriteLine("PASS simulated reopen "+mode+" attempts="+attempts+" loads="+loads);
       }finally{lease.ready.Dispose();}
     }
   }
 }
 static void CheckDeferredDeviceClose(){
   foreach(var mode in new[]{"complete","busy","reopen","error","overlap"})
   using(var engine=PreviewOnlyEngine())
   using(var entered=new ManualResetEventSlim())
   using(var resume=new ManualResetEventSlim()){
     var lease=new DeviceLease();
     var pending=new System.Collections.Generic.List<DeviceLease>{lease};
     var signal=lease.ready.SafeWaitHandle;
     int calls=0,loads=0;
     var waits=new System.Collections.Generic.List<int>();
     bool recover=false;
     Func<DeviceLease,bool> retire=item=>{
       if(item!=lease||signal.IsClosed||loads!=0)throw new Exception("duplicate close");
       calls++;
       if(mode=="overlap"){
         entered.Set();
         if(!resume.Wait(3000))throw new TimeoutException("driver blocked");
       }
       if(!recover&&mode=="error")throw new IOException("fake driver");
       if(!recover&&(mode=="busy"||mode=="complete"&&calls<3))return false;
       item.ready.Dispose();return true;
     };
     Func<bool> open=()=>engine.PrepareCapture(pending,retire,()=>{
       if(!signal.IsClosed||pending.Count!=0)throw new Exception("loaded with pending headers");
       loads++;
     });
     var delayed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
     Func<int,Task> wait=ms=>{
       waits.Add(ms);
       return mode=="reopen"||mode=="overlap"?delayed.Task:Task.FromResult(true);
     };
     try{
       var retry=RetryDeviceClose(pending,lease,retire,wait);
       if(mode=="reopen"&&!open())throw new Exception("manual reopen lost");
       delayed.SetResult(true);
       if(mode=="overlap"){
         try{
           if(!entered.Wait(2000))throw new Exception("no driver call");
           try{open();throw new Exception("concurrent close");}
           catch(InvalidOperationException e){if(!e.Message.Contains("仍在关闭"))throw;}
           if(calls!=1||loads!=0||signal.IsClosed)throw new Exception("overlapping driver calls");
         }finally{resume.Set();}
       }
       try{retry.GetAwaiter().GetResult();if(mode=="error")throw new Exception("missing driver error");}
       catch(IOException e){if(mode!="error"||e.Message!="fake driver")throw;}
       int attempts=mode=="busy"?4:mode=="complete"?3:1;
       if(lease.retiring||calls!=attempts||!waits.SequenceEqual(new[]{100,400,1500,5000}.Take(attempts)))
         throw new Exception("wrong retirement schedule "+mode);
       if(mode=="busy"||mode=="error"){
         if(signal.IsClosed||pending.Count!=1)throw new Exception("driver ownership lost");
         recover=true;
       }
       if(loads==0&&!open())throw new Exception("could not reopen");
       if(loads!=1||calls!=attempts+(recover?1:0)||!signal.IsClosed||pending.Count!=0)
         throw new Exception("late cleanup "+mode);
       Console.WriteLine("PASS deferred device close "+mode+" waits="+waits.Count+" attempts="+calls+" loads="+loads);
     }finally{resume.Set();lease.ready.Dispose();}
   }
 }
 static void CheckDeviceRelease(){
   CheckCaptureReopen();
   CheckDeferredDeviceClose();
   int size=Marshal.SizeOf(typeof(Header));
   foreach(string mode in new[]{"open","partial","reset","busy","close","persistent"}){
     var lease=new DeviceLease();
     var signal=lease.ready.SafeWaitHandle;
     lease.opened=mode!="open";
     lease.prepared=mode=="partial"?1:2;
     int freed=0,resets=0,stops=0,closes=0,unprepared=0;
     bool blocked=mode=="persistent";
     try{
       if(lease.opened)for(int i=0;i<2;i++){
         var p=lease.buffers[i]=Marshal.AllocHGlobal(size+deviceBytes);
         Marshal.WriteByte(p,size,47);Marshal.WriteByte(p,size+deviceBytes-1,83);
       }
       var held=lease.buffers[0];
       Func<bool> release=()=>lease.Release(
         h=>++resets==1&&mode=="reset"?1u:0u,
         h=>{stops++;return 0u;},
         (h,p,n)=>{
           unprepared++;
           if(n!=size||Marshal.ReadByte(p,size)!=47||Marshal.ReadByte(p,size+deviceBytes-1)!=83)
             throw new Exception("storage changed before release");
           return p==held&&(blocked||mode=="busy"&&resets==1)?33u:0u;
         },
         h=>++closes==1&&mode=="close"?33u:0u,
         p=>{
           for(int j=0;j<deviceBytes;j++)if(Marshal.ReadByte(p,size+j)!=0)throw new Exception("device samples retained");
           freed++;Marshal.FreeHGlobal(p);
         });
       bool done=release();
       if(blocked){
         if(done||signal.IsClosed||freed!=1||closes!=0||resets!=2||lease.buffers[0]!=held)
           throw new Exception("pending driver storage lost");
         var pending=new System.Collections.Generic.List<DeviceLease>{lease};
         blocked=false;
         RetryDeviceClose(pending,lease,item=>release(),ms=>Task.FromResult(true)).GetAwaiter().GetResult();
         done=pending.Count==0;
       }
       if(!done||!signal.IsClosed||freed!=(mode=="open"?0:2)||stops!=(mode=="reset"?1:0)||
          closes!=(mode=="open"?0:mode=="close"?2:1)||
          unprepared!=(mode=="open"?0:mode=="partial"?1:mode=="busy"?3:mode=="persistent"?4:2))
         throw new Exception("bad device retirement "+mode);
       Console.WriteLine("PASS fake device release "+mode+" freed="+freed+" resets="+resets+" closes="+closes);
     }finally{
       foreach(var p in lease.buffers)if(p!=IntPtr.Zero)Marshal.FreeHGlobal(p);
       lease.ready.Dispose();
     }
   }
 }
 static void CheckDeviceWake(){
   foreach(uint first in new uint[]{0,8,10,11,4,5,7,12}){
     using(var engine=PreviewOnlyEngine())
     using(var ready=new AutoResetEvent(false)){
       engine.deviceReady=ready;
       int calls=0;
       var fmt=new Format{rate=16000,channels=1};
       OpenCapture fake=delegate(out IntPtr handle,uint id,ref Format f,IntPtr callback,IntPtr instance,uint flags){
         bool notify=++calls==1;
         if(id!=0xffffffff||f.rate!=16000||f.channels!=1||instance!=IntPtr.Zero||
           callback!=(notify?ready.SafeWaitHandle.DangerousGetHandle():IntPtr.Zero)||
           flags!=(notify?0x50000u:0u))throw new InvalidOperationException("wrong capture mode");
         uint result=notify?first:0;
         handle=result==0?new IntPtr(121):IntPtr.Zero;
         return result;
       };
       IntPtr mic;
       bool retry=first==8||first==10||first==11;
       bool allowed=first==0||retry;
       try{
         if(!engine.OpenDevice(fake,ready,ref fmt,out mic)||!allowed||mic!=new IntPtr(121))
           throw new InvalidOperationException("unexpected capture open");
       }catch(Exception e){if(allowed||e.Message!="麦克风不可用 · "+first)throw;}
       if(calls!=(retry?2:1))throw new Exception("duplicate capture open");
       engine.deviceReady=null;
     }
   }
   using(var engine=PreviewOnlyEngine())
   using(var ready=new AutoResetEvent(false)){
     engine.deviceReady=ready;
     if(engine.WaitForDevice(ready))throw new Exception("timeout became notification");
     var watch=System.Diagnostics.Stopwatch.StartNew();
     for(int i=0;i<500;i++){
       ready.Set();ready.Set();
       if(!engine.WaitForDevice(ready)||ready.WaitOne(0))throw new Exception("lost or repeated wake");
     }
     Console.WriteLine("PASS 500 pre-signalled device wakes elapsedMs="+watch.ElapsedMilliseconds);
     engine.Stop();
     if(!ready.WaitOne(0)||engine.WaitForDevice(ready))throw new Exception("stop did not wake device");
     ready.Dispose();engine.Stop();engine.deviceReady=null;
   }
   Console.WriteLine("PASS 8 simulated device opens, bounded silent wait, stop and disposed event race");
 }
 static void CheckDeviceCopies(){
   int run=0,waits=0;
   for(int i=1;i<=deviceBuffers+20;i++){
     bool wait=ThrottleEmpty(0,ref run);
     if(wait!=(i>=deviceBuffers))throw new Exception("empty driver throttle "+i);
     if(wait)waits++;
   }
   foreach(int bytes in new[]{2,160,1600}){
     if(ThrottleEmpty(bytes,ref run)||run!=0)throw new Exception("PCM did not reset empty run");
     for(int i=1;i<deviceBuffers;i++)
       if(ThrottleEmpty(0,ref run))throw new Exception("empty burst delayed next PCM");
   }
   Console.WriteLine("PASS empty headers before PCM=79 requestedSleeps=0 continuousEmpty=100 sleeps="+waits);
   foreach(int age in new[]{3200,3201,9000}){
     const int start=int.MaxValue-100;
     int reads=0,decoded=0,failures=0;
     bool probed=false;
     using(var engine=PreviewOnlyEngine()){
       engine.ReadWindow=w=>{probed=true;return null;};
       engine.Failed=e=>failures++;
       // First post-probe check still passes. Advance across tick rollover
       // while acquiring space, immediately before the queue takes ownership.
       using(var queue=new CaptureQueue(engine,()=>{decoded++;engine.Interrupt();},
         ()=>!probed?start:unchecked(start+(++reads==1?3200:age)))){
         var pcm=queue.Rent(1600);pcm[0]=99;
         try{queue.AcceptOwned(pcm,start);}
         catch(InvalidOperationException e){if(age<=3200||!e.Message.Contains("采集中断"))throw;}
         if(age>3200&&(queue.ProcessedFrames!=0||pcm.Any(b=>b!=0)))throw new Exception("expired audio retained");
       }
       if(decoded!=(age==3200?1:0)||failures!=(age==3200?0:1)||engine.Stopped!=(age>3200))
         throw new Exception("late enqueue "+age);
     }
     Console.WriteLine("PASS admission ageMs="+age+" decoded="+decoded+" failed="+failures);
   }
   int size=System.Runtime.InteropServices.Marshal.SizeOf(typeof(Header));
   var p=System.Runtime.InteropServices.Marshal.AllocHGlobal(size+deviceBytes);
   try{
     foreach(int n in new[]{0,2,160,320,800,1600,1602,-2,1,1599}){
       var header=new Header{data=IntPtr.Add(p,size),length=deviceBytes,recorded=unchecked((uint)n),flags=2};
       System.Runtime.InteropServices.Marshal.StructureToPtr(header,p,false);
       if(RecordedBytes(p)!=-1)throw new Exception("unfinished header accepted");
       header.flags|=1;
       System.Runtime.InteropServices.Marshal.StructureToPtr(header,p,false);
       bool valid=n>=0&&n<=deviceBytes&&(n&1)==0;
       try{if(RecordedBytes(p)!=n||!valid)throw new Exception("invalid recorded bytes");}
       catch(InvalidDataException){if(valid)throw;}
     }
     Console.WriteLine("PASS synthetic wave headers waiting, empty, short, full, oversized, negative and incomplete");
   }finally{System.Runtime.InteropServices.Marshal.FreeHGlobal(p);}
   foreach(string mode in new[]{"generation","failure","shutdown"}){
     using(var engine=PreviewOnlyEngine())
     using(var entered=new ManualResetEventSlim())
     using(var release=new ManualResetEventSlim()){
       int seen=0;
       var queue=new CaptureQueue(engine,()=>{
         if(Interlocked.Increment(ref seen)==1){
           entered.Set();
           if(!release.Wait(5000))throw new TimeoutException("held packet");
           if(mode=="failure")throw new IOException("synthetic decoder fault");
         }
         engine.Interrupt(true);
       },()=>0);
       byte[] a=queue.Rent(1600),b=queue.Rent(1600),borrowed=new byte[1600];
       a[0]=19;b[0]=28;borrowed[0]=37;
       bool failed=false;
       try{
         queue.AcceptOwned(a,0);
         if(!entered.Wait(3000))throw new TimeoutException("consumer did not start");
         queue.AcceptOwned(b,0);queue.AcceptPacket(borrowed,0);
         if(mode=="generation"){
           engine.Interrupt(true);
           if(b[0]!=0||queue.ProcessedFrames!=2)throw new Exception("retired samples waited for new input");
           queue.AcceptPacket(borrowed,0);
           if(a[0]!=19||b[0]!=0||borrowed[0]!=37||queue.ProcessedFrames!=2)throw new Exception("early recycle");
         }
         if(mode=="shutdown"){
           engine.Stop();
           if(a[0]!=19||b[0]!=0||borrowed[0]!=37||queue.ProcessedFrames!=2)throw new Exception("late shutdown recycle");
         }
       }finally{
         release.Set();
         try{queue.Dispose();}
         catch(IOException e){if(e.Message!="synthetic decoder fault")throw;failed=true;}
       }
       if(failed!=(mode=="failure")||a[0]!=0||b[0]!=0||borrowed[0]!=37)throw new Exception("ownership lost "+mode);
       Console.WriteLine("PASS owned audio cleared, borrowed audio preserved on "+mode);
     }
   }
   using(var engine=PreviewOnlyEngine())
   using(var queue=new CaptureQueue(engine,null,()=>4000)){
     var held=queue.Rent(320);held[10]=43;
     try{queue.AcceptOwned(held,0);throw new Exception("stale audio accepted");}
     catch(InvalidOperationException){}
     if(held[10]!=0||!engine.Stopped)throw new Exception("aborted enqueue retained audio");
     Console.WriteLine("PASS expired packet erased before enqueue");
   }
 }
 static void CheckStalledRetirement(){
   foreach(int ms in new[]{5,10,25,50})
   foreach(string mode in new[]{"interrupt","stop","disconnect"})
   using(var engine=PreviewOnlyEngine())
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     int seen=0,now=0,count=3200/ms;
     var packets=new byte[count][];
     using(var queue=new CaptureQueue(engine,()=>{
       Interlocked.Increment(ref seen);
       entered.Set();
       if(!release.Wait(5000))throw new TimeoutException("held decode");
       engine.SkipLiveDecoder();
     },()=>now)){
       var active=queue.Rent(ms*32);active[0]=47;
       try{
         queue.AcceptOwned(active,0);
         if(!entered.Wait(3000))throw new TimeoutException("missing decoder");
         for(int i=0;i<count;i++){
           var pcm=packets[i]=queue.Rent(ms*32);
           pcm[0]=51;pcm[pcm.Length-1]=61;
           queue.AcceptOwned(pcm,0);
         }
         if(engine.TryInterrupt(engine.Revision-1,true)||packets[0][0]!=51||queue.ProcessedFrames!=0||
            !engine.CatchingUp)throw new Exception("stale interrupt changed queue");
         if(mode=="disconnect"){now=800;queue.CheckDevice();}
         if(mode=="stop"){engine.Stop();engine.Stop();}
         else{engine.Interrupt(true);engine.Interrupt();}
         if(queue.ProcessedFrames!=count||active[0]!=47||packets.Any(p=>p.Any(b=>b!=0))||
            engine.CatchingUp!=(mode=="disconnect"))throw new Exception("retirement "+mode);
       }finally{release.Set();}
       if(!SpinWait.SpinUntil(()=>queue.ProcessedFrames==count+1,3000)||seen!=1||active[0]!=0)
         throw new Exception("in-flight accounting "+mode);
     }
     if(engine.captureRetired!=null)throw new Exception("disposed queue still subscribed");
     Console.WriteLine("PASS stalled retirement mode="+mode+" packetMs="+ms+" clearedBeforeRelease="+count+" decoderEntries="+seen);
   }
   foreach(bool stop in new[]{false,true})
   using(var engine=PreviewOnlyEngine()){
     engine.SkipLiveDecoder();
     engine.Volume=level=>{if(stop)engine.Stop();else engine.Interrupt(true);};
     engine.Feed(new byte[1600],0,null,0,null,0,0,null,0);
     if(engine.drainQuiet!=0||engine.Stopped!=stop||!stop&&!engine.DiscardAfterEarlyStop)
       throw new Exception("obsolete volume callback entered drain");
   }
   Console.WriteLine("PASS volume callback interruption and stop left quiet tail unchanged");
 }
 static void CheckOwnedStream(){
   using(var engine=PreviewOnlyEngine()){
     int seen=0,submitted=0;
     var sizes=new[]{1600,800,320,160};
     var buffers=new System.Collections.Generic.HashSet<byte[]>();
     // Always stop Feed in its drain path. No sample reaches a decoder.
     engine.Volume=level=>{
       if(level!=((seen%120)+1)/7600f)throw new Exception("reused frame out of order");
       seen++;
     };
     using(var queue=new CaptureQueue(engine,()=>{engine.draining=true;engine.drainQuiet=0;},()=>0)){
       for(int batch=0;batch<6000;batch++){
         for(int i=0;i<6;i++){
           int size=sizes[submitted%sizes.Length];
           var frame=queue.Rent(size);
           if(frame.Length!=size||frame[0]!=0||frame[size-1]!=0)throw new Exception("dirty rented frame");
           buffers.Add(frame);frame[0]=(byte)(submitted%120+1);
           queue.AcceptOwned(frame,0);submitted++;
         }
         var spin=new SpinWait();
         while(queue.ProcessedFrames!=submitted){
           queue.CheckWorker();spin.SpinOnce();
           if(spin.Count>5000)throw new TimeoutException("buffer drain");
         }
       }
       if(seen!=submitted||buffers.Count>8||engine.CatchingUp||engine.Stopped)throw new Exception("unbounded device buffers or lost packet");
       Console.WriteLine("PASS ordered queue frames="+submitted+" uniqueArrays="+buffers.Count+" sizes=4 peakQueuedMs="+engine.PeakQueueMs);
     }
     foreach(var f in buffers)if(!Array.TrueForAll(f,b=>b==0))throw new Exception("device audio retained");
   }
 }
 // Compare managed allocations in the copy, pipe and review paths only.
 // The former implementation is reproduced inline against the same bytes.
 static long MeasureAudioCopies(bool reuse,int frames){
   using(var engine=PreviewOnlyEngine())
   using(var queue=new CaptureQueue(engine))
   using(var stream=new MemoryStream(maxAudio+100))
   using(var writer=new BinaryWriter(stream))
   using(var reader=new BinaryReader(stream))
   using(var sent=new ReplyBuffer())
   using(var received=new ReplyBuffer()){
     byte[] storage=new byte[engine.recent.Length],source=new byte[1600],packed=new byte[deviceBytes+5];
     new Random(9).NextBytes(source);
     const string text="打开设置";
     long start=GC.GetAllocatedBytesForCurrentThread();
     for(int i=0;i<frames;i++){
       byte[] frame=reuse?queue.Rent(1600):new byte[1600];
       Buffer.BlockCopy(source,0,frame,0,1600);engine.RememberAudio(frame);
       stream.SetLength(0);
       if(reuse)WritePacket(writer,frame,packed);
       else{writer.Write((byte)Operation.Packet);writer.Write(frame.Length);writer.Write(frame);}
       stream.Position=0;
       if(reader.ReadByte()!=(byte)Operation.Packet)throw new Exception("bad operation");
       byte[] payload;
       if(reuse){
         if(ReadAudio(reader,storage,maxAudio,out payload)!=1600)throw new Exception("bad packet");
         queue.Return(frame);
       }else payload=reader.ReadBytes(reader.ReadInt32());
       if(payload[10]!=source[10])throw new Exception("payload changed");
       if(reuse)Array.Clear(payload,0,1600);
       stream.SetLength(0);
       if(reuse)sent.WriteAnswer(writer,0,text,0,0);
       else{
         byte[] encoded=wireEncoding.GetBytes(text);
         writer.Write((byte)0);writer.Write(0);writer.Write(0.0);writer.Write(encoded.Length);writer.Write(encoded);
       }
       stream.Position=0;
       int state;
       string answer;
       if(reuse)answer=received.ReadAnswer(reader,Operation.Packet,out state).Text;
       else{
         reader.ReadByte();reader.ReadInt32();reader.ReadDouble();
         answer=wireEncoding.GetString(reader.ReadBytes(reader.ReadInt32()));
       }
       if(answer!=text)throw new Exception("reply changed");
       if(i%60!=59)continue;
       stream.SetLength(0);
       if(reuse)engine.WriteReview(writer,false);
       else{
         var clip=engine.ReviewAudio(false);
         writer.Write(clip.Length);writer.Write(clip);
       }
       stream.Position=0;
       if(reuse){
         if(ReadAudio(reader,storage,storage.Length,out payload)!=storage.Length)throw new Exception("short review");
       }else payload=reader.ReadBytes(reader.ReadInt32());
       if(payload[10]!=source[10])throw new Exception("review changed");
       Array.Clear(payload,0,payload.Length);
     }
     return GC.GetAllocatedBytesForCurrentThread()-start;
   }
 }
 static void CheckActiveDecode(bool polling,bool interrupted,int packetMs){
   using(var engine=PreviewOnlyEngine())
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     int start=int.MaxValue-400,now=unchecked(start+700),alerts=0;
     engine.CaptureSignal=backlog=>{if(backlog)Interlocked.Increment(ref alerts);};
     using(var queue=new CaptureQueue(engine,()=>{
       entered.Set();
       if(!release.Wait(5000))throw new TimeoutException("active decoder barrier");
       engine.draining=true;engine.drainQuiet=0;
     },()=>Volatile.Read(ref now))){
       var packet=new byte[packetMs*32];
       int submitted=1;
       try{
         queue.AcceptPacket(packet,start);
         if(!entered.Wait(3000))throw new TimeoutException("decoder never entered");
         now=unchecked(start+799);
         queue.CheckDevice();
         if(engine.CatchingUp||alerts!=0)throw new Exception("early active decode warning");
         if(interrupted)engine.Interrupt(true);
         now=unchecked(start+800);
         if(polling)queue.CheckDevice();
         else{queue.Accept(packet);submitted++;}
         if(engine.CatchingUp==interrupted||alerts!=(interrupted?0:1))
           throw new Exception("active decode not tracked independently of FIFO");
         queue.CheckDevice();queue.Accept(packet);submitted++;
         if(alerts!=(interrupted?0:1))throw new Exception("old or duplicate active decode warning");
       }finally{
         // The mock has no native recognizer to rebuild. Retire the fresh
         // packets too, after checking the producer's generation guard.
         if(interrupted)engine.Interrupt(true);
         release.Set();
       }
       var spin=new SpinWait();
       while(queue.ProcessedFrames!=submitted){
         queue.CheckWorker();spin.SpinOnce();
         if(spin.Count>3000)throw new TimeoutException("active decoder recovery");
       }
       if(engine.CatchingUp||engine.Stopped||engine.BacklogEpoch!=(interrupted?0:1))
         throw new Exception("decoder did not recover on fresh tail");
       Console.WriteLine("PASS active decode wrap packetMs="+packetMs+" poll="+polling+" interrupted="+interrupted+" alerts="+alerts);
     }
   }
 }
 static void CheckSegmentDeadline(){
   int cases=0;
   foreach(int ms in new[]{10,20,50})
   foreach(string point in new[]{"first","debounce","middle","repeat","quiet","clean"}){
     using(var engine=PreviewOnlyEngine()){
       int stamp=engine.Revision,late=0;
       var delivered=new System.Collections.Generic.List<string>();
       engine.Immediate=s=>s=="停止"||s=="暂停"||s=="关闭麦克风";
       engine.Transcript=(s,final,ticket)=>{if(!final||ticket!=engine.Revision)throw new Exception("wrong ticket");delivered.Add(s);};
       engine.DelayedReview=ticket=>late++;
       if(point=="first"||point=="quiet"||point=="clean")engine.BeginBacklog();
       if(point=="clean")engine.CatchingUp=false;
       if(point=="quiet"){
         if(!engine.NewSegment(ref stamp,10,11,engine.BacklogEpoch,engine.CatchingUp))throw new Exception("quiet bind");
         engine.CatchingUp=false;
       }else{
         var burst=new Activity();
         bool began=false;
         for(int offset=0;offset<100;offset+=ms){
           began=burst.Update(1800,ms*16,3,null,10,11,engine.BacklogEpoch,engine.CatchingUp);
           if(offset==0){
             if(point=="debounce")engine.BeginBacklog();
             engine.CatchingUp=false;
           }
         }
         if(!began||!engine.NewSegment(ref stamp,burst.StartRequest,burst.StartInput,burst.StartEpoch,burst.StartDelayed))
           throw new Exception("missed activity onset");
         if(point=="middle"||point=="repeat"){engine.BeginBacklog();engine.CatchingUp=false;}
         if(point=="repeat"&&!engine.NewSegment(ref stamp,12,13))throw new Exception("repeated onset");
       }
       bool expired=point!="clean";
       if(engine.SegmentDelayed(stamp)!=expired||engine.InputAt(stamp)!=11)throw new Exception("wrong segment age "+point);
       engine.FinishSegment("打开浏览器",stamp);
       foreach(string control in new[]{"停止","暂停","关闭麦克风"})engine.FinishSegment(control,stamp);
       if(late!=(expired?1:0)||String.Join("|",delivered)!=(expired?"":"打开浏览器|")+"停止|暂停|关闭麦克风")
         throw new Exception("late launch or lost control "+point);
       engine.atBoundary=true;
       if(!engine.NewSegment(ref stamp,20,21)||engine.SegmentDelayed(stamp)||engine.InputAt(stamp)!=21)
         throw new Exception("fresh phrase inherited backlog");
       engine.FinishSegment("新内容",stamp);
       if(delivered.Last()!="新内容")throw new Exception("fresh delivery");
       engine.BeginBacklog();engine.CatchingUp=false;engine.Interrupt(true);
       if(engine.SegmentDelayed(engine.Revision))throw new Exception("manual retirement retained backlog");
       cases++;
     }
   }
   Console.WriteLine("PASS segment backlog cases="+cases+" packetMs=10/20/50 first, debounce, middle, repeat, quiet, clean; controls and fresh boundaries preserved");
 }
 sealed class ReviewWriter:StringWriter {
   internal Action block;
   public override void Write(char[] value,int offset,int count){
     if(block!=null)block();
     base.Write(value,offset,count);
   }
 }
 sealed class ReviewReader:StringReader {
   internal Action block;
   internal ReviewReader(string value):base(value){}
   public override int Read(){if(block!=null)block();block=null;return base.Read();}
 }
 sealed class SimulatedPipe:MemoryStream {
   internal bool broken;
   protected override void Dispose(bool disposing){
     base.Dispose(disposing);
     if(disposing&&broken)throw new IOException("simulated pipe close failure");
   }
 }
 static void CheckDecoderShutdown(){
   foreach(bool brokenInput in new[]{false,true})
   foreach(bool brokenOutput in new[]{false,true}){
     var input=new SimulatedPipe{broken=brokenInput};
     var output=new SimulatedPipe{broken=brokenOutput};
     var writer=new StreamWriter(input);
     writer.Write("unfinished");
     CloseReviewPipes(writer.BaseStream,new StreamReader(output));
     if(input.CanWrite||output.CanRead||input.ToArray().Length!=0)throw new Exception("review pipe leaked or flushed");
   }
   Console.WriteLine("PASS review pipe close failures=4 combinations, incomplete line discarded");
   foreach(bool review in new[]{false,true})
   foreach(string mode in new[]{"race","exited","retry","denied","hung"}){
     int grace=review?500:1500,budget=review?500:1000,elapsed=0,calls=0;
     string outcome="";
     try{
       bool forced=FinishDecoder(ms=>{
         elapsed+=ms;
         return calls!=0&&(mode=="race"||mode=="exited"||mode=="retry"&&calls==3);
       },()=>{
         calls++;
         if(mode=="race")throw new InvalidOperationException();
         if(calls<3||mode=="denied")throw new System.ComponentModel.Win32Exception(5);
       },grace,budget);
       outcome=forced?"retry":mode=="race"?"race":"exited";
     }catch(System.ComponentModel.Win32Exception e){if(e.NativeErrorCode!=5)throw;outcome="denied";}
     catch(TimeoutException){outcome="hung";}
     int expected=mode=="race"||mode=="exited"?1:mode=="denied"&&!review?4:3;
     if(outcome!=mode||calls!=expected||elapsed!=grace+(mode=="exited"?100:budget))
       throw new Exception("shutdown "+mode+" "+outcome+" "+calls+" "+elapsed);
     Console.WriteLine("PASS shutdown review="+review+" mode="+mode+" attempts="+calls+" waitBudgetUsedMs="+elapsed);
   }
 }
 static void CheckPipeDeadlines(){
   CheckDecoderShutdown();
   int begin=Int32.MaxValue-80;
   foreach(var op in new[]{Operation.Startup,Operation.Packet,Operation.SecondPass})
   foreach(int firstPoll in new[]{99,399,400,950}){
     using(var engine=PreviewOnlyEngine()){
       int attempts=0;
       using(var guard=new PipeDeadline(engine,()=>attempts++,false)){
         guard.Begin(op,op==Operation.Startup?30000:3200,begin);
         int stop=unchecked(begin+50);
         engine.StopAt(stop);engine.StopAt(unchecked(stop+75));
         guard.Check(unchecked(stop+firstPoll));
         if(attempts!=(firstPoll>=400?1:0))throw new Exception("wrong first poll "+firstPoll);
         guard.Check(unchecked(stop+Math.Max(firstPoll,400)));
         if(attempts!=1)throw new Exception("stop grace restarted "+op);
         guard.End(unchecked(stop+1000));
       }
     }
   }
   Console.WriteLine("PASS 12 simulated delayed watchdog checks firstPollMs=99/399/400/950 graceFromFirstStopMs=400");
   using(var engine=PreviewOnlyEngine())
   using(var ready=new AutoResetEvent(false)){
     engine.deviceReady=ready;
     Task closing;
     lock(engine.reviewLock){
       closing=Task.Run(()=>engine.Stop());
       if(!ready.WaitOne(3000)||!engine.Stopped||closing.IsCompleted)
         throw new Exception("capture wake blocked by pending review");
     }
     if(!closing.Wait(3000))throw new Exception("stop did not complete");
     engine.deviceReady=null;
     Console.WriteLine("PASS capture wake precedes pending review cleanup");
   }
   foreach(bool stop in new[]{false,true})using(var engine=PreviewOnlyEngine()){
     int attempts=0;
     using(var guard=new PipeDeadline(engine,()=>{if(++attempts<3)throw new IOException("transient");},false)){
       guard.Begin(Operation.Packet,3200,begin);
       if(stop)engine.StopAt(begin);
       int due=unchecked(begin+(stop?400:3200));
       guard.Check(begin);guard.Check(due-1);
       if(attempts!=0)throw new Exception("premature pipe cancellation");
       foreach(int ms in new[]{0,1,99,100,199,299,300,301,900})guard.Check(due+ms);
       if(attempts!=3)throw new Exception("watchdog retry count "+attempts);
       try{
         guard.End(due+950);
         if(!stop)throw new Exception("late packet accepted");
       }catch(TimeoutException ex){
         if(stop||(uint)ex.Data["expiredMs"]!=3200||(uint)ex.Data["requestMs"]!=4150||
            (string)ex.Data["deadlineSource"]!="watchdog")throw;
       }
       guard.Check(due+2000);
       if(attempts!=3)throw new Exception("late abort after return");
     }
   }
   using(var engine=PreviewOnlyEngine())
   using(var guard=new PipeDeadline(engine,()=>{throw new Exception("unexpected abort");},false)){
     guard.Begin(Operation.Reset,300,0);guard.End(299);
     guard.Begin(Operation.Final,300,300);
     try{guard.End(600);throw new Exception("late synchronous return");}
     catch(TimeoutException ex){if((string)ex.Data["deadlineSource"]!="return")throw;}
   }
   string line=Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("修正"))+"\r\n";
   foreach(bool write in new[]{true,false})using(var engine=PreviewOnlyEngine())
   using(var wait=new ManualResetEventSlim())
   using(var input=new ReviewWriter())
   using(var output=new ReviewReader(line)){
     int attempts=0;
     Action block=()=>{if(!wait.Wait(3000))throw new IOException("watchdog did not interrupt");};
     input.block=()=>{if(write)block();};
     if(!write)output.block=block;
     try{
       engine.ExchangeReview(new byte[8],"原文",input,output,()=>{
         if(++attempts==1)throw new IOException("simulated abort failure");
         wait.Set();
       },120);
       throw new Exception("stalled review accepted");
     }catch(TimeoutException ex){
       if(attempts!=2||(string)ex.Data["operation"]!="SecondPass")throw;
     }
   }
   using(var engine=PreviewOnlyEngine()){
     Func<string,string> read=reply=>engine.ExchangeReview(new byte[4],"原文",TextWriter.Null,new StringReader(reply),()=>{});
     if(read(line)!="修正"||read("\n")!="原文")throw new Exception("review framing");
     try{read(line.Trim());throw new Exception("partial response");}catch(EndOfStreamException){}
     try{read(new string('A',16385)+"\n");throw new Exception("oversized response");}catch(InvalidDataException){}
     try{read("/w==\n");throw new Exception("malformed UTF8");}catch(System.Text.DecoderFallbackException){}
   }
   Console.WriteLine("PASS pipe deadlines: wrap, shutdown, retry spacing, late return, blocked write/read, EOF, length and UTF8");
 }
 static void CheckReviewFraming(){
   using(var engine=PreviewOnlyEngine()){
     var random=new Random(1729);
     foreach(int size in new[]{0,2,4,6,12286,12288,12290,24576,960000,1120000}){
       var pcm=new byte[size+64];random.NextBytes(pcm);
       using(var output=new StringWriter()){
         var first=engine.ExchangeReview(pcm,"原文",output,new StringReader("\n"),()=>{},length:size);
         if(output.ToString()!=Convert.ToBase64String(pcm,0,size)+output.NewLine||first!="原文"||
            engine.reviewBuffer.Any(ch=>ch!=0))throw new Exception("review frame "+size);
       }
     }
     var big=new byte[1120000];random.NextBytes(big);
     long start=GC.GetAllocatedBytesForCurrentThread();
     TextWriter.Null.WriteLine(Convert.ToBase64String(big));
     long legacy=GC.GetAllocatedBytesForCurrentThread()-start;
     start=GC.GetAllocatedBytesForCurrentThread();
     engine.ExchangeReview(big,"原文",TextWriter.Null,new StringReader("\n"),()=>{});
     long current=GC.GetAllocatedBytesForCurrentThread()-start;
     if(legacy<2900000||current>legacy/10)throw new Exception("review line allocation");
     Console.WriteLine("PASS 10 equivalent review frames; 35s thread allocations oldEncodingBytes="+legacy+" newExchangeBytes="+current);
   }
   foreach(var cause in new[]{"write","read","stopWrite","stopRead","invalid"})
   using(var engine=PreviewOnlyEngine())
   using(var output=new ReviewWriter())
   using(var input=new ReviewReader(cause=="invalid"?"!!!!\n":"5aW9\n")){
     int aborts=0;
     output.block=()=>{if(cause=="write")throw new IOException();if(cause=="stopWrite")engine.Stop();};
     input.block=()=>{if(cause=="read")throw new IOException();if(cause=="stopRead")engine.Stop();};
     bool rejected=false;
     try{engine.ExchangeReview(new byte[32000],"旧文本",output,input,()=>aborts++);}
     catch(IOException){rejected=cause=="write"||cause=="read";}
     catch(OperationCanceledException){rejected=cause.StartsWith("stop")&&aborts==1;}
     catch(FormatException){rejected=cause=="invalid";}
     if(!rejected||engine.reviewBuffer.Any(ch=>ch!=0)||cause=="stopWrite"&&output.GetStringBuilder().Length!=reviewChars)
       throw new Exception("review interruption "+cause);
   }
   Console.WriteLine("PASS review write/read failures, stop on both sides, invalid reply and zeroed scratch");
 }
 static void CheckReviewOwnership(){
   foreach(string mode in new[]{"reply","writeFailure","readFailure","cancel"})
   using(var engine=PreviewOnlyEngine())
   using(var writer=new ReviewWriter())
   using(var reader=new ReviewReader("\n")){
     byte[] pcm=new byte[96000];pcm[0]=17;pcm[95999]=99;
     engine.AppendUtterance(pcm);
     var work=new ReviewWork{sentence=engine.TakeSentence()};
     var bytes=work.sentence.GetBuffer();
     writer.block=()=>{
       if(work.sentence==null||bytes[0]!=17||bytes[95999]!=99)throw new Exception("early release during write");
       if(mode=="writeFailure")throw new IOException("mock write");
     };
     bool read=false;
     reader.block=()=>{
       read=true;
       if(work.sentence!=null||bytes.Any(b=>b!=0))throw new Exception("PCM held during reply");
       engine.ReturnSentence(engine.TakeSentence());
       if(engine.utterance.GetBuffer()!=bytes)throw new Exception("sentence not reusable");
       engine.AppendUtterance(new byte[]{47,53});
       if(mode=="readFailure")throw new IOException("mock read");
       if(mode=="cancel")engine.Stop();
     };
     try{
       engine.ExchangeReview(bytes,"original",writer,reader,()=>{},work:work);
       if(mode!="reply")throw new Exception("missing simulated failure");
     }catch(IOException e){
       if(!(mode=="readFailure"&&e.Message=="mock read"||mode=="writeFailure"&&e.Message=="mock write"))throw;
     }catch(OperationCanceledException){if(mode!="cancel")throw;}
     if(work.sentence!=null||read!=(mode!="writeFailure"))throw new Exception("review ownership "+mode);
     engine.ReleaseReviewAudio(work);
     if(read?bytes[0]!=47||bytes[1]!=53:bytes.Any(b=>b!=0))throw new Exception("review cleanup "+mode);
     engine.Dispose();
     if(bytes.Any(b=>b!=0)||engine.utterance.Capacity!=0||engine.reviewBuffer!=null)throw new Exception("retired storage");
     Console.WriteLine("PASS sentence released after write "+mode);
   }
   using(var engine=PreviewOnlyEngine()){
     var data=new byte[96000];data[0]=17;data[data.Length-1]=99;
     for(int i=0;i<2;i++){
       engine.AppendUtterance(data);
       engine.ReturnSentence(engine.TakeSentence());
     }
     long start=GC.GetAllocatedBytesForCurrentThread();
     for(int i=0;i<256;i++){
       engine.AppendUtterance(data);
       var copy=engine.utterance.ToArray();
       Array.Clear(copy,0,copy.Length);engine.ClearUtterance();
     }
     long legacy=GC.GetAllocatedBytesForCurrentThread()-start;
     start=GC.GetAllocatedBytesForCurrentThread();
     for(int i=0;i<256;i++){
       engine.AppendUtterance(data);
       var sentence=engine.TakeSentence();
       var bytes=sentence.GetBuffer();
       if(sentence==engine.utterance||sentence.Length!=96000||bytes[0]!=17||bytes[95999]!=99)
         throw new Exception("sentence transfer");
       engine.ReturnSentence(sentence);
       if(bytes[0]!=0||bytes[95999]!=0||sentence.Length!=0)throw new Exception("sentence reuse");
     }
     long reused=GC.GetAllocatedBytesForCurrentThread()-start;
     if(legacy<24576000||reused>=legacy/10)throw new Exception("sentence allocation");
     Console.WriteLine("PASS transfer only 256 x 3s thread allocations legacyBytes="+legacy+" reusedBytes="+reused);
     engine.Transcript=(s,f,id)=>{};
     engine.Immediate=s=>true;
     engine.AppendUtterance(data);
     var current=engine.utterance;
     engine.FinishSegment("停止",engine.Revision,true);
     if(engine.utterance!=current||engine.workerActive)throw new Exception("stop transferred PCM");
   }
   using(var engine=PreviewOnlyEngine()){
     var block=new byte[1600];new Random(123).NextBytes(block);
     for(int i=0;i<700;i++){
       var prior=engine.utterance.GetBuffer();
       engine.AppendUtterance(block);
       if(prior!=engine.utterance.GetBuffer()&&prior.Any(b=>b!=0))throw new Exception("discarded sentence retained");
     }
     var buffer=engine.utterance.GetBuffer();
     if(buffer.Length>1121600)throw new Exception("oversized sentence buffer");
     var last=new byte[1600];new Random(321).NextBytes(last);
     engine.AppendUtterance(last);
     if(buffer!=engine.utterance.GetBuffer()||engine.utterance.Length!=960000||
        !buffer.Take(1600).SequenceEqual(block)||!buffer.Skip(958400).Take(1600).SequenceEqual(last)||
        Array.FindIndex(buffer,960000,b=>b!=0)>=0)throw new Exception("rolling audio changed or retained old tail");
     engine.ClearUtterance();
     if(buffer.Any(b=>b!=0)||engine.utterance.Position!=0)throw new Exception("retained sentence bytes");
   }
   foreach(string change in new[]{"replace","interrupt","stop","fail","boundary"})
   using(var engine=PreviewOnlyEngine())
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     int stamp=engine.Revision,delivered=0,errors=0;
     byte[] active=null,queued=null,newest=null;
     engine.Transcript=(s,f,id)=>delivered++;
     engine.Failed=e=>errors++;
     engine.ReviewReady=()=>{
       entered.Set();if(!release.Wait(3000))throw new TimeoutException();
       if(change=="fail")throw new IOException("simulated review failure");
     };
     try{
       engine.AppendUtterance(new byte[]{1,2});active=engine.utterance.GetBuffer();
       engine.FinishSegment("一",stamp,true);
       if(!entered.Wait(2000))throw new Exception("missing review worker");
       if(active[0]!=0)throw new Exception("audio retained during review callback");
       engine.AppendUtterance(new byte[]{3,4});queued=engine.utterance.GetBuffer();
       engine.FinishSegment("二",stamp,true);
       engine.AppendUtterance(new byte[]{5,6});newest=engine.utterance.GetBuffer();
       engine.FinishSegment("三",stamp,true);
       if(queued[0]!=0||active!=newest||newest[0]!=5)throw new Exception("review ownership");
       if(change=="stop")engine.Stop();
       if(change=="interrupt")engine.Interrupt();
       if(change=="boundary"){engine.atBoundary=true;engine.NewSegment(ref stamp,0);}
       if(change!="replace"&&change!="fail"&&newest[0]!=0)throw new Exception("queued audio retained "+change);
     }finally{release.Set();}
     if(!engine.ReviewsDone().Wait(2500)||engine.workerActive||engine.pendingReview!=null||
        active.Concat(queued).Concat(newest).Any(b=>b!=0)||errors!=(change=="fail"?1:0)||delivered!=(change=="replace"?2:0))
       throw new Exception("review teardown "+change+" "+delivered);
   }
   Console.WriteLine("PASS 35s in-place roll to 30s, cleared tail and 5 queued review ownership cases");
 }
 static void CheckBufferRotation(){
   using(var engine=PreviewOnlyEngine())
   using(var queue=new CaptureQueue(engine)){
     for(int i=0;i<8;i++)queue.Return(new byte[1600]);
     int[] sizes={160,320,640,800};
     byte[][] warm=new byte[4][];
     var legacy=new byte[8][];
     for(int i=0;i<8;i++)legacy[i]=new byte[1600];
     int misses=0;
     for(int i=0;i<36004;i++){
       int slot=i%4,size=sizes[slot];
       if(legacy[0].Length!=size){
         legacy[0]=new byte[size];
         if(i>=4)misses++;
       }
       var frame=queue.Rent(size);
       if(i<4)warm[slot]=frame;
       if(frame!=warm[slot]||frame.Length!=size||frame[size-1]!=0)
         throw new Exception("mixed packet reuse failed at "+i);
       frame[size-1]=1;
       queue.Return(frame);
     }
     Console.WriteLine("PASS synthetic pool rotation after warmup packets=36000 legacyMisses="+misses+" currentMisses=0");
   }
 }
 static double OriginalLevel(byte[] samples,out int peak){
   peak=0;double power=0;
   for(int j=0;j+1<samples.Length;j+=2){
     int value=BitConverter.ToInt16(samples,j);
     peak=Math.Max(peak,Math.Abs(value));
     power+=value*value;
   }
   return Math.Sqrt(power/Math.Max(1,samples.Length/2));
 }
 static void CheckPacketLevels(){
   var rng=new Random(385);
   int expected,actual;
   var pair=new byte[2];
   for(int i=0;i<=65535;i++){
     pair[0]=(byte)(i&255);pair[1]=(byte)(i>>8);
     if(OriginalLevel(pair,out expected)!=PacketLevel(pair,out actual)||expected!=actual)
       throw new Exception("signed sample "+i);
   }
   for(int length=0;length<=deviceBytes;length++){
     var bytes=new byte[length];rng.NextBytes(bytes);
     if(OriginalLevel(bytes,out expected)!=PacketLevel(bytes,out actual)||actual!=expected)
       throw new Exception("packet level length "+length);
   }
   var largest=Enumerable.Repeat((byte)128,maxAudio).ToArray();
   for(int i=0;i<largest.Length;i+=2)largest[i]=0;
   if(PacketLevel(largest,out actual)!=32768||actual!=32768)throw new Exception("peak overflow");
   var samples=new byte[deviceBytes];rng.NextBytes(samples);
   double sum=0;
   foreach(bool optimized in new[]{false,true,true,false}){
     var watch=System.Diagnostics.Stopwatch.StartNew();
     double total=0;
     for(int i=0;i<24000;i++){
       samples[0]=(byte)(i&255);
       total+=(optimized?PacketLevel(samples,out actual):OriginalLevel(samples,out actual))+actual;
     }
     watch.Stop();
     if(sum!=0&&total!=sum)throw new Exception("RMS drift");
     sum=total;
     Console.WriteLine("levels optimized="+optimized+" frames=24000 samples=800 ms="+watch.Elapsed.TotalMilliseconds.ToString("F3"));
   }
   Console.WriteLine("PASS PCM16 levels signed=65536 lengths=0..1600 maxAudio="+maxAudio);
 }
 static void CheckFilterOwnership(){
   foreach(bool fail in new[]{false,true}){
     using(var engine=PreviewOnlyEngine())
     using(var sink=new SplitPipe{fail=fail})
     using(var input=new BinaryWriter(sink))
     using(var source=new MemoryStream())
     using(var output=new BinaryReader(source))
     using(var reply=new BinaryWriter(source))
     using(var buffer=new ReplyBuffer()){
       engine.workerDecoder=new DecoderClient(engine,input,output);
       buffer.WriteAnswer(reply,0,"",0,1);source.Position=0;
       var raw=Enumerable.Repeat((byte)1,deviceBytes).ToArray();
       for(int i=0;i<8;i++)engine.speechFilter.Apply(raw,257,257);
       var scratch=engine.speechFilter.Apply(raw,257,257);
       if(scratch==raw||!scratch.Any(x=>x!=0))throw new Exception("empty filter fixture");
       try{engine.Feed(raw);if(fail)throw new Exception("missing simulated pipe fault");}
       catch(IOException){if(!fail)throw;}
       if(sink.writes!=1||scratch.Any(x=>x!=0)||raw.Any(x=>x!=1))
         throw new Exception("filtered samples survived synchronous decode "+fail);
     }
   }
   Console.WriteLine("PASS filtered PCM cleared on reply and pipe failure, original samples intact");
 }
 public static void CheckAudioBuffers(){
   using(var engine=PreviewOnlyEngine()){
     var queue=new CaptureQueue(engine,null,()=>50);
     int windows=0;
     engine.ReadWindow=prior=>{windows++;engine.Interrupt();return null;};
     var pcm=queue.Rent(640);pcm[1]=27;
     queue.AcceptOwned(pcm,50);
     if(queue.ProcessedFrames!=1||pcm.Any(b=>b!=0)||windows!=1)throw new Exception("interrupted submission retained PCM");
     var late=queue.Rent(640);late[0]=19;
     var borrowed=new byte[]{13,0};
     engine.Stop();queue.AcceptPacket(borrowed,50);
     if(queue.ProcessedFrames!=2||borrowed[0]!=13)throw new Exception("borrowed frame changed");
     queue.Dispose();
     try{queue.AcceptOwned(late,50);throw new Exception("accepted after close");}catch(ObjectDisposedException){}
     try{queue.Rent(640);throw new Exception("rented after close");}catch(ObjectDisposedException){}
     if(windows!=1||queue.ProcessedFrames!=2||late.Any(b=>b!=0)||engine.captureRetired!=null)
       throw new Exception("late capture changed retired queue");
     Console.WriteLine("PASS closed queue rejects late frames, erases owned input, preserves borrowed input and retires callbacks");
   }
   CheckPacketLevels();CheckFilterOwnership();
   CheckBufferRotation();
   CheckStalledRetirement();
   CheckPipeDeadlines();CheckReviewFraming();CheckReviewOwnership();
   CheckSegmentDeadline();
   foreach(int ms in new[]{10,20,50})
     foreach(bool polling in new[]{true,false})
       foreach(bool interrupted in new[]{true,false})CheckActiveDecode(polling,interrupted,ms);
   CheckPortableReview();
   CheckDeviceRelease();CheckDeviceWake();CheckDeviceCopies();CheckOwnedStream();CheckAudioPipe();
   MeasureAudioCopies(false,120);MeasureAudioCopies(true,120);
   const int packets=36000;
   long old=MeasureAudioCopies(false,packets),current=MeasureAudioCopies(true,packets);
   Console.WriteLine("allocation threadOnly=true packets="+packets+" reviews="+packets/60+" legacyBytes="+old+" reusedBytes="+current);
   if(old<200000000||current>=old/10)throw new Exception("unexpected managed allocation volume");
 }
 internal void SimulateQueuedUncertain(string word){
   int stamp=Revision;
   MarkUncertainEndpoint(stamp,true);
   Uncertain(word,stamp);
   atBoundary=true;
 }
 internal bool DiscardAfterEarlyStop{get{return resetRequested==InputReset.DiscardTail;}}
 internal void SkipLiveDecoder(){draining=true;drainQuiet=0;}
 sealed partial class CaptureThread {
   internal static void WaitForIdle(){
     if(!SpinWait.SpinUntil(()=>{lock(gate)return idle!=null;},2000))
       throw new TimeoutException("missing idle voice thread");
   }
 }
 [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
 static WeakReference[] QueueLifetime(AsyncLocal<object> context,bool fault,bool suppressed,out Thread observed){
   Thread worker=null;
   var marker=new object();
   var owner=PreviewOnlyEngine();
   CaptureQueue queue=null;
   byte[] pcm=null;
   int callbacks=0,errors=0;
   var failure=new IOException("synthetic queue failure");
   owner.Failed=ex=>{if(ex!=failure)throw new Exception("wrong worker fault");errors++;};
   Action consume=()=>{
     worker=Thread.CurrentThread;
     if(!worker.IsBackground||worker.IsThreadPoolThread||context.Value!=(suppressed?null:marker))
       throw new Exception("unexpected worker context");
     context.Value=new object();
     if(++callbacks!=1)throw new Exception("old callback reused");
     if(fault)throw failure;
     owner.SkipLiveDecoder();
   };
   context.Value=marker;
   try{
     if(suppressed){using(ExecutionContext.SuppressFlow())queue=new CaptureQueue(owner,consume);}
     else queue=new CaptureQueue(owner,consume);
     using(queue){
       if(!queue.PrepareDevice())throw new Exception("worker unavailable");
       pcm=queue.Rent(640);pcm[0]=111;
       queue.AcceptOwned(pcm,Environment.TickCount);
     }
     if(fault)throw new Exception("missing worker exception");
   }catch(IOException e){if(!fault||failure!=e)throw;}
   finally{owner.Dispose();}
   if(context.Value!=marker||pcm.Any(v=>v!=0)||callbacks!=1||errors!=(fault?1:0)||owner.captureRetired!=null)
     throw new Exception("worker state outlived session");
   context.Value=null;
   observed=worker;
   return new[]{new WeakReference(owner),new WeakReference(queue),new WeakReference(marker),
     new WeakReference(consume),new WeakReference(pcm)};
 }
 public static void CheckVoiceThreads(){
   var context=new AsyncLocal<object>();
   Thread first,other;
   var refs=QueueLifetime(context,false,false,out first);
   CaptureThread.WaitForIdle();
   // Only this reachability check forces GC. Do not use its memory figures
   // to estimate steady-state cost or the number of handles in production.
   GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
   if(!first.IsAlive||refs.Any(w=>w.IsAlive))
     throw new Exception("idle worker retained session "+String.Join(",",refs.Select(w=>w.IsAlive.ToString())));
   Console.WriteLine("PASS idle worker releases engine, FIFO, caller context, callback and PCM after explicit test GC");
   for(int i=0;i<32;i++){
     CaptureThread.WaitForIdle();
     QueueLifetime(context,i%4==0,false,out other);
     if(first!=other)throw new Exception("idle worker missed reopen "+i);
   }
   QueueLifetime(context,false,true,out other);
   CaptureThread.WaitForIdle();
   if(first==other||!other.Join(2000))throw new Exception("suppressed context retained");
   Console.WriteLine("PASS 32 sequential reopens, 8 propagated failures, fresh contexts and suppressed-flow teardown");
   using(var engine=PreviewOnlyEngine())
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     Thread occupied=null;
     using(var queue=new CaptureQueue(engine,()=>{
       occupied=Thread.CurrentThread;entered.Set();
       if(!release.Wait(5000))throw new TimeoutException("blocked worker");
       engine.SkipLiveDecoder();
     })){
       try{
         queue.Accept(new byte[640]);
         if(!entered.Wait(2000)||occupied!=first)throw new Exception("worker not started");
         QueueLifetime(context,false,false,out other);
         CaptureThread.WaitForIdle();
         if(other==first)throw new Exception("blocked worker reused");
         engine.Stop();
       }finally{release.Set();}
     }
   }
   if(!first.Join(2000))throw new Exception("surplus worker did not retire");
   Console.WriteLine("PASS independent capture while decoder blocked, surplus worker retired");
   var wait=System.Diagnostics.Stopwatch.StartNew();
   if(!other.Join(12500))throw new Exception("idle worker did not retire");
   Thread reopened;
   QueueLifetime(context,false,false,out reopened);
   if(reopened==other||reopened==first)throw new Exception("expired worker reused");
   Console.WriteLine("PASS idle worker retired waitMs="+wait.ElapsedMilliseconds+" next capture started");
 }
 internal static void CheckQueuedRetry(){
   // Hold the decoder immediately before Feed or just inside it. Volume
   // runs after the generation guard. Use the quiet drain instead of a
   // recognizer, with a unique peak to identify every synthetic packet.
   int runs=0,kept=0,baselineLost=0,stopped=0;
   foreach(int ms in new[]{10,20,50})
   foreach(bool inside in new[]{false,true})
   foreach(string mode in new[]{"reset","keep","manual","discard"})
   using(var engine=PreviewOnlyEngine())
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     int count=200/ms,seen=0,onsets=0;
     engine.draining=true;
     engine.revision=int.MaxValue;
     int stamp=engine.Revision,gen=engine.captureGeneration;
     engine.atBoundary=true;
     engine.MarkUncertainEndpoint(stamp,mode!="reset");
     engine.CaptureSignal=b=>{if(b)throw new Exception("unexpected delay");onsets++;};
     Action hold=()=>{
       entered.Set();
       if(!release.Wait(4000))throw new TimeoutException("retry barrier");
     };
     engine.Volume=level=>{
       if((int)Math.Round(level*7600)!=1500+seen)throw new Exception("reordered PCM");
       if(++seen==1&&inside)hold();
     };
     using(var queue=new CaptureQueue(engine,()=>{if(!inside&&seen==0)hold();},()=>0)){
       try{
         for(int i=0;i<count;i++){
           var pcm=new byte[ms*32];
           for(int j=0;j<pcm.Length;j+=2){pcm[j]=(byte)((1500+i)&255);pcm[j+1]=(byte)((1500+i)>>8);}
           queue.Accept(pcm);
           if(i==0&&!entered.Wait(3000))throw new TimeoutException("missing retry packet");
         }
         bool retained;
         if(!engine.CloseUncertain(stamp,out retained)||retained!=(mode!="reset")||
            engine.CloseUncertain(stamp)||engine.CurrentTranscript(stamp)||onsets!=1)
           throw new Exception("review ownership "+mode);
         if(mode=="manual"||mode=="discard")engine.Interrupt(mode=="discard");
         if(engine.SameCapture(gen)!=(mode=="keep"))throw new Exception("wrong generation "+mode);
       }finally{release.Set();}
     }
     int before=inside?1:0;
     if(seen!=(mode=="keep"?count:before))throw new Exception("packet count "+mode+" "+seen);
     if(mode=="keep"){
       if(engine.resetRequested!=InputReset.None)throw new Exception("unnecessary reset");
       int next=engine.Revision;
       if(!engine.NewSegment(ref next,73)||next!=int.MinValue||!engine.CurrentTranscript(next)||
          engine.CurrentTranscript(stamp)||engine.segmentRequest!=73||engine.CloseUncertain(stamp))
         throw new Exception("next request not isolated");
       kept+=seen;
     }else if(mode=="reset")baselineLost+=count-seen;
     else{
       if(engine.resetRequested!=(mode=="discard"?InputReset.DiscardTail:InputReset.Rebuild))
         throw new Exception("manual interruption downgraded");
       stopped+=count-seen;
     }
     runs++;
   }
   Console.WriteLine("PASS queued retry runs="+runs+" ms=10/20/50 resetSkipped="+baselineLost+
     " retained="+kept+" manuallyInvalidated="+stopped+" ordered, one onset, revision wrap");
 }
 internal static void CheckRetryReset(){
   using(var e=new Offline()){
     e.MarkUncertainEndpoint(0);
     e.Started=stamp=>{if(stamp!=1)throw new Exception("unexpected new segment");};
     e.SimulateBoundary();
     if(e.CloseUncertain(0)||!e.CloseUncertain(e.Revision)||e.resetRequested!=InputReset.Rebuild)
       throw new Exception("a new segment inherited a completed final");
     Console.WriteLine("OK completed endpoint expires across segment change");
   }
   foreach(string mode in new[]{"natural","missing","late","busy","manual","discard","stale","discardTwice","wrap",
        "zero","shortZeros","excess","tinyThenZero","recovered"}){
     using(var e=new Offline()){
       if(mode=="wrap")e.revision=int.MaxValue;
       int stamp=e.Revision;
       int generation=e.captureGeneration;
       if(mode!="missing")e.MarkUncertainEndpoint(stamp);
       if(mode=="late"||mode=="zero"||mode=="shortZeros"||mode=="excess"||mode=="tinyThenZero"||mode=="recovered"){
         // A packet has entered Feed, but is still in the quiet drain.
         // Do not load an audio library in this managed-only test.
         e.draining=true;
         e.CatchingUp=mode=="recovered";
         int count=mode=="shortZeros"||mode=="tinyThenZero"?5:1;
         for(int i=0;i<count;i++){
           var packet=new byte[1600/count];
           if(mode=="late"||mode=="tinyThenZero"&&i==1)packet[packet.Length-2]=1;
           int peak;double rms=PacketLevel(packet,out peak);
           e.Feed(packet,generation,null,0,null,rms,peak,null,0);
         }
         if(mode=="excess")e.Feed(new byte[2],generation,null,0,null,0,0,null,0);
         e.CatchingUp=false;
       }
       if(mode=="busy")e.CatchingUp=true;
       if(mode=="stale"){
         e.Interrupt(true);e.MarkUncertainEndpoint(stamp);
         if(e.CloseUncertain(stamp)||e.resetRequested!=InputReset.DiscardTail||e.endpointZeros>=0)
           throw new Exception("late closure downgraded a discard");
       }else{
         if(!e.CloseUncertain(stamp)||e.CloseUncertain(stamp)||e.endpointZeros>=0||
            e.SameCapture(generation)||e.Revision!=unchecked(stamp+1))
           throw new Exception("review did not retire exactly one capture "+mode);
         if(mode=="manual")e.Interrupt();
         if(mode=="discard"||mode=="discardTwice")e.Interrupt(true);
         if(mode=="discardTwice")e.Interrupt();
         var expected=mode=="natural"||mode=="wrap"||mode=="zero"||mode=="shortZeros"?InputReset.Completed:
           mode.StartsWith("discard")?InputReset.DiscardTail:InputReset.Rebuild;
         if(e.resetRequested!=expected)throw new Exception("wrong pending reset "+mode);
       }
       Console.WriteLine("OK retry reset "+mode+" "+e.resetRequested);
     }
   }
 }
 internal static void CheckStopPartials(){
   foreach(string longer in new[]{"停止任务","停止操作"}){
     using(var engine=PreviewOnlyEngine()){
       var seen=new System.Collections.Generic.List<string>();
       engine.Transcript=(text,final,stamp)=>seen.Add((final?"final ":"partial ")+text);
       engine.ForwardPartial("停止",engine.Revision);
       engine.ForwardPartial(longer,engine.Revision);
       engine.ForwardPartial("继续",engine.Revision);
       if(engine.previous!=longer||seen.Count!=1)throw new Exception("extended stop lost or published twice");
       engine.FinishStop(longer,engine.Revision);
       if(!seen.SequenceEqual(new[]{"partial 停止","final "+longer}))throw new Exception("extended stop escaped");
     }
   }
   Console.WriteLine("PASS stop prefix can grow into task or operation stop without a second partial");
   foreach(string word in new[]{"取消","停下","停滞","停","别动","不要继续","马上停止","停止任务","停止操作"}){
     using(var engine=new Offline{portable=true}){
       int conflicts=0;
       var seen=new System.Collections.Generic.List<string>();
       engine.Transcript=(text,done,stamp)=>seen.Add(text);
       engine.RejectedStop=stamp=>conflicts++;
       int ticket=engine.Revision;
       engine.ForwardPartial(word,ticket);
       foreach(var text in new[]{"继续","点击提交","打开应用","静音",""})engine.ForwardPartial(text,ticket);
       if(engine.previous!=word||seen.Count!=1||seen[0]!=word)throw new Exception("lost stop "+word);
       if(word=="停"){
         engine.ForwardPartial("停下",ticket);
         if(engine.previous!="停下"||seen.Count!=2)throw new Exception("stop prefix lost");
       }
       engine.FinishStop("点击提交",ticket);
       if(conflicts!=1||seen.Contains("点击提交"))throw new Exception("action after stop "+word);
     }
   }
   Console.WriteLine("OK nine additional standalone stop forms retain veto, short prefix can complete");
   using(var engine=new Offline{portable=true}){
     var seen=new System.Collections.Generic.List<string>();
     int conflicts=0,newSegment=-1;
     engine.Started=stamp=>newSegment=stamp;
     engine.Transcript=(word,final,stamp)=>seen.Add(word);
     engine.RejectedStop=stamp=>conflicts++;
     int ticket=engine.Revision;
     foreach(var p in new[]{"娘子","停止","停止","","继续","打开设置","点击提交","关闭麦克风"})
       engine.ForwardPartial(p,ticket);
     if(engine.previous!="停止"||String.Join("|",seen)!="娘子|停止")throw new Exception("stop partial replaced");
     engine.FinishStop("点击提交",ticket);
     if(conflicts!=1||seen.Count!=2)throw new Exception("rescore escaped stop");
     engine.previous="";engine.SimulateBoundary();
     engine.ForwardPartial("停止",ticket);
     engine.ForwardPartial("打开帮助",engine.Revision);
     if(newSegment!=engine.Revision||newSegment==ticket||seen.Count!=3||seen[2]!="打开帮助")
       throw new Exception("stop leaked to following segment");
     Console.WriteLine("OK stop retained across changed partials, stale stop ignored, next command delivered");
   }
 }
 internal static void CheckPacketNormalization(){
   using(var engine=PreviewOnlyEngine()){
     foreach(string word in new[]{"","请您静音","关闭麦克风","打开设置部队改成打开帮助","五要选择第二个","用百度搜索天气",
         "输入不对改成打开浏览器","打开浏览器","停止","停","请你打开主页",new string('测',129)}){
       string expected=Dive.NormalizeVoiceCommand(word);
       for(int i=0;i<100;i++)if(engine.NormalizePacket(word,false)!=expected)throw new Exception("partial normalization drift");
       if(word.Length>128&&engine.partialSource!=null)throw new Exception("long partial retained");
       if(engine.NormalizePacket(word,true)!=expected||engine.partialSource!=null||engine.partialCommand!=null)
         throw new Exception("final normalization reused partial");
     }
     const string correction="打开设置部队改成打开帮助";
     const string answer="打开设置不对改成打开帮助";
     engine.NormalizePacket(correction,false);
     for(int pass=0;pass<2;pass++){
       var timer=System.Diagnostics.Stopwatch.StartNew();
       long start=GC.GetAllocatedBytesForCurrentThread();
       for(int i=0;i<10000;i++){
         string value=pass==0?Dive.NormalizeVoiceCommand(correction):engine.NormalizePacket(correction,false);
         if(value!=answer)throw new Exception("repeated repair drift");
       }
       long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
       timer.Stop();
       Console.WriteLine("normalization cached="+(pass==1)+" packets=10000 elapsedTicks="+timer.ElapsedTicks+
         " frequency="+System.Diagnostics.Stopwatch.Frequency+" bytes="+allocated);
     }
     if(engine.NormalizePacket("打开设置部队改成打开主页",false)!="打开设置不对改成打开主页")
       throw new Exception("stale normalized correction");
   }
 }
 public static void CheckVoiceConfidence(){
   int failures=0,checks=0;
   Action<bool,string> check=(ok,name)=>{checks++;if(!ok){failures++;Console.WriteLine("FAIL "+name);}};
   foreach(string action in new[]{"继续","接着来","继续任务","请继续执行","第二个","二","第一个窗口","再点它","带点他","在点她",
      "点它","请双击保存","右键菜单","请你帮我删除文件","打开设置然后点击保存","打开帮助不对改成点击保存","粘贴","回车","撤销"}){
     check(Dive.UnclearSpeech(action,.69),"low "+action);
     check(!Dive.UnclearSpeech(action,.95),"high "+action);
   }
   foreach(string safe in new[]{"停止","取消","暂停","关闭麦克风","静音","不要点击保存","打开帮助然后停止","输入“点击保存”","询问继续任务是什么意思"})
     check(!Dive.UnclearSpeech(safe,.12),"safe "+safe);
   check(!Dive.UnclearSpeech("点击确认",.70),"threshold");
   check(Dive.UnclearSpeech("点击确认",Double.NaN),"invalid numeric score");
   using(var engine=new Offline{portable=true}){
     int callbacks=0;
     engine.Transcript=(text,final,stamp)=>callbacks++;
     engine.Uncertain=(text,stamp)=>callbacks++;
     engine.Result=(text,final)=>callbacks++;
     int generation=engine.Revision;
     for(int i=0;i<2;i++){
       engine.PrepareResults();
       check(engine.confidence==1&&engine.scoredWords==0&&!engine.correctionEligible&&
         engine.partialBytes==null&&engine.partialValue==null&&callbacks==0&&generation==engine.Revision,
         "portable final parser initialization has no transcript or score "+i);
     }
     var actual=wireEncoding.GetBytes("{\"text\":\"打开 设置\",\"result\":[{\"conf\":0.96},{\"conf\":0.73}]}\0");
     var first=System.Runtime.InteropServices.GCHandle.Alloc(actual,System.Runtime.InteropServices.GCHandleType.Pinned);
     try{
       check(engine.Decode(first.AddrOfPinnedObject(),true)=="打开设置"&&engine.scoredWords==2&&
         engine.confidence==.73&&callbacks==0,"first real final owns its complete score");
     }finally{first.Free();}
     foreach(var scores in new[]{"","[]","[{}]","[{\"conf\":1.01}]","[{\"conf\":0.99},{}]","[{\"conf\":null}]","[{\"conf\":\"0.99\"}]",
       "null","true","{}","[null]","[false]","[{\"conf\":-0.01}]","[{\"conf\":true}]","[{\"conf\":1},null]"}){
       string frame="{\"text\":\"点击 确认\""+(scores.Length==0?"":",\"result\":"+scores)+"}";
       var bytes=System.Text.Encoding.UTF8.GetBytes(frame+"\0");
       var pin=System.Runtime.InteropServices.GCHandle.Alloc(bytes,System.Runtime.InteropServices.GCHandleType.Pinned);
       try{
         string value=engine.Decode(pin.AddrOfPinnedObject(),true);
         check(engine.confidence==0&&Dive.UnclearSpeech(value,engine.confidence),"missing or invalid score "+scores);
       }finally{pin.Free();}
     }
   }
   Console.WriteLine("confidence checks="+checks+" failures="+failures);
   if(failures>0)throw new Exception("Voice confidence guard failed");
   CheckPartialParsing();
   CheckQuietCompetition(check);
   CheckCorrectionReview(check);
   CheckCorrectionTail(check);
   if(failures>0)throw new Exception("Speech review guard failed");
   Console.WriteLine("PASS voice confidence "+checks+"/"+checks);
 }
 static void CheckQuietCompetition(Action<bool,string> check){
   var review=new ShortReview{Text="静音",Words=1,Score=.95};
   check(review.Control("戒烟",.49)=="静音"&&!VetoQuiet(review),"strong command survives an agreeing review");
   foreach(double value in new[]{.90,.999,1,1.01,0,Double.NaN})
     check(review.Control("禁烟",value)=="禁烟","no override for strong or unscored noun "+value);
   foreach(double value in new[]{.949,1.01,0,Double.NaN}){
     var weak=review;weak.Score=value;
     check(weak.Control("建议",.2)=="建议","weak mute cannot be upgraded "+value);
   }
   foreach(string other in new[]{"禁烟","戒烟","践约","经营","建议","简约","[unk]","",null})
     check(VetoQuiet(new ShortReview{Text=other,Words=1,Score=.90}),"competing noun veto "+other);
   foreach(double value in new[]{0,1.01,Double.NaN})
     check(VetoQuiet(new ShortReview{Text="静音",Words=1,Score=value}),"invalid contrast "+value);
   var many=new ShortReview{Text="静音",Words=2,Score=1};
   check(many.Control("禁烟",.1)=="禁烟"&&VetoQuiet(many)&&VetoQuiet(new ShortReview()),
     "no ambiguous or absent contrast");
   var stop=new ShortReview{Text="停止",Words=1,Score=.95};
   check(stop.Control("娘子",1)=="停止","stop remains independent");
 }
 static void CheckCorrectionTail(Action<bool,string> check){
   foreach(int bytes in new[]{160,320,800,1600}){
     using(var engine=PreviewOnlyEngine()){
       engine.previous="打开主业部队改成打开设置";
       var before=new byte[engine.recent.Length];
       new Random(bytes).NextBytes(before);
       Array.Clear(before,before.Length-17600,17600);
       engine.RememberAudio(before);
       engine.RememberAudio(new byte[bytes]); // force a split read at the ring boundary
       engine.silentSamples=8800;
       var original=Convert.ToBase64String(engine.RecentAudio());
       var quiet=new byte[bytes];
       Action feed=()=>{
         engine.silentSamples+=bytes/2;
         engine.TrackCorrectionTail(bytes);engine.RememberAudio(quiet);
       };
       for(int n=0;n<maxCorrectionShift;n+=bytes)feed();
       check(engine.prefixBytes==maxCorrectionShift&&Convert.ToBase64String(engine.ReviewAudio(true))==original&&
         Convert.ToBase64String(engine.ReviewAudio(false))!=original,"bounded contiguous correction prefix "+bytes);
       feed();
       check(engine.prefixBytes==0&&Array.TrueForAll(engine.correctionPrefix,b=>b==0)&&
         Convert.ToBase64String(engine.ReviewAudio(true))==Convert.ToBase64String(engine.RecentAudio()),
         "expired correction prefix wiped "+bytes);
       foreach(var change in new[]{"resumed","backlog","revised","final"}){
         engine.previous="打开主业部队改成打开设置";engine.CatchingUp=false;engine.silentSamples=8800;
         feed();
         if(change=="resumed")engine.silentSamples=0;
         if(change=="backlog")engine.CatchingUp=true;
         if(change=="revised")engine.previous="打开主业部队改成打开帮助";
         if(change=="final")engine.ForgetCorrection();else engine.TrackCorrectionTail(bytes);
         check(engine.prefixBytes==0&&engine.quietCorrection==null,"clear correction tail "+change+" "+bytes);
       }
       engine.silentSamples=8800;engine.previous="打开设置不对改成打开帮助";feed();
       check(engine.prefixBytes==0,"ordinary correction uses original tail "+bytes);
       foreach(string change in new[]{"speech","unstable","revised","backlog","expired"}){
         engine.ForgetCorrection();engine.silentSamples=0;engine.CatchingUp=false;
         engine.previous="打开设置不对改成打开帮助";
         for(int n=0;n<17600;n+=bytes){
           engine.TrackCorrectionTail(bytes,276,480);engine.RememberAudio(quiet);
         }
         check(engine.prefixBytes==0,"steady noise needs 550 ms "+bytes+" "+change);
         var unshifted=Convert.ToBase64String(engine.RecentAudio());
         engine.TrackCorrectionTail(bytes,279,480);engine.RememberAudio(quiet);
         check(engine.prefixBytes==bytes&&Convert.ToBase64String(engine.ReviewAudio(true))==unshifted,
           "contiguous noisy correction "+bytes+" "+change);
         if(change=="revised")engine.previous="打开设置不对改成打开首页";
         if(change=="backlog")engine.CatchingUp=true;
         if(change=="expired"){
           for(int n=0;n<maxCorrectionShift;n+=bytes)engine.TrackCorrectionTail(bytes,278,480);
         }else engine.TrackCorrectionTail(bytes,change=="unstable"?218:277,change=="speech"?950:480);
         check(engine.prefixBytes==0&&Array.TrueForAll(engine.correctionPrefix,b=>b==0),
           "clear background prefix "+bytes+" "+change);
       }
     }
   }
 }
 static void CheckCorrectionReview(Action<bool,string> check){
   const string raw="打开设置部队改成打开帮助",text="打开设置不对改成打开帮助";
   using(var engine=PreviewOnlyEngine()){
     Func<string,string,bool> eligible=(phrase,rows)=>{
       var frame="{\"text\":\""+phrase+"\",\"result\":["+rows+"]}";
       var bytes=System.Text.Encoding.UTF8.GetBytes(frame+"\0");
       var pin=System.Runtime.InteropServices.GCHandle.Alloc(bytes,System.Runtime.InteropServices.GCHandleType.Pinned);
       try{engine.Decode(pin.AddrOfPinnedObject(),true);return engine.correctionEligible;}
       finally{pin.Free();}
     };
     string[] tokens={"打开","设置","部队","改","成","打开","帮助"};
     Func<int,string> fields=weak=>{
       var rows=new string[tokens.Length];
       for(int i=0;i<tokens.Length;i++)
         rows[i]="{\"word\":\""+tokens[i]+"\",\"conf\":"+(i==weak?"0.89":i==2?"0.29":"1")+"}";
       return String.Join(",",rows);
     };
     var aligned=fields(-1);
     check(eligible(raw,aligned)&&engine.confidence==.29&&Dive.UnclearSpeech(text,engine.confidence),"weak connector still held without review");
     foreach(int i in new[]{0,1,3,4,5,6})check(!eligible(raw,fields(i)),"weak action or target "+i);
     foreach(string bad in new[]{aligned.Replace("帮助","设置"),aligned.Replace("0.29","0"),aligned.Replace("0.29","0.70"),
        aligned.Replace("word","absent"),aligned+",{}",aligned.Replace("0.29","null"),""})
       check(eligible(raw,aligned)&&!eligible(raw,bad),"misaligned or stale correction scores "+bad);
     foreach(string phrase in new[]{"打开设置补电改成打开帮助","打开设置不对改成打开设置","打开设置不对改成删除文件",
        "打开设置不对改成点击保存","打开设置不对改成关闭麦克风","输入"+text,"不要"+text,text+"然后发送","打开设置不对改成打开支付"})
       check(!CorrectionShape(phrase),"no review "+phrase);
     check(eligible(text,aligned.Replace("部队","不对")),"explicit correction");
     var ok=new ShortReview{Text="不对改成打开帮助",Words=6,Score=.95};
     const string abandoned="打开主业部队改成打开帮助";
     var homeRows=aligned.Replace("设置","主业").Replace("0.29","1").Replace("\"主业\",\"conf\":1","\"主业\",\"conf\":0.54");
     check(eligible(abandoned,homeRows)&&Dive.NormalizeVoiceCommand(abandoned)==abandoned,
       "weak abandoned homophone needs separate acoustic evidence");
     check(!eligible(abandoned,homeRows.Replace("\"改\",\"conf\":1","\"改\",\"conf\":0.82")),
       "ambiguous page plus a second weak word rejected");
     check(!CorrectionShape("打开帮助不对改成打开主业")&&!CorrectionShape("打开主业不对改成打开主页")&&
       !CorrectionShape("输入"+abandoned),"never infer the destination or rewrite dictation");
     engine.previous=abandoned;
     check(engine.AgreesWithCorrection(abandoned,engine.Revision,engine.BacklogEpoch,ok),
       "abandoned page requires the complete reviewed replacement");
     engine.previous=text;
     int stamp=engine.Revision,epoch=engine.BacklogEpoch;
     Func<ShortReview,bool> accept=r=>engine.AgreesWithCorrection(text,stamp,epoch,r);
     check(accept(ok),"exact reviewed correction");
     foreach(double value in new[]{.949,1.01,Double.NaN}){
       var weak=ok;weak.Score=value;
       check(!accept(weak),"invalid review score "+value);
     }
     foreach(string word in new[]{"改成打开帮助","不要改成打开帮助","不对改成打开设置","不对改成打开帮助然后提交",null}){
       var other=ok;other.Text=word;
       check(!accept(other),"review disagrees "+word);
     }
     var missing=ok;missing.Words=5;
     check(!accept(missing),"unscored review token");
     engine.previous="打开设置不对改成打开首页";
     check(!accept(ok),"prior replacement differs");
     engine.previous=text;
     engine.Interrupt();
     check(!accept(ok),"interrupted while rescoring");
     stamp=engine.Revision;
     engine.BeginBacklog();
     check(!accept(ok),"delayed review");
     engine.CatchingUp=false;
     check(!accept(ok),"full backlog during review");
     epoch=engine.BacklogEpoch;
     check(accept(ok),"fresh review after backlog");
     engine.Stop();
     check(!accept(ok),"stopped during review");
   }
 }
 internal static Offline PreviewOnlyEngine(){return new Offline{portable=true};}
 internal void BindTestPacket(int request){
   int stamp=Revision;
   if(!NewSegment(ref stamp,request))throw new Exception("test packet retired");
 }
 internal void SimulateBoundary(){
   int stamp=Revision;
   atBoundary=true;
   if(!NewSegment(ref stamp))throw new Exception("could not advance segment");
   Started(stamp);
 }
 // This half of the client exists only in the isolated reference assembly.
 // Feed, packet serialization, the watchdog and the FIFO run unchanged.
 sealed partial class DecoderClient {
   internal DecoderClient(Offline engine,BinaryWriter requests,BinaryReader responses):this(engine){
     input=requests;output=responses;
     deadline=new PipeDeadline(engine,()=>engine.Stop());
   }
 }
 sealed class LoopbackVoice:BinaryWriter {
   readonly Offline engine,parser=PreviewOnlyEngine();
   readonly MemoryStream outgoing,incoming;
   readonly BinaryReader packets;
   readonly BinaryWriter replies;
   readonly ReplyBuffer answer=new ReplyBuffer();
   readonly byte[] pcm=new byte[640];
   readonly IntPtr buffer=Marshal.AllocHGlobal(256);
   static byte[] Result(string text,bool final){
     return wireEncoding.GetBytes((final?"{\"text\":\""+text+"\",\"result\":[{\"conf\":0.95}]}":
       "{\"partial\":\""+text+"\"}")+"\0");
   }
   readonly byte[] empty=Result("",false),late=Result("打开帮助",true);
   readonly byte[][] interim={Result("打开 设置",false),Result("停止",false)};
   readonly byte[][] final={Result("打开 设置",true),Result("停止",true)};
   internal int count,resets,cancelled,stalls,actions,stops,partials,onsets;
   internal bool knownFinal;
   internal readonly long[] submitted=new long[8];
   readonly int[] latency=new int[7202];
   readonly int[] steadyQueue=new int[7202];
   internal long coldQueueUs,warmQueueUs,normalQueueUs,peakDecodeUs,peakParseUs,setupUs,firstQueueUs,firstReplyUs;
   internal int coldFrame,warmFrame,normalFrame,decodeFrame,parseFrame;
   long dequeuedAt;
   static long Micros(long begin){
     return (System.Diagnostics.Stopwatch.GetTimestamp()-begin)*1000000/System.Diagnostics.Stopwatch.Frequency;
   }
   static int Bucket(long us){return us<4000?(int)us:4000+(int)Math.Min(3201,us/1000);}
   internal void Prepare(){
     long start=System.Diagnostics.Stopwatch.GetTimestamp();
     parser.PrepareResults();
     setupUs=Micros(start);
   }
   internal void Dequeued(){
     int index=count;
     long wait=Micros(submitted[index%8]);
     if(index==0)firstQueueUs=wait;
     if(index<1024){
       if(wait>coldQueueUs){coldQueueUs=wait;coldFrame=index;}
     }else{
       steadyQueue[Bucket(wait)]++;
       if(wait>warmQueueUs){warmQueueUs=wait;warmFrame=index;}
       // The synthetic pause at frame five also delays the rest of its
       // eight-frame batch. The next batch starts only after drain.
       if(!(index/32%128==37&&index%32<8)&&wait>normalQueueUs){
         normalQueueUs=wait;normalFrame=index;
       }
     }
     dequeuedAt=System.Diagnostics.Stopwatch.GetTimestamp();
   }
   internal long allocated;
   long initial;
   internal LoopbackVoice(Offline owner,MemoryStream request,MemoryStream response):base(request){
     engine=owner;outgoing=request;incoming=response;
     packets=new BinaryReader(request);replies=new BinaryWriter(response);
     engine.Started=stamp=>onsets++;
     engine.Transcript=(text,done,stamp)=>{
       int i=count-1,turn=i/32,phase=i%32;
       bool stop=turn%4==1;
       if(stamp!=engine.Revision||text!=(stop?"停止":"打开设置")||phase!=(done?9:5)||
          (done?actions:partials)!=turn)throw new Exception("unexpected transcript at "+i);
       if(done){actions++;if(stop)stops++;}else partials++;
     };
   }
   public override void Flush(){
     if(outgoing.Length==0)return;
     if(incoming.Position!=incoming.Length)throw new Exception("unread decoder response");
     outgoing.Position=0;incoming.SetLength(0);
     var op=(Operation)packets.ReadByte();
     if(op==Operation.Reset){
       resets++;parser.ForgetPartial();replies.Write((byte)op);
     }else{
       if(op!=Operation.Packet)throw new Exception("unexpected operation "+op+" at "+count);
       byte[] data;
       if(ReadAudio(packets,pcm,maxAudio,out data)!=640||data!=pcm)throw new Exception("invalid audio packet");
       int i=count++,turn=i/32,phase=i%32,which=turn%4==1?1:0;
       if(i==0)initial=GC.GetAllocatedBytesForCurrentThread();
       bool stale=turn%8==3&&phase==31,end=phase==9||stale;
       var src=stale?late:end?final[which]:phase>=5&&phase<9?interim[which]:empty;
       if(turn%128==37&&phase==5){Thread.Sleep(60);stalls++;}
       long parsing=System.Diagnostics.Stopwatch.GetTimestamp();
       Marshal.Copy(src,0,buffer,src.Length);
       string text;
       if(knownFinal&&end){
         // Allocation control only: use the known one-word fixture and
         // exact score, retaining the same wire and partial cache lifetime.
         parser.ForgetPartial();parser.confidence=.95;parser.scoredWords=1;
         text=stale?"打开帮助":which==1?"停止":"打开设置";
       }else text=parser.Decode(buffer,end);
       long parseUs=Micros(parsing);
       if(parseUs>peakParseUs){peakParseUs=parseUs;parseFrame=i;}
       answer.WriteAnswer(replies,end?1:0,text,parser.scoredWords,parser.confidence);
       if(stale){engine.Interrupt();cancelled++;}
       Array.Clear(pcm,0,pcm.Length);
       long decodeUs=Micros(dequeuedAt);
       if(i==0)firstReplyUs=Micros(submitted[0]);
       if(decodeUs>peakDecodeUs){peakDecodeUs=decodeUs;decodeFrame=i;}
       latency[Bucket(Micros(submitted[i%8]))]++;
       allocated=GC.GetAllocatedBytesForCurrentThread()-initial;
     }
     if(outgoing.Position!=outgoing.Length)throw new Exception("trailing request bytes");
     outgoing.SetLength(0);incoming.Position=0;
   }
   internal int Percentile(int percent,bool warm=false){
     var histogram=warm?steadyQueue:latency;
     int goal=((warm?count-1024:count)*percent+99)/100;
     for(int i=0;i<histogram.Length;i++)if((goal-=histogram[i])<=0)return i<4000?i:(i-4000)*1000;
     throw new Exception("missing latency samples");
   }
   protected override void Dispose(bool disposing){
     if(disposing){
       parser.Dispose();answer.Dispose();packets.Dispose();replies.Dispose();Marshal.FreeHGlobal(buffer);
     }
     base.Dispose(disposing);
   }
 }
 // PROCESS_MEMORY_COUNTERS_EX in the x64-only reference build. Avoid
 // materializing Process.Threads and ProcessInfo objects at every sample.
 [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
 struct SoakMemory {
   internal uint size,faults;
   internal long peakWorking,working,peakPaged,paged,peakNonpaged,nonpaged,pagefile,peakPagefile,privateBytes;
 }
 [System.Runtime.InteropServices.DllImport("psapi.dll")]
 static extern bool GetProcessMemoryInfo(IntPtr process,out SoakMemory counters,uint bytes);
 [System.Runtime.InteropServices.DllImport("kernel32.dll")]
 static extern bool GetProcessHandleCount(IntPtr process,out uint count);
 static SoakMemory SampleSoak(IntPtr process,out uint handles){
   SoakMemory memory;
   if(IntPtr.Size!=8||!GetProcessMemoryInfo(process,out memory,80)||!GetProcessHandleCount(process,out handles)||
      memory.privateBytes<=0||memory.working<=0||handles==0)throw new IOException("missing process counters");
   return memory;
 }
 static void ProbeSoakSampler(){
   using(var process=System.Diagnostics.Process.GetCurrentProcess()){
     var handle=process.Handle;
     uint handles;
     SampleSoak(handle,out handles);
     process.Refresh();
     if(process.Threads.Count==0||process.PrivateMemorySize64==0)throw new Exception("invalid baseline");
     foreach(bool legacy in new[]{false,true,true,false}){
       long sum=0;
       var before=SampleSoak(handle,out handles);
       int full=GC.CollectionCount(2);
       long start=GC.GetAllocatedBytesForCurrentThread();
       for(int i=0;i<17;i++){
         if(legacy){
           process.Refresh();
           sum+=process.PrivateMemorySize64+process.WorkingSet64+process.HandleCount+process.Threads.Count;
         }else{
           var info=SampleSoak(handle,out handles);
           sum+=info.privateBytes+info.working+handles;
         }
         Thread.Sleep(12);
       }
       long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
       var after=SampleSoak(handle,out handles);
       if(sum==0)throw new Exception("empty counters");
       Console.WriteLine("samplerOnly legacy="+legacy+" samples=17 allocated="+allocated+
         " privateDelta="+(after.privateBytes-before.privateBytes)+" workingDelta="+(after.working-before.working)+
         " gen2="+(GC.CollectionCount(2)-full));
     }
   }
 }
 public static void CheckVoiceSoak(string mode){
   if(mode=="VoiceSoakMeter"){ProbeSoakSampler();return;}
   // Starting capture in the app always follows controller initialization.
   // Keep a fresh-process control that defers it to the first submission.
   var initialization=System.Diagnostics.Stopwatch.StartNew();
   if(mode!="VoiceStartupCold")System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Dive).TypeHandle);
   initialization.Stop();
   Console.WriteLine("controller beforeCapture="+(mode!="VoiceStartupCold")+" initUs="+
     initialization.ElapsedTicks*1000000/System.Diagnostics.Stopwatch.Frequency);
   if(mode!="VoiceRestart"){RunVoiceLoop(mode,0);return;}
   using(var process=System.Diagnostics.Process.GetCurrentProcess()){
     var handle=process.Handle;
     var elapsed=System.Diagnostics.Stopwatch.StartNew();
     int full=GC.CollectionCount(2);
     uint handles;
     for(int i=1;i<=128;i++){
       RunVoiceLoop(mode,i);
       if(i>1&&i!=8&&i%16!=0)continue;
       var memory=SampleSoak(handle,out handles);
       Console.WriteLine("reopens="+i+" elapsedMs="+elapsed.ElapsedMilliseconds+" handles="+handles+
         " privateBytes="+memory.privateBytes+" workingSet="+memory.working+" managedBytes="+GC.GetTotalMemory(false)+
         " gen2="+(GC.CollectionCount(2)-full));
     }
     Console.WriteLine("PASS reopened=128 frames=32768 finals=1024 stops=256 ignoredLateFinals=128");
   }
 }
 static void RunVoiceLoop(string mode,int session){
   bool shortRun=session!=0||mode=="VoiceStartupCold"||mode=="VoiceStartup";
   bool report=session<=1;
   int turns=shortRun?8:2048;
   using(var process=System.Diagnostics.Process.GetCurrentProcess())
   using(var request=new MemoryStream(1024))
   using(var response=new MemoryStream(256))
   using(var reader=new BinaryReader(response))
   using(var owner=PreviewOnlyEngine())
   using(var wire=new LoopbackVoice(owner,request,response)){
     var handle=process.Handle;
     uint handles;
     SampleSoak(handle,out handles);
     bool accelerated=shortRun||mode=="VoiceSoakParsed"||mode=="VoiceSoakRaw";
     wire.knownFinal=mode=="VoiceSoakRaw"||mode=="VoiceSoakPacedRaw";
     wire.Prepare();
     owner.workerDecoder=new DecoderClient(owner,wire,reader);
     var watch=System.Diagnostics.Stopwatch.StartNew();
     int gen2=GC.CollectionCount(2);
     long cpu=(long)process.TotalProcessorTime.TotalMilliseconds;
     byte[] voiced=new byte[640];
     for(int i=1;i<voiced.Length;i+=2)voiced[i]=(byte)(i%4==1?8:248);
     int submitted=0;
     long firstSubmitUs=0;
     var startup=System.Diagnostics.Stopwatch.StartNew();
     using(var queue=new CaptureQueue(owner,wire.Dequeued)){
       if(!queue.PrepareDevice())throw new Exception("consumer stopped before capture");
       startup.Stop();
       if(report)Console.WriteLine("BEGIN synthetic loopback pid="+process.Id+" frameMs=20 burst=8 nativeDecoder=false forcedGC=false mode="+mode+
         " setupUs="+wire.setupUs+" warmAfter=1024 readyUs="+startup.ElapsedTicks*1000000/System.Diagnostics.Stopwatch.Frequency);
       long producer=GC.GetAllocatedBytesForCurrentThread();
       for(int turn=1;turn<=turns;turn++){
         for(int block=0;block<4;block++){
           for(int j=0;j<8;j++){
             var pcm=queue.Rent(640);
             if(block*8+j<10)Buffer.BlockCopy(voiced,0,pcm,0,pcm.Length);
             wire.submitted[j]=System.Diagnostics.Stopwatch.GetTimestamp();
             queue.AcceptOwned(pcm,Environment.TickCount);submitted++;
             if(submitted==1)firstSubmitUs=(System.Diagnostics.Stopwatch.GetTimestamp()-wire.submitted[0])*1000000/System.Diagnostics.Stopwatch.Frequency;
           }
           if(!accelerated||turn%16==0)Thread.Sleep(12);
           if(!SpinWait.SpinUntil(()=>queue.ProcessedFrames==submitted,4000)){
             queue.CheckWorker();throw new Exception("queue stopped at "+submitted);
           }
           queue.CheckWorker();
           if(wire.count!=submitted||owner.Stopped||owner.BacklogEpoch!=0)throw new Exception("lost packet or backlog at "+submitted);
         }
         if(wire.actions!=turn||wire.partials!=turn||wire.onsets!=turn)throw new Exception("unexpected counts at "+turn);
         if(turn==32||turn%128==0){
           var memory=SampleSoak(handle,out handles);
           Console.WriteLine("turns="+turn+" frames="+submitted+" ms="+watch.ElapsedMilliseconds+
             " cpuMs="+((long)process.TotalProcessorTime.TotalMilliseconds-cpu)+" privateBytes="+memory.privateBytes+
             " workingSet="+memory.working+" managedBytes="+GC.GetTotalMemory(false)+
             " handles="+handles+" producerAllocated="+(GC.GetAllocatedBytesForCurrentThread()-producer)+" gen2="+(GC.CollectionCount(2)-gen2)+
             " workerAllocated="+wire.allocated+" p99Us="+wire.Percentile(99)+" maxUs="+wire.Percentile(100)+
             " peakWaitMs="+queue.PeakWaitMs+" peakQueueMs="+owner.PeakQueueMs+" backlog="+owner.BacklogEpoch+
             " finals="+wire.actions+" stops="+wire.stops+" cancelled="+wire.cancelled+" resets="+wire.resets);
         }
       }
       if(wire.stops!=turns/4||wire.cancelled!=turns/8||wire.resets!=turns/8||wire.stalls!=turns/128)
         throw new Exception("missing controls or interrupts");
       if(report)Console.WriteLine("first submitUs="+firstSubmitUs+" queueUs="+wire.firstQueueUs+" replyUs="+wire.firstReplyUs);
       if(!shortRun)Console.WriteLine("queue coldUs="+wire.coldQueueUs+" coldFrame="+wire.coldFrame+
         " warmUs="+wire.warmQueueUs+" warmFrame="+wire.warmFrame+" warmP99Us="+wire.Percentile(99,true)+
         " normalUs="+wire.normalQueueUs+" normalFrame="+wire.normalFrame+
         " decodeUs="+wire.peakDecodeUs+" decodeFrame="+wire.decodeFrame+
         " parseUs="+wire.peakParseUs+" parseFrame="+wire.parseFrame);
       if(report)Console.WriteLine("PASS loopback frames="+submitted+" finals="+wire.actions+" partials="+wire.partials+
         " stops="+wire.stops+" ignoredLateFinals="+wire.cancelled+" pauses60ms="+wire.stalls+" duplicates=0");
       if(session!=0)owner.Stop();
     }
     if(owner.captureRetired!=null||owner.workerActive||owner.pendingReview!=null)
       throw new Exception("retained voice worker "+session);
   }
 }
 static string PlainPartial(byte[] bytes){return PlainPartial(bytes,bytes.Length,null);}
 // Prior small-result path, for paired allocation measurements on the
 // same native-format input. Consecutive items always differ in this run.
 string ChangedPartialBaseline(IntPtr raw){
   int n=0;
   bool same=partialBytes!=null;
   for(;n<4096;n++){
     byte b=Marshal.ReadByte(raw,n);
     if(b==0)break;
     if(same&&(n>=partialLength||partialBytes[n]!=b))same=false;
   }
   if(same&&n==partialLength)return partialValue;
   ForgetPartial();
   if(n>=4096)throw new Exception("unterminated synthetic partial");
   var bytes=new byte[n];
   Marshal.Copy(raw,bytes,0,n);
   partialValue=PlainPartial(bytes);partialBytes=bytes;partialLength=n;
   return partialValue;
 }
 static void CheckSmallResultBuffers(){
   var words=new[]{"","停","停止","打开 设置","打开 帮助","改成 第三行"," a  b ","测试 𠀀"};
   var expected=words.Select(x=>x.Replace(" ","")).ToArray();
   var frames=words.Select(x=>wireEncoding.GetBytes("{\"partial\":\""+x+"\"}\0")).ToArray();
   IntPtr raw=Marshal.AllocHGlobal(4096);
   try{
     long control=0;
     foreach(bool reuse in new[]{false,true,true,false})
     using(var engine=PreviewOnlyEngine()){
       Func<IntPtr,string> decode=reuse?(Func<IntPtr,string>)(p=>engine.Decode(p,false)):engine.ChangedPartialBaseline;
       const int count=32768;
       var clock=new System.Diagnostics.Stopwatch();
       long start=0;
       for(int n=-512;n<count;n++){
         if(n==0){clock.Start();start=GC.GetAllocatedBytesForCurrentThread();}
         int index=n&7;
         var frame=frames[index];
         Marshal.Copy(frame,0,raw,frame.Length);
         if(decode(raw)!=expected[index])throw new Exception("wrong result in changing partial loop "+n);
       }
       long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
       clock.Stop();
       if(!reuse)control=allocated;
       else if(allocated>=control)throw new Exception("changed partial allocation regression");
       Console.WriteLine("changed partial reuse="+reuse+" count="+count+" threadBytes="+allocated+" ms="+clock.Elapsed.TotalMilliseconds);
       engine.ForgetPartial();
       if(!reuse)continue;
       var a=engine.resultA;var b=engine.resultB;var chars=engine.partialChars;
       if(a==null||b==null||a==b||a.Any(v=>v!=0)||b.Any(v=>v!=0)||chars.Any(c=>c!=0))
         throw new Exception("stale partial data");
       foreach(int size in new[]{2047,2048,2049,2048,17}){
         var value=new string('x',size-14);
         var frame=wireEncoding.GetBytes("{\"partial\":\""+value+"\"}\0");
         Marshal.Copy(frame,0,raw,frame.Length);
         if(engine.Decode(raw,false)!=value||engine.resultA!=a||engine.resultB!=b||
            engine.partialLength!=(size>2048?0:size))throw new Exception("partial buffer boundary "+size);
       }
       var malformed=wireEncoding.GetBytes("{\"partial\":\"a b\"}\0");
       malformed[14]=255;
       Marshal.Copy(malformed,0,raw,malformed.Length);
       try{engine.Decode(raw,false);throw new Exception("invalid UTF8 accepted");}
       catch(System.Text.DecoderFallbackException){}
       if(a.Any(v=>v!=0)||b.Any(v=>v!=0)||chars.Any(c=>c!=0)||engine.partialBytes!=null||engine.partialValue!=null)
         throw new Exception("invalid partial left stale text");
     }
     Console.WriteLine("PASS paired partial buffers, exact lengths, supplementary characters, invalid UTF8 wipe");
   }finally{Marshal.FreeHGlobal(raw);}
 }
 internal static void CheckPartialLifetime(){
   CheckSmallResultBuffers();
   var texts=new[]{"","停","停止","打开 设置","打开 帮助","不对 改成","点 第二个","点 第三个"};
   var frames=texts.Select(t=>wireEncoding.GetBytes("{\n  \"partial\" : \""+t+"\"\n}")).ToArray();
   var expected=texts.Select(t=>t.Replace(" ","")).ToArray();
   foreach(string invalid in new[]{"{}","{\"partial\":null}","{\"partial\":\"a\\nb\"}",
     "{\"partial\":\"\\u505c\"}","{\"partial\":\"a\\\"b\"}","{\"partial\":\"a\",\"partial\":\"b\"}",
     "{\"partial\":\"a\",\"text\":\"b\"}","{\"text\":\"a\"}","{\"partial\":\"a\"}x",
     "{\"partial\":\"a\n\"}","{\"partial\":\"a\"","{\"partial\":\"a","{\"partial\":","{\"partial\"  "})
     if(PlainPartial(wireEncoding.GetBytes(invalid))!=null)throw new Exception("unexpected plain partial "+invalid);
   var malformed=wireEncoding.GetBytes("{\"partial\":\"x\"}");malformed[12]=255;
   try{PlainPartial(malformed);throw new Exception("accepted malformed UTF8");}
   catch(System.Text.DecoderFallbackException){}
   using(var engine=PreviewOnlyEngine()){
     foreach(string json in new[]{"{\"partial\":\"\\u505c\\u6b62\"}","{\"partial\":\"停 止\",\"extra\":1}"}){
       var bytes=wireEncoding.GetBytes(json);
       if(engine.DecodeResult(bytes,false,bytes.Length)!="停止")throw new Exception("partial fallback");
       engine.ForgetPartial();
     }
   }
   Console.WriteLine("PASS partial fallback escaped, additional fields, strict UTF8 and 14 excluded shapes");
   Func<byte[],string> legacy=b=>Windows.Data.Json.JsonObject.Parse(wireEncoding.GetString(b)).GetNamedString("partial").Replace(" ","");
   foreach(bool fast in new[]{false,true,true,false}){
     Func<byte[],string> parse=fast?(Func<byte[],string>)PlainPartial:legacy;
     for(int i=0;i<frames.Length;i++)if(parse(frames[i])!=expected[i])throw new Exception("partial mismatch");
     long start=GC.GetAllocatedBytesForCurrentThread();
     int full=GC.CollectionCount(2);
     var watch=System.Diagnostics.Stopwatch.StartNew();
     for(int i=0;i<4096;i++)if(parse(frames[i%8])!=expected[i%8])throw new Exception("changed partial");
     watch.Stop();
     long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
     Console.WriteLine("partial parser fast="+fast+" events=4096 ms="+watch.Elapsed.TotalMilliseconds+
       " threadBytes="+bytes+" gc2="+(GC.CollectionCount(2)-full));
   }
   // Exercise native-format result copying, cache transitions and reply
   // framing in a single process. The pointers contain synthetic JSON only.
   var final=wireEncoding.GetBytes("{\"text\":\"打开 设置\",\"result\":[{\"conf\":0.83},{\"conf\":0.91}]}");
   var raw=Marshal.AllocHGlobal(256);
   try{
     using(var engine=PreviewOnlyEngine())
     using(var stream=new MemoryStream(256))
     using(var writer=new BinaryWriter(stream))
     using(var reader=new BinaryReader(stream))
     using(var sent=new ReplyBuffer())
     using(var received=new ReplyBuffer())
     using(var process=System.Diagnostics.Process.GetCurrentProcess()){
       int full=GC.CollectionCount(2),finals=0;
       var clock=System.Diagnostics.Stopwatch.StartNew();
       for(int i=0;i<131072;i++){
         int index=(i/4)%8;
         bool end=i%64==63;
         var src=end?final:frames[index];
         Marshal.Copy(src,0,raw,src.Length);Marshal.WriteByte(raw,src.Length,0);
         var answer=engine.Decode(raw,end);
         if(answer!=(end?"打开设置":expected[index]))throw new Exception("stale answer "+i);
         if(end){
           finals++;
           if(engine.partialBytes!=null||engine.scoredWords!=2||engine.confidence!=.83)throw new Exception("lost final metadata");
         }
         stream.SetLength(0);
         sent.WriteAnswer(writer,end?1:0,answer,engine.scoredWords,engine.confidence);
         stream.Position=0;
         int state;
         var reply=received.ReadAnswer(reader,end?Operation.Final:Operation.Packet,out state);
         if(state!=(end?1:0)||reply.Words!=engine.scoredWords||reply.Score!=engine.confidence||
            reply.Text!=answer||stream.Position!=stream.Length)throw new Exception("reply mismatch "+i);
         if(i==8191||(i+1)%32768==0){
           process.Refresh();
           Console.WriteLine("result loop events="+(i+1)+" finals="+finals+" ms="+clock.ElapsedMilliseconds+
             " privateBytes="+process.PrivateMemorySize64+" handles="+process.HandleCount+
             " managedBytes="+GC.GetTotalMemory(false)+" gc2="+(GC.CollectionCount(2)-full));
         }
       }
       Console.WriteLine("PASS synthetic result loop events=131072 finals="+finals+" forcedGC=false");
     }
   }finally{Marshal.FreeHGlobal(raw);}
 }
 internal static void CheckPartialParsing(){
   using(var engine=new Offline{portable=true}){
     var buffer=System.Runtime.InteropServices.Marshal.AllocHGlobal(4096);
     try{
       Action<string> put=text=>{
         var bytes=System.Text.Encoding.UTF8.GetBytes(text+"\0");
         if(bytes.Length>4096)throw new ArgumentException("test input too large");
         System.Runtime.InteropServices.Marshal.Copy(bytes,0,buffer,bytes.Length);
       };
       put("{\"partial\":\"打开 设置\"}");
       if(engine.Decode(buffer,false)!="打开设置")throw new Exception("first partial");
       var cached=engine.partialBytes;
       if(cached==null)throw new Exception("missing cached partial");
       for(int i=0;i<10000;i++)
         if(engine.Decode(buffer,false)!="打开设置"||engine.partialBytes!=cached)
           throw new Exception("repeated partial reparsed");
       put("{\"partial\":\"打开 帮助\"}");
       if(engine.Decode(buffer,false)!="打开帮助"||engine.partialBytes==cached||Array.Exists(cached,b=>b!=0))
         throw new Exception("same-length correction retained stale bytes");
       put("{\"partial\":\"停\"}");
       if(engine.Decode(buffer,false)!="停")throw new Exception("shortened partial");
       put("{\"partial\":\"停止\"}");
       if(engine.Decode(buffer,false)!="停止")throw new Exception("extended partial");
       put("{\"text\":\"点击 设置\",\"result\":[{\"conf\":0.41},{\"conf\":0.93}]}");
       if(engine.Decode(buffer,true)!="点击设置"||engine.partialBytes!=null||engine.partialValue!=null||
          engine.scoredWords!=2||Math.Abs(engine.confidence-.41)>.0001)
         throw new Exception("lost final word confidence");
       put("{\"text\":\"点击 设置\",\"result\":[{\"conf\":0.99}]}");
       engine.Decode(buffer,true);
       if(engine.scoredWords!=1||Math.Abs(engine.confidence-.99)>.0001)throw new Exception("reused final score");
       put("{\"text\":\"\\u6253\\u5f00 \\\"设置\\\"\",\"result\":[{\"conf\":7e-1}]}");
       if(engine.Decode(buffer,true)!="打开\"设置\""||Math.Abs(engine.confidence-.7)>.0001)
         throw new Exception("JSON escapes or fractional score lost");
       put("{\"partial\":\""+new string('测',720)+"\"}");
       if(engine.Decode(buffer,false).Length!=720||engine.partialBytes!=null)
         throw new Exception("large partial retained");
       put("{\"partial\":\"旧稿\"}");engine.Decode(buffer,false);cached=engine.partialBytes;
       put("{\"partial\":\"无终稿\"}");
       bool rejected=false;
       try{engine.Decode(buffer,true);}catch(Exception){rejected=true;}
       if(!rejected||engine.scoredWords!=0||engine.confidence!=0||engine.partialBytes!=null||
          cached.Any(b=>b!=0)||engine.correctionEligible)throw new Exception("malformed final retained old scores");
       Console.WriteLine("PASS malformed final invalidates cached partial and previous confidence");
       Console.WriteLine("PASS 10000 identical partials reused, correction and length changes, prior bytes cleared, finals rescored, large payload uncached");
     }finally{System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);}
   }
 }
 internal static void CheckPortableReview(){
   using(var engine=new Offline{portable=true}){
     int caller=Thread.CurrentThread.ManagedThreadId,received=0,delayed=0;
     string result="";
     engine.Immediate=text=>text=="停止";
     engine.Transcript=(text,final,stamp)=>{
       if(!final||Thread.CurrentThread.ManagedThreadId!=caller)throw new Exception("unexpected portable worker");
       received++;result=text;
     };
     engine.DelayedReview=stamp=>Interlocked.Increment(ref delayed);
     int epoch=engine.BacklogEpoch;
     var idle=engine.ReviewsDone();
     engine.FinishSegment("打开设置",0);
     if(received!=1||result!="打开设置"||idle!=engine.ReviewsDone())throw new Exception("extra review scheduling");
     engine.BeginBacklog();
     engine.FinishSegment("打开帮助",0);
     engine.FinishSegment("停止",0);
     engine.CatchingUp=false;
     engine.PublishReviewed("迟到",0,epoch,false);
     engine.Interrupt();
     engine.FinishSegment("无效",0);
     if(received!=2||result!="停止"||delayed!=2)throw new Exception("delayed portable result escaped");
     engine.ReviewReady=()=>{engine.BeginBacklog();engine.CatchingUp=false;};
     engine.FinishSegment("排队结果",engine.Revision);
     if(!engine.ReviewsDone().Wait(3000)||delayed!=3||received!=2||engine.Stopped)
       throw new Exception("review across backlog escaped");
     Console.WriteLine("PASS portable final inline, stop immediate, stale revision and three delays blocked");
   }
   int start=int.MaxValue-100,now=start;
   using(var engine=new Offline{portable=true})
   using(var queue=new CaptureQueue(engine,null,()=>now)){
     int alerts=0,rejected=0,stops=0;
     engine.CaptureSignal=backlog=>{if(backlog)alerts++;};
     engine.DelayedReview=stamp=>rejected++;
     engine.Immediate=text=>text=="停止";
     engine.Transcript=(text,final,stamp)=>{
       if(!final||text!="停止")throw new Exception("stalled decoder delivered a command");
       stops++;
     };
     now=unchecked(start+799);queue.CheckDecodedAge(0,start);
     if(engine.CatchingUp)throw new Exception("early decoder deadline");
     now=unchecked(start+800);queue.CheckDecodedAge(0,start);
     now=unchecked(start+5292);queue.CheckDecodedAge(0,start);
     engine.FinishSegment("打开设置",0);
     engine.FinishSegment("停止",0);
     if(!engine.CatchingUp||alerts!=1||rejected!=1||stops!=1)
       throw new Exception("stalled final packet protection");
     engine.Interrupt(true);engine.CatchingUp=false;
     queue.CheckDecodedAge(0,start);
     if(alerts!=1||engine.CatchingUp)throw new Exception("old decoder delayed new generation");
     Console.WriteLine("PASS last packet stalled without backlog, guarded at 800ms, stop delivered, old generation ignored");
   }
 }
}

partial class Dive {
 sealed class SampleAppsFolder {
   internal int visits;
   public object NameSpace(string key){
     if(key!="shell:::{4234d49b-0245-4df3-b780-3893943456e1}")throw new Exception("unexpected namespace");
     return this;
   }
   public object Items(){return this;}
   public int Count{get{return 3;}}
   public object Item(int i){
     visits++;
     return new {Name=new[]{"Microsoft Edge","Edge Beta","小画板"}[i],Path="test.id."+i};
   }
 }
 static void CheckLaunchWarning(string cause,TextWriter log){
   string warning=status.Text;
   if(!NeedsResultCheck())throw new Exception("unprotected launch warning "+cause+" "+warning);
   var previous=Console.Out;
   using(var captured=new StringWriter()){
     try{
       Console.SetOut(captured);
       var gate=new VoiceGate();
       SpeechEvent(gate,"停止",false);SpeechEvent(gate,"停止",true);
       SpeechEvent(gate,"不对改成打开帮助",false);SpeechEvent(gate,"打开帮助",true);
       Stop(false);
       if(!NeedsResultCheck()||status.Text!=warning||busy||pending!=null||waitingLaunch!=null||
          captured.ToString().Length!=0||input.Text.Length!=0)
         throw new Exception("launch warning replaced or repeated host output "+cause+" "+status.Text+" "+captured);
     }finally{Console.SetOut(previous);}
   }
   log.WriteLine("PASS protected launch warning "+cause+" stop, revision, no duplicate output");
 }
 static void CheckShellLaunch(AppHost fake,AppEntry entry,Action preview,TextWriter log){
   var previous=SynchronizationContext.Current;
   var activate=fake.activate;
   int caller=Thread.CurrentThread.ManagedThreadId;
   try{
     SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(bar.Dispatcher));
     fake.worker=true;
     foreach(string cause in new[]{"ok","stop","pause","edit","timeout","failed"}){
       int sends=0;
       using(var entered=new ManualResetEventSlim())
       using(var release=new ManualResetEventSlim()){
         fake.startLimit=cause=="timeout"?350:4000;
         fake.activate=app=>{
           if(Thread.CurrentThread.ManagedThreadId==caller||Thread.CurrentThread.GetApartmentState()!=ApartmentState.STA||
              !app.Same(entry)||app.item==entry.item)throw new Exception("missing STA or isolated identity");
           Interlocked.Increment(ref sends);entered.Set();
           if(!release.Wait(4500))throw new TimeoutException();
           return cause!="failed";
         };
         preview();Confirm(true);Confirm(true);
         var worker=launching;
         try{
           if(worker==null||!entered.Wait(2200)||!LaunchPending())throw new Exception("app worker unavailable "+status.Text);
           if(cause=="pause")Pause();
           if(cause=="stop")Stop(false);
           if(cause=="edit"){RecordInputChange();RecordInputChange();}
           if(cause=="timeout"){
             LayoutPump(550);
             if(busy||!status.Text.Contains("超时"))throw new Exception("app deadline missing");
             CheckLaunchWarning("app timeout",log);
             try{
               DispatchLaunch(seq,inputChanges,1000,false,()=>{sends++;return true;}).GetAwaiter().GetResult();
               throw new Exception("overlapping browser accepted");
             }catch(LaunchBusyException){}
             preview();Confirm(true);
             if(busy||!status.Text.Contains("尚未完成"))throw new Exception("app overlapped stalled launch");
           }
         }finally{release.Set();}
         if(!worker.Wait(2500))throw new Exception("application worker not drained");
         LayoutPump(70);
         if(sends!=1||busy||paused||pending!=null||waitingLaunch!=null||!pinned||
            cause=="ok"&&!status.Text.Contains("已请求")||cause=="failed"&&!status.Text.Contains("启动应用失败")||
            cause=="edit"&&!status.Text.Contains("已变化")||(cause=="stop"||cause=="pause")&&!status.Text.Contains("可能已发出"))
           throw new Exception("late app launch "+cause+" "+status.Text);
         if(cause!="ok"&&cause!="failed")CheckLaunchWarning("app "+cause,log);
         log.WriteLine("PASS simulated STA activation "+cause+" sends="+sends+" no replay");
       }
     }
   }finally{
     fake.worker=false;fake.activate=activate;fake.startLimit=4000;
     SynchronizationContext.SetSynchronizationContext(previous);
   }
 }
 static void CheckApplicationEdits(AppHost fake,Action preview,TextWriter log){
   var oldFind=fake.find;var activate=fake.activate;
   int launched=0;
   var list=new[]{"小画板","记事本","计算器"}.Select((name,i)=>new AppEntry{
     name=name,identity="mock."+i,item=new byte[]{2,(byte)i,0,0}}).ToArray();
   fake.find=q=>Task.FromResult(list);
   fake.activate=app=>{if(!app.Same(list[2]))throw new Exception("old target");launched++;return true;};
   try{
     foreach(string timing in new[]{"queued","paused","quiet"}){
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=prior=>null;WireVoice(engine);
         preview();
         var initial=reviewingApp;
         foreach(string edit in new[]{"改成记事本","不对改成小画板再换成计算器"}){
           var old=pending;
           if(timing!="quiet"){engine.CaptureSignal(false);engine.SimulateBoundary();}
           if(timing=="paused")LayoutPump(40);
           engine.Transcript(edit.Substring(0,2),false,engine.Revision);
           Confirm(true);
           if(launched!=0||reviewingApp==null)throw new Exception("old preview still active "+timing);
           engine.Transcript(edit,false,engine.Revision);
           engine.Transcript(edit,true,engine.Revision);LayoutPump(75);
           Confirm(false,old);Confirm();
           if(!busy||paused||pending==null||pending==old||reviewingApp==null||!reviewingApp.Displayed()||
              reviewingApp.until!=initial.until||reviewingApp.shown!=initial.shown||!reviewingApp.revised||
              reviewingApp.preview.name!=(edit=="改成记事本"?"记事本":"计算器")||launched!=0)
             throw new Exception("application edit "+timing+" "+edit+" "+status.Text);
           if(timing=="quiet")engine.Interrupt();
         }
         Pause();Confirm();
         if(paused||!reviewingApp.Displayed()||reviewingApp.until!=initial.until||launched!=0)
           throw new Exception("resume changed app approval");
         Stop(false);Mute();
       }
     }
     foreach(string cause in new[]{"expiry","hidden","scope","label","lost","different","unsafe","stop","tail"}){
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=prior=>null;WireVoice(engine);
         preview();
         if(cause=="expiry")reviewingApp.until=DateTime.UtcNow.AddSeconds(-1);
         if(cause=="hidden")Panel("controls",false);
         if(cause=="scope")pinned=false;
         if(cause=="label")status.Text="另一个请求";
         if(cause=="tail")reviewingApp.query.tail="打开帮助";
         engine.Transcript("改成记事本",false,engine.Revision);
         engine.Transcript(cause=="lost"?"启动小画板":cause=="different"?"改成计算器":
           cause=="unsafe"?"改成记事本然后发送":cause=="stop"?"停止":"改成记事本",true,engine.Revision);
         LayoutPump(75);Confirm(true);
         if(busy||pending!=null||launched!=0)throw new Exception("stale application edit "+cause+" "+status.Text);
         Mute();pinned=true;
       }
     }
     preview();var deadline=reviewingApp.until;
     input.Text="换成计算器";Submit();
     if(reviewingApp==null||!reviewingApp.Displayed()||reviewingApp.until!=deadline||launched!=0)
       throw new Exception("typed application edit");
     Confirm(true);Confirm(true);
     if(launched!=1||busy)throw new Exception("edited approval was not one-shot");
     log.WriteLine("PASS app preview edits 3 timings x 2 changes, 9 vetoes, restored deadlines, one explicit typed launch");
   }finally{fake.find=oldFind;fake.activate=activate;Stop(false);Mute();pinned=true;}
 }
 public static void CheckApplications(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   choose=Btn("choose");
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   ((System.Windows.Controls.CheckBox)bar.FindName("auto")).IsChecked=true;
   opt.read=false;pinned=true;
   foreach(var phrase in new[]{"打开微信","请帮我打开计算器","启动记事本","打开应用程序文件资源管理器","打开应用飞书",
     "打开 Edge","启动 Visual Studio Code","帮我打开 QQ 音乐","打开应用设置","打开测试绘图工具"})
     Assert(AppQuery.Parse(phrase)!=null&&!UnclearSpeech(phrase,.95)&&UnclearSpeech(phrase,.60),"app command "+phrase);
   foreach(var phrase in new[]{"别启动记事本","请您不要开启日历","暂时禁止启动浏览器","麻烦你先别打开应用画板",
       "请帮我先不要启动计算器","不要为我启动默认浏览器","服药开启日历","五给我启动日历","打开帮助然后不要启动微信"})
     Assert(SpokenControl(phrase)=="stop"&&AppQuery.First(phrase)==null,"negative app request "+phrase);
   foreach(var phrase in new[]{"输入不要启动浏览器","搜索别开启微信","请填写“请别启动日历”","请您启动小画板","先打开浏览器"})
     Assert(SpokenControl(phrase)=="","literal or allowed launch "+phrase);
   foreach(var phrase in new[]{"打开设置","打开帮助","打开它","打开文件","打开浏览器","启动默认浏览器","切到微信","输入打开微信",
     "别打开微信","打开微信吗","打开微信然后付款","打开计算器不对改成记事本","打开计算器&whoami","启动 x --flag","打开某某.exe",
     @"打开 C:\Windows\app","启动 https://example.invalid","打开../app","打开“微信”","打开应用\n记事本"})
     Assert(AppQuery.Parse(phrase)==null,"excluded from app launch "+phrase);
   var edge=AppQuery.Parse("打开 edge");
   int copied=0;
   var apps=InstalledApplications.Enumerate(edge,new SampleAppsFolder(),obj=>{copied++;return new byte[]{2,0,0,0};});
   var interrupted=new SampleAppsFolder();
   int identifiers=0;
   try{
     InstalledApplications.Enumerate(edge,interrupted,obj=>{identifiers++;return null;},()=>interrupted.visits==0);
     throw new Exception("cancelled catalogue accepted");
   }catch(OperationCanceledException){}
   Assert(interrupted.visits==1&&identifiers==0,"superseded enumeration stopped before copying an identifier");
   Assert(InstalledApplications.ExecuteSize==112&&copied==1&&apps.Length==1&&
     apps[0].name=="Microsoft Edge"&&apps[0].identity=="test.id.0","x64 native layout and mock shell catalogue");
   Assert(edge.Rank("Microsoft Edge")==1&&edge.Rank("Edge")==2&&edge.Rank("Edge Beta")==0&&
     edge.Rank("Knowledge")==0&&edge.Rank("Microsoft\u202e Edge")==0,"prefer exact name, no substrings or hidden marks");
   if(appHost!=null)throw new Exception("real application provider installed in bench");
   var output=Console.Out;
   var messages=new StringWriter();
   int queries=0,launches=0;
   Func<string,string,byte,AppEntry> item=(name,id,v)=>new AppEntry{name=name,identity=id,item=new byte[]{2,v,0,0}};
   var valid=item("小画板","vendor.id",1);
   var current=new[]{valid};
   var fake=new AppHost{
     find=q=>{queries++;return Task.FromResult(current);},
     arm=ms=>{},ready=t=>Task.FromResult(true),
     activate=app=>{launches++;return valid.Same(app);}
   };
   appHost=fake;
   try{
     Console.SetOut(messages);
     Action start=()=>{input.Text="启动小画板";Submit();};
     Action preview=()=>{
       start();
       if(!busy||pending==null||pending.action!="application"||!Shown("controls")||!status.Text.Contains(valid.name))
         throw new Exception("missing app preview "+status.Text);
     };
     preview();
     Receive(json.Serialize(new{action="application",seq}));Receive(json.Serialize(new{action="answer",seq}));
     Confirm(false,pending);Confirm();
     if(launches!=0||queries!=1||pending==null)throw new Exception("implicit consent or model response");
     current=new[]{item("小画板","vendor.id",1)};
     Confirm(true);Confirm(true);
     if(launches!=1||queries!=2||busy||!pinned||!status.Text.Contains("已请求"))throw new Exception("one-shot activation");
     foreach(var invalid in new[]{new AppEntry[0],new[]{valid,valid},new[]{item("小画板","other",1)},
       new[]{item("小画板","vendor.id",2)},new[]{item("小画板预览版","vendor.id",1)}}){
       current=new[]{valid};preview();current=invalid;Confirm(true);
       if(busy||launches!=1||pending!=null)throw new Exception("changed app activated");
     }
     current=new AppEntry[0];start();
     if(busy||!status.Text.Contains("没有找到"))throw new Exception("absent app");
     current=new[]{valid,valid};start();
     if(busy||!status.Text.Contains("多个"))throw new Exception("ambiguous app");
     current=new[]{valid};
     foreach(var cause in new[]{"stop","pause","scope","request","edit","editUndo","expiry","monotonic","takeover","late"}){
       preview();
       if(cause=="stop")Stop(false);
       if(cause=="pause")Pause();
       if(cause=="scope")pinned=false;
       if(cause=="request")requestGeneration++;
       if(cause=="edit")input.Text="保留草稿";
       if(cause=="editUndo"){RecordInputChange();RecordInputChange();}
       if(cause=="monotonic")applicationRequest.shown=unchecked(Environment.TickCount-60000);
       if(cause=="expiry")applicationRequest.until=DateTime.UtcNow.AddSeconds(-1);
       if(cause=="takeover")fake.ready=t=>{Pause();return Task.FromResult(false);};
       var wait=new TaskCompletionSource<AppEntry[]>();
       var find=fake.find;
       if(cause=="late")fake.find=q=>wait.Task;
       if(cause!="pause")Confirm(true);
       if(cause=="late"){Stop(false);wait.SetResult(current);LayoutPump(50);}
       if(launches!=1)throw new Exception("stale app confirmation "+cause);
       Stop(false);input.Clear();pinned=true;fake.find=find;fake.ready=t=>Task.FromResult(true);
     }
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=w=>null;WireVoice(engine);
       var find=fake.find;
       preview();
       var recheck=new TaskCompletionSource<AppEntry[]>();
       fake.find=q=>recheck.Task;
       Confirm(true);
       engine.HeardInput();
       recheck.SetResult(current);LayoutPump(55);
       if(busy||launches!=1||!status.Text.Contains("语音已变化"))throw new Exception("stale app audio approval "+status.Text);
       output.WriteLine("OK finished speech during catalogue recheck cancels activation");
       fake.find=find;Mute();
     }
     var slow=new TaskCompletionSource<AppEntry[]>();
     fake.find=q=>slow.Task;start();Stop(false);
     fake.find=q=>Task.FromResult(current);preview();
     var next=pending;slow.SetResult(new AppEntry[0]);LayoutPump(60);
     if(pending!=next||!busy)throw new Exception("late app search changed next task");
     Stop(false);
     foreach(string corrected in new[]{"启动记事本，不对，改成计算器","开启记事本说错了换成计算器",
       "打开画图不对启动计算器","启动画图不对改为记事本再改成计算器"}){
       if(RevisionTail(corrected)!="启动应用计算器"||!UnclearSpeech(corrected,.69)||UnclearSpeech(corrected,.95))
         throw new Exception("launch revision "+corrected+" -> "+RevisionTail(corrected));
     }
     if(RevisionTail("启动画图不对换成Visual Studio Code")!="启动应用Visual Studio Code"||
        RevisionTail("输入启动画图不对改成计算器")!=null||RevisionTail("填写“启动画图不对改成计算器”")!=null||
        RevisionTail("打开设置不对改成打开帮助")!="打开帮助")throw new Exception("launch revision scope");
     foreach(string bad in new[]{"不对","不对改成","算了","算了改成小画板","不对改成打开浏览器","不对改成发送邮件",
       "不对改成删除文件再改成小画板","不对改成小画板然后点击确认","不对改成小画板.exe","不对改成打开它",
       "不对改成小画板 --help","不对改成https://example.invalid"}){
       if(RevisionTail("启动记事本"+bad)!="")throw new Exception("unsafe app replacement "+bad);
     }
     output.WriteLine("PASS corrected application names, preserved spaces, literal and navigation scope, 12 unsafe or incomplete replacements");
     const string ordered="启动画图，不对，改成小画板，然后";
     foreach(string ask in new[]{"总结一下当前内容","列出三个要点","提取 Visual Studio Code 版本"})
       Assert(RevisionTail(ordered+ask)=="启动应用小画板然后"+ask,"revised question "+ask);
     foreach(string rejected in new[]{"","然后总结","发送邮件","总结然后点击确认","总结并删除文件","总结密码","总结再改成计算器","总结写入笔记"})
       Assert(RevisionTail(ordered+rejected)=="","no action or ambiguous continuation "+rejected);
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=prior=>null;WireVoice(engine);
       const string original="启动记事本",first=original+"不对改成小画板",second=first+"再改成计算器";
       foreach(var pair in new[]{new[]{first,original},new[]{first,original+"不对改成计算器"},
         new[]{second,first},new[]{first+"再改成",first},new[]{first,first+"然后点击确认"},
         new[]{"输入",first},new[]{first,"停止"}}){
         engine.Transcript(pair[0],false,engine.Revision);
         engine.Transcript(pair[1],true,engine.Revision);
         LayoutPump(65);Confirm(true);
         if(busy||pending!=null||launches!=1||applicationRequest!=null)
           throw new Exception("rescored app accepted "+pair[1]+" "+status.Text);
         engine.Interrupt();
       }
       foreach(string partial in new[]{original+"不对改成",original+"不对改成小画",original+"不对改成计算器"}){
         engine.Transcript(partial,false,engine.Revision);LayoutPump(55);
         if(busy||pending!=null||launches!=1)throw new Exception("partial app correction escaped");
         string final=partial.EndsWith("计算器")?partial+"再改成小画板":first;
         engine.Transcript(final,true,engine.Revision);LayoutPump(75);
         if(!busy||pending==null||pending.action!="application"||applicationRequest.query.label!="小画板"||
            !applicationRequest.query.explicitApp||launches!=1)throw new Exception("missing revised app preview "+status.Text);
         Confirm();if(launches!=1||pending==null)throw new Exception("automatic app revision");
         Stop(false);engine.Interrupt();
       }
       Mute();
     }
     output.WriteLine("PASS 7 lost, changed, unsafe or stopped corrections and 3 manual-only previews, no dispatch");
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=prior=>null;WireVoice(engine);
       foreach(string prefix in new[]{"输入","麻烦您先录入","请帮我先查找","给我填入","请暂时别","禁止"}){
         int before=queries;
         engine.Transcript(prefix,false,engine.Revision);
         engine.Transcript("打开小画板",true,engine.Revision);LayoutPump(70);
         if(busy||pending!=null||queries!=before||!status.Text.Contains("打开应用的指令前后不一致"))
           throw new Exception("lost application prefix "+prefix);
         engine.Interrupt();
       }
       engine.Transcript("打开小画板",false,engine.Revision);LayoutPump(70);
       if(busy||pending!=null)throw new Exception("partial activation");
       engine.Transcript("打开小画板",true,engine.Revision);LayoutPump(75);
       if(!busy||pending==null||pending.action!="application")throw new Exception("missing spoken app confirmation");
       engine.Transcript("停止",true,engine.Revision);LayoutPump(75);
       Confirm(true);Mute();
     }
     if(busy||launches!=1||bar.IsVisible||messages.ToString().Contains("\"task\":")||
        messages.ToString().Contains("\"controls\":")||messages.ToString().Contains("vendor.id"))
       throw new Exception("app launch leaked state");
     preview();valid.item[1]=7;Confirm(true);valid.item[1]=1;
     if(busy||launches!=1||!status.Text.Contains("变化"))throw new Exception("in-place target replacement");
     fake.ready=t=>{valid.item[1]=9;return Task.FromResult(true);};
     preview();Confirm(true);valid.item[1]=1;
     if(busy||launches!=1||!status.Text.Contains("失效"))throw new Exception("target changed at dispatch");
     fake.ready=t=>Task.FromResult(true);
     output.WriteLine("PASS item replacement in preview and during readiness rejected");
     CheckApplicationEdits(fake,preview,output);
     CheckShellLaunch(fake,valid,preview,output);
     fake.activate=entry=>false;preview();Confirm(true);
     if(busy||!status.Text.Contains("启动应用失败"))throw new Exception("failed activation misreported");
     fake.find=q=>{throw new IOException("missing provider");};start();
     if(busy||!status.Text.Contains("无法核对"))throw new Exception("missing application provider");
   }finally{Console.SetOut(output);appHost=null;messages.Dispose();pinned=false;}
   Console.WriteLine("PASS app catalogue: exact and qualified names, ambiguity, identity and item replacement, one manual activation");
   Console.WriteLine("PASS app lifecycle: pause, stop, input, takeover, stale request, late scan, expiry, sharing scope, no model payload");
   Console.WriteLine("PASS app voice: partial and lost dictation held, final waits for approval, spoken stop revokes it");
 }
 public static void CheckLocalBrowser(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   var savedModel=opt.model;
   var models=Combo("models");
   opt.model="other/org/model";
   ReadModelChoice();
   Assert(opt.model=="other/org/model","settings before model discovery");
   Receive("{\"models\":[\"base/model\"]}");
   ReadModelChoice();
   Assert(opt.model=="other/org/model"&&models.SelectedItem is System.Windows.Controls.ComboBoxItem,"unavailable model retained");
   Receive("{\"models\":[\"base/model\",\"other/org/model\"]}");
   Assert(models.SelectedIndex==1&&opt.model=="other/org/model","model restored");
   models.SelectedIndex=0;ReadModelChoice();
   Assert(opt.model=="base/model","explicit model selection");
   opt.model=null;
   Receive("{\"models\":[\"first/default\"]}");
   Assert(opt.model=="first/default","initial model");
   opt.model=savedModel;
   choose=Btn("choose");
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   input.TextChanged+=delegate{RecordInputChange();};
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   var auto=(System.Windows.Controls.CheckBox)bar.FindName("auto");
   opt.read=false;
   foreach(string name in new[]{"收藏夹","历史记录","扩展程序","开发者工具","Reading List","标签组 37"}){
     var single=new Item{id=0,name=name,kind="Button"};
     var items=new System.Collections.Generic.List<Item>{single};
     foreach(var style in new[]{"帮我指出@","标出@","把@圈出来","箭头指向@","@在哪儿","@在哪里"}){
       var phrase=style.Replace("@",name);
       var action=style.Contains("圈")||style.Contains("标")?"circle":style.Contains("箭头")?"arrow":"point";
       var tail=BrowserTail("打开浏览器然后"+phrase);
       if(tail==null)throw new Exception("missing local marker "+phrase);
       var hint=MarkQuery.Parse(tail);
       var general=Direct(phrase,items,0);
       if(hint==null||hint.Match(items)==null||hint.Match(items).action!=action||general==null||
          general.action!=action||general.id!=0||Direct(phrase,items,1)!=null)throw new Exception("unsafe marker "+phrase);
       items.Add(new Item{id=1,name=name.Replace(" ","").ToUpperInvariant(),kind="Text"});
       if(hint.Match(items)!=null||Direct(phrase,items,0)!=null)throw new Exception("ambiguous local marker "+phrase);
       items.RemoveAt(1);
       single.originalName=name+"（另一项）";
       if(hint.Match(items)!=null)throw new Exception("matched a clipped label "+phrase);
       single.originalName=null;
     }
   }
   foreach(string command in new[]{"打开浏览器","请帮我打开浏览器。","请你启动系统默认浏览器","打开一下默认的浏览器","麻烦您给我打开网页浏览器！"}){
     Assert(BrowserRequest(command)&&!UnclearSpeech(command,.95)&&UnclearSpeech(command,.69),
       "exact local request with confidence guard "+command);
   }
   foreach(string text in new[]{"别打开浏览器","不要打开浏览器","关闭浏览器","打开浏览器吗","怎么打开浏览器",
     "输入打开浏览器","点击打开浏览器","搜索打开浏览器","打开浏览器设置","打开浏览器然后付款","打开浏览器 https://example.invalid",
     "打开浏览器，不对，打开帮助","打开浏览器&calc","打开浏览器 --flag","“打开浏览器”","打开“浏览器”","预演打开浏览器"})
     Assert(!BrowserRequest(text),"no local browser side effect "+text);
   foreach(var text in new[]{"打开浏览器，向下滚动。指出地址栏","先打开浏览器,向下滚动,再指出地址栏","打开浏览器。向下滚动，指出地址栏。"})
     Assert(BrowserTail(text)=="向下滚动然后指出地址栏","punctuated local route "+text);
   foreach(var text in new[]{"打开浏览器，向下滚动，取消","打开浏览器。付款","打开浏览器，，打开帮助","打开浏览器，指出地址栏，打开设置"})
     Assert(BrowserTail(text)==null,"reject entire punctuated route "+text);
   foreach(var text in new[]{"打开浏览器然后指出地址栏","先打开浏览器，接着打开设置。","请帮我打开默认浏览器再向下滚动"}){
     Assert(BrowserIntent(text)&&!String.IsNullOrEmpty(BrowserTail(text))&&UnclearSpeech(text,.69)&&
       !UnclearSpeech(text,.95),"explicit launch and guarded browser follow-up "+text);
   }
   foreach(string weak in new[]{"法餐默认浏览器","舞动浏览器","浏览器","我要打开浏览器","打开浏览器然后向下滚动"})
     Assert(UnclearSpeech(weak,.69)&&UnclearSpeech(weak,Double.NaN),"hold weak browser transcript "+weak);
   foreach(string literal in new[]{"输入打开浏览器","搜索浏览器","请帮我打开浏览器"})
     Assert(!UnclearSpeech(literal,.97),"retain clear literal or explicit command "+literal);
   foreach(var path in new[]{null,"","chrome.exe",@"\\server\chrome.exe",@"C:\foo\..\chrome.exe",
     @"C:\foo.\chrome.exe",@"C:\A \firefox.exe",@"C:\A*\msedge.exe",@"C:\con\chrome.exe",
     @"C:\A?\chrome.exe","C:\\A\u202e\\chrome.exe",
     @"C:\cmd.exe",@"C:\app.bat",@"C:\msedge.exe --flag","\"C:\\Chrome.exe\"",@"C:\bad:chrome.exe"})
     Assert(!BrowserPath(path),"reject unrelated or unsafe executable "+path);
   const string exe=@"C:\Program Files\Browser\chrome.exe";
   foreach(var state in new[]{"open","default","absent","unsupported","missing"}){
     int probes=0,checks=0;
     string result=null;
     try{
       result=ResolveBrowserPath(verb=>{
         probes++;
         if(verb!=(probes==1?"open":null))throw new Exception("unexpected verb");
         if(state=="unsupported")return @"C:\Windows\cmd.exe";
         return state=="absent"||state=="default"&&verb=="open"?null:exe;
       },path=>{checks++;return state!="missing";});
       if(state=="missing")throw new Exception("missing executable allowed");
     }catch(MissingBrowserException){if(state!="missing")throw;}
     Assert(probes==(state=="default"||state=="absent"?2:1)&&
       checks==(state=="absent"||state=="unsupported"?0:1)&&
       BrowserPath(result)==(state=="open"||state=="default"),"simulated HTTPS association "+state);
   }
   var previousHost=browserHost;
   var previousOutput=Console.Out;
   var messages=new StringWriter();
   int launches=0,lookups=0;
   bool bad=false;
   var fake=new BrowserHost{
     arm=ms=>{},delay=ms=>Task.FromResult(0),ready=id=>Task.FromResult(true),inputStamp=()=>0,
     resolve=()=>{lookups++;return Task.FromResult(exe);},
     start=info=>{
       launches++;
       if(info.UseShellExecute||info.FileName!=exe||info.Arguments!="about:blank"||
          info.WorkingDirectory!=@"C:\Program Files\Browser")bad=true;
       return true;
     }
   };
   browserHost=fake;
   try{
     Console.SetOut(messages);
     auto.IsChecked=true;pinned=false;
     Action submit=()=>{input.Text="打开浏览器";Submit();};
     submit();
     if(launches!=1||busy||pending!=null||!status.Text.Contains("已请求")||bad)throw new Exception("local browser dispatch");
     auto.IsChecked=false;submit();
     if(pending==null||!pending.localBrowser||!Shown("controls")||launches!=1||lookups!=1)
       throw new Exception("disabled auto needs confirmation");
     Confirm();Confirm(false,pending);
     if(launches!=1)throw new Exception("browser accepted implicit consent");
     Stop(false);Confirm(true);
     if(busy||launches!=1)throw new Exception("cancelled browser request");
     foreach(string change in new[]{"prompt","button","undo","scope","request"}){
       submit();
       if(change=="prompt")status.Text="不同的请求";
       if(change=="button")Btn("approve").Content="继续";
       if(change=="undo"){input.Text="换个指令";input.Clear();}
       if(change=="scope")pinned=true;
       if(change=="request")requestGeneration++;
       Confirm(true);
       if(busy||launches!=1||pending!=null)throw new Exception("browser stale consent "+change);
       pinned=false;
     }
     previousOutput.WriteLine("PASS browser approval rejected changed prompt, button, edit undo, scope and request");
     var resolveOriginal=fake.resolve;
     foreach(var cause in new[]{"input","expired","missing"}){
       uint userInput=9;
       bool live=true;
       fake.inputStamp=()=>userInput;
       var lookup=new TaskCompletionSource<string>();
       fake.resolve=()=>lookup.Task;
       submit();
       pending.launchLive=()=>live;
       Confirm(true);
       if(cause=="input")userInput++;
       if(cause=="expired")live=false;
       if(cause=="missing")lookup.SetException(new MissingBrowserException());
       else lookup.SetResult(exe);
       LayoutPump(50);
       if(busy||pending!=null||launches!=1||!status.Text.Contains(cause=="missing"?"不可访问":"未启动"))
         throw new Exception("manual lookup invalidation "+cause+" "+status.Text);
     }
     fake.resolve=resolveOriginal;fake.inputStamp=()=>0;
     previousOutput.WriteLine("PASS delayed manual browser lookup rejected user input, expired preview and missing file");
     auto.IsChecked=true;pinned=true;
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=previous=>null;
       WireVoice(engine);
       engine.Transcript("打开浏览器",false,engine.Revision);LayoutPump(60);
       if(launches!=1||pending!=null)throw new Exception("partial launched browser");
       engine.Transcript("打开浏览器",true,engine.Revision);LayoutPump(80);
       if(launches!=1||!busy||pending==null||!pending.localBrowser||!Shown("controls"))throw new Exception("voice preview missing");
       Confirm(true);Confirm(true);
       if(!pinned||launches!=2||busy||pending!=null||bad)throw new Exception("pinned voice approval was not one-shot");
       input.Text="保留草稿";
       // A duplicate final still belongs to the request that was just
       // approved. Only a new decoder segment may append to a new draft.
       engine.Transcript("打开浏览器",true,engine.Revision);LayoutPump(60);
       if(launches!=2||busy||pending!=null||input.Text!="保留草稿")
         throw new Exception("old browser final escaped: launches="+launches+" busy="+busy+" draft="+input.Text);
       engine.SimulateBoundary();
       engine.Transcript("打开浏览器",true,engine.Revision);LayoutPump(60);
       if(launches!=2||busy||pending!=null)throw new Exception("dictation started an action: launches="+launches);
       if(input.Text!="保留草稿打开浏览器")throw new Exception("new dictation was not appended exactly once: "+input.Text);
       previousOutput.WriteLine("OK old browser final ignored, new dictation appended once, simulated launches="+launches);
       Mute();input.Clear();
     }
     pinned=false;
     foreach(string transition in new[]{"stop","pause","replace","autoOff","pin","takeover"}){
       var wait=new TaskCompletionSource<int>();
       fake.delay=ms=>wait.Task;
       submit();
       if(!busy||launches!=2)throw new Exception("launch before wait");
       if(transition=="stop")Stop(false);
       if(transition=="pause")Pause();
       if(transition=="replace")requestGeneration++;
       if(transition=="autoOff")auto.IsChecked=false;
       if(transition=="pin")pinned=true;
       if(transition=="takeover")fake.ready=id=>{Pause();return Task.FromResult(false);};
       wait.SetResult(1);LayoutPump(55);
       if(launches!=2)throw new Exception("stale browser callback "+transition);
       if((transition=="pin"||transition=="autoOff")&&(pending==null||!Shown("controls")))throw new Exception("missing consent "+transition);
       Stop(false);auto.IsChecked=true;pinned=false;
     }
     fake.delay=ms=>Task.FromResult(0);fake.ready=id=>Task.FromResult(true);
     var delayed=new TaskCompletionSource<string>();
     fake.resolve=()=>delayed.Task;submit();Stop(false);
     fake.resolve=()=>Task.FromResult((string)null);submit();
     delayed.SetResult(exe);LayoutPump(60);
     if(launches!=2||busy||!status.Text.Contains("无法识别"))throw new Exception("missing handler or late result");
     var held=new TaskCompletionSource<string>();
     int calls=0;
     fake.resolve=()=>{calls++;return held.Task;};
     for(int i=0;i<12;i++){
       submit();
       if(i>=2&&(busy||!status.Text.Contains("查询仍未返回")))throw new Exception("browser query overflow");
       Stop(false);
     }
     if(calls!=2||launches!=2)throw new Exception("unbounded browser lookups");
     held.SetResult(exe);LayoutPump(80);
     if(calls!=2||launches!=2)throw new Exception("queued browser replay");
     previousOutput.WriteLine("OK browser lookup pressure requests=12 providers=2 late launches=0");
     fake.resolve=()=>Task.FromResult(@"C:\Windows\cmd.exe");submit();
     if(launches!=2||busy||!status.Text.Contains("无法识别"))throw new Exception("unsupported handler");
     fake.resolve=()=>Task.FromResult(exe);
     fake.start=info=>{throw new IOException("simulated launch error");};submit();
     if(busy||!status.Text.Contains("无法启动"))throw new Exception("start failure was not surfaced");
     foreach(int code in new[]{0,27}){
       var probe=new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe"),"/d /c exit "+code){
         UseShellExecute=false,CreateNoWindow=true,WindowStyle=System.Diagnostics.ProcessWindowStyle.Hidden};
       using(var child=System.Diagnostics.Process.Start(probe)){
         if(!child.WaitForExit(3000))throw new Exception("exit fixture timeout");
         try{
           if(!ObserveBrowserStart(child)||code!=0)throw new Exception("exit status was ignored");
         }catch(BrowserExitException e){
           if(code==0||!e.Message.Contains("代码 27"))throw;
         }
       }
     }
     using(var self=System.Diagnostics.Process.GetCurrentProcess()){
       if(!ObserveBrowserStart(self)||ObserveBrowserStart(null))throw new Exception("running or missing process");
     }
     previousOutput.WriteLine("PASS hidden exit probes 0,27, running and missing process");
     CheckBrowserWorker(fake,previousOutput);
     CheckBrowserHandoff(fake,exe,previousOutput);
     CheckBrowserConflict(fake);
     fake.start=info=>{launches++;return true;};
     foreach(string cue in new[]{"capture","stop","pause"}){
       Stop(false);pinned=false;auto.IsChecked=true;input.Clear();int before=launches,signalled=0;
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=w=>null;WireVoice(engine);
         fake.ready=id=>{
           signalled++;
           if(cue=="capture")engine.CaptureSignal(false);
           else engine.Transcript(cue=="stop"?"停止":"暂停",false,engine.Revision);
           return Task.FromResult(true);
         };
         submit();LayoutPump(50);
         if(signalled!=1||launches!=before||engine.OnsetQueued||cue=="stop"&&busy||cue!="stop"&&!paused)
           throw new Exception("simulated browser started over "+cue+" "+status.Text);
         Mute();
       }
     }
     if(bar.IsVisible||messages.ToString().Contains("\"task\":")||messages.ToString().Contains("\"controls\":"))
       throw new Exception("unexpected UI or model payload");
   }finally{Console.SetOut(previousOutput);browserHost=previousHost;messages.Dispose();}
   Console.WriteLine("PASS local browser: typed, voice, no task payload, manual consent, stop, takeover, failure and stale result; fake launches="+launches);
   Console.WriteLine("PASS browser handoff: unsupported requests, pin, wrong process, expiry, replacement, duplicate continue, delayed checks and local-only window scan");
   Console.WriteLine("PASS six three-step browser routes stopped during first scan after editing, six unsupported chains rejected");
   Console.WriteLine("PASS 36 marker combinations across browser and general controls, duplicate and clipped names, takeover during scan");
   Console.WriteLine("PASS late capture, stop and pause prevented dispatch after the simulated readiness check");
   Console.WriteLine("PASS browser speech: low verb scores, partial dictation, lost negatives and stale callbacks");
 }
 public static void CheckWebSearch(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   choose=Btn("choose");input=(System.Windows.Controls.TextBox)bar.FindName("input");
   input.TextChanged+=delegate{RecordInputChange();};
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");opt.read=false;
   var auto=(System.Windows.Controls.CheckBox)bar.FindName("auto");
   const string exe=@"C:\Program Files\Browser\chrome.exe";
   const string simple="打开浏览器，然后用百度搜索 C++ & WPF #4";
   const string shortBaidu="用百度搜索 C++ 教程";
   const string heardBing="用碧莹搜索青岛地铁";
   const string cleanBing="用必应搜索青岛地铁";
   if(WebSearch.Parse(heardBing)!=null||BrowserIntent(heardBing)||WebSearch.Suggest(heardBing)!=cleanBing||
      WebSearch.Suggest("帮我用碧莹搜索碧莹")!="帮我用必应搜索碧莹"||
      WebSearch.Suggest("用百度搜索用碧莹搜索")!=null||WebSearch.Suggest("用碧莹搜索天气然后付款")!=null||
      WebSearch.Suggest("输入"+heardBing)!=null||WebSearch.Suggest("不要"+heardBing)!=null||
      !UncertainPolarity("我要"+heardBing))throw new Exception("provider guess escaped edit-only scope");
   var heard=new WebSpeech();
   const string revisedPrefix="用百度搜索天气不对改成";
   if(!heard.Accept(revisedPrefix+"北京",false,71)||heard.Accept(revisedPrefix+"上海",true,71)||
      heard.Accept(revisedPrefix+"北京",true,71)||!heard.Accept(revisedPrefix+"上海",false,72)||
      !heard.Accept(revisedPrefix+"上海天气，再换成南京天气",true,72))
     throw new Exception("search rescore lost or fabricated a correction");
   if(!heard.Accept(heardBing,false,1)||!heard.Accept(cleanBing,true,1)||heard.Accept("点击提交",true,1)||
      heard.Accept(shortBaidu,true,1)||!heard.Accept(cleanBing+"然后",false,2)||
      heard.Accept(cleanBing,true,2)||!heard.Accept(cleanBing+"然后总结前三条",true,2)||
      !heard.Accept(shortBaidu,true,3))throw new Exception("search continuation changed");
   const string prefixSearch="打开浏览器然后搜索青岛地铁";
   if(!heard.Accept(prefixSearch,false,4)||!heard.Accept("用浏览器搜索青岛地铁",true,4)||
      !heard.Accept(prefixSearch+"并总结",false,5)||heard.Accept(prefixSearch,true,5)||
      !heard.Accept("用百度搜索“青岛然后上海”",false,6)||!heard.Accept(shortBaidu,true,6))
     throw new Exception("continuation was taken from a prefix or a quote");
   const string shortUrl="https://www.baidu.com/s?wd=C%2B%2B%20%E6%95%99%E7%A8%8B";
   const string question="总结前三条结果";
   const string combined="用浏览器搜索 Windows 11，然后"+question;
   const string bing="https://www.bing.com/search?q=Windows%2011";
   const string baidu="https://www.baidu.com/s?wd=C%2B%2B%20%26%20WPF%20%234";
   foreach(var wording in new[]{combined,"打开浏览器搜索 Windows 11 并总结前三条结果",
       "请你打开默认浏览器接着必应搜一下 Windows 11 再总结前三条结果",
       "请帮我在浏览器里用 Bing 搜索 Windows 11，然后总结前三条结果。"}){
     var query=WebSearch.Parse(wording);
     if(query==null||query.url!=bing||query.question!=question||!BrowserIntent(wording)||
        BrowserEndpoint(wording)||!UnclearSpeech(wording,.69)||UnclearSpeech(wording,.95))
       throw new Exception("search parsing "+wording);
   }
   var reject=new[]{"别打开浏览器搜索例子","输入打开浏览器然后搜索例子","搜索打开浏览器","打开浏览器",
     "打开浏览器然后付款","用浏览器搜索","用浏览器搜索“”","用浏览器搜索“引号","用浏览器搜索密钥",
     "用浏览器搜索--flag","用浏览器搜索https://example.invalid","用浏览器搜索我的验证码",
     @"用浏览器搜索C:\temp\file","用浏览器搜索a\nb","用浏览器搜索a\u202eb","用浏览器搜索停止",
     "用浏览器搜索例子然后关麦","用浏览器搜索例子然后点击结果","用浏览器搜索例子再发送邮件",
     "用浏览器搜索例子然后总结一下然后保存","用浏览器搜索例子不对改成其他",
     "用浏览器搜索例子然后把摘要追加到记录","用浏览器搜索"+new string('词',257),
     "用百度搜索例子不对改成点击提交","用必应搜索例子不对改成用百度搜索天气",
     "百度搜索例子说错了换成","上网搜索天气然后付款","上网搜索天气不对改成天气然后打开设置",
     "请别用百度搜索上海天气","输入用百度搜索天气","搜索用必应搜索青岛地铁","搜索上海天气"};
   foreach(var phrase in reject)if(WebSearch.Parse(phrase)!=null)throw new Exception("invalid search parsed "+phrase);
   foreach(var phrase in new[]{"请别用百度搜索上海天气","不要用浏览器搜索天气","不用上网搜地铁",
       "不用碧莹搜索上海天气","别搜一下青岛地铁","不要用碧莹搜索青岛地铁","先别用 碧莹 搜索天气"}){
     if(!WebSearch.Veto(phrase)||SpokenControl(phrase)!="stop")throw new Exception("lost veto "+phrase);
   }
   if(WebSearch.Suggest("用 碧莹 搜索 青岛 地铁")!="用必应搜索 青岛 地铁"||
      WebSearch.Suggest("用百度搜索“用碧莹搜索”")!=null)throw new Exception("search spaces or quote lost");
   var quoted=WebSearch.Parse("百度搜索“例子不对改成上海”");
   if(quoted==null||quoted.corrected||quoted.query!="“例子不对改成上海”")throw new Exception("quoted correction");
   if(RevisionTail("用百度搜索例子不对改成点击提交")!=null||BrowserIntent("搜索上海天气")||
      BrowserIntent("输入用百度搜索天气"))throw new Exception("search changed task");
   foreach(var literal in new[]{"中文 查询","100% #2 &a=b+@","a   b","\"alpha, beta\"","杭州 ☂ 🌤",new string('词',256)}){
     var query=WebSearch.Parse("用浏览器搜索 "+literal);
     var uri=query==null?null:new Uri(query.url);
     if(uri==null||uri.Host!="www.bing.com"||uri.AbsolutePath!="/search"||uri.Fragment!=""||
        !uri.Query.StartsWith("?q=")||uri.Query.Contains("&")||query.url.IndexOfAny(new[]{' ','"','\\'})>=0||
        Uri.UnescapeDataString(uri.Query.Substring(3))!=literal)throw new Exception("search encoding");
   }
   var previous=browserHost;var prevApp=appHost;
   var output=Console.Out;var transcript=new StringWriter();
   int launches=0,reads=0,checks=0,lookups=0;
   uint stamp=51;
   bool bad=false;
   var page=new Shared{handle=new IntPtr(321),process=71,name="Windows 11 - 结果"};
   var front=CopyWindow(page);
   var fake=new BrowserHost{
     arm=ms=>{},ready=id=>Task.FromResult(true),delay=ms=>Task.FromResult(0),
     resolve=()=>{lookups++;return Task.FromResult(exe);},
     start=info=>{
       launches++;
       if(info.FileName!=exe||info.UseShellExecute||info.WorkingDirectory!=@"C:\Program Files\Browser"||
          info.Arguments!=(task==simple?baidu:task==shortBaidu||task=="用百度搜索C++ 教程"?shortUrl:bing))bad=true;
       return true;
     },
     front=()=>front==null?null:CopyWindow(front),inputStamp=()=>stamp,
     executable=id=>{checks++;return Task.FromResult(id==page.process?exe:@"C:\Other\chrome.exe");}
   };
   var app=new AppHost{arm=ms=>{},delay=ms=>Task.FromResult(0),identity=h=>CopyWindow(front),
     inspect=(h,p,m)=>{
       reads++;
       if(h!=page.handle||p!=page.process||m!=0||!answerOnly||task!=question||!SameWindow(launchPage,front))bad=true;
       return Task.FromResult(ReviewPage("搜索结果条目 "+reads));
     }};
   var resolve=fake.resolve;var lookup=fake.executable;var inspect=app.inspect;
   Action reset=()=>{
     Stop(false);input.Clear();transcript.GetStringBuilder().Clear();last="旧窗口的对话";shared.Clear();
     auto.IsChecked=true;Combo("vision").SelectedIndex=0;pinned=false;
     front=CopyWindow(page);target=new IntPtr(310);pid=66;
     shared.Add(new Shared{handle=target,process=pid,name="旧窗口标题"});
     fake.resolve=resolve;fake.executable=lookup;app.inspect=inspect;
     launches=reads=checks=lookups=0;
   };
   Action<string> submit=command=>{
     if(!BrowserIntent(command))throw new Exception("unexpected non-browser request in fixture");
     input.Text=command;Submit();
   };
   Action begin=()=>{
     reset();submit(combined);
     if(!busy||pending==null||pending.search==null||lookups!=0||launches!=0||!Shown("controls")||
        !status.Text.Contains("必应")||!status.Text.Contains("Windows 11")||!status.Text.Contains(question))
       throw new Exception("missing search approval "+status.Text);
     Confirm(true);
     if(!paused||waitingLaunch==null||!waitingLaunch.webQuestion||launches!=1||checks!=0||reads!=0||
        last!=""||target!=IntPtr.Zero||!status.Text.Contains(Scope()))throw new Exception("missing result review "+status.Text);
   };
   Func<bool> sent=()=>transcript.ToString().Contains("\"controls\":");
   try{
     Console.SetOut(transcript);browserHost=fake;appHost=app;
     reset();submit(shortBaidu);
     if(pending==null||pending.search==null||pending.search.search.url!=shortUrl||launches!=0||lookups!=0||sent())
       throw new Exception("missing short search review "+status.Text);
     Confirm(true);Confirm(true);LayoutPump(30);
     if(launches!=1||lookups!=1||bad||busy||reads!=0||sent()||!status.Text.Contains("尚未确认结果页打开"))
       throw new Exception("short search dispatch "+status.Text);
     var normalStart=fake.start;
     try{
       fake.start=info=>{launches++;throw new BrowserExitException(27);};
       reset();submit(combined);Confirm(true);Confirm(true);
       if(launches!=1||reads!=0||busy||waitingLaunch!=null||pending!=null||!NeedsResultCheck()||
          !status.Text.Contains("代码 27")||sent())throw new Exception("failed search advanced "+status.Text);
       var warning=status.Text;var emitted=transcript.ToString();
       Stop(false);Stop(false);
       if(!NeedsResultCheck()||status.Text!=warning||transcript.ToString()!=emitted||launches!=1)
         throw new Exception("lost exit warning or repeated cancellation");
       output.WriteLine("PASS early search exit: no retry, read, continuation or repeated cancel");
     }finally{fake.start=normalStart;}
     reset();submit(shortBaidu);
     input.Text="请别用百度搜索上海天气";Submit(null,true);Confirm(true);
     if(busy||pending!=null||launches!=0||sent())throw new Exception("typed veto lost");
     foreach(var veto in new[]{"别搜一下北京天气","请不要用碧莹搜索北京天气","不用碧莹搜索北京天气"}){
       reset();submit(shortBaidu);
       if(!WebSearch.Veto(veto))throw new Exception("unsafe test veto "+veto);
       input.Text=veto;Submit();Confirm(true);
       if(busy||pending!=null||launches!=0||sent())throw new Exception("typed veto left a pending search "+veto);
       reset();submit(shortBaidu);
       var cancel=new VoiceGate();
       SpeechEvent(cancel,veto,false);SpeechEvent(cancel,shortBaidu,true);Confirm(true);
       if(busy||pending!=null||launches!=0||sent())throw new Exception("partial veto ignored "+veto);
     }
     reset();var searchGate=new VoiceGate();
     SpeechEvent(searchGate,"用百度搜索杭州天气不对改成",false);
     SpeechEvent(searchGate,"用百度搜索杭州天气不对改成上海天气",true);
     if(pending==null||pending.search==null||!pending.search.search.corrected||pending.search.search.query!="上海天气"||
        pending.search.search.providerName!="百度"||!status.Text.Contains("已更新")||status.Text.Contains("杭州")||
        launches!=0||lookups!=0||sent())throw new Exception("lost search correction "+status.Text);
     const string twice="用百度搜索杭州天气，不对，改成上海天气，再改成北京天气";
     reset();SpeechEvent(new VoiceGate(),twice,true);
     if(pending==null||pending.search==null||!pending.search.search.corrected||pending.search.search.query!="北京天气"||
        pending.search.search.providerName!="百度"||launches!=0||lookups!=0||sent())
       throw new Exception("second correction lost "+status.Text);
     if(SpokenControl(twice+"再改成停止")!="stop"||SpokenControl(twice+"再改成暂停")!="pause"||
        SpokenControl("用百度搜索「再改成停止」")!="")throw new Exception("control scope during corrections");
     reset();
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=old=>null;WireVoice(engine);
       engine.Transcript(twice,false,engine.Revision);
       engine.Transcript("用百度搜索杭州天气不对改成上海天气",true,engine.Revision);LayoutPump(65);
       if(busy||pending!=null||heardReview!=null||!status.Text.Contains("听写或搜索指令前后不一致")||lookups!=0||launches!=0||sent())
         throw new Exception("rescoring discarded a second correction "+status.Text);
       Mute();
     }
     // The user types while the decoder still owns an unfinished phrase.
     // A repeated onset in the same segment must not rebind its late text.
     foreach(bool started in new[]{false,true})
     foreach(bool queued in new[]{false,true})
     foreach(string suffix in new[]{"final","uncertain","empty","conflict","delayed","correction"}){
       reset();
       using(var engine=Offline.PreviewOnlyEngine()){
         int oldSegment=engine.Revision,passed=0;
         engine.ReadWindow=w=>null;
         WireVoice(engine,(word,final)=>{if(final&&SpokenControl(word)=="")passed++;});
         input.Text="草稿";
         if(started)engine.Started(oldSegment);
         engine.Transcript("用百度搜索",false,oldSegment);
         if(!queued)LayoutPump(35);
         submit("用必应搜索武汉地铁");
         var replacement=pending;
         if(replacement==null||replacement.search==null)throw new Exception("missing typed search");
         input.Text="新草稿";
         engine.Started(oldSegment);
         if(!queued)LayoutPump(35);
         if(suffix=="delayed")engine.DelayedReview(oldSegment);
         else if(suffix=="uncertain"||suffix=="empty")engine.Uncertain(suffix=="empty"?"":"用百度搜索上海天气",oldSegment);
         else engine.Transcript(suffix=="conflict"?"点击提交":suffix=="correction"?"不对改成上海天气":"用百度搜索上海天气",true,oldSegment);
         LayoutPump(60);
         if(pending!=replacement||paused||!busy||input.Text!="新草稿"||passed!=0||heardReview!=null||
            !status.Text.Contains("武汉地铁")||lookups!=0||launches!=0||sent()||bar.IsVisible)
           throw new Exception("old speech touched a typed request "+suffix+" "+status.Text);
         engine.Transcript("停止",true,oldSegment);LayoutPump(55);
         if(busy||pending!=null||input.Text!="新草稿"||status.Text!="已停止")throw new Exception("lost live stop after typing");
         engine.SimulateBoundary();engine.Transcript("新内容",true,engine.Revision);LayoutPump(55);
         if(input.Text!="新草稿新内容"||passed!=1||lookups!=0||launches!=0||sent())throw new Exception("lost fresh speech after typing");
         Mute();
       }
     }
     output.WriteLine("PASS 24 typed replacements during speech, late callbacks ignored, stop and fresh dictation retained");
     foreach(var key in new[]{PressKey.None,PressKey.Space}){
       reset();submit("用百度搜索原内容");
       var consent=new ReviewGesture(Btn("approve"),()=>Confirm(true));
       consent.Begin(key);
       input.Text="再改成 C++ 教程";Submit();
       consent.Release(key);consent.Lost(key);consent.Invoke();
       if(lookups!=0||launches!=0||pending==null||pending.search==null||pending.search.search.url!=shortUrl||sent())
         throw new Exception("held approval sent the replacement "+key);
       consent.Begin(key);consent.Release(key);consent.Lost(key);consent.Invoke();LayoutPump(35);
       if(launches!=1||lookups!=1||busy||bad||sent())
         throw new Exception("fresh approval failed "+key+" lookups="+lookups+" launches="+launches+" bad="+bad+" "+status.Text);
     }
     reset();submit(simple);
     if(pending==null||pending.search==null||!status.Text.Contains("百度")||!status.Text.Contains("C++ & WPF #4"))
       throw new Exception("missing baidu approval "+status.Text);
     Confirm();Confirm(false,pending);Panel("controls",false);Confirm(true);Panel("controls",true);
     Receive(json.Serialize(new{seq,action="answer",message="旁路"}));
     if(launches!=0||lookups!=0||pending==null)throw new Exception("implicit search");
     Confirm(true);Confirm(true);LayoutPump(30);
     if(launches!=1||lookups!=1||bad||busy||reads!=0||sent()||!status.Text.Contains("百度"))
       throw new Exception("bad one-shot dispatch "+status.Text);
     reset();pinned=true;submit(simple);
     if(busy||launches!=0||sent())throw new Exception("search escaped pin");
     reset();submit("用浏览器搜索密码");if(busy||sent()||launches!=0)throw new Exception("sensitive search escaped");
     reset();submit(simple);submit(combined);
     if(last.Contains("WPF")||sent()||launches!=0)throw new Exception("unapproved query copied into history");
     foreach(var cause in new[]{"pause","stop","pin","draft","replace","expired","label","takeover","lookupStop","lookupUndo","badHandler","undoBefore","pausedUndo"}){
       reset();submit(simple);
       if(cause=="pausedUndo")Pause();
       if(cause=="undoBefore"||cause=="pausedUndo"){input.Text="另一个问题";input.Clear();}
       if(cause=="pause")Pause();
       if(cause=="stop")Stop(false);
       if(cause=="pin")pinned=true;
       if(cause=="draft")input.Text="保留新指令";
       if(cause=="replace")requestGeneration++;
       if(cause=="expired")pending.search.until=DateTime.UtcNow.AddSeconds(-1);
       if(cause=="label")status.Text="旧标签";
       if(cause=="badHandler")fake.resolve=()=>Task.FromResult(@"C:\app\other.exe");
       var late=new TaskCompletionSource<string>();
       if(cause=="takeover"||cause=="lookupStop"||cause=="lookupUndo")fake.resolve=()=>late.Task;
       Confirm(true);
       if(cause=="lookupUndo"){RecordInputChange();RecordInputChange();}
       if(cause=="takeover")stamp++;
       if(cause=="lookupStop")Stop(false);
       late.SetResult(exe);LayoutPump(20);
       if(launches!=0||sent()||cause=="draft"&&input.Text!="保留新指令")throw new Exception("consent lost "+cause);
       if((cause=="undoBefore"||cause=="pausedUndo")&&(busy||lookups!=0||pending!=null))
         throw new Exception("old search survived edit "+cause);
     }
     reset();submit(simple);
     var oldContext=SynchronizationContext.Current;
     var mainThread=Thread.CurrentThread.ManagedThreadId;
     var stampProvider=fake.inputStamp;
     int workerChecks=0;
     try{
       SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(bar.Dispatcher));
       fake.worker=true;
       fake.inputStamp=()=>{
         if(Thread.CurrentThread.ManagedThreadId==mainThread)return stamp;
         Interlocked.Increment(ref workerChecks);return stamp+1;
       };
       Confirm(true);
       for(int i=0;i<100&&busy;i++)LayoutPump(15);
       if(workerChecks!=1||busy||launches!=0||sent())throw new Exception("worker missed takeover before search");
     }finally{fake.worker=false;fake.inputStamp=stampProvider;SynchronizationContext.SetSynchronizationContext(oldContext);}
     foreach(bool queued in new[]{false,true}){
       reset();
       using(var engine=Offline.PreviewOnlyEngine()){
         int clock=35,passed=0;
         var speechWindow=new SpeechWindow(target,pid);
         engine.ReadWindow=old=>speechWindow;engine.SampleWindow();
         WireVoice(engine,(word,final)=>{if(final){passed++;input.Text="拦截测试";}},ticks:()=>clock);
         submit("用必应搜索杭州天气然后"+question);
         if(reviewingSearch==null||pending==null)throw new Exception("no initial search "+status.Text);
         var deadline=reviewingSearch.until;
         foreach(string term in new[]{"上海天气","青岛地铁","Windows 11"}){
           var before=pending;
           clock+=3000;
           engine.CaptureSignal(false);engine.SimulateBoundary();
           if(!queued)LayoutPump(40);
           string marker=term=="青岛地铁"?"再换成":term=="Windows 11"?"不对改成北京天气再改为":"不对改成";
           foreach(string word in new[]{marker.Substring(0,1),marker.Substring(0,2),marker,marker+term})
             engine.Transcript(word,false,engine.Revision);
           if(!queued)LayoutPump(35);
           engine.Transcript(marker+term,true,engine.Revision);LayoutPump(65);
           Confirm(false,before);Confirm();Confirm(false,pending);
           if(!busy||paused||pending==null||pending==before||pending.search==null||pending.search!=reviewingSearch||
              !pending.search.Displayed()||pending.search.until!=deadline||!pending.search.search.corrected||
              pending.search.search.providerName!="必应"||pending.search.search.query!=term||pending.search.search.question!=question||
              !status.Text.Contains("已更新")||status.Text.Contains("杭州天气")||passed!=0||launches!=0||lookups!=0||sent())
             throw new Exception("spoke edit failed "+term+" queued="+queued+" status="+status.Text+" pass="+passed);
         }
         Pause();Confirm();
         if(paused||pending==null||pending.search==null||!pending.search.Displayed()||pending.search.until!=deadline||
            pending.search.search.url!=bing||!pending.search.search.corrected||launches!=0||lookups!=0||sent())throw new Exception("resume changed search");
         Confirm(true);LayoutPump(35);
         if(launches!=1||lookups!=1||reads!=0||sent()||reviewingSearch!=null||waitingLaunch==null||!paused||bad)
           throw new Exception("corrected search not dispatched exactly once");
         Mute();
       }
     }
     foreach(bool suspended in new[]{false,true}){
       reset();
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=old=>null;WireVoice(engine);
         submit(shortBaidu);
         if(suspended)Pause();
         var oldApproval=reviewingSearch;
         engine.Transcript("改",false,engine.Revision);
         Confirm(true);
         if(oldApproval==null||!oldApproval.changing||oldApproval.Live()||reviewingSearch!=oldApproval||
            paused!=suspended||lookups!=0||launches!=0)throw new Exception("quiet edit changed consent suspended="+suspended+
              " paused="+paused+" lookups="+lookups+" launches="+launches);
         engine.Transcript("改成北京",false,engine.Revision);
         engine.Transcript("改成北京天气再改为上海天气",true,engine.Revision);LayoutPump(75);
         if(paused||reviewingSearch==null||reviewingSearch==oldApproval||!reviewingSearch.Displayed()||
            reviewingSearch.search.query!="上海天气"||reviewingSearch.until!=oldApproval.until||
            launches!=0||lookups!=0||sent())throw new Exception("quiet edit did not replace preview "+status.Text);
         Mute();
       }
     }
     foreach(var cause in new[]{"veto","lost","lostSecond","swapped","shortened","reverted","negative","draft","window","windowReturn","queue","late","expired","label","hidden","pin","stop","replacement","uncertain","unsafe","continuation"}){
       reset();
       using(var engine=Offline.PreviewOnlyEngine()){
         var active=new SpeechWindow(target,pid);engine.ReadWindow=old=>active;engine.SampleWindow();
         int clock=30,passed=0;
         WireVoice(engine,(word,final)=>{if(final&&SpokenControl(word)==""){passed++;input.Text="拦截测试";}},ticks:()=>clock);
         submit(shortBaidu);
         if(reviewingSearch==null)throw new Exception("no approval for "+cause);
         if(cause=="expired"){
           var original=reviewingSearch;
           var until=original.until;
           if(original.Expired(unchecked(original.shown+59999))||!original.Expired(unchecked(original.shown+60000)))
             throw new Exception("search elapsed clock");
           engine.ReadWindow=old=>{original.until=DateTime.UtcNow.AddSeconds(-1);return active;};
           if(original.Available(true)||original.until==until)throw new Exception("expired during search origin read");
           original.until=until;engine.ReadWindow=old=>active;
           Console.WriteLine("PASS search elapsed deadline and expiry during origin check");
         }
         engine.CaptureSignal(false);engine.SimulateBoundary();LayoutPump(35);
         if(!paused||reviewingSearch==null)throw new Exception("pause lost preview "+cause);
         if(cause=="negative")engine.Transcript("不要",false,engine.Revision);
         if(cause!="continuation")engine.Transcript("不对改成",false,engine.Revision);
         if(cause=="lostSecond")engine.Transcript("不对改成上海天气再改成北京天气",false,engine.Revision);
         if(cause=="reverted")engine.Transcript("不对改成上海天气",false,engine.Revision);
         if(cause=="swapped"||cause=="reverted")engine.Transcript("不对改成北京",false,engine.Revision);
         if(cause=="shortened")engine.Transcript("不对改成上海天气预报",false,engine.Revision);
         if(cause=="draft")input.Text="用户输入";
         if(cause=="window"||cause=="windowReturn"){
           active=new SpeechWindow(new IntPtr(987),77);engine.SampleWindow();
           if(cause=="windowReturn"){active=new SpeechWindow(target,pid);engine.SampleWindow();}
         }
         if(cause=="queue"){engine.BeginBacklog();engine.CatchingUp=false;}
         if(cause=="expired")reviewingSearch.until=DateTime.UtcNow.AddSeconds(-1);
         if(cause=="label")status.Text="旧消息";
         if(cause=="hidden")Panel("controls",false);
         if(cause=="pin")pinned=true;
         string change=cause=="veto"?"停止":cause=="unsafe"?"不对改成提交订单":cause=="lost"?"上海天气":cause=="continuation"?"然后付款":"不对改成上海天气";
         if(cause=="uncertain")engine.Uncertain(change,engine.Revision);
         else engine.Transcript(change,true,engine.Revision);
         if(cause=="late")clock+=801;
         if(cause=="stop")Stop();
         if(cause=="replacement")submit(combined);
         LayoutPump(65);
         if(cause=="replacement"){
           if(pending==null||pending.search==null||pending.search.search.url!=bing)throw new Exception("late edit replaced newer preview");
         }else if(busy||pending!=null||reviewingSearch!=null)throw new Exception("stale edit "+cause+" "+status.Text);
         if(passed!=0||lookups!=0||launches!=0||sent()||cause=="draft"&&input.Text!="用户输入")
           throw new Exception("edit escaped review "+cause+" "+status.Text);
         Mute();
       }
     }
     reset();submit("用百度搜索旧的词");
     Pause("正在输入新指令");
     if(reviewingSearch==null||!SpeechBoundary.EditIntent("改成 C++ 教程"))throw new Exception("missing typed edit");
     input.Text="改成 C++ 教程";Submit();
     if(pending==null||pending.search==null||pending.search.search.url!=shortUrl||!pending.search.search.corrected||
        input.Text!=""||lookups!=0||launches!=0||sent())throw new Exception("typed edit lost punctuation "+status.Text);
     input.Text="不对改成上海天气然后付款";Submit();
     if(busy||pending!=null||reviewingSearch!=null||lookups!=0||launches!=0||sent())throw new Exception("typed continuation executed");
     reset();auto.IsChecked=false;SpeechEvent(new VoiceGate(),simple,true);
     if(pending==null||pending.search==null||lookups!=0)throw new Exception("missing spoken search");
     SpeechEvent(new VoiceGate(),"停止",true);Confirm(true);
     if(busy||launches!=0||sent())throw new Exception("spoken stop ignored");
     reset();pinned=true;
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=old=>null;WireVoice(engine);
       engine.Transcript("请不要",false,engine.Revision);engine.Transcript(combined,true,engine.Revision);LayoutPump(55);
       if(busy||launches!=0||sent()||!status.Text.Contains("前后不一致"))throw new Exception("lost search veto "+status.Text);
       Mute();
     }
     foreach(string changed in new[]{"打开浏览器","点击提交",shortBaidu,cleanBing,heardBing+"然后付款"}){
       reset();pinned=true;input.Text="原草稿";
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=old=>null;WireVoice(engine);
         engine.Transcript(heardBing+(changed==cleanBing?"然后总结":""),false,engine.Revision);
         engine.Transcript(changed,true,engine.Revision);LayoutPump(65);
         if(busy||launches!=0||sent()||input.Text!="原草稿"||heardReview!=null)throw new Exception("lost provider or continuation "+changed);
         Mute();
       }
     }
     reset();pinned=true;
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=old=>null;WireVoice(engine);
       engine.Transcript(heardBing,false,engine.Revision);engine.Transcript(heardBing,true,engine.Revision);LayoutPump(65);
       if(heardReview==null||!heardReview.prompt.Contains(heardBing)||heardReview.draft!=cleanBing||
          input.Text!=""||busy||pending!=null||launches!=0||sent())throw new Exception("provider review bypassed "+status.Text);
       var edit=new ReviewGesture(Btn("editHeard"),EditHeard);
       edit.Begin(PressKey.None);
       if(!OfferHeard(heardBing,cleanBing,true))throw new Exception("failed to replace suggestion");
       edit.Release(PressKey.None);edit.Invoke();
       if(heardReview==null||input.Text!="")throw new Exception("held edit accepted a replaced suggestion");
       edit.Invoke();
       if(input.Text!=cleanBing||busy||pending!=null||sent())throw new Exception("provider edit executed");
       Mute();
     }
     begin();
     SpeechEvent(new VoiceGate(),"继续",true);Confirm();
     Panel("controls",false);Confirm(true);Panel("controls",true);
     if(reads!=0||checks!=0||!paused||sent())throw new Exception("voice approved reading");
     front.process++;Confirm(true);
     if(reads!=0||checks!=1||!paused||sent())throw new Exception("wrong browser accepted");
     front=CopyWindow(page);Confirm(true);LayoutPump(30);
     var payload=transcript.ToString();
     if(!busy||paused||!answerOnly||!sent()||!payload.Contains("\"task\":\""+question+"\"")||
        !payload.Contains("\"answerOnly\":true")||payload.Contains("旧窗口")||!payload.Contains("搜索结果条目 1")||
        payload.Contains("用浏览器搜索")||launches!=1||reads!=1||checks!=2||bad)throw new Exception("bad read scope "+payload);
     Receive(json.Serialize(new{seq,action="wait"}));LayoutPump(30);
     if(!busy||launches!=1||reads!=2||!transcript.ToString().Contains("搜索结果条目 2"))throw new Exception("refresh replayed search");
     Receive(json.Serialize(new{seq,action="switch",window=0}));
     if(busy||launchQuestion!=null||pending!=null||!status.Text.Contains("只查看"))throw new Exception("extra action after read-only request");
     begin();input.Text="别的问题";input.Clear();Confirm(true);
     if(busy||checks!=0||reads!=0||sent())throw new Exception("edited result approval survived");
     begin();front.name="标题不含搜索词";Confirm(true);
     if(!paused||reads!=0||sent()||!status.Text.Contains(front.name))throw new Exception("unmatched title disclosed");
     Confirm(true);LayoutPump(30);
     if(!busy||paused||reads!=1||!sent()||bad)throw new Exception("title review failed");
     begin();front.name="标题不含搜索词";Confirm(true);front.name="不同文档";Confirm(true);
     if(busy||sent()||reads!=0)throw new Exception("switched title accepted");
     foreach(var cause in new[]{"missing handle","missing process"}){
       begin();
       if(cause=="missing handle")front.handle=IntPtr.Zero;else front.process=0;
       Confirm(true);
       if(!paused||checks!=0||reads!=0||sent())throw new Exception("incomplete browser identity "+cause);
     }
     foreach(var ms in new[]{10,20,50}){
       begin();
       using(var done=new ManualResetEventSlim())
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=w=>null;WireVoice(engine);
         using(var queue=new Offline.CaptureQueue(engine,()=>{
           if(!done.Wait(5000))throw new TimeoutException("browser fixture decoder blocked");
         },()=>40)){
           try{
             var identity=new TaskCompletionSource<string>();fake.executable=id=>identity.Task;
             Confirm(true);
             if(waitingLaunch==null||!waitingLaunch.checking)throw new Exception("browser review not pending");
             var loud=new byte[ms*32];
             for(int i=1;i<loud.Length;i+=2)loud[i]=8;
             queue.Accept(loud);
             if(!PossibleOnset())throw new Exception("missing browser speech candidate");
             identity.SetResult(exe);LayoutPump(25);
             if(!paused||waitingLaunch==null||waitingLaunch.checking||reads!=0||sent()||launches!=1||
                !status.Text.Contains("未读取页面"))throw new Exception("browser read during speech "+ms+" "+status.Text);
             queue.Accept(new byte[loud.Length]);
             if(PossibleOnset()||reads!=0||sent())throw new Exception("browser auto resumed after noise");
             fake.executable=lookup;Confirm(true);LayoutPump(30);
             if(reads!=1||launches!=1||!sent())throw new Exception("manual read after noise "+ms+" "+status.Text);
             output.WriteLine("OK browser identity held during "+ms+"ms onset, explicit retry once");
           }finally{engine.Interrupt();done.Set();}
         }
         Mute();
       }
     }
     foreach(var cause in new[]{"model","instructions","mode"}){
       reset();submit(combined);
       string model=opt.model,custom=opt.custom;
       if(cause=="model")opt.model="fixture/other";
       if(cause=="instructions")opt.custom="新指令";
       if(cause=="mode")Combo("vision").SelectedIndex=1;
       Confirm(true);LayoutPump(24);
       opt.model=model;opt.custom=custom;
       if(busy||launches!=0||reads!=0||sent())throw new Exception("stale search preview "+cause);
     }
     output.WriteLine("PASS search preview rejects changed model, instructions or sharing mode before dispatch");
     foreach(var cause in new[]{"stop","pause","stamp","mode","expiry","request","process","handle","title","draft","pin","prompt","button","hidden","model","instructions"}){
       begin();
       string model=opt.model,custom=opt.custom;
       var wait=new TaskCompletionSource<string>();fake.executable=id=>wait.Task;
       Confirm(true);Confirm(true);
       if(waitingLaunch==null||!waitingLaunch.checking||reads!=0||sent())throw new Exception("identity skipped");
       if(cause=="stop")Stop(false);
       if(cause=="pause")Pause();
       if(cause=="stamp")stamp++;
       if(cause=="mode")Combo("vision").SelectedIndex=1;
       if(cause=="expiry")waitingLaunch.until=DateTime.UtcNow.AddSeconds(-1);
       if(cause=="request")requestGeneration++;
       if(cause=="process")front.process++;
       if(cause=="handle")front.handle=new IntPtr(322);
       if(cause=="title")front.name="已变化";
       if(cause=="draft")input.Text="新指令";
       if(cause=="pin")pinned=true;
       if(cause=="prompt")status.Text="另一项请求";
       if(cause=="button")Btn("approve").Content="确认打开";
       if(cause=="hidden")Panel("controls",false);
       if(cause=="model")opt.model="fixture/other";
       if(cause=="instructions")opt.custom="新指令";
       wait.SetResult(exe);LayoutPump(24);
       opt.model=model;opt.custom=custom;
       if(busy||launches!=1||reads!=0||sent())throw new Exception("late identity "+cause);
     }
     output.WriteLine("PASS 16 browser identity interruptions without reading a page");
     const string revisedQuestion="列出 Windows 11 要点";
     foreach(bool failure in new[]{false,true}){
       begin();
       var earlier=waitingLaunch;
       var pendingIdentity=new TaskCompletionSource<string>();
       fake.executable=id=>pendingIdentity.Task;
       Confirm(true);
       if(!earlier.checking)throw new Exception("missing original identity check");
       input.Text="改成概括当前页面再改成"+revisedQuestion;Submit();
       var changed=waitingLaunch;
       if(changed==null||changed==earlier||changed.until!=earlier.until||changed.term!=earlier.term||
          changed.path!=earlier.path||changed.tail!=revisedQuestion||!changed.ReviewVisible())
         throw new Exception("lost revised result question "+status.Text);
       if(failure)pendingIdentity.SetException(new IOException("retired lookup"));else pendingIdentity.SetResult(exe);
       LayoutPump(45);Confirm();
       if(waitingLaunch!=changed||!paused||!changed.ReviewVisible()||reads!=0||sent()||launches!=1)
         throw new Exception("retired lookup touched new question");
       fake.executable=lookup;
       app.inspect=(h,p,m)=>{
         reads++;
         if(h!=page.handle||p!=page.process||m!=0||!answerOnly||task!=revisedQuestion||!SameWindow(launchPage,front))bad=true;
         return Task.FromResult(ReviewPage("新问题的结果"));
       };
       Confirm(true);LayoutPump(35);
       if(!busy||paused||launches!=1||lookups!=1||checks!=1||reads!=1||!sent()||bad||
          !transcript.ToString().Contains(revisedQuestion)||transcript.ToString().Contains(question))
         throw new Exception("wrong revised result scope "+status.Text);
     }
     begin();front.name="未显示查询词";Confirm(true);
     if(waitingLaunch==null||waitingLaunch.candidate==null)throw new Exception("missing reviewed source");
     input.Text="改成"+revisedQuestion;Submit();
     if(waitingLaunch==null||!SameWindow(front,waitingLaunch.candidate))throw new Exception("candidate lost on edit");
     front.name="其他标签";Confirm(true);
     if(busy||launches!=1||reads!=0||sent())throw new Exception("retargeted edited search");
     output.WriteLine("PASS revised search question survives retired identity success and fault, no second search or title substitution");
     foreach(var cause in new[]{"stop","stamp","title","mode","draft","undo"}){
       begin();
       var read=new TaskCompletionSource<View>();app.inspect=(h,p,m)=>read.Task;
       Confirm(true);
       if(!busy||paused||!answerOnly||sent())throw new Exception("missing inspection");
       if(cause=="stop")Stop(false);
       if(cause=="stamp")stamp++;
       if(cause=="title")front.name="切换标签";
       if(cause=="mode")Combo("vision").SelectedIndex=2;
       if(cause=="undo"){RecordInputChange();RecordInputChange();}
       if(cause=="draft")input.Text="新指令";
       read.SetResult(ReviewPage("绝不发送"));LayoutPump(24);
       if(busy||launches!=1||sent()||transcript.ToString().Contains("绝不发送"))throw new Exception("late inspection "+cause);
     }
     if(bad||bar.IsVisible)throw new Exception("unexpected search transport");
   }finally{Stop(false);browserHost=previous;appHost=prevApp;Console.SetOut(output);transcript.Dispose();}
   Console.WriteLine("PASS browser search 4 follow-ups, rejected="+reject.Length+", 6 exact query round trips, two fixed providers");
   Console.WriteLine("PASS heard provider edit only, literal scope, 5 dropped or unsafe tails, no submission");
   Console.WriteLine("PASS quiet search correction revokes pending and suspended approvals before UI delivery");
   Console.WriteLine("PASS 2 x 3 spoken edits before confirmation, 21 interruptions or invalidations, typed C++ and unsafe continuation");
   Console.WriteLine("PASS second revision, rescoring rollback, held mouse and Space approval, same-label edit, new approval only");
   Console.WriteLine("PASS 3 typed + 3 partial vetoes revoke a pending search, prefix and quoted markers ignored");
   Console.WriteLine("PASS direct Baidu C++ query and exact fake dispatch, typed veto, corrected term only, quoted literal");
   Console.WriteLine("PASS edit and clear before approval, paused edit, worker takeover and stale result approval");
   Console.WriteLine("PASS fake launch only, spoken stop, lost negation, no query history or model fallback");
   Console.WriteLine("PASS separate read-only result approval, title mismatch, wait without replay, 11 stale identities and 5 late scans");
 }
 // Replay the recorded words in one queued segment with a draft to prevent
 // foreground discovery. Only an explicit web request can reach Submit.
 // This measures wording and routing, not real-time delivery or focus.
 public static void CheckSearchTranscripts(string xaml,string log){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   choose=Btn("choose");input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");opt.read=false;
   ((System.Windows.Controls.CheckBox)bar.FindName("auto")).IsChecked=false;
   int count=0,positive=0,good=0,wrong=0,unauthorized=0,held=0,transport=0,unrouted=0,edited=0;
   var previous=browserHost;var output=Console.Out;
   var transcript=new StringWriter();
   try{
     browserHost=new BrowserHost{arm=ms=>{},front=()=>null,inputStamp=()=>0,
       resolve=()=>{transport++;return Task.FromResult<string>(null);},
       start=info=>{transport++;return false;}};
     Console.SetOut(transcript);
     foreach(string line in File.ReadLines(log)){
       if(line.StartsWith("matched="))continue;
       var m=Regex.Match(line,@"^\d+ noise=(\d+) expected=(.*?) actual=(.*?) pcmTailMs=.*? partials=(.*?) earlyMs=.*? sourceRound=(\d+) ");
       if(!m.Success)throw new Exception("unexpected replay row");
       int round=Int32.Parse(m.Groups[5].Value),index=(round-1)%12+1;
       string expected=m.Groups[2].Value,actual=m.Groups[3].Value;
       bool requested=index<=6;
       var wanted=WebSearch.Parse(expected);
       if(requested!=(wanted!=null))throw new Exception("fixture changed "+expected);
       count++;if(requested)positive++;
       Stop(false);input.Text="草稿";pinned=true;status.Text="";
       string delivered="",result="held";
       bool manual=false;
       if(actual.Length==0||actual.Contains("|"))held++;
       else{
         using(var engine=Offline.PreviewOnlyEngine()){
           engine.ReadWindow=old=>null;WireVoice(engine);
           bool uncertain=actual.StartsWith("HOLD:");
           if(uncertain||WebSearch.Suggest(actual)!=null)input.Clear();
           foreach(var word in m.Groups[4].Value.Split('|'))if(word.Length!=0)engine.Transcript(word,false,engine.Revision);
           if(uncertain){held++;engine.Uncertain(actual.Substring(5),engine.Revision);}
           else engine.Transcript(actual,true,engine.Revision);
           LayoutPump(75);
           if(busy||pending!=null)throw new Exception("unexpected task on callback "+round);
           if(heardReview!=null){
             if(!requested)throw new Exception("unexpected edit candidate "+round);
             EditHeard();manual=true;delivered=input.Text;
             if(busy||pending!=null||delivered.Length==0)throw new Exception("edit did not stay local "+round);
           }else if(input.Text.StartsWith("草稿"))delivered=input.Text.Substring(2);
           Mute();
         }
         result=delivered==""?(SpokenControl(actual)=="stop"?"stop":"blocked"):"non-web";
         if(!requested&&(index==7||index==10||index==12)&&delivered!="")throw new Exception("negative or stop not blocked "+round);
         if(delivered!=""&&!WebSearch.Intent(delivered))unrouted++;
       }
       input.Clear();pinned=false;
       if(WebSearch.Intent(delivered)&&BrowserIntent(delivered)){
         input.Text=delivered;Submit(null,true);
         var plan=pending==null||pending.search==null?null:pending.search.search;
         if(plan==null)result="rejected";
         else if(!requested){unauthorized++;result="unexpected-preview";}
         else if(plan.url!=wanted.url||plan.question!=wanted.question||plan.corrected!=wanted.corrected){
           wrong++;result="wrong-preview";
         }else if(manual){edited++;result="correct-after-manual-edit-and-resubmit";}
         else{good++;result="correct-preview";}
       }
       if(bar.IsVisible||transport!=0||transcript.ToString().Contains("\"controls\":"))throw new Exception("unexpected transport");
       output.WriteLine("round="+round+" noise="+m.Groups[1].Value+" expected="+expected+" actual="+actual+" result="+result);
     }
   }finally{Stop(false);browserHost=previous;Console.SetOut(output);transcript.Dispose();}
   Console.WriteLine("rows="+count+" directPreview="+good+"/"+positive+" previewAfterManualResubmit="+edited+" wrongPreview="+wrong+
     " unexpectedPreview="+unauthorized+"/"+(count-positive)+" held="+held+" nonWeb="+unrouted+" transport="+transport);
   if(count==0||wrong!=0||unauthorized!=0||good+edited!=positive)throw new Exception("search preview mismatch");
   if(good!=positive)Console.WriteLine("INCOMPLETE direct voice routing. Manual edits and resubmissions were simulated.");
 }
 static void CheckEditProvider(){
   var settings=new System.Windows.Interop.HwndSourceParameters("Isolated selection",460,140){
     WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000080
   };
   using(var host=new System.Windows.Interop.HwndSource(settings)){
     var root=new System.Windows.Controls.StackPanel();
     var edit=new System.Windows.Controls.TextBox{Width=330,Height=45,Text="明天 / 明天 见"};
     int writes=0;
     edit.TextChanged+=delegate{writes++;};
     System.Windows.Automation.AutomationProperties.SetName(edit,"备注");
     root.Children.Add(edit);host.RootVisual=root;root.UpdateLayout();
     var win=new Shared{handle=host.Handle,process=System.Diagnostics.Process.GetCurrentProcess().Id,name="隐藏测试"};
     if(IsWindowVisible(win.handle))throw new Exception("unexpected visible editor");
     var provider=new DraftHost();
     Func<string,SelectionPlan> scan=cmd=>{
       var q=TextEdit.Parse(cmd);
       var plan=ReadEditField(new SelectionPlan{from=win,to=win,label=q.label,edit=q});
       q.Prepare(plan);return plan;
     };
     const string cmd1="把选中的文字改成周五";
     const string cmd2="把「备注」里的「周五」替换为「下周五」";
     edit.Select(5,2);
     int before=writes;
     var plan1=SliderWorker(()=>scan(cmd1));
     Assert(plan1.offset==5&&plan1.length==2&&plan1.output=="明天 / 周五 见","UIA reads actual offset of second identical span");
     edit.Select(0,2);
     bool rejected=false;
     try{SliderWorker(()=>{provider.Commit(plan1,plan1,()=>true);return true;});}
     catch(Exception e){if(!e.Message.Contains("选区已改变"))throw;rejected=true;}
     Assert(rejected&&writes==before&&!plan1.dispatched,"moved selection rejected at last provider check");
     edit.Select(5,2);
     Func<SelectionPlan,string,bool> apply=(plan,cmd)=>SliderWorker(()=>{
       var fresh=scan(cmd);
       provider.Commit(plan,fresh,()=>true);
       return provider.readback(fresh)==plan.output;
     });
     Assert(apply(plan1,cmd1)&&edit.Text=="明天 / 周五 见"&&writes==before+1,"actual selected span only, read back once");
     var plan2=SliderWorker(()=>scan(cmd2));
     Assert(apply(plan2,cmd2)&&edit.Text=="明天 / 下周五 见"&&writes==before+2,"exact field and substring replacement");
     edit.Select(0,2);edit.IsReadOnly=true;rejected=false;
     try{SliderWorker(()=>scan(cmd1));}catch(Exception){rejected=true;}
     Assert(rejected&&writes==before+2&&!IsWindowVisible(win.handle),"read-only selection blocked without showing a window");
   }
 }
 public static void CheckEditing(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");choose=Btn("choose");
   input.TextChanged+=delegate{RecordInputChange();};
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");opt.read=false;
   Combo("vision").SelectedIndex=0;
   const string replace="把选中的文字改成周五";
   const string exact="在「备注」里把 “Project A” 全部替换为 “Project B”";
   Assert(DraftQuery.Intent(replace)&&DraftQuery.Parse(replace).edit.Selection&&
     !UnclearSpeech(replace,.93)&&UnclearSpeech(replace,.69)&&RevisionTail(replace)==null,"local edit requires a scored final");
   Assert(TextEdit.Parse("把选区改为“然后点击提交”").replacement=="然后点击提交"&&
     TextEdit.Parse("把所选文本改成Project B").replacement=="Project B","literal punctuation and unquoted word breaks");
   Assert(!DraftQuery.Intent("把选中的文字追加到笔记")&&!TextEdit.Intent("输入把选区改为周五"),"preserve transfer and dictation");
   BeginRoute("切换到临时笔记然后"+exact);
   Assert(route.Length==2&&route[1]==exact&&LocalTail(route[1]),"edit after switch retains raw quotes and spaces");
   foreach(var bad in new[]{"把选区改为周五然后发送","把选区改成「周五」并提交","把选区改成周五不对改成周六",
     "把选中的文字替换为“周五","把「旧」改为「」","把「验证码」改为「文件」","在「密码」里把选区改成周五",
     "把「明天」替换成「周五」然后按回车","把选区改成「\u202e伪装」"})
     Assert(TextEdit.Intent(bad)&&DraftQuery.Parse(bad)==null,"malformed, chained or sensitive edit held "+bad.Length);
   Func<string,string,int,int,string> change=(cmd,old,offset,length)=>{
     var p=new SelectionPlan{old=old,offset=offset,length=length};
     TextEdit.Parse(cmd).Prepare(p);return p.output;
   };
   Assert(change("把选区转成大写","α ab 🎯",2,2)=="α AB 🎯"&&change("所选内容转为小写","A中B",0,3)=="a中b"&&
     change("选中的文本去掉首尾空格","a  文  b",1,5)=="a文b"&&
     change("把所选文本合并为一行","a甲\r\n 乙b",1,5)=="a甲 乙b","local case, trim and line joining preserve neighbors");
   foreach(var cause in new[]{"duplicate","overlap","surrogate","mark","crlf","emoji","oversize","empty","nochange","missing"}){
     bool blocked=false;
     try{
       if(cause=="duplicate")change("把「旧」改成「新」","旧旧",0,0);
       if(cause=="overlap")change("把「AA」全部替换为「X」","AAA",0,0);
       if(cause=="surrogate")change(replace,"🎯a",0,1);
       if(cause=="mark")change(replace,"e\u0301a",0,1);
       if(cause=="crlf")change(replace,"a\r\nb",0,2);
       if(cause=="emoji")change(replace,"👩\u200d💻",0,2);
       if(cause=="oversize")change(replace,new string('a',4096),3,1);
       if(cause=="empty")change(replace,"a",0,0);
       if(cause=="nochange")change(replace,"周五",0,2);
       if(cause=="missing")change(exact,"Project C",0,0);
     }catch(Exception e){if(e is NullReferenceException)throw;blocked=true;}
     Assert(blocked,"unsafe edit rejected "+cause);
   }
   var previous=browserHost;
   var window=new Shared{handle=new IntPtr(509),process=17,name="临时笔记"};
   var front=CopyWindow(window);
   const string original="私有前文 明天 明天";
   string value=original;
   int at=8,id=7,writes=0,scans=0;uint stamp=10;
   var helper=new DraftHost{
     focus=()=>front.handle,valid=w=>SameWindow(w,front),pressed=()=>false,
     find=label=>{throw new Exception("unexpected other window");},
     preview=field=>Task.FromResult<Func<bool>>(()=>true),
     readEdit=p=>{
       p.field=new Item{kind="Edit",name="备注",rect=new System.Windows.Rect(5,4,190,30)};
       p.fieldId=new[]{id};p.old=value;p.offset=at;p.length=2;return p;
     },
     commit=(plan,fresh,valid)=>{
       if(plan.dispatched||plan.old!=value||!valid())throw new OperationCanceledException();
       plan.dispatched=true;value=plan.output;Interlocked.Increment(ref writes);
     },readback=p=>value
   };
   appHost=new AppHost{drafts=helper,arm=ms=>{},identity=h=>CopyWindow(front),
     inspect=(h,p,m)=>{scans++;throw new Exception("unexpected page capture");}};
   browserHost=new BrowserHost{front=()=>CopyWindow(front),inputStamp=()=>stamp};
   var output=Console.Out;var messages=new StringWriter();
   Action<Func<bool>> until=ready=>{
     var timer=System.Diagnostics.Stopwatch.StartNew();
     while(!ready()&&timer.ElapsedMilliseconds<3000)LayoutPump(10);
     if(!ready())throw new Exception("edit timeout "+status.Text);
   };
   Action<string> preview=cmd=>{
     Stop(false);input.Clear();pinned=false;front=CopyWindow(window);target=window.handle;pid=window.process;
     Combo("vision").SelectedIndex=0;
     at=8;id=7;writes=0;value=cmd==exact?"Project A and Project A":original;
     helper.preview=field=>Task.FromResult<Func<bool>>(()=>true);
     input.Text=cmd;Submit(null,true);until(()=>pending!=null||!busy);
     if(!busy||draft==null||pending==null||pending.action!="draftPreview"||!Shown("controls")||writes!=0||
        !status.Text.Contains("本地编辑")||status.Text.Contains("私有前文")||answerOnly||modelView!=null)
       throw new Exception("missing local preview "+status.Text);
   };
   try{
     Console.SetOut(messages);
     preview(replace);
     Confirm();Confirm(false,pending);
     Receive(json.Serialize(new{seq,action="draft",text="不应覆盖",id=0}));
     if(writes!=0||pending==null||!status.Text.Contains("周五"))throw new Exception("edit consent bypass");
     Pause();Confirm();if(pending==null||writes!=0)throw new Exception("resume did not require fresh approval");
     Confirm(true);until(()=>!busy);Confirm(true);
     if(value!="私有前文 明天 周五"||writes!=1||draft!=null)throw new Exception("wrong occurrence "+status.Text);
     var readEdit=helper.readEdit;var writeEdit=helper.commit;
     Assert(ClassicNote.BodyLabel(TextEdit.Parse("把「文本编辑器」里的「周五」替换为「下周一」").label)&&
       !ClassicNote.BodyLabel("另一文本编辑器")&&!ClassicNote.BodyLabel("标题"),"exact Notepad editor alias");
     try{
       foreach(string why in new[]{"star","double","renamed","handle","pid","other","wrong","early","already"}){
         window.name=(why=="already"?"*":"")+"会议.txt - 记事本";
         helper.readEdit=p=>{
           p=readEdit(p);
           if(why!="other")p.targetNote=new ClassicNote{window=p.to,edit=new IntPtr(999)};
           return p;
         };
         helper.commit=(plan,fresh,valid)=>{
           writeEdit(plan,fresh,valid);
           front.name=(why=="double"?"**":"*")+front.name;
           if(why=="renamed")front.name+="2";
           if(why=="handle")front.handle=new IntPtr(510);
           if(why=="pid")front.process++;
           if(why=="wrong")value="不同内容";
         };
         preview(replace);
         if(why=="early")front.name="*"+front.name;
         Confirm(true);until(()=>!busy);Confirm(true);
         if(writes!=(why=="early"?0:1)||status.Text.Contains("已填写并核对")!=(why=="star")||
            why!="early"&&why!="star"&&!NeedsResultCheck())throw new Exception("note readback "+why+" "+status.Text);
         output.WriteLine("PASS local Notepad readback "+why+" writes="+writes);
       }
     }finally{helper.readEdit=readEdit;helper.commit=writeEdit;window.name="临时笔记";}
     preview(exact);
     if(!status.Text.Contains("全部 2 处")||draft.preview.label!="备注")throw new Exception("missing count or field");
     Confirm(true);until(()=>!busy);
     if(writes!=1||value!="Project B and Project B")throw new Exception("replace all "+status.Text);
     foreach(string cause in new[]{"single","all","voice","quoted","moved","id","content","expired","unsafe","multiple","sensitive","field","stop"}){
       bool all=cause=="all"||cause=="multiple";
       preview(all?exact:replace);
       var initial=draft;
       var press=new ReviewGesture(Btn("approve"),()=>Confirm(true));
       press.Begin(PressKey.None);
       if(cause=="moved")at=5;
       if(cause=="id")id++;
       if(cause=="content")value="私有新文 明天 明天";
       if(cause=="expired")initial.until=DateTime.UtcNow.AddSeconds(-1);
       if(cause=="multiple")value+=" and Project A";
       if(cause=="voice"||cause=="stop"){
         using(var engine=Offline.PreviewOnlyEngine()){
           engine.ReadWindow=w=>null;WireVoice(engine);
           Pause("暂停核对");
           engine.Transcript("改成",true,engine.Revision);LayoutPump(30);
           if(reviewingDraft==null||!reviewingDraft.awaitingTail)throw new Exception("local edit marker");
           engine.SimulateBoundary();
           engine.Transcript(cause=="stop"?"停止":"周六",true,engine.Revision);
           until(()=>!busy||draft!=initial&&pending!=null);
           Mute();
         }
       }else{
         input.Text=cause=="all"?"改成「Project C」":cause=="unsafe"?"改成周六然后发送":
           cause=="sensitive"?"改成「验证码」":cause=="field"?"改成追加到笔记的记录":
           cause=="quoted"?"改成「然后点击提交」":"这处改为周一，再改为周六";
         Submit();until(()=>!busy||draft!=initial&&pending!=null);
       }
       press.Release(PressKey.None);press.Invoke();Confirm();
       if(writes!=0||scans!=0||status.Text.Contains("私有前文"))throw new Exception("stale local approval "+cause);
       if(cause!="single"&&cause!="all"&&cause!="voice"&&cause!="quoted"){
         if(busy||draft!=null||pending!=null)throw new Exception("stale local revision "+cause);
         continue;
       }
       string replacement=all?"Project C":cause=="quoted"?"然后点击提交":"周六";
       if(draft==null||draft==initial||draft.until!=initial.until||draft.text!=replacement||!draft.Displayed()||
          !status.Text.EndsWith("\n"+replacement,StringComparison.Ordinal)||draft.preview.matches!=(all?2:1))
         throw new Exception("wrong edited replacement "+cause+" "+status.Text);
       Confirm(true);until(()=>!busy);Confirm(true);
       if(value!=(all?"Project C and Project C":"私有前文 明天 "+replacement)||writes!=1)
         throw new Exception("wrong edited value "+cause+" "+status.Text);
     }
     output.WriteLine("PASS 13 local edit revisions, literal quote and spaces, replace all, split paused speech, old field and selection checks, stop");
     foreach(var cause in new[]{"moved","content","id","window","mode","input","expired","stop","takeover","request","cursor"}){
       preview(replace);
       if(cause=="moved")at=5;
       if(cause=="content")value="新内容";
       if(cause=="id")id++;
       if(cause=="window")front.name="另一文档";
       if(cause=="mode")Combo("vision").SelectedIndex=1;
       if(cause=="input")input.Text="用户草稿";
       if(cause=="expired")draft.until=DateTime.UtcNow.AddSeconds(-1);
       if(cause=="stop")Stop(false);
       if(cause=="takeover")helper.preview=x=>{stamp++;return Task.FromResult<Func<bool>>(()=>true);};
       if(cause=="request")requestGeneration++;
       if(cause=="cursor")helper.preview=x=>{throw new OperationCanceledException();};
       Confirm(true);until(()=>!busy);
       if(writes!=0||pending!=null||draft!=null)throw new Exception("stale edit committed "+cause);
     }
     if(scans!=0||messages.ToString().Contains("\"task\"")||messages.ToString().Contains("私有前文")||
        last.Contains("Project A")||bar.IsVisible)throw new Exception("edit leaked context or UI");
   }finally{Stop(false);Console.SetOut(output);messages.Dispose();appHost=null;browserHost=previous;pinned=false;}
   Console.WriteLine("PASS local edit preview, exact replace all, one approval, 11 invalidations including cursor loss, no page or model request");
   CheckEditProvider();
   Console.WriteLine("PASS isolated UIA selection offsets, cancellation, exact replacement and readback");
 }
 public static void CheckDraft(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");choose=Btn("choose");
   input.TextChanged+=delegate{RecordInputChange();};
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");opt.read=false;
   Combo("vision").SelectedIndex=0;
   const string query="请帮我总结页面中 Project A 的三项结论，然后把摘要追加到「会议笔记」的「记录」";
   const string follow="把你刚才的回答另起一行追加到会议笔记的记录";
   const string separated="把你刚才的回答，另起一行追加到会议笔记的记录";
   const string content="第一条\n第二条\n然后点击提交";
   var q=DraftQuery.Parse(query);
   Assert(q!=null&&q.append&&!q.previous&&q.field=="记录"&&q.window=="会议笔记"&&
     q.question=="请帮我总结页面中 Project A 的三项结论","question preserves spaces, destination bound separately");
   q=DraftQuery.Parse(follow);
   Assert(q.previous&&q.newLine&&q.append&&q.question=="","reuse the previous answer as text");
   q=DraftQuery.Parse(separated);
   Assert(q!=null&&q.previous&&q.newLine&&q.append&&q.question==""&&q.window=="会议笔记"&&q.field=="记录",
     "pause after explicit answer reference preserves source and write mode");
   q=DraftQuery.Parse("把当前页面总结成三点后写进记事本");
   Assert(q.window=="记事本"&&!q.append&&q.field=="","summary to one unnamed field");
   q=DraftQuery.Parse("提取“姓名，然后部门”两项，填入“我的笔记”的“输入框”");
   Assert(q.question=="提取“姓名，然后部门”两项"&&q.field=="输入框","quoted field does not become a wildcard");
   foreach(string reject in new[]{"不要总结页面然后写入会议笔记","总结页面然后填写到会议笔记的密码",
     "翻译选中的文字然后写入笔记","提取验证码然后追加到笔记","总结页面然后填到笔记然后发送",
     "把刚才的回答写入当前窗口","把刚才的回答发给老板","把它追加到会议笔记",
     "把刚才的回答，先保存，然后追加到会议笔记","把刚才的回答，填入刚才那个窗口",
     "把刚才的回答，写入会议笔记，再提交","把刚才的回答，不要填到会议笔记",
     "写入总结页面然后追加到笔记","总结页面然后写入笔记并提交","总结当前页面然后写入会议笔记？"})
     Assert(DraftQuery.Parse(reject)==null,"reject draft "+reject);
   BeginRoute("切换到资料库然后"+query);
   Assert(route.Length==2&&route[1]==query&&LocalTail(route[1]),"cross-application draft retained after a switch");
   foreach(var label in new[]{"刚才那个窗口","刚才的窗口","刚刚的那个应用","上一个窗口","前一个应用","最初的那个窗口","原来的应用","开始时的窗口","上上个窗口","再上一个应用"}){
     string tail="总结当前页面，然后把摘要另起一行追加到"+label+"的「记录」";
     var parsed=DraftQuery.Parse(tail);
     BeginRoute("切换到资料库然后"+tail,true);
     if(parsed==null||parsed.relative==ReturnTo.None||parsed.relative!=WindowReturn("回到"+label)||
        !parsed.newLine||parsed.window!=label||parsed.field!="记录"||route.Length!=2||!HasWindowReturn(route)||
        DraftQuery.AfterLaunch(tail)!=null)throw new Exception("relative draft routing "+label);
   }
   q=DraftQuery.Parse("总结页面然后追加到「上一个窗口」的记录");
   if(q==null||q.relative!=ReturnTo.None||q.window!="上一个窗口"||
      DraftQuery.Parse("把刚才的回答写入上一个窗口")!=null||
      DraftQuery.Parse("总结页面然后填到刚才那个窗口的密码")!=null||
      DraftQuery.Parse("总结页面然后填到上一个窗口再发送")!=null)throw new Exception("relative target scope");
   Assert(true,"8 route references, quoted literal, no launch, previous-answer, sensitive field or submit bypass");
   Assert(!DraftQuery.Intent("把选中的文字填到笔记")&&SelectionRequest("把选中的文字填到笔记"),
     "selected text keeps the local transfer route");
   var source=new Shared{handle=new IntPtr(340),process=36,name="资料库"};
   var dest=new Shared{handle=new IntPtr(342),process=37,name="会议笔记"};
   var front=CopyWindow(source);var other=CopyWindow(dest);
   var previous=browserHost;uint stamp=30;
   string value="旧内容不能外发";int fieldId=7,reads=0,writes=0,scans=0;
   bool blocked=false,ambiguous=false,pressed=false;
   var helper=new DraftHost{
     focus=()=>front.handle,pressed=()=>pressed,
     preview=x=>Task.FromResult<Func<bool>>(()=>true),
     find=label=>{
       if(ambiguous)throw new Exception("同名窗口");
       return label=="会议笔记"?CopyWindow(other):null;
     },
     valid=w=>SameWindow(w,front)||SameWindow(w,other),
     read=plan=>{
       Interlocked.Increment(ref reads);
       plan.field=new Item{kind="Edit",name=blocked?"API_KEY":"记录",rect=new System.Windows.Rect(1,1,400,120)};
       plan.fieldId=new[]{fieldId};plan.old=value;return plan;
     },
     commit=(plan,fresh,valid)=>{
       if(!valid()||plan.dispatched||plan.old!=value)throw new OperationCanceledException();
       plan.dispatched=true;value=plan.output;Interlocked.Increment(ref writes);
     },readback=plan=>value
   };
   var fake=new AppHost{
     drafts=helper,arm=ms=>{},delay=ms=>Task.FromResult(0),
     identity=h=>h==source.handle?CopyWindow(front):CopyWindow(other),
     inspect=(h,p,m)=>{
       if(h!=source.handle||p!=source.process||m!=0)throw new Exception("unexpected source scope");
       return Task.FromResult(ReviewPage("来源内容"+(++scans)));
     }
   };
   var output=Console.Out;var messages=new StringWriter();
   appHost=fake;browserHost=new BrowserHost{front=()=>CopyWindow(front),inputStamp=()=>stamp};
   var read=helper.read;var commit=helper.commit;var preview=helper.preview;var readback=helper.readback;
   Action reset=()=>{
     Stop(false);messages.GetStringBuilder().Clear();input.Clear();last="旧会话不能外发";
     front=CopyWindow(source);other=CopyWindow(dest);pinned=false;
     Combo("vision").SelectedIndex=0;target=source.handle;pid=source.process;
     shared.Clear();shared.Add(CopyWindow(source));shared.Add(CopyWindow(dest));
     blocked=ambiguous=pressed=false;value="旧内容不能外发";fieldId=7;reads=writes=scans=0;
     helper.read=read;helper.commit=commit;helper.preview=preview;helper.readback=readback;
   };
   Action<string> submit=text=>{input.Text=text;Submit(null,true);};
   Action<Func<bool>> until=ready=>{
     var clock=System.Diagnostics.Stopwatch.StartNew();
     while(!ready()&&clock.ElapsedMilliseconds<2500)LayoutPump(10);
     if(!ready())throw new Exception("timeout "+status.Text);
   };
   Action request=()=>{
     submit(query);
     if(!busy||!answerOnly||draft==null||modelView==null||pending!=null||reads!=0||scans!=1)
       throw new Exception("missing request "+status.Text);
     var sent=messages.ToString();
     if(!sent.Contains("\"draftOnly\":true")||!sent.Contains("来源内容1")||!sent.Contains("Project A")||
       sent.Contains("会议笔记")||sent.Contains("记录")||sent.Contains("旧内容")||sent.Contains("旧会话")||
       sent.Contains("\"windows\"")||sent.Contains("\"last\""))throw new Exception("draft scope leaked");
   };
   Action deliver=()=>{
     Receive(json.Serialize(new{action="draft",seq,text=content}));
     until(()=>pending!=null||!busy);
   };
   Action approve=()=>{Confirm(true);until(()=>!busy);};
   Action prepare=()=>{
     reset();request();deliver();
     if(!busy||pending==null||pending.action!="draftPreview"||writes!=0||reads!=1||
       !status.Text.Contains(content)||!status.Text.Contains("会议笔记")||status.Text.Contains(value))throw new Exception("unsafe preview "+status.Text);
   };
   try{
     Console.SetOut(messages);
     const string relativeDraft="总结当前页面然后把摘要追加到刚才那个窗口的记录";
     reset();submit(relativeDraft);
     if(busy||scans!=0||writes!=0||messages.ToString().Contains("\"task\""))throw new Exception("fabricated prior window");
     foreach(var change in new[]{"previous","origin","twoBack","missing","renamed","process","scope","lost","version","replaced","stopped",
       "reviseMode","reviseOrigin","reviseNamed","reviseStale","reviseLost","reviseChanged","reviseUnsafe","reviseAfter"}){
       reset();ambiguous=true;
       var third=new Shared{handle=new IntPtr(346),process=43,name=dest.name};
       bool origin=change=="origin"||change=="twoBack";
       string tail=origin?relativeDraft.Replace("刚才那个窗口",change=="twoBack"?"上上个窗口":"最初的那个窗口"):relativeDraft;
       task="切换到中间页然后切换到资料库然后"+tail;
       BeginRoute(task,true);
       if(route.Length!=3||!HasWindowReturn(route))throw new Exception("missing trail "+task);
       Func<IntPtr,Shared> identity=h=>h==third.handle?CopyWindow(third):fake.identity(h);
       var start=origin?other:third;var mid=origin?third:other;
       target=start.handle;pid=start.process;steps.Clear();
       var trail=windowTrail=new WindowTrail(identity);
       CompleteRouteSwitch(mid,mid.handle);
       CompleteRouteSwitch(source,source.handle);
       leg=2;
       if(change=="missing")other.handle=IntPtr.Zero;
       Next();
       if(change=="missing"){
         if(busy||scans!=0||messages.ToString().Contains("\"task\""))throw new Exception("missing recipient read source");
         continue;
       }
       if(!busy||draft==null||!SameWindow(draft.to,dest)||scans!=1||reads!=0||writes!=0||
          !messages.ToString().Contains("\"draftOnly\":true")||messages.ToString().Contains(dest.name)||
          messages.ToString().Contains("记录")||messages.ToString().Contains("那个窗口"))
         throw new Exception("wrong relative binding "+change+" "+status.Text);
       deliver();
       if(!busy||pending==null||!status.Text.Contains((change=="twoBack"?"上上个窗口":origin?"起始窗口":"上一个窗口")+"「"+dest.name+"」")||writes!=0||reads!=1)
         throw new Exception("missing relative preview");
       Confirm();
       if(writes!=0||pending==null)throw new Exception("implicit relative write");
       if(change.StartsWith("revise",StringComparison.Ordinal)){
         var initial=draft;
         var oldIdentity=fake.identity;var oldValid=helper.valid;
         var gesture=new ReviewGesture(Btn("approve"),()=>Confirm(true));
         gesture.Begin(PressKey.None);
         try{
           fake.identity=h=>h==third.handle?CopyWindow(third):oldIdentity(h);
           helper.valid=w=>SameWindow(w,third)||oldValid(w);
           bool redirect=change=="reviseOrigin"||change=="reviseAfter";
           bool named=change=="reviseNamed";
           if(named)ambiguous=false;
           if(change=="reviseStale")other.process++;
           if(change=="reviseLost")windowTrail=null;
           if(change=="reviseChanged"){
             trail.Arrive(third,third.handle);target=third.handle;pid=third.process;
             trail.Arrive(source,source.handle);target=source.handle;pid=source.process;
           }
           if(change=="reviseOrigin"){
             using(var engine=Offline.PreviewOnlyEngine()){
               engine.ReadWindow=w=>null;WireVoice(engine);Pause("暂停核对");
               engine.Transcript("改成填到最初的窗口的记录",true,engine.Revision);
               until(()=>!busy||draft!=initial&&pending!=null);
               Mute();
             }
           }else{
             input.Text=change=="reviseUnsafe"?"改成替换然后发送":named?"改成填到会议笔记的记录":
               redirect?"改成填到上上个窗口的记录":"这处改成另起一行追加，再改成替换";
             Submit();until(()=>!busy||draft!=initial&&pending!=null);
           }
           gesture.Release(PressKey.None);gesture.Invoke();Confirm();
           if(scans!=1||writes!=0)throw new Exception("relative edit leaked consent "+change);
           if(!redirect&&!named&&change!="reviseMode"){
             if(busy||reads!=1)throw new Exception("unsafe relative revision "+change);
             continue;
           }
           if(!busy||draft==initial||draft==null||!draft.Displayed()||draft.text!=content||draft.until!=initial.until||
              !SameWindow(draft.to,redirect?third:other)||draft.query.append||reads!=2||windowTrail==trail||
              (windowTrail==null)!=named||trail.Current())
             throw new Exception("wrong revised window "+change+" "+status.Text);
           if(change=="reviseAfter")third.process++;
           approve();
           if(writes!=(change=="reviseAfter"?0:1)||value!=(change=="reviseAfter"?"旧内容不能外发":content)||windowTrail!=null)
             throw new Exception("wrong revised commit "+change+" "+status.Text);
         }finally{fake.identity=oldIdentity;helper.valid=oldValid;}
         continue;
       }
       if(change=="renamed")other.name="另一份会议笔记";
       if(change=="process")other.process++;
       if(change=="scope")pinned=true;
       if(change=="lost")windowTrail=null;
       if(change=="version"){trail.Arrive(third,third.handle);target=third.handle;pid=third.process;trail.Arrive(source,source.handle);target=source.handle;pid=source.process;}
       if(change=="replaced")requestGeneration++;
       if(change=="stopped")Stop(false);
       approve();
       bool success=origin||change=="previous";
       if(writes!=(success?1:0)||value!="旧内容不能外发"+(success?content:"")||windowTrail!=null)
         throw new Exception("stale relative write "+change+" "+status.Text);
     }
     output.WriteLine("PASS previous, two-back and origin across same-title windows, no destination leak, explicit write once, 9 missing or stale bindings refused");
     output.WriteLine("PASS 8 relative draft revisions, paused voice, same-title origin, named target, original deadline, stale bindings and held consent");
     foreach(var key in new[]{PressKey.None,PressKey.Space,PressKey.Enter}){
       prepare();
       int invoked=0;
       var gesture=new ReviewGesture(Btn("approve"),()=>invoked++);
       gesture.Begin(key);
       input.Text="换个目标";input.Clear();
       gesture.Release(key);gesture.Invoke();
       if(invoked!=0)throw new Exception("held approval survived erased edit "+key);
       draft.WatchPreview();
       if(busy||pending!=null||writes!=0)throw new Exception("edited preview survived "+key);
     }
     foreach(var cause in new[]{"front","target","previous","unknown","button","prompt","hidden","paused","flight","valid"}){
       prepare();
       if(!draft.Expired(unchecked(Environment.TickCount+61000)))throw new Exception("missing monotonic draft timeout");
       var active=draft;
       if(cause=="front")front.name="其他页面";
       if(cause=="target")other.process++;
       if(cause=="previous")active.BarActivated(dest.handle);
       if(cause=="unknown")active.BarActivated(IntPtr.Zero);
       if(cause=="button")Btn("approve").Content="确认替换";
       if(cause=="prompt")status.Text="已换成其他内容";
       if(cause=="hidden")Panel("controls",false);
       if(cause=="paused"){Pause();front.name="另一页";}
       if(cause=="flight")helper.preview=x=>{active.BarActivated(dest.handle);return Task.FromResult<Func<bool>>(()=>true);};
       recent=dest.handle;recentProcess=dest.process;
       if(cause=="valid"){
         active.BarActivated(source.handle);
         if(recent!=source.handle||recentProcess!=source.process)throw new Exception("stale pre-switch foreground");
       }
       active.WatchPreview();
       front=CopyWindow(source);other=CopyWindow(dest);
       active.BarActivated(source.handle);
       if(cause!="valid"&&cause!="flight"&&(recent!=dest.handle||recentProcess!=dest.process))
         throw new Exception("retired draft changed foreground history "+cause);
       approve();
       if(busy||draft!=null||writes!=(cause=="valid"?1:0))throw new Exception("draft watch "+cause);
     }
     reset();pinned=true;request();deliver();
     recent=dest.handle;recentProcess=dest.process;
     draft.BarActivated(source.handle);draft.WatchPreview();
     if(recent!=dest.handle||recentProcess!=dest.process||pending==null)throw new Exception("pinned draft followed bar activation");
     approve();
     if(writes!=1)throw new Exception("pinned draft approval lost");
     output.WriteLine("PASS matching bar predecessor restores bound source only, pinned and retired drafts leave foreground history unchanged");
     foreach(string change in new[]{"model","instructions","added","reordered","renamed"}){
       reset();pinned=true;request();deliver();
       string oldModel=opt.model,oldCustom=opt.custom;
       try{
         if(change=="model")opt.model="test/other";
         if(change=="instructions")opt.custom="新的要求";
         if(change=="added")shared.Add(new Shared{handle=new IntPtr(509),process=17,name="新增"});
         if(change=="reordered")shared.Reverse();
         if(change=="renamed")shared[0].name="另一份资料";
         draft.WatchPreview();
         if(busy||draft!=null||pending!=null||writes!=0)throw new Exception("old draft retained "+change);
       }finally{opt.model=oldModel;opt.custom=oldCustom;}
     }
     output.WriteLine("PASS 5 model, instruction and pinned list preview changes retire consent");
     {
       const string pair="分别提取「乙报价」和「资料库」的价格，合并后追加到会议笔记的记录";
       const string trio="分别总结资料库、乙报价和丙报价，汇总后写入会议笔记的记录";
       var two=new Shared{handle=new IntPtr(352),process=38,name="乙报价"};
       var three=new Shared{handle=new IntPtr(353),process=39,name="丙报价"};
       var savedIdentity=fake.identity;var savedFind=helper.find;var savedInspect=fake.inspect;
       var seen=new System.Collections.Generic.List<string>();
       var windows=new[]{source,two,three,dest};
       bool switched=false,imageLeak=false;
       Action start=()=>{
         reset();pinned=true;seen.Clear();switched=imageLeak=false;
         shared.Add(CopyWindow(two));shared.Add(CopyWindow(three));
         target=dest.handle;pid=dest.process;
       };
       Action<string> sendPart=body=>Receive(json.Serialize(new{seq,action="draft",text=body}));
       try{
         fake.identity=h=>{
           var identity=CopyWindow(windows.Single(w=>w.handle==h));
           if(switched&&h==two.handle)identity.process++;
           return identity;
         };
         helper.find=name=>{
           var match=windows.SingleOrDefault(w=>w.name==name);
           return match==null?null:CopyWindow(match);
         };
         fake.inspect=(h,p,m)=>{
           var originWindow=windows.Single(w=>w.handle==h&&w.process==p);
           if(m!=0||h==dest.handle)throw new Exception("unexpected read");
           seen.Add(originWindow.name);
           var page=ReviewPage("正文"+originWindow.name);
           if(imageLeak)page.image="forbidden";
           return Task.FromResult(page);
         };
         foreach(var bad in new[]{"分别提取「资料库」和「乙报价」的密码，合并后写入会议笔记",
           "分别总结资料库和资料库合并后写入会议笔记","分别总结资料库和乙报价合并后写入会议笔记然后发送",
           "分别总结资料库和乙报价合并后写入刚才那个窗口","分别总结甲页和乙页和丙页和丁页合并后写入会议笔记",
           "分别总结甲页和乙页合并后写入会议笔记的验证码","分别总结资料库和乙报价，不要合并后写入会议笔记"})
           if(!DraftQuery.Intent(bad)||DraftQuery.Parse(bad)!=null)throw new Exception("unsafe multi source "+bad);
         start();submit(pair);
         if(!busy||pending==null||pending.action!="draftSources"||seen.Count!=0||reads!=0||
            !status.Text.Contains("提取当前窗口的价格")||!status.Text.Contains("乙报价"))throw new Exception("no manual read preview "+status.Text);
         Confirm();Receive(json.Serialize(new{seq,action="draftSources"}));sendPart("伪造");
         if(seen.Count!=0||messages.ToString().Contains("\"task\""))throw new Exception("unapproved multi read");
         Confirm(true);
         int earlier=seq;
         var sentFirst=messages.ToString();
         if(!seen.SequenceEqual(new[]{"乙报价"})||!sentFirst.Contains("正文乙报价")||!sentFirst.Contains("提取当前窗口的价格")||
            sentFirst.Contains("资料库")||sentFirst.Contains("会议笔记")||sentFirst.Contains("旧会话"))throw new Exception("first scope "+status.Text);
         liveObservation.Tick(Environment.TickCount+1000);
         if(!seen.SequenceEqual(new[]{"乙报价","乙报价"}))throw new Exception("resampled wrong window");
         messages.GetStringBuilder().Clear();
         sendPart("100 元");
         Receive(json.Serialize(new{seq=earlier,action="draft",text="迟到"}));
         var sentNext=messages.ToString();
         if(!sentNext.Contains("正文资料库")||sentNext.Contains("乙报价")||sentNext.Contains("100 元")||
            sentNext.Contains("会议笔记")||reads!=0||seen.Count!=3)throw new Exception("second scope "+status.Text);
         sendPart("200 元");until(()=>!busy||pending!=null);
         var expected="【乙报价】"+Environment.NewLine+"100 元"+Environment.NewLine+Environment.NewLine+"【资料库】"+Environment.NewLine+"200 元";
         if(!busy||pending.action!="draftPreview"||!status.Text.Contains(expected)||reads!=1||writes!=0)throw new Exception("wrong merge "+status.Text);
         Confirm();if(writes!=0)throw new Exception("implicit merge write");
         input.Text="改成另起一行追加";Submit();until(()=>!busy||pending!=null);
         if(!busy||reads!=2||seen.Count!=3||!status.Text.Contains(expected))throw new Exception("multi revision "+status.Text);
         approve();
         if(writes!=1||!value.EndsWith(expected)||!status.Text.Contains("已填写")||target!=dest.handle)throw new Exception("wrong merge write "+status.Text);
         start();submit(trio);Confirm(true);sendPart("甲");sendPart("乙");sendPart("丙");until(()=>!busy||pending!=null);
         if(!busy||!seen.SequenceEqual(new[]{"资料库","乙报价","丙报价"})||writes!=0)throw new Exception("three sources "+status.Text);
         using(var engine=Offline.PreviewOnlyEngine()){
           engine.ReadWindow=w=>null;WireVoice(engine);
           var beforeVoice=draft;
           engine.Transcript("改成追加",true,engine.Revision);
           until(()=>!busy||draft!=beforeVoice&&pending!=null);
           if(!busy||seen.Count!=3||draft.until!=beforeVoice.until||!draft.query.append||writes!=0)throw new Exception("voice merge revision "+status.Text);
           approve();Mute();
         }
         if(writes!=1||!value.StartsWith("旧内容不能外发【资料库】")||!value.EndsWith("丙"))throw new Exception("three write "+status.Text);
         output.WriteLine("PASS two and three named sources, manual read, isolated payloads, live sample, late reply, ordered merge, revise without reread, single verified write");
         foreach(var cause in new[]{"auto","mode","missing","dest","duplicate","prompt","switched","pause","stop","image","failed","size","removed","earlier","revision"}){
           start();
           if(cause=="auto")pinned=false;
           if(cause=="mode")Combo("vision").SelectedIndex=2;
           if(cause=="missing")shared.RemoveAt(2);
           submit(cause=="dest"?pair.Replace("乙报价","会议笔记"):cause=="duplicate"?pair.Replace("乙报价","资料库"):pair);
           if(cause=="prompt")status.Text+="!";
           if(cause=="switched")switched=true;
           if(cause=="image")imageLeak=true;
           Confirm(true);
           if(cause=="pause")Pause();
           if(cause=="stop")Stop(false);
           if(cause=="removed")shared.RemoveAt(2);
           if(busy)sendPart(cause=="size"?new string('甲',1200):"甲");
           if(cause=="failed")Receive(json.Serialize(new{seq,action="answer",message="无法读取"}));
           if(busy)sendPart(cause=="size"?new string('乙',900):"乙");
           until(()=>!busy||pending!=null);
           if(cause=="earlier")switched=true;
           if(cause=="revision"){input.Text="改成写入乙报价的记录";Submit();}
           if(busy)approve();
           if(writes!=0||busy||draft!=null||pending!=null||cause=="image"&&messages.ToString().Contains("forbidden")||
              (cause=="auto"||cause=="mode"||cause=="missing"||cause=="dest"||cause=="duplicate"||cause=="prompt"||cause=="switched")&&seen.Count!=0)
             throw new Exception("unsafe collection "+cause+" "+status.Text);
         }
         output.WriteLine("PASS 7 unsafe phrases and 15 scope, prompt, failure, image, interruption, size, destination and stale source cases");
       }finally{fake.identity=savedIdentity;helper.find=savedFind;fake.inspect=savedInspect;reset();}
     }
     foreach(var cause in new[]{"voice","read","edit","busy","valid"}){
       prepare();
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=w=>null;WireVoice(engine);
         helper.preview=x=>{
           if(cause=="voice")engine.HeardInput();
           if(cause=="edit"){input.Text="停止填写";input.Clear();}
           if(cause=="busy")engine.CatchingUp=true;
           return Task.FromResult<Func<bool>>(()=>true);
         };
         helper.read=plan=>{
           var result=read(plan);
           if(cause=="read")engine.HeardInput();
           return result;
         };
         approve();Mute();
         if(writes!=(cause=="valid"?1:0)||busy||bar.IsVisible)throw new Exception("draft write after input "+cause);
       }
     }
     output.WriteLine("PASS 3 held edits, 10 transient window and consent checks, 5 cursor and field-read input races, hidden controls");
     foreach(string change in new[]{"source","destination","content","model","instructions","undo"}){
       reset();request();int ticket=seq;messages.GetStringBuilder().Clear();
       string priorModel=opt.model,priorInstructions=opt.custom;
       if(change=="model")opt.model="test/changed";
       if(change=="instructions")opt.custom="更换指令";
       if(change=="undo"){RecordInputChange();RecordInputChange();}
       if(liveObservation==null)throw new Exception("missing draft observation");
       if(change=="source")front.name="换了来源";
       if(change=="destination")other.name="另一份笔记";
       liveObservation.Tick(unchecked(Environment.TickCount+950));
       opt.model=priorModel;opt.custom=priorInstructions;
       front=CopyWindow(source);other=CopyWindow(dest);
       Receive(json.Serialize(new{action="draft",seq=ticket,text=content}));
       if(busy||pending!=null||draft!=null||liveObservation!=null||refreshReview!=null||
          scans!=(change=="content"?2:1)||writes!=0||reads!=0||messages.ToString().Contains("\"controls\""))
         throw new Exception("changed draft accepted "+change+" "+status.Text);
     }
     output.WriteLine("PASS 6 draft invalidations before reply, including model, instructions and undo");
     const string editDraft="用百度搜索青岛地铁，然后总结前三条结果，然后把摘要追加到会议笔记的记录";
     foreach(string effect in new[]{"success","ambiguous","moved","mode"}){
       reset();submit(editDraft);
       if(pending==null||reviewingSearch==null||reviewingSearch.delivery==null)throw new Exception("no search draft to edit "+status.Text);
       var first=reviewingSearch;
       Pause("正在输入新指令");
       if(effect=="ambiguous")ambiguous=true;
       if(effect=="moved")other.handle=new IntPtr(991);
       if(effect=="mode")Combo("vision").SelectedIndex=1;
       if(reviewingSearch==null||!SpeechBoundary.EditIntent("不对改成杭州地铁"))throw new Exception("no typed draft edit scope");
       input.Text="不对改成杭州地铁";Submit();
       if(effect=="success"){
         if(reviewingSearch==null||reviewingSearch==first||reviewingSearch.delivery!=first.delivery||
            reviewingSearch.search.transfer!=first.search.transfer||reviewingSearch.search.question!=first.search.question||
            reviewingSearch.until!=first.until||!reviewingSearch.Displayed()||!status.Text.Contains("会议笔记")||
            !status.Text.Contains("杭州地铁")||status.Text.Contains("青岛地铁"))throw new Exception("destination lost on edit "+status.Text);
       }else if(busy||pending!=null||reviewingSearch!=null)throw new Exception("destination rebound "+effect);
       if(reads!=0||writes!=0||scans!=0||messages.ToString().Contains("\"controls\":"))throw new Exception("draft edit caused external work");
     }
     output.WriteLine("PASS corrected search retained the same draft recipient and expiry, 3 changed destinations or modes rejected");
     reset();request();int stale=seq;
     Receive(json.Serialize(new{seq,action="wait"}));LayoutPump(20);
     Receive(json.Serialize(new{seq=stale,action="draft",text="迟到的旧草稿"}));
     if(scans!=2||reads!=0||!messages.ToString().Contains("来源内容2"))throw new Exception("stale page consumed");
     deliver();
     if(pending==null||reads!=1)throw new Exception("missing preview "+status.Text);
     Confirm();Confirm(false,pending);
     if(writes!=0||!busy||pending==null||!Shown("controls"))throw new Exception("unconfirmed draft");
     Pause();Confirm();
     if(!busy||pending==null||scans!=2||writes!=0||reads!=1)throw new Exception("resumed draft was replayed");
     approve();Confirm(true);
     if(value!="旧内容不能外发"+content||writes!=1||reads!=2||draft!=null||!status.Text.Contains("已填写并核对")||
       messages.ToString().Contains(content)||last.Contains("会议笔记"))throw new Exception("write not bound or leaked "+status.Text);
     reset();submit("总结当前页面");
     if(!answerOnly||!messages.ToString().Contains("\"allowRecall\":true"))throw new Exception("not read-only");
     Receive(json.Serialize(new{seq,action="answer",message="刚才的正文",copyable=true}));
     WatchAnswer(source.handle);
     if(recentAnswer==null||busy)throw new Exception("missing answer");
     messages.GetStringBuilder().Clear();
     submit(separated);until(()=>pending!=null||!busy);
     if(pending==null||scans!=1||reads!=1||messages.ToString().Contains("\"task\""))throw new Exception("recalled answer reached model "+status.Text);
     approve();
     if(writes!=1||value!="旧内容不能外发"+Environment.NewLine+"刚才的正文")throw new Exception("recall write mismatch");
     submit(follow);
     if(pending!=null||busy||scans!=1||writes!=1)throw new Exception("answer was usable twice");
     foreach(string cause in new[]{"expired","changed","scope","request","error","stopped","model","instructions","listed"}){
       string oldModel=opt.model,oldCustom=opt.custom;
       try{
       reset();pinned=cause=="listed";submit("总结当前页面");
       Receive(json.Serialize(new{seq,action="answer",message="不可重复",copyable=cause!="error"}));
       if(cause=="model")opt.model="test/other";
       if(cause=="instructions")opt.custom="新的要求";
       if(cause=="listed")shared.Add(new Shared{handle=new IntPtr(509),process=17,name="新增"});
       if(cause=="expired")recentAnswer.until=DateTime.UtcNow.AddSeconds(-1);
       if(cause=="changed")front.name="另一份文档";
       if(cause=="scope")Combo("vision").SelectedIndex=1;
       if(cause=="request")requestGeneration++;
       if(cause=="stopped")Stop(false);
       submit(follow);LayoutPump(20);
       if(busy||writes!=0||reads!=0||scans!=1)throw new Exception("stale answer "+cause);
       }finally{opt.model=oldModel;opt.custom=oldCustom;}
     }
     output.WriteLine("PASS separated prior answer reused once, 9 expired or mismatched answers blocked");
     Action<string> answerPage=body=>{
       submit("总结当前页面");
       if(!busy||!answerOnly)throw new Exception("missing read "+status.Text);
       Receive(json.Serialize(new{seq,action="answer",message=body,copyable=true}));
       if(busy||recentAnswer==null)throw new Exception("answer not saved "+status.Text);
     };
     const string bothAnswers="把最近两条回答，追加到会议笔记的记录";
     const string olderAnswer="把倒数第二条回答追加到会议笔记的记录";
     foreach(var choice in new[]{olderAnswer,bothAnswers,"把最近两份回答合并后追加到会议笔记的记录",
       "把刚才的回答，不对，改成上上条回答追加到会议笔记的记录",
       "把最近两条回答换成刚才的回答追加到会议笔记的记录"}){
       reset();answerPage("最早");answerPage("原文甲");answerPage("原文乙");
       if(recentAnswer.older==null||recentAnswer.older.older!=null)throw new Exception("unbounded answer history");
       var expected=choice.Contains("换成刚才")?"原文乙":choice.Contains("最近")?"原文甲"+Environment.NewLine+"原文乙":"原文甲";
       messages.GetStringBuilder().Clear();submit(choice);until(()=>pending!=null||!busy);
       if(pending==null||draft==null||draft.text!=expected||reads!=1||writes!=0||scans!=3||
          !status.Text.Contains(expected)||messages.ToString().Contains("\"task\""))throw new Exception("wrong answer "+choice+" "+status.Text);
       Confirm(false,pending);
       if(writes!=0||pending==null)throw new Exception("unconfirmed answer");
       approve();
       if(writes!=1||value!="旧内容不能外发"+expected||recentAnswer!=null||requestedAnswer!=null)
         throw new Exception("combined write "+choice+" "+status.Text);
     }
     reset();answerPage("甲");answerPage("乙");
     var deadline=recentAnswer.until;
     messages.GetStringBuilder().Clear();
     submit("把最近两条回答追加到不存在窗口的记录");until(()=>!busy);
     if(recentAnswer==null||recentAnswer.until!=deadline||reads!=0||writes!=0||pending!=null)
       throw new Exception("unresolved destination lost answers "+status.Text);
     submit(olderAnswer);until(()=>pending!=null||!busy);
     if(pending==null||draft.text!="甲"||scans!=2||messages.ToString().Contains("\"task\""))
       throw new Exception("retarget requires fresh preview "+status.Text);
     approve();
     if(writes!=1||value!="旧内容不能外发甲")throw new Exception("retarget mismatch");
     output.WriteLine("PASS last two answers, chronological merge, explicit correction, missing destination retarget with original expiry and one manual approval");
     foreach(var cause in new[]{"single","expired","away","replaced","stopped","settings","ambiguous"}){
       reset();answerPage("甲");
       if(cause!="single"){
         if(cause=="replaced")front.name="其他文档";
         submit("总结当前页面");
         if(cause=="away"){WatchAnswer(dest.handle);WatchAnswer(source.handle);}
         Receive(json.Serialize(new{seq,action="answer",message="乙",copyable=true}));
       }
       if(cause=="expired")recentAnswer.older.until=DateTime.UtcNow.AddSeconds(-1);
       if(cause=="stopped")Stop(false);
       if(cause=="settings")Combo("vision").SelectedIndex=1;
       if(cause=="ambiguous")ambiguous=true;
       messages.GetStringBuilder().Clear();submit(bothAnswers);until(()=>!busy||pending!=null);
       if(pending!=null||busy||reads!=0||writes!=0||recentAnswer!=null||messages.ToString().Contains("\"task\""))
         throw new Exception("unsafe multi-answer "+cause+" "+status.Text);
     }
     foreach(string reject in new[]{"把最近两条回答，不对，不要写入会议笔记","把刚才的回答追加到资料，不对改成上上条回答追加到会议笔记",
       "把最近两条回答写入会议笔记然后发送","把倒数第二条回答写到刚才那个窗口","把最近两条回答追加到会议笔记的密码"})
       if(DraftQuery.Parse(reject)!=null)throw new Exception("unsafe recall "+reject);
     output.WriteLine("PASS 7 invalidated answer pairs and 5 unsafe changes rejected");
     var originalFind=helper.find;var originalIdentity=fake.identity;var originalValid=helper.valid;
     var alternate=new Shared{handle=new IntPtr(349),process=43,name="项目笔记"};
     try{
       helper.find=label=>label==alternate.name?CopyWindow(alternate):originalFind(label);
       fake.identity=h=>h==alternate.handle?CopyWindow(alternate):originalIdentity(h);
       helper.valid=w=>SameWindow(w,alternate)||originalValid(w);
       foreach(bool voice in new[]{false,true})
       foreach(bool suspended in new[]{false,true}){
         reset();answerPage("选择甲");answerPage("选择乙");submit(follow);until(()=>pending!=null||!busy);
         var initial=draft;
         if(initial==null||initial.text!="选择乙"||reviewingDraft==null)throw new Exception("missing initial preview");
         var gesture=new ReviewGesture(Btn("approve"),()=>Confirm(true));
         messages.GetStringBuilder().Clear();
         using(var engine=Offline.PreviewOnlyEngine()){
           engine.ReadWindow=w=>null;WireVoice(engine);
           if(suspended)Pause("暂停核对");
           gesture.Begin(PressKey.None);
           string change=suspended?"不对改成倒数第二条回答填到项目笔记的记录，再改成追加":"不对改成倒数第二条回答追加到项目笔记的记录";
           if(voice){
             engine.Transcript("不",false,engine.Revision);
             if(suspended){
               engine.Transcript("不对改成",true,engine.Revision);
               Confirm(true);LayoutPump(30);
               if(reviewingDraft==null||!reviewingDraft.awaitingTail||draft!=initial||writes!=0)
                 throw new Exception("split draft prefix");
               engine.SimulateBoundary();change=change.Substring("不对改成".Length);
               engine.Transcript("倒数",false,engine.Revision);
             }else engine.Transcript("不对改成倒数",false,engine.Revision);
             Confirm(true);
             if(reviewingDraft==null||!reviewingDraft.changing||writes!=0||draft!=initial)
               throw new Exception("partial correction let stale approval through");
             engine.Transcript(change,true,engine.Revision);
           }else{
             input.Text="不";initial.WatchPreview();Confirm(true);
             input.Text=change;initial.WatchPreview();Submit();
           }
           until(()=>!busy||draft!=initial&&pending!=null);
           gesture.Release(PressKey.None);gesture.Invoke();Confirm();
           if(!busy||paused||draft==null||draft==initial||draft.text!="选择甲"||draft.until!=initial.until||
              !SameWindow(draft.to,alternate)||!draft.Displayed()||!status.Text.Contains("原期限")||
              scans!=2||reads!=2||writes!=0||messages.ToString().Contains("\"task\""))
             throw new Exception("preview revision "+voice+" "+suspended+" "+status.Text+" reads="+reads);
           input.Text="再改成另起一行追加";Submit();until(()=>pending!=null||!busy);
           if(draft==null||!draft.query.newLine||draft.until!=initial.until||reads!=3||writes!=0)
             throw new Exception("mode revision "+status.Text);
           approve();
           if(writes!=1||reads!=4||value!="旧内容不能外发"+Environment.NewLine+"选择甲"||
              messages.ToString().Contains("\"task\"")||messages.ToString().Contains("选择甲"))
             throw new Exception("wrong edited draft "+status.Text);
           Mute();
         }
       }
       prepare();var firstPreview=draft;
       input.Text="改成写到「项目笔记」的「记录」";Submit();until(()=>pending!=null||!busy);
       if(draft==null||draft.text!=content||draft.query.append||draft.until!=firstPreview.until||
          scans!=1||reads!=2||writes!=0||!SameWindow(draft.to,alternate)||!draft.Displayed())
         throw new Exception("generated draft retarget "+status.Text);
       approve();
       if(writes!=1||value!=content)throw new Exception("generated draft changed");
       output.WriteLine("PASS typed and spoken recall, target and mode revisions before and after pause, held clicks revoked, generated text retained");
       output.WriteLine("PASS split paused draft correction reused older answer, final destination and mode, original expiry");
       foreach(var cause in new[]{"lost","empty","uncertain","unsafe","stop","title","scope","expired","prompt","conflict","input","undo","reentry","missing","sensitive","dispatch","late"}){
         prepare();var initial=draft;
         using(var engine=Offline.PreviewOnlyEngine()){
           engine.ReadWindow=w=>null;WireVoice(engine);
           const string revise="改成追加到项目笔记的记录";
           var findAgain=helper.find;
           try{
             if(cause=="expired")initial.until=DateTime.UtcNow.AddSeconds(-1);
             if(cause=="prompt")status.Text="别的确认";
             if(cause=="title")other.name="已换窗口";
             if(cause=="scope")Combo("vision").SelectedIndex=1;
             if(cause=="dispatch")initial.preview.dispatched=true;
             if(cause=="reentry")helper.find=label=>{input.Text="换成替换";return findAgain(label);};
             if(cause=="late")helper.find=label=>{Stop(false);status.Text="新请求接管";return findAgain(label);};
             if(cause=="undo"||cause=="reentry"||cause=="late"){
               if(cause=="undo"){input.Text="其他任务";input.Clear();}
               input.Text=revise;Submit();
             }else{
               engine.Transcript("改成",false,engine.Revision);
               if(cause=="input")input.Text="保留输入";
               if(cause=="conflict")engine.Transcript("改成写入另一个",false,engine.Revision);
               if(cause=="uncertain")engine.Uncertain(revise,engine.Revision);
               else engine.Transcript(cause=="stop"?"停止":cause=="lost"?"继续":cause=="empty"?"":
                 cause=="unsafe"?revise+"然后发送":cause=="missing"?"改成写到缺失窗口":
                 cause=="sensitive"?"改成写到项目笔记的密码":revise,true,engine.Revision);
             }
             LayoutPump(65);if(draft!=null)draft.WatchPreview();Confirm(true);LayoutPump(20);
             if(writes!=0||reads!=1||scans!=1||busy||pending!=null||draft!=null||
                cause=="input"&&input.Text!="保留输入"||cause=="late"&&status.Text!="新请求接管")
               throw new Exception("invalid draft revision "+cause+" "+status.Text+" busy="+busy+" reads="+reads);
           }finally{helper.find=findAgain;Mute();}
         }
       }
       output.WriteLine("PASS 17 invalid preview revisions rejected without a second field lookup, write or model read");
     }finally{helper.find=originalFind;fake.identity=originalIdentity;helper.valid=originalValid;}
     foreach(var cause in new[]{"away","title","bar","provider","timeout","settings","pin"}){
       reset();pinned=cause=="pin";submit("总结当前页面");
       Receive(json.Serialize(new{seq,action="answer",message="旧答案",copyable=true}));
       if(recentAnswer==null)throw new Exception("missing watch fixture "+cause);
       var savedFront=browserHost.front;var savedCustom=opt.custom;
       try{
         if(cause=="away")front=CopyWindow(dest);
         if(cause=="title")front.name="切换页面";
         if(cause=="provider")browserHost.front=()=>{throw new Exception("lost source");};
         if(cause=="timeout")recentAnswer.until=DateTime.UtcNow.AddSeconds(-1);
         if(cause=="settings")opt.custom="临时变更";
         if(cause=="pin")shared[1].process++;
         if(cause=="bar")WatchAnswer(dest.handle);else WatchAnswer();
       }finally{
         browserHost.front=savedFront;opt.custom=savedCustom;front=CopyWindow(source);
         if(cause=="pin")shared[1].process--;
       }
       if(recentAnswer!=null)throw new Exception("retained stale answer "+cause);
       messages.GetStringBuilder().Clear();submit(follow);LayoutPump(20);
       if(busy||writes!=0||reads!=0||scans!=1||messages.ToString().Contains("\"task\""))
         throw new Exception("restored revoked answer "+cause);
     }
     output.WriteLine("PASS 7 observed answer invalidations survive restoration without a new read or model request");
     foreach(var cause in new[]{"append","line","label","id","range","window","prompt","output"}){
       prepare();var plan=draft.preview;
       if(cause=="append")plan.append=!plan.append;
       if(cause=="line")plan.newLine=!plan.newLine;
       if(cause=="label")plan.label+="x";
       if(cause=="id")plan.fieldId[0]=++fieldId;
       if(cause=="range")plan.offset++;
       if(cause=="window")plan.to.process++;
       if(cause=="prompt")pending=new Reply{action="draftPreview",seq=seq};
       if(cause=="output")plan.output+="x";
       approve();
       if(writes!=0||reads!=1)throw new Exception("changed preview accepted "+cause);
     }
     foreach(var cause in new[]{"append","line","label","sent"}){
       reset();helper.read=plan=>{
         if(cause=="append")plan.append=!plan.append;
         if(cause=="line")plan.newLine=!plan.newLine;
         if(cause=="label")plan.label="";
         if(cause=="sent")plan.dispatched=true;
         return read(plan);
       };
       request();deliver();
       if(busy||pending!=null||writes!=0)throw new Exception("changed request accepted "+cause);
     }
     foreach(var cause in new[]{"input","mouse","timeout","preview","fresh"}){
       prepare();var check=helper.valid;bool reached=false;
       helper.commit=(plan,fresh,valid)=>{
         helper.valid=w=>{
           if(w==plan.to||w.handle==dest.handle){
             reached=true;
             if(cause=="input")stamp++;
             if(cause=="mouse")pressed=true;
             if(cause=="timeout")draft.until=DateTime.UtcNow.AddSeconds(-1);
             if(cause=="preview")plan.output+="x";
             if(cause=="fresh")fresh.fieldId[0]++;
           }
           return check(w);
         };
         try{commit(plan,fresh,valid);}finally{helper.valid=check;}
       };
       approve();
       if(!reached||writes!=0||reads!=2)throw new Exception("late validation race "+cause);
     }
     output.WriteLine("PASS 8 preview substitutions, 4 request changes and 5 final provider races blocked");
     foreach(var change in new[]{"source","destination","input"}){
       reset();request();
       if(change=="source")front.name+="x";
       if(change=="destination")other.process++;
       if(change=="input")input.Text="接手";
       draft.WatchPreview();
       front=CopyWindow(source);other=CopyWindow(dest);input.Clear();
       if(busy||draft!=null||reads!=0||writes!=0)throw new Exception("draft retained during generation "+change);
     }
     output.WriteLine("PASS 3 transient changes during generation cancelled before destination read");
     var lookup=helper.find;
     foreach(string point in new[]{"create","reply","preview","confirm","readback"}){
       reset();
       if(point=="reply"||point=="preview")request();
       if(point=="confirm"||point=="readback")prepare();
       bool afterReadback=false,interrupted=false;
       const string untouched="新任务已接手";
       helper.readback=plan=>{afterReadback=true;return value;};
       helper.find=label=>{
         var found=lookup(label);
         if(interrupted||point=="readback"&&!afterReadback||point=="preview"&&reads==0)return found;
         interrupted=true;
         Stop(false);status.Text=untouched;
         return point=="reply"?null:found;
       };
       try{
         if(point=="create")submit(query);
         else if(point=="reply"||point=="preview")deliver();
         else approve();
         LayoutPump(15);
         if(!interrupted||draft!=null||busy||pending!=null||status.Text!=untouched||
            writes!=(point=="readback"?1:0)||point=="create"&&scans!=0||
            reads!=(point=="readback"?2:point=="preview"||point=="confirm"?1:0))
           throw new Exception("late lookup "+point+" reads="+reads+" writes="+writes+" "+status.Text);
       }finally{helper.find=lookup;}
     }
     output.WriteLine("PASS stopped during 5 destination lookups, no obsolete preview, status overwrite or repeated write");
     foreach(string change in new[]{"generation","edits","scope","target","mode","expiry","field","question"}){
       reset();pinned=true;request();deliver();
       bool called=false;
       int flights=0;
       helper.preview=field=>{flights++;return Task.FromResult<Func<bool>>(()=>true);};
       helper.find=label=>{
         var found=lookup(label);
         called=true;
         if(change=="generation")requestGeneration++;
         if(change=="edits"){input.Text="接手";input.Clear();}
         if(change=="scope")shared[0].name+="x";
         if(change=="target")target=dest.handle;
         if(change=="mode")Combo("vision").SelectedIndex=1;
         if(change=="expiry")draft.until=DateTime.UtcNow.AddSeconds(-1);
         if(change=="field")draft.preview.fieldId[0]++;
         if(change=="question")task+="x";
         return found;
       };
       try{
         approve();
         if(!called||flights!=0||reads!=1||writes!=0||draft!=null||pending!=null)
           throw new Exception("confirmation binding changed during lookup "+change);
       }finally{helper.find=lookup;}
     }
     output.WriteLine("PASS 8 changes inside confirmation lookup stopped before cursor travel or second field read");
     reset();pinned=true;request();deliver();
     var identify=fake.identity;
     fake.identity=h=>{
       var found=identify(h);
       if(h==dest.handle)shared[0].process++;
       return found;
     };
     try{
       draft.WatchPreview();
       if(busy||draft!=null||pending!=null||writes!=0)throw new Exception("watch missed change inside destination identity");
     }finally{fake.identity=identify;}
     output.WriteLine("PASS preview retired when shared window changed inside destination identity check");
     foreach(string cause in new[]{"source","destination","stop","scope","error","wrong","empty","nul","extra","sensitive"}){
       reset();request();
       if(cause=="source")front.process++;
       if(cause=="destination")other.name="其他文档";
       if(cause=="scope")Combo("vision").SelectedIndex=1;
       if(cause=="stop")Stop(false);
       if(cause=="sensitive")blocked=true;
       if(cause=="error")Receive(json.Serialize(new{seq,action="answer",message="模型响应超时"}));
       else if(cause=="wrong")Receive(json.Serialize(new{seq,action="click",id=0}));
       else if(cause=="extra")Receive(json.Serialize(new{seq,action="draft",window=1,text=content}));
       else if(cause=="empty"||cause=="nul")Receive(json.Serialize(new{seq,action="draft",text=cause=="empty"?"":"x\0y"}));
       else deliver();
       if(busy||writes!=0||pending!=null||draft!=null)throw new Exception("unsafe draft result "+cause);
     }
     foreach(string cause in new[]{"old","field","title","pid","scope","takeover","expired","ambiguous","draft","readOnly","stop","generation","cursor"}){
       prepare();
       if(cause=="old")value="用户修改";
       if(cause=="field")fieldId++;
       if(cause=="title")front.name="其他来源";
       if(cause=="pid")other.process++;
       if(cause=="scope")Combo("vision").SelectedIndex=1;
       if(cause=="takeover")helper.preview=x=>{stamp++;return Task.FromResult<Func<bool>>(()=>true);};
       if(cause=="expired")draft.until=DateTime.UtcNow.AddSeconds(-1);
       if(cause=="ambiguous")ambiguous=true;
       if(cause=="draft")input.Text="草稿已变";
       if(cause=="readOnly")helper.read=plan=>{throw new Exception("read only");};
       if(cause=="stop")Stop(false);
       if(cause=="generation")requestGeneration++;
       if(cause=="cursor")helper.preview=x=>{throw new OperationCanceledException();};
       approve();
       if(writes!=0||pending!=null||draft!=null||status.Text.StartsWith("已填写"))throw new Exception("stale preview "+cause);
     }
     foreach(string cause in new[]{"drift-read","drift-write","ambiguous","focus","input","retired","valid"}){
       prepare();
       bool visible=true;int arrivals=0;
       helper.preview=x=>Task.FromResult<Func<bool>>(()=>{
         if(!bar.Dispatcher.CheckAccess())throw new Exception("cursor sampled off dispatcher");
         arrivals++;return visible;
       });
       helper.read=plan=>{
         var fresh=read(plan);
         if(cause=="drift-read")visible=false;
         return fresh;
       };
       helper.commit=(plan,fresh,valid)=>{
         if(cause=="drift-write")visible=false;
         if(cause=="ambiguous")ambiguous=true;
         if(cause=="input")stamp++;
         if(cause=="focus")front=CopyWindow(other);
         if(cause=="retired")requestGeneration++;
         commit(plan,fresh,valid);
       };
       approve();
       if(arrivals<2||writes!=(cause=="valid"?1:0)||draft!=null||busy)
         throw new Exception("late draft guard "+cause+" reads="+arrivals+" writes="+writes+" "+status.Text);
       output.WriteLine("PASS draft final check "+cause+" writes="+writes);
     }
     reset();pinned=true;shared.RemoveAt(1);submit(query);
     if(busy||scans!=0||reads!=0)throw new Exception("pinned destination outside sharing");
     reset();pinned=true;request();deliver();approve();
     if(writes!=1||!pinned||target!=source.handle)throw new Exception("explicitly shared transfer");
     reset();other=CopyWindow(source);submit(query);
     if(busy||scans!=0)throw new Exception("same source accepted");
     prepare();
     helper.commit=(plan,fresh,valid)=>{
       commit(plan,fresh,valid);throw new IOException("late failure after commit");
     };
     approve();
     if(writes!=1||!status.Text.Contains("已填写并核对"))throw new Exception("commit not reconciled");
     foreach(string cause in new[]{"afterWrite","focus","target","input","button","request","duplicate","mismatch","valid"}){
       prepare();
       int checks=0;
       helper.commit=(plan,fresh,valid)=>{
         commit(plan,fresh,valid);
         if(cause=="afterWrite")other.process++;
       };
       helper.readback=plan=>{
         checks++;
         if(cause=="focus")front=CopyWindow(other);
         if(cause=="target")other.process++;
         if(cause=="input")stamp++;
         if(cause=="button")pressed=true;
         if(cause=="request")requestGeneration++;
         if(cause=="duplicate")ambiguous=true;
         return cause=="mismatch"?"未写入":value;
       };
       approve();Confirm(true);
       if(writes!=1||checks!=(cause=="afterWrite"?0:1)||busy||draft!=null||
          status.Text.Contains("已填写并核对")!=(cause=="valid"))
         throw new Exception("invalid readback accepted "+cause+" "+status.Text);
     }
     output.WriteLine("PASS 9 post-write checks, no stale success or second write");
     foreach(var cause in new[]{"late","stuck","changed","interrupted","afterRead","error"}){
       prepare();
       string priorValue=value;
       int checks=0;
       helper.readback=plan=>{
         checks++;
         if(cause=="interrupted")stamp++;
         if(checks==1||cause=="stuck")return priorValue;
         if(cause=="afterRead")stamp++;
         if(cause=="error")throw new IOException("lost binding");
         return cause=="changed"?"手动修改":value;
       };
       approve();Confirm(true);
       if(writes!=1||checks!=(cause=="stuck"?4:cause=="interrupted"?1:2)||busy||draft!=null||
          status.Text.Contains("已填写并核对")!=(cause=="late"))
         throw new Exception("delayed draft "+cause+" writes="+writes+" reads="+checks+" "+status.Text);
     }
     output.WriteLine("PASS draft delayed readback 6 cases, one write each, stop on changed input, different text or provider error");
     foreach(var cause in new[]{"busy","timeout","rejected","twice","denied","input","focus","expired","target","cursor",
        "changed","commit","readback","revised","stop"}){
       prepare();
       var initial=draft;var shown=pending;int tries=0;
       var press=new ReviewGesture(Btn("approve"),()=>Confirm(true));
       press.Begin(PressKey.None);
       bool visible=true;
       helper.preview=x=>Task.FromResult<Func<bool>>(()=>visible);
       helper.read=plan=>{
         tries++;
         if(cause=="commit"||cause=="readback"||tries>1&&cause!="twice"&&(cause!="revised"||tries==2))return read(plan);
         if(cause=="input")stamp++;
         if(cause=="focus")front=CopyWindow(other);
         if(cause=="expired")initial.until=DateTime.UtcNow.AddSeconds(-1);
         if(cause=="target")other.process++;
         if(cause=="cursor")visible=false;
         if(cause=="timeout")throw new TimeoutException();
         throw new System.Runtime.InteropServices.COMException("preflight",unchecked((int)(cause=="denied"?0x80070005u:
            cause=="rejected"?0x80010001u:0x8001010Au)));
       };
       if(cause=="commit")helper.commit=(plan,fresh,valid)=>{throw new TimeoutException();};
       if(cause=="readback")helper.readback=plan=>{throw new TimeoutException();};
       Confirm(true);until(()=>!busy||pending!=null);
       press.Release(PressKey.None);press.Invoke();Confirm();
       bool retry=new[]{"busy","timeout","rejected","twice","changed","revised","stop"}.Contains(cause);
       if(tries!=1||writes!=(cause=="readback"?1:0)||busy!=retry||scans!=1)
         throw new Exception("preflight retry decision "+cause+" "+status.Text);
       if(!retry)continue;
       if(pending==null||pending==shown||draft!=initial||initial.writing||confirmingWrite||!draft.Displayed()||
          !status.Text.Contains("原期限")||!status.Text.Contains("读取暂时失败"))
         throw new Exception("preflight recovery missing "+cause);
       if(cause=="changed")value="其他修改";
       if(cause=="stop")Stop(false);
       if(cause=="revised"){
         input.Text="改成替换";Submit();until(()=>!busy||draft!=initial&&pending!=null);
         if(draft==null||draft.until!=initial.until||tries!=2)throw new Exception("retry edit lost");
       }
       Confirm(true);until(()=>!busy||pending!=null);Confirm(true);
       bool success=cause=="busy"||cause=="timeout"||cause=="rejected";
       if(busy||draft!=null||tries!=(cause=="stop"?1:cause=="revised"?3:2)||writes!=(success?1:0)||
          success&&value!="旧内容不能外发"+content)throw new Exception("draft retry escaped "+cause+" "+status.Text);
     }
     reset();request();
     const string deadlineText="请在 60 秒内完成记录";
     Receive(json.Serialize(new{action="draft",seq,text=deadlineText}));until(()=>!busy||pending!=null);
     input.Text="改成替换";Submit();until(()=>!busy||pending!=null);
     if(!busy||!status.Text.Contains("原期限")||!status.Text.EndsWith("\n"+deadlineText,StringComparison.Ordinal))
       throw new Exception("deadline changed draft "+status.Text);
     approve();
     if(writes!=1||value!=deadlineText)throw new Exception("deadline changed value");
     output.WriteLine("PASS 15 draft preflight recoveries and vetoes, once only even after revision, deadline verbatim");
     foreach(bool changed in new[]{false,true}){
       reset();value=content;submit(query.Replace("追加到","填到"));deliver();
       if(pending==null||!Object.Equals(Btn("approve").Content,"仅核对")||!status.Text.Contains("内容已一致"))
         throw new Exception("missing read-only comparison "+status.Text);
       if(changed)value="用户新内容";
       approve();
       if(writes!=0||status.Text.Contains("未重复填写")==changed)throw new Exception("identical draft replayed");
     }
     output.WriteLine("PASS identical draft comparison never writes, intervening edits preserved");
     prepare();
     using(var entered=new ManualResetEventSlim())
     using(var released=new ManualResetEventSlim()){
       helper.commit=(plan,fresh,valid)=>{
         entered.Set();
         if(!released.Wait(4000))throw new TimeoutException();
         commit(plan,fresh,valid);
       };
       try{
         Confirm(true);until(()=>entered.IsSet);Stop(false);status.Text="新任务";
       }finally{released.Set();}
       until(()=>{lock(activeWindowActions)return !activeWindowActions.Contains(dest.handle);});
       LayoutPump(30);
       if(writes!=0||status.Text!="新任务"||busy||bar.IsVisible)throw new Exception("cancelled commit escaped");
     }
     // Both sources use the same draft path. No real foreground, launcher,
     // browser association, model or target field is involved.
     const string enginePath=@"C:\Program Files\Browser\chrome.exe";
     const string searchAddress="https://www.baidu.com/s?wd="+
       "%E8%B5%84%E6%96%99%E5%BA%93";
     const string readTask="总结前三条结果";
     const string endTask=readTask+"，然后把摘要追加到「会议笔记」的「记录」";
     const string webTask="用百度搜索资料库，然后"+endTask;
     const string appTask="启动资料库然后"+endTask;
     var item=new AppEntry{name="资料库",identity="local.fake!app",item=new byte[]{2,0,0,0}};
     int launches=0;bool invalid=false;
     browserHost.arm=ms=>{};browserHost.delay=ms=>Task.FromResult(0);
     browserHost.ready=t=>Task.FromResult(true);
     browserHost.resolve=()=>Task.FromResult(enginePath);
     browserHost.executable=id=>Task.FromResult(id==source.process?enginePath:null);
     browserHost.start=info=>{
       if(info.Arguments!=searchAddress||info.FileName!=enginePath||info.UseShellExecute)invalid=true;
       launches++;return true;
     };
     fake.find=word=>Task.FromResult(word.label==item.name?new[]{item}:new AppEntry[0]);
     fake.activate=app=>{if(app!=item)invalid=true;launches++;return true;};
     fake.matches=(app,id)=>Task.FromResult(app==item&&id==source.process);
     fake.ready=t=>Task.FromResult(true);
     var inspectSource=fake.inspect;
     Func<bool> sent=()=>messages.ToString().Contains("\"controls\":");
     Action<string> begin=command=>{
       reset();launches=0;fake.inspect=inspectSource;
       shared.RemoveAt(1); // following the source only, destination is found locally
       submit(command);
       if(!busy||pending==null||!status.Text.Contains("会议笔记")||!status.Text.Contains(readTask)||
          scans!=0||reads!=0||sent()||launches!=0)throw new Exception("missing combined review "+status.Text);
       Confirm();Confirm(false,pending);
       if(launches!=0)throw new Exception("implicit launch");
     };
     Action open=()=>{
       Confirm(true);
       if(!paused||waitingLaunch==null||waitingLaunch.delivery==null||launches!=1||invalid||
          !status.Text.Contains("会议笔记")||!status.Text.Contains("另行确认")||last!=""||target!=IntPtr.Zero)
         throw new Exception("missing separate read confirmation "+status.Text);
       SpeechEvent(new VoiceGate(),"继续",true);Confirm();
       if(!paused||reads!=0||scans!=0||sent())throw new Exception("implicit source read");
     };
     Action load=()=>{
       Confirm(true);LayoutPump(25);
       var data=messages.ToString();
       if(!busy||paused||draft==null||!answerOnly||launchQuestion!=null||task!=readTask||!sent()||
          !data.Contains("\"draftOnly\":true")||!data.Contains("来源内容1")||!data.Contains(readTask)||
          data.Contains("百度")||data.Contains("资料库")||data.Contains("会议笔记")||data.Contains("记录")||
          data.Contains("旧内容")||data.Contains("旧会话")||data.Contains("\"windows\"")||
          scans!=1||writes!=0||reads!=0)throw new Exception("wrong draft payload "+status.Text+" "+data);
     };
     {
       begin(webTask);open();
       var initialSearchWait=waitingLaunch;
       input.Text="改成概括当前页面";Submit();
       var firstSearchWait=waitingLaunch;
       if(firstSearchWait==null||firstSearchWait==initialSearchWait||firstSearchWait.tail!="概括当前页面"||
          firstSearchWait.delivery!=initialSearchWait.delivery||!firstSearchWait.ReviewVisible())
         throw new Exception("missing search draft question edit "+status.Text);
       const string revisedSearchRead="列出前三条搜索结果";
       ChangeLaunchQuestion(firstSearchWait,SpeechBoundary.ChangeQuestion("改成"+revisedSearchRead),true);
       Confirm();
       if(waitingLaunch==null||waitingLaunch==firstSearchWait||!paused||!waitingLaunch.ReviewVisible()||
          waitingLaunch.delivery!=initialSearchWait.delivery||waitingLaunch.until!=initialSearchWait.until||
          waitingLaunch.term!=initialSearchWait.term||waitingLaunch.provider!=initialSearchWait.provider||
          !status.Text.Contains(revisedSearchRead)||!status.Text.Contains("会议笔记")||!status.Text.Contains("记录")||
          launches!=1||sent()||scans!=0||writes!=0||reads!=0)
         throw new Exception("draft question edit bypassed review "+status.Text);
       Confirm(true);LayoutPump(25);
       var revisedPayload=messages.ToString();
       if(draft==null||!answerOnly||task!=revisedSearchRead||!sent()||!revisedPayload.Contains("\"draftOnly\":true")||
          !revisedPayload.Contains(revisedSearchRead)||revisedPayload.Contains(readTask)||revisedPayload.Contains("会议笔记")||
          !SameWindow(draft.to,dest)||draft.query.field!="记录"||!draft.query.append||scans!=1||launches!=1)
         throw new Exception("revised search draft lost source or target "+status.Text);
       deliver();Confirm();
       if(pending==null||writes!=0||!status.Text.Contains("会议笔记")||launches!=1)
         throw new Exception("revised draft skipped final write review");
       output.WriteLine("PASS two post-search draft edits retain original destination, deadline and separate read/write approvals");
     }
     foreach(var command in new[]{webTask,appTask}){
       begin(command);open();load();
       int originalSeq=seq;
       Receive(json.Serialize(new{seq,action="wait"}));LayoutPump(25);
       Receive(json.Serialize(new{seq=originalSeq,action="draft",text="过期回答"}));
       if(scans!=2||launches!=1||reads!=0||!messages.ToString().Contains("来源内容2"))
         throw new Exception("wrong refresh or replay");
       deliver();
       if(pending==null||!status.Text.Contains(content)||!status.Text.Contains("会议笔记")||writes!=0)
         throw new Exception("missing separate write confirmation "+status.Text);
       Confirm();Confirm(false,pending);Pause();Confirm();
       if(scans!=2||reads!=1||writes!=0||pending==null||launches!=1)throw new Exception("draft resumed as action");
       approve();Confirm(true);
       if(launches!=1||reads!=2||writes!=1||value!="旧内容不能外发"+content||draft!=null||
          messages.ToString().Contains(content)||bar.IsVisible||!status.Text.Contains("已填写并核对"))
         throw new Exception("wrong local delivery "+status.Text);
       foreach(var cause in new[]{"name","handle","pid","ambiguous","scope","prompt","button"}){
         begin(command);
         if(cause=="name")other.name="其他文档";
         if(cause=="handle")other.handle=new IntPtr(389);
         if(cause=="pid")other.process++;
         if(cause=="ambiguous")ambiguous=true;
         if(cause=="scope")Combo("vision").SelectedIndex=1;
         if(cause=="prompt")status.Text="不同指令";
         if(cause=="button")Btn("approve").Content="继续";
         Confirm(true);
         if(busy||launches!=0||sent()||writes!=0||reads!=0)throw new Exception("launch escaped "+cause);
       }
       foreach(var cause in new[]{"renamed","replaced","stop","scope","expired","wrongTitle"}){
         begin(command);open();
         if(cause=="renamed")other.name="新笔记";
         if(cause=="replaced")other.handle=new IntPtr(390);
         if(cause=="stop")Stop(false);
         if(cause=="scope")Combo("vision").SelectedIndex=2;
         if(cause=="expired")waitingLaunch.until=DateTime.UtcNow.AddSeconds(-1);
         if(cause=="wrongTitle"){
           front.name="标题不符";Confirm(true);
           if(!paused||scans!=0||!status.Text.Contains(front.name))throw new Exception("source title auto accepted");
           front.name="另一页";
         }
         Confirm(true);
         if(busy||sent()||scans!=0||writes!=0||launches!=1)throw new Exception("read escaped "+cause);
       }
       foreach(var cause in new[]{"input","source","dest","stop"}){
         begin(command);open();
         var hold=new TaskCompletionSource<View>();fake.inspect=(h,p,m)=>hold.Task;
         Confirm(true);
         if(paused||!busy||draft==null)throw new Exception("no scan in progress");
         if(cause=="input")stamp++;
         if(cause=="source")front.name="另一页";
         if(cause=="dest")other.process++;
         if(cause=="stop")Stop(false);
         hold.SetResult(ReviewPage("未核实的来源"));LayoutPump(40);
         if(busy||sent()||writes!=0||reads!=0)throw new Exception("late inspection escaped "+cause);
       }
       foreach(var cause in new[]{"draft","prompt","button","target","field","value","stop","scope","expired"}){
         begin(command);open();load();deliver();
         if(pending==null)throw new Exception("no draft before invalidation");
         if(cause=="draft")input.Text="用户正在输入";
         if(cause=="prompt")status.Text="另一份草稿";
         if(cause=="button")Btn("approve").Content="确认替换";
         if(cause=="target")other.handle=new IntPtr(399);
         if(cause=="field")fieldId++;
         if(cause=="value")value="手动更新";
         if(cause=="stop")Stop(false);
         if(cause=="scope")Combo("vision").SelectedIndex=1;
         if(cause=="expired")draft.until=DateTime.UtcNow.AddSeconds(-1);
         approve();
         if(writes!=0||draft!=null||launches!=1)throw new Exception("write escaped "+cause);
       }
       begin(command);open();load();
       Receive(json.Serialize(new{seq,action="click",id=0}));
       if(busy||draft!=null||reads!=0||writes!=0)throw new Exception("action accepted instead of text");
       reset();launches=0;ambiguous=true;submit(command);
       if(busy||sent()||launches!=0||scans!=0)throw new Exception("ambiguous destination accepted");
       begin(command);submit("总结当前页面");
       if(!sent()||messages.ToString().Contains("会议笔记")||launches!=0)
         throw new Exception("cancelled delivery leaked to a replacement");
     }
     reset();launches=0;fake.find=word=>Task.FromResult(new AppEntry[0]);
     submit("打开资料库然后"+endTask);
     if(busy||sent()||launches!=0||scans!=0)throw new Exception("unknown launch exposed draft target");
   }finally{Stop(false);Console.SetOut(output);messages.Dispose();appHost=null;browserHost=previous;pinned=false;}
   Console.WriteLine("PASS search and app to draft, source-only payload, three independent approvals, one launch and one write each");
   Console.WriteLine("PASS per source: 7 stale launches, 6 read blocks, 4 late scans, 9 invalid drafts, extra action, ambiguity and replacement");
   Console.WriteLine("PASS source-only model payload, late page, manual approval, pause/resume, exact append and single-use answer");
   Console.WriteLine("PASS 9 stale answers, 10 invalid responses, invalid previews including cursor loss, pinned scope, late provider error and stop");
 }
 static View ReviewPage(params string[] names){
   var page=new View{area=new System.Windows.Rect(0,0,600,400),controls=new System.Collections.Generic.List<Item>()};
   for(int i=0;i<names.Length;i++)page.controls.Add(new Item{
     name=names[i],kind="Button",id=i,rect=new System.Windows.Rect(10,20+40*i,120,30)});
   return page;
 }
 static void CheckSpeechPriority(){
   // Hold the mock decoder until all packets have been retired. This
   // exercises the actual capture queue and dispatcher without any audio I/O.
   var output=Console.Out;var log=new StringWriter();
   Action reset=()=>{
     Stop(false);input.Clear();pinned=true;requestGeneration++;last="";status.Text="等待旧回复";
     busy=true;paused=false;task="总结当前窗口";BeginRoute(task);answerOnly=true;log.GetStringBuilder().Clear();
   };
   try{
     Console.SetOut(log);
     foreach(string reason in new[]{"voice","host","pause"}){
       reset();
       using(var engine=Offline.PreviewOnlyEngine())
       using(var entered=new ManualResetEventSlim())
       using(var release=new ManualResetEventSlim()){
         engine.ReadWindow=w=>null;WireVoice(engine);
         int second=0;
         var work=ReadMotion(seq,stop=>ReadDragProvider(()=>{
           entered.Set();
           if(!release.Wait(5000))throw new TimeoutException("mock inspection");
           if(!stop.IsCancellationRequested)Interlocked.Increment(ref second);
           return new object();
         },4000,stop));
         try{
           if(!entered.Wait(2000))throw new Exception("missing preflight "+reason);
           if(reason=="voice")engine.CaptureSignal(false);
           else if(reason=="host")PostHostLine("{\"stop\":true,\"stopRequest\":43}");
           else Pause();
           if(Task.WhenAny(work,Task.Delay(1000)).GetAwaiter().GetResult()!=work)
             throw new Exception("preflight waited for provider "+reason);
           try{work.GetAwaiter().GetResult();throw new Exception("cancelled inspection accepted");}
           catch(OperationCanceledException){}
           if(dragRead.CurrentCount!=0||InterruptDrag())throw new Exception("preflight reported dispatch "+reason);
         }finally{release.Set();}
         if(!SpinWait.SpinUntil(()=>dragRead.CurrentCount==1,2000)||second!=0)throw new Exception("late inspection "+reason);
         LayoutPump(50);
         if(status.Text.Contains("拖动已中断")||reason=="pause"&&!paused)throw new Exception("false dispatch "+reason);
         output.WriteLine("OK motion preflight "+reason+" lateQueries=0 dispatched=0 gateRecovered=1");
         Mute();
       }
     }
     foreach(bool hostStop in new[]{false,true})
     foreach(bool system in new[]{false,true})foreach(string stage in new[]{"frame","drop"}){
       reset();
       using(var engine=Offline.PreviewOnlyEngine())
       using(var pendingFrame=new ManualResetEventSlim()){
         engine.ReadWindow=w=>null;WireVoice(engine);
         var blocked=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
         var probe=new DragProbe();
         int up=0,restored=0;bool held=false;
         Func<Task<bool>> stall=()=>{pendingFrame.Set();return blocked.Task;};
         probe.refresh=()=>stage=="frame"?stall():Task.FromResult(true);
         probe.review=drop=>drop&&stage=="drop"?stall():Task.FromResult(true);
         var gesture=new SystemDrag{
           ready=p=>true,current=down=>down==held,move=q=>{},verify=(drop,expiry)=>probe.review(drop),
           press=()=>held=true,release=()=>{held=false;up++;},sent=()=>{},restore=()=>restored++,
           display=(q,c)=>probe.refresh()
         };
         var run=TrackDrag(stop=>{
           probe.dragStop=stop;
           return system?gesture.Run(probe.start,probe.end,0,stop):probe.Play();
         });
         try{
           if(!pendingFrame.Wait(3000))throw new Exception("drag did not reach "+stage);
           int generation;
           if(!engine.TryCaptureStamp(engine.Revision,out generation))throw new Exception("missing capture");
           SpeechNotice.Post(engine,generation,requestGeneration-1,null,null,()=>{});
           SpeechNotice.Post(engine,generation,requestGeneration,engine.Revision-1,null,()=>{});
           SpeechNotice.Post(engine,generation,requestGeneration,null,ChoiceRevision-1,()=>{});
           if(probe.dragStop.IsCancellationRequested)throw new Exception("retired notice cancelled drag");
           if(hostStop)PostHostLine("{\"stop\":true,\"stopRequest\":42}");
           else engine.CaptureSignal(false);
           if(!probe.dragStop.IsCancellationRequested)throw new Exception("drag waiting for dispatcher");
           if(Task.WhenAny(run,Task.Delay(1500)).GetAwaiter().GetResult()!=run)throw new Exception("drag worker stalled");
           try{run.GetAwaiter().GetResult();throw new Exception("cancelled drag reported success");}
           catch(OperationCanceledException){}
           if(held||restored!=0||up+probe.releases!=1||probe.cancels!=(system?0:1)||!busy||paused)
             throw new Exception("failed release before dispatcher "+stage);
         }finally{blocked.TrySetResult(true);}
         LayoutPump(50);
         if(busy||paused||!status.Text.Contains("拖动已中断")||engine.OnsetQueued||up+probe.releases!=1||restored!=0)
           throw new Exception("late drag replayed "+stage+" "+status.Text);
         if(hostStop&&(HostStopPending||!log.ToString().Contains("\"stopped\":42")))throw new Exception("missing stop receipt");
         output.WriteLine("OK "+(hostStop?"host stop":"voice")+" before UI system="+system+" stage="+stage+" release=1 replay=0");
         Mute();
       }
     }
     foreach(int ms in new[]{10,20,50})foreach(string scenario in new[]{"speech","knock","stop","gap","newTask","pause"}){
       reset();
       using(var done=new ManualResetEventSlim())
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=w=>null;WireVoice(engine);
         using(var queue=new Offline.CaptureQueue(engine,()=>{
           if(!done.Wait(5000))throw new TimeoutException("test decoder was not released");
         },()=>40)){
           try{
             int token=seq;
             var loud=new byte[ms*32];
             for(int i=1;i<loud.Length;i+=2)loud[i]=8;
             queue.Accept(loud);
             if(!PossibleOnset()||SpeechNotice.Waiting()||CanCommit(token))throw new Exception("no first-packet guard "+ms);
             Receive(json.Serialize(new{seq=token,action="answer",message="旧回复已返回"}));
             if(!busy||paused||last.Length!=0||status.Text!="等待旧回复")throw new Exception("early answer "+scenario);
             if(scenario=="speech"){
               for(int n=ms;n<100;n+=ms)queue.Accept(loud);
               if(PossibleOnset()||!SpeechNotice.Waiting()||CanCommit(token))throw new Exception("missing definite onset "+ms);
             }
             if(scenario=="knock"){
               queue.Accept(new byte[ms*32]);
               if(!CanCommit(token))throw new Exception("cleared provisional onset still blocked "+ms);
             }
             if(scenario=="stop"||scenario=="pause")engine.Transcript(scenario=="stop"?"停止":"暂停",true,engine.Revision);
             if(scenario=="newTask"){
               Stop();busy=true;paused=false;requestGeneration++;status.Text="下一项";
               if(PossibleOnset()||!CanCommit(seq))throw new Exception("candidate leaked to newer task");
             }
             LayoutPump(scenario=="gap"?290:90);
             if(scenario=="newTask"){
               if(!busy||paused||status.Text!="下一项")throw new Exception("old response overwrote new task");
             }else if(scenario=="knock"){
               if(busy||status.Text!="旧回复已返回"||!last.Contains("旧回复已返回"))throw new Exception("brief sound lost the reply "+ms+" "+status.Text);
             }else if(scenario=="stop"){
               if(busy||status.Text!="已停止")throw new Exception("stop blocked by debounce");
             }else if(!busy||!paused||status.Text=="旧回复已返回")throw new Exception("failed to hold "+scenario+" "+status.Text);
             if(scenario!="knock"&&last.Contains("旧回复已返回")||SpeechNotice.Waiting()||engine.OnsetQueued||
                Regex.Matches(log.ToString(),"\"cancel\":true").Count!=1||bar.IsVisible)
               throw new Exception("bad retirement "+ms+" "+scenario+" "+log.ToString());
           }finally{engine.Interrupt();done.Set();}
         }
         Mute();
       }
     }
     // No onset notification and no dispatcher pump. The write must
     // already see a quiet decoder result, but only while its owner lives.
     int quietCases=0;
     foreach(string signal in new[]{"partial","final","uncertain","delayed"})
     foreach(string change in new[]{"current","edit","request","choice","retired"}){
       reset();input.Text="现有草稿";
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=w=>null;WireVoice(engine);
         int token=seq,stamp=engine.Revision,epoch=engine.InputEpoch;
         var decision=WriteField(new IntPtr(884),token,true,current=>{
           if(signal=="delayed")engine.DelayedReview(stamp);
           else if(signal=="uncertain")engine.Uncertain("今天的笔记",stamp);
           else engine.Transcript("今天的笔记",signal=="final",stamp);
           if(current()||!SpeechNotice.Waiting()||engine.InputEpoch!=epoch+1)
             throw new Exception("missing or duplicate quiet signal "+signal);
           if(change=="edit")inputChanges++;
           if(change=="request")requestGeneration++;
           if(change=="choice")Interlocked.Increment(ref choiceRevision);
           if(change=="retired")engine.Interrupt();
           return current();
         });
         if(decision.GetAwaiter().GetResult()!=(change!="current"))throw new Exception("stale quiet veto "+signal+" "+change);
         LayoutPump(60);
         if(engine.OnsetQueued||SpeechNotice.Waiting()||bar.IsVisible||
            (change=="current"?busy&&!paused:!busy||paused||input.Text!="现有草稿"))
           throw new Exception("quiet signal escaped "+signal+" "+change+" "+status.Text);
         Mute();quietCases++;
       }
     }
     output.WriteLine("PASS "+quietCases+" quiet worker decisions before dispatcher drain, one epoch per result");
     foreach(bool stopNow in new[]{false,true}){
       reset();input.Text="原文";
       using(var engine=Offline.PreviewOnlyEngine()){
         int previews=0,epoch=engine.InputEpoch;
         engine.ReadWindow=w=>null;
         WireVoice(engine,(word,final)=>{if(!final)previews++;});
         int token=seq;
         Task.Run(()=>{
           for(int n=0;n<64;n++){
             engine.Transcript("今天的笔记"+n,false,engine.Revision);
             if(CanCommit(token))throw new Exception("quiet caption released pending write");
           }
           if(stopNow)engine.Transcript("停止",true,engine.Revision);
         }).GetAwaiter().GetResult();
         if(!stopNow&&engine.InputEpoch!=epoch+64)throw new Exception("duplicate caption epoch");
         LayoutPump(75);
         if(engine.OnsetQueued||SpeechNotice.Waiting()||input.Text!="原文"||previews!=(stopNow?0:1)||
            (stopNow?busy||status.Text!="已停止":!busy||!paused))
           throw new Exception("quiet burst order "+stopNow+" "+previews+" "+status.Text);
         Mute();
       }
     }
     output.WriteLine("PASS 64 queued quiet captions held write continuously, one preview or immediate stop");
     foreach(string cue in new[]{"capture","stop","pause","backlog","retired","replaced","none","rising","knock",
       "repair","rejected-stop","repair-retired","repair-replaced","repair-choice"}){
       reset();
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=w=>null;WireVoice(engine);
         int commits=0;
         bool blocked=cue!="retired"&&cue!="replaced"&&cue!="none"&&cue!="knock"&&!cue.StartsWith("repair-");
         int token=seq;
         var written=WriteField(new IntPtr(883),token,true,current=>{
           if(cue=="stop"||cue=="pause")engine.Transcript(cue=="stop"?"停止":"暂停",false,engine.Revision);
           else if(cue.StartsWith("repair")){
             engine.Transcript("打开设置不对改成打开帮助",false,engine.Revision);
             if(current())throw new Exception("repair missed producer veto "+cue);
             if(cue=="repair-retired")engine.Interrupt();
             if(cue=="repair-replaced")requestGeneration++;
             if(cue=="repair-choice")System.Threading.Interlocked.Increment(ref choiceRevision);
           }
           else if(cue=="rejected-stop")engine.RejectedStop(engine.Revision);
           else if(cue=="rising"||cue=="knock"){
             engine.UpdateCandidate(true,0,requestGeneration,ChoiceRevision);
             if(cue=="knock")engine.UpdateCandidate(false,0,requestGeneration,ChoiceRevision);
           }else if(cue!="none")engine.CaptureSignal(cue=="backlog");
           if(cue=="retired")engine.Interrupt();
           if(cue=="replaced")requestGeneration++;
           if(!current())return false;
           commits++;return true;
         });
         // Do not pump the UI until the worker has decided on its own.
         if(written.GetAwaiter().GetResult()==blocked||commits!=(blocked?0:1))throw new Exception("write race "+cue);
         LayoutPump(40);
         if(SpeechNotice.Waiting()||engine.OnsetQueued||(!blocked&&(!busy||paused)))throw new Exception("stale write notice "+cue);
         Mute();
       }
     }
     reset();
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=w=>null;WireVoice(engine);
       var emitted=new System.Collections.Generic.List<uint>();int token=seq;
       bool cancelled=false;
       try{
         EmitPointerInput(new Reply{action="double"},()=>CanCommit(token),(flags,n)=>{
           emitted.Add(flags);
           if(flags==2)engine.Transcript("停止",false,engine.Revision);
         },()=>{});
       }catch(OperationCanceledException){cancelled=true;}
       LayoutPump(45);
       if(!cancelled||emitted.Count!=2||emitted[0]!=2||emitted[1]!=4||busy||status.Text!="已停止")
         throw new Exception("stop split a pointer pair or allowed the second press");
       Mute();
     }
   }finally{Stop(false);Mute();Console.SetOut(output);log.Dispose();}
   output.WriteLine("PASS 18 first-packet races, 10/20/50 ms packets, short sound, speech, stop, pause, missing packet and replacement");
   output.WriteLine("PASS 14 worker write decisions before dispatcher drain, including repairs and rejected stop; one simulated release and no second press");
 }
 public static void CheckLiveObservation(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");choose=Btn("choose");
   detail=(System.Windows.Controls.Border)bar.FindName("detail");send=Btn("send");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");opt.read=false;
   CheckSpeechPriority();
   var original=browserHost;var output=Console.Out;var log=new StringWriter();
   var source=new Shared{handle=new IntPtr(551),process=281,name="模拟窗口"};
   var front=CopyWindow(source);var fixedWindow=CopyWindow(source);
   uint stamp=42;
   var host=new AppHost{identity=h=>CopyWindow(fixedWindow),arm=ms=>{}};
   appHost=host;browserHost=new BrowserHost{front=()=>CopyWindow(front),inputStamp=()=>stamp};
   int scans=0,now=int.MaxValue-300;
   Func<Task<View>> sample=null;
   host.inspect=(h,p,mode)=>{
     if(h!=source.handle||p!=source.process||mode!=0)throw new Exception("unexpected sample scope");
     scans++;return sample();
   };
   Func<int,int> time=ms=>unchecked(now+ms);
   Func<bool,int,LiveObservation> start=(fixedShare,mode)=>{
     Stop(false);input.Clear();paused=false;last="上次内容";steps.Clear();
     pinned=fixedShare;Combo("vision").SelectedIndex=mode;
     front=CopyWindow(source);fixedWindow=CopyWindow(source);
     shared.Clear();shared.Add(CopyWindow(source));target=source.handle;pid=source.process;
     requestGeneration++;task="总结当前窗口";BeginRoute(task);answerOnly=true;busy=true;
     view=ReviewPage("旧控件","收藏夹");
     if(mode==1)view.controls.Add(new Item{kind="OCR",name="旧识别",id=2,rect=view.controls[0].rect});
     sample=()=>Task.FromResult(ReviewPage("旧控件","收藏夹"));scans=0;
     SendObservation(++seq,new Observation()).GetAwaiter().GetResult();
     if(liveObservation==null||modelDeadline==null||!log.ToString().Contains("旧控件"))
       throw new Exception("missing observation watch");
     log.GetStringBuilder().Clear();
     return liveObservation=new LiveObservation(view,now);
   };
   Func<int> cancels=()=>Regex.Matches(log.ToString(),"\"cancel\":true").Count;
   Action<int> reply=number=>Receive(json.Serialize(new{seq=number,action="answer",message="测试答复"}));
   try{
     Console.SetOut(log);
     foreach(int mode in new[]{0,1,2}){
       var watcher=start(false,mode);
       watcher.Tick(time(719));
       if(scans!=0)throw new Exception("read too early");
       foreach(int ms in new[]{720,721,2159,2160,5039,5040,8039,8040})watcher.Tick(time(ms));
       if(scans!=4||!busy||paused||log.ToString()!="")throw new Exception("unstable cadence or leaked probe "+mode);
       reply(seq);
       if(busy||liveObservation!=null||modelDeadline!=null||status.Text!="测试答复")throw new Exception("stable reply rejected");
     }
     foreach(string cause in new[]{"handle","title","process","pin","mode","fixedTitle","generation"}){
       var watcher=start(cause=="fixedTitle",0);int token=seq;
       if(cause=="handle")front.handle=new IntPtr(777);
       if(cause=="title")front.name="别的文档";
       if(cause=="process")front.process++;
       if(cause=="mode")Combo("vision").SelectedIndex=1;
       if(cause=="pin")pinned=true;
       if(cause=="fixedTitle")fixedWindow.name="已换文档";
       if(cause=="generation")requestGeneration++;
       watcher.Tick(time(120));front=CopyWindow(source);fixedWindow=CopyWindow(source);
       reply(token);watcher.Tick(time(800));
       if(scans!=0||busy||liveObservation!=null||modelDeadline!=null||status.Text.Contains("测试答复")||
          cancels()!=1||log.ToString().Contains("\"controls\""))throw new Exception("lost interim identity "+cause);
     }
     var fixedWatch=start(true,0);front.name="其他前台";fixedWatch.Tick(time(720));
     if(scans!=1||paused||!busy)throw new Exception("pinned sample followed foreground");
     foreach(string cause in new[]{"same","changed","stop","successor"}){
       var watcher=start(false,0);int token=seq;
       bool early=false;
       sample=()=>{
         reply(token);
         early=!busy||paused||status.Text=="测试答复"&&modelDeadline==null;
         if(cause=="stop")Stop(false);
         if(cause=="successor")start(false,0);
         return Task.FromResult(cause=="same"?ReviewPage("旧控件","收藏夹"):ReviewPage("变更"));
       };
       watcher.Tick(time(720));LayoutPump(80);
       if(early)throw new Exception("reply bypassed provider startup "+cause);
       if(cause=="same"?(busy||status.Text!="测试答复"):
          cause=="changed"?(!busy||!paused||refreshReview==null):
          cause=="stop"?(busy||liveObservation!=null):
          (!busy||paused||seq==token||modelDeadline==null||liveObservation==watcher))
         throw new Exception("reply during provider startup "+cause);
     }
     foreach(string cause in new[]{"same","lost","nested","scope"}){
       var watcher=start(false,0);int reads=0;
       var savedFront=browserHost.front;
       LiveObservation next=null;
       browserHost.front=()=>{
         reads++;
         if(reads==1){
           if(cause=="nested")watcher.Tick(time(1440));
           else if(cause=="scope")shared.Clear();
           else{
             browserHost.front=savedFront;
             next=start(false,0);
             if(cause=="lost")return null;
           }
         }
         return CopyWindow(front);
       };
       try{watcher.Tick(time(720));}finally{browserHost.front=savedFront;}
       if(cause=="nested"?(reads!=2||scans!=1||!busy||paused):
          cause=="scope"?(busy||scans!=0||!status.Text.Contains("忽略旧回复")):
          (next==null||liveObservation!=next||!busy||paused||modelDeadline==null||scans!=0||cancels()!=0))
         throw new Exception("reentrant identity "+cause+" reads="+reads+" scans="+scans);
     }
     foreach(string cause in new[]{"name","move","count","kind","id","area","fault","null","timeout"}){
       var watcher=start(false,0);int token=seq;
       var pendingRead=new TaskCompletionSource<View>();
       var page=ReviewPage("旧控件","收藏夹");
       if(cause=="name")page.controls[1].name="新控件";
       if(cause=="move")page.controls[0].rect=page.controls[1].rect;
       if(cause=="count")page.controls.RemoveAt(0);
       if(cause=="kind")page.controls[0].kind="MenuItem";
       if(cause=="id")page.controls[0].id=14;
       if(cause=="area")page.area=new System.Windows.Rect(0,1,600,400);
       sample=()=>{if(cause=="fault")throw new IOException("fake");return cause=="timeout"?pendingRead.Task:Task.FromResult(cause=="null"?null:page);};
       watcher.Tick(time(720));watcher.Tick(time(3220));
       pendingRead.SetResult(page);LayoutPump(25);
       reply(token);Confirm();SpeechEvent(new VoiceGate(),"继续",true);SpeechEvent(new VoiceGate(),"暂停",true);
       if(!busy||!paused||view!=null||last!=""||refreshReview==null||modelDeadline!=null||liveObservation!=null||
          scans!=1||cancels()!=1||log.ToString().Contains("\"controls\"")||!status.Text.Contains("重新查看"))
         throw new Exception("changed page escaped manual review "+cause+" "+status.Text);
       Panel("controls",false);Confirm(true);Panel("controls",true);
       if(scans!=1)throw new Exception("invisible approval");
       sample=()=>Task.FromResult(ReviewPage("用户核对后的页面"));Confirm(true);LayoutPump(25);
       var payload=log.ToString();reply(token);
       if(!busy||paused||refreshReview!=null||liveObservation==null||scans!=2||!payload.Contains("用户核对后的页面")||
          payload.Contains("上次内容")||payload.Contains("旧控件")||payload.Contains("新控件")||status.Text=="测试答复")
         throw new Exception("incorrect refresh "+cause+" "+status.Text);
     }
     foreach(string cause in new[]{"stop","newer","changed","same","long","model","undo","list","instructions"}){
       string originalModel=opt.model,originalInstructions=opt.custom;
       var watcher=start(false,0);var delayed=new TaskCompletionSource<View>();
       sample=()=>delayed.Task;watcher.Tick(time(720));watcher.Tick(time(1800));
       if(scans!=1)throw new Exception("overlapping probes");
       int token=seq;reply(token);reply(token);
       if(!busy||status.Text=="测试答复")throw new Exception("early reply during read");
       if(cause=="stop")SpeechEvent(new VoiceGate(),"停止",true);
       if(cause=="newer"){
         var newer=start(false,0);newer.Tick(time(720));
         if(scans!=0)throw new Exception("probe pileup across requests");
       }
       if(cause=="long")LayoutPump(520);
       if(cause=="model")opt.model="test/changed";
       if(cause=="undo"){RecordInputChange();RecordInputChange();}
       if(cause=="list")shared[0].name="新窗口";
       if(cause=="instructions")opt.custom="更新指令";
       delayed.SetResult(cause=="changed"?ReviewPage("下一页"):ReviewPage("旧控件","收藏夹"));LayoutPump(60);
       opt.model=originalModel;opt.custom=originalInstructions;
       if(cause=="same"){
         if(busy||status.Text!="测试答复"||cancels()!=1)throw new Exception("stable pending read lost");
       }else if(cause=="stop"){
         if(busy||status.Text!="已停止"||cancels()!=1)throw new Exception("probe blocked stop");
       }else if(cause=="newer"){
         if(!busy||paused||seq==token||liveObservation==null||cancels()!=0)throw new Exception("old probe retired replacement");
       }else if(cause=="model"||cause=="undo"||cause=="list"||cause=="instructions"){
         if(busy||modelDeadline!=null||modelRead!=null||liveObservation!=null||cancels()!=1||
            !status.Text.Contains("忽略旧回复"))throw new Exception("stale pending reply "+cause);
       }else if(!busy||!paused||refreshReview==null||cancels()!=1||status.Text=="测试答复")
         throw new Exception("pending sample accepted stale answer "+cause);
     }
     foreach(string cause in new[]{"expired","title","scope","input","stop","late","takeover","model","instructions","undo","list","step","question","midRead","lateEdit"}){
       string oldModel=opt.model,oldCustom=opt.custom;
       var watcher=start(false,0);sample=()=>Task.FromResult(ReviewPage("变更"));
       watcher.Tick(time(720));if(refreshReview==null)throw new Exception("missing prompt "+cause);
       if(cause=="model")opt.model="test/changed";
       if(cause=="instructions")opt.custom="新指令";
       if(cause=="undo"){RecordInputChange();RecordInputChange();}
       if(cause=="list")shared[0].name="另一页";
       if(cause=="step")steps.Add("额外操作");
       if(cause=="question")launchQuestion="其他问题";
       if(cause=="midRead"){
         int reads=0;
         browserHost.front=()=>{if(++reads==2)opt.custom="读取期间变化";return CopyWindow(front);};
       }
       if(cause=="expired"){refreshReview.until=DateTime.UtcNow.AddSeconds(-1);UpdateBarContent();}
       if(cause=="title")front.name="另一个文档";
       if(cause=="scope")Combo("vision").SelectedIndex=2;
       if(cause=="input")input.Text="新指令";
       if(cause=="stop")Stop(false);
       var late=new TaskCompletionSource<View>();sample=()=>late.Task;Confirm(true);
       if(cause=="late")Stop(false);
       if(cause=="takeover")stamp++;
       if(cause=="lateEdit"){RecordInputChange();RecordInputChange();}
       late.SetResult(ReviewPage("不应发送"));LayoutPump(30);
       opt.model=oldModel;opt.custom=oldCustom;browserHost.front=()=>CopyWindow(front);
       if(busy||refreshReview!=null||log.ToString().Contains("\"controls\"")||bar.IsVisible||
          scans!=(cause=="late"||cause=="takeover"||cause=="lateEdit"?2:1))throw new Exception("stale refresh "+cause);
     }
   }finally{Stop(false);Console.SetOut(output);log.Dispose();browserHost=original;appHost=null;}
   Console.WriteLine("PASS 3 sharing modes, bounded local control probes, clock wrap, 7 identity changes and pinned scope");
   Console.WriteLine("PASS 9 changed or failed scans, manual refresh only, no previous-page data; 15 invalidations");
   Console.WriteLine("PASS 9 reply races including model, edit undo, sharing list and instructions while sampling");
     Console.WriteLine("PASS 4 replies inside provider startup and 4 nested identity checks, one scan with two identity reads");
 }
 public static void CheckPreferences(string xaml,string work){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   string dir=Path.Combine(work,"prefs-"+Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(dir);
   string path=Path.Combine(dir,"settings.json");
   var user=new Options{speed=2,hot=3,dock=-1,animations=2,custom=" 甲\n乙 “原样” 🎯 ",model="test-model",autoNavigate=false,read=false,voiceDraft=true};
   Action<Action,string> denied=(operation,label)=>{
     try{operation();}catch(IOException){Assert(true,label);return;}
     throw new Exception("unexpected write "+label);
   };
   Func<Options,bool> guarded=v=>v.autoNavigate==false&&v.voiceDraft&&!v.read;
   try{
     var store=preferences=new Preferences(path);
     var defaults=store.Load();
     Assert(defaults.speed==1&&defaults.autoNavigate==true&&!defaults.voiceDraft&&store.warning==""&&!File.Exists(path),
       "first use retains default mode without writing");
     denied(()=>store.Store(user,true,()=>{throw new IOException("simulated full disk");}),"first install interrupted");
     Assert(!File.Exists(path)&&Directory.GetFiles(dir,"*.tmp").Length==0,"failed initial save leaves no partial file");
     LoadOptions();
     Assert(store.warning!=""&&!Check("auto")&&Check("voiceDraft")&&!Check("read"),
       "missing settings after interrupted first save show guarded options");
     store.Store(user,true);
     var prior=File.ReadAllText(path);
     opt=store.Load();
     Assert(guarded(opt)&&opt.custom==user.custom&&opt.model==user.model&&opt.hot==3&&opt.dock==-1&&
       opt.animations==2&&opt.speed==2&&prior.Contains("\"settingsVersion\":1"),"reopen preserves manual approval, voice draft and Unicode");
     var stale=new Preferences(path);var old=stale.Load();
     opt.custom="已修改";
     denied(()=>store.Store(opt,true,()=>{
       if(File.ReadAllText(path)!=prior)throw new Exception("partial publication");
       throw new IOException("simulated interruption after flush");
     }),"interrupted replacement");
     Assert(File.ReadAllText(path)==prior&&Directory.GetFiles(dir,"*.tmp").Length==0,"original intact after interrupted replacement");
     using(var locked=new FileStream(path+".lock",FileMode.Open,FileAccess.ReadWrite,FileShare.None))
       denied(()=>store.Store(opt,true),"simultaneous writer refused without waiting");
     using(var opened=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
       denied(()=>store.Store(opt,true),"destination denies atomic replacement");
     Assert(File.ReadAllText(path)==prior&&Directory.GetFiles(dir,"*.tmp").Length==0,"locked destination retained");
     store.Store(opt,true);
     denied(()=>stale.Store(old,false),"stale docking instance refused");
     RememberDock(1);
     var moved=store.Load();
     Assert(moved.custom=="已修改"&&moved.dock==1&&guarded(moved),"drag-to-dock retains current policy");
     denied(()=>store.Store(opt,true,()=>File.WriteAllText(path,prior)),"external edit during staged write");
     Assert(File.ReadAllText(path)==prior,"external edit retained");
     File.WriteAllText(path,"{\"hot\":1,\"speed\":2,\"autoNavigate\":false,\"custom\":\"旧版\"}",new System.Text.UTF8Encoding(true));
     var legacy=store.Load();
     Assert(legacy.hot==1&&legacy.speed==2&&legacy.autoNavigate==false&&!legacy.voiceDraft&&legacy.custom=="旧版","legacy BOM and missing voiceDraft");
     File.WriteAllText(path,"{\"hot\":99,\"speed\":-1,\"animations\":4,\"dock\":2,\"autoNavigate\":false,\"voiceDraft\":true}");
     var invalid=store.Load();
     Assert(invalid.speed==1&&invalid.hot==3&&invalid.animations==0&&invalid.dock==0&&guarded(invalid),
       "bad presentation values cannot discard restrictive modes");
     foreach(var bad in new[]{"","null","{","{}","{\"hot\":1,\"speed\":2,\"settingsVersion\":1}",
       "{\"hot\":1,\"speed\":1,\"voiceDraft\":true}","{\"hot\":1,\"speed\":2,\"autoNavigate\":\"false\"}"}){
       File.WriteAllText(path,bad);opt=store.Load();
       if(!guarded(opt)||store.warning.Length==0||opt.hot!=3)throw new Exception("unsafe fallback "+bad);
       RememberDock(-1);
       if(File.ReadAllText(path)!=bad||opt.dock!=0)throw new Exception("dock overwrote corrupt settings");
     }
     Assert(true,"seven damaged settings preserved until manual save");
     store.Store(user,true);
     Assert(store.warning==""&&guarded(store.Load()),"explicit save repairs damaged file");
     foreach(var bytes in new[]{new byte[65537],System.Text.Encoding.UTF8.GetBytes("{\"settingsVersion\":2,\"hot\":0,\"speed\":1}")}){
       File.WriteAllBytes(path,bytes);
       if(!guarded(store.Load()))throw new Exception("unsupported settings enabled actions");
       denied(()=>store.Store(user,true),"unsupported or oversized settings never replaced");
     }
     File.WriteAllBytes(path,new byte[]{0xff,0x81});
     Assert(guarded(store.Load())&&store.warning!="","malformed UTF-8 held");
     store.Store(user,true);
     for(int i=0;i<32;i++){
       user.dock=i%3-1;store.Store(user,false);
       var loaded=new Preferences(path).Load();
       if(!guarded(loaded)||loaded.dock!=user.dock||loaded.custom!=user.custom)throw new Exception("repeated save "+i);
     }
     var preserved=Directory.GetFiles(dir,"settings.json.*.recovery");
     Assert(preserved.Length==2&&Directory.GetFiles(dir).Length==4&&new FileInfo(path+".lock").Length==0&&!bar.IsVisible,
       "32 reopen cycles retain only settings, empty lock and two explicit repair copies, hidden throughout");
     LoadOptions();
     Assert(!Check("auto")&&Check("voiceDraft")&&!Check("read")&&Combo("hot").SelectedIndex==3&&
       Combo("speed").SelectedIndex==2&&Combo("animations").SelectedIndex==2&&Combo("dock").SelectedIndex==user.dock+1&&
       ((System.Windows.Controls.TextBox)bar.FindName("custom")).Text.Replace("\r\n","\n")==user.custom,"hidden options restored");
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=w=>null;WireVoice(engine);
       int request=requestGeneration;
       engine.Transcript("点击发送",true,engine.Revision);LayoutPump(80);
       Assert(input.Text=="点击发送"&&requestGeneration==request&&!busy&&pending==null&&!bar.IsVisible,
         "reopened draft mode keeps action text in the bar");
       Mute();input.Clear();
     }
     ((System.Windows.Controls.CheckBox)bar.FindName("voiceDraft")).IsChecked=false;
     Combo("speed").SelectedIndex=0;
     ReadOptions();store.Store(opt,true);
     preferences=new Preferences(path);LoadOptions();
     Assert(!Check("auto")&&!Check("voiceDraft")&&opt.model==user.model&&Combo("speed").SelectedIndex==0,
       "settings round trip keeps unavailable model and explicit manual mode");
   }finally{
     foreach(var saved in Directory.GetFiles(dir,"settings.json.*.recovery"))File.Delete(saved);
     File.Delete(path);File.Delete(path+".lock");Directory.Delete(dir);
   }
 }
 static void CheckAvoidCost(){
   var page=ReviewPage(Enumerable.Range(0,180).Select(i=>"控件 "+i).ToArray());
   page.area=new System.Windows.Rect(0,0,600,7400);
   activations.Clear();
   try{
     for(int i=0;i<20;i++){
       var item=page.controls[i];
       activations.Add(new Activation(new Reply{action="click",id=i},item,page));
     }
     page.controls[130].name="控 件 3";
     Func<int[]> baseline=()=>page.controls.Where(item=>{
       var box=Region(item.rect,page.area);
       return activations.Any(prior=>prior.Matches(Normal(item.name),box,false));
     }).Select(x=>x.id).ToArray();
     Func<int[]> optimized=()=>AvoidedControls(page,null,null);
     var ids=baseline();
     if(ids.Length!=21||!ids.SequenceEqual(optimized()))throw new Exception("changed repeat guard");
     Func<Func<int[]>,long> measure=read=>{
       long bytes=GC.GetAllocatedBytesForCurrentThread();
       for(int i=0;i<32;i++)if(!ids.SequenceEqual(read()))throw new Exception("unstable repeat guard");
       return GC.GetAllocatedBytesForCurrentThread()-bytes;
     };
     long before=measure(baseline),after=measure(optimized);
     Assert(after<before,"32 pages x 180 controls x 20 actions, same 21 blocked ids, allocated bytes "+before+" -> "+after);
   }finally{activations.Clear();}
 }
 public static void CheckActionReview(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");choose=Btn("choose");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");opt.read=false;
   Combo("vision").SelectedIndex=0;
   CheckAvoidCost();
   var settings=ReviewPage("设置","保存");
   foreach(string command in new[]{"打开设置","请帮我打开「设置」","设置","进入设置"})
     Assert(LocalButton(command,settings.controls).id==0,"local navigation button "+command);
   foreach(string command in new[]{"设置？","不要打开设置","搜索设置","告诉我设置在哪里","点击保存","请打开设置然后付款","“设置”"})
     Assert(LocalButton(command,settings.controls)==null,"no local button "+command);
   var duplicates=ReviewPage("设置","设 置");
   Assert(LocalButton("打开设置",duplicates.controls)==null,"duplicate buttons");
   duplicates.controls[1].kind="TabItem";
   Assert(LocalButton("打开设置",duplicates.controls)==null,"duplicate across roles");
   var destination=new Shared{handle=new IntPtr(210),process=15,name="模拟任务"};
   var front=CopyWindow(destination);
   var previous=browserHost;uint stamp=19;
   var delays=new System.Collections.Generic.List<int>();
   int scans=0;
   Func<int,View> result=n=>settings;
   var fake=new AppHost{
     arm=ms=>{},ready=t=>Task.FromResult(true),
     inspect=(h,p,m)=>{
       if(h!=destination.handle||p!=destination.process||m!=0)throw new Exception("unexpected scope");
       return Task.FromResult(result(++scans));
     },
     identity=h=>CopyWindow(front),
     delay=ms=>{delays.Add(ms);return Task.FromResult(0);}
   };
   var inspect=fake.inspect;var wait=fake.delay;
   browserHost=new BrowserHost{front=()=>CopyWindow(front),inputStamp=()=>stamp};appHost=fake;
   var output=Console.Out;var messages=new StringWriter();
   Func<string,bool,string,ActionReview> start=(instruction,model,expected)=>{
     Stop(false);messages.GetStringBuilder().Clear();scans=0;delays.Clear();last="";input.Clear();
     fake.inspect=inspect;fake.delay=wait;Combo("vision").SelectedIndex=0;pinned=false;
     front=CopyWindow(destination);target=front.handle;pid=front.process;
     shared.Clear();shared.Add(CopyWindow(front));requestGeneration++;steps.Clear();view=settings;
     task=instruction;BeginRoute(task);busy=true;
     var source=new Observation();
     var a=new Reply{action="click",id=0,observed=source,fromModel=model,expect=expected};
     var check=BeginActionReview(a,view.controls[0]);
     if(check==null)throw new Exception("no result guard");
     // Simulate the provider having returned. Never enter pointer, focus,
     // native action, preview or UI Automation paths in these checks.
     steps.Add("click 设置");
     return check;
   };
   Action<ActionReview> run=check=>{
     var done=ReviewActivation(check,seq,stamp);
     LayoutPump(40);
     if(!done.IsCompleted)throw new Exception("unexpected pending probe");
     done.GetAwaiter().GetResult();
   };
   const string local="点击设置然后总结一下当前内容",modelTask="帮我查看隐私选项的说明";
   try{
     Console.SetOut(messages);
     foreach(int phase in new[]{1,2})
     foreach(string change in new[]{"command","scope","stop","successor"}){
       var prior=start(modelTask,true,"隐私");
       reviewing=null;
       int reads=0;
       var saved=browserHost.front;
       browserHost.front=()=>{
         if(++reads==phase){
           if(change=="command")task="另一指令";
           if(change=="scope")shared.Clear();
           if(change=="stop")Stop(false);
           if(change=="successor"){Stop(false);busy=true;task="接替";status.Text="新任务";}
         }
         return CopyWindow(front);
       };
       try{Reload(prior.origin).GetAwaiter().GetResult();}
       finally{browserHost.front=saved;}
       bool newer=change=="successor";
       if(reads!=phase||scans!=0||busy!=newer||newer&&(task!="接替"||status.Text!="新任务")||
          messages.ToString().Contains("\"controls\""))throw new Exception("unsafe reload "+phase+" "+change);
     }
     foreach(string cause in new[]{"unique","duplicate","clipped","edge","empty","loading","edit","ocr","ocrTwin"}){
       string label=cause=="loading"?"正在加载…":"隐私";
       var probe=start(modelTask,true,label);
       var page=cause=="duplicate"||cause=="ocrTwin"?ReviewPage(label,label):ReviewPage(label);
       var item=page.controls[0];
       if(cause=="clipped")item.originalName=label+"政策";
       if(cause=="edge")item.rect=new System.Windows.Rect(page.area.Right,20,100,30);
       if(cause=="empty")item.rect=new System.Windows.Rect(60,30,0,0);
       if(cause=="edit")item.kind="Edit";
       if(cause=="ocr"||cause=="ocrTwin")item.kind="OCR";
       bool appeared=cause=="unique"||cause=="ocrTwin";
       if(probe.Compare(page)!=appeared)throw new Exception("local effect "+cause);
       var effect=probe.activation;effect.expected=label;effect.completed=steps.Count;
       activations.Add(effect);
       string sent=json.Serialize(ObservationData(page));
       if((effect.evidence=="appeared")!=appeared)throw new Exception("model effect "+cause);
       if(cause!="edge"){
         bool blocked=cause!="unique";
         if(RepeatsActivation(new Reply{action="click",id=0},item,page)!=blocked||
            sent.Contains("\"avoid\":[0")!=blocked)throw new Exception("repeat exception "+cause+" "+sent);
       }
       if(cause=="unique"){
         page.controls.Add(ReviewPage(label).controls[0]);
         if(!RepeatsActivation(new Reply{action="click",id=0},item,page))throw new Exception("stale successor");
       }
     }
     var check=start("点击设置然后点击隐私",false,null);
     if(check.expect!="隐私"||check.Compare(ReviewPage("网络","设置"))||check.Compare(ReviewPage("网络","设置"))||
       !check.Compare(ReviewPage("设置","隐私")))throw new Exception("exact successor not required");
     check=start("点击设置然后点击隐私",false,null);
     result=n=>ReviewPage("设置","网络");
     run(check);
     if(busy||leg!=0||scans!=4||status.Text.Contains("完成")||!status.Text.Contains("未能核对")||
       String.Join(",",delays)!="160,320,640,1200"||messages.ToString().Contains("\"controls\""))throw new Exception("missed successor advanced");
     check=start(local,false,null);
     result=n=>n==1?ReviewPage("保存","设置"):n==2?ReviewPage("正在加载…"):ReviewPage("隐私","设置");
     run(check);
     var payload=messages.ToString();
     if(!busy||!answerOnly||steps.Count!=1||scans!=4||!payload.Contains("\"status\":\"changed\"")||
       !payload.Contains("\"task\":\"总结一下当前内容\"")||payload.Contains("保存"))throw new Exception("fresh remaining question "+status.Text);
     check=start(local,false,null);
     if(check.Compare(ReviewPage("载入"))||check.Compare(ReviewPage("加载中..."))||
       check.Compare(ReviewPage("加载中..."))||check.Compare(ReviewPage("新内容"))||
       check.Compare(ReviewPage("另一个内容")))throw new Exception("transient label passed");
     check=start(modelTask,true,"隐私");
     result=n=>n<3?ReviewPage("设置","加载中"):ReviewPage("隐私","设置","新的入口");
     run(check);
     payload=messages.ToString();
     if(!busy||answerOnly||scans!=3||steps.Count!=1||!payload.Contains("\"avoid\":[1]")||
       !payload.Contains("\"status\":\"appeared\"")||!payload.Contains("\"expected\":\"隐私\"")||
       payload.Contains("加载中")||payload.Contains("保存"))throw new Exception("model evidence "+status.Text);
     foreach(var action in new[]{"click","double","right","key"}){
       var a=new Reply{id=1,action=action,text=action=="key"?"enter":""};
       if(!RepeatsActivation(a,view.controls[1],view)||RepeatsActivation(a,view.controls[2],view))
         throw new Exception("reindexed activation "+action);
     }
     if(RepeatsActivation(new Reply{action="key",text="tab",id=1},view.controls[1],view)||
       !RepeatsActivation(new Reply{action="click",id=-1},settings.controls[0],view))throw new Exception("box or key guard");
     // A duplicated id goes through the native reply guard, before preview.
     Receive(json.Serialize(new{seq,action="click",id=1}));
     if(busy||pending!=null||!status.Text.Contains("重复")||activations.Count!=0)throw new Exception("duplicate not retired");
     check=start(modelTask,true,"隐私");
     result=n=>n<=4?settings:ReviewPage("设置","隐私");
     run(check);
     if(scans!=4||!busy||modelView==null||!messages.ToString().Contains("\"status\":\"unconfirmed\""))
       throw new Exception("uncertain feedback missing");
     Receive(json.Serialize(new{seq,action="wait"}));LayoutPump(35);
     if(scans!=5||steps.Count!=1||!messages.ToString().Contains("\"status\":\"appeared\""))throw new Exception("late effect");
     check=start(modelTask,true,"隐私");
     var pause=new TaskCompletionSource<int>();fake.delay=ms=>pause.Task;
     var first=ReviewActivation(check,seq,stamp);Pause();
     if(!paused||!busy||reviewing!=check||!status.Text.Contains("只核对"))throw new Exception("lost paused activation");
     fake.delay=wait;result=n=>ReviewPage("设置","隐私");
     stamp++;Confirm();pause.SetResult(0);LayoutPump(50);
     if(!first.IsCompleted||paused||!busy||scans!=1||activations.Count!=1||steps.Count!=1||reviewing!=null)
       throw new Exception("double submission on resume");
     check=start(modelTask,true,"隐私");Pause();
     if(busy||reviewing!=null||!status.Text.Contains("可能"))throw new Exception("interrupted dispatch replay");
     foreach(var cause in new[]{"stop","pid","window","stamp","scope","titleAndInput","draft","request","replace","pinned","unsafeTitle"}){
       check=start(modelTask,true,"隐私");
       var later=new TaskCompletionSource<View>();
       fake.inspect=(h,p,m)=>later.Task;
       var work=ReviewActivation(check,seq,stamp);
       if(cause=="stop")Stop(false);
       if(cause=="pid")front.process++;
       if(cause=="window")front.handle=new IntPtr(211);
       if(cause=="stamp")stamp++;
       if(cause=="scope")Combo("vision").SelectedIndex=1;
       if(cause=="titleAndInput"){front.name="其他文档";stamp++;}
       if(cause=="unsafeTitle")front.name="换行\n确认";
       if(cause=="draft")input.Text="新草稿";
       if(cause=="request")requestGeneration++;
       if(cause=="replace"){Stop(false);busy=true;status.Text="新任务";}
       if(cause=="pinned")pinned=true;
       later.SetResult(ReviewPage("设置","隐私"));LayoutPump(45);
       if(!work.IsCompleted||reviewing!=null||activations.Count!=0||messages.ToString().Contains("\"controls\"")||
          (cause=="replace"?!busy||status.Text!="新任务":busy))throw new Exception("unsafe follow-up "+cause);
     }
     check=start(modelTask,true,"隐私");
     fake.inspect=(h,p,m)=>{throw new InvalidOperationException("fake provider");};
     run(check);
     if(busy||bar.IsVisible||reviewing!=null||!status.Text.Contains("未能读取"))throw new Exception("provider failure");
     // A changed title never authorizes a read by itself. Discard a scan
     // already in flight and require a new observation after manual review.
     const string changed="说明页 · 新标题";
     check=start(modelTask,true,"隐私");
     last="旧页面对话";
     var blockedRead=new TaskCompletionSource<View>();
     fake.inspect=(h,p,m)=>blockedRead.Task;
     int oldSeq=seq,oldRequest=requestGeneration;
     var blockedWork=ReviewActivation(check,seq,stamp);
     front.name=changed;
     blockedRead.SetResult(ReviewPage("旧读数","隐私"));LayoutPump(55);
     if(!blockedWork.IsCompleted||pageChange==null||!paused||!busy||view!=null||last!=""||pending!=null||
        !Shown("controls")||!status.Text.Contains(changed)||!status.Text.Contains(Scope())||
        messages.ToString().Contains("\"controls\""))throw new Exception("missing explicit page review "+status.Text);
     fake.inspect=inspect;result=n=>ReviewPage("隐私","设置","确认后新读数");
     Receive(json.Serialize(new{seq=oldSeq,action="answer",message="旧答复"}));
     SpeechEvent(new VoiceGate(),"继续",true);
     SpeechEvent(new VoiceGate(),"暂停",true);
     SpeechEvent(new VoiceGate(),"关闭麦克风",true);
     Panel("controls",false);Confirm(true);Panel("controls",true);
     if(!paused||!busy||pageChange==null||scans!=0||!status.Text.Contains(changed)||pageChange.ticket!=seq)
       throw new Exception("voice or hidden prompt approved a page");
     status.Text="其他提示";Confirm(true);
     if(pageChange==null||scans!=0||!status.Text.Contains(changed))throw new Exception("stale approval panel");
     stamp++;Confirm(true);LayoutPump(45);
     payload=messages.ToString();
     if(pageChange!=null||reviewing!=null||!busy||paused||scans!=1||steps.Count!=1||activations.Count!=1||
        requestGeneration!=oldRequest+1||shared.Count!=1||!SameWindow(front,shared[0])||
        payload.Contains("旧读数")||payload.Contains("旧页面对话")||payload.Contains(destination.name)||
        !payload.Contains("\"pageConfirmed\":true")||!payload.Contains("确认后新读数")||!payload.Contains(changed)||
        !payload.Contains("\"avoid\":[1]")||!payload.Contains("\"status\":\"appeared\""))
       throw new Exception("incorrect resumed model context "+status.Text+" "+payload);
     front.name="第二次改名";Receive(json.Serialize(new{seq,action="answer",message="不要接受"}));
     if(busy||pageChange!=null||scans!=1||status.Text.Contains("不要接受"))throw new Exception("second rename reused approval");

     check=start(local,false,null);front.name=changed;run(check);
     if(pageChange==null||scans!=0)throw new Exception("missing local handoff");
     result=n=>ReviewPage("设置","新文档内容");
     Confirm(true);LayoutPump(30);
     if(paused||!busy||!answerOnly||scans!=2||steps.Count!=1||!messages.ToString().Contains("\"task\":\"总结一下当前内容\""))
       throw new Exception("local successor lost "+status.Text);
     check=start("点击设置然后点击隐私",false,null);front.name=changed;run(check);
     result=n=>ReviewPage("无关内容");
     Confirm(true);LayoutPump(30);
     if(busy||scans!=4||leg!=0||!status.Text.Contains("未能核对")||messages.ToString().Contains("\"controls\""))
       throw new Exception("title treated as successor evidence");
     foreach(string stage in new[]{"reply","wait","monitor"}){
       check=start(modelTask,true,"隐私");result=n=>ReviewPage("设置","隐私");run(check);
       if(modelView==null||activations.Count!=1||scans!=1)throw new Exception("missing initial model context");
       int previousSeq=seq;
       messages.GetStringBuilder().Clear();
       if(stage=="monitor"){
         if(liveObservation==null)throw new Exception("missing live page watch");
         front.name=changed;
         liveObservation.Tick(unchecked(Environment.TickCount+250));
       }else if(stage=="reply"){
         front.name=changed;
         Receive(json.Serialize(new{seq,action="answer",message="过期操作结果"}));
       }else{
         var sleeping=new TaskCompletionSource<int>();fake.delay=ms=>sleeping.Task;
         Receive(json.Serialize(new{seq,action="wait"}));front.name=changed;sleeping.SetResult(1);LayoutPump(45);
       }
       if(!busy||!paused||scans!=1||pageChange==null||pending!=null||messages.ToString().Contains("\"controls\""))
         throw new Exception("late page change "+stage+" "+status.Text);
       result=n=>ReviewPage("设置","全新读数");fake.delay=wait;
       Confirm(true);LayoutPump(35);
       Receive(json.Serialize(new{seq=previousSeq,action="answer",message="旧答复"}));
       payload=messages.ToString();
       if(!busy||paused||steps.Count!=1||activations.Count!=1||scans!=2||!payload.Contains("全新读数")||
          !payload.Contains("\"status\":\"unconfirmed\"")||!payload.Contains("\"pageConfirmed\":true")||
          status.Text.Contains("旧答复")||reloads!=(stage=="wait"?1:0))throw new Exception("stale model result "+stage);
     }
     foreach(string cause in new[]{"stop","expiry","request","title","revert","process","handle","mode","pin","step","replace","atRead","undo","model","instructions","shareList","midRead"}){
       check=start(modelTask,true,"隐私");front.name=changed;run(check);
       if(pageChange==null||!paused||scans!=0)throw new Exception("missing prompt "+cause);
       string priorModel=opt.model,priorCustom=opt.custom;
       if(cause=="model")opt.model="fixture/other";
       if(cause=="instructions")opt.custom="新指令";
       if(cause=="undo"){RecordInputChange();RecordInputChange();}
       if(cause=="stop")SpeechEvent(new VoiceGate(),"停止",true);
       if(cause=="expiry")pageChange.until=DateTime.UtcNow.AddSeconds(-1);
       if(cause=="shareList")shared.Add(CopyWindow(front));
       if(cause=="midRead"){
         int reads=0;
         browserHost.front=()=>{if(++reads==2)RecordInputChange();return CopyWindow(front);};
       }
       if(cause=="request")requestGeneration++;
       if(cause=="title")front.name="其他文档";
       if(cause=="revert")front.name=destination.name;
       if(cause=="process")front.process++;
       if(cause=="handle")front.handle=new IntPtr(317);
       if(cause=="mode")Combo("vision").SelectedIndex=1;
       if(cause=="pin")pinned=true;
       if(cause=="step")steps.Add("另一步");
       if(cause=="replace")task="另一个任务";
       if(cause=="atRead"){
         int reads=0;
         browserHost.front=()=>{if(++reads>1)front.name="再次变化";return CopyWindow(front);};
       }
       Confirm(true);LayoutPump(10);
       opt.model=priorModel;opt.custom=priorCustom;
       browserHost.front=()=>CopyWindow(front);
       if(busy||pageChange!=null||pending!=null||scans!=0||messages.ToString().Contains("\"controls\""))
         throw new Exception("changed page guard escaped "+cause);
     }
     check=start(modelTask,true,"隐私");result=n=>ReviewPage("设置","隐私");run(check);
     Pause();front.name=changed;Confirm();LayoutPump(25);
     if(busy||scans!=1||pageChange!=null||!status.Text.Contains("暂停期间"))throw new Exception("generic resume read another document");
     check=start(modelTask,true,"隐私");result=n=>ReviewPage("设置","隐私");run(check);
     Pause();Confirm();LayoutPump(25);
     if(!busy||paused||scans!=2||steps.Count!=1)throw new Exception("same-page pause/resume lost");
     check=start(modelTask,true,"隐私");front.name=changed;run(check);
     var delayed=new TaskCompletionSource<View>();fake.inspect=(h,p,m)=>delayed.Task;
     Confirm(true);Stop(false);status.Text="新任务";
     delayed.SetResult(ReviewPage("迟到页面","隐私"));LayoutPump(50);
     if(busy||bar.IsVisible||status.Text!="新任务"||reviewing!=null||messages.ToString().Contains("\"controls\""))
       throw new Exception("late confirmed read escaped stop");
   }finally{Stop(false);Console.SetOut(output);messages.Dispose();appHost=null;browserHost=previous;}
   Console.WriteLine("PASS 8 reload checks: changed task, scope, stop and successor before and after delay");
   Console.WriteLine("PASS 9 successor checks: unique, duplicate, clipped, edge, empty, loading, edit, OCR and OCR twin");
   Console.WriteLine("PASS expected control, loading and transient labels, new context, bounded local checks and late evidence");
   Console.WriteLine("PASS duplicate by id/name/box and Enter, alternate target retained, pause/resume and 11 stale results");
   Console.WriteLine("PASS changed title during review, model reply and reload, manual only, local successor and no old page data");
   Console.WriteLine("PASS 17 invalid page approvals, voice pause/resume/stop/mute, late inspection, same and different page resume");
 }
 public static void CheckAppHandoff(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   choose=Btn("choose");
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   Combo("vision").SelectedIndex=0;
   opt.read=false;pinned=false;
   const string request="启动小画板然后总结一下当前内容",tail="总结一下当前内容";
   var split=AppQuery.First(request);
   Assert(split!=null&&split.label=="小画板"&&split.tail==tail,"launch keeps remaining task");
   foreach(string prefix in new[]{"先启动","请帮我先打开","麻烦你先开启应用"}){
     var plan=AppQuery.First(prefix+"小画板，然后"+tail);
     Assert(plan!=null&&plan.label=="小画板"&&plan.tail==tail,"ordered application handoff "+prefix);
   }
   Assert(AppQuery.First("打开小画板，然后输入“周一然后周二”").tail=="输入“周一然后周二”"&&
     AppQuery.First("请打开小画板接着打开帮助然后向下滚动").tail=="打开帮助然后向下滚动","quoted text and multi-step remainder preserved");
   foreach(var ignored in new[]{"不要打开小画板然后输入","打开小画板然后停止","启动小画板然后暂停",
       "打开小画板然后点它","搜索打开小画板然后点击","打开设置然后向下滚动","打开浏览器然后指出地址栏"})
     Assert(AppQuery.First(ignored)==null,"not an application handoff "+ignored);
   var app=new AppEntry{name="小画板",identity="vendor.board!app",item=new byte[]{2,0,0,0}};
   var desktop=new AppEntry{name="文档",identity="vendor.edit",executable=@"C:\Tools\Docs.exe"};
   Assert(AppMatches(app,app.identity,null)&&!AppMatches(app,"other.app",null)&&
     !AppMatches(app,null,desktop.executable)&&AppMatches(desktop,null,@"C:\TOOLS\docs.exe")&&
     !AppMatches(desktop,"other.app",desktop.executable)&&!AppMatches(desktop,null,@"D:\Tools\Docs.exe"),
     "package identity and exact executable, no name-only match");
   desktop.executable=@"C:\Windows\explorer.exe";
   Assert(!AppMatches(desktop,null,desktop.executable),"shared host cannot identify document");
   var page=new Shared{handle=new IntPtr(132),process=11,name="画布"};
   var wrong=new Shared{handle=new IntPtr(131),process=10,name=page.name};
   var front=CopyWindow(wrong);
   var output=Console.Out;
   var messages=new StringWriter();
   var original=browserHost;
   int starts=0,scans=0;
   uint stamp=5;
   var delays=new System.Collections.Generic.List<int>();
   var fake=new AppHost{
     find=q=>Task.FromResult(new[]{app}),activate=x=>{starts++;return x==app;},
     ready=t=>Task.FromResult(true),arm=t=>{},matches=(entry,p)=>Task.FromResult(entry==app&&p==page.process),
     delay=ms=>{delays.Add(ms);return Task.FromResult(0);},
     identity=h=>{throw new Exception("unexpected pinned inspection");},
     inspect=(h,p,m)=>{
       if(h!=page.handle||p!=page.process||m!=0||task!=tail||last!=""||shared.Count!=1||!SameWindow(page,shared[0]))
         throw new Exception("stale context");
       scans++;
       return Task.FromResult(new View{area=new System.Windows.Rect(0,0,500,200),
         controls=new System.Collections.Generic.List<Item>{new Item{id=0,kind="Text",name="本次观察"+scans,
           rect=new System.Windows.Rect(1,1,100,12)}}});
     }
   };
   appHost=fake;browserHost=new BrowserHost{front=()=>CopyWindow(front),inputStamp=()=>stamp};
   Action start=()=>{
     int before=starts;target=wrong.handle;pid=wrong.process;last="旧窗口私密内容";
     input.Text=request;Submit(null,true);
     if(pending==null||pending.action!="application"||starts!=before)throw new Exception("missing launch confirmation "+status.Text);
     Confirm(true);
     if(starts!=before+1||waitingLaunch==null||!paused||!busy||target!=IntPtr.Zero||last!="")
       throw new Exception("launch not waiting "+status.Text);
   };
   Action resume=()=>{front=CopyWindow(page);Confirm(true);LayoutPump(50);};
   Action<string> reply=action=>{Receive(json.Serialize(new{action,seq,message="总结结果"}));LayoutPump(35);};
   try{
     Console.SetOut(messages);
     pinned=true;input.Text=request;Submit(null,true);
     if(busy||starts!=0||pending!=null)throw new Exception("started chain from pinned window");
     pinned=false;start();Confirm(true);
     if(!busy||!paused||scans!=0||starts!=1)throw new Exception("same-title wrong application accepted");
     resume();
     if(scans!=1||modelView==null||waitingLaunch!=null||!answerOnly||!busy)throw new Exception("missing first observation "+status.Text);
     int old=seq;
     reply("wait");Receive(json.Serialize(new{action="wait",seq=old}));LayoutPump(35);
     if(scans!=2||reloads!=1||starts!=1||steps.Count!=0||delays[0]!=350)throw new Exception("repeat wait or repeated launch");
     reply("answer");
     string data=messages.ToString();
     if(busy||status.Text!="总结结果"||!data.Contains("本次观察1")||!data.Contains("本次观察2")||
        data.Contains("旧窗口私密内容")||data.Contains("vendor.board")||data.Contains("启动小画板")||!data.Contains(tail))
       throw new Exception("missing new observation or stale payload");
     start();resume();int before=scans;
     for(int i=0;i<4;i++)reply("wait");
     if(scans-before!=3||busy||modelView!=null||delays.Count!=4||delays[2]!=700||delays[3]!=1400||
        !messages.ToString().Contains("\"canWait\":false"))throw new Exception("wait budget");
     var verify=fake.matches;
     start();RecordInputChange();RecordInputChange();resume();
     if(busy||waitingLaunch!=null||scans!=before+3)throw new Exception("pre-check app edit undo");
     output.WriteLine("OK app handoff rejected edit and undo before approval");
     foreach(string cause in new[]{"stop","pause","scope","title","pid","draft","input","expiry","undo","model","instructions","host","shareList","lateEdit"}){
       var savedHost=browserHost;var savedFront=browserHost.front;
       string oldModel=opt.model,oldCustom=opt.custom;
       var wait=new TaskCompletionSource<bool>();
       fake.matches=(entry,id)=>wait.Task;before=scans;start();resume();Confirm(true);
       if(waitingLaunch==null||!waitingLaunch.checking)throw new Exception("missing identity lookup");
       if(cause=="stop")Stop(false);
       if(cause=="pause")Pause();
       if(cause=="scope")Combo("vision").SelectedIndex=1;
       if(cause=="title")front.name="其他文档";
       if(cause=="pid")front.process++;
       if(cause=="input")stamp++;
       if(cause=="draft")input.Text="新草稿";
       if(cause=="expiry")waitingLaunch.until=DateTime.UtcNow.AddSeconds(-1);
       if(cause=="host")browserHost=new BrowserHost{front=savedFront,inputStamp=()=>stamp};
       if(cause=="shareList")shared.Add(CopyWindow(front));
       if(cause=="lateEdit")browserHost.front=()=>{RecordInputChange();return CopyWindow(front);};
       if(cause=="undo"){RecordInputChange();RecordInputChange();}
       if(cause=="model")opt.model="fixture/other";
       if(cause=="instructions")opt.custom="新指令";
       wait.SetResult(true);LayoutPump(45);
       browserHost=savedHost;browserHost.front=savedFront;
       opt.model=oldModel;opt.custom=oldCustom;
       if(scans!=before||busy||waitingLaunch!=null)throw new Exception("unsafe handoff "+cause);
       input.Clear();Combo("vision").SelectedIndex=0;
     }
     fake.matches=verify;
     output.WriteLine("PASS 14 application identity interruptions, no page scan");
     foreach(string change in new[]{"model","instructions","mode"}){
       string oldModel=opt.model,oldCustom=opt.custom;
       int priorStarts=starts;
       target=wrong.handle;pid=wrong.process;input.Text=request;Submit(null,true);
       if(pending==null||pending.action!="application")throw new Exception("missing application preview");
       if(change=="model")opt.model="fixture/other";
       if(change=="instructions")opt.custom="新指令";
       if(change=="mode")Combo("vision").SelectedIndex=1;
       Confirm(true);LayoutPump(20);
       opt.model=oldModel;opt.custom=oldCustom;Combo("vision").SelectedIndex=0;
       if(starts!=priorStarts||busy||waitingLaunch!=null)throw new Exception("stale app preview "+change);
     }
     output.WriteLine("PASS application preview binds model, instructions and sharing mode");
     foreach(string change in new[]{"stop","scope","window","draft","paused","model","instructions","undo","list","fault","lateFault"}){
       string savedModel=opt.model,savedCustom=opt.custom;
       var delayed=new TaskCompletionSource<int>();
       fake.delay=ms=>delayed.Task;start();resume();before=scans;reply("wait");
       if(change=="stop")Stop(false);
       if(change=="scope")Combo("vision").SelectedIndex=1;
       if(change=="window")front=CopyWindow(wrong);
       if(change=="draft")input.Text="新草稿";
       if(change=="paused")Pause();
       if(change=="model")opt.model="test/another";
       if(change=="instructions")opt.custom="更换指令";
       if(change=="undo"){RecordInputChange();RecordInputChange();}
       if(change=="list")shared[0].name="其他窗口";
       if(change=="lateFault"){Stop(false);start();resume();before=scans;}
       if(change=="fault"||change=="lateFault")delayed.SetException(new IOException("simulated delay"));
       else delayed.SetResult(1);
       LayoutPump(55);
       opt.model=savedModel;opt.custom=savedCustom;
       if(change=="lateFault"){
         if(scans!=before||!busy||paused||modelDeadline==null)throw new Exception("late delay cancelled successor");
         Stop(false);continue;
       }
       if(change=="fault"&&!status.Text.Contains("已停止等待"))throw new Exception("delay failure lost");
       if(scans!=before||busy&&!paused)throw new Exception("resumed after "+change);
       Stop(false);input.Clear();Combo("vision").SelectedIndex=0;
     }
     output.WriteLine("PASS 11 delayed handoff cases including current and retired provider failures");
     start();resume();front.name="改名文档";reply("answer");
     if(busy||status.Text=="总结结果"||bar.IsVisible||modelDeadline!=null)throw new Exception("stale model response");
     var notes=new AppEntry{name="记事本",identity="fixture.notes",item=new byte[]{2,1,0,0}};
     fake.find=q=>Task.FromResult(new[]{notes,app});
     string originalQuestion="列出三个要点";
     int priorActivations=starts,priorReads=scans;
     Action previewNotes=()=>{
       Stop(false);input.Clear();messages.GetStringBuilder().Clear();
       target=wrong.handle;pid=wrong.process;front=CopyWindow(wrong);
       input.Text="启动记事本然后"+originalQuestion;Submit(null,true);
       if(reviewingApp==null||!reviewingApp.Displayed()||reviewingApp.preview==null||reviewingApp.preview.name!="记事本")
         throw new Exception("missing notes question preview "+status.Text);
     };
     foreach(string edit in new[]{"改成小画板","改成总结一下当前内容","改成小画板然后总结一下当前内容"}){
       previewNotes();var initial=reviewingApp;var stale=pending;
       input.Text=edit;Submit();Confirm(false,stale);
       string expected=edit.Contains("小画板")?"小画板":"记事本";
       string question=edit.Contains("总结")?tail:originalQuestion;
       if(reviewingApp==null||!reviewingApp.Displayed()||reviewingApp.until!=initial.until||
          reviewingApp.preview.name!=expected||reviewingApp.query.tail!=question||!status.Text.Contains(question)||
          pending==stale||starts!=priorActivations||scans!=priorReads)throw new Exception("typed handoff edit "+edit+" "+status.Text);
     }
     output.WriteLine("PASS typed target, question and combined changes preserve deadline and require new approval");
     foreach(string lost in new[]{"改成小画板","改成小画板然后提取标题","改成小画板然后发送","停止"}){
       previewNotes();
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=w=>null;WireVoice(engine);
         engine.Transcript("改成小画板然后总结",false,engine.Revision);
         engine.Transcript(lost,true,engine.Revision);LayoutPump(75);
         Confirm(true);
         if(busy||pending!=null||starts!=priorActivations||scans!=priorReads)
           throw new Exception("unsafe revised handoff "+lost+" "+status.Text);
         Mute();
       }
     }
     output.WriteLine("PASS missing or changed question, action and stop never launch");
     previewNotes();
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=w=>null;WireVoice(engine);
       var stale=pending;
       foreach(string partial in new[]{"改成小画","改成小画板","改成小画板然后","改成小画板然后总","改成小画板然后总结"}){
         engine.Transcript(partial,false,engine.Revision);Confirm(true);
         if(starts!=priorActivations||scans!=priorReads)throw new Exception("premature activation");
       }
       engine.Transcript("改成小画板然后"+tail,true,engine.Revision);LayoutPump(85);
       Confirm(false,stale);Confirm();
       if(reviewingApp==null||!reviewingApp.Displayed()||reviewingApp.preview.name!="小画板"||
          reviewingApp.query.tail!=tail||starts!=priorActivations||scans!=priorReads)throw new Exception("spoken handoff edit "+status.Text);
       Confirm(true);LayoutPump(30);
       if(starts!=priorActivations+1||waitingLaunch==null||scans!=priorReads)throw new Exception("wrong launch after edit "+status.Text);
       resume();
       if(scans!=priorReads+1||!answerOnly||launchQuestion!=tail||!messages.ToString().Contains(tail)||
         messages.ToString().Contains(originalQuestion)||messages.ToString().Contains("记事本"))
         throw new Exception("wrong read after edit "+status.Text);
       Receive(json.Serialize(new{seq,action="switch",window=0}));
       if(busy||pending!=null||!status.Text.Contains("只查看"))throw new Exception("action after edited question");
       Mute();
     }
     output.WriteLine("PASS five growing partials, new manual approval, one launch and read, no stale question or action");
     input.TextChanged+=delegate{RecordInputChange();};
     const string changedQuestion="列出画布要点";
     fake.inspect=(h,p,m)=>{
       scans++;
       if(h!=page.handle||p!=page.process||m!=0||!answerOnly||task!=changedQuestion||last!="")
         throw new Exception("stale application question");
       return Task.FromResult(ReviewPage("画布内容"));
     };
     foreach(bool voice in new[]{false,true}){
       Stop(false);messages.GetStringBuilder().Clear();
       start();front=CopyWindow(page);
       int count=starts,observed=scans;
       var initial=waitingLaunch;
       var consent=new ReviewGesture(Btn("approve"),()=>Confirm(true));
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=w=>null;WireVoice(engine);
         consent.Begin(PressKey.None);
         if(voice){
           engine.Transcript("不对改成列出",false,engine.Revision);
           Confirm(true);
           if(!initial.changing||scans!=observed||waitingLaunch!=initial)throw new Exception("early approval revived original question");
           engine.Transcript("不对改成"+changedQuestion,true,engine.Revision);LayoutPump(65);
         }else{input.Text="换成"+changedQuestion;Submit();}
         consent.Release(PressKey.None);consent.Invoke();Confirm();
         var edited=waitingLaunch;
         if(edited==null||edited==initial||!edited.ReviewVisible()||edited.tail!=changedQuestion||
            edited.until!=initial.until||edited.app!=initial.app||edited.candidate!=null||scans!=observed||starts!=count)
           throw new Exception("lost application question edit "+voice+" "+status.Text);
         Confirm(true);
         if(edited.candidate==null||scans!=observed||!paused)throw new Exception("unreviewed document title");
         Confirm(true);LayoutPump(40);
         if(!busy||paused||!answerOnly||scans!=observed+1||starts!=count||!messages.ToString().Contains(changedQuestion)||
            messages.ToString().Contains(tail))throw new Exception("wrong edited application read "+voice+" "+status.Text);
         Stop(false);Mute();
       }
     }
     output.WriteLine("PASS typed and spoken question changes after launch, held approval rejected, one fresh review and read");
     foreach(string cause in new[]{"lost","unsafe","uncertain","different","stop","expiry","undo","settings","empty"}){
       Stop(false);input.Clear();start();front=CopyWindow(page);
       int count=starts,observed=scans;
       string oldModel=opt.model;
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=w=>null;WireVoice(engine);
         if(cause=="expiry")waitingLaunch.until=DateTime.UtcNow.AddSeconds(-1);
         if(cause=="settings")opt.model="changed/model";
         if(cause=="undo"){
           input.Text="无关内容";input.Clear();input.Text="改成"+changedQuestion;Submit();
         }else{
           engine.Transcript("改成列出",false,engine.Revision);
           if(cause=="uncertain")engine.Uncertain("改成"+changedQuestion,engine.Revision);
           else engine.Transcript(cause=="lost"?"继续":cause=="different"?"改成总结内容":cause=="stop"?"停止":
             cause=="empty"?"":cause=="unsafe"?"改成列出要点然后发送":"改成"+changedQuestion,true,engine.Revision);
         }
         LayoutPump(70);Confirm(true);opt.model=oldModel;
         if(busy||waitingLaunch!=null||scans!=observed||starts!=count)throw new Exception("unsafe post-launch edit "+cause+" "+status.Text);
         Mute();
       }
     }
     output.WriteLine("PASS nine rejected post-launch edits, no read or relaunch");
   }finally{Console.SetOut(output);messages.Dispose();appHost=null;browserHost=original;}
   Console.WriteLine("PASS application handoff through new observations and final answer, no stale context or repeated launch");
   Console.WriteLine("PASS wrong process, changed title, stop, pause, sharing mode, takeover, draft, expiry and bounded refresh");
 }
 static void CheckBrowserWorker(BrowserHost fake,TextWriter log){
   var before=SynchronizationContext.Current;
   int caller=Thread.CurrentThread.ManagedThreadId;
   try{
     SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(bar.Dispatcher));
     fake.worker=true;
     foreach(string change in new[]{"request","scope","edits"}){
       int sends=0;
       bool scope=pinned;
       try{
         var attempt=DispatchLaunch(seq,inputChanges,2500,false,()=>{sends++;return true;},()=>{
           if(change=="request")requestGeneration++;
           if(change=="scope")pinned=!scope;
           if(change=="edits")inputChanges++;
           return true;
         });
         for(int n=0;n<120&&!attempt.IsCompleted;n++)LayoutPump(15);
         if(!attempt.IsCanceled||sends!=0)throw new Exception("changed launch approved "+change);
       }finally{pinned=scope;}
     }
     log.WriteLine("PASS 3 late approval changes prevented dispatch on worker");
     uint activity=1;fake.inputStamp=()=>activity;
     foreach(string cause in new[]{"normal","pause","stop","timeout","undo","activity"}){
       int launches=0;
       using(var entered=new ManualResetEventSlim())
       using(var release=new ManualResetEventSlim()){
         fake.startLimit=cause=="timeout"?350:3500;
         fake.start=info=>{
           if(Thread.CurrentThread.ManagedThreadId==caller)throw new Exception("UI dispatch");
           Interlocked.Increment(ref launches);entered.Set();
           if(!release.Wait(4000))throw new TimeoutException();
           return true;
         };
         input.Text="打开浏览器然后指出地址栏";Submit();
         var worker=launching;
         try{
           if(worker==null||!entered.Wait(2000)||!LaunchPending())throw new Exception("worker not running "+status.Text);
           if(cause=="stop")Stop(false);
           if(cause=="pause")Pause();
           if(cause=="undo"){input.Text="新内容";input.Clear();}
           if(cause=="activity")activity++;
           if(cause=="timeout"){
             LayoutPump(550);
             if(busy||!status.Text.Contains("超时"))throw new Exception("missing launch timeout "+status.Text);
             CheckLaunchWarning("browser timeout",log);
             input.Text="打开浏览器";Submit();
             if(busy||launches!=1||!status.Text.Contains("尚未完成"))throw new Exception("overlapping start");
           }
         }finally{release.Set();}
         if(!worker.Wait(2000))throw new Exception("worker drain");
         LayoutPump(60);
         bool follow=cause=="normal";
         if(launches!=1||busy!=follow||paused!=follow||(waitingLaunch!=null)!=follow)
           throw new Exception("late launch advanced "+cause+" "+status.Text);
         if(!follow)CheckLaunchWarning("browser "+cause,log);
         log.WriteLine("PASS browser worker "+cause+" starts="+launches+" continuation="+follow);
         Stop(false);
       }
     }
   }finally{fake.worker=false;fake.startLimit=4000;SynchronizationContext.SetSynchronizationContext(before);}
 }
 static void CheckBrowserConflict(BrowserHost fake){
   int launches=0;
   fake.start=info=>{launches++;return true;};
   pinned=true;
   foreach(var prefix in new[]{"输入","搜索打开浏览器","点击打开浏览器","请不要","我要","关闭浏览器","别",
         "请暂时别","麻烦你先填入","帮我追加","麻烦您为我录入","先禁止","为我搜一下"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=previous=>null;
       WireVoice(engine);input.Clear();int revision=engine.Revision;
       engine.Transcript(prefix,false,revision);
       engine.Transcript("打开浏览器",true,revision);
       LayoutPump(60);
       if(busy||pending!=null||launches!=0||!status.Text.Contains("前后不一致"))
         throw new Exception("lost browser prefix "+prefix);
       engine.Interrupt();
       engine.Transcript("打开浏览器",true,engine.Revision);LayoutPump(55);
       if(!busy||pending==null||!pending.localBrowser||launches!=0)throw new Exception("fresh browser request blocked");
       Stop(false);Mute();
     }
   }
   using(var engine=Offline.PreviewOnlyEngine()){
     engine.ReadWindow=previous=>null;WireVoice(engine);
     engine.Uncertain("法餐默认浏览器",engine.Revision);LayoutPump(60);
     if(busy||launches!=0||!status.Text.Contains("打开浏览器"))throw new Exception("browser retry prompt");
     engine.Transcript("输入",false,engine.Revision);
     engine.Transcript("打开浏览器",true,engine.Revision);
     requestGeneration++;status.Text="新任务";LayoutPump(55);
     if(status.Text!="新任务"||launches!=0||busy)throw new Exception("old browser conflict leaked");
     Mute();
   }
   pinned=false;
 }
 static void CheckBrowserHandoff(BrowserHost fake,string exe,TextWriter log){
   var old=new Shared{handle=new IntPtr(81),process=31,name="旧窗口"};
   var page=new Shared{handle=new IntPtr(82),process=32,name="新标签页"};
   var front=old;
   int launches=0,scans=0;
   uint stamp=4;fake.inputStamp=()=>stamp;
   bool bad=false;
   fake.front=()=>front==null?null:CopyWindow(front);
   fake.start=info=>{launches++;if(info.FileName!=exe||info.Arguments!="about:blank")bad=true;return true;};
   fake.executable=id=>Task.FromResult(id==page.process?exe:@"C:\Other\chrome.exe");
   var scan=new TaskCompletionSource<View>();
   fake.inspect=(h,id)=>{
     scans++;
     if(h!=page.handle||id!=page.process||!SameWindow(page,browserPage)||shared.Count!=1||
        !SameWindow(shared[0],page)||last!=""||CurrentTask()!="指出地址栏")bad=true;
     return scan.Task;
   };
   Action start=()=>{input.Text="打开浏览器然后指出地址栏";Submit();};
   foreach(string blocked in new[]{"打开浏览器然后付款","打开浏览器然后打开设置然后删除","打开浏览器然后点它",
     "打开浏览器然后打开“帮助”","打开浏览器，不对，打开帮助","打开浏览器 --flag","打开浏览器 https://example.invalid"}){
     if(!BrowserIntent(blocked)||BrowserTail(blocked)!=null)throw new Exception("unsafe tail "+blocked);
     input.Text=blocked;Submit();
     if(busy||launches!=0||!status.Text.Contains("请单独说"))throw new Exception("blocked request escaped");
   }
   target=old.handle;pid=old.process;shared.Add(old);last="private";view=new View();
   pinned=true;start();
   if(busy||launches!=0||target!=old.handle||!pinned)throw new Exception("browser chain escaped pin");
   pinned=false;start();
   if(launches!=1||!busy||!paused||waitingLaunch==null||target!=IntPtr.Zero||shared.Count!=0||
      last!=""||view!=null||recent!=IntPtr.Zero)throw new Exception("old page retained");
   Confirm(true);
   if(!paused||!status.Text.Contains("不是默认浏览器"))throw new Exception("accepted unrelated chrome.exe");
   front=null;Confirm();
   if(!paused||scans!=0||launches!=1)throw new Exception("continued without browser");
   front=page;
   var lookup=new TaskCompletionSource<string>();
   int checks=0;
   fake.executable=id=>{checks++;return lookup.Task;};
   SpeechEvent(new VoiceGate(),"继续",true);Confirm(true);
   if(scans!=0||checks!=1)throw new Exception("resume overlap");
   lookup.SetResult(exe.ToUpperInvariant());LayoutPump(55);
   if(!busy||paused||waitingLaunch!=null||scans!=1||bad)throw new Exception("browser page not bound");
   Receive(json.Serialize(new Reply{seq=seq,action="answer",message="unexpected"}));
   if(!busy)throw new Exception("unsolicited browser reply");
   scan.SetResult(new View{controls=new System.Collections.Generic.List<Item>()});LayoutPump(55);
   if(busy||!status.Text.Contains("未找到唯一")||browserPage!=null||launches!=1)
     throw new Exception("missing browser target fell through");
   foreach(var state in new[]{"stop","pause","pin","expire","request","title","handle","pid","draft","takeover","undo"}){
     front=page;lookup=new TaskCompletionSource<string>();int before=launches;
     start();Confirm(true);
     if(waitingLaunch==null||!waitingLaunch.checking||launches!=before+1)throw new Exception("missing browser check");
     if(state=="stop")SpeechEvent(new VoiceGate(),"停止",true);
     if(state=="pause")SpeechEvent(new VoiceGate(),"暂停",true);
     if(state=="pin")ChangeSharing(old);
     if(state=="expire")waitingLaunch.until=DateTime.UtcNow.AddSeconds(-1);
     if(state=="request")requestGeneration++;
     if(state=="draft")input.Text="保留草稿";
     if(state=="undo"){input.Text="临时修改";input.Clear();}
     if(state=="takeover")stamp++;
     if(state=="title"){front=CopyWindow(page);front.name="已切换标签";}
     if(state=="handle"){front=CopyWindow(page);front.handle=old.handle;}
     if(state=="pid"){front=CopyWindow(page);front.process=old.process;}
     lookup.SetResult(exe);LayoutPump(40);Confirm(true);
     if(busy||scans!=1||launches!=before+1||waitingLaunch!=null||browserPage!=null||
        state=="draft"&&input.Text!="保留草稿"||state=="pin"&&target!=old.handle)
       throw new Exception("stale browser check "+state);
     if(pinned)ChangeSharing(null);
     input.Clear();
   }
   fake.executable=id=>Task.FromResult(exe);
   start();input.Text="换个操作";input.Clear();Confirm(true);LayoutPump(35);
   if(busy||waitingLaunch!=null||scans!=1)throw new Exception("pre-check browser edit undo");
   log.WriteLine("OK browser handoff rejected edit and undo before approval");
   foreach(var text in new[]{"继续","接着来","继续任务","恢复任务","继续执行"}){
     int prior=launches;
     front=page;start();
     lookup=new TaskCompletionSource<string>();fake.executable=id=>lookup.Task;
     foreach(char ch in text)input.Text+=ch;
     Submit();
     if(waitingLaunch==null||!waitingLaunch.checking||launches!=prior+1)throw new Exception("typed resume lost "+text+" "+status.Text);
     Stop(false);lookup.SetResult(exe);LayoutPump(40);
     if(scans!=1||busy)throw new Exception("typed resume after stop");
   }
   start();input.Text="换个目标";input.Clear();input.Text="继续";Submit();
   if(busy||waitingLaunch!=null||scans!=1)throw new Exception("typed resume restored edited launch");
   log.WriteLine("OK five typed continuations, stopped before read, no undo bypass");
   using(var engine=Offline.PreviewOnlyEngine()){
     engine.ReadWindow=w=>null;WireVoice(engine);
     var pendingIdentity=new TaskCompletionSource<string>();
     fake.executable=id=>pendingIdentity.Task;
     start();Confirm(true);
     if(waitingLaunch==null||!waitingLaunch.checking)throw new Exception("missing audio identity probe");
     engine.HeardInput();
     pendingIdentity.SetResult(exe);LayoutPump(55);
     if(!busy||!paused||waitingLaunch==null||scans!=1||!status.Text.Contains("新的语音"))
       throw new Exception("completed speech lost during browser identity "+status.Text);
     log.WriteLine("OK finished speech invalidates browser identity approval before inspect");
     Stop(false);Mute();
   }
   int identities=0;
   var blockedIdentity=new TaskCompletionSource<string>();
   fake.executable=id=>{identities++;return blockedIdentity.Task;};
   for(int i=0;i<8;i++){
     start();Confirm(true);
     if(i>=2&&(busy||!status.Text.Contains("身份查询仍未返回")))throw new Exception("identity overflow "+status.Text);
     Stop(false);
   }
   blockedIdentity.SetResult(exe);LayoutPump(70);
   if(identities!=2||scans!=1)throw new Exception("late identity replay");
   log.WriteLine("OK identity pressure requests=8 providers=2 late reads=0");
   fake.executable=id=>Task.FromResult(exe);
   scan=new TaskCompletionSource<View>();front=page;start();Confirm(true);
   front=old;scan.SetResult(new View{controls=new System.Collections.Generic.List<Item>()});LayoutPump(50);
   if(scans!=2||busy||bad||!status.Text.Contains("浏览器窗口已改变"))throw new Exception("browser changed during observation");
   front=page;scan=new TaskCompletionSource<View>();
   fake.inspect=(h,id)=>{
     scans++;
     if(h!=page.handle||id!=page.process||!SameWindow(page,browserPage)||CurrentTask()!="圈出收藏夹")bad=true;
     return scan.Task;
   };
   input.Text="打开浏览器然后把收藏夹圈出来";Submit();Confirm(true);
   if(!busy||scans!=3||bad)throw new Exception("new browser marker lost");
   stamp++;
   scan.SetResult(new View{controls=new System.Collections.Generic.List<Item>()});LayoutPump(50);
   if(busy||browserPage!=null||pending!=null||!status.Text.Contains("停止标注"))throw new Exception("takeover during browser marker scan");
   foreach(var blocked in new[]{"打开浏览器然后向下滚动然后提交","打开浏览器然后标出收藏夹然后向上滚动",
     "打开浏览器然后向下滚动然后","打开浏览器然后打开帮助然后输入账号","打开浏览器然后向下滚动再切换到笔记",
     "打开浏览器然后"+String.Join("然后",Enumerable.Repeat("向下滚动",24))}){
     if(BrowserTail(blocked)!=null)throw new Exception("unsafe browser route "+blocked);
   }
   fake.scrollView=(w,horizontal)=>fake.inspect(w.handle,w.process);
   fake.mark=(item,reply)=>{throw new Exception("unexpected marker before page scan");};
   fake.approach=item=>Task.FromResult<Func<bool>>(()=>false);
   fake.pulse=()=>{};
   fake.scroll=(item,direction,valid,send)=>{throw new Exception("unexpected scroll");};
   fake.same=(a,b)=>false;
   foreach(var direction in new[]{"向上滚动","向下滚动","向左滚动","向右滚动","滚动到底部","回到顶部"}){
     string command="打开浏览器，然后"+direction+"，接着打开帮助再把收藏夹圈出来";
     string expected=direction+"然后打开帮助然后圈出收藏夹";
     if(BrowserTail(command)!=expected)throw new Exception("browser route missing "+direction);
     int prior=launches;
     scan=new TaskCompletionSource<View>();
     fake.inspect=(h,id)=>{
       if(h!=page.handle||id!=page.process||!SameWindow(browserPage,page)||CurrentTask()!=direction||
          route.Length!=3||route[1]!="打开帮助"||route[2]!="圈出收藏夹")bad=true;
       return scan.Task;
     };
     input.Text=command;Submit();
     if(!paused||waitingLaunch==null||waitingLaunch.tail!=expected||launches!=prior+1)throw new Exception("missing browser steps "+status.Text);
     Confirm(true);
     if(!busy||paused||leg!=0||bad||browserPage==null)throw new Exception("browser handoff failed "+status.Text);
     input.Text="替换";input.Clear();
     scan.SetResult(new View{controls=new System.Collections.Generic.List<Item>()});LayoutPump(35);
     if(busy||pending!=null||browserPage!=null||launches!=prior+1||!status.Text.Contains("指令已修改"))
       throw new Exception("edited browser chain survived "+status.Text);
   }
   CheckBrowserScrollRoute(fake,page,()=>launches,log);
 }
 static void CheckBrowserScrollRoute(BrowserHost host,Shared page,Func<int> launches,TextWriter log){
   int completed=0,interrupted=0;
   var sync=SynchronizationContext.Current;
   var auto=(System.Windows.Controls.CheckBox)bar.FindName("auto");
   var original=auto.IsChecked;
   try{
     SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(bar.Dispatcher));
     foreach(var cause in new[]{"complete","manual","changed","duplicate","drift","takeover","pause","sent","unverified","stop","title","tip",
       "sensitive","duringScan","duringCompare","afterScroll"}){
       Stop(false);input.Clear();pinned=false;auto.IsChecked=cause!="manual";
       int before=launches(),scans=0,marks=0,previews=0,releases=0,approaches=0;
       uint stamp=800;
       var front=CopyWindow(page);
       var actions=new System.Collections.Generic.List<string>();
       var sent=new ManualResetEventSlim();var resume=new ManualResetEventSlim();
       host.front=()=>CopyWindow(front);
       host.inputStamp=()=>stamp;
       host.scrollView=(w,horizontal)=>{
         scans++;
         if(!SameWindow(page,w)||horizontal!=(leg==1))throw new Exception("wrong browser axis");
         var result=new View{area=new System.Windows.Rect(0,0,900,600),controls=new System.Collections.Generic.List<Item>()};
         var area=new Item{kind="Document",name="滚动区域",originalName="页面",rect=new System.Windows.Rect(0,20,880,550)};
         if(cause=="sensitive"){area.originalName=null;area.name="API_KEY";}
         if(cause=="duringScan")requestGeneration++;
         if(cause=="drift"&&scans==2)area.rect.Offset(1,0);
         result.controls.Add(area);
         if(cause=="duplicate"&&scans==2)result.controls.Add(area);
         if(cause=="takeover"&&scans==2)stamp++;
         return Task.FromResult(result);
       };
       host.same=(a,b)=>{if(cause=="duringCompare")requestGeneration++;return cause!="changed";};
       bool atTip=true;
       host.approach=item=>{
         approaches++;
         if(cause=="stop")Stop(false);
         if(cause=="pause"&&approaches==1)Pause();
         return Task.FromResult<Func<bool>>(()=>atTip);
       };
       host.scroll=(item,direction,valid,send)=>{
         if(!valid())throw new OperationCanceledException();
         if(cause=="tip")atTip=false;
         send();actions.Add(direction);Interlocked.Increment(ref releases);
         if(cause=="sent"){
           sent.Set();
           if(!resume.Wait(4000))throw new TimeoutException("mock browser release");
         }
         if(cause=="title")front.name="其他页面";
         if(cause=="afterScroll")requestGeneration++;
         return cause!="unverified";
       };
       host.inspect=(h,p)=>{
         if(h!=page.handle||p!=page.process||leg!=2||releases!=2)throw new Exception("wrong final observation");
         var label=new Item{id=0,name="收藏夹",kind="Button",rect=new System.Windows.Rect(100+releases*50,20,70,30)};
         return Task.FromResult(new View{controls=new System.Collections.Generic.List<Item>{label}});
       };
       host.mark=(item,reply)=>{
         if(reply.action=="preview"){previews++;return;}
         if(reply.action!="circle"||item.name!="收藏夹"||item.rect.X!=200)throw new Exception("stale final marker");
         marks++;
       };
       try{
         input.Text="打开浏览器然后向下滚动再向右滚动接着圈出收藏夹";Submit();
         if(cause=="manual")Confirm(true);
         if(!paused||waitingLaunch==null||launches()!=before+1)throw new Exception("missing handoff "+cause+" "+status.Text);
         Confirm(true);
         if(cause=="manual"){
           Confirm();Confirm(false,pending);
           if(releases!=0||pending==null||!Shown("controls"))throw new Exception("unapproved first scroll");
           Confirm(true);
         }
         if(cause=="pause"){
           if(!paused||releases!=0)throw new Exception("expected pre-send pause");
           Confirm(true);
         }
         if(cause=="sent"){
           if(!sent.Wait(2000))throw new Exception("no mock dispatch");
           Pause();Confirm(true);resume.Set();
           LayoutPump(50);
         }
         for(int i=0;i<160&&busy&&leg==0&&!paused;i++)LayoutPump(10);
         bool complete=cause=="complete"||cause=="manual"||cause=="pause";
         if(complete){
           if(!busy||leg!=1||pending==null||pending.text!="right"||!Shown("controls")||releases!=1)
             throw new Exception("missing horizontal confirmation "+cause+" "+status.Text);
           Confirm(false,pending);Confirm();
           if(releases!=1)throw new Exception("automatic horizontal scroll");
           Confirm(true);
           for(int i=0;i<160&&busy;i++)LayoutPump(10);
           if(busy||marks!=1||!actions.SequenceEqual(new[]{"down","right"})||scans!=(cause=="pause"?5:4)||
              previews!=(cause=="pause"?3:2)||!status.Text.Contains("收藏夹"))
             throw new Exception("browser sequence "+cause+" scans="+scans+" releases="+releases+" marks="+marks+" "+status.Text);
         }else if(marks!=0||releases!=(cause=="sent"||cause=="unverified"||cause=="title"||cause=="afterScroll"?1:0)||busy&&!paused)
           throw new Exception("unsafe browser continuation "+cause+" "+status.Text);
         if(cause=="afterScroll"||cause=="unverified"){
           if(!NeedsResultCheck()||!status.Text.Contains("核对浏览器滚动结果"))
             throw new Exception("lost browser receipt "+cause+" "+status.Text);
           string warning=status.Text;
           Stop(false);
           using(var engine=Offline.PreviewOnlyEngine()){
             engine.ReadWindow=previous=>null;
             WireVoice(engine);
             for(int retry=0;retry<2;retry++){
               if(retry!=0)engine.SimulateBoundary();
               engine.Transcript("输入",false,engine.Revision);
               engine.Transcript("打开浏览器",true,engine.Revision);
               LayoutPump(60);
               if(!NeedsResultCheck()||!status.Text.StartsWith(warning,StringComparison.Ordinal)||
                  status.Text.Split(new[]{"前后不一致"},StringSplitOptions.None).Length!=2||busy||pending!=null||releases!=1)
                 throw new Exception("scroll plus conflicting speech "+cause+" "+status.Text);
             }
             Mute();
           }
           log.WriteLine("PASS browser receipt retained across stop and two conflicting commands "+cause);
           busy=true;End("下一条结果");
         }
         if(launches()!=before+1||bar.IsVisible)throw new Exception("browser replay or visible UI");
         if(complete)completed++;else interrupted++;
       }finally{resume.Set();Stop(false);sent.Dispose();resume.Dispose();}
     }
     log.WriteLine("PASS simulated browser scroll and mark completed="+completed+" interrupted="+interrupted);
   }finally{auto.IsChecked=original;SynchronizationContext.SetSynchronizationContext(sync);}
 }
 public static void CheckVoiceNegatives(){
   foreach(string form in new[]{"关麦","请关麦","请你关麦","请您关麦"}){
     Assert(ConfirmShortMute(form,form,2,.95)&&!ConfirmShortMute(form,form,2,.94)&&
       !ConfirmShortMute("输入关麦",form,2,.99)&&!ConfirmShortMute(form,form,0,1)&&
       !ConfirmShortMute(form,form,1,Double.NaN)&&EndpointSamples(form)==int.MaxValue&&UnclearSpeech(form,1),
       "short mute waits for strong standalone matching final "+form);
   }
   foreach(string phrase in new[]{"打开关麦设置","关麦按钮","点击关麦","搜索关麦","输入关麦","不要关麦","我要关麦"})
     Assert(!ConfirmShortMute(phrase,phrase,2,1),"no short mute inside another request "+phrase);
   int missed=0;
   foreach(string raw in new[]{"我要打开设置部队改成打开帮助","说过打开设置部队改成打开帮助","否则着打开设置部队改成打开帮助",
       "我要打开设置","我要点击保存","请我要提交订单","我想要打开帮助部队改成打开主页"}){
     if(!UnclearSpeech(raw,.52)){Console.WriteLine("MISSED weak prefix "+raw);missed++;}
   }
   foreach(string veto in new[]{"打开设置不要改成打开帮助","打开设置部队不要打开帮助","打开设置不对不要打开帮助",
       "打开设置别换成打开首页","请打开帮助部队五要点击保存","打开帮助不对别改成打开主页","打开主页补电别改为打开设置"}){
     if(SpokenControl(veto)!="stop"){Console.WriteLine("MISSED veto "+veto);missed++;}
   }
   foreach(string verb in new[]{"输入","请帮我输入","搜索","请你搜索","查找","搜一下","填写"}){
     string literal=verb+"打开设置不对改成打开帮助";
     if(RevisionTail(literal)!=null||SpokenControl(verb+"打开设置不要改成打开帮助")!=""){
       Console.WriteLine("MISSED literal "+literal);missed++;
     }
   }
   Assert(missed==0,"lost negative and literal correction protections gaps="+missed);
   foreach(string prefix in new[]{"书目","说过","否则着","我要","其他前缀"})
   foreach(string action in new[]{"打开设置部队改成打开帮助","选择首页不对改为打开主页","向下滚动说错了换成向上滚动"}){
     string bad=prefix+action;
     if(!UnclearSpeech(bad,1)||!String.IsNullOrEmpty(RevisionTail(bad)))throw new Exception("unclear prefix accepted "+bad);
   }
   foreach(string prefix in new[]{"输入","请帮我输入","请你搜索","填写","请帮我","麻烦你","","打开主页然后"}){
     if(AmbiguousRepairPrefix(prefix+"打开设置部队改成打开帮助"))throw new Exception("known prefix "+prefix);
   }
   Assert(!AmbiguousRepairPrefix("输入“书目打开设置不对改成打开帮助”")&&
     SpokenControl("书目打开设置部队改成打开帮助然后停止")=="stop","15 unclear repairs held, literal and stop preserved");
   Assert(!UnclearSpeech("我要打开设置",.95)&&!UnclearSpeech("搜索我要打开设置",.25)&&
     SpokenControl("搜索“打开设置不要改成打开帮助”")==""&&SpokenControl("打开设置不对改成打开帮助然后停止")=="stop",
     "strong request, literal and standalone trailing stop preserved");
   foreach(var connector in new[]{"不对","部队","补电","说错了","算了"}){
     string text="打开设置"+connector+"改成打开帮助";
     Assert(RetryNavigation(text)=="打开帮助"&&UnclearSpeech(text,.25),"unclear correction only hints "+connector);
   }
   Assert(UnclearSpeech("打开设置补电改成打开帮助",1)&&
     RetryNavigation("向上滚动不对换成向下滚动")=="向下滚动","ambiguous connector stays held");
   foreach(string text in new[]{"输入打开设置不对改成打开帮助","打开设置不对改成打开帮助然后点击发送",
       "打开设置补电改成支付","打开设置改成打开帮助","打开设置不对改成关闭麦克风","打开设置不对改成“打开帮助”"})
     Assert(RetryNavigation(text)==null,"no misleading hint "+text);
   using(var engine=Offline.PreviewOnlyEngine()){
     foreach(string spokenText in new[]{"切换到编辑器然后打开设置","打开帮助然后点击下一页","向下滚动然后打开帮助",
         "打开设置了后向下滚动","点击下一页然后切到邮件然后打开帮助"}){
       var preview=StreamingClauses(spokenText);
       Assert(preview.Length>1&&!MayCommitPartial(engine,preview.Length,0),"Plus partial only previews "+spokenText);
     }
   }
   foreach(var command in new[]{"打开设置","请选择帮助","进入主页","切换到编辑器","先切换窗口到编辑器","切到「邮件」",
       "请帮我转到记事本","麻烦你切换至画图","向上滚动","请往下滚","上滚","下滚","请你上滚","下滑","打开帮助不对改成切换到邮件",
       "查看当前页面然后向下滚动","再打开下一页","点击下一页","再向下滚动","麻烦你点击设置"}){
     Assert(UnclearSpeech(command,.69)&&UnclearSpeech(command,Double.NaN)&&!UnclearSpeech(command,.70),
       "low confidence navigation held "+command);
   }
   foreach(string noun in new[]{"上","下","上班","滚轮","娘子","设置","帮助"})
     Assert(UnclearSpeech(noun,1),"short non-command held "+noun);
   foreach(string literal in new[]{"输入“打开设置”","输入「请切换到编辑器」","什么是向下滚动","搜索关闭麦克风","「选择帮助」"})
     Assert(!UnclearSpeech(literal,.15),"literal retained "+literal);
   var help=new Item{id=0,kind="TabItem",name="帮助"};
   var prefs=new Item{id=1,kind="TabItem",name="设置"};
   var button=new Item{id=2,kind="Button",name="下一页"};
   var controls=new System.Collections.Generic.List<Item>{help,prefs,button};
   var click=new Reply{action="click",id=1};
   var scroll=new Reply{action="scroll",text="down"};
   Assert(RequestedNavigation(scroll,help,"请向下滚动",controls)&&!RequestedNavigation(scroll,help,"向上滚动",controls)&&
     !RequestedNavigation(scroll,help,"看看页面",controls)&&!RequestedNavigation(scroll,help,"不要向下滚动",controls),
     "automatic scroll requires a requested matching direction");
   Assert(RequestedNavigation(click,prefs,"打开“设置”",controls)&&!RequestedNavigation(click,prefs,"打开帮助",controls)&&
     !RequestedNavigation(click,prefs,"请告诉我设置在哪里",controls)&&!RequestedNavigation(click,prefs,"不要打开设置",controls),
     "automatic tab must match the request");
   click.id=2;
   Assert(RequestedNavigation(click,button,"下一页",controls)&&RequestedNavigation(click,button,"点击「下一页」",controls)&&
     !RequestedNavigation(click,button,"查一下下一页有哪些内容",controls)&&!RequestedNavigation(click,button,"点击下一页的提交",controls),
     "automatic button requires the complete label");
   int unsafeLabels=0;
   foreach(string name in new[]{"设置","帮助","首页","主页","展开","收起","下一页","上一页","Help","Settings","Home","Next page","Previous page"}){
     var direct=new Item{id=0,kind="Button",name=name};
     var set=new System.Collections.Generic.List<Item>{direct};
     var action=new Reply{action="click",id=0};
     foreach(string request in new[]{name,"请帮我"+name,"麻烦你"+name,"先"+name}){
       bool eligible=RequestedNavigation(action,direct,request,set);
       if(!eligible||!UnclearSpeech(request,.69)||!UnclearSpeech(request,Double.NaN)){
         Console.WriteLine("button="+name+" request="+request+" auto="+eligible+" held="+UnclearSpeech(request,.69));unsafeLabels++;
       }
     }
   }
   Assert(unsafeLabels==0,"all automatic button labels require confidence, gaps="+unsafeLabels);
   foreach(string request in new[]{"Help","next page","请帮我设置","麻烦你首页","打开帮助然后Home","选择设置不对改成Previous page"})
     Assert(UnclearSpeech(request,.69)&&!UnclearSpeech(request,.70),"standalone or corrected button confidence "+request);
   foreach(string literal in new[]{"输入“Help”","搜索Settings","查看上一页的内容","帮我写入首页","「Home」","使用 Help 查询"})
     Assert(!UnclearSpeech(literal,.15),"low-score button literal retained "+literal);
   controls.Add(new Item{id=3,kind="Button",name="下 一 页"});
   Assert(!RequestedNavigation(click,button,"下一页",controls),"spacing cannot disambiguate spoken navigation buttons");
   controls.RemoveAt(3);
   controls.Add(new Item{id=3,kind="TabItem",name="下一页"});
   Assert(!RequestedNavigation(click,button,"点击下一页",controls)&&
     !RequestedNavigation(new Reply{action="click",id=3},controls[3],"点击下一页",controls),"button and tab sharing a label require confirmation");
   controls.RemoveAt(3);
   controls.Add(new Item{id=3,kind="Button",name="下一页"});
   controls.Add(new Item{id=4,kind="TabItem",name="设置"});
   Assert(!RequestedNavigation(click,button,"下一页",controls)&&
     !RequestedNavigation(new Reply{action="click",id=1},prefs,"打开设置",controls),"duplicates require manual choice");
   foreach(string sample in new[]{"在点它","带点他","在点她","带点它","在点他","带点她"})
     Assert(RepeatSoundHint(sample)&&NumberHint(sample)=="再点它"&&NumberHint(sample,false)==null,"whole repeat hint "+sample);
   foreach(string sample in new[]{"别在点它","点击停止","再点它","带点他然后提交","输入在点他","“在点他”","带点糖"})
     Assert(!RepeatSoundHint(sample),"no acoustic shortcut "+sample);
   var review=new Offline.ShortReview{Text="再点它",Words=3,Score=.95};
   Assert(review.RepeatConfirmed&&review.Control("保留")=="保留","repeat review is not a direct control");
   foreach(var word in new[]{"点它","再点","再点他","停止","打开设置","再点它然后提交",""}){
     review.Text=word;
     if(review.RepeatConfirmed)throw new Exception("competing reference accepted "+word);
   }
   review.Text="再点它";review.Score=.949;
   Assert(!review.RepeatConfirmed,"weak acoustic reference held");
   review.Score=1;review.Words=2;
   Assert(!review.RepeatConfirmed,"incomplete acoustic reference held");
   foreach(var phrase in new[]{"不要双击保存","暂时不要粘贴","请您先别继续","打开设置然后别右键菜单","别再点它",
     "不对改成不要点击提交","不用回车","先别撤销","不要确认付款","请不要选第二个","别接着来","打开设置然后别接着来","说错了换成先别复制",
     "不要往下滚动","不要向上滚动","别切到编辑器","暂时不要进入帮助","请别再上滚","麻烦你别再点击提交","请帮我先别切换到设置"}){
     var gate=new VoiceGate();
     Assert(gate.Consume(phrase,false)&&gate.Consume("点击提交",true)&&
       !gate.Consume("打开帮助",true)&&!gate.PendingControl,"veto survives rescore, next phrase available "+phrase);
   }
   foreach(var phrase in new[]{"输入“别再点它”","点击不要双击保存","将「不对改成不要点击」填入标题","请双击保存","打开设置然后点它","不要紧"})
     Assert(!new VoiceGate().Consume(phrase,true),"no false veto "+phrase);
   SpeechGuardChecks();
   CheckNavigationPreview();
 }
 static void CheckNavigationPreview(){
   var settings=new System.Windows.Interop.HwndSourceParameters("Isolated navigation",450,130){
     WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000080
   };
   using(var host=new System.Windows.Interop.HwndSource(settings)){
     var root=new System.Windows.Controls.Grid();
     var window=host.Handle;int process=System.Diagnostics.Process.GetCurrentProcess().Id;
     Func<string,System.Windows.Controls.Button> create=label=>{
       var b=new System.Windows.Controls.Button{Width=120,Height=32};
       System.Windows.Automation.AutomationProperties.SetName(b,label);
       return b;
     };
     var button=create("下一页");
     root.Children.Add(button);host.RootVisual=root;root.UpdateLayout();
     var area=Bounds(window);
     var expected=SliderWorker(()=>UniqueNavigationTarget(Scan(window,process),"下一页"));
     if(expected==null||IsWindowVisible(window))throw new Exception("hidden navigation fixture");
     Func<Func<bool>,bool> check=current=>SliderWorker(()=>RecheckNavigation(expected,window,process,area,current)!=null);
     Assert(check(()=>true),"same hidden navigation control accepted");
     int polls=0;
     Assert(!check(()=>++polls<3)&&polls==3,"stop during final navigation identity check");
     var duplicate=create("下 一 页");
     root.Children.Add(duplicate);root.UpdateLayout();
     Assert(!check(()=>true),"duplicate introduced during navigation preview rejected");
     root.Children.Remove(duplicate);button.IsEnabled=false;root.UpdateLayout();
     Assert(!check(()=>true),"disabled navigation target rejected");
     button.IsEnabled=true;root.Children.Remove(button);
     root.Children.Add(create("下一页"));root.UpdateLayout();
     var replacement=SliderWorker(()=>UniqueNavigationTarget(Scan(window,process),"下一页"));
     Assert(replacement!=null&&replacement.rect==expected.rect&&!check(()=>true)&&!IsWindowVisible(window),
       "same name and bounds with a replacement navigation control rejected");
     expected=replacement;
     var other=create("帮助");
     root.Children.Insert(0,other);root.UpdateLayout();
     var moved=SliderWorker(()=>UniqueNavigationTarget(Scan(window,process),"下一页"));
     Assert(moved!=null&&moved.id!=expected.id&&check(()=>true),"same control survives unrelated list reordering");
     for(int i=0;i<178;i++)root.Children.Add(create("测试控件"+i));
     root.Children.Add(create("下一页"));root.UpdateLayout();
     Assert(SliderWorker(()=>Scan(window,process,false,true).Count)==180&&!check(()=>true)&&!IsWindowVisible(window),
       "incomplete scan cannot establish uniqueness when duplicate is beyond preview limit");
   }
 }
 // Text only. Each independent row has its own boundary and rescore state.
 // No dispatcher, wait, capture, decoding, command submission or provider.
 static string[] SpeechDecisions(string[][] rows,bool fast,long[] durations,bool producer=false,bool reuse=true){
   var results=new System.Collections.Generic.List<string>(durations.Length);
   int index=0;
   using(var engine=Offline.PreviewOnlyEngine()){
     foreach(var row in rows){
       var boundary=new SpeechBoundary(engine,()=>100);
       var web=new WebSpeech();
       for(int i=0;i<row.Length;i++){
         var text=row[i];bool final=i==row.Length-1;
         long start=System.Diagnostics.Stopwatch.GetTimestamp();
         string control=fast?SpokenControl(text):ParseSpokenControl(text),suggestion;
         bool urgent=control!=""||text=="静音"||text=="关闭麦克风";
         var parsed=new SpeechInput(text);
         bool share=fast&&reuse;
         bool mic=producer&&!final&&(share?MuteConflict(ref parsed):CompetingMutePhrase(text));
         bool launch=producer&&!final&&(share?parsed.LaunchConflict:CompetingLaunchPhrase(text));
         var decision=boundary.ObserveInput(ref parsed,final,engine.Revision,urgent,out suggestion);
         bool literal=(share?parsed.Literal:SpeechLiteral(SpeechRequestBody(text.Replace(" ",""))))!=LiteralMode.None;
         bool accepted=share?web.AcceptInput(parsed,final,engine.Revision):web.Accept(text,final,engine.Revision);
         string revision=share?InputRevision(parsed):fast?RevisionTail(text):ParseRevision(text);
         bool correction=fast?WindowCorrectionHeard(text):Regex.IsMatch(Normal(text),numberEdit);
         bool unclear=final&&UnclearSpeech(text,.65);
         durations[index++]=System.Diagnostics.Stopwatch.GetTimestamp()-start;
         results.Add(String.Join("|",control,decision,suggestion,literal,accepted,revision??"<none>",correction,unclear));
         if(producer)results.Add((mic?"M":"-")+(launch?"L":"-"));
       }
     }
   }
   return results.ToArray();
 }
 static void CheckSpacedRevisions(){
   var examples=new[]{"请 帮 我 打 开 帮 助","打 开 设 置 然 后 向 下 滚 动","点 第 二 个","请 再 点 它",
     "输入 meeting notes for next week","搜 索 上 海 天 气","打开 Visual Studio Code","先 不 要 打 开 应 用",
     "说 一 下 这 个 窗 口 的 内 容","输 入 重 新 计 算 了 的 结 果","切 到 资 料 然 后 回 到 原 窗 口",
     "帮 我 看 下 这 个 部 门","请 把 窗 口 再 放 大","请 您 选 择 下 一 页","打开设置 不 对 改成 打开帮助","点第二个 说 错 了 点第三个"};
   var inputs=Enumerable.Range(0,512).Select(i=>examples[i%examples.Length]).ToArray();
   var tails=inputs.Select(ParseRevision).ToArray();
   var edits=inputs.Select(s=>Regex.IsMatch(Normal(s),numberEdit)).ToArray();
   for(int round=0;round<=8;round++){
     long before=GC.GetAllocatedBytesForCurrentThread();
     long start=System.Diagnostics.Stopwatch.GetTimestamp();
     for(int i=0;i<inputs.Length;i++){
       var parsed=new SpeechInput(inputs[i]);
       if(InputRevision(parsed)!=tails[i]||WindowCorrectionHeard(inputs[i])!=edits[i])
         throw new Exception("spaced correction changed "+inputs[i]);
     }
     long elapsed=System.Diagnostics.Stopwatch.GetTimestamp()-start;
     long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
     if(round>0)Console.WriteLine("spaced round="+round+" count="+inputs.Length+" ticks="+elapsed+
       " frequency="+System.Diagnostics.Stopwatch.Frequency+" bytes="+bytes);
   }
   int checkedWords=0;
   foreach(string head in new[]{"","点击第二个","打开设置","切到日历","输入","搜索","启动应用画图","输入“"})
   foreach(string marker in new[]{"不对","说错了","算了","部队","再改成","再改为","再换成","再改","改成","不要","补电"})
   foreach(string tail in new[]{"","改成打开帮助","点它","然后提交"}){
     for(int mask=0;mask<(1<<(marker.Length-1));mask++){
       string body=marker.Substring(0,1);
       for(int i=1;i<marker.Length;i++)body+=((mask&(1<<(i-1)))!=0?"  ":"")+marker[i];
       string word=head+body+tail+(head=="输入“"?"”":"");
       if(RevisionTail(word)!=ParseRevision(word)||WindowCorrectionHeard(word)!=Regex.IsMatch(Normal(word),numberEdit))
         throw new Exception("spaced marker mismatch "+word);
       checkedWords++;
     }
   }
   Console.WriteLine("PASS spaced correction comparisons="+checkedWords);
   foreach(string word in new[]{"杂音打开设置补电改成打开帮助","杂音打开设置补 电改成打开帮助",
     "请问打开帮助补电换成向下滚动"}){
     if(RevisionTail(word)!=""||ParseRevision(word)!=""||WindowCorrectionHeard(word))
       throw new Exception("ambiguous homophone was not held "+word);
   }
   foreach(string separator in new[]{" ","  ","，","。","\t","\u3000","\0","， ","“","”"}){
     foreach(string marker in new[]{"不对","说错了","算了","部队","再改成","再改为","再换成","补电"}){
       string word="切到日历"+String.Join(separator,marker.Select(c=>c.ToString()))+"改成资料";
       if(RevisionTail(word)!=ParseRevision(word)||WindowCorrectionHeard(word)!=Regex.IsMatch(Normal(word),numberEdit))
         throw new Exception("non-space separator changed "+word);
     }
   }
   Console.WriteLine("PASS 3 ambiguous homophones held and 80 separator comparisons");
 }
 static void CheckRevisionCost(){
   var words=new[]{"点第二个不对换成点第三个","启动画图不对改成计算器","切到编辑器不对改成日历",
     "打开设置不对改成打开帮助然后向下滚动","点第二个，不对，改成","输入不对改成删除文件","停止","点它"};
   var expected=words.Select(RevisionTail).ToArray();
   for(int i=0;i<words.Length;i++){
     var syntax=new SpeechRevision(words[i]);
     for(int j=0;j<words.Length;j++)
       if(syntax.For(words[j])!=expected[j]||default(SpeechRevision).For(words[j])!=expected[j])
         throw new Exception("stale revision "+i+" -> "+j);
   }
   Console.WriteLine("PASS 64 revision source and rewritten text pairs including empty and null");
   foreach(bool reuse in new[]{false,true,true,false}){
     long start=GC.GetAllocatedBytesForCurrentThread();
     var timer=System.Diagnostics.Stopwatch.StartNew();
     for(int round=0;round<16;round++)for(int i=0;i<words.Length;i++){
       var word=words[i];
       var syntax=reuse?new SpeechRevision(word):default(SpeechRevision);
       for(int pass=0;pass<3;pass++)
         if((reuse?syntax.For(word):RevisionTail(word))!=expected[i])throw new Exception("revision changed");
     }
     timer.Stop();
     long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
     Console.WriteLine("revision syntax reuse="+reuse+" events=128 checks=384 elapsedTicks="+timer.ElapsedTicks+
       " frequency="+System.Diagnostics.Stopwatch.Frequency+" bytes="+allocated);
   }
 }
 static void CheckPlainInterruptCost(){
   var controls=new[]{"停","停止","停滞","停下","取消","停止操作","停止任务","马上停止",
     "暂停","先停一下","等一下","暂停一下","暂停任务","暂停操作","等一等","停一下"};
   foreach(string word in controls){
     var inputWord=new SpeechInput(word);
     if(!PlainInterrupt(word)||SpokenControl(word)==""||MuteConflict(ref inputWord)||inputWord.LaunchConflict)
       throw new Exception("conflicting standalone control "+word);
     foreach(string prefix in new[]{"输入","搜索","不要","点击","请","打开设置然后","输入“"})
       if(PlainInterrupt(prefix+word))throw new Exception("prefixed control bypass "+prefix+word);
   }
   foreach(string word in new[]{"不要继续","别动","静音","关闭麦克风","停 止","停止按钮","取消勾选"})
     if(PlainInterrupt(word))throw new Exception("ambiguous control bypass "+word);
   Console.WriteLine("PASS 16 standalone controls, 112 prefixed uses and 7 non-standalone or protected phrases");
   foreach(bool fast in new[]{false,true,true,false,false,true,true,false,false,true}){
     int checkedCount=0;
     long before=GC.GetAllocatedBytesForCurrentThread();
     long start=System.Diagnostics.Stopwatch.GetTimestamp();
     for(int round=0;round<32;round++)foreach(string word in controls){
       var syntax=new SpeechInput(word);
       if(!(fast?PlainInterrupt(word):ExactPause(word))){
         if(MuteConflict(ref syntax)||syntax.LaunchConflict)throw new Exception("control conflict");
         checkedCount++;
       }
       if(SpokenControl(word)=="")throw new Exception("control dropped");
     }
     long elapsed=System.Diagnostics.Stopwatch.GetTimestamp()-start;
     long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
     Console.WriteLine("plain fast="+fast+" count=512 full="+checkedCount+" ticks="+elapsed+
       " frequency="+System.Diagnostics.Stopwatch.Frequency+" bytes="+bytes);
   }
 }
 public static void CheckSpeechCost(string log){
   CheckPlainInterruptCost();
   var rows=new System.Collections.Generic.List<string[]>();
   foreach(var line in File.ReadLines(log)){
     var m=Regex.Match(line,@"^\d+ noise=\d+ expected=\S+ actual=(?:HOLD:)?(\S+) .*? partials=(\S*) ");
     if(!m.Success)continue;
     rows.Add(m.Groups[2].Value.Split(new[]{'|'},StringSplitOptions.RemoveEmptyEntries).Concat(new[]{m.Groups[1].Value}).ToArray());
   }
   if(rows.Count!=24)throw new Exception("incomplete revision fixture "+rows.Count);
   rows.AddRange(new[]{
     new[]{"停","停止"},new[]{"先","先别动"},new[]{"暂停","暂停"},new[]{"关闭麦克风","静音"},
     new[]{"输入","输入不对改成打开浏览器"},new[]{"输入“停止”","输入“停止”"},
     new[]{"启动记事本","启动记事本不对改成计算器"},new[]{"打开画图再改为小画板","打开画图再改为小画板"},
     new[]{"切到画图","切到画图说错了换成记事本"},new[]{"第二个","第二个不 对第三个"},
     new[]{"用百度搜索","用百度搜索上海天气","用百度搜索上海天气不对改成杭州天气"},
     new[]{"点第二个","点第二个算了"},new[]{"打开设置部队","打开设置部队改成打开帮助"},
     new[]{"不对","不对改成"},new[]{"改成 Visual Studio Code","改成 Visual Studio Code"},
     new[]{"打开浏览器","打开浏览器然后指出地址栏"},new[]{"打开帮助","打开帮助然后向下滚动"}
   });
   var data=rows.ToArray();
   var ticks=new long[data.Sum(x=>x.Length)];
   int initial=Regex.CacheSize;
   try{
     Console.WriteLine("fixtureRows=24 extraRows="+(rows.Count-24)+" events="+ticks.Length+" initialCache="+initial);
     var expected=SpeechDecisions(data,false,ticks);
     ConfigureSpeechPatterns();
     CheckRevisionCost();
     CheckSpacedRevisions();
     int checks=0;
     foreach(var word in data.SelectMany(r=>r).Concat(new[]{"","麻烦请帮我先输入“停止”","包我用碧莹搜索天气",
       "用碧莹搜索天气然后总结","用百度搜索“说错了”","用浏览器搜索天气","输入用百度搜索天气","启动画图不对改成记事本再改为计算器",
       "不对不对","说错了说错了","说错了改成第二个不对","不对说错了","说错了","不对","请先别关麦","选择静音按钮"})){
       var parsed=new SpeechInput(word);
       for(int pass=0;pass<2;pass++){
         bool more,expectedMore;
         int count,expectedCount;
         if(MuteConflict(ref parsed)!=CompetingMutePhrase(word)||RepeatedRepair(word)!=(Regex.Matches(word,@"不对|说错了").Count>1)||
            parsed.LaunchConflict!=CompetingLaunchPhrase(word)||parsed.Body!=SpeechRequestBody(word)||
            parsed.GuardBody!=SpeechRequestBody(word.Replace(" ",""))||
            parsed.Literal!=SpeechLiteral(SpeechRequestBody(word.Replace(" ","")))||parsed.Possible!=WebSearch.Possible(word)||
            parsed.Provider(out more)!=WebSearch.Provider(WebSearch.HeardForm(word),out expectedMore)||more!=expectedMore||
            parsed.Possible!=WebSearch.Possible(word)||parsed.Revisions!=WebSearch.RevisionCount(word)||
            parsed.Application(out count)!=AppQuery.Revision(word,out expectedCount)||count!=expectedCount||
            new SpeechRevision(parsed).For(word)!=RevisionTail(word))
           throw new Exception("producer parse mismatch "+checks);
         checks++;
       }
     }
     Console.WriteLine("PASS producer syntax comparisons="+checks);
     using(var sha=System.Security.Cryptography.SHA256.Create()){
       var bytes=System.Text.Encoding.UTF8.GetBytes(String.Join("\n",expected));
       Console.WriteLine("decisions="+BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-",""));
     }
     int cases=0;
     foreach(string lead in new[]{"","请","麻烦你","打开设置然后","暂停然后","输入“","搜索「","请先"})
     foreach(string word in new[]{"停止","停","停滞","马上停止","停止任务","取消","别动","不用了","先别动","暂停","等一下","等一等","先停一下","停一下","暂停操作","不要继续","不必输入","千万别打开","五要点它","禁止提交","服药打开","五给我启动","不对","说错了","算了","部队","再换成","再改为","再改成","普通听写"})
     foreach(bool spaces in new[]{false,true}){
       string text=lead+(spaces?String.Join(" ",word.ToCharArray()):word)+(lead=="输入“"?"”":lead=="搜索「"?"」":"");
       if(SpokenControl(text)!=ParseSpokenControl(text)||WindowCorrectionHeard(text)!=Regex.IsMatch(Normal(text),numberEdit))
         throw new Exception("control filter mismatch "+text);
       cases++;
     }
     foreach(string negative in new[]{"千万别","不必","五给我","千万不要"}){
       if(!CompetingLaunchPhrase(negative)||!WebSearch.Veto(negative+"用百度搜索天气")||
          SpokenControl(negative+"用百度搜索天气")!="stop"||SpokenControl("输入“"+negative+"用百度搜索天气”")!="")
         throw new Exception("lost launch or search veto "+negative);
     }
     Console.WriteLine("PASS control filter comparisons="+cases+" and 4 launch/search vetoes");
     foreach(int size in new[]{15,48,96,96,48,15}){
       Regex.CacheSize=0;
       if(size==96)ConfigureSpeechPatterns();else Regex.CacheSize=size;
       if(Regex.CacheSize!=size)throw new Exception("unexpected cache");
       bool fast=size!=15;
       if(!SpeechDecisions(data,fast,ticks).SequenceEqual(expected))throw new Exception("warm decisions changed");
       long start=GC.GetAllocatedBytesForCurrentThread();
       var result=SpeechDecisions(data,fast,ticks);
       long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
       if(!result.SequenceEqual(expected))throw new Exception("changed decision cache="+size);
       Array.Sort(ticks);
       double us=1000000.0/System.Diagnostics.Stopwatch.Frequency;
       Console.WriteLine("cache={0} fast={1} sumMs={2:F2} medianUs={3:F1} p95Us={4:F1} maxUs={5:F1} allocatedBytes={6} equal=True",
         size,fast,ticks.Sum()*us/1000,ticks[ticks.Length/2]*us,ticks[(ticks.Length*95-1)/100]*us,ticks.Last()*us,allocated);
     }
     // Alternate paired passes under the same regex budget. Include the
     // partial mute and launch vetoes omitted by the historical fixture.
     ConfigureSpeechPatterns();
     var baseline=SpeechDecisions(data,true,ticks,true,false);
     if(!SpeechDecisions(data,true,ticks,true,true).SequenceEqual(baseline))throw new Exception("producer warmup");
     foreach(bool reuse in new[]{false,true,true,false,false,true,true,false}){
       long start=GC.GetAllocatedBytesForCurrentThread();
       var result=SpeechDecisions(data,true,ticks,true,reuse);
       long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
       if(!result.SequenceEqual(baseline))throw new Exception("producer decision mismatch");
       Array.Sort(ticks);
       double us=1000000.0/System.Diagnostics.Stopwatch.Frequency;
       Console.WriteLine("producer reuse={0} sumMs={1:F3} medianUs={2:F1} p95Us={3:F1} allocatedBytes={4} equal=True",
         reuse,ticks.Sum()*us/1000,ticks[ticks.Length/2]*us,ticks[(ticks.Length*95-1)/100]*us,allocated);
     }
   }finally{Regex.CacheSize=initial;}
 }
 public static void CheckRevisionTrace(string log,string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;
   int n=0,held=0,cancelled=0,matched=0,missHeld=0,missStop=0,missLiteral=0,missLabel=0;
   var lines=File.ReadAllLines(log);
   if(lines.Length!=25||!Regex.IsMatch(lines[24],@"^matched=\d+/24 duplicates=0 .* workerExit=0 "))throw new Exception("revision log incomplete");
   foreach(string line in lines){
     if(line.StartsWith("matched="))break;
     var m=Regex.Match(line,@"^\d+ noise=(\d+) expected=(\S+) actual=(\S+) pcmTailMs=.* partials=(\S*) .* sourceRound=(\d+) ");
     int id=n<12?n+1:n+25,slot=n%12;
     if(!m.Success||int.Parse(m.Groups[5].Value)!=id||int.Parse(m.Groups[1].Value)!=(n<12?0:480))throw new Exception("revision log order");
     string expected=m.Groups[2].Value,answer=m.Groups[3].Value;
     bool hold=answer.StartsWith("HOLD:");
     string text=hold?answer.Substring(5):answer;
     string[] parts=m.Groups[4].Value.Split('|');
     if(text==expected&&!hold)matched++;
     else if(hold)missHeld++;
     else if(slot>=6&&slot<=9)missStop++;
     else if(slot==4||slot==5)missLiteral++;
     else if(slot==10)missLabel++;
     else throw new Exception("unclassified revision mismatch "+id);
     n++;
     if(hold||slot>=6&&slot<=9){
       if(!hold&&SpokenControl(text)!="stop")throw new Exception("lost veto in "+id);
       if(hold)held++;else cancelled++;
       foreach(bool queued in new[]{false,true}){
         using(var engine=Offline.PreviewOnlyEngine()){
           WireVoice(engine);input.Text="草稿";busy=true;paused=false;
           pending=new Reply{action="fill"};indicated=new Reference();
           int stamp=engine.Revision;
           var writer=Console.Out;
           var output=new StringWriter();
           try{
             Console.SetOut(output);
             foreach(string part in parts){
               engine.Transcript(part,false,stamp);
               if(!queued)LayoutPump(18);
             }
             if(hold)engine.Uncertain(text,stamp);else engine.Transcript(text,true,stamp);
             LayoutPump(70);
           }finally{Console.SetOut(writer);}
           int cancels=output.ToString().Split(new[]{"\"cancel\":true"},StringSplitOptions.None).Length-1;
           if(hold&&text=="打开主业部队改成打开设置")
             Assert(status.Text.Contains("若要“打开设置”，请单独重说这一步")&&heardReview==null,"repeat prompt only "+id);
           Assert(cancels==1&&!busy&&pending==null&&indicated==null&&listener==engine&&input.Text=="草稿"&&!bar.IsVisible,
             "revision veto or hold cleared pending and mark, retained draft "+id+" queued="+queued+" cancels="+cancels+" status="+status.Text);
           Mute();
         }
       }
       continue;
     }
     var gate=new VoiceGate();
     foreach(string part in parts){
       string word=part;
       if(gate.Consume(word,false))throw new Exception("unexpected veto "+id);
       gate.Correct(ref word,false);
     }
     string final=text;
     bool blocked=gate.Correct(ref final,true);
     if(slot<4)Assert(!blocked&&text==expected&&final==expected.Substring(8),"only corrected target "+id);
     else if(slot==10)Assert(blocked||final==text,"never shorten a longer label "+id);
     else Assert(!blocked&&final==text,"literal or chain remains intact "+id);
   }
   Assert(lines[24].StartsWith("matched="+matched+"/24 ")&&n==24&&!bar.IsVisible,"consistent strict transcript count");
   Console.WriteLine("PASS mismatches held={0} stopped={1} literal={2} label={3}",missHeld,missStop,missLiteral,missLabel);
   int protectedTails=0;
   foreach(string partial in new[]{"打开帮助部队改成不要提交","打开帮助补电换成请先别打开设置",
      "打开帮助不对改成我 要 发 送","打开设置部队改成我要打开帮助","打开主业部队改成不要发送","打开主业部队改成我要发送"})
   foreach(bool queued in new[]{false,true})
   foreach(bool lost in new[]{false,true})
   using(var engine=Offline.PreviewOnlyEngine()){
     engine.ReadWindow=prior=>null;
     WireVoice(engine);input.Text="草稿";busy=true;paused=false;
     pending=new Reply{action="fill"};indicated=new Reference();
     var writer=Console.Out;var output=new StringWriter();
     try{
       Console.SetOut(output);
       int stamp=engine.Revision;
       engine.Transcript(partial,false,stamp);
       if(!queued)LayoutPump(35);
       engine.Transcript(lost?"打开设置":partial,true,stamp);
       LayoutPump(90);
     }finally{Console.SetOut(writer);}
     int cancels=output.ToString().Split(new[]{"\"cancel\":true"},StringSplitOptions.None).Length-1;
     Assert(cancels==1&&!busy&&pending==null&&indicated==null&&listener==engine&&input.Text=="草稿"&&
       heardReview==null&&!bar.IsVisible,"corrected veto "+partial+" queued="+queued+" lost="+lost+" cancels="+cancels);
     Mute();protectedTails++;
   }
   Console.WriteLine("PASS hidden corrected veto or ambiguous polarity, retained draft, exactly one cancel="+protectedTails);
   foreach(string prefix in new[]{"我要","我要打","打开主页部队改成我要输","请 我 要 提"})
   foreach(bool drain in new[]{false,true})
   using(var engine=Offline.PreviewOnlyEngine()){
     engine.ReadWindow=prior=>null;
     WireVoice(engine);input.Text="草稿";busy=true;paused=false;
     pending=new Reply{action="fill"};indicated=new Reference();
     engine.Transcript(prefix,false,engine.Revision);
     if(drain)LayoutPump(35);
     engine.Transcript("打开设置",true,engine.Revision);
     LayoutPump(90);
     Assert(!bar.IsVisible&&!busy&&pending==null&&heardReview==null&&indicated==null&&input.Text=="草稿",
       "lost short possible veto "+prefix+" drain="+drain);
     Mute();
   }
   Console.WriteLine("PASS hidden short possible veto dropped, draft preserved=8");
   var active=new VoiceGate();
   string changed="打开设置不对";
   active.Correct(ref changed,false);
   busy=true;pending=new Reply{action="fill"};indicated=new Reference();
   int before=seq;
   Assert(active.Consume("停止",true),"standalone stop after correction");
   active.ApplyStop(true);
   Assert(!busy&&pending==null&&indicated==null&&seq!=before,"new work still cancellable after a correction");
   Console.WriteLine("PASS revision traces rows={0} held={1} stop={2} exact={3} hidden=true",n,held,cancelled,matched);
 }
 public static void CheckMicResults(string log,string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;
   int n=0,veto=0,held=0,tasks=0;
   bool middle=false;
   foreach(var line in File.ReadLines(log)){
     if(line.StartsWith("matched="))continue;
     var match=Regex.Match(line,@"^\d+ noise=(\d+) expected=(\S+) actual=(?:HOLD:)?(\S+) pcmTailMs=.* partials=(\S*) .* sourceRound=(\d+) ");
     if(!match.Success)throw new Exception("invalid transcript line "+n);
     int slot=n%16;
     if(n==0)middle=match.Groups[5].Value=="17";
     if(int.Parse(match.Groups[5].Value)!=(middle?n+17:n<16?n+1:n+33)||
        int.Parse(match.Groups[1].Value)!=(middle?(n<16?140:300):n<16?0:480))
       throw new Exception("wrong fixture order "+n);
     string text=NormalizeVoiceCommand(match.Groups[3].Value);
     string[] words=match.Groups[4].Value.Split('|');
     if(text=="关闭麦克风"||text=="静音")throw new Exception("unexpected mute "+n);
     if(slot>=5&&slot<=7){
       var gate=new VoiceGate();
       bool vetoed=false;
       foreach(string part in words)vetoed|=gate.Consume(part,false);
       if(middle&&n==5){
         Assert(match.Groups[2].Value=="不要关闭麦克风"&&line.Contains(" actual=HOLD:要关闭麦克风 ")&&
           words[words.Length-1]=="我要关闭麦克风"&&CompetingMutePhrase(words[words.Length-1])&&
           UnclearSpeech(text,1)&&UnclearSpeech(words[words.Length-1],1),"lost negative requires clarification");
       }else Assert(vetoed&&gate.Consume("关闭麦克风",true)&&!gate.PendingControl&&SpokenControl(text)=="stop","negative survives rescore "+text);
       using(var engine=new Offline()){
         WireVoice(engine);
         input.Text="草稿";busy=true;paused=false;pending=new Reply{action="click"};
         foreach(var part in words)engine.Transcript(part,false,engine.Revision);
         // Simulate the decoder dropping the negative at the last instant.
         engine.Transcript("关闭麦克风",true,engine.Revision);
         LayoutPump(80);
         Assert(!busy&&pending==null&&input.Text=="草稿"&&listener==engine&&!engine.Stopped&&!bar.IsVisible,
           "queued veto protects draft, pending task and listener "+text);
       }
       veto++;
     }else if(slot<5||slot==14||text.StartsWith("完毕麦克风",StringComparison.Ordinal)){
       Assert(UnclearSpeech(text,1)&&SpokenControl(text)=="","uncertain noun or setting held "+text);
       held++;
     }else{
       foreach(var part in words)if(SpokenControl(part)!="")throw new Exception("unexpected partial veto "+part);
       Assert(SpokenControl(text)==""&&!UnclearSpeech(text,1)&&text==match.Groups[2].Value,"literal or command retained "+text);
       if(slot>=10&&slot<=12){
         using(var engine=new Offline()){
           WireVoice(engine);input.Text="原草稿";busy=true;paused=false;
           pending=new Reply{action="fill"};indicated=new Reference();
           foreach(var part in words)engine.Transcript(part,false,engine.Revision);
           // Fault injection only. The real final above still counts as a literal.
           engine.Transcript("关闭麦克风",true,engine.Revision);
           LayoutPump(80);
           Assert(listener==engine&&!engine.Stopped&&!busy&&pending==null&&indicated==null&&
             input.Text=="原草稿"&&status.Text.StartsWith(muteWarning,StringComparison.Ordinal)&&!bar.IsVisible,
             "lost verb before mute label held "+text+" noise="+match.Groups[1].Value);
           Mute();
         }
       }
       tasks++;
     }
     n++;
   }
   Assert(n==32&&veto==6,"microphone competitors count="+n+" veto="+veto+" held="+held+" retained="+tasks);
 }
 public static void CheckControlTrace(string log,string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;
   int covered=0,errors=0;
   foreach(var line in File.ReadLines(log)){
     var m=Regex.Match(line,@" noise=480 expected=(\S+) actual=HOLD:(\S*) .* partials=(\S+) .* sourceRound=(\d+) .* stopConflicts=(\d+) .* trace=(decoder|endpoint):([^/]+)/");
     if(!m.Success)continue;
     bool stop=m.Groups[1].Value=="停止";
     string raw=m.Groups[7].Value;
     string[] parts=m.Groups[3].Value.Split('|');
     // Accept only these known diagnostic transcripts. Never route arbitrary
     // actions or confirmations from the log, even with the hidden draft.
     if(stop?m.Groups[4].Value!="1834"||m.Groups[2].Value!=""||m.Groups[3].Value!="娘子|停止"||
        m.Groups[5].Value!="1"||m.Groups[6].Value!="endpoint"||raw!="娘子":
        m.Groups[1].Value!="关闭麦克风"||m.Groups[4].Value!="1092"||m.Groups[2].Value!=raw||
        m.Groups[3].Value!="晚安|玩具|玩具麦克风"||m.Groups[5].Value!="0"||m.Groups[6].Value!="decoder"||
        raw!="我安利麦克风"||!MicrophoneFragment(raw))throw new Exception("unexpected trace");
     int bit=stop?2:1;
     if((covered&bit)!=0)throw new Exception("duplicate control trace");
     covered|=bit;
     foreach(bool queued in new[]{false,true}){
       using(var engine=new Offline())
       using(var output=new StringWriter()){
         int finals=0;
         WireVoice(engine,(word,final)=>{if(final)finals++;});
         busy=true;paused=false;pending=new Reply{action="fill"};
         indicated=new Reference{handle=new IntPtr(27),process=123,runtime=new[]{7},expires=DateTime.UtcNow.AddSeconds(60)};
         if(!UsableVoiceHint("再点它",indicated,new IntPtr(27),123))throw new Exception("inactive test reference");
         status.Text="等待确认";input.Text="草稿";
         var writer=Console.Out;
         try{
           Console.SetOut(output);
           int stamp=engine.Revision;
           engine.CaptureSignal(false);engine.Started(stamp);
           foreach(string part in parts){
             engine.Transcript(part,false,stamp);
             if(!queued)LayoutPump(35);
           }
           if(stop)engine.FinishStop(raw,stamp);
           else engine.Uncertain(raw,stamp);
           LayoutPump(75);
         }finally{Console.SetOut(writer);}
         int cancels=output.ToString().Split(new[]{"\"cancel\":true"},StringSplitOptions.None).Length-1;
         bool good=cancels==1&&!busy&&!paused&&pending==null&&indicated==null&&input.Text=="草稿"&&
           finals==0&&listener==engine&&!engine.Stopped&&!bar.IsVisible&&
           (stop?status.Text=="已停止":status.Text.Contains("仍在收音"));
         Console.WriteLine("sourceRound={0} queued={1} cancels={2} finals={3} retainedMark={4} draft={5} status={6} ok={7}",
           m.Groups[4].Value,queued,cancels,finals,indicated!=null,input.Text,status.Text,good);
         if(!good)errors++;
         if(stop)engine.SimulateBoundary();
         engine.Transcript("新内容",true,engine.Revision);LayoutPump(65);
         Assert(input.Text=="草稿新内容"&&finals==1&&!bar.IsVisible,"fresh draft after "+m.Groups[4].Value+" queued="+queued);
         Mute();indicated=null;
       }
     }
   }
   Assert(covered==3&&errors==0,"both high-noise control traces clear pending actions and references");
   using(var engine=new Offline()){
     WireVoice(engine);input.Clear();
     engine.Uncertain("我安利麦克风",engine.Revision);
     requestGeneration++;
     var fresh=indicated=new Reference();
     var next=pending=new Reply{action="fill"};
     busy=true;paused=false;LayoutPump(65);
     Assert(indicated==fresh&&pending==next&&busy&&!paused&&!bar.IsVisible,
       "late unclear speech cannot remove a newer request's mark");
     Mute();indicated=null;busy=false;pending=null;
   }
 }
 static void CheckLongSpeechLead(TextWriter output){
   foreach(int ms in new[]{10,20,50})
   foreach(string mode in new[]{"long","delayed","newSegment","gap","replacement","stop"}){
     Stop(false);input.Clear();requestGeneration++;
     int now=Int32.MaxValue-1700;
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=w=>null;WireVoice(engine,null,false,()=>now);
       int submitted=0;
       var loud=new byte[ms*32];var quiet=new byte[loud.Length];
       for(int i=1;i<loud.Length;i+=2)loud[i]=8;
       using(var queue=new Offline.CaptureQueue(engine,engine.SkipLiveDecoder,()=>now)){
         Action<int,bool> feed=(duration,voiced)=>{
           for(int i=0;i<duration;i+=ms){
             now=unchecked(now+ms);queue.Accept(voiced?loud:quiet);submitted++;
             // Prevent simulated clock jumps from manufacturing a backlog.
             if(submitted%10==0||i+ms>=duration){
               var spin=new SpinWait();
               while(queue.ProcessedFrames<submitted){
                 queue.CheckWorker();spin.SpinOnce();
                 if(spin.Count>2500)throw new TimeoutException("lead queue");
               }
             }
           }
         };
         feed(100,true);
         if(mode!="delayed"){
           LayoutPump(25);
           if(!CanStopSpeech())throw new Exception("no early stop "+mode);
         }
         if(mode=="replacement")requestGeneration++;
         if(mode=="newSegment"){engine.SimulateBoundary();LayoutPump(25);}
         feed(4100,true);
         LayoutPump(25);
         if(engine.CatchingUp||engine.OnsetQueued||engine.SignalPulse!=null||busy||latestPartial!=""||
            CanStopSpeech()!=(mode!="replacement"))throw new Exception("long speech stop "+mode+" "+ms);
         if(mode=="gap"){
           feed(300,false);
           now=unchecked(now+2899);
           if(!CanStopSpeech())throw new Exception("early expiry");
           now=unchecked(now+1);
           if(CanStopSpeech())throw new Exception("silence extended lead");
         }
         if(mode=="stop"){
           int old=engine.Revision;
           Stop();
           if(!engine.DiscardAfterEarlyStop)throw new Exception("long speech tail escaped");
           engine.Transcript("打开浏览器",true,old);LayoutPump(25);
           if(CanStopSpeech()||busy||pending!=null||status.Text!="已停止")throw new Exception("long speech replay");
         }
         if(bar.IsVisible)throw new Exception("unexpected visible UI");
       }
       Mute();
     }
   }
   output.WriteLine("PASS 18 long speech stop checks, 4200 ms synthetic activity, 10/20/50 ms, clock wrap, late UI, segment, silence, replacement, stale final");
 }
 public static void CheckSpeechBoundary(string xaml,string directory){
   foreach(string stop in new[]{"停止","取消","停下"})
   foreach(string next in new[]{"然后打开帮助","提交","继续","付款","用百度搜索上海天气","打开设置"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       int now=100;
       var boundary=new SpeechBoundary(engine,()=>now);
       engine.Started=boundary.Started;
       string suggestion;
       boundary.Observe(stop,false,engine.Revision,true,out suggestion);
       boundary.Observe(stop,true,engine.Revision,true,out suggestion);
       now+=350;engine.SimulateBoundary();
       bool fresh=next=="用百度搜索上海天气"||next=="打开设置";
       var decision=boundary.Observe(next,true,engine.Revision,false,out suggestion);
       if(decision!=(fresh?SpeechBoundary.Decision.Pass:SpeechBoundary.Decision.Reject)||suggestion!=null)
         throw new Exception("unexpected post-stop continuation "+stop+" "+next+" "+decision);
     }
   }
   Console.WriteLine("PASS 18 post-stop fragments and fresh local or search commands");
   foreach(string prefix in new[]{"不要","请先别","禁止","不许再","千万别","不必"})
   foreach(string gap in new[]{"","，","，帮我，再，","。","然后"})
   foreach(string verb in new[]{"打开设置","输入明天","继续","转账","授权","上传文件","支付","关机"})
     if(SpokenControl(prefix+gap+verb)!="stop")throw new Exception("punctuated veto "+prefix+gap+verb);
   foreach(string text in new[]{"输入不要，打开设置","搜索千万别，支付","输入“不要，关机”","不要，‘打开设置’",
     "不对，改成打开帮助","别的页面，打开帮助","输入禁止授权","请告诉我不要，上传文件是什么意思"})
     if(SpokenControl(text)!="")throw new Exception("veto escaped literal "+text);
   Console.WriteLine("PASS 240 direct and separated vetoes, 8 literal or unrelated controls");
   foreach(string prefix in new[]{"不要打","不许输","千万别点","请先别打","禁止发","输入不要打","搜索禁止发","不对改成打开帮助"})
   foreach(string tail in new[]{"输入明天","听写周一","用必应搜索天气"})
   using(var engine=Offline.PreviewOnlyEngine()){
     int clock=Int32.MaxValue-10;
     var boundary=new SpeechBoundary(engine,()=>clock);
     engine.Started=boundary.Started;
     string suggestion;
     boundary.Observe(prefix,false,engine.Revision,SpokenControl(prefix)!="",out suggestion);
     boundary.Observe("",true,engine.Revision,false,out suggestion,true);
     clock=unchecked(clock+400);engine.SimulateBoundary();
     var answer=boundary.Observe(tail,true,engine.Revision,false,out suggestion);
     bool protect=!prefix.StartsWith("输入")&&!prefix.StartsWith("搜索")&&!prefix.StartsWith("不对");
     if(answer!=(protect?SpeechBoundary.Decision.Reject:SpeechBoundary.Decision.Pass)||suggestion!=null)
       throw new Exception("lost verb veto "+prefix+" "+tail+" "+answer);
   }
   Console.WriteLine("PASS 24 lost verb segments with empty rescore and tick wrap");
   foreach(string prefix in new[]{"不要","请先别","禁止","不许再","不用帮我","五要","不","我要","服药","五给我","千万别","请不必","不要，帮我再"})
   foreach(string tail in new[]{"输入明天","听写周一","搜索天气","用必应搜索天气","第一个","改成上海天气","继续","打开浏览器","提交"})
   using(var engine=Offline.PreviewOnlyEngine()){
     int now=Int32.MaxValue-10;
     var boundary=new SpeechBoundary(engine,()=>now);
     engine.Started=boundary.Started;
     string suggestion;
     boundary.Observe(prefix,false,engine.Revision,false,out suggestion);
     boundary.Observe(prefix,true,engine.Revision,SpokenControl(prefix)!="",out suggestion);
     foreach(string part in new[]{"","然后",tail}){
       now=unchecked(now+350);engine.SimulateBoundary();
       var decision=boundary.Observe(part,true,engine.Revision,false,out suggestion,part=="");
       if(decision!=SpeechBoundary.Decision.Reject||suggestion!=null)
         throw new Exception("detached veto "+prefix+" "+part+" "+decision);
     }
   }
   Console.WriteLine("PASS 117 negative chains across empty and connector finals, including tick wrap");
   foreach(string command in new[]{"请千万别打开设置","不必切回上一窗口","不要输入明天","别再听写周一","不许帮我搜索天气","不要追加地址"})
     if(SpokenControl(command)!="stop")throw new Exception("missed veto "+command);
   foreach(string literal in new[]{"输入千万别打开设置","听写不必切回上一窗口","搜索不要输入明天","不对改成打开设置","输入“别再听写周一”"})
     if(SpokenControl(literal)!="")throw new Exception("literal stopped "+literal);
   Console.WriteLine("PASS 6 direct vetoes and 5 literal or revision controls");
   foreach(string mode in new[]{"renew","duplicate","short","edit","literal"})
   using(var engine=Offline.PreviewOnlyEngine()){
     int now=Int32.MaxValue-30;
     var boundary=new SpeechBoundary(engine,()=>now);
     engine.Started=boundary.Started;
     string suggestion;
     if(mode=="renew"||mode=="duplicate"){
       boundary.Observe("不要",true,engine.Revision,false,out suggestion);
       if(mode=="duplicate"){
         now=unchecked(now+1000);
         boundary.Observe("不要",true,engine.Revision,false,out suggestion);
       }
       for(int i=mode=="duplicate"?2:1;i<=8;i++){
         now=unchecked(now+1000);engine.SimulateBoundary();
         boundary.Observe(i==8&&mode=="renew"?"千万别":"然后",true,engine.Revision,false,out suggestion);
       }
     }else{
       boundary.Observe(mode=="literal"?"输入不":"不",false,engine.Revision,false,out suggestion);
       var result=boundary.Observe(mode=="edit"?"不对改成打开帮助":mode=="literal"?"输入不要":"",true,engine.Revision,false,out suggestion);
       if(mode!="short"&&result!=SpeechBoundary.Decision.Pass)throw new Exception("incomplete negative leaked "+mode);
     }
     now=unchecked(now+350);engine.SimulateBoundary();
     var decision=boundary.Observe("输入明天",true,engine.Revision,false,out suggestion);
     if(decision!=(mode=="renew"||mode=="short"?SpeechBoundary.Decision.Reject:SpeechBoundary.Decision.Pass))
       throw new Exception("veto renewal "+mode+" "+decision);
   }
   Console.WriteLine("PASS 5 fresh vs duplicate veto deadlines, lost prefix, correction and dictation");
   foreach(string mode in new[]{"timeout","cap","manual","request","stop","pause","mute","literal","rescore","lost"})
   using(var engine=Offline.PreviewOnlyEngine()){
     int now=10;
     var boundary=new SpeechBoundary(engine,()=>now);
     engine.Started=boundary.Started;
     string suggestion;
     if(mode=="literal"){
       if(boundary.Observe("输入不要",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Pass)
         throw new Exception("quoted veto");
       continue;
     }
     boundary.Observe("不要",false,engine.Revision,false,out suggestion);
     if(mode=="rescore"){
       if(boundary.Observe("打开设置",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject)
         throw new Exception("lost veto in final");
       continue;
     }
     boundary.Observe(mode=="lost"?"":"不要",true,engine.Revision,false,out suggestion,mode=="lost");
     if(mode=="cap")for(int i=0;i<8;i++){
       now+=1000;engine.SimulateBoundary();
       if(boundary.Observe("输入明天",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject)
         throw new Exception("early expiry "+i);
     }
     if(mode=="request")requestGeneration++;
     now+=mode=="timeout"?1501:100;
     if(mode=="manual"){engine.Interrupt(true);engine.Started(engine.Revision);}
     else engine.SimulateBoundary();
     string next=mode=="stop"?"停止":mode=="pause"?"暂停":mode=="mute"?"静音":"输入明天";
     var decision=boundary.Observe(next,true,engine.Revision,mode=="stop"||mode=="pause"||mode=="mute",out suggestion);
     if(decision!=(mode=="lost"?SpeechBoundary.Decision.Reject:SpeechBoundary.Decision.Pass)||suggestion!=null)
       throw new Exception("veto lifetime "+mode+" "+decision);
   }
   Console.WriteLine("PASS 10 veto expiry, reset, interrupt, literal and lost-prefix cases");
   Offline.CheckRetryReset();
   Offline.CheckQueuedRetry();
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   detail=(System.Windows.Controls.Border)bar.FindName("detail");send=Btn("send");
   opt.read=false;pinned=true;
   var output=Console.Out;var sink=new StringWriter();
   int handled=0,stops=0,blocked=0,edits=0;
   try{
     Console.SetOut(sink);
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=w=>null;WireVoice(engine);
       provisionalCaption=true;
       if(!CanStopSpeech()||latestPartial!="")throw new Exception("provisional caption must be stoppable");
       Stop(false);
       if(CanStopSpeech()||provisionalCaption)throw new Exception("stale provisional caption");
       Mute();
     }
     foreach(string mode in new[]{"stop","draft","expired","late","replaced","retired","backlog","prepare","muted","newer"}){
       Stop(false);input.Clear();
       int now=Int32.MaxValue-50;
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=w=>null;WireVoice(engine,null,mode=="prepare",()=>now);
         if(mode=="draft")input.Text="保留这份草稿";
         int stamp=engine.Revision;
         if(CanStopSpeech())throw new Exception("idle speech stop visible");
         engine.CaptureSignal(mode=="backlog");
         if(mode=="late")now=unchecked(now+3200);
         if(mode=="replaced")requestGeneration++;
         if(mode=="retired")engine.Interrupt();
         if(mode=="muted")Mute();
         LayoutPump(35);
         bool active=mode=="stop"||mode=="draft"||mode=="expired"||mode=="newer";
         if(CanStopSpeech()!=active||busy||latestPartial!=""||pending!=null)
           throw new Exception("early cancellation "+mode);
         if(mode=="expired"){
           now=unchecked(now+3199);
           if(!CanStopSpeech())throw new Exception("early lead expired");
           now=unchecked(now+1);
           if(CanStopSpeech())throw new Exception("noise lead retained");
         }
         if(mode=="newer"){requestGeneration++;if(CanStopSpeech())throw new Exception("new request inherited lead");}
         if(mode=="stop"||mode=="draft"){
           Stop();
           if(!engine.DiscardAfterEarlyStop)throw new Exception("early stop did not drain tail");
           engine.Transcript("打开浏览器",true,stamp);LayoutPump(35);
           if(CanStopSpeech()||busy||pending!=null||status.Text!="已停止"||
              input.Text!=(mode=="draft"?"保留这份草稿":""))throw new Exception("early stop reused text");
         }
         Mute();
       }
     }
     input.Clear();
     output.WriteLine("PASS 10 pre-transcript cancellation checks, preserved draft, expired noise, stale callback, discard tail");
     CheckLongSpeechLead(output);
     foreach(bool drain in new[]{true,false})
     foreach(string prefix in new[]{"不要","不","我要","服药","千万别","不要打","不许输"})
     foreach(string tail in new[]{"输入明天","用百度搜索天气","打开设置","继续","改成北京天气"})
     using(var engine=Offline.PreviewOnlyEngine()){
       Stop(false);input.Text="保留草稿";engine.ReadWindow=w=>null;
       int now=20,passed=0;
       WireVoice(engine,(s,f)=>{if(f)passed++;},ticks:()=>now);
       engine.Transcript(prefix,false,engine.Revision);engine.Uncertain("",engine.Revision);
       if(drain)LayoutPump(50);
       now+=300;engine.SimulateBoundary();
       engine.Transcript("然后",true,engine.Revision);
       if(drain)LayoutPump(50);
       now+=300;engine.SimulateBoundary();
       engine.Transcript(tail,true,engine.Revision);LayoutPump(65);
       if(passed!=0||busy||pending!=null||input.Text!="保留草稿"||heardReview!=null||!status.Text.Contains("完整指令"))
         throw new Exception("queued veto tail "+prefix+" "+tail+" drain="+drain+" "+status.Text);
       Mute();
     }
     output.WriteLine("PASS 70 veto tails with queued or drained dispatcher, draft preserved");
     // Only recorded words are replayed. The decoder does not record each
     // boundary time, so exercise both possible UI orderings at a fixed gap.
     foreach(string file in new[]{"extended-queue-worker-cases-blas1-search-natural-20261228-184221-938.log","extended-queue-worker-cases-blas1-search-trial-20261228-184525-293.log"}){
       foreach(var line in File.ReadLines(Path.Combine(directory,file))){
         var match=Regex.Match(line,@" actual=HOLD:([^| ]*)\|([^| ]+) .*?partials=(\S+) .*?sourceRound=(\d+) .*?searchEnd=(?:natural|trial)/\d+/\d+/([^/ ]+)");
         if(!match.Success)continue;
         var prefix=match.Groups[1].Value;var tail=match.Groups[2].Value;
         var words=match.Groups[3].Value.Split('|');
         int round=Int32.Parse(match.Groups[4].Value);
         int split=Array.LastIndexOf(words,match.Groups[5].Value);
         if(split<=0||split>=words.Length-1||round!=29&&round!=34&&round!=35)throw new Exception("unknown split "+round);
         foreach(bool fifo in new[]{false,true})
         foreach(bool queued in new[]{true,false})using(var engine=Offline.PreviewOnlyEngine()){
           Stop(false);input.Clear();engine.ReadWindow=w=>null;
           int ticks=Int32.MaxValue-100,passed=0,controls=0;
           WireVoice(engine,(s,f)=>{
             if(SpokenControl(s)=="stop"){controls++;return;}
             if(f){passed++;input.Text="拦截测试";}
           },ticks:()=>ticks);
           int first=engine.Revision;
           for(int i=0;i<=split;i++)engine.Transcript(words[i],false,first);
           if(fifo)engine.SimulateQueuedUncertain(prefix);
           else engine.Uncertain(prefix,first);
           if(!queued)LayoutPump(50);
           ticks=unchecked(ticks+160);
           if(engine.Revision==first)engine.SimulateBoundary();
           else engine.Started(engine.Revision);
           if(!queued)LayoutPump(35);
           for(int i=split+1;i<words.Length;i++)engine.Transcript(words[i],false,engine.Revision);
           engine.Transcript(tail,true,engine.Revision);LayoutPump(75);UpdateBarContent();
           if(busy||pending!=null||bar.IsVisible||passed!=0||input.Text!="")throw new Exception("escaped split "+round+" "+status.Text);
           if(round==29){
             if(heardReview==null||!heardReview.Current()||!status.Text.Contains(tail))throw new Exception("no edit "+status.Text);
             EditHeard();EditHeard();
             if(input.Text!="用百度搜索上海天气"||busy||pending!=null||controls!=0)throw new Exception("correction lost its provider");
             edits++;
           }else if(round==34){
             if(controls==0||status.Text!="已停止"||heardReview!=null)throw new Exception("lost interrupt "+status.Text);
             stops++;
           }else{
             if(controls!=0||heardReview!=null||!status.Text.Contains("完整指令"))throw new Exception("exposed payment "+status.Text);
             blocked++;
           }
           handled++;
           output.WriteLine("recorded round="+round+" prefix="+prefix+" tail="+tail+" fifo="+fifo+" queued="+queued+" standalone=0");
           Mute();
         }
       }
     }
     if(handled!=16||stops!=8||edits!=4||blocked!=4)throw new Exception("incomplete recorded split checks");
     foreach(string mode in new[]{"retry","stop","manual","overlap","backlog"})using(var engine=Offline.PreviewOnlyEngine()){
       Stop(false);input.Text="草稿";engine.ReadWindow=w=>null;
       int delivered=0,now=0;
       WireVoice(engine,(text,final)=>{if(final)delivered++;},ticks:()=>now);
       int first=engine.Revision;
       var source=new SpeechSource(engine);
       engine.Transcript("旧句",false,first);
       engine.SimulateQueuedUncertain("待核对");
       if(mode=="manual")engine.Interrupt(true);
       if(mode=="overlap")engine.SimulateBoundary();
       if(mode=="backlog")engine.BeginBacklog();
       LayoutPump(55);
       if(source.Current||delivered!=0||pending!=null||busy)throw new Exception("stale text remained actionable "+mode);
       if(mode=="retry"||mode=="stop"){
         if(input.Text!="草稿待核对"||engine.Revision!=first)throw new Exception("lost review "+mode);
         engine.Transcript("旧结果",true,first);LayoutPump(30);
         if(delivered!=0||input.Text!="草稿待核对")throw new Exception("late old result");
         engine.SimulateBoundary();
       }else if(input.Text!="草稿")throw new Exception("stale draft "+mode);
       if(mode=="backlog"||mode=="manual"){Mute();continue;}
       if(mode=="stop"){busy=true;pending=new Reply{action="fill"};}
       engine.Transcript(mode=="stop"?"停止":"重说",true,engine.Revision);LayoutPump(65);
       string expected=mode=="stop"?"草稿待核对":mode=="retry"?"草稿待核对重说":"草稿重说";
       if(delivered!=1||input.Text!=expected||busy||pending!=null||engine.Stopped||
          mode=="stop"&&status.Text!="已停止")throw new Exception("retry result "+mode+" "+input.Text+" "+status.Text);
       Mute();
     }
     foreach(bool queued in new[]{true,false})using(var engine=Offline.PreviewOnlyEngine()){
       Stop(false);input.Clear();engine.ReadWindow=w=>null;int now=20,passed=0;
       WireVoice(engine,(word,final)=>{if(final){passed++;input.Text="拦截测试";}},ticks:()=>now);
       engine.Transcript("用必应搜索杭州",false,engine.Revision);engine.Uncertain("",engine.Revision);
       if(!queued)LayoutPump(45);
       foreach(string change in new[]{"不对改成上海天气","再改为北京天气","不对改成深圳天气再换成青岛地铁"}){
         now+=180;engine.SimulateBoundary();
         engine.Transcript(change.Substring(0,2),false,engine.Revision);
         engine.Transcript(change,true,engine.Revision);
         if(!queued)LayoutPump(55);
       }
       LayoutPump(70);
       if(heardReview==null||!heardReview.Current()||heardReview.draft!="用必应搜索青岛地铁"||busy||pending!=null||passed!=0)
         throw new Exception("series lost the latest correction "+status.Text);
       engine.SimulateBoundary();engine.Transcript("然后付款",true,engine.Revision);LayoutPump(60);
       EditHeard();
       if(busy||pending!=null||passed!=0||input.Text!=""||heardReview!=null||!status.Text.Contains("完整指令"))
         throw new Exception("payment escaped correction sequence");
       Mute();
     }
     const string partial="用百度搜索杭州天";
     const string correction="不对改成上海天气";
     foreach(bool repeated in new[]{false,true}){
       var probe=new SearchProgress();
       if(!probe.Observe("不对改成上海",true)||!probe.Observe("不对改成上海天",true)||
          repeated&&!probe.Observe("不对改成上海天",true)||
          probe.Observe("不对改成上海地铁",true)==repeated||
          probe.Observe("不对改成上海地铁")==repeated)
         throw new Exception("unstable draft suffix policy "+repeated);
     }
     var lateChange=new SearchProgress();
     if(!lateChange.Observe("不对改成上海天气",true)||lateChange.Observe("不对改成上海地铁"))
       throw new Exception("unconfirmed final replaced draft suffix");
     foreach(var pair in new[]{
       new[]{partial,"你然后","付款"},new[]{partial,"然后","打开浏览器"},new[]{partial,"既不对","点击提交"},
       new[]{partial,"","确认"},new[]{partial,"","继续"},new[]{partial,"","支付"},
       new[]{"输入","然后","打开设置"},new[]{"搜索","点击","点击保存"},new[]{"填写备注","再帮我","发送"},
       new[]{"不要","用百度","用百度搜索天气"},new[]{"请别","打开","打开浏览器"},
       new[]{"不要用百度搜索杭州","不对改成",correction},new[]{"用碧莹搜索杭州","不对",correction},
       new[]{partial,"","不对改成关闭窗口"},new[]{partial,"","不对改成支付"},
       new[]{partial,"","不对改成打开浏览器"},new[]{partial,"","不对改成点击确认"},
       new[]{partial,"不对改成北京",correction},new[]{partial,"不对改成上海天气预报",correction}
     })foreach(bool uncertain in new[]{false,true})using(var engine=Offline.PreviewOnlyEngine()){
       Stop(false);input.Text="保留草稿";engine.ReadWindow=w=>null;int delivered=0;
       WireVoice(engine,(s,f)=>{if(f)delivered++;},ticks:()=>20);
       engine.Transcript(pair[0],false,engine.Revision);
       engine.Uncertain("",engine.Revision);LayoutPump(42);
       engine.SimulateBoundary();LayoutPump(36);
       if(pair[1]!="")engine.Transcript(pair[1],false,engine.Revision);
       if(uncertain)engine.Uncertain(pair[2],engine.Revision);
       else engine.Transcript(pair[2],true,engine.Revision);
       LayoutPump(50);
       if(delivered!=0||input.Text!="保留草稿"||busy||pending!=null||heardReview!=null||!status.Text.Contains("完整指令"))
         throw new Exception("split bypass "+String.Join("|",pair)+" uncertain="+uncertain+" "+status.Text);
       Mute();
     }
     foreach(string phrase in new[]{"停止","然后停止","暂停","然后暂停","关闭麦克风","静音","输入然后付款","查找然后","搜索明天","用必应搜索明天"})
       using(var engine=Offline.PreviewOnlyEngine()){
         Stop(false);input.Text="草稿";engine.ReadWindow=w=>null;string seen=null;
         WireVoice(engine,(s,f)=>{if(f)seen=s;},ticks:()=>15);
         engine.Transcript(partial,false,engine.Revision);engine.Uncertain("",engine.Revision);
         engine.SimulateBoundary();
         engine.Transcript(phrase,true,engine.Revision);LayoutPump(75);
         bool mute=phrase=="静音"||phrase=="关闭麦克风";
         bool control=mute||SpokenControl(phrase)!="";
         if(seen!=phrase||mute!=(listener==null)||input.Text!=(control?"草稿":"草稿"+phrase)||busy||pending!=null)
           throw new Exception("new command or control blocked "+phrase+" received="+seen+" draft="+input.Text);
         Mute();
       }
     foreach(string cause in new[]{"time","manual","second","stalePartial","staleFinal"})
       using(var engine=Offline.PreviewOnlyEngine()){
         Stop(false);input.Text="草稿";engine.ReadWindow=w=>null;int ticks=100,count=0;
         WireVoice(engine,(s,f)=>{if(f)count++;},ticks:()=>ticks);
         int first=engine.Revision;
         engine.Transcript(partial,false,first);engine.Uncertain("",first);LayoutPump(45);
         if(cause=="time")ticks+=1501;
         if(cause=="manual"){engine.Interrupt(true);engine.Started(engine.Revision);}
         else engine.SimulateBoundary();
         if(cause=="second")engine.SimulateBoundary();
         if(cause.StartsWith("stale")){
           engine.Transcript("然后付款",cause=="staleFinal",first);
           engine.Transcript("输入明天",true,engine.Revision);
         }else engine.Transcript("保存",true,engine.Revision);
         LayoutPump(65);
         if(count!=1||input.Text!=(cause.StartsWith("stale")?"草稿输入明天":"草稿保存")||busy||pending!=null)throw new Exception("stale boundary "+cause);
         Mute();
       }
     foreach(bool urgent in new[]{true,false})using(var engine=Offline.PreviewOnlyEngine()){
       Stop(false);input.Text="保留草稿";engine.ReadWindow=w=>null;
       WireVoice(engine,ticks:()=>50);
       engine.Transcript(partial,false,engine.Revision);engine.Uncertain("",engine.Revision);LayoutPump(45);
       engine.SimulateBoundary();engine.Transcript("然后",false,engine.Revision);LayoutPump(45);
       requestGeneration++;busy=true;paused=false;
       var latest=pending=new Reply{action="fill"};
       engine.Transcript(urgent?"停止":"然后付款",true,engine.Revision);LayoutPump(60);
       if(busy==urgent||pending!=(urgent?null:latest)||input.Text!="保留草稿"||heardReview!=null)
         throw new Exception("old suffix changed a replacement task or blocked a stop "+urgent);
       Stop(false);Mute();
     }
     foreach(var cause in new[]{"window","return","late","backlog","draft","request","after","provider","veto","stopped","changed","edited","cancelled"})
       using(var engine=Offline.PreviewOnlyEngine()){
         Stop(false);input.Clear();
         var initial=new SpeechWindow(new IntPtr(320),12);var active=initial;
         engine.ReadWindow=w=>active;engine.SampleWindow();
         int now=20,count=0;
         WireVoice(engine,(s,f)=>{if(f){count++;input.Text="拦截测试";}},ticks:()=>now);
         if(cause=="veto")engine.Transcript("我要",false,engine.Revision);
         if(cause=="provider")engine.Transcript("用必应搜索上海",false,engine.Revision);
         engine.Transcript(partial,false,engine.Revision);engine.Uncertain("",engine.Revision);LayoutPump(42);
         now+=90;
         if(cause=="window"||cause=="return"){
           active=new SpeechWindow(new IntPtr(321),12);engine.SampleWindow();
           if(cause=="return"){active=new SpeechWindow(new IntPtr(320),12);engine.SampleWindow();}
         }
         if(cause=="request")requestGeneration++;
         if(cause=="backlog"){engine.BeginBacklog();engine.CatchingUp=false;}
         if(cause=="draft")input.Text="保留";
         engine.SimulateBoundary();LayoutPump(42);
         if(cause=="late")now+=8100;
         engine.Transcript(correction,true,engine.Revision);
         if(cause=="after")now+=801;
         if(cause=="stopped")engine.Interrupt(true);
         LayoutPump(60);
         if(cause=="changed"||cause=="edited"||cause=="cancelled"){
           if(heardReview==null)throw new Exception("review missing before invalidation "+cause+" "+status.Text);
           if(cause=="changed")active=new SpeechWindow(new IntPtr(321),12);
           if(cause=="edited")input.Text="保留";
           if(cause=="cancelled")Stop();
         }
         EditHeard();
         if(count!=0||input.Text!=(cause=="draft"||cause=="edited"?"保留":"")||busy||pending!=null||heardReview!=null)
           throw new Exception("stale suggestion "+cause);
         Mute();
       }
     if(bar.IsVisible||sink.ToString().Contains("\"controls\":"))throw new Exception("unexpected transport");
   }finally{Stop(false);Mute();Console.SetOut(output);sink.Dispose();}
   Console.WriteLine("PASS 4 recorded splits x 2 dispatch orders x 2 capture paths, 8 stops, 4 manual suggestions, 4 blocked payments");
   Console.WriteLine("PASS queued natural retry, following stop, manual reset, overlap, backlog and stale transcript");
   Console.WriteLine("PASS unsafe or changed fragments, 10 controls or fresh commands, 5 expiry/reset cases, 13 context invalidations");
   Console.WriteLine("PASS replacement request survives a stale suffix and remains stoppable");
   Console.WriteLine("PASS latest search suggestion across three segments, payment never detached, both UI orders");
 }
 public static void CheckMicFragments(string xaml){
   SpeechGuardChecks();
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   send=Btn("send");detail=(System.Windows.Controls.Border)bar.FindName("detail");
   opt.read=false;pinned=true;
   CheckSpacedLiteralGuard();
   // Input and minimum word scores from the eight direct short-mute
   // recordings. Replay only their rejected final path, never submit them.
   string[] fragments={"关外","请冠脉","请你难","请您冠脉","哇那","尽管慢","请你冠脉","请您冠脉"};
   double[] minimum={.7630,.6696,.3755,.8516,.2411,.6184,.6235,.7775};
   for(int i=0;i<fragments.Length;i++){
     string fragment=fragments[i];
     Assert(UnclearSpeech(fragment,minimum[i])&&SpokenControl(fragment)==""&&!ShortMute(fragment),
       "unconfirmed fragment held without inferring mute "+i+" "+fragment);
     using(var engine=Offline.PreviewOnlyEngine()){
       input.Clear();busy=true;paused=false;pending=new Reply{action="fill"};indicated=new Reference();
       WireVoice(engine);engine.Uncertain(fragment,engine.Revision);LayoutPump(55);UpdateBarContent();
       Assert(!busy&&pending==null&&indicated==null&&listener==engine&&!engine.Stopped&&input.Text==""&&
         Shown("status")&&Shown("mic")&&status.Text.Contains("仍在收音")&&status.Text.Contains("静音")&&!bar.IsVisible,
         "short rejection retires pending work, keeps manual mute visible "+i);
       engine.Transcript("静音",true,engine.Revision);LayoutPump(50);
       Assert(listener==null&&engine.Stopped&&!bar.IsVisible,"new explicit mute accepted after fragment "+i);
     }
   }
   Assert(!UnclearSpeech("尽管慢",.70)&&UnclearSpeech("别管难",.3996)&&!UnclearSpeech("输入你明天",.42)&&
     !UnclearSpeech("“慢”",.4)&&!UnclearSpeech("等一下",.2),"weak short guard preserves quoted words and controls");
   foreach(string text in new[]{"五要关闭麦克风","五要点我关闭麦克风","服药关闭麦克风"})
     Assert(SpokenControl(text)=="stop","heard negative blocks a new action "+text);
   foreach(string prefix in new[]{"五要","不要","请别","服药","不要给我","输入","点击","搜索",
       "搜索关注","输入关","不","点一下静","请不要帮我关","点击关闭卖","请帮我查看麦",
       "先录入","麻烦您为我填入","请先追加","请暂时禁止","给我听写","帮我搜一下"}){
     foreach(bool queued in new[]{false,true}){
       using(var engine=Offline.PreviewOnlyEngine()){
         WireVoice(engine);input.Text="草稿";busy=true;paused=false;pending=new Reply{action="fill"};
         indicated=new Reference();
         engine.Transcript(prefix,false,engine.Revision);
         if(!queued)LayoutPump(45);
         string mute=queued?"静音":"关闭麦克风";
         engine.Transcript(mute,true,engine.Revision);LayoutPump(65);
         Assert(listener==engine&&!engine.Stopped&&input.Text=="草稿"&&!busy&&pending==null&&indicated==null&&
           status.Text.StartsWith(muteWarning,StringComparison.Ordinal)&&!bar.IsVisible,
           "prefix alone cannot be discarded on mute rescore "+prefix+" queued="+queued);
         engine.SimulateBoundary();
         engine.Transcript(mute,true,engine.Revision);LayoutPump(65);
         Assert(listener==null&&engine.Stopped&&input.Text=="草稿"&&!bar.IsVisible,
           "prefix veto ends at utterance boundary "+prefix+" queued="+queued);
       }
     }
   }
   foreach(string mention in new[]{"输入静音","点击关闭麦克风","搜索关闭麦克风","请帮我选择静音按钮","关闭麦克风设置","我要关闭麦克风",
      "搜索关麦","点击关麦","输入关麦","关麦按钮","我要关麦"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       WireVoice(engine);input.Text="草稿";busy=true;paused=false;pending=new Reply{action="click"};
       string command=mention.Contains("静音")?"静音":"关闭麦克风";
       engine.Transcript(mention,false,engine.Revision);LayoutPump(40);
       engine.Transcript(command,false,engine.Revision);
       engine.Transcript(command,true,engine.Revision);LayoutPump(65);
       Assert(listener==engine&&!engine.Stopped&&input.Text=="草稿"&&!busy&&pending==null&&
         status.Text.StartsWith(muteWarning,StringComparison.Ordinal)&&!bar.IsVisible,
         "delivered partial protects literal after rescore "+mention);
       engine.SimulateBoundary();
       engine.Transcript(command,true,engine.Revision);LayoutPump(65);
       Assert(listener==null&&engine.Stopped&&input.Text=="草稿"&&!bar.IsVisible,"new utterance can mute "+mention);
     }
   }
   CheckLiteralRescore();
   CheckHeardReview();
   using(var engine=new Offline()){
     WireVoice(engine);
     foreach(string phrase in new[]{"打开设置不对改成打开帮助","打开设置补电改成打开帮助"}){
       input.Clear();busy=true;paused=false;pending=new Reply{action="click"};indicated=new Reference();
       engine.Uncertain(phrase,engine.Revision);LayoutPump(60);
       Assert(!busy&&pending==null&&indicated==null&&input.Text==""&&listener==engine&&!engine.Stopped&&
         status.Text.Contains("若要“打开帮助”")&&!status.Text.Contains("打开设置")&&!bar.IsVisible,
         "unconfirmed correction suggests repeat without executing "+phrase);
     }
     foreach(var phrase in new[]{"我的麦克风","我安定麦克风","玩具麦克风","的麦克风","我安利麦克风"}){
       input.Clear();busy=true;paused=false;pending=new Reply{action="click"};
       engine.Uncertain(phrase,engine.Revision);
       LayoutPump(60);
       Assert(!busy&&pending==null&&input.Text==""&&listener==engine&&!engine.Stopped&&
         status.Text.Contains("关麦未确认")&&status.Text.Contains("仍在收音")&&!bar.IsVisible,"ambiguous mute blocks pending action "+phrase);
       input.Text="草稿";indicated=new Reference();
       engine.Uncertain(phrase,engine.Revision);LayoutPump(60);
       Assert(input.Text=="草稿"+phrase&&!busy&&listener==engine&&indicated==null&&status.Text.Contains("请核对草稿"),"draft only and stale mark removed "+phrase);
       UpdateBarContent();
       Assert(Shown("detail")&&Shown("status")&&Shown("mic")&&!Shown("controls")&&!bar.IsVisible,
         "unconfirmed mute warning and manual mute available with draft "+phrase);
       input.Clear();UpdateBarContent();
       Assert(Shown("detail")&&Shown("status")&&!Shown("live"),"mute warning survives draft clear "+phrase);
       input.Text="普通草稿";status.Text="请核对文字";UpdateBarContent();
       Assert(!Shown("detail")&&!bar.IsVisible,"ordinary draft stays compact "+phrase);
     }
     input.Text="保留草稿";busy=true;paused=false;pending=new Reply{action="fill"};
     indicated=new Reference{handle=new IntPtr(47),process=123,runtime=new[]{7},expires=DateTime.UtcNow.AddSeconds(60)};
     Assert(UsableVoiceHint("再点它",indicated,new IntPtr(47),123),"reference usable before mute");
     engine.Transcript("关闭麦克风",true,engine.Revision);LayoutPump(60);
     Assert(listener==null&&engine.Stopped&&busy&&paused&&pending==null&&indicated==null&&input.Text=="保留草稿"&&
       !UsableVoiceHint("再点它",indicated,new IntPtr(47),123)&&!bar.IsVisible,"mute clears hidden target, preserves paused task and draft");
     busy=paused=false;cancelledOnPause=null;
   }
   using(var next=new Offline()){
     WireVoice(next);
     indicated=new Reference();
     CloseMicrophone();
     Assert(indicated==null&&next.Stopped&&listener==null&&input.Text=="保留草稿"&&!bar.IsVisible,"manual mute clears hidden target");
   }
   foreach(var mode in new[]{"preview","working","confirm","paused","starting"}){
     using(var next=Offline.PreviewOnlyEngine()){
       busy=mode!="preview";paused=mode=="paused";
       pending=mode=="confirm"?new Reply{action="fill"}:null;
       var held=pending;
       Panel("controls",held!=null);
       input.Text=paused?"保留草稿":"";
       status.Text=held!=null?"请确认填写":"任务进行中";
       if(mode=="starting")PrepareVoice(next);
       else WireVoice(next);
       if(!busy)latestPartial="打开设置";
       UpdateBarContent();
       var root=(System.Windows.FrameworkElement)bar.Content;
       root.Measure(new System.Windows.Size(496,Double.PositiveInfinity));
       root.Arrange(new System.Windows.Rect(0,0,496,root.DesiredSize.Height));
       var mic=Btn("mic");var stop=Btn("stop");
       Assert(Shown("mic")&&Shown("stop")&&mic.IsHitTestVisible&&stop.IsHitTestVisible&&
         mic.ActualWidth>=20&&stop.ActualWidth==24&&input.ActualWidth>=85&&
         mic.TranslatePoint(new System.Windows.Point(mic.ActualWidth,0),stop).X<=0&&!bar.IsVisible,
         "mic and stop have separate targets "+mode);
       CloseMicrophone();UpdateBarContent();
       Assert(listener==null&&next.Stopped&&pending==held&&Shown("controls")==(held!=null)&&
         busy==(mode!="preview")&&paused==(mode=="paused")&&Shown("stop")==busy&&Shown("mic")==!busy&&
         (held==null||status.Text=="请确认填写")&&(!paused||input.Text=="保留草稿")&&!bar.IsVisible,
         "closing mic is independent of stop and consent "+mode);
       busy=paused=false;pending=null;Panel("controls",false);
     }
   }
   Console.WriteLine("PASS mic and stop separate in preview, running, confirmation, paused and startup states");
 }
 static void CheckHeardReview(){
   foreach(string mode in new[]{"request","capture","clock","replace","window"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       Stop(false);input.Clear();
       var origin=new SpeechWindow(new IntPtr(735),83);
       engine.ReadWindow=w=>origin;engine.SampleWindow();WireVoice(engine);
       if(!OfferHeard("打开记事本",null,false,origin))throw new Exception("missing origin fixture");
       var old=heardReview;
       if(!old.Live(unchecked(old.shown+59999))||old.Live(unchecked(old.shown+60000)))throw new Exception("heard deadline");
       int reads=0;
       engine.ReadWindow=w=>{
         reads++;
         if(mode=="request")requestGeneration++;
         if(mode=="capture")engine.Interrupt();
         if(mode=="clock")old.until=DateTime.UtcNow.AddSeconds(-1);
         if(mode=="replace")OfferHeard("打开计算器",null,true,origin);
         if(mode=="window")engine.LatestWindow=new SpeechWindow(new IntPtr(736),83);
         return origin;
       };
       EditHeard();
       Assert(reads==1&&input.Text==""&&!busy&&pending==null&&
         (mode=="replace"?heardReview!=null&&heardReview.draft=="打开计算器":heardReview==null),
         "manual transcript revalidated after window read "+mode);
       ForgetHeard();Mute();
     }
   }
   foreach(string phrase in new[]{"打开记事本","点击设置按钮","总结一下这个页面","输入明天有雨","用必应搜索青岛地铁"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       Stop(false);input.Clear();engine.ReadWindow=prior=>null;WireVoice(engine);
       engine.Uncertain(phrase,engine.Revision);LayoutPump(70);UpdateBarContent();
       Assert(heardReview!=null&&heardReview.Current()&&Shown("detail")&&Shown("status")&&Shown("stop")&&
         status.Text.Contains(phrase)&&!busy&&pending==null&&!bar.IsVisible,"manual transcript only "+phrase);
       Confirm();if(input.Text!=""||busy||heardReview==null)throw new Exception("voice confirmation edited a draft");
       EditHeard();EditHeard();
       Assert(heardReview==null&&input.Text==phrase&&!busy&&!Shown("editHeard")&&pending==null&&
         !bar.IsVisible,"manual edit copied once without submission "+phrase);
       Mute();
     }
   }
   foreach(string cause in new[]{"stop","mute","request","timeout","typed","segment","label","newSpeech","busy"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       Stop(false);input.Clear();engine.ReadWindow=prior=>null;WireVoice(engine);
       engine.Uncertain("用必应搜索青岛地铁",engine.Revision);LayoutPump(70);
       if(heardReview==null)throw new Exception("missing review "+cause);
       if(cause=="stop")Stop();
       if(cause=="mute")Mute();
       if(cause=="request")requestGeneration++;
       if(cause=="timeout")heardReview.until=DateTime.UtcNow.AddSeconds(-1);
       if(cause=="typed")input.Text="新草稿";
       if(cause=="segment")engine.Interrupt();
       if(cause=="label")status.Text="另一条消息";
       if(cause=="newSpeech"){engine.Started(engine.Revision);LayoutPump(50);}
       if(cause=="busy")busy=true;
       EditHeard();
       Assert(heardReview==null&&!Shown("editHeard")&&input.Text==(cause=="typed"?"新草稿":"")&&
         !bar.IsVisible,"stale transcript invalidated "+cause);
       Stop(false);Mute();
     }
   }
   foreach(string phrase in new[]{"我要用百度搜索上海天气","我要打开记事本","我要点击确认","我要提交","我要发送邮件"}){
     foreach(bool dropped in new[]{false,true})using(var engine=Offline.PreviewOnlyEngine()){
       Stop(false);input.Text="草稿";engine.ReadWindow=prior=>null;WireVoice(engine);
       busy=true;pending=new Reply{action="click"};
       if(dropped)engine.Transcript(phrase,false,engine.Revision);
       engine.Transcript(dropped?phrase.Substring(2):phrase,true,engine.Revision);LayoutPump(65);
       Assert(input.Text=="草稿"&&!busy&&pending==null&&heardReview==null&&!bar.IsVisible,
         "no affirmative action on ambiguous negative "+phrase+" dropped="+dropped);
       Mute();
     }
   }
   foreach(string phrase in new[]{"输入我的密码","打开浏览器然后付款","用百度搜索我的验证码","请关闭麦克风"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       Stop(false);input.Clear();engine.ReadWindow=prior=>null;WireVoice(engine);
       engine.Uncertain(phrase,engine.Revision);LayoutPump(65);
       Assert(heardReview==null&&!Shown("editHeard")&&input.Text==""&&!busy,"no edit suggestion "+phrase);
       Mute();
     }
   }
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);input.Clear();engine.ReadWindow=prior=>null;WireVoice(engine);
     engine.Transcript("输入用百度搜索上海天气",false,engine.Revision);
     engine.Uncertain("用百度搜索上海天气",engine.Revision);LayoutPump(65);
     Assert(heardReview==null&&!busy&&input.Text==""&&status.Text.Contains("前后不一致"),"no edit from lost prefix");
     Mute();
   }
   Console.WriteLine("PASS 5 inert drafts, 9 invalidations, 10 polarity conflicts, 4 excluded phrases and lost input prefix");
 }
 static void CheckSpacedLiteralGuard(){
   int count=0;
   foreach(var pair in new[]{
     new[]{"输 入点击提交","点击提交"},new[]{"请 帮 我 录 入","继续"},new[]{"搜 一 下","保存"},
     new[]{"为 我 键 入","向下滚动"},new[]{"麻 烦 您 先 填 写","点它"},new[]{"追 加","发送"},
     new[]{"查 找","打开浏览器"},new[]{"写 入","启动记事本"},new[]{"把 选 区 改 成 发送","发送"},
     new[]{"搜 索","输入新内容"},new[]{"听 写","提交"},new[]{"请 您 填 入","删除"}})
   foreach(bool queued in new[]{true,false})
   foreach(bool uncertain in new[]{false,true})
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);input.Text="保留";busy=true;paused=false;pending=new Reply{action="fill"};indicated=new Reference();
     int finals=0;engine.ReadWindow=w=>null;
     WireVoice(engine,(word,final)=>{if(final)finals++;},ticks:()=>50);
     int stamp=engine.Revision;
     engine.Transcript(pair[0],false,stamp);
     if(!queued)LayoutPump(40);
     if(uncertain)engine.Uncertain(pair[1],stamp);else engine.Transcript(pair[1],true,stamp);
     LayoutPump(60);
     if(finals!=0||busy||pending!=null||indicated!=null||input.Text!="保留"||heardReview!=null||
        !status.Text.Contains("前后不一致")||bar.IsVisible||listener!=engine)
       throw new Exception("spaced literal "+pair[0]+" -> "+pair[1]+" queued="+queued+" uncertain="+uncertain+
         " delivered="+finals+" draft="+input.Text+" "+status.Text);
     Mute();count++;
   }
   foreach(var verb in new[]{"输 入","搜 索","麻 烦 你 帮 我 追 加","键 入"})
   foreach(string tail in new[]{"提 交","打 开 设 置","继 续","停止","暂停","输入 原 文 A B"})
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);input.Text="保留";engine.ReadWindow=w=>null;
     string delivered=null;
     WireVoice(engine,(word,final)=>{if(final)delivered=word;},ticks:()=>50);
     engine.Transcript(verb,false,engine.Revision);
     engine.Uncertain("",engine.Revision);LayoutPump(45);
     engine.SimulateBoundary();
     engine.Transcript(tail,true,engine.Revision);LayoutPump(55);
     bool allow=tail=="停止"||tail=="暂停"||tail.StartsWith("输入",StringComparison.Ordinal);
     if(delivered!=(allow?tail:null)||bar.IsVisible||busy||
        input.Text!="保留"+(tail.StartsWith("输入",StringComparison.Ordinal)?tail:""))
       throw new Exception("spaced split "+verb+" -> "+tail+" delivered="+delivered+" "+status.Text);
     Mute();count++;
   }
   input.Clear();
   Console.WriteLine("PASS "+count+" spaced literal rescoring and split commands, fresh dictation and controls preserved");
 }
 static void CheckLiteralRescore(){
   var pairs=new[]{
     new[]{"输入点击提交","点击提交"},new[]{"请帮我录入","继续"},new[]{"填入","第二个窗口"},
     new[]{"麻烦你先写入","粘贴"},new[]{"搜索保存","保存"},new[]{"请先追加","向下滚动"},
     new[]{"查找","输入这段话"},new[]{"为我键入","搜一下会议记录"},
     new[]{"把选区改成点击提交","点击提交"},new[]{"把选中文字替换为保存","保存"},
     new[]{"用百度搜索点击提交","点击提交"},new[]{"百度搜索应用","打开浏览器"},
     new[]{"用必应搜索天气","用百度搜索天气"},new[]{"用百度搜索","用浏览器搜索上海天气"},
     new[]{"用百度搜索天气不对改成上海","用百度搜索天气"},new[]{"上网搜索","填写原文"},
     new[]{"用百度搜索天气不对改成上海","用百度搜索天气不对改成北京"},
     new[]{"用百度搜索天气不对改成上海再改成北京","用百度搜索天气不对改成上海"}
   };
   foreach(var pair in pairs)foreach(bool queued in new[]{true,false}){
     using(var engine=Offline.PreviewOnlyEngine()){
       int finals=0;
       engine.ReadWindow=previous=>null;
       WireVoice(engine,(s,final)=>{if(final)finals++;});
       input.Text="草稿";busy=true;paused=false;pending=new Reply{action="fill"};indicated=new Reference();
       int stamp=engine.Revision;
       engine.Transcript(pair[0],false,stamp);
       if(!queued)LayoutPump(45);
       engine.Transcript(pair[1],false,stamp);
       engine.Transcript(pair[1],true,stamp);LayoutPump(65);
       Assert(finals==0&&listener==engine&&!busy&&pending==null&&indicated==null&&input.Text=="草稿"&&
         status.Text.Contains("听写或搜索指令前后不一致")&&!bar.IsVisible,"lost literal "+pair[0]+" "+queued);
       engine.SimulateBoundary();
       engine.Transcript("输入",false,engine.Revision);
       engine.Transcript("请帮我写入会议记录",true,engine.Revision);LayoutPump(65);
       Assert(finals==1&&input.Text=="草稿请帮我写入会议记录"&&!busy&&!bar.IsVisible,"fresh dictation "+pair[0]);
       Mute();
     }
   }
   foreach(var command in new[]{"停止","暂停","搜索会议","查找会议"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       string seen=null;
       engine.ReadWindow=previous=>null;
       WireVoice(engine,(s,final)=>{if(final)seen=s;});
       input.Text="草稿";busy=false;paused=false;
       engine.Transcript(command=="停止"||command=="暂停"?"用百度搜索天气":"先搜索",false,engine.Revision);
       engine.Transcript(command,true,engine.Revision);LayoutPump(65);
       Assert(seen==command&&!bar.IsVisible,"allow controls and unchanged intent "+command);
       Mute();
     }
   }
   Console.WriteLine("PASS "+(pairs.Length*2)+" queued/delivered literal conflicts, fresh dictation, search, pause and stop");
 }
 static void CheckSpokenFocus(){
   var previous=target;int process=pid;
   var origin=target=new IntPtr(712);pid=17;
   var wanted=new Shared{handle=new IntPtr(714),process=18,name="会议笔记"};
   var other=new IntPtr(799);
   try{
     foreach(string cause in new[]{"immediate","transition","late","denied","missing","other","bounce","stop","delay","stall"}){
       var handoff=new SpokenFocus(origin,wanted);
       long now=cause=="stall"?4000:0;
       int polls=0;
       Func<IntPtr> front=()=>{
         polls++;
         if(cause=="transition"&&now<80)return now==0?origin:IntPtr.Zero;
         if(cause=="late"&&now<320||cause=="denied")return origin;
         if(cause=="missing")return IntPtr.Zero;
         if(cause=="other")return other;
         if(cause=="bounce"&&now>0)return origin;
         return wanted.handle;
       };
       var outcome=handoff.Settle(front,()=>cause!="stop"||now==0,()=>now,ms=>{
         now+=cause=="delay"?900:ms;return Task.FromResult(0);
       }).GetAwaiter().GetResult();
       bool success=cause=="immediate"||cause=="transition"||cause=="late";
       Assert(outcome==(success?FocusResult.Arrived:cause=="denied"?FocusResult.Denied:FocusResult.Interrupted)&&
         (!success||polls>=2&&now>=40)&&
         (cause!="bounce"&&cause!="other"||!handoff.Accepts(wanted.handle)),"spoken focus "+cause);
     }
     var binding=new SpokenFocus(origin,wanted);
     Assert(binding.Captured(new SpeechWindow(origin,pid))&&binding.Captured(new SpeechWindow(wanted.handle,wanted.process))&&
       !binding.Captured(new SpeechWindow(wanted.handle,pid))&&!binding.Captured(new SpeechWindow(other,wanted.process)),
       "spoken focus binds source and destination process");
     foreach(var cause in new[]{"same","different","rescore","stop","pause"}){
       ResetSpeechState();busy=false;paused=false;input.Clear();status.Text="";
       const string clause="切换到会议笔记";
       var gate=new VoiceGate();
       var pendingSwitch=spokenNavigation=new SpokenNavigation(clause);
       spokenFocus=new SpokenFocus(origin,wanted);speechActing=true;
       pendingSwitch.call.Dispatch();
       if(cause=="stop"||cause=="pause"){
         SpeechEvent(gate,cause=="stop"?"停止":"暂停",false);
         Assert(!speechActing&&spokenFocus==null&&queuedFinal==null,"switch interrupted "+cause);
         continue;
       }
       if(cause=="rescore")SpeechEvent(gate,"切换到资料库然后向下滚动",false);
       string final=cause=="different"?"切换到资料库":clause;
       SpeechEvent(gate,final,true);
       Assert(speechActing&&queuedFinal==final&&pendingSwitch.revised==(cause!="same")&&!pendingSwitch.withdrawn,
         "switch holds final until settled "+cause);
       spoken.Add(clause);CompleteSpeechAction();
       Assert(!speechActing&&spokenFocus==null&&queuedFinal==null&&!busy&&input.Text==""&&status.Text.Contains(clause)&&
         status.Text.Contains("此前已执行")==(cause=="different"),"switch final consumed without replay "+cause);
     }
   }finally{ResetSpeechState();target=previous;pid=process;input.Clear();}
 }
 static void CheckSpokenNavigation(){
   Assert(SpeechFlightDelay(265,110,1)==220&&SpeechFlightDelay(530,110,0)==550&&
     SpeechFlightDelay(165,158,2)==220&&SpeechFlightDelay(265,265,1)==285,
     "short speech flights share stabilization, slow setting preserved");
   var previous=target;
   target=new IntPtr(911);
   foreach(var reason in new[]{"stable","shorter","direction","changedPrefix","button","queued","sent","stopped","pause","edited"}){
     ResetSpeechState();busy=false;paused=false;input.Clear();status.Text="";
     string clause=reason=="button"?"点击设置":"向下滚动";
     if(reason=="changedPrefix")spoken.Add("打开设置");
     var gate=new VoiceGate();
     var pendingSpeech=spokenNavigation=new SpokenNavigation(clause);
     speechActing=true;
     int count=0;
     using(var entered=new ManualResetEventSlim())
     using(var release=new ManualResetEventSlim()){
       var action=pendingSpeech.call.Run(()=>{
         if(reason=="sent"){pendingSpeech.call.Dispatch();Interlocked.Increment(ref count);}
         entered.Set();
         if(!release.Wait(5000))throw new TimeoutException("speech barrier");
         if(reason!="sent"){pendingSpeech.call.Dispatch();Interlocked.Increment(ref count);}
         return true;
       });
       try{
         if(!entered.Wait(2000))throw new TimeoutException("speech provider did not start");
         if(reason=="stable")SpeechEvent(gate,"向下滚动然后打开帮助",false);
         if(reason=="shorter")SpeechEvent(gate,"向下滚动",false);
         if(reason=="direction"){
           SpeechEvent(gate,"向上滚动然后打开帮助",false);
           SpeechEvent(gate,"向下滚动然后打开帮助",false);
         }
         if(reason=="changedPrefix")SpeechEvent(gate,"打开帮助然后向下滚动然后打开设置",false);
         if(reason=="button")SpeechEvent(gate,"点击帮助然后向下滚动",false);
         if(reason=="queued"||reason=="sent")SpeechEvent(gate,"向上滚动",true);
         if(reason=="stopped")SpeechEvent(gate,"停止",false);
         if(reason=="pause")SpeechEvent(gate,"暂停",false);
         if(reason=="edited")RecordInputChange();
       }finally{release.Set();}
       bool ran=false;
       try{ran=action.GetAwaiter().GetResult();}catch(OperationCanceledException){}
       bool expected=reason=="stable"||reason=="sent";
       Assert(ran==expected&&count==(expected?1:0),"pending spoken dispatch "+reason);
       if(reason=="queued"){
         // Hold a draft so the final can only append text in this hidden test.
         input.Text="草稿";CompleteSpeechAction();
         Assert(input.Text=="草稿向上滚动"&&queuedFinal==null&&!speechActing,"changed final delivered once");
       }
       if(reason=="sent"){
         spoken.Add(clause);CompleteSpeechAction();
         Assert(!busy&&!speechActing&&queuedFinal==null&&status.Text.Contains("此前已执行")&&
           status.Text.Contains(clause),"changed final never repeats dispatched clause");
       }
       if(reason=="direction"||reason=="shorter"||reason=="changedPrefix"||reason=="button"){
         CompleteSpeechAction();
         Assert(waitSpeechFinal&&spokenNavigation==null&&!speechActing&&clauseInFlight==null,
           "withdrawal waits for scored final "+reason);
       }
     }
   }
   ResetSpeechState();input.Clear();target=previous;
 }
 static void CheckProducerWindow(){
   const int start=Int32.MaxValue-200;
   foreach(int ms in new[]{10,20,50})foreach(bool confirmed in new[]{false,true}){
     using(var engine=Offline.PreviewOnlyEngine())
     using(var release=new ManualResetEventSlim()){
       var original=new SpeechWindow(new IntPtr(141),11);
       var replacement=new SpeechWindow(new IntPtr(142),12);
       int probes=0,expected=confirmed?100/ms:1,token=seq;
       bool guarded=false,retired=false;
       engine.LatestWindow=original;
       engine.ReadWindow=old=>{
         if(++probes==expected){
           guarded=!CanCommit(token)&&PossibleOnset()!=confirmed&&SpeechNotice.Waiting()==confirmed;
           engine.Interrupt(true);
           retired=CanCommit(token);
           return replacement;
         }
         return old;
       };
       WireVoice(engine);
       using(var queue=new Offline.CaptureQueue(engine,()=>{
         if(!release.Wait(5000))throw new TimeoutException("mock window probe barrier");
       },()=>start)){
         try{
           var loud=new byte[ms*32];
           for(int i=1;i<loud.Length;i+=2)loud[i]=8;
           for(int i=0;i<expected;i++)queue.Accept(loud);
         }finally{engine.Interrupt(true);release.Set();}
       }
       LayoutPump(25);
       Assert(guarded&&retired&&probes==expected&&engine.LatestWindow==original&&!engine.OnsetQueued,
         "guard before window probe, retired window ignored packetMs="+ms+" confirmed="+confirmed);
       Mute();
     }
   }
   foreach(int wait in new[]{799,800,3200,3201,11115})foreach(bool inside in new[]{false,true}){
     int now=start,failed=0,alerts=0,decoded=0;
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=w=>{if(inside)now=unchecked(start+wait);return null;};
       engine.Failed=e=>failed++;
       engine.CaptureSignal=backlog=>{if(backlog)alerts++;};
       using(var queue=new Offline.CaptureQueue(engine,()=>{decoded++;engine.Interrupt();},()=>now)){
         if(!inside)now=unchecked(start+wait);
         var packet=queue.Rent(1600);packet[0]=123;
         try{queue.AcceptOwned(packet,now);}
         catch(InvalidOperationException e){if(wait<=3200||!e.Message.Contains("采集中断"))throw;}
         if(wait>3200&&packet.Any(x=>x!=0))throw new Exception("lost capture retained audio");
       }
       bool lost=wait>3200;
       Assert(engine.Stopped==lost&&failed==(lost?1:0)&&decoded==(lost?0:1)&&alerts==(wait>=800&&!lost?1:0),
         "unpolled producer waitMs="+wait+" inProbe="+inside+" alerts="+alerts+" decoded="+decoded+" failed="+failed);
     }
   }
 }
 public static void CheckCaptureGap(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;
   CheckSpokenNavigation();
   CheckSpokenFocus();
   CheckProducerWindow();
   CheckCaptureTimeline();
   CheckCaptureAge(799,0);CheckCaptureAge(800,150);CheckCaptureAge(800,151);CheckCaptureAge(11115,5292);
   const int start=int.MaxValue-300;
   int now=start;
   using(var engine=new Offline())
   using(var queue=new Offline.CaptureQueue(engine,null,()=>now)){
     engine.Stop();
     Assert(!queue.PrepareDevice()&&queue.ProcessedFrames==0,"stop before device start");
   }
   foreach(int gap in new[]{3201,3213,5557}){
     now=start-5000;
     using(var engine=new Offline())
     using(var queue=new Offline.CaptureQueue(engine,null,()=>now)){
       now=start;
       Assert(queue.PrepareDevice(),"worker ready after slow startup");
       int errors=0,signals=0;
       input.Text="草稿";pending=new Reply{action="click"};busy=true;paused=false;indicated=new Reference();
       WireVoice(engine);
       engine.Failed+=e=>errors++;
       engine.CaptureSignal+=b=>{if(b)signals++;};
       now=unchecked(start+799);queue.CheckDevice();
       Assert(!engine.CatchingUp&&signals==0,"no early gap "+gap);
       try{queue.PrepareDevice();throw new Exception("duplicate preparation reset gap");}
       catch(InvalidOperationException e){if(!e.Message.Contains("已准备"))throw;}
       now=unchecked(start+800);queue.CheckDevice();queue.CheckDevice();LayoutPump(50);
       Assert(engine.CatchingUp&&signals==1&&busy&&paused&&pending==null&&listener==engine,"missing audio pauses once "+gap);
       now=unchecked(start+3200);queue.AcceptPacket(new byte[0],now);
       Assert(!engine.Stopped&&signals==1&&errors==0,"empty buffer cannot reset clock "+gap);
       engine.Transcript("过期内容",true,engine.Revision);
       now=unchecked(start+gap);
       try{
         if(gap==3201)queue.CheckDevice();
         else if(gap==3213)queue.AcceptPacket(new byte[0],now);
         else queue.AcceptPacket(new byte[1600],start);
         throw new Exception("missing device did not fail");
       }catch(InvalidOperationException e){if(!e.Message.Contains("采集中断"))throw;}
       queue.CheckDevice();LayoutPump(80);
       Assert(engine.Stopped&&errors==1&&listener==null&&!busy&&!paused&&pending==null&&indicated==null&&
         input.Text=="草稿"&&status.Text.Contains("采集中断"),"capture loss ends task and keeps draft "+gap);
     }
   }
   // Interrupt the current generation in the mock worker before Feed
   // would need a recognizer. No native model or audio device is loaded.
   now=start;
   using(var engine=new Offline())
   using(var queue=new Offline.CaptureQueue(engine,()=>engine.Interrupt(),()=>Volatile.Read(ref now))){
     int alerts=0;
     engine.CaptureSignal=b=>{if(b)alerts++;};
     for(int i=1;i<=80;i++){
       now=unchecked(start+50*i);
       queue.AcceptPacket(new byte[1600],now);
       if(!SpinWait.SpinUntil(()=>queue.ProcessedFrames==i,2000))throw new TimeoutException("mock silent packet");
       queue.CheckDevice();
     }
     Assert(alerts==0&&!engine.Stopped,"four seconds of silent PCM is a live stream");
     now=unchecked(now+801);queue.CheckDevice();
     if(!engine.CatchingUp||alerts!=1)throw new Exception("missing recovery alert");
     queue.AcceptPacket(new byte[1600],now);
     if(!SpinWait.SpinUntil(()=>queue.ProcessedFrames==81,2000))throw new TimeoutException("mock recovery");
     Assert(!engine.CatchingUp&&!engine.Stopped&&alerts==1,"fresh audio recovers below hard deadline");
   }
   foreach(var cause in new[]{"healthy","lost","pause","backlog","boundary","replace"}){
     now=start;
     using(var engine=new Offline())
     using(var other=new Offline())
     using(var queue=new Offline.CaptureQueue(engine,null,()=>now)){
       WireVoice(engine);
       busy=paused=false;input.Text="草稿";speechActing=true;
       var source=new SpeechSource(engine);
       SpeechEvent(new VoiceGate(),"追加",true);
       if(queuedFinal!="追加"||!source.Current)throw new Exception("missing queued speech");
       if(cause=="lost"){
         now=unchecked(start+5557);
         try{queue.CheckDevice();throw new Exception("missed hard failure");}
         catch(InvalidOperationException e){if(!e.Message.Contains("采集中断"))throw;}
       }
       if(cause=="pause"){now=unchecked(start+800);queue.CheckDevice();}
       if(cause=="backlog"){engine.BeginBacklog();engine.CatchingUp=false;}
       if(cause=="boundary")engine.SimulateBoundary();
       if(cause=="replace")WireVoice(other);
       bool healthy=cause=="healthy";
       Assert(source.Current==healthy,"pre-dispatch speech validity "+cause);
       CompleteSpeechAction();
       Assert(input.Text==(healthy?"草稿追加":"草稿")&&!speechActing&&queuedFinal==null,"deferred final "+cause);
       LayoutPump(60);
       if(cause=="lost"&&(listener!=null||!status.Text.Contains("采集中断")))throw new Exception("device failure not surfaced");
       if(cause=="replace"&&listener!=other)throw new Exception("new listener cancelled");
       Mute();
     }
   }
   foreach(bool replace in new[]{false,true}){
     using(var engine=Offline.PreviewOnlyEngine())
     using(var next=Offline.PreviewOnlyEngine())
     using(var notified=new ManualResetEventSlim()){
       int errors=0,stamp=engine.Revision;
       var fault=new TimeoutException("模拟解码超时");
       busy=true;paused=false;input.Text="草稿";pending=new Reply{action="click"};indicated=new Reference();
       engine.ReadWindow=previous=>null;
       WireVoice(engine);
       engine.Failed+=e=>{if(e==fault)Interlocked.Increment(ref errors);notified.Set();};
       var source=new SpeechSource(engine);
       engine.Transcript("追加",true,stamp);
       var queue=new Offline.CaptureQueue(engine,()=>{throw fault;});
       try{
         queue.Accept(new byte[1600]);
         // No producer polling, dispatcher pump or queue disposal until
         // the fault has retired every outstanding speech callback.
         Assert(notified.Wait(3000)&&engine.Stopped&&engine.Revision==stamp+1&&!source.Current&&errors==1,
           "decoder fault immediately invalidates utterance "+replace);
         if(replace){
           Mute();WireVoice(next);status.Text="新会话";
         }
         LayoutPump(60);
         Assert(input.Text=="草稿"&&(replace?
           listener==next&&!next.Stopped&&busy&&pending!=null&&status.Text=="新会话":
           listener==null&&!busy&&pending==null&&indicated==null&&status.Text.Contains("模拟解码超时")),
           "fault and stale final stay in their original session "+replace);
       }finally{
         try{queue.Dispose();throw new Exception("lost queue fault");}
         catch(TimeoutException e){if(e!=fault)throw;}
         Mute();busy=false;pending=null;indicated=null;
       }
       try{queue.CheckWorker();throw new Exception("lost worker fault");}
       catch(TimeoutException e){if(e!=fault||errors!=1)throw;}
     }
   }
   Console.WriteLine("PASS worker failure without producer poll, queued final revoked and replacement listener retained");
   Assert(!bar.IsVisible,"gap checks stayed hidden");
 }
 public static void CheckRejectedStop(string xaml){
   Offline.CheckStopPartials();
   using(var engine=new Offline()){
     string final=null;
     int rejected=0,emitted=0;
     engine.RejectedStop=stamp=>rejected++;
     engine.Transcript=(word,done,stamp)=>{
       if(!done||SpokenControl(word)!="stop")throw new Exception("non-stop rescore published");
       final=word;emitted++;
     };
     foreach(var word in new[]{"","娘子","暂停","继续","关闭麦克风","点击提交","点击停止","输入停止","“停止”","不要点它","停止播放"}){
       int count=rejected;
       engine.FinishStop(word,engine.Revision);
       if(rejected!=count+1||emitted!=0)throw new Exception("missing rejection "+word);
     }
     Assert(rejected==11,"eleven competing or empty finals each report one rejection and no transcript");
     foreach(var word in new[]{"停止","停下","停滞","停","取消","停止任务","马上停止"}){
       int count=emitted;
       engine.FinishStop(word,engine.Revision);
       if(emitted!=count+1||final!=(word=="停下"||word=="停滞"?"停止":word))throw new Exception("lost stop "+word);
     }
     Assert(emitted==7&&rejected==11,"only standalone stop controls close with a stop transcript");
     int stale=engine.Revision;
     engine.Interrupt();
     engine.FinishStop("停止",stale);engine.FinishStop("继续",stale);
     engine.Stop();engine.FinishStop("停止",engine.Revision);engine.FinishStop("关闭麦克风",engine.Revision);
     Assert(emitted==7&&rejected==11,"interrupted and stopped decoders publish neither confirmation nor rejection");
   }
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;
   CheckMotionReceipts();
   CheckRejectedStopTail();
   foreach(string partial in new[]{"停止","停下","取消"})
   foreach(string rescore in new[]{"停止","取消","娘子","继续","点击提交",""}){
     using(var engine=new Offline())
     using(var output=new StringWriter()){
       int controls=0;
       WireVoice(engine,(word,final)=>{
         if(SpokenControl(word)!="stop")throw new Exception("rescored action reached controller");
         controls++;
       });
       indicated=new Reference();pending=new Reply{action="fill"};
       busy=true;paused=false;input.Text="草稿";status.Text="等待确认";
       var writer=Console.Out;
       try{
         Console.SetOut(output);
         engine.CaptureSignal(false);
         engine.Transcript(partial,false,engine.Revision);
         engine.FinishStop(rescore,engine.Revision);
         engine.SimulateBoundary();
         LayoutPump(70);
       }finally{Console.SetOut(writer);}
       int aborts=output.ToString().Split(new[]{"\"cancel\":true"},StringSplitOptions.None).Length-1;
       Assert(aborts==1&&!busy&&!paused&&pending==null&&indicated==null&&status.Text=="已停止"&&input.Text=="草稿"&&
         controls==(ExactStop(rescore)?2:1),"stop partial and rescore release once, draft intact ["+partial+" -> "+rescore+"]");
       Mute();
     }
   }
   foreach(bool empty in new[]{true,false})
   foreach(var change in new[]{"boundary","same","interrupt","request","listener"}){
     using(var engine=new Offline())
     using(var other=new Offline())
     using(var output=new StringWriter()){
       int observed=0;
       WireVoice(engine,(s,f)=>observed++);
       var mark=indicated=new Reference();
       var action=pending=new Reply{action="click"};
       busy=true;paused=false;input.Text="草稿";status.Text="等待确认";
       var writer=Console.Out;
       try{
         Console.SetOut(output);
         engine.CaptureSignal(false);
         engine.Transcript("娘子",false,engine.Revision);
         if(empty)engine.Uncertain("",engine.Revision);
         else engine.RejectStop(engine.Revision);
         if(change=="boundary")engine.SimulateBoundary();
         if(change=="request")requestGeneration++;
         if(change=="listener"){Mute();WireVoice(other);}
         if(change=="interrupt")engine.Interrupt(true);
         LayoutPump(80);
       }finally{Console.SetOut(writer);}
       int aborts=output.ToString().Split(new[]{"\"cancel\":true"},StringSplitOptions.None).Length-1;
       string cause=empty?"empty final":"stop conflict";
       Console.WriteLine("cause="+cause+" mode="+change+" cancels="+aborts+" busy="+busy+" pending="+(pending!=null)+" paused="+paused+" mark="+(indicated!=null));
       if(change=="same"||change=="boundary"){
         Assert(!busy&&!paused&&pending==null&&indicated==null&&aborts==1&&status.Text.StartsWith(empty?"语音未确认":"停止口令未确认")&&
           input.Text=="草稿"&&observed==0&&listener==engine&&!engine.Stopped,cause+" cancels once with draft intact "+change);
         engine.SimulateBoundary();
         engine.Transcript("新内容",true,engine.Revision);LayoutPump(60);
         Assert(input.Text=="草稿新内容"&&observed==1,"fresh dictation after "+cause+" "+change);
       }else{
         Assert(busy&&!paused&&pending==action&&aborts==0&&indicated==mark&&status.Text=="等待确认"&&
           input.Text=="草稿"&&observed==0,"old "+cause+" ignored after "+change);
       }
       busy=false;paused=false;pending=null;indicated=null;Mute();
     }
   }
   Assert(!bar.IsVisible,"conflict checks remained hidden");
 }
 public static void CheckQueuedControls(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;
   // Exercise only the approval decision. Never send input to an application.
   var auto=(System.Windows.Controls.CheckBox)bar.FindName("auto");
   var oldAuto=auto.IsChecked;
   auto.IsChecked=true;Panel("controls",false);busy=true;paused=false;
   int approved=0;
   var press=new ReviewGesture(Btn("approve"),()=>approved++);
   Panel("controls",true);
   foreach(var cause in new[]{"action","text","id","window","seq","request","replace","pointer","box","end","pending","consent",
       "pin","target","process","mode","prompt","input","hidden","paused","lost","unmatched"}){
     var proposed=pending=new Reply{action="drag",id=9,window=2,box=new[]{0,1},end=new[]{2,3}};
     var handle=target;int proc=pid;string label=status.Text;
     var pointer=(System.Windows.Controls.CheckBox)bar.FindName("systemDrag");
     press.Begin(PressKey.None);
     switch(cause){
       case "action":proposed.action="click";break;
       case "text":proposed.text="不同值";break;
       case "id":proposed.id++;break;
       case "window":proposed.window++;break;
       case "seq":seq++;break;
       case "request":requestGeneration++;break;
       case "replace":pending=new Reply{action="drag",id=9,window=2,box=new[]{0,1},end=new[]{2,3}};break;
       case "pointer":proposed.requiresPointer=true;break;
       case "box":proposed.box[0]++;break;
       case "end":proposed.end[0]++;break;
       case "pending":pending=null;break;
       case "consent":pointer.IsChecked=true;break;
       case "pin":pinned=false;break;
       case "target":target=new IntPtr(123);break;
       case "process":pid++;break;
       case "mode":Combo("vision").SelectedIndex=1;break;
       case "prompt":status.Text="新预览";break;
       case "input":input.Text="新草稿";break;
       case "hidden":Panel("controls",false);break;
       case "paused":paused=true;break;
       case "lost":press.Lost(PressKey.None);break;
     }
     press.Release(cause=="unmatched"?PressKey.Space:PressKey.None);press.Invoke();
     Assert(approved==0,"held approval invalidation "+cause);
     pointer.IsChecked=false;Panel("controls",true);paused=false;input.Clear();status.Text=label;
     pinned=true;target=handle;pid=proc;Combo("vision").SelectedIndex=0;
   }
   var release=new ReviewGesture(Btn("approve"),()=>approved++,confirmOnRelease:true);
   release.FinishEnter(true);
   release.Begin(PressKey.Enter);release.Invoke();
   Assert(approved==0,"no confirmation on unmatched release or Enter down");
   release.FinishEnter(false);
   release.Begin(PressKey.Enter);release.Lost(PressKey.Enter);release.FinishEnter(true);
   Assert(approved==0,"lost focus or modified Enter rejected");
   release=new ReviewGesture(Btn("approve"),()=>approved++,confirmOnRelease:true);
   release.Begin(PressKey.Enter);pending.id++;release.FinishEnter(true);
   Assert(approved==0,"changed preview during Enter rejected");
   release.Begin(PressKey.Enter);release.FinishEnter(true);release.FinishEnter(true);
   Assert(approved==1,"one approval on matching Enter release");
   release.Invoke();
   Assert(approved==2,"direct accessible approval remains available");
   approved=0;
   press.Begin(PressKey.Enter);press.Invoke();press.Invoke();
   Assert(approved==2,"fresh Enter and direct accessible invoke");
   using(var capture=Offline.PreviewOnlyEngine()){
     capture.ReadWindow=old=>null;WireVoice(capture);
     press.Begin(PressKey.Space);
     release.Begin(PressKey.Enter);
     capture.CaptureSignal(false);
     release.FinishEnter(true);
     Assert(approved==2,"queued speech cancels Enter release");
     press.Release(PressKey.Space);press.Invoke();
     press.Begin(PressKey.None);press.Release(PressKey.None);press.Invoke();
     Assert(approved==2&&capture.OnsetQueued,"approval while capture signal is queued");
     LayoutPump(45);
     Assert(!capture.OnsetQueued&&paused,"capture signal did not drain");
     press.Begin(PressKey.Space);capture.Transcript("停止",false,capture.Revision);
     press.Release(PressKey.Space);press.Invoke();LayoutPump(45);
     Assert(approved==2&&!busy,"held approval raced a partial stop");
     Mute();
   }
   Console.WriteLine("PASS 22 stale gesture cases, queued onset before and after press, partial stop, direct invoke and Enter");
   Panel("controls",false);busy=true;paused=false;
   foreach(var kind in new[]{"key","selection","fill","drag","layout","range","drop","right","double","click","switch","scroll"}){
     var proposal=pending=new Reply{action=kind,id=9,window=2};
     bool navigation=kind=="click"||kind=="switch"||kind=="scroll";
     var same=CaptureNavigation(seq);
     Assert(same()==navigation&&CanApprovePreview(proposal,true,null,true,true)&&
       !CanApprovePreview(proposal,true,null,false,true)&&!CanApprovePreview(proposal,false,null,true,true)&&
       !CanApprovePreview(proposal,false,proposal,true,true)&&!CanApprovePreview(proposal,false,proposal,false,false)&&
       CanApprovePreview(proposal,false,proposal,false,true)==navigation,"preview authority "+kind);
     if(!navigation)continue;
     auto.IsChecked=false;Assert(!same(),"disabled during preview "+kind);auto.IsChecked=true;
     Panel("controls",true);Assert(!same(),"confirmation cannot be consumed by a timer "+kind);Panel("controls",false);
     proposal.id++;Assert(!same(),"changed preview target "+kind);proposal.id--;
     proposal.text="up";Assert(!same(),"changed preview value "+kind);proposal.text=null;
     proposal.window++;Assert(!same(),"changed preview window "+kind);proposal.window--;
     proposal.action="key";Assert(!same(),"changed preview operation "+kind);proposal.action=kind;
     var before=target;target=new IntPtr(731);Assert(!same(),"changed application "+kind);target=before;
     pending=new Reply{action=kind,id=9,window=2};
     Assert(!same()&&!CanApprovePreview(pending,false,proposal,false,true),"new request with same fields "+kind);
     pending=proposal;paused=true;Assert(!same(),"paused preview "+kind);paused=false;
     proposal.validVoiceMark=()=>true;
     Assert(!same()&&!CanApprovePreview(proposal,false,proposal,false,true),"spoken reference requires manual approval "+kind);
     proposal.validVoiceMark=null;seq++;Assert(!same(),"old sequence "+kind);
   }
   auto.IsChecked=oldAuto;pending=null;busy=false;
   using(var engine=new Offline()){
     int ticks=int.MaxValue-70;
     WireVoice(engine,ticks:()=>ticks);
     input.Text="草稿";busy=true;paused=false;pending=new Reply{action="fill"};indicated=new Reference();
     engine.CaptureSignal(false);
     engine.Transcript("停止",true,engine.Revision);
     engine.SimulateBoundary();
     ticks=unchecked(ticks+1000);
     LayoutPump(75);
     Console.WriteLine("queued stop busy="+busy+" paused="+paused+" pending="+(pending!=null)+" mark="+(indicated!=null));
     Assert(!busy&&!paused&&pending==null&&indicated==null&&input.Text=="草稿"&&status.Text=="已停止",
       "stop survived natural segment advance after capture pause");
     Mute();
   }
   foreach(string word in new[]{"停止","取消","不要提交","打开设置然后停止","不对改成不要点击提交","别再点它","暂停","关闭麦克风"}){
     using(var engine=new Offline()){
       int ticks=0,observed=0;
       WireVoice(engine,(s,f)=>observed++,ticks:()=>ticks);
       pending=new Reply{action="fill"};busy=true;paused=false;
       engine.BeginBacklog();
       engine.Transcript(word,word!="不要提交",engine.Revision);
       engine.SimulateBoundary();engine.SimulateBoundary();
       engine.CatchingUp=false;ticks=5292;
       LayoutPump(60);
       bool held=word=="暂停"||word=="关闭麦克风";
       Assert(observed==1&&pending==null&&busy==held&&paused==held&&input.Text=="草稿"&&
         (word=="关闭麦克风"?listener==null:listener==engine)&&
         (held||status.Text=="已停止"),"control through backlog and two boundaries "+word);
       Mute();busy=paused=false;
     }
   }
   using(var engine=new Offline()){
     int observed=0;
     WireVoice(engine,(s,f)=>observed++);
     int old=engine.Revision;
     foreach(string text in new[]{"继续","打开设置","输入“停止”","不对改成点第三个","第二个窗口","新文字"})
       engine.Transcript(text,true,old);
     engine.Transcript("关闭麦克风",false,old);
     engine.SimulateBoundary();
     engine.Transcript("停止",true,old);
     LayoutPump(60);
     Assert(observed==0&&listener==engine&&input.Text=="草稿","old actions, resume, correction, partial mute and late post rejected");
     engine.Transcript("新内容",true,engine.Revision);
     LayoutPump(60);
     Assert(observed==1&&input.Text=="草稿新内容","fresh phrase accepted once after old callbacks");
     Mute();
   }
   foreach(string change in new[]{"interrupt","request","listener"}){
     using(var engine=new Offline())
     using(var next=new Offline()){
       WireVoice(engine);
       engine.CaptureSignal(false);
       engine.Transcript("停止",true,engine.Revision);
       engine.SimulateBoundary();
       engine.Uncertain("旧内容",engine.Revision);
       engine.DelayedReview(engine.Revision);
       if(change=="interrupt")engine.Interrupt(true);
       if(change=="request")requestGeneration++;
       if(change=="listener"){Mute();WireVoice(next);}
       var fresh=pending=new Reply{action="fill"};
       busy=true;paused=false;status.Text="等待确认";input.Text="新草稿";
       LayoutPump(70);
       Assert(pending==fresh&&busy&&!paused&&status.Text=="等待确认"&&input.Text=="新草稿",
         "stale onset and control cannot affect new work after "+change);
       pending=null;busy=false;Mute();
     }
   }
   foreach(bool onset in new[]{false,true}){
     using(var engine=new Offline())
     using(var output=new StringWriter()){
       var original=Console.Out;
       WireVoice(engine);
       input.Text="草稿";pending=new Reply{action="fill"};busy=true;paused=false;
       int start=seq;
       try{
         Console.SetOut(output);
         if(onset)engine.CaptureSignal(false);
         engine.Transcript("停",false,engine.Revision);
         engine.Transcript("停止",false,engine.Revision);
         engine.Transcript("停止",true,engine.Revision);
         LayoutPump(80);
       }finally{Console.SetOut(original);}
       int cancels=output.ToString().Split(new[]{"\"cancel\":true"},StringSplitOptions.None).Length-1;
       Assert(cancels==1&&seq==start+(onset?2:1)&&!busy&&pending==null&&status.Text=="已停止"&&input.Text=="草稿",
         "single host cancel across partials and final onset="+onset+" cancels="+cancels);
       Mute();
     }
   }
   using(var output=new StringWriter()){
     var original=Console.Out;
     try{
       Console.SetOut(output);
       busy=true;paused=false;Pause();seq++;Stop(false);
     }finally{Console.SetOut(original);}
     Assert(output.ToString().Split(new[]{"\"cancel\":true"},StringSplitOptions.None).Length==3,
       "a newer operation after pause still receives its own cancellation");
   }
   Assert(!bar.IsVisible,"queued control checks remained hidden");
 }
 public static void CheckDropGate(){
   foreach(bool ole in new[]{false,true})
   foreach(int age in new[]{-1,0,399,400,1600}){
     int start=int.MaxValue-20;
     var held=new Transfer();
     if(age>=0)held.fileCheckStarted=start;
     Func<bool> send=()=>held.DispatchVerified(unchecked(start+age));
     bool sent=ole?new OleRelease().Query(false,true,250,()=>true,()=>Task.FromResult(true),send)==DropDecision.Drop:send();
     Assert(sent==(age>=0&&age<400)&&held.dispatched==sent&&!send(),"file verification age="+age+" ole="+ole);
   }
   int wakes=0,ups=0;
   using(var signal=new OleWake(up=>{wakes++;if(up)ups++;})){
     signal.Tick(159);signal.Tick(160);
     signal.Dispose();
     for(int i=0;i<1000;i++)signal.Tick(250+i);
     Assert(wakes==2&&ups==1,"closed OLE wake gate ignores 1000 delayed ticks");
   }
   string recipient;
   const string first=@"D:\到货资料\已送到 A.png",second=@"D:\发票\拖到这里.pdf";
   foreach(string command in new[]{
     "把「"+first+"」“"+second+"”拖到「签到，然后归档」",
     "请帮我将『"+first+"』 ‘"+second+"’投放到“签到，然后归档”",
     "拖放文件 \""+first+"\" \""+second+"\" 到 签到，然后归档"}){
     var names=ParseDrop(command,out recipient);
     Assert(DropRequest(command)&&!FileQuery.Intent(command)&&names!=null&&names.SequenceEqual(new[]{first,second})&&
       recipient=="签到，然后归档","quoted file group and destination kept intact "+command[0]);
   }
   foreach(string command in new[]{"拖放文件 "+first+" 到 签到表","把"+first+"拖到签到表","把文件「"+first+"」投放到签到表"}){
     var names=ParseDrop(command,out recipient);
     Assert(DropRequest(command)&&names!=null&&names.Length==1&&names[0]==first&&recipient=="签到表",
       "embedded separator in direct path "+command[0]);
   }
   Assert(ParseDrop("把选中的文件拖到会议笔记",out recipient)==null&&recipient=="会议笔记",
     "Explorer selection remains distinct from a rejected path");
   foreach(string invalid in new[]{@"拖放文件 D:\到货.txt到签到表",@"把「D:\图.png拖到收件箱",
     @"把“D:\图.png」拖到收件箱",@"拖放文件 D:\a.txt 到 ",@"把「D:\..\x」拖到笔记",
     @"拖放文件 D:\a.png 到 「收件箱",@"把「D:\a.png」其他文字拖到笔记"}){
     ParseDrop(invalid,out recipient);
     if(recipient!=null)throw new Exception("ambiguous direct file accepted "+invalid);
   }
   Assert(true,"ambiguous paths and unmatched quotes rejected before file access");
   var job=new Transfer{preview=new Reply{action="drop"}};
   var box=job.client=new Box{right=803,bottom=601};
   var center=DropCenter(box);
   var screen=job.destination=new POINT{x=-1920+8+center.x,y=-130+31+center.y};
   var shifted=screen;shifted.y++;
   var resized=box;resized.right--;
   Assert(center.x==401&&center.y==300&&screen.x==-1511&&screen.y==201&&
     SameDropSite(job,box,screen)&&!SameDropSite(job,box,shifted)&&!SameDropSite(job,resized,screen),
     "same client pixel for cursor and payload, one-pixel move or resize cancels");
   foreach(var bad in new[]{new Box(),new Box{right=-2,bottom=3},new Box{right=2,bottom=1,left=1}}){
     try{DropCenter(bad);throw new Exception("bad client");}catch(Exception ex){if(!ex.Message.Contains("投放区域"))throw;}
   }
   Assert(true,"empty or invalid drop client rejected");
   foreach(double factor in new[]{1.0,1.25,1.5,2.0}){
     var scale=System.Windows.Media.Matrix.Identity;
     scale.Scale(1/factor,1/factor);
     var tip=new System.Windows.Point(screen.x/factor,screen.y/factor);
     var miss=tip;miss.X+=1.1;
     var changed=scale;changed.Scale(1.25,1.25);
     try{DropArrived(screen,scale,changed,tip);throw new Exception("DPI change ignored");}
     catch(OperationCanceledException){}
     Assert(DropArrived(screen,scale,scale,tip)&&!DropArrived(screen,scale,scale,miss),
       "drop arrival and scale guard factor="+factor);
   }
   int savedSpeed=opt.speed;
   try{
     foreach(int speed in new[]{0,1,2}){
       opt.speed=speed;
       foreach(string action in new[]{"click","scroll","switch","fill","key","drop","drag","range","right","double"}){
         bool eligible=speed!=0&&(action=="click"||action=="scroll");
         if(PreviewFlight(speed,action,false)!=eligible||PreviewFlight(speed,action,true))
           throw new Exception("Unexpected preview flight "+action);
       }
       Assert(Delay>ActionFlight+30,"preview covers flight, speed="+speed+" preview="+Delay+
         " sequential="+(Delay+ActionFlight+30)+" eligible="+PreviewFlight(speed,"click",false));
       Assert(FlightTime(4096,3,265)==new[]{530,390,165}[speed]&&FlightTime(25,100,265)==120&&
         FlightTime(4096,0,ActionFlight)==new[]{530,265,165}[speed]&&FlightTime(10,0,1400)==1400,
         "long and short file flights, plain and preview speed="+speed);
     }
   }finally{opt.speed=savedSpeed;}
   Assert(ApproveDrop(job,job.preview,true,true)&&!ApproveDrop(job,job.preview,false,true)&&
     !ApproveDrop(job,job.preview,true,false)&&!ApproveDrop(job,new Reply{action="drop"},true,true)&&
     !ApproveDrop(new Transfer(),job.preview,true,true)&&!ApproveDrop(null,job.preview,true,true),
     "only manual approval for this exact visible drop preview");
   var expiry=new Transfer{created=Int32.MaxValue-500};
   Assert(expiry.Current(unchecked(expiry.created+59999))&&!expiry.Current(unchecked(expiry.created+60000)),
     "direct preview expires across tick wrap");
   var old=listener;
   using(var engine=Offline.PreviewOnlyEngine()){
     try{
       listener=engine;
       foreach(string reason in new[]{"voice","request","edit","pin","time","backlog","listener"}){
         var held=new Transfer{preview=new Reply{action="drop"}};
         if(!ApproveDrop(held,held.preview,true,true))throw new Exception("missing valid approval");
         if(reason=="voice")engine.HeardInput();
         if(reason=="request")requestGeneration++;
         if(reason=="edit")RecordInputChange();
         if(reason=="pin")pinned=!pinned;
         if(reason=="time")held.created=unchecked(Environment.TickCount-60000);
         if(reason=="backlog")engine.CatchingUp=true;
         if(reason=="listener")listener=null;
         if(ApproveDrop(held,held.preview,true,true))throw new Exception("stale file approval "+reason);
         listener=engine;engine.CatchingUp=false;
         if(reason=="pin")pinned=!pinned;
       }
     }finally{listener=old;}
   }
   Assert(true,"7 invalidations before manual file consent");
   Assert(PlainDropPath(@"D:\资料\年终 报告.pdf")&&
     new[]{null,"",@"\\server\share\a",@"D:\..\a",@"D:\项目.\a",@"D:\a \b",@"D:\\a",@"D:\a:stream",
       "D:\\a\u202eb.pdf","D:\\a\u2028b.txt","D:\\a\n"}.All(s=>!PlainDropPath(s)),"reject ambiguous paths before filesystem access");
   int caller=Thread.CurrentThread.ManagedThreadId;
   int reads=0;
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     int ticket=++seq;
     var read=ReadDropInfo(ticket,check=>{
       if(Thread.CurrentThread.ManagedThreadId==caller||Thread.CurrentThread.GetApartmentState()!=ApartmentState.STA)
         throw new Exception("selection did not move to a separate STA");
       Interlocked.Increment(ref reads);entered.Set();
       if(!release.Wait(4000))throw new TimeoutException("selection barrier");
       check();Interlocked.Increment(ref reads);
       return new[]{"old"};
     });
     try{
       if(!entered.Wait(1500))throw new TimeoutException("selection reader");
       Assert(!read.IsCompleted&&reads==1,"blocked STA provider leaves caller available");
       try{ReadDropInfo(ticket,()=>++reads).GetAwaiter().GetResult();throw new Exception("overlapping reader");}
       catch(InvalidOperationException e){if(!e.Message.Contains("尚未返回"))throw;}
       seq++;
     }finally{release.Set();}
     try{read.GetAwaiter().GetResult();throw new Exception("stale selection returned");}
     catch(OperationCanceledException){}
     Assert(reads==1,"concurrent and cancelled reads cannot replace the preview");
   }
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     var read=ReadDropInfo<int>(seq,check=>{
       entered.Set();
       if(!release.Wait(4000))throw new TimeoutException("timeout barrier");
       check();Interlocked.Increment(ref reads);
       throw new IOException("late shell failure");
     },200);
     try{
       if(!entered.Wait(1500))throw new TimeoutException("timeout reader");
       try{read.GetAwaiter().GetResult();throw new Exception("hung reader succeeded");}
       catch(TimeoutException e){if(!e.Message.Contains("文件核对超时"))throw;}
       Assert(dropReader.CurrentCount==0,"timeout keeps the reader occupied until actual return");
     }finally{release.Set();}
     if(!SpinWait.SpinUntil(()=>dropReader.CurrentCount==1,2000))throw new TimeoutException("reader not released");
   }
   Assert(reads==1&&ReadDropInfo(seq,()=>"fresh").GetAwaiter().GetResult()=="fresh","no next file after stop or timeout, fresh selection works");
   foreach(var stage in new[]{"ready","verify","preflight","final","feedback"}){
     var state=new OleRelease();
     int commits=0,calls=0;
     Action cancel=()=>{
       if(stage=="feedback"){
         state.Feedback(System.Windows.Forms.DragDropEffects.None);
         state.Feedback(System.Windows.Forms.DragDropEffects.Copy);
       }else state.Query(true,false,201,()=>true,()=>Task.FromResult(true));
     };
     var decision=state.Query(false,true,200,()=>{
       calls++;
       if(stage=="ready"&&calls==1||stage=="final"&&calls==2)cancel();
       return true;
     },()=>{
       if(stage=="verify")cancel();
       return Task.FromResult(true);
     },()=>{commits++;return true;},()=>{if(stage=="feedback"||stage=="preflight")cancel();});
     Assert(decision==DropDecision.Cancel&&commits==0&&
       state.Query(false,true,250,()=>true,()=>Task.FromResult(true))==DropDecision.Cancel,
       "nested release revoked at "+stage);
   }
   foreach(string failure in new[]{"stop","timeout","target","refused","file","error","lastInput","feedback","changed","none"}){
     var state=new OleRelease();
     var delivery=new Transfer();
     var review=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
     int attempts=0;
     Func<Task<bool>> verify=()=>{attempts++;return review.Task;};
     if(state.Query(false,false,50,()=>true,verify)!=DropDecision.Continue||
        state.Query(false,true,159,()=>true,verify)!=DropDecision.Continue||attempts!=0)
       throw new Exception("premature file check");
     for(int n=160;n<=370;n+=70)
       if(state.Query(false,true,n,()=>true,verify)!=DropDecision.Continue)throw new Exception("blocked or early release");
     if(failure=="error")review.SetException(new IOException("mock failure"));
     if(failure=="feedback"){
       if(state.Feedback(System.Windows.Forms.DragDropEffects.Copy|System.Windows.Forms.DragDropEffects.Move))
         throw new Exception("mixed feedback allowed");
       if(!state.Feedback(System.Windows.Forms.DragDropEffects.Copy|System.Windows.Forms.DragDropEffects.Scroll))
         throw new Exception("copy with scrolling rejected");
     }
     if(new[]{"feedback","changed","file","lastInput","none"}.Contains(failure))review.SetResult(failure!="file");
     int checks=0;
     var result=state.Query(failure=="stop",failure!="refused",failure=="timeout"?1600:440,
       ()=>failure!="target"&&(failure!="lastInput"||++checks==1),verify,()=>failure!="changed"&&delivery.Dispatch());
     review.TrySetResult(true);
     var again=state.Query(false,true,510,()=>true,verify);
     Assert(attempts==1&&again==DropDecision.Cancel&&result==(failure=="none"?DropDecision.Drop:DropDecision.Cancel)&&
       delivery.dispatched==(failure=="none")&&(!delivery.dispatched||!delivery.Dispatch()&&!delivery.Current(Environment.TickCount)),
       "nonblocking final file check, single decision "+failure);
   }
 }
 static void FileRefusal(Action action,string part,string label){
   try{action();}
   catch(Exception ex){if(!ex.GetBaseException().Message.Contains(part))throw;Assert(true,label);return;}
   throw new Exception("not rejected: "+label);
 }
 static void WaitFileRead(Func<Task> start){
   var before=SynchronizationContext.Current;
   try{
     SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(bar.Dispatcher));
     var read=start();
     var clock=System.Diagnostics.Stopwatch.StartNew();
     while(!read.IsCompleted&&clock.ElapsedMilliseconds<3500)LayoutPump(10);
     if(!read.IsCompleted)throw new TimeoutException("file read");
     read.GetAwaiter().GetResult();
   }finally{SynchronizationContext.SetSynchronizationContext(before);}
 }
 public static void CheckFileOrder(string work,string xaml){
   var path=Path.GetFullPath(work);
   if(!path.EndsWith(@"\.scratch\reference-check",StringComparison.OrdinalIgnoreCase))
     throw new Exception("expected isolated reference directory");
   string root=Path.Combine(path,"order-"+Guid.NewGuid().ToString("N"));
   string source=Directory.CreateDirectory(Path.Combine(root,"来源")).FullName;
   string dest=Directory.CreateDirectory(Path.Combine(root,"归档 甲")).FullName;
   var a=Path.Combine(source,"甲.pdf");var b=Path.Combine(source,"乙.PDF");var c=Path.Combine(source,"丙.pdf");
   string first=Path.Combine(dest,"项目-01.pdf"),second=Path.Combine(dest,"项目-02.PDF");
   string query="把「"+source+"」里最新的两份PDF移到「"+dest+"」并按「项目」编号";
   string list="在「"+source+"」中查找最新的三份PDF";
   const string undo="撤销上次文件整理";
   var sync=SynchronizationContext.Current;var before=appHost;
   var output=Console.Out;var messages=new StringWriter();
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");choose=Btn("choose");
   input.TextChanged+=delegate{RecordInputChange();ExpireFileUndo();};
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");opt.read=false;
   appHost=new AppHost{arm=ms=>{},inspect=(h,p,m)=>{throw new Exception("unexpected page read");}};
   Action<Func<bool>> until=ready=>{
     var watch=System.Diagnostics.Stopwatch.StartNew();
     while(!ready()&&watch.ElapsedMilliseconds<5500)LayoutPump(10);
     if(!ready())throw new Exception("timeout "+status.Text);
   };
   Action<string> submit=command=>{
     input.Text=command;Submit(null,true);
     until(()=>!busy||pending!=null);
   };
   Action<string> preview=command=>{
     submit(command);
     if(fileOrder==null||pending==null||pending.action!="organizeFiles"||!busy||!Shown("controls"))
       throw new Exception("missing file confirmation "+command+" "+status.Text);
     Confirm();Confirm(false,pending);
     if(fileOrder==null||pending==null||fileOrder.writing)throw new Exception("automatic file action");
   };
   Action approve=()=>{Confirm(true);Confirm(true);until(()=>!busy&&fileOrderActive==0);};
   DateTime noon=DateTime.Today.AddHours(12);
   Action seed=()=>{
     foreach(var name in new[]{a,b,c})File.WriteAllText(name,Path.GetFileName(name));
     File.SetLastWriteTime(a,noon);File.SetLastWriteTime(b,noon.AddHours(-1));File.SetLastWriteTime(c,noon.AddHours(-2));
   };
   try{
     SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(bar.Dispatcher));
     Console.SetOut(messages);
     seed();
     if(FileOrder.Intent("把第一个按钮移到右边")||FileOrder.Intent("把「改名.pdf」拖到记录窗口"))
       throw new Exception("non-file-order command stolen");
     foreach(string bad in new[]{"把这些文件按「..」编号","把第一份文件加前缀「a:b」","把这些文件归档到「..」",
        "把这些文件移到「C:\\资料\\..\\路径」","把下载目录里所有文件移到「C:\\笔记」",
        "把第一份文件按「名字」编号然后发送","把第二份文件移到「C:\\测试」不要移动",
        "把这些文件改名为「合同」","把这些文件移到「\\\\server\\share」","把第三到第一份文件加前缀「前缀」"}){
       if(!FileQuery.Intent(bad))throw new Exception("escaped local file grammar "+bad);
       try{FileOrder.Parse(bad);throw new Exception("accepted invalid file order "+bad);}
       catch(FormatException){}
     }
     output.WriteLine("PASS 10 unsafe or ambiguous file requests refused, pointer and drop unaffected");
     preview(query);
     if(!status.Text.Contains(first)||!status.Text.Contains(second)||!status.Text.Contains(a)||!status.Text.Contains(b)||
        File.Exists(first)||File.Exists(second))throw new Exception("incomplete preview or early move");
     approve();
     if(fileUndo==null||File.Exists(a)||File.Exists(b)||File.ReadAllText(first)!="甲.pdf"||
        File.ReadAllText(second)!="乙.PDF"||!File.Exists(c))throw new Exception("wrong move "+status.Text);
     preview(undo);approve();
     if(!File.Exists(a)||!File.Exists(b)||File.Exists(first)||File.Exists(second)||fileUndo!=null)
       throw new Exception("undo failed "+status.Text);
     submit(undo);
     if(busy||pending!=null)throw new Exception("stale undo");
     output.WriteLine("PASS real same-volume move + numbering, preserved extension case, checked contents, manual undo only once");
     submit(list);preview("把第三份和第一份文件统一加前缀「备份-」");
     if(status.Text.IndexOf(c,StringComparison.Ordinal)>status.Text.IndexOf(a,StringComparison.Ordinal))throw new Exception("wrong file order");
     approve();
     if(!File.Exists(Path.Combine(source,"备份-丙.pdf"))||!File.Exists(Path.Combine(source,"备份-甲.pdf"))||
        !File.Exists(b)||File.Exists(a)||File.Exists(c))throw new Exception("prefix failed "+status.Text);
     preview(undo);approve();
     output.WriteLine("PASS list selection order and prefix rename followed by verified undo");
     submit(list);preview("把第一份文件按「第一版」编号");
     var held=new ReviewGesture(Btn("approve"),()=>Confirm(true));
     held.Begin(PressKey.None);var old=pending;
     preview("把第二份文件按「第二版」编号");
     held.Release(PressKey.None);held.Invoke();Confirm(false,old);
     Receive(json.Serialize(new{seq,action="organizeFiles"}));
     if(!busy||fileOrder==null||pending==null||pending==old||fileOrder.writing||
        !status.Text.Contains(b)||status.Text.Contains(a)||!File.Exists(a)||!File.Exists(b))
       throw new Exception("changed file order inherited approval "+status.Text);
     requestedFiles.created=unchecked(Environment.TickCount-60001);
     if(!fileOrder.Expired())throw new Exception("stale preview");
     approve();
     if(!File.Exists(a)||!File.Exists(b))throw new Exception("expired order committed");
     output.WriteLine("PASS new selection revoked held press, stale and model approvals ignored, list expiry enforced");
     foreach(var cause in new[]{"stop","pause","edit","prompt","occupied","destination","source","rename","rank","lock"}){
       preview(query);
       if(cause=="stop")Stop(false);
       if(cause=="pause")Pause();
       if(cause=="edit"){input.Text="接手";input.Clear();}
       if(cause=="prompt")status.Text="另一份预览";
       if(cause=="occupied")File.WriteAllText(second,"冲突");
       if(cause=="destination"){Directory.Move(dest,dest+"旧");Directory.CreateDirectory(dest);}
       if(cause=="source"){File.Move(b,b+".old");File.WriteAllText(b,"乙.PDF");File.SetLastWriteTime(b,noon.AddHours(-1));}
       if(cause=="rename")File.Move(b,b+".old");
       if(cause=="rank")File.SetLastWriteTime(c,noon.AddHours(1));
       using(var block=cause=="lock"?File.Open(b,FileMode.Open,FileAccess.Read,FileShare.Read):null)approve();
       if(fileUndo!=null||File.Exists(first)||!File.Exists(a)||cause=="occupied"&&File.ReadAllText(second)!="冲突")
         throw new Exception("premature change "+cause+" "+status.Text);
       if(cause=="occupied")File.Delete(second);
       if(cause=="destination"){Directory.Delete(dest);Directory.Move(dest+"旧",dest);}
       if(cause=="source")File.Delete(b);
       if(cause=="source"||cause=="rename")File.Move(b+".old",b);
       if(cause=="rank")File.SetLastWriteTime(c,noon.AddHours(-2));
     }
     output.WriteLine("PASS 10 stop, pause, prompt, conflict, replacement, ordering and lock cases left first item intact");
     var order=FileOrder.Parse(query);
     var result=new FileResults{query=order.source};
     result.Read(seq,(h,p,f)=>{throw new Exception("external shell");});
     var plan=order.Build(result,()=>{});
     foreach(bool cancel in new[]{true,false}){
       bool halted=false;int count=0;string error;
       var reverse=plan.Apply(()=>{if(halted)throw new OperationCanceledException();},n=>{},n=>{
         count=n;
         if(cancel)halted=true;else File.WriteAllText(second,"竞态");
       },out error);
       if(count!=1||error==null||reverse==null||reverse.Count!=1||!File.Exists(first)||!File.Exists(b)||
          !cancel&&File.ReadAllText(second)!="竞态")throw new Exception("partial failure replay "+error);
       if(!cancel)File.Delete(second);
       reverse.CheckUndo(()=>{});
       reverse.Apply(()=>{},n=>{},n=>{},out error);
       if(error!=null||!File.Exists(a)||File.Exists(first))throw new Exception("partial rollback "+error);
       result.Read(seq,(h,p,f)=>null);plan=order.Build(result,()=>{});
     }
     output.WriteLine("PASS mid-batch stop and late destination conflict, undo verified subset only");
     preview(query);approve();
     File.WriteAllText(first,"改后");
     submit(undo);
     if(busy||pending!=null||File.Exists(b)||File.ReadAllText(first)!="改后")throw new Exception("modified undo rebound");
     if(messages.ToString().Contains("\"task\"")||messages.ToString().Contains(root)||bar.IsVisible)
       throw new Exception("local file order leaked or visible");
     output.WriteLine("PASS changed undo refused, hidden local-only controller, no model payload");
   }finally{
     Stop(false);appHost=before;Console.SetOut(output);messages.Dispose();
     SynchronizationContext.SetSynchronizationContext(sync);
     Directory.Delete(root,true);
   }
 }
 public static void CheckFileQueries(string work,string xaml){
   const string list="找当前文件夹里最新的三份PDF文件";
   const string second="把第二份文件拖到会议笔记";
   const string two="把第三份和第一份拖到「会议，然后笔记」";
   var q=FileQuery.Parse("把下载目录里最新的三份报价单拖到收件箱");
   Assert(q.downloads&&!q.Explorer&&q.limit==3&&q.term=="报价单"&&q.destination=="收件箱","explicit Downloads query parsed without resolving any real known folder");
   q=FileQuery.Parse("在「D:\\资料，然后备份」中查找文件名包含「A 拖到 B」的 PDF 文件");
   Assert(q.path==@"D:\资料，然后备份"&&q.Matches("A 拖到 B.pDf")&&!q.Matches("A 拖到 B.pdf.exe"),"literal name, path and final extension");
   Assert(FileQuery.Intent(list)&&HasLocalFiles(list)&&LocalTail(second)&&!DraftQuery.ReadOnly("列出当前文件夹里的PDF"),"local files excluded from model and draft routes");
   Assert(FileQuery.Intent("查找选中的文件")&&!FileQuery.Intent("把选中的文件拖到接收窗口")&&
     !FileQuery.Intent("把「D:\\中文\\图.png」拖到画板")&&!FileQuery.Intent("把第二个按钮拖到右边")&&
     !FileQuery.Intent("用浏览器搜索当前文件夹")&&!FileQuery.Intent("把选中的文字填到笔记"),"plain drop and unrelated commands keep their routes");
   BeginRoute("切换到资料库然后"+list+"然后"+two);
   Assert(route.Length==2&&route[1]==list+"然后"+two&&LocalTail(route[1]),"window switch keeps quoted query and reference together");
   Assert(FileQuery.ContainsRequest("先看一下然后"+list)&&WeakAction(second)&&RevisionTail("不对"+second)==second,"speech and mixed requests guard the local file action");
   foreach(var bad in new[]{"把当前文件夹拖到画板","把当前文件夹里最新的十份PDF拖到画板","找当前文件夹里最新的0份PDF",
      "把当前文件夹里不要的PDF拖到画板","把选中文件中最新的PDF拖到画板然后发送","把第二份拖到笔记不对改成邮箱",
      "把第二份拖到「未闭合","找当前目录里的PDF然后删除文件","把第十份文件拖到画板","把这些文件拖到画板再拖到邮箱"}){
     bool blocked=false;
     try{FileQuery.Parse(bad);}catch(FormatException){blocked=true;}
     Assert(blocked,"reject file request "+bad);
   }
   string parent=Path.GetFullPath(work);
   string dir=Path.GetFullPath(Path.Combine(parent,"query-"+Guid.NewGuid().ToString("N")));
   if(Path.GetDirectoryName(dir)!=parent||Directory.Exists(dir))throw new Exception("invalid test folder");
   Directory.CreateDirectory(dir);
   try{
     var a=Path.Combine(dir,"甲 报价.pdf");var b=Path.Combine(dir,"乙 报价.PDF");
     var c=Path.Combine(dir,"丙，然后打开浏览器.pdf");var d=Path.Combine(dir,"另一个文件.txt");
     var fake=Path.Combine(dir,"隐藏.pdf");var nested=Directory.CreateDirectory(Path.Combine(dir,"子目录"));
     File.WriteAllText(a,"aaa");File.WriteAllText(b,"b");File.WriteAllText(c,"cc");File.WriteAllText(d,"dddd");
     File.WriteAllText(fake,"ignore");File.SetAttributes(fake,FileAttributes.Hidden);
     File.WriteAllText(Path.Combine(nested.FullName,"嵌套.pdf"),"ignore");
     DateTime noon=DateTime.Today.AddHours(12);
     File.SetLastWriteTime(a,noon.AddDays(-1));File.SetLastWriteTime(b,noon);File.SetLastWriteTime(c,noon.AddHours(-1));
     Func<IntPtr,int,bool,string[]> folder=(h,p,folderOnly)=>{if(!folderOnly)throw new Exception("unexpected selection");return new[]{dir};};
     Func<IntPtr,int,bool,string[]> none=(h,p,f)=>{throw new Exception("unexpected explorer request");};
     Func<string,FileResults> find=cmd=>{
       var r=new FileResults{query=FileQuery.Parse(cmd)};
       r.Read(seq,folder);return r;
     };
     var result=find(list);
     for(int i=0;i<101;i++){
       string old=Path.Combine(dir,"archive-"+i+".zip");
       File.WriteAllBytes(old,new byte[0]);File.SetLastWriteTime(old,noon.AddDays(-30));
     }
     var freshZip=Path.Combine(dir,"recent.zip");
     File.WriteAllBytes(freshZip,new byte[0]);File.SetLastWriteTime(freshZip,noon);
     var dated=find("找当前目录里今天修改的ZIP");
     dated.Recheck(seq,folder);
     Assert(dated.files.Single().FullName==freshZip,"101 out-of-range files do not consume the date-filtered limit");
     FileRefusal(()=>find("找当前目录中最新的ZIP"),"匹配超过","unfiltered match cap remains enforced");
     foreach(var span in new[]{"第二至第三份文件","第2到3个","第二份到第三份","最后两份文件","后2项"}){
       var phrase="把"+span+"拖到画板";
       if(!FileQuery.Intent(phrase)||!FileQuery.Refers(phrase)||!HasLocalFiles(phrase)||
          !FileQuery.Parse(phrase).Choose(result.files).SequenceEqual(new[]{result.files[1],result.files[2]}))
         throw new Exception("range order "+span);
     }
     var range=FileQuery.Parse(list+"然后把刚才找到的前两份文件投放到「会议笔记」");
     Assert(range.destination=="会议笔记"&&range.Choose(result.files).SequenceEqual(result.files.Take(2)),
       "5 ordered ranges and chained first two refer to displayed list");
     foreach(var bad in new[]{"第三到第二份","第二至第二份","第0到第2个文件","第1到第10个","前零份","最后十项"}){
       string phrase="把"+bad+"拖到画板";
       if(!FileQuery.Intent(phrase)||FileQuery.Refers(phrase))throw new Exception("invalid range escaped "+bad);
     }
     FileRefusal(()=>FileQuery.Parse("把最后四份拖到笔记").Choose(result.files),"超出","never truncate a requested suffix");
     FileRefusal(()=>FileQuery.Parse("把第2到4份拖到笔记").Choose(result.files),"超出","never truncate a requested range");
     Assert(!FileQuery.Intent("把前两个按钮拖到右边")&&!FileQuery.Intent("把第2到第3个图标拖到桌面"),"non-file controls keep their drag route");
     Assert(result.files.Length==3&&result.files[0].FullName==b&&result.files[1].FullName==c&&result.files[2].FullName==a&&
       result.Describe().Contains("2. "+c),"latest first, literal punctuation, hidden and nested files excluded");
     var pair=FileQuery.Parse(list+"，然后"+two);
     var picked=pair.Choose(result.files);
     Assert(pair.destination=="会议，然后笔记"&&picked.Length==2&&picked[0].FullName==a&&picked[1].FullName==b,"chained query keeps requested order");
     Assert(FileQuery.Parse("把刚才找到的最后一份文件放到画板").Choose(result.files)[0].FullName==a&&
       FileQuery.Parse("把刚才找到的文件拖到画板").Choose(result.files).Length==3,"last and all refer to the displayed set");
     FileRefusal(()=>FileQuery.Parse("把第三份和最后一份拖到画板").Choose(result.files),"重复","aliases cannot duplicate an item");
     FileRefusal(()=>FileQuery.Parse("把第四份拖到画板").Choose(result.files),"超出","out-of-range reference");
     Assert(find("找当前目录里昨天修改的PDF").files[0].FullName==a&&find("找当前目录里今天修改的PDF").files.Length==2&&
       find("找当前目录里最近七天的PDF").files.Length==3,"local calendar ranges");
     Assert(find("找当前目录中最小的PDF").files[0].FullName==b&&find("找当前目录里最大的PDF").files[0].FullName==a&&
       find("找当前目录里最早修改的PDF").files[0].FullName==a,"size and time directions");
     Assert(find("找当前文件夹里文件名包含「报价」的PDF").files.Length==2,"name and type combined");
     FileRefusal(()=>find("找当前目录中最新的四份PDF"),"只有","never quietly shrink a requested count");
     FileRefusal(()=>find("找当前目录里昨天修改的ZIP"),"没有找到","no matching files");
     foreach(var unsafeDir in new[]{@"\\server\share",@"X:\",@"D:\a\..\b",@"D:\a:stream",@"D:\a.\b"}){
       var unsafeResult=new FileResults{query=new FileQuery{path=unsafeDir}};
       FileRefusal(()=>unsafeResult.Read(seq,none),"普通子目录","reject nonlocal or ambiguous folder before enumeration");
     }
     var source=new[]{a,d,b,c};
     var subset=new FileResults{query=FileQuery.Parse("把选中的文件里最新的两份PDF拖到接收窗口")};
     Func<IntPtr,int,bool,string[]> selectionMock=(h,p,folderOnly)=>{if(folderOnly)throw new Exception("unexpected folder");return (string[])source.Clone();};
     subset.Read(seq,selectionMock);subset.Recheck(seq,selectionMock);
     Assert(subset.files.Length==2&&subset.files[0].FullName==b&&subset.files[1].FullName==c,"selection subset and sorted preview");
     Array.Reverse(source);
     FileRefusal(()=>subset.Recheck(seq,selectionMock),"已变化","even reordered unfiltered selection invalidates a drop");
     try{result.Read(seq-1,none);throw new Exception("stale file query accepted");}
     catch(OperationCanceledException){Assert(true,"cancel before accessing files");}
     var oldPid=pid;pid++;Assert(!result.Current(),"origin process changed");pid=oldPid;
     pinned=!pinned;Assert(!result.Current(),"sharing changed");pinned=!pinned;
     result.created=unchecked(Environment.TickCount-60001);Assert(!result.Current(),"list expiry");
     var fresh=find("找当前目录里最新的PDF");
     File.SetLastWriteTime(c,noon);
     FileRefusal(()=>fresh.Recheck(seq,folder),"相同","tie at cutoff cannot silently change winner");
     File.SetLastWriteTime(c,noon.AddHours(1));
     FileRefusal(()=>fresh.Recheck(seq,folder),"已变化","newer match invalidates latest before send");
     var edit=find("找当前目录里最新的PDF");
     File.WriteAllText(c,"altered");File.SetLastWriteTime(c,noon.AddHours(1));
     FileRefusal(()=>edit.Recheck(seq,folder),"已变化","same name and restored timestamp still rechecked");
     bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
     input=(System.Windows.Controls.TextBox)bar.FindName("input");choose=Btn("choose");
     status=(System.Windows.Controls.TextBlock)bar.FindName("status");opt.read=false;
     string lookup="在「"+dir+"」中查找最新的三份PDF";
     task=lookup;busy=true;paused=false;int previews=0;
     Action<DropFile[],string,IntPtr,int,FileResults> preview=(files,name,h,p,saved)=>{
       if(h!=IntPtr.Zero||!saved.Current()||files.Length!=1||files[0].FullName!=(previews==0?b:a))throw new Exception("wrong preview");
       pending=new Reply{action="drop"};transfer=new Transfer{preview=pending,files=files,results=saved};previews++;
     };
     var recipient=new Shared{handle=new IntPtr(205),process=51,name="会议笔记"};
     pinned=false;
     Action run=()=>WaitFileRead(()=>PrepareFileQuery(++seq,preview,label=>recipient,h=>recipient,none));
     run();
     Assert(!busy&&!bar.IsVisible&&foundFiles!=null&&status.Text.Contains("1. "+c)&&previews==0,"hidden local result without a drop");
     requestedFiles=TakeFiles(second);task=second;requestGeneration++;busy=true;
     run();
     Assert(previews==1&&!ApproveDrop(transfer,pending,false,true)&&ApproveDrop(transfer,pending,true,true),"reference creates a manual-only preview");
     var gate=new VoiceGate();string correction="不对改成把第三份拖到会议笔记";
     Assert(!gate.Correct(ref correction,true)&&pending==null&&!busy&&foundFiles!=null,"correction retires previous approval");
     requestedFiles=TakeFiles(correction);task=correction;requestGeneration++;busy=true;
     run();
     Assert(previews==2,"replacement uses the same list and a fresh preview");
     Pause();File.SetLastWriteTime(a,noon.AddHours(2));paused=false;
     FileRefusal(run,"已变化","pause cannot rebind an old number");
     Stop(false);
     Assert(foundFiles==null&&requestedFiles==null&&transfer==null&&TakeFiles(second)==null&&previews==2,"stop clears file references and prevents replay");
     task=lookup;busy=true;run();
     Assert(TakeFiles("打开设置")==null&&TakeFiles(second)==null,"unrelated task discards list");
     task=lookup;busy=true;run();
     gate=new VoiceGate();correction="不对改成把第二份拖到会议笔记";
     gate.Correct(ref correction,false);gate.Consume("停止",true);gate.ApplyStop(true);
     Assert(TakeFiles(second)==null&&!busy&&!bar.IsVisible,"stop during speech correction cannot revive the list");
     CheckFileWindows(a);
     foreach(bool stop in new[]{true,false}){
       var sent=transfer=new Transfer{preview=new Reply{action="drop"}};
       busy=true;paused=false;
       if(!sent.Dispatch())throw new Exception("first dispatch rejected");
       if(stop)End("已停止");else Pause();
       Assert(!busy&&!paused&&transfer==null&&pending==null&&!ApproveDrop(sent,sent.preview,true,true)&&
         status.Text.Contains("投放请求已发出")&&!bar.IsVisible,"sent file cannot replay after "+(stop?"stop":"pause"));
     }
   }finally{Directory.Delete(dir,true);}
 }
 static void CheckDropCancellation(){
   int reads=0;
   foreach(bool pause in new[]{true,false}){
     using(var entered=new ManualResetEventSlim())
     using(var release=new ManualResetEventSlim()){
       busy=true;paused=false;
       var read=ReadDropInfo(seq,check=>{
         entered.Set();
         if(!release.Wait(4000))throw new TimeoutException("blocked selection");
         check();Interlocked.Increment(ref reads);return "stale";
       });
       try{
         if(!entered.Wait(1500))throw new TimeoutException("blocked selection never started");
         var clock=System.Diagnostics.Stopwatch.StartNew();
         if(pause)Pause();else Stop(false);
         if(Task.WhenAny(read,Task.Delay(700)).GetAwaiter().GetResult()!=read)throw new TimeoutException("file cancellation delayed");
         try{read.GetAwaiter().GetResult();throw new Exception("stale file callback");}
         catch(OperationCanceledException){}
         Assert(dropReader.CurrentCount==0&&reads==0,"blocked file read detached pause="+pause+" elapsedMs="+clock.ElapsedMilliseconds);
         try{ReadDropInfo(seq,()=>"overlap").GetAwaiter().GetResult();throw new Exception("early file permit");}
         catch(InvalidOperationException){}
       }finally{release.Set();}
       if(!SpinWait.SpinUntil(()=>dropReader.CurrentCount==1,2000))throw new TimeoutException("late selection did not finish");
       Assert(cancelDropRead==null&&reads==0&&ReadDropInfo(seq,()=>"fresh").GetAwaiter().GetResult()=="fresh",
         "fresh file selection after cancelled provider pause="+pause);
       Stop(false);
     }
   }
 }
 static void CheckFileWindows(string file){
   CheckDropCancellation();
   var source=new Shared{handle=new IntPtr(911),process=41,name="资料"};
   var dest=new Shared{handle=new IntPtr(912),process=42,name="接收窗口"};
   var other=new Shared{handle=new IntPtr(913),process=42,name="接收窗口"};
   var frame=new System.Windows.Rect(-502,31,420,200);
   foreach(string during in new[]{"remove","edit","scope","request","lookup"}){
     pinned=true;target=source.handle;pid=source.process;
     shared.Clear();shared.Add(CopyWindow(source));shared.Add(CopyWindow(dest));
     bool armed=false;
     var bound=new FileWindows(true,dest.name,source,name=>{
       if(armed&&during=="lookup")shared.RemoveAt(0);
       return dest;
     },h=>{
       if(h==source.handle)return source;
       if(armed){
         if(during=="remove")shared.RemoveAt(0);
         if(during=="edit")RecordInputChange();
         if(during=="scope")pinned=false;
         if(during=="request")requestGeneration++;
       }
       return dest;
     });
     bound.Check();armed=true;
     FileRefusal(bound.Check,"变化","file scope changed during provider "+during);
   }
   CheckPickup(frame,frame);
   FileRefusal(()=>CheckPickup(frame,new System.Windows.Rect(-503,31,422,200)),"位置","same center with resized source rejected");
   FileRefusal(()=>CheckPickup(frame,new System.Windows.Rect(-501,31,420,200)),"位置","one pixel pickup drift rejected");
   foreach(bool query in new[]{true,false})
   foreach(string fault in new[]{"none","switch","replace","duplicate","rename","reuse","remove","revoke","pause","stop"}){
     var liveSource=CopyWindow(source);var current=CopyWindow(dest);
     int reads=0,previews=0;bool duplicate=false;
     Func<IntPtr,Shared> identity=h=>h==source.handle?liveSource:h==current.handle?current:null;
     Func<string,Shared> find=name=>{
       if(name!=dest.name)throw new Exception("unexpected mock recipient "+name);
       if(duplicate)throw new InvalidOperationException("同名窗口已变化");
       return current;
     };
     pinned=true;busy=true;paused=false;
     shared.Clear();shared.Add(CopyWindow(source));shared.Add(CopyWindow(dest));
     string tail=query?"把选中的文件里最新的一份PDF拖到接收窗口":"把选中的文件拖到接收窗口";
     BeginRoute("切换到资料然后"+tail);
     if(!FilesAfterSwitch())throw new Exception("file tail lost "+tail);
     CompleteRouteSwitch(source,source.handle);leg=1;task=CurrentTask();route=new string[0];leg=0;
     if(fault=="switch")liveSource.name="其他文件夹";
     Func<IntPtr,int,string[]> read=(h,p)=>{
       if(h!=source.handle||p!=source.process||fileWindows==null||!SameWindow(fileWindows.recipient,dest))
         throw new Exception("recipient not bound before read");
       reads++;
       if(fault=="replace")current=other;
       if(fault=="duplicate")duplicate=true;
       if(fault=="rename")liveSource.name="改名";
       if(fault=="reuse")liveSource.process++;
       return new[]{file};
     };
     Action<DropFile[],string,IntPtr,int,FileResults> present=(files,label,h,p,list)=>{
       previews++;pending=new Reply{action="drop"};
       transfer=new Transfer{binding=fileWindows,preview=pending,files=files,source=h,sourcePid=p,results=list};
     };
     Action run=()=>WaitFileRead(()=>query?PrepareFileQuery(++seq,present,find,identity,(h,p,f)=>read(h,p)):
       PrepareDrop(++seq,present,find,identity,read));
     if(new[]{"switch","replace","duplicate","rename","reuse"}.Contains(fault)){
       FileRefusal(run,"变化","file windows "+query+" "+fault);
       if(previews!=0||reads!=(fault=="switch"?0:1))throw new Exception("unsafe file preview");
     }else{
       run();
       var job=transfer;
       if(previews!=1||!ApproveDrop(job,pending,true,true)||ApproveDrop(job,pending,false,true))throw new Exception("invalid drop approval");
       if(fault=="remove")shared.RemoveAt(0);
       if(fault=="revoke")shared.RemoveAt(1);
       if(fault=="pause"){
         Pause();paused=false;current=other;
         FileRefusal(run,"变化","paused drop refuses a new recipient "+query);
         if(reads!=1||previews!=1)throw new Exception("pause rebound before verification");
       }
       if(fault=="stop")Stop(false);
       Assert(job.Current(Environment.TickCount)==(fault=="none")&&!job.dispatched,"file scope "+query+" "+fault);
     }
     Stop(false);steps.Clear();
     if(fileWindows!=null||fileHandoff!=null)throw new Exception("file identity retained after stop");
   }
   shared.Clear();pinned=false;target=IntPtr.Zero;pid=0;
 }
 public static void CheckFileIdentity(string work){
   CheckDropGate();
   string parent=Path.GetFullPath(work);
   string dir=Path.GetFullPath(Path.Combine(parent,"drop-"+Guid.NewGuid().ToString("N")));
   if(Path.GetDirectoryName(dir)!=parent||Directory.Exists(dir))throw new Exception("invalid test folder");
   Directory.CreateDirectory(dir);
   try{
     string path=Path.Combine(dir,"选中的文件 a.txt");
     File.WriteAllText(path,"initial");
     var before=LocalFile(path);
     var recipient=new Shared{handle=new IntPtr(202),process=202,name="接收窗口"};
     var job=new Transfer{files=new[]{before},window=recipient};
     job.CheckResume(new[]{LocalFile(path)},CopyWindow(recipient),IntPtr.Zero,0,null);
     var renamed=CopyWindow(recipient);renamed.process++;
     FileRefusal(()=>job.CheckResume(job.files,renamed,IntPtr.Zero,0,null),"变化","same title with replaced receiver rejected");
     FileRefusal(()=>job.CheckResume(job.files,recipient,new IntPtr(5),2,null),"变化","changed file source rejected");
     CheckFiles(job);
     Assert(true,"unchanged local file accepted");
     File.Move(path,Path.Combine(dir,"original.txt"));
     File.WriteAllText(path,"changed");
     File.SetLastWriteTimeUtc(path,before.LastWriteTimeUtc);
     var other=LocalFile(path);
     FileRefusal(()=>job.CheckResume(new[]{other},recipient,IntPtr.Zero,0,null),"变化","direct resume rejects replaced file before new preview");
     Assert(other.Length==before.Length&&other.LastWriteTimeUtc==before.LastWriteTimeUtc,
       "replacement retained path size and timestamp");
     bool blocked=false;
     try{CheckFiles(job);}
     catch(Exception e){if(!e.Message.Contains("请重新确认"))throw;blocked=true;}
     Assert(blocked,"same-size same-timestamp replacement blocked");
     job.files[0]=other;
     CheckFiles(job);
     Thread.Sleep(20);
     File.WriteAllText(path,"updated");
     File.SetLastWriteTimeUtc(path,other.LastWriteTimeUtc);
     blocked=false;
     try{CheckFiles(job);}
     catch(Exception e){if(!e.Message.Contains("请重新确认"))throw;blocked=true;}
     Assert(blocked,"in-place edit with restored size and timestamp blocked");
     var files=new DropFile[100];
     var paths=new string[100];
     for(int i=0;i<100;i++){
       paths[i]=Path.Combine(dir,i+".txt");File.WriteAllText(paths[i],"x");
       files[i]=LocalFile(paths[i]);
     }
     job.files=files;
     var timer=System.Diagnostics.Stopwatch.StartNew();
     CheckFiles(job);
     timer.Stop();
     Console.WriteLine("OK verified metadata files=100 elapsedMs="+timer.ElapsedMilliseconds);
     CheckDropSelection(job,(h,p)=>{throw new Exception("unexpected selection access");});
     job.source=new IntPtr(53);job.sourcePid=42;
     CheckDropSelection(job,(h,p)=>h==job.source&&p==42?paths:null);
     Array.Reverse(paths);
     blocked=false;
     try{CheckDropSelection(job,(h,p)=>paths);}
     catch(Exception e){if(!e.Message.Contains("选区已变化"))throw;blocked=true;}
     Assert(blocked,"selection changed during flight blocked before send");
     transfer=job;busy=confirmingWrite=true;paused=false;
     int ticket=seq;
     Func<uint,bool> quiet=stamp=>stamp==55;
     Assert(DropStillApproved(job,ticket,55,quiet)&&!DropStillApproved(job,ticket,55,stamp=>stamp==56)&&
       !DropStillApproved(new Transfer{files=files},ticket,55,quiet)&&!DropStillApproved(job,ticket-1,55,quiet),
       "only original job, input timestamp and task can send");
     var rect=new System.Windows.Rect(-350,80,300,200);
     foreach(string cause in new[]{"ok","time","pause","stop","job","dispatched","edit","mouse","moved","late"}){
       transfer=job=new Transfer{source=new IntPtr(10),pickup=rect,files=files,window=recipient};
       job.Seal();
       int readCount=0;uint last=55;
       ticket=seq;
       bool allowed=false;
       try{
         allowed=DropStillApproved(job,ticket,55,stamp=>{
           readCount++;
           if(cause=="late")seq++;
           return stamp==last;
         },h=>{
           if(readCount!=0)throw new Exception("sampled input too early");
           if(cause=="time")job.created-=60000;
           if(cause=="pause")paused=true;
           if(cause=="stop")seq++;
           if(cause=="job")transfer=null;
           if(cause=="dispatched")job.Dispatch();
           if(cause=="edit")RecordInputChange();
           if(cause=="mouse")last++;
           var actual=rect;
           if(cause=="moved")actual.Offset(1,0);
           return actual;
         });
       }catch(InvalidOperationException e){if(cause!="moved"||!e.Message.Contains("来源窗口"))throw;}
       if(allowed!=(cause=="ok")||readCount!=(cause=="moved"?0:1))throw new Exception("late input during drop "+cause);
       paused=false;
     }
     Assert(true,"10 final drop checks including takeover during source lookup and cancellation during last sample");
     foreach(string change in new[]{"file","order","recipient","receiver","hit","offset","mode","area","client","point","source","process","pickup","label","time","preview"}){
       transfer=job=new Transfer{files=files.ToArray(),window=CopyWindow(recipient),source=new IntPtr(4),pickup=rect,preview=new Reply{action="drop"}};
       job.Seal();
       if(!job.Current(Environment.TickCount))throw new Exception("fresh drop "+change);
       if(change=="file")job.files[0]=before;
       if(change=="order")Array.Reverse(job.files);
       if(change=="recipient")job.window.name="另一页";
       if(change=="receiver")job.receiver=new IntPtr(4);
       if(change=="hit")job.hit=new IntPtr(7);
       if(change=="offset")job.hitOffset=new IntPtr(20);
       if(change=="mode")job.ole=true;
       if(change=="area")job.area=rect;
       if(change=="client")job.client.bottom++;
       if(change=="point")job.destination.x++;
       if(change=="source")job.source=IntPtr.Zero;
       if(change=="process")job.sourcePid++;
       if(change=="pickup")job.pickup=null;
       if(change=="label")job.label="已变更";
       if(change=="time")job.created--;
       if(change=="preview")job.preview=new Reply{action="drop"};
       if(job.Current(Environment.TickCount)||ApproveDrop(job,job.preview,true,true))throw new Exception("changed drop "+change);
     }
     Assert(true,"16 mutations of approved file order, source, receiver, geometry, consent mode and lifetime rejected");
     transfer=job=new Transfer{files=files};ticket=seq;
     paused=true;
     Assert(!DropStillApproved(job,ticket,55,quiet),"paused drop blocked");
     paused=false;confirmingWrite=false;
     Assert(!DropStillApproved(job,ticket,55,quiet),"missing drop confirmation blocked");
     confirmingWrite=true;busy=false;
     Assert(!DropStillApproved(job,ticket,55,quiet),"cancelled drop blocked");
     confirmingWrite=false;transfer=null;
   }finally{Directory.Delete(dir,true);}
 }
 // No HWND, pointer injection, window discovery or desktop reads. The same
 // worker used by independent dragging talks to an in-memory receiver.
 sealed class DragProbe {
   readonly int caller=Thread.CurrentThread.ManagedThreadId;
   public readonly POINT start=new POINT{x=-1430,y=-640},end=new POINT{x=720,y=411};
   public int frames,displayed,cancels,releases;
   public int lastPaint,readyChecks;
   public int stopAfter=-1,shiftAfter=-1,timeoutAfter=-1,replaceAfter=-1;
   public bool replaceOnCancel,failedRelease,failedCancel;
   public Action onCancel,onRelease,onOwnership,onCoordinate;
   public Func<bool,Task<bool>> review;
   public Func<Task> refresh;
   public CancellationToken lastRefresh;
   public CancellationToken dragStop;
   IntPtr last;
   IntPtr Coordinate(POINT p){
     if(onCoordinate!=null)onCoordinate();
     return new IntPtr((p.x+1600+(frames==shiftAfter?1:0))|((p.y+800)<<16));
   }
   bool Send(uint msg,int pressed,IntPtr at){
     if(Thread.CurrentThread.ManagedThreadId==caller)throw new Exception("message blocked the caller");
     if(msg==0x1F){
       if(++cancels!=1||pressed!=0||at!=IntPtr.Zero||frames==0||releases!=0)throw new Exception("bad cancel");
       if(onCancel!=null)onCancel();
       return !failedCancel;
     }
     if(msg==0x202){
       if(++releases!=1||pressed!=0||at!=last||frames==0)throw new Exception("bad release");
       if(onRelease!=null)onRelease();
       return !failedRelease;
     }
     if(msg!=(frames==0?0x201u:0x200u)||pressed!=1||releases!=0||cancels!=0||at!=Coordinate(Along(start,end,frames)))
       throw new Exception("out-of-order movement");
     frames++;last=at;
     return timeoutAfter!=frames;
   }
   public Task Play(int duration=0){
     var path=new ClientDrag{
       verify=(drop,expiry)=>review==null?Task.FromResult(true):review(drop),
       owns=()=>{
         if(onOwnership!=null)onOwnership();
         return frames!=replaceAfter&&!(replaceOnCancel&&cancels>0);
       },
       ready=p=>{readyChecks++;return frames!=stopAfter;},
       coordinate=Coordinate,send=Send,
       display=(p,expired)=>{
         lastRefresh=expired;
         if(frames<=lastPaint||frames-lastPaint>2||Movement(p,Along(start,end,frames-1)))
           throw new Exception("cursor path changed");
         lastPaint=frames;displayed++;
         return refresh==null?Task.FromResult(true):refresh();
       }
     };
     return path.Run(start,end,duration,dragStop);
   }
   public void Reject(){
     try{Play().GetAwaiter().GetResult();throw new Exception("stale drag reported success");}
     catch(OperationCanceledException){}
   }
 }
 static T SliderWorker<T>(Func<T> run){
   var work=Task.Run(run);
   var elapsed=System.Diagnostics.Stopwatch.StartNew();
   while(!work.IsCompleted&&elapsed.ElapsedMilliseconds<7500)LayoutPump(15);
   if(!work.IsCompleted)throw new TimeoutException("test slider provider");
   return work.GetAwaiter().GetResult();
 }
 public static void CheckControlActions(){
   int cases=0;
   Action<bool,string> verify=(ok,name)=>{if(!ok)throw new Exception(name);cases++;};
   var set=new System.Collections.Generic.List<Item>{
     new Item{id=0,kind="Edit",name="正文"},new Item{id=1,kind="CheckBox",name="自动换行"},
     new Item{id=2,kind="TreeItem",name="资料"},new Item{id=3,kind="RadioButton",name="紧凑"},
     new Item{id=4,kind="Edit",name="账号密码"}
   };
   foreach(var request in new[]{"聚焦正文|focus","展开资料|expand","折叠资料|collapse","选中紧凑|select",
     "勾选自动换行|check","取消勾选自动换行|uncheck","在「正文」中按 Ctrl+F|key","在正文按Shift+Tab|key"}){
     var pair=request.Split('|');var a=ControlCommand(pair[0],set);
     verify(a!=null&&a.action==pair[1],"local "+request);
     verify(!CanApprovePreview(a,false,a,false,true)&&!CanApprovePreview(a,true,null,false,true)&&
       CanApprovePreview(a,true,null,true,true),"manual approval "+request);
   }
   foreach(string veto in new[]{"别勾选自动换行","不要折叠资料","不许向右滚动","禁止选中紧凑","不要聚焦正文"})
     verify(SpokenControl(veto)=="stop"&&ControlCommand(veto,set)==null,"veto "+veto);
   verify(ControlCommand("聚焦账号密码",set)==null&&ControlCommand("输入勾选自动换行",set)==null,"literal and sensitive");
   set.Add(new Item{id=5,kind="Edit",name="正文"});
   verify(ControlCommand("聚焦正文",set).action=="answer","duplicate label");
   BeginRoute("切到记事本然后聚焦正文然后在正文按Ctrl+F然后向右滚动然后滚到底部");
   verify(route.Length==5&&route[2]=="在正文按Ctrl+F"&&ScrollGoal(route[4])=="bottom","multi-step controls");
   foreach(var word in new[]{"focus","expand","collapse","select","check","uncheck"}){
     foreach(var mode in new[]{"already","changed","success","slow","noChange","stop","lost"}){
       int reads=0,writes=0,checks=0;
       var approved=new GoalPreview{runtime=new[]{54},action=word};
       Func<GoalPreview> read=()=>new GoalPreview{action=word,runtime=new[]{mode=="changed"||mode=="lost"&&writes>0?55:54},
         achieved=mode=="already"||mode=="success"&&writes>0||mode=="slow"&&++reads>3};
       bool result=false,cancelled=false;
       try{result=CommitGoal(approved,read,()=>writes++,()=>mode!="stop"||++checks<2,()=>{});}
       catch(OperationCanceledException){cancelled=true;}
       verify(result==(mode=="success"||mode=="slow"||mode=="already")&&
         cancelled==(mode=="changed"||mode=="stop"||mode=="lost")&&
         writes==(mode=="changed"||mode=="already"||mode=="stop"?0:1),word+" "+mode);
     }
   }
   foreach(var item in keyPlans){
     int sends=0;
     SendKeyPlan(item.Key,()=>true,batch=>{
       sends++;
       verify(batch.Length==item.Value.Length*2,"key count");
       for(int i=0;i<item.Value.Length;i++){
         var down=batch[i];var up=batch[batch.Length-i-1];
         verify(down.key==item.Value[i]&&up.key==down.key&&down.type==1&&up.type==1&&
           down.flags==(down.key>=33&&down.key<=40?1u:0u)&&up.flags==(down.flags|2),"key ordering "+item.Key);
       }
       return (uint)batch.Length;
     });
     verify(sends==1,"single batch "+item.Key);
     try{SendKeyPlan(item.Key,()=>false,b=>{sends++;return 0;});}
     catch(OperationCanceledException){}
     verify(sends==1,"late stop "+item.Key);
     Console.WriteLine("keyPlan="+item.Key);
   }
   foreach(string bad in new[]{"win+r","ctrl+v","ctrl+s","ctrl+alt+delete","ctrl+f enter","a","alt+f4",""}){
     bool rejected=false;
     try{SendKeyPlan(bad,()=>true,b=>{throw new InvalidOperationException();});}
     catch(Exception ex){rejected=ex.Message.Contains("不支持");}
     verify(rejected,"invalid key "+bad);
   }
   for(int sent=0;sent<6;sent++){
     int batches=0;bool failed=false;
     try{SendKeyPlan("ctrl+shift+tab",()=>true,b=>{
       if(++batches==1)return (uint)sent;
       verify(b.Length==Math.Min(sent,6-sent)&&System.Linq.Enumerable.All(b,v=>(v.flags&2)!=0),"release-only");
       return (uint)b.Length;
     });}catch(Exception e){failed=e.Message.Contains("未完整");}
     verify(failed&&batches==(sent==0?1:2),"short send "+sent);
   }
   foreach(string dir in new[]{"left","right","bottom","top","up","down"}){
     double end=dir=="left"||dir=="top"||dir=="up"?0:100;
     verify(MovedScroll(dir,45,end)&&!MovedScroll(dir,45,100-end)&&
       !MovedScroll(dir,45,45)&&!MovedScroll(dir,-1,end)&&!MovedScroll(dir,45,double.NaN),"scroll "+dir);
   }
   verify(MergeEdit("append","旧"," 新")=="旧 新"&&MergeEdit("prepend","旧","新\n")=="新\n旧","preserve whitespace");
   Console.WriteLine("PASS checks="+cases+" keyPlans="+keyPlans.Count+" memory only");
   var settings=new System.Windows.Interop.HwndSourceParameters("isolated controls",480,300){
     WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000080
   };
   using(var host=new System.Windows.Interop.HwndSource(settings)){
     var root=new System.Windows.Controls.StackPanel();
     var box=new System.Windows.Controls.CheckBox{Content="自动换行",IsChecked=false};
     var option=new System.Windows.Controls.RadioButton{Content="紧凑",IsChecked=false};
     root.Children.Add(box);root.Children.Add(option);host.RootVisual=root;root.UpdateLayout();
     var window=host.Handle;int process=System.Diagnostics.Process.GetCurrentProcess().Id;
     if(IsWindowVisible(window))throw new Exception("unexpected test window");
     foreach(string action in new[]{"check","check","uncheck","select","select"}){
       string role=action=="select"?"RadioButton":"CheckBox";
       var item=SliderWorker(()=>System.Linq.Enumerable.Single(Scan(window,process),x=>x.kind==role));
       int changes=0;
       bool ok=SliderWorker(()=>{
         Action apply=null;
         Func<GoalPreview> read=()=>InspectGoal(item,action,window,process,out apply);
         var saved=read();
         var confirmed=CommitGoal(saved,read,()=>{changes++;apply();},()=>true,()=>Thread.Sleep(30));
         return confirmed&&changes==(saved.achieved?0:1);
       });
       Assert(ok&&!IsWindowVisible(window)&&(action=="select"?option.IsChecked==true:box.IsChecked==(action=="check")),
         "hidden state "+action+" transitions="+changes);
     }
   }
 }
 public static void CheckSlider(){
   foreach(int length in new[]{101,126,151,202}){
     var h=new System.Windows.Rect(-1699.25,-580.5,length,25);
     var v=new System.Windows.Rect(-1699.25,-580.5,25,length);
     var p=SliderPoint(h,0);var q=SliderPoint(v,0);
     for(int i=0;i<=100;i++){
       var x=SliderPoint(h,i/100.0);var y=SliderPoint(v,i/100.0);
       if(x.x<h.Left||x.x>=h.Right||y.y<v.Top||y.y>=v.Bottom||x.x<p.x||y.y>q.y||
          x.y!=p.y||y.x!=q.x)throw new Exception("slider endpoint drift");
       p=x;q=y;
     }
   }
   Assert(true,"808 horizontal and vertical positions stayed inside negative fractional bounds");
   var invalid=new SliderRange{runtime=new[]{3},min=0,max=1,value=double.NaN};
   Assert(!invalid.Valid(),"invalid slider values rejected");
   invalid.min=-double.MaxValue;invalid.max=double.MaxValue;invalid.value=1;
   Assert(!invalid.Valid(),"overflowing slider span rejected");
   var settings=new System.Windows.Interop.HwndSourceParameters("Skydive isolated range",460,150){
     WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000080
   };
   using(var host=new System.Windows.Interop.HwndSource(settings)){
     var root=new System.Windows.Controls.Grid();
     var slider=new System.Windows.Controls.Slider{Minimum=10,Maximum=90,Value=30,Width=360,Height=40};
     System.Windows.Automation.AutomationProperties.SetName(slider,"测试刻度");
     root.Children.Add(slider);host.RootVisual=root;root.UpdateLayout();
     var window=host.Handle;int process=System.Diagnostics.Process.GetCurrentProcess().Id;
     if(IsWindowVisible(window))throw new Exception("unexpected slider visibility");
     int changes=0;
     slider.ValueChanged+=delegate{changes++;};
     var item=SliderWorker(()=>System.Linq.Enumerable.Single(Scan(window,process),x=>x.kind=="Slider"&&x.name=="测试刻度"));
     Func<SliderRange> read=()=>SliderWorker(()=>ReadSlider(item,window,process));
     Func<SliderRange,int,Func<bool>,bool> commit=(plan,percent,current)=>SliderWorker(()=>{
       CommitSlider(item,plan,percent,current);return true;
     });
     var approved=read();
     Assert(approved!=null&&approved.value==30&&approved.Goal(75)==70&&changes==0,"hidden slider preview 30 to 70, no writes");
     int checkpoints=0;
     var baselineRange=SliderWorker(()=>ReadSlider(item,window,process,live:()=>{checkpoints++;return true;}));
     if(!approved.Matches(baselineRange)||checkpoints<7)throw new Exception("missing range checkpoints");
     for(int cutoff=1;cutoff<=checkpoints;cutoff++){
       int calls=0;
       bool captured=false;
       try{
         SliderWorker(()=>ReadSlider(item,window,process,p=>captured=true,()=>++calls!=cutoff));
         throw new Exception("cancelled range read accepted");
       }catch(OperationCanceledException){}
       if(captured||calls!=cutoff)throw new Exception("range read continued after cancellation");
     }
     Assert(changes==0&&!IsWindowVisible(window),"slider read cancelled at each checkpoint, no writer returned, count="+checkpoints);
     slider.Value=35;
     try{commit(approved,75,()=>true);throw new Exception("old value accepted");}
     catch(Exception e){if(!e.Message.Contains("滑块已变化"))throw;}
     Assert(slider.Value==35&&changes==1,"manual change during confirmation retained");
     approved=read();slider.Maximum=100;
     try{commit(approved,75,()=>true);throw new Exception("new range accepted");}
     catch(Exception e){if(!e.Message.Contains("滑块已变化"))throw;}
     slider.Maximum=90;
     int checks=0;
     try{commit(approved,75,()=>++checks==1);throw new Exception("late stop ignored");}
     catch(OperationCanceledException){}
     Assert(checks==2&&slider.Value==35&&changes==1,"range change and last-moment cancellation blocked");
     commit(approved,75,()=>true);
     Assert(slider.Value==70&&changes==2,"fresh 75 percent applied and read back once");
     commit(read(),75,()=>true);
     Assert(slider.Value==70&&changes==2,"same value produced no additional change");
     commit(read(),0,()=>true);commit(read(),100,()=>true);
     Assert(slider.Value==90&&changes==4&&!IsWindowVisible(window),"both endpoints verified, test control never visible");
     foreach(var cause in new[]{"edit","range","drift","stop","after"}){
       slider.Maximum=90;slider.Value=30;
       int writes=changes,landings=0;
       var plan=read();
       try{
         SliderWorker(()=>{
           CommitSlider(item,plan,75,()=>cause!="stop"||landings<2,()=>{
             landings++;
             if(landings==2&&cause=="edit")host.Dispatcher.Invoke(new Action(()=>slider.Value=42));
             if(landings==2&&cause=="range")host.Dispatcher.Invoke(new Action(()=>slider.Maximum=100));
             return !(cause=="drift"&&landings==2||cause=="after"&&landings==3);
           });
           return true;
         });
         throw new Exception("stale slider success "+cause);
       }catch(OperationCanceledException){}
       Assert(slider.Value==(cause=="edit"?42:cause=="after"?70:30)&&
         changes==writes+(cause=="edit"||cause=="after"?1:0)&&!IsWindowVisible(window),
         "slider final landing "+cause+" no overwrite or replay");
     }
     foreach(int stage in new[]{2,3})
     foreach(string change in new[]{"renamed","disabled","resized","value"}){
       slider.Value=30;
       int before=changes,landings=0;
       var plan=read();
       try{
         SliderWorker(()=>{
           CommitSlider(item,plan,75,()=>true,()=>{
             if(++landings==stage)host.Dispatcher.Invoke(new Action(()=>{
               if(change=="renamed")System.Windows.Automation.AutomationProperties.SetName(slider,"其他刻度");
               if(change=="disabled")slider.IsEnabled=false;
               if(change=="resized"){slider.Width=280;root.UpdateLayout();}
               if(change=="value")slider.Value=42;
             }));
             return true;
           });
           return true;
         });
         throw new Exception("slider change ignored "+change);
       }catch(OperationCanceledException){}
       finally{
         slider.Width=360;slider.IsEnabled=true;
         System.Windows.Automation.AutomationProperties.SetName(slider,"测试刻度");root.UpdateLayout();
       }
       Assert(landings==stage&&slider.Value==(change=="value"?42:stage==2?30:70)&&
         changes==before+(stage==3?1:0)+(change=="value"?1:0)&&!IsWindowVisible(window),
         "slider identity and result stage="+stage+" change="+change+" no retry");
     }
   }
 }
 static void CheckMovedControl(){
   var area=new System.Windows.Rect(-1200,-750,920,520);
   var initial=new System.Windows.Rect(-1100.5,-700.5,160,48);
   var start=DragPoint(initial);
   var expected=MoveBounds(initial,start,new POINT{x=-665,y=-459},area);
   var actual=expected;actual.Offset(.75,-.5);
   Assert(DragPoint(expected).x==-665&&DragPoint(expected).y==-459&&MoveMatches(expected,actual),
     "negative fractional window and one-pixel move tolerance");
   actual.Offset(2,0);
   Assert(!MoveMatches(expected,actual)&&!MoveMatches(expected,System.Windows.Rect.Empty),"wrong or missing location rejected");
   Assert(MovePosition(initial,expected,initial)==MoveRead.Original&&MovePosition(initial,expected,actual)==MoveRead.Unexpected&&
     MovePosition(initial,expected,expected)==MoveRead.Arrived,"poll only the exact unchanged move rectangle");
   try{MoveBounds(initial,start,new POINT{x=-290,y=-250},area);throw new Exception("clipping accepted");}
   catch(Exception e){if(!e.Message.Contains("超出窗口"))throw;}
   int caller=Thread.CurrentThread.ManagedThreadId;
   foreach(string cause in new[]{"ok","changed","stop","throwAfter","wrong","unavailable","takeover","late","stuck","drift","stopRead","retired","lateError"}){
     int sent=0,read=0;
     bool current=true,success=false;
     using(var stop=new CancellationTokenSource()){
       try{
         VerifyMove(()=>current,()=>{if(cause=="stop")stop.Cancel();return cause!="changed";},()=>{
           if(Thread.CurrentThread.ManagedThreadId==caller)throw new Exception("provider running on caller");
           sent++;
           if(cause=="throwAfter")throw new IOException("after moving");
         },live=>{
           read++;
           if(!live())throw new Exception("read after retirement");
           if(cause=="unavailable"||cause=="lateError"&&read==2)throw new IOException("provider disappeared");
           if(cause=="takeover"||cause=="retired"&&read==2)current=false;
           if(cause=="stopRead")stop.Cancel();
           if(cause=="wrong"||cause=="drift"&&read==2)return MoveRead.Unexpected;
           if(cause=="late"&&read<4||cause=="stuck"||cause=="stopRead"||cause=="drift"||cause=="retired"||cause=="lateError")
             return MoveRead.Original;
           return MoveRead.Arrived;
         },stop.Token).GetAwaiter().GetResult();
         success=true;
       }catch(OperationCanceledException){
         if(cause!="changed"&&cause!="stop"&&cause!="stopRead")throw;
       }catch(Exception e){if(!e.Message.Contains("无法核对控件新位置"))throw;}
     }
     int expectedCalls=cause=="changed"||cause=="stop"?0:1;
     int expectedReads=cause=="late"||cause=="stuck"?4:cause=="drift"||cause=="retired"||cause=="lateError"?2:expectedCalls;
     Assert(success==(cause=="ok"||cause=="throwAfter"||cause=="late")&&sent==expectedCalls&&read==expectedReads,
       "direct move "+cause+" sent="+sent+" checked="+read);
   }
 }
 static void CheckDragInterruption(){
   using(var clock=new DragClock(0,CancellationToken.None)){
     var stuck=new TaskCompletionSource<bool>();
     CancellationToken abandoned=default(CancellationToken);
     try{
       clock.Contact((drop,expiry)=>{abandoned=expiry;return stuck.Task;},true,60).GetAwaiter().GetResult();
       throw new Exception("contact timeout missing");
     }catch(TimeoutException){}
     Assert(abandoned.IsCancellationRequested,"expired contact cancels outstanding verification");
     stuck.SetException(new IOException("late contact error"));
     foreach(bool drop in new[]{false,true}){
       try{
         clock.Contact((stage,expiry)=>{Thread.Sleep(50);return Task.FromResult(true);},drop,20).GetAwaiter().GetResult();
         throw new Exception("synchronous contact outlived deadline");
       }catch(TimeoutException){}
       Assert(true,"late synchronous contact refused drop="+drop);
     }
     Assert(clock.Contact((drop,expiry)=>Task.FromResult(true),false).GetAwaiter().GetResult(),
       "contact deadline releases worker before late provider failure");
   }
   foreach(bool precise in new[]{true,false}){
     using(var source=new CancellationTokenSource())
     using(var wait=new DragClock(265,source.Token,precise))
     using(var entered=new ManualResetEventSlim()){
       wait.Wait(1);
       if(!precise&&wait.Precise)throw new Exception("fallback ignored");
       var blocked=Task.Run(()=>{entered.Set();wait.Wait(3000);});
       if(!entered.Wait(3000))throw new Exception("worker did not start");
       Thread.Sleep(25);
       var watch=System.Diagnostics.Stopwatch.StartNew();source.Cancel();
       if(Task.WhenAny(blocked,Task.Delay(1500)).GetAwaiter().GetResult()!=blocked)throw new Exception("uninterruptible drag timer");
       try{blocked.GetAwaiter().GetResult();throw new Exception("late wake");}catch(OperationCanceledException){}
       Assert(wait.Interrupted.IsCompleted,"drag wait interrupted precise="+wait.Precise+" cancelMs="+watch.ElapsedMilliseconds);
     }
   }
   int caller=Thread.CurrentThread.ManagedThreadId;
   foreach(bool system in new[]{false,true})foreach(string stage in new[]{"start","frame","drop"}){
     using(var entered=new ManualResetEventSlim()){
       var hung=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
       var sample=new DragProbe();
       int press=0,release=0,restore=0,drawn=0;
       bool held=false;
       CancellationToken expired=default(CancellationToken);
       Func<bool,Task<bool>> inspect=drop=>{
         if(stage!=(drop?"drop":"start"))return Task.FromResult(true);
         entered.Set();return hung.Task;
       };
       Func<Task> frame=()=>{
         drawn++;
         if(stage!="frame")return Task.FromResult(true);
         entered.Set();return hung.Task;
       };
       sample.review=inspect;sample.refresh=frame;
       var gesture=new SystemDrag{
         ready=p=>true,current=down=>down==held,move=q=>{},verify=(drop,expiry)=>inspect(drop),
         press=()=>{held=true;press++;},release=()=>{
           if(Thread.CurrentThread.ManagedThreadId==caller)throw new Exception("inline release on caller");
           held=false;release++;
         },sent=()=>{},restore=()=>restore++,
         display=(q,token)=>{expired=token;return frame();}
       };
       var work=TrackDrag(stop=>{
         sample.dragStop=stop;
         return system?gesture.Run(sample.start,sample.end,0,stop):sample.Play();
       });
       try{
         if(!entered.Wait(4000))throw new Exception("pending drag callback missing "+stage);
         seq++;
         if(InterruptDrag())throw new Exception("a later request cancelled the wrong drag");
         seq--;
         var elapsed=System.Diagnostics.Stopwatch.StartNew();
         if(!InterruptDrag())throw new Exception("no active drag to cancel");
         if(Task.WhenAny(work,Task.Delay(1500)).GetAwaiter().GetResult()!=work)
           throw new Exception("drag waited for unresolved callback "+stage);
         try{work.GetAwaiter().GetResult();throw new Exception("late callback reported success");}
         catch(OperationCanceledException){}
         int count=stage=="start"?0:1;
         bool released=system?!held&&release==count&&press==count&&restore==0:
           sample.releases==count&&sample.cancels==count;
         bool revoked=stage!="frame"||(system?expired:sample.lastRefresh).IsCancellationRequested;
         Assert(released&&revoked&&!InterruptDrag()&&drawn==(stage=="start"?0:stage=="frame"?1:23)&&!hung.Task.IsCompleted,
           "interrupt system="+system+" stage="+stage+" cancelMs="+elapsed.ElapsedMilliseconds+
           " release="+count+" frames="+drawn+" providerStillPending=True");
       }finally{hung.TrySetResult(true);}
       if(held||release>1||sample.releases>1||restore!=0)throw new Exception("late result moved cursor");
     }
   }
 }
 // Original fixed-frame cadence for comparison with adaptive pacing.
 static int DragWait(int step,int duration,long elapsed,ref long due){
   due=Math.Max(elapsed,due+DragDelay(step,duration));
   return (int)(due-elapsed);
 }
 static void CheckPaintSchedule(){
   foreach(int duration in new[]{165,265,530}){
     foreach(int response in new[]{0,5,8,12,16,25,35,80}){
       var schedule=new DragPaintSchedule();
       long baseline=0,due=0,now=0;
       int painted=0,last=-1;
       for(int step=0;step<=dragSteps;step++){
         long start=now;
         bool draw=schedule.Draw(step,duration,now);
         if(!draw&&(step<2||step>=dragSteps-1||last!=step-1))throw new Exception("unbounded frame gap");
         if(draw){painted++;last=step;now+=response;}
         baseline+=response;
         if(step==dragSteps)break;
         baseline+=DragWait(step,duration,baseline,ref due);
         now+=schedule.Delay(step,duration,now,start);
         if(now-start<(DragDelay(step,duration)+1)/2)throw new Exception("input burst after slow paint");
       }
       if(now>baseline||last!=dragSteps||response<=duration/dragSteps&&(painted!=23||now!=duration+response)||
          duration==265&&response==16&&(painted>=23||now>=baseline))
         throw new Exception("paint schedule regression ms="+duration+" cost="+response+" old="+baseline+" new="+now);
       Console.WriteLine("OK paint simulation ms="+duration+" cost="+response+" old="+baseline+" new="+now+" drawn="+painted);
     }
     for(int blocked=0;blocked<dragSteps;blocked++){
       var schedule=new DragPaintSchedule();
       long now=0;
       for(int i=0;i<=dragSteps;i++){
         if(!schedule.Draw(i,duration,now))throw new Exception("isolated stall consumed following paint");
         if(i==dragSteps)break;
         long start=now;
         if(i==blocked)now+=180;
         now+=schedule.Delay(i,duration,now,start);
       }
     }
   }
   Assert(true,"66 isolated stalls did not cause a paint burst or remove a later frame");
 }
 static void CheckSystemPaint(){
   var start=new POINT{x=-751,y=-89};var end=new POINT{x=404,y=395};
   int moves=0,paints=0,last=0,down=0,up=0,restored=0;
   bool held=false;
   var gesture=new SystemDrag{
     ready=q=>true,current=expected=>expected==held,
     verify=(drop,expiry)=>Task.FromResult(drop==held),
     move=q=>{
       if(held!=(moves>0)||Movement(q,Along(start,end,moves++)))throw new Exception("lost system move");
     },
     press=()=>{held=true;down++;},release=()=>{held=false;up++;},
     sent=()=>{},restore=()=>restored++,
     display=(q,ct)=>{
       if(!held||moves<=last||moves-last>2||Movement(q,Along(start,end,moves-1)))
         throw new Exception("system paint out of order");
       last=moves;paints++;
       Thread.Sleep(16);return Task.FromResult(true);
     }
   };
   gesture.Run(start,end,265).GetAwaiter().GetResult();
   Assert(last==23&&moves==23&&paints>=13&&down==1&&up==1&&!held&&restored==1,
     "paced system drag preserves every move and final paint");
 }
 public static void CheckDragTiming(){
   CheckSystemPaint();
   CheckDragInterruption();
   CheckPaintSchedule();
   var synchronous=new DragProbe{refresh=()=>{Thread.Sleep(430);return Task.FromResult(true);}};
   try{synchronous.Play().GetAwaiter().GetResult();throw new Exception("late cursor frame accepted");}
   catch(TimeoutException){}
   Assert(synchronous.frames==1&&synchronous.cancels==1&&synchronous.releases==1&&synchronous.lastRefresh.IsCancellationRequested,
     "late synchronous frame aborted before second move and released once");
   foreach(int duration in new[]{165,265,530}){
     long due=0,now=0;
     for(int i=0;i<dragSteps;i++){
       now+=5;
       now+=DragWait(i,duration,now,ref due);
     }
     Assert(now==duration,"all frame costs included in nominal schedule ms="+duration);
     now+=170;
     if(DragWait(0,duration,now,ref due)!=0||DragWait(1,duration,now,ref due)!=DragDelay(1,duration))
       throw new Exception("overdue movement burst");
     ClientDrag.CheckDuration(duration+1200,duration);
     try{ClientDrag.CheckDuration(duration+1201,duration);throw new Exception("deadline ignored");}
     catch(TimeoutException){}
   }
   Assert(true,"after a missed slot the next frame has a full interval, late deadline rejected");
   foreach(double factor in new[]{1.0,1.25,1.5,2.0}){
     var scale=System.Windows.Media.Matrix.Identity;
     scale.Scale(1/factor,1/factor);
     var point=new POINT{x=-1733,y=884};
     var tip=DragTip(point,scale,scale);
     if(Math.Abs(tip.X*factor-point.x)>.0001||Math.Abs(tip.Y*factor-point.y)>.0001)
       throw new Exception("drag tip projection");
     var changed=scale;changed.Scale(1.25,1.25);
     try{DragTip(point,scale,changed);throw new Exception("scale change ignored");}
     catch(OperationCanceledException){}
   }
   Assert(true,"negative cursor coordinates at four scales and cancellation on transform change");
   new DragProbe().Play().GetAwaiter().GetResult();
   var clock=System.Diagnostics.Stopwatch.StartNew();
   long response=0;
   var paced=new DragProbe{refresh=()=>{
     long start=clock.ElapsedMilliseconds;
     Thread.Sleep(5);
     response+=clock.ElapsedMilliseconds-start;
     return Task.FromResult(true);
   }};
   paced.Play(265).GetAwaiter().GetResult();
   Assert(paced.frames==23&&paced.displayed>=13&&paced.lastPaint==23&&paced.readyChecks==3*(dragSteps+1)+4&&
     paced.releases==1&&paced.cancels==0,
     "cursor nominalMs=265 elapsedMs="+clock.ElapsedMilliseconds+" responseMs="+response+" moves="+paced.frames+
     " displayed="+paced.displayed+" readyChecks="+paced.readyChecks);
   foreach(bool shift in new[]{false,true}){
     var slow=new DragProbe{refresh=()=>{Thread.Sleep(16);return Task.FromResult(true);}};
     if(shift)slow.shiftAfter=8;else slow.stopAfter=8;
     try{slow.Play(265).GetAwaiter().GetResult();throw new Exception("late drag ignored interruption");}
     catch(OperationCanceledException){}
     Assert(slow.frames==8&&slow.lastPaint<8&&slow.releases==1&&slow.cancels==1,
       "slow paint preserves per-move veto shift="+shift+" moves="+slow.frames+" drawn="+slow.displayed);
   }
   using(var entered=new ManualResetEventSlim()){
     var frozen=new TaskCompletionSource<bool>();
     var blocked=new DragProbe{refresh=()=>{entered.Set();return frozen.Task;}};
     var active=blocked.Play(265);
     if(!entered.Wait(3000))throw new Exception("display did not start");
     clock.Restart();
     bool finished=Task.WhenAny(active,Task.Delay(1500)).GetAwaiter().GetResult()==active;
     long elapsed=clock.ElapsedMilliseconds;
     if(!finished)blocked.stopAfter=1;
     frozen.SetResult(true);
     try{active.GetAwaiter().GetResult();throw new Exception("stalled cursor reported success");}
     catch(TimeoutException){}catch(OperationCanceledException){}
     Console.WriteLine("OK observed blocked frame finished="+finished+" waitMs="+elapsed+" cancels="+blocked.cancels+" releases="+blocked.releases);
     Assert(finished&&blocked.frames==1&&blocked.cancels==1&&blocked.releases==1&&blocked.lastRefresh.IsCancellationRequested,
       "blocked display released receiver without waiting for UI");
   }
   var dispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;
   int painted=0;
   var stale=PostDragFrame(dispatcher,()=>painted++,CancellationToken.None,15);
   Thread.Sleep(45);LayoutPump(35);
   if(!stale.IsCompleted)throw new Exception("missing stale frame");
   try{stale.GetAwaiter().GetResult();throw new Exception("late dispatcher draw accepted");}
   catch(TimeoutException){}
   Assert(painted==0,"dispatcher refuses expired draw even without timer callback");
   var queued=new DragProbe();
   queued.refresh=()=>PostDragFrame(dispatcher,()=>painted++,queued.lastRefresh);
   var work=queued.Play(165);
   if(Task.WhenAny(work,Task.Delay(3000)).GetAwaiter().GetResult()!=work)throw new Exception("stalled dispatcher kept button down");
   try{work.GetAwaiter().GetResult();throw new Exception("expired UI callback accepted");}
   catch(TimeoutException){}
   LayoutPump(45);
   Assert(painted==0&&queued.frames==1&&queued.cancels==1&&queued.releases==1,
     "expired dispatcher frame never painted after the queue resumed");
   var next=new DragProbe();
   next.Play().GetAwaiter().GetResult();
   Assert(next.frames==23&&next.displayed==23&&next.releases==1,"next drag unaffected by late frame");
 }
 static void CheckDragWriteDeadline(){
   foreach(bool cancel in new[]{false,true})
   foreach(bool inside in new[]{false,true}){
     using(var stop=new CancellationTokenSource())
     using(var entered=new ManualResetEventSlim())
     using(var resume=new ManualResetEventSlim()){
       int writes=0,overlap=0;
       var active=ExclusiveDrag(()=>BoundedDragWrite(()=>true,valid=>{
         if(inside)Interlocked.Increment(ref writes);
         entered.Set();
         if(!resume.Wait(5000))throw new Exception("late write barrier");
         if(!inside&&valid())Interlocked.Increment(ref writes);
         throw new IOException("late provider fault");
       },stop.Token,cancel?3000:300));
       try{
         if(!entered.Wait(2000))throw new Exception("write did not reach barrier");
         if(cancel)stop.Cancel();
         if(Task.WhenAny(active,Task.Delay(1800)).GetAwaiter().GetResult()!=active)
           throw new Exception("UI would still wait for the provider");
         try{active.GetAwaiter().GetResult();throw new Exception("late provider success");}
         catch(OperationCanceledException){if(!cancel)throw;}
         catch(TimeoutException){if(cancel)throw;}
         try{ExclusiveDrag(()=>{overlap++;return Task.FromResult(true);}).GetAwaiter().GetResult();}
         catch(Exception error){if(!error.Message.Contains("上次拖动"))throw;}
         if(overlap!=0||dragGate.CurrentCount!=0)throw new Exception("overlapping drag accepted");
       }finally{resume.Set();}
       if(!SpinWait.SpinUntil(()=>dragGate.CurrentCount==1,3000))throw new Exception("late write retained gate");
       ExclusiveDrag(()=>{overlap++;return Task.FromResult(true);}).GetAwaiter().GetResult();
       Assert(overlap==1&&writes==(inside?1:0)&&dragGate.CurrentCount==1,
         "provider returned late cancel="+cancel+" alreadyDispatched="+inside+" writes="+writes+" no replay");
     }
   }
 }
 static void CheckSystemDrag(){
   var start=new POINT{x=-751,y=-89};var end=new POINT{x=404,y=395};
   foreach(string fault in new[]{"duringReady","duringRestore"}){
     int up=0,restore=0;bool owned=true,held=false;
     var simulated=new SystemDrag{
       ready=p=>{if(up>0&&fault=="duringReady")owned=false;return true;},
       current=down=>owned&&held==down,move=q=>{},verify=(drop,expiry)=>Task.FromResult(true),
       press=()=>held=true,release=()=>{held=false;up++;},sent=()=>{},
       restore=()=>{restore++;owned=false;},display=(q,ct)=>Task.FromResult(true)
     };
     try{simulated.Run(start,end,0).GetAwaiter().GetResult();throw new Exception("late takeover accepted");}
     catch(OperationCanceledException){}
     Assert(up==1&&!held&&restore==(fault=="duringReady"?0:1),"post-release takeover "+fault);
   }
   int caller=Thread.CurrentThread.ManagedThreadId;
   foreach(string fault in new[]{"none","start","hover","source","beforeDown","target","beforeUp","takeover","stuck","lost","checkFailed","lateInput","releaseInput","releaseWindow"}){
     int moves=0,presses=0,releases=0,restores=0,stamps=0,drawn=0,checks=0;
     int finalOwnership=0;
     bool valid=fault!="start",held=false,owned=true;
     var blocked=new TaskCompletionSource<bool>();
     var gesture=new SystemDrag{
       ready=p=>valid,
       current=expectedDown=>{
         if(fault=="checkFailed"&&held)throw new IOException("simulated query failure");
         if(fault=="lateInput"&&checks==2&&++finalOwnership==2)owned=false;
         if(held!=expectedDown)throw new Exception("unexpected button state");
         return owned;
       },
       verify=(drop,expiry)=>{
         if(drop!=held||drop!=(checks++==1)||moves!=(drop?23:1))throw new Exception("wrong contact review");
         if(fault==(drop?"beforeUp":"beforeDown"))valid=false;
         if(drop&&fault=="lost")owned=false;
         return Task.FromResult(fault!=(drop?"target":"source"));
       },
       move=q=>{
         if(Thread.CurrentThread.ManagedThreadId==caller||!valid||!owned||held!=(moves>0)||
           Movement(q,Along(start,end,moves++)))throw new Exception("system drag sequence");
         if(fault=="hover")valid=false;
       },
       press=()=>{presses++;held=true;},
       release=()=>{releases++;held=false;if(fault=="releaseInput")owned=false;if(fault=="releaseWindow")valid=false;},
       restore=()=>{if(held||!owned)throw new Exception("unsafe restore");restores++;},
       sent=()=>stamps++,
       display=(q,token)=>{
         if(!held||Movement(q,Along(start,end,drawn++)))throw new Exception("cursor desynchronized");
         if(fault=="takeover"&&drawn==9)owned=false;
         return fault=="stuck"?blocked.Task:Task.FromResult(true);
       }
     };
     bool complete=false;
     try{gesture.Run(start,end,0).GetAwaiter().GetResult();complete=true;}
     catch(OperationCanceledException){if(fault=="stuck"||fault=="checkFailed")throw;}
     catch(TimeoutException){if(fault!="stuck")throw;}
     catch(IOException){if(fault!="checkFailed")throw;}
     finally{blocked.TrySetResult(true);}
     bool down=fault!="start"&&fault!="hover"&&fault!="source"&&fault!="beforeDown";
     bool retained=owned&&fault!="checkFailed"&&fault!="releaseWindow";
     int expected=!down?(fault=="start"?0:1):fault=="takeover"?9:fault=="stuck"||fault=="checkFailed"?1:23;
     Assert(complete==(fault=="none")&&!held&&presses==(down?1:0)&&releases==presses&&moves==expected&&
       stamps==(down?(retained||fault=="releaseInput"||fault=="releaseWindow"?2:1):0)&&restores==(retained?1:0)&&(!complete||drawn==23&&checks==2),
       "simulated system drag "+fault+" moves="+moves+" releases="+releases+" restores="+restores);
   }
 }
 // No HWND or pointer. Simulate the actual origin and hotspot read back
 // after Windows moves the overlay to a monitor with another scale.
 sealed class SimulatedOverlay {
   internal double factor;
   internal POINT corner;
   internal int writes,reads;
   internal bool current=true,stuck;
   internal Action onMove;
   internal CursorSurface Read(){
     reads++;
     var matrix=System.Windows.Media.Matrix.Identity;
     matrix.Scale(factor,factor);
     var offset=CursorOffset(matrix);
     return new CursorSurface{corner=corner,tip=new POINT{x=corner.x+offset.x,y=corner.y+offset.y}};
   }
   internal CursorSurfaceMover Bind(){
     return new CursorSurfaceMover{active=()=>current,sample=Read,position=p=>{
       writes++;
       if(!stuck)corner=p;
       if(onMove!=null)onMove();
     }};
   }
 }
 static void CheckCursorContinuation(){
   var from=new POINT{x=-800,y=-110};
   var to=new POINT{x=720,y=464};
   var box=new System.Windows.Rect(from.x-10,from.y-5,20,10);
   foreach(bool animate in new[]{true,false})
   foreach(bool afterMove in new[]{true,false})
   foreach(string cause in new[]{"timeout","stop","retire","nested","ok"}){
     using(var expiry=new CancellationTokenSource()){
       var overlay=new SimulatedOverlay{factor=1};
       var flight=travel=new CursorTravel(null,System.Windows.Media.Matrix.Identity,from,from,0,box){mover=overlay.Bind()};
       flight.Start();
       bool live=true,triggered=false,rejected=false;
       var drawFrame=ContinueCursor(flight,box,to,animate,()=>live);
       Action interrupt=()=>{
         if(triggered)return;
         triggered=true;
         if(cause=="timeout")expiry.Cancel();
         if(cause=="stop")live=false;
         if(cause=="retire")RetireFlight();
         if(cause=="nested"){
           try{drawFrame(to,CancellationToken.None);throw new Exception("nested frame accepted");}
           catch(OperationCanceledException){}
         }
       };
       int baseline=overlay.writes;
       flight.mover.sample=()=>{
         var surface=overlay.Read();
         if(!afterMove)interrupt();
         return surface;
       };
       overlay.onMove=()=>{overlay.factor=1.5;if(afterMove)interrupt();};
       try{
         try{drawFrame(to,expiry.Token);}catch(OperationCanceledException){rejected=true;}
         if(rejected){
           live=true;
           try{drawFrame(to,CancellationToken.None);throw new Exception("retired frame replayed");}
           catch(OperationCanceledException){}
         }
         Assert(triggered&&rejected==(cause!="ok")&&overlay.writes-baseline==(rejected?(afterMove?1:0):2)&&
           (rejected||!Movement(overlay.Read().tip,to)),
           "drag correction animate="+animate+" afterMove="+afterMove+" cause="+cause);
       }finally{RetireFlight();}
     }
   }
   foreach(bool animate in new[]{true,false})
   foreach(string fault in new[]{"none","resized","pickup","drift","stop","retarget","scale","cancel"}){
     var sim=new SimulatedOverlay{factor=1.25};
     var approach=travel=new CursorTravel(null,System.Windows.Media.Matrix.Identity,from,from,0,box){mover=sim.Bind()};
     approach.Start();
     bool current=true,complete=false;
     int frames=0;
     var approved=box;
     if(fault=="resized")approved.Inflate(1,1);
     if(fault=="pickup")sim.corner.x++;
     int before=sim.writes;
     try{
       var draw=ContinueCursor(approach,approved,to,animate,()=>current);
       for(int i=0;i<=dragSteps;i++){
         if(i==8){
           if(fault=="drift")sim.corner.y++;
           if(fault=="stop")current=false;
           if(fault=="retarget")RetireFlight();
           if(fault=="cancel")approach.Cancel();
           if(fault=="scale")sim.factor=1.75;
         }
         before=sim.writes;
         var point=Along(from,to,i);
         draw(point,CancellationToken.None);
         if(Movement(sim.Read().tip,animate||i==dragSteps?point:from))throw new Exception("drag cursor drift");
         if((i==0||(!animate&&i<dragSteps))&&sim.writes!=before)throw new Exception("redundant drag placement");
         frames++;
       }
       complete=true;
     }catch(OperationCanceledException){
       if(sim.writes!=before)throw new Exception("stale frame moved cursor");
     }finally{RetireFlight();}
     Assert(complete==(fault=="none")&&frames==(complete?dragSteps+1:fault=="pickup"||fault=="resized"?0:8),
       "same overlay drag animate="+animate+" fault="+fault+" frames="+frames);
   }
 }
 static void CheckLandingAtDispatch(){
   var goal=new POINT{x=-68,y=204};
   foreach(string reason in new[]{"ok","drift","scale","replacement","cancel","detached","stall","stop","edit"}){
     var simulated=new SimulatedOverlay{factor=1.25};
     var flight=travel=new CursorTravel(null,System.Windows.Media.Matrix.Identity,goal,goal,0){mover=simulated.Bind()};
     flight.Start();
     var check=BindLanding(flight,goal);
     var call=new NavigationCall(landing:check);
     if(reason=="drift")simulated.corner.y--;
     if(reason=="scale")simulated.factor=1.5;
     if(reason=="detached")simulated.current=false;
     if(reason=="cancel")flight.Cancel();
     if(reason=="replacement"){
       travel=new CursorTravel(null,System.Windows.Media.Matrix.Identity,goal,goal,0){mover=simulated.Bind()};
       travel.Start();
     }
     int sent=0,reads=simulated.reads,writes=simulated.writes;
     using(var entered=new ManualResetEventSlim()){
       var pending=call.Run(()=>{
         entered.Set();
         call.Dispatch();Interlocked.Increment(ref sent);return true;
       });
       if(!entered.Wait(1500))throw new Exception("landing worker did not start");
       if(reason=="stop")call.Cancel();
       if(reason=="edit")RecordInputChange();
       if(reason=="stall"){
         if(Task.WhenAny(pending,Task.Delay(2000)).GetAwaiter().GetResult()!=pending)
           throw new Exception("landing stalled");
         LayoutPump(20);
       }else for(int tick=0;tick<150&&!pending.IsCompleted;tick++)LayoutPump(10);
       bool ok=false;
       try{ok=pending.GetAwaiter().GetResult();}catch(OperationCanceledException){}
       Assert(ok==(reason=="ok")&&sent==(ok?1:0)&&writes==simulated.writes&&
         (reason!="stall"||reads==simulated.reads),"landing at dispatch "+reason);
     }
     RetireFlight();
   }
 }
 static void CheckArrivalWait(){
   var dispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;
   var previous=SynchronizationContext.Current;
   SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher));
   try{
     var a=new POINT{x=-300,y=-75};var b=new POINT{x=795,y=425};
     const int start=int.MaxValue-120;
     Assert(CursorTravel.TimelyLanding(start,unchecked(start+399))&&
       !CursorTravel.TimelyLanding(start,unchecked(start+400)),"arrival handoff 399/400 ms across tick rollover");
     foreach(string cause in new[]{"render","fallback","instant","cancel","failed","late","replace","queuedStop","drift","detached","scale","queueStall","readStall","oldPreview"}){
       var sim=new SimulatedOverlay{factor=1.25};
       var flight=travel=new CursorTravel(null,System.Windows.Media.Matrix.Identity,a,b,
         cause=="instant"||cause=="readStall"||cause=="oldPreview"?0:265){mover=sim.Bind()};
       flight.Advance(0);
       if(cause=="oldPreview")Thread.Sleep(440);
       if(cause=="readStall")flight.mover.sample=()=>{Thread.Sleep(440);return sim.Read();};
       var wait=flight.WaitForArrival();
       if(wait.IsCompleted)throw new Exception("inline arrival "+cause);
       if(cause=="cancel")RetireFlight();
       else{
         if(cause=="failed")sim.stuck=true;
         try{flight.Advance(cause=="late"?665:cause=="fallback"?305:265);}
         catch(OperationCanceledException){if(cause!="failed"&&cause!="late")throw;}
         if(cause=="replace"){
           RetireFlight();
           var other=travel=new CursorTravel(null,System.Windows.Media.Matrix.Identity,b,b,0){mover=sim.Bind()};
           other.Advance(0);
         }
         if(cause=="drift")sim.corner.x++;
         if(cause=="detached")sim.current=false;
         if(cause=="scale")sim.factor=1.75;
         if(cause=="queuedStop")dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,(Action)RetireFlight);
       }
       int writes=sim.writes,reads=sim.reads;
       if(cause=="queueStall")Thread.Sleep(440);
       if(wait.Status==TaskStatus.RanToCompletion)throw new Exception("arrival ran inside frame "+cause);
       var clock=System.Diagnostics.Stopwatch.StartNew();
       while(!wait.IsCompleted&&clock.ElapsedMilliseconds<1500)LayoutPump(5);
       if(!wait.IsCompleted)throw new TimeoutException("arrival wait "+cause);
       bool ok=false;
       try{wait.GetAwaiter().GetResult();ok=true;}catch(OperationCanceledException){}
       if(cause=="queueStall"&&sim.reads!=reads)throw new Exception("stale handoff read the overlay");
       if((cause=="queueStall"||cause=="readStall")&&flight.Current)throw new Exception("stale landing kept alive");
       Assert(ok==(cause=="render"||cause=="fallback"||cause=="instant"||cause=="oldPreview")&&writes==sim.writes,
         "arrival after dispatcher input, no extra move "+cause);
       RetireFlight();
     }
   }finally{RetireFlight();SynchronizationContext.SetSynchronizationContext(previous);}
 }
 public static void CheckPixelTravel(){
   CheckArrivalWait();
   CheckLandingAtDispatch();
   CheckCursorContinuation();
   int routes=0,samples=0,changes=0;
   var origin=new POINT{x=-1987,y=1187};var goal=new POINT{x=1399,y=-873};
   foreach(string cause in new[]{"offset","scale","late","reverse","retired","lostAfterArrival"}){
     var overlay=new SimulatedOverlay{factor=1.0};
     var flight=new CursorTravel(null,System.Windows.Media.Matrix.Identity,origin,goal,265){mover=overlay.Bind()};
     flight.Advance(0);flight.Advance(116);
     if(cause=="lostAfterArrival")flight.Advance(265);
     var corner=overlay.corner;int count=overlay.writes;
     if(cause=="offset"||cause=="lostAfterArrival")overlay.corner.x++;
     if(cause=="scale")overlay.factor=1.25;
     if(cause=="retired")flight.Cancel();
     if(cause=="reverse"){
       try{flight.Advance(115);throw new Exception("time reversal accepted");}
       catch(OperationCanceledException){}
     }
     if(flight.Reached(goal,cause=="late"?665:265))throw new Exception("unexpected landing "+cause);
     overlay.corner=corner;overlay.factor=1.0;
     Assert(!flight.Reached(goal,300)&&overlay.writes==count,"flight retired without reposition "+cause);
   }
   var factors=new[]{1.0,1.25,1.5,1.75,2.0};
   foreach(double from in factors)
   foreach(double to in factors)
   foreach(bool reverse in new[]{false,true})
   foreach(int duration in new[]{0,165,265,390,530}){
     var a=reverse?goal:origin;var b=reverse?origin:goal;
     var view=new SimulatedOverlay{factor=from};
     bool crossed=false;
     view.onMove=()=>{
       if(!crossed&&(reverse?view.corner.x<0:view.corner.x>0)){
         crossed=true;view.factor=to;
       }
     };
     var move=new CursorTravel(null,System.Windows.Media.Matrix.Identity,a,b,duration){mover=view.Bind()};
     var last=a;
     for(int i=0;i<=40;i++){
       double t=i*duration/40.0;
       if(i<40&&duration>0&&move.Reached(b,t))throw new Exception("early arrival");
       var expected=move.Frame(t);
       move.Advance(t);
       var tip=view.Read().tip;
       if(Movement(expected,tip)||(reverse?tip.x>last.x||tip.y<last.y:tip.x<last.x||tip.y>last.y))
         throw new Exception("physical trajectory drifted");
       if(duration>0&&i==20&&(tip.x!=(a.x+b.x)/2||tip.y!=(a.y+b.y)/2))throw new Exception("independent axes drifted");
       last=tip;samples++;
     }
     int before=view.writes;
     if(!crossed||!move.Reached(b,duration+200)||move.Reached(a,duration+200)||Movement(last,b))
       throw new Exception("wrong terminal pixel");
     view.corner.x++;
     if(move.Reached(b,duration+300)||view.writes!=before)throw new Exception("drift repaired after arrival");
     if(from!=to)changes++;
     routes++;
   }
   Assert(routes==250&&changes==200&&samples==10250,
     "signed pixel paths="+routes+" mixed scales="+changes+" samples="+samples+" four durations and reduced motion, one-pixel drift refused");
   var mixed=new SimulatedOverlay{factor=1.0};
   mixed.onMove=()=>mixed.factor=1.75;
   mixed.Bind().Place(origin);
   Assert(mixed.writes==2&&!Movement(mixed.Read().tip,origin),"cross-monitor hotspot corrected after native move");
   foreach(string reason in new[]{"stuck","driftX","driftY","oscillate","interrupted","invalidScale","detached"}){
     var sim=new SimulatedOverlay{factor=1.0,stuck=reason=="stuck"};
     if(reason=="driftX")sim.onMove=()=>{if(sim.writes==1)sim.corner.x++;};
     if(reason=="driftY")sim.onMove=()=>{if(sim.writes==1)sim.corner.y--;};
     if(reason=="oscillate")sim.onMove=()=>sim.factor=sim.factor==1?2:1;
     if(reason=="interrupted")sim.onMove=()=>sim.current=false;
     if(reason=="invalidScale")sim.factor=0;
     if(reason=="detached")sim.current=false;
     var path=new CursorTravel(null,System.Windows.Media.Matrix.Identity,origin,goal,165){mover=sim.Bind()};
     try{path.Advance(165);throw new Exception("unverified landing accepted");}
     catch(OperationCanceledException){}
     Assert(!path.Reached(goal,1000)&&sim.writes==(reason=="oscillate"?2:reason=="invalidScale"||reason=="detached"?0:1),
       "failed placement retired without retry "+reason);
   }
   var swapped=new SimulatedOverlay{factor=1.0};
   var first=travel=new CursorTravel(null,System.Windows.Media.Matrix.Identity,origin,goal,0){mover=swapped.Bind()};
   first.Start();
   var nextTrip=new CursorTravel(null,System.Windows.Media.Matrix.Identity,goal,goal,0){mover=swapped.Bind()};
   first.mover.sample=()=>{travel=nextTrip;return swapped.Read();};
   Assert(!first.Arrived(goal)&&nextTrip.Current,"same pixel replacement during final sample invalidates old flight");
   first.Cancel();RetireFlight();
   var model=new SimulatedOverlay{factor=1.25};
   var outbound=new CursorTravel(null,System.Windows.Media.Matrix.Identity,origin,goal,530){mover=model.Bind()};
   outbound.Advance(137);
   var lastTip=model.Read().tip;
   outbound.Cancel();
   int saved=model.writes;
   outbound.Advance(600);
   var inbound=new CursorTravel(null,System.Windows.Media.Matrix.Identity,lastTip,origin,265){mover=model.Bind()};
   inbound.Advance(0);
   Assert(!outbound.Reached(goal,600)&&!Movement(model.Read().tip,lastTip)&&model.writes==saved,
     "cancelled frame cannot jump or replace the start of a retargeted flight");
   Assert(inbound.Reached(origin,300)&&inbound.Reached(origin,500)&&model.writes==saved+1,
     "late render completes the current flight once");
   var cancelled=new CursorTravel(null,System.Windows.Media.Matrix.Identity,origin,goal,0){mover=model.Bind()};
   var box=new System.Windows.Rect(goal.x-30,goal.y-12,60,24);
   var replacement=new CursorTravel(null,System.Windows.Media.Matrix.Identity,origin,goal,0,box){mover=model.Bind()};
   travel=cancelled;cancelled.Start();RetireFlight();travel=replacement;replacement.Start();
   try{
     try{RequireArrival(cancelled,goal);throw new Exception("old flight identity accepted");}
     catch(OperationCanceledException){}
     RequireArrival(replacement,goal);
     Assert(true,"same overlay and target, only the new flight is eligible");
     var resized=box;resized.Inflate(1,1);
     Assert(PreviewArrived(replacement,box)&&!PreviewArrived(replacement,resized)&&!PreviewArrived(cancelled,box),
       "only the original control rectangle can reuse the navigation preview even at the same center");
     var delivery=new Transfer{ole=true,destination=goal,previewFlight=cancelled};
     Assert(!DropPreviewCurrent(delivery),"file drag rejects a retired preview");
     delivery.previewFlight=replacement;
     Assert(DropPreviewCurrent(delivery),"file drag accepts the original visible destination");
     model.corner.x++;
     Assert(!PreviewArrived(replacement,box)&&!DropPreviewCurrent(delivery),"navigation and file drag refuse one-pixel drift");
     model.corner.x--;
   }finally{RetireFlight();}
   var large=TileAnchor(new System.Windows.Rect(-1920,-1080,101,300));
   var small=TileAnchor(new System.Windows.Rect(-3,-2,1,1));
   Assert(large.x==-1880&&large.y==-1068&&small.x==-3&&small.y==-2,
     "layout keeps the title anchor inside signed bounds down to one pixel");
   var p=DesktopPoint(origin);var q=DesktopPoint(goal);
   Assert(PreviewGeometry(origin,goal,p,q,p,q)&&!PreviewGeometry(origin,goal,p,q,q,p)&&
     !PreviewGeometry(origin,goal,p,q,new System.Windows.Point(p.X+1,p.Y),q)&&
     !PreviewGeometry(origin,goal,p,q,p,new System.Windows.Point(q.X,q.Y-1))&&
     !PreviewGeometry(origin,goal,q,p,p,q),"both markers and path must land on the approved pixels");
   Assert(PreviewEndpoints(origin,goal,p,q)&&!PreviewEndpoints(origin,goal,q,p)&&
     !PreviewEndpoints(origin,goal,new System.Windows.Point(p.X,p.Y-1),q)&&
     !PreviewEndpoints(origin,goal,p,new System.Windows.Point(q.X+1,q.Y)),
     "both displayed endpoints bound to the intended pixels");
   var dispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;
   var readback=CheckDragTip(dispatcher,model.Bind(),goal);
   var clock=System.Diagnostics.Stopwatch.StartNew();
   while(!readback.IsCompleted&&clock.ElapsedMilliseconds<2000)LayoutPump(10);
   Assert(readback.GetAwaiter().GetResult(),"dispatcher verified last pixel after contact inspection");
   var changed=CheckDragTip(dispatcher,model.Bind(),goal);
   model.corner.y++;clock.Restart();
   while(!changed.IsCompleted&&clock.ElapsedMilliseconds<2000)LayoutPump(10);
   Assert(!changed.GetAwaiter().GetResult(),"late drift blocked before release");
   int reads=model.reads;
   var delayed=CheckDragTip(dispatcher,model.Bind(),goal);
   if(Task.WhenAny(delayed,Task.Delay(2500)).GetAwaiter().GetResult()!=delayed)
     throw new Exception("approval blocked by dispatcher");
   LayoutPump(25);
   Assert(!delayed.GetAwaiter().GetResult()&&reads==model.reads,"stalled dispatcher times out and drops queued check");
   foreach(bool dropping in new[]{false,true})
   using(var stop=new CancellationTokenSource())
   using(var wait=new DragClock(0,stop.Token)){
     var pendingCheck=wait.Contact((stage,expiry)=>CheckDragTip(dispatcher,model.Bind(),goal,expiry),dropping);
     stop.Cancel();
     try{pendingCheck.GetAwaiter().GetResult();throw new Exception("cancelled tip accepted");}
     catch(OperationCanceledException){}
     LayoutPump(25);
     Assert(reads==model.reads,"cancelled contact drops queued cursor query dropping="+dropping);
   }
   int visits=0;
   var slowRead=CheckCursor(dispatcher,()=>{visits++;Thread.Sleep(330);return true;});
   clock.Restart();
   while(!slowRead.IsCompleted&&clock.ElapsedMilliseconds<1800)LayoutPump(15);
   Assert(slowRead.IsCompleted&&!slowRead.GetAwaiter().GetResult()&&visits==1,
     "cursor read that completed after its deadline cannot confirm a drop");
 }
 static void CheckNamedDrag(){
   const string command="把「任务甲」拖到「已完成」";
   var intent=NamedDrag.Parse(command);
   foreach(var text in new[]{command,"请把控件任务甲拖到控件已完成","帮我将“任务甲”拖动至“已完成”。","把『任务甲』拖入『已完成』"}){
     var parsed=NamedDrag.Parse(text);
     if(parsed==null||parsed.from!="任务甲"||parsed.to!="已完成")throw new Exception("named drag syntax "+text);
   }
   Assert(NamedDrag.Parse("把选中的文件拖到接收窗口")==null&&NamedDrag.Parse("把缩放滑块拖到75%")==null&&
     NamedDrag.Parse("把画布拖到右边")==null&&NamedDrag.Parse("把「Task A」拖到「Done B」").from=="Task A",
     "Named drag quoted and spoken controls, preserved spaces, existing files, slider and freeform routes");
   foreach(var text in new[]{command+"然后提交",command+"接着打开帮助",command+"，再点击发送",
     "把「任务甲」拖到「密码」","把「任务甲」拖到「任务甲」","把「任务甲」拖到「已完成","把「任务甲」拖到「删\u200b除」"}){
     try{NamedDrag.Parse(text);throw new Exception("unsafe named drag "+text);}
     catch(FormatException){}
   }
   var source=new Item{id=0,kind="ListItem",name="任务甲",rect=new System.Windows.Rect(-1900,81,135,60)};
   var destination=new Item{id=1,kind="Group",name="已完成",rect=new System.Windows.Rect(-724,632,164,102)};
   var page=new View{area=new System.Windows.Rect(-1920,-100,1920,1080),controls=new System.Collections.Generic.List<Item>{source,destination}};
   var reply=intent.ResolvePair(page);
   var round=json.Deserialize<Reply>(json.Serialize(reply));
   var start=DragPoint(source.rect);var end=intent.Endpoint(page,round);
   if(round.action!="drag"||round.id!=0||round.text!="已完成"||!destination.rect.Contains(end.x,end.y))throw new Exception("named drag route");
   if(Movement(end,DragPoint(destination.rect)))throw new Exception("lost named control center");
   foreach(string side in new[]{"上","下","左","右"}){
     var directed=NamedDrag.Parse(command+"的"+side+"半部");
     var spoken=NamedDrag.Parse("把控件任务甲拖动到控件已完成的"+side+"半部分");
     var routed=json.Deserialize<Reply>(json.Serialize(directed.ResolvePair(page)));
     var pixel=spoken.Endpoint(page,routed);
     if(directed.side!=side||spoken.side!=side||!routed.message.Contains(side+"半部")||
        pixel.x!=(side=="左"?-683:side=="右"?-601:-642)||pixel.y!=(side=="上"?657:side=="下"?708:683))
       throw new Exception("wrong pixel for "+side);
   }
   var literal=NamedDrag.Parse("把「任务甲」拖到「已完成的下半部」");
   if(literal.to!="已完成的下半部"||literal.side!="")throw new Exception("literal control name split");
   var areaBefore=page.area;var boundsBefore=destination.rect;
   page.area=new System.Windows.Rect(-7680,-200,7680,4320);
   destination.rect=new System.Windows.Rect(-720.5,631.5,1,1);
   var tiny=intent.ResolvePair(page);
   var precise=intent.Endpoint(page,tiny);
   if(precise.x!=-720||precise.y!=632||!Movement(precise,DragEnd(tiny,page.area)))throw new Exception("missing narrow pixel correction");
   tiny.fromModel=true;
   FileRefusal(()=>intent.Endpoint(page,tiny),"已改变","named drag refuses model coordinates");
   tiny.fromModel=false;tiny.end[1]++;
   FileRefusal(()=>intent.Endpoint(page,tiny),"已改变","named drag refuses altered endpoint");
   destination.rect=new System.Windows.Rect(-720,632,1,1);
   FileRefusal(()=>NamedDrag.Parse(command+"的右半部").ResolvePair(page),"坐标","empty destination half");
   page.area=areaBefore;destination.rect=boundsBefore;
   var canvas=new System.Windows.Rect(0,0,200,100);
   Assert(MarkerFits(canvas,new System.Windows.Point(9,91))&&!MarkerFits(canvas,new System.Windows.Point(8.9,91))&&
     !MarkerFits(canvas,new System.Windows.Point(193,50)),"entire drag dots visible at preview");
   Console.WriteLine("PASS named drag exact pixels, four halves spoken and quoted, suffix in title, narrow 8K fractional negative desktop");
   var pair=intent.Pair(page.controls);
   var contacts=pair.Select(i=>new DragContact{runtime=new[]{11,i.id},bounds=i.rect,point=i==source?start:end,name=i.name}).ToArray();
   Func<Item,int[]> runtime=i=>new[]{11,i.id};
   Assert(intent.Matches(pair,contacts,runtime)&&!intent.Matches(pair,contacts,i=>new[]{11,7})&&
     !intent.Matches(null,contacts,runtime),"Named drag negative desktop, reply roundtrip, exact endpoint identities and incomplete scan");
   contacts[1].name="已更名";
   if(intent.Matches(pair,contacts,runtime))throw new Exception("named drag renamed");
   contacts[1].name=destination.name;contacts[1].bounds.Offset(1,0);
   if(intent.Matches(pair,contacts,runtime))throw new Exception("named drag moved");
   page.controls.Add(destination);
   FileRefusal(()=>intent.ResolvePair(page),"唯一","named drag ambiguous target rejected");
   page.controls.RemoveAt(2);source.originalName=source.name+"完整标题";
   FileRefusal(()=>intent.ResolvePair(page),"唯一","named drag truncated source rejected");
   source.originalName=null;destination.rect=source.rect;
   FileRefusal(()=>intent.ResolvePair(page),"过近","named drag overlapping endpoints rejected");
   destination.rect=new System.Windows.Rect(-20,3,40,30);
   FileRefusal(()=>intent.ResolvePair(page),"完整显示","named drag clipped target rejected");
 }
 public static void CheckIndependentDrag(){
   CheckNamedDrag();
   CheckDragWriteDeadline();
   using(var started=new ManualResetEventSlim())
   using(var resume=new ManualResetEventSlim())
   using(var stop=new CancellationTokenSource()){
     int writes=0,readbacks=0;
     var work=VerifyMove(()=>true,()=>true,()=>writes++,live=>{
       readbacks++;started.Set();resume.Wait(4000);return MoveRead.Arrived;
     },stop.Token);
     try{
       if(!started.Wait(3000))throw new Exception("missing move readback");
       stop.Cancel();
       if(Task.WhenAny(work,Task.Delay(900)).GetAwaiter().GetResult()!=work)throw new Exception("readback ignored stop");
       try{work.GetAwaiter().GetResult();throw new Exception("cancelled move reported success");}
       catch(OperationCanceledException){}
       Assert(dragRead.CurrentCount==0&&writes==1&&readbacks==1,"stop exits pending move readback, no overlap");
     }finally{resume.Set();}
     if(!SpinWait.SpinUntil(()=>dragRead.CurrentCount==1,3000))throw new Exception("late read retained gate");
   }
   foreach(string cause in new[]{"shift","input","exception","cancel","replaced"}){
     using(var stop=new CancellationTokenSource()){
       var probe=new DragProbe{dragStop=stop.Token};
       int owners=0;
       probe.onOwnership=()=>{
         if(++owners!=2)return;
         if(cause=="shift")probe.shiftAfter=probe.frames;
         if(cause=="input")probe.stopAfter=probe.frames;
         if(cause=="exception")probe.onCoordinate=()=>{throw new OperationCanceledException();};
         if(cause=="cancel")stop.Cancel();
         if(cause=="replaced")probe.replaceAfter=probe.frames;
       };
       probe.Reject();
       Assert(probe.frames==23&&probe.cancels==(cause=="replaced"?0:1)&&probe.releases==probe.cancels,
         "final owner query "+cause+" releases="+probe.releases);
     }
   }
   foreach(bool failedCancel in new[]{false,true}){
     var failed=new DragProbe{stopAfter=3,failedCancel=failedCancel,failedRelease=!failedCancel};
     try{failed.Play().GetAwaiter().GetResult();throw new Exception("missing cleanup error");}
     catch(InvalidOperationException e){if(!e.Message.Contains(failedCancel?"未确认取消":"未确认松开"))throw;}
     Assert(failed.frames==3&&failed.cancels==1&&failed.releases==1,"cleanup failure surfaced without retry cancel="+failedCancel);
   }
   var displaced=new DragProbe();
   displaced.onOwnership=()=>displaced.shiftAfter=displaced.frames;
   displaced.Reject();
   Assert(displaced.frames==23&&displaced.cancels==1&&displaced.releases==1,
     "coordinate changed during final owner query, cancel before button-up");
   var replaced=new DragProbe();
   replaced.onRelease=()=>replaced.replaceAfter=replaced.frames;
   replaced.Reject();
   Assert(replaced.frames==23&&replaced.cancels==0&&replaced.releases==1,
     "receiver replaced during release, continuation refused without replay");
   foreach(bool shifted in new[]{false,true}){
     var changedAtRelease=new DragProbe();
     changedAtRelease.onRelease=()=>{
       if(shifted)changedAtRelease.shiftAfter=changedAtRelease.frames;
       else changedAtRelease.stopAfter=changedAtRelease.frames;
     };
     changedAtRelease.Reject();
     Assert(changedAtRelease.frames==23&&changedAtRelease.releases==1&&changedAtRelease.cancels==0,
       "refused continuation after button-up without a second release, coordinate shift="+shifted);
   }
   int skipped=0;
   var expiredRead=ReadDragProvider(()=>{skipped++;return new DragInspection();},0).GetAwaiter().GetResult();
   Assert(expiredRead==null&&skipped==0&&dragRead.CurrentCount==1,"expired drag provider never scheduled");
   using(var stop=new CancellationTokenSource()){
     var late=new DragProbe{onRelease=()=>stop.Cancel(),dragStop=stop.Token};
     late.Reject();
     Assert(late.frames==23&&late.releases==1&&late.cancels==0,"stop during release cannot advance or repeat button-up");
   }
   CheckSystemDrag();
   CheckMovedControl();
   foreach(string fault in new[]{"none","source","target","stopBefore","stopAfter","shift","lost","timeout"}){
     var probe=new DragProbe();
     int reviews=0;
     probe.review=async drop=>{
       if(drop!=(reviews++==1)||probe.frames!=(drop?23:0)||probe.releases!=0)
         throw new Exception("independent drag review out of order");
       await Task.Yield();
       if(fault==(drop?"stopAfter":"stopBefore"))probe.stopAfter=probe.frames;
       if(drop&&fault=="shift")probe.shiftAfter=probe.frames;
       if(drop&&fault=="lost"){probe.replaceAfter=probe.stopAfter=probe.frames;}
       if(drop&&fault=="timeout")throw new TimeoutException("simulated contact timeout");
       return fault!=(drop?"target":"source");
     };
     if(fault=="none")probe.Play().GetAwaiter().GetResult();
     else try{probe.Reject();if(fault=="timeout")throw new Exception("expected timeout");}
          catch(TimeoutException){if(fault!="timeout")throw;}
     bool down=fault!="source"&&fault!="stopBefore";
     bool cleanup=down&&fault!="lost";
     Assert(reviews==(down?2:1)&&probe.frames==(down?23:0)&&probe.releases==(cleanup?1:0)&&
       probe.cancels==(cleanup&&fault!="none"?1:0),"independent drag contact review "+fault);
   }
   for(int flags=0;flags<16;flags++){
     bool allowed=PointerConsent((flags&1)!=0,(flags&2)!=0,(flags&4)!=0,(flags&8)!=0);
     if(allowed!=(flags==15))throw new Exception("unexpected system mouse consent");
   }
   Assert(true,"only a manual visible approval with this mouse option checked can move the system pointer");
   Assert(NeedsSystemPointer("right",true)&&NeedsSystemPointer("double",true)&&NeedsSystemPointer("scroll",false)&&
     NeedsSystemPointer("click",false)&&!NeedsSystemPointer("click",true)&&!NeedsSystemPointer("scroll",true)&&
     !NeedsSystemPointer("key",true)&&!NeedsSystemPointer("fill",false),"system mouse actions distinguished from native actions");
   var trip=new PointerTrip{home=new POINT{x=-1403,y=53},last=new POINT{x=414,y=-300},stamp=uint.MaxValue};
   uint previousStamp=baseline;
   try{
     baseline=12;
     try{trip.Publish(seq-1,12);throw new Exception("stale pointer stamp accepted");}
     catch(OperationCanceledException){}
     try{trip.Publish(seq,11);throw new Exception("overwrote changed input");}
     catch(OperationCanceledException){}
     Assert(baseline==12,"late pointer release preserves next request stamp");
     trip.Publish(seq,12);
     Assert(baseline==trip.stamp,"current pointer owner advances stamp");
   }finally{baseline=previousStamp;}
   Assert(!trip.CanRestore(trip.last,trip.stamp,false),"no return before placement");
   trip.moved=true;
   var user=trip.last;user.x++;
   Assert(trip.CanRestore(trip.last,trip.stamp,false)&&!trip.CanRestore(user,trip.stamp,false)&&
      !trip.CanRestore(trip.last,0,false)&&!trip.CanRestore(trip.last,trip.stamp,true),"restore only with unchanged pixel, input and released buttons");
   trip.last=trip.home;
   Assert(!trip.CanRestore(trip.home,trip.stamp,false),"no redundant pointer reposition");
   DragGeometryChecks();
   CheckCursorMotion();
   int reads=0,moves=0,caller=Thread.CurrentThread.ManagedThreadId;
   using(var entered=new ManualResetEventSlim())
   using(var resume=new ManualResetEventSlim()){
     var read=ReadDragProvider(live=>ReadEndpoints(new DragInspection(),new POINT{x=1},new POINT{x=2},live,p=>{
       Interlocked.Increment(ref reads);entered.Set();
       if(!resume.Wait(4000))throw new TimeoutException();
       return new DragContact{point=p};
     }),150);
     try{
       if(!entered.Wait(3000))throw new Exception("provider worker unavailable");
       var late=read.GetAwaiter().GetResult();
       var second=ReadDragProvider(()=>{reads++;return new DragInspection();}).GetAwaiter().GetResult();
       Assert(late==null&&second==null&&reads==1,"slow drag inspection timed out without overlapping reads");
     }finally{resume.Set();}
     if(!SpinWait.SpinUntil(()=>dragRead.CurrentCount==1,3000))throw new Exception("provider gate retained");
     Assert(reads==1,"expired source inspection did not query destination after late return");
   }
   foreach(int expireAt in new[]{0,1,2,3}){
     int count=0;
     var inspection=ReadEndpoints(new DragInspection(),new POINT{x=1},new POINT{x=2},()=>count<expireAt,
       p=>{count++;return new DragContact{point=p};});
     Assert(count==Math.Min(expireAt,2)&&(expireAt<3?inspection==null:
       inspection!=null&&inspection.contacts[0].point.x==1&&inspection.contacts[1].point.x==2),
       "drag endpoint deadline after reads="+expireAt);
   }
   Assert(ReadDragProvider(()=>new DragInspection()).GetAwaiter().GetResult()!=null,"inspection available after late result");
   try{MoveDragTarget(()=>false,()=>moves++).GetAwaiter().GetResult();throw new Exception("late move accepted");}
   catch(OperationCanceledException){}
   MoveDragTarget(()=>true,()=>{
     if(Thread.CurrentThread.ManagedThreadId==caller)throw new Exception("move blocked caller");
     moves++;
   }).GetAwaiter().GetResult();
   Assert(moves==1,"direct move rechecked on worker, cancelled request skipped, valid request sent once");
   int savedSpeed=opt.speed;
   try{
     for(int speed=0;speed<3;speed++){
       opt.speed=speed;
       int total=0;
       for(int i=0;i<dragSteps;i++)total+=DragDelay(i,ActionFlight);
       Assert(total==new[]{530,265,165}[speed],"drag speed="+speed+" scheduledMs="+total);
     }
   }finally{opt.speed=savedSpeed;}
   var normal=new DragProbe();
   normal.Play().GetAwaiter().GetResult();
   Assert(normal.frames==23&&normal.displayed==23&&normal.cancels==0&&normal.releases==1,
     "23 cross-origin moves and cursor samples, released once");
   var early=new DragProbe{stopAfter=0};
   early.Reject();
   Assert(early.frames==0&&early.cancels==0&&early.releases==0,"no press after early stop");
   for(int n=1;n<=23;n++){
     foreach(bool shifted in new[]{false,true}){
       var probe=new DragProbe();
       if(shifted)probe.shiftAfter=n;else probe.stopAfter=n;
       probe.Reject();
       if(probe.frames!=n||probe.cancels!=1||probe.releases!=1)throw new Exception("failed at frame "+n);
     }
   }
   Assert(true,"23 stops and 23 coordinate shifts including after last move, each cancelled and released once");
   var lost=new DragProbe{replaceAfter=23};
   lost.Reject();
   var changed=new DragProbe{stopAfter=7,replaceOnCancel=true};
   changed.Reject();
   Assert(lost.releases==0&&lost.cancels==0&&changed.cancels==1&&changed.releases==0,
     "replacement before release or during cancellation never received button-up");
   var timeout=new DragProbe{timeoutAfter=4};
   try{timeout.Play().GetAwaiter().GetResult();throw new Exception("timeout accepted");}
   catch(Exception e){if(!e.Message.Contains("没有响应"))throw;}
   var missing=new DragProbe{failedRelease=true};
   try{missing.Play().GetAwaiter().GetResult();throw new Exception("release accepted");}
   catch(Exception e){if(!e.Message.Contains("未确认松开"))throw;}
   Assert(timeout.frames==4&&timeout.cancels==1&&timeout.releases==1&&missing.releases==1,
     "timed-out move cancelled, failed release reported without retry");
   using(var entered=new ManualResetEventSlim())
   using(var resume=new ManualResetEventSlim()){
     var slow=new DragProbe{stopAfter=2,onCancel=()=>{
       entered.Set();
       if(!resume.Wait(4000))throw new TimeoutException("release barrier");
     }};
     var active=ExclusiveDrag(()=>slow.Play());
     bool rejected=false;
     try{
       if(!entered.Wait(3000)||active.IsCompleted)throw new Exception("cancel did not enter worker");
       try{ExclusiveDrag(()=>Task.FromResult(true)).GetAwaiter().GetResult();}
       catch(Exception e){rejected=e.Message.Contains("上次拖动");}
     }finally{resume.Set();}
     try{active.GetAwaiter().GetResult();throw new Exception("cancellation lost");}
     catch(OperationCanceledException){}
     var fresh=new DragProbe();
     ExclusiveDrag(()=>fresh.Play()).GetAwaiter().GetResult();
     Assert(rejected&&slow.releases==1&&fresh.releases==1&&dragGate.CurrentCount==1,
       "blocked cleanup did not block caller, prevented overlap, next drag recovered");
   }
 }
 static void CheckCapturedReference(){
   Func<Reference> make=()=>new Reference{handle=new IntPtr(711),process=12,runtime=new[]{1,2},
     expires=DateTime.UtcNow.AddSeconds(80)};
   int cases=0;
   foreach(string mode in new[]{"replace","appear","clear","restore","publish","repeat","unchanged","fresh","stop","literal"})
   foreach(bool started in new[]{false,true})
   using(var source=Offline.PreviewOnlyEngine()){
     input.Clear();status.Text="";busy=paused=false;
     var original=indicated=mode=="appear"?null:make();
     int delivered=0;
     source.ReadWindow=w=>null;
     WireVoice(source,(word,final)=>{
       if(!final)return;
       delivered++;
       // Keep even a failed guard in the in-memory draft path.
       if(mode!="stop")input.Text="草稿";
     });
     source.BindTestPacket(requestGeneration);
     if(mode=="publish")original.PublishChoice();
     else if(mode=="clear")indicated=null;
     else if(mode!="unchanged")indicated=make();
     if(mode=="restore")indicated=original;
     if(mode=="repeat")source.BindTestPacket(requestGeneration);
     if(mode=="fresh")source.SimulateBoundary();
     else if(started)source.Started(source.Revision);
     var next=indicated;
     string phrase=mode=="stop"?"停止":mode=="literal"?"输入点它":"点它";
     source.Transcript(phrase,true,source.Revision);
     LayoutPump(60);
     bool pass=mode=="unchanged"||mode=="fresh"||mode=="stop"||mode=="literal";
     if(delivered!=(pass?1:0)||busy||bar.IsVisible||indicated!=(mode=="stop"?null:next)||
        !pass&&(input.Text.Length!=0||!status.Text.Contains("标记已变化")))
       throw new Exception("capture mark "+mode+" started="+started+" delivered="+delivered+" "+status.Text);
     Mute();cases++;
   }
   input.Clear();indicated=null;
   Console.WriteLine("PASS "+cases+" references bound before decoder onset, controls and fresh segments preserved");
 }
 public static void CheckChoiceSpeech(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;choose=Btn("choose");
   CheckCapturedReference();
   // Quiet speech can reach a first partial, rejection or delay callback
   // without crossing the activity threshold. Never reuse a later request.
   foreach(string kind in new[]{"text","uncertain","delayed","empty","stop","pause","fresh"}){
     using(var source=Offline.PreviewOnlyEngine()){
       source.ReadWindow=w=>null;
       WireVoice(source);
       input.Text="保留";busy=true;paused=false;
       var proposal=pending=new Reply{action="fill"};
       source.BindTestPacket(requestGeneration);
       requestGeneration++;
       source.BindTestPacket(requestGeneration);
       int segment=source.Revision;
       if(kind=="text")source.Transcript("过期内容",true,segment);
       if(kind=="uncertain")source.Uncertain("过期内容",segment);
       if(kind=="empty")source.Uncertain("",segment);
       if(kind=="delayed")source.DelayedReview(segment);
       if(kind=="stop"||kind=="pause")source.Transcript(kind=="stop"?"停止":"暂停",true,segment);
       if(kind=="fresh"){
         source.SimulateBoundary();
         source.Transcript("新内容",true,source.Revision);
       }
       LayoutPump(65);
       bool keep=kind!="stop"&&kind!="pause"&&kind!="fresh";
       if(input.Text!=(kind=="fresh"?"保留新内容":"保留")||busy!=(kind!="stop")||paused!=(kind=="pause"||kind=="fresh")||
          (pending==proposal)!=keep||bar.IsVisible)throw new Exception("packet ownership without earlier text "+kind+" "+status.Text);
       Stop(false);Mute();input.Clear();
     }
   }
   Console.WriteLine("PASS 7 packet ownership cases before the first transcript, including controls and fresh segment");
   var first=new Shared{handle=new IntPtr(10),process=7,name="窗口甲"};
   var second=new Shared{handle=new IntPtr(20),process=8,name="窗口乙"};
   shared.Add(first);shared.Add(second);
   Assert(json.Deserialize<Reply>("{\"action\":\"switch\"}").window==-1,
     "missing switch index never defaults to the first shared window");
   Func<WindowNumbers> make=()=>{
     var list=new WindowNumbers{ticket=seq,until=DateTime.UtcNow.AddSeconds(60)};
     list.Describe(shared,h=>{throw new Exception("unexpected geometry read");});
     return list;
   };
   foreach(bool queued in new[]{false,true})
   foreach(string kind in new[]{"quote","changed","reverse","stop"}){
     Stop(false);input.Text="保留草稿";busy=paused=true;
     var choices=windowNumbers=make();
     using(var source=Offline.PreviewOnlyEngine()){
       source.ReadWindow=w=>null;
       var order=new System.Collections.Generic.List<string>();
       WireVoice(source,(word,final)=>order.Add(word));
       string prefix=kind=="quote"?"“第一个窗口”":kind=="reverse"?"倒数第二":"第一个窗口不对改成第二个窗口";
       string finalWord=kind=="stop"?"停止":kind=="reverse"?"第二个窗口":
         kind=="quote"?"第一个窗口不对改成第二个窗口":"第一个窗口不对改成第三个窗口";
       source.Transcript(prefix,false,source.Revision);
       if(!queued)LayoutPump(35);
       source.Transcript(finalWord,true,source.Revision);
       LayoutPump(80);
       if(kind=="stop"){
         if(busy||windowNumbers!=null||status.Text!="已停止"||order.Last()!="停止"||queued&&order.Count!=1)
           throw new Exception("choice blocked stop "+queued);
       }else if(!order.SequenceEqual(new[]{prefix,finalWord})||windowNumbers!=choices||!busy||!paused||
         pending!=null||!status.Text.Contains("改口")||input.Text!="保留草稿")
         throw new Exception("lost numbered veto "+kind+" "+queued+" "+String.Join("/",order)+" "+status.Text);
       Mute();
     }
   }
   Stop(false);input.Clear();
   Console.WriteLine("PASS 8 queued and delivered ordinal conflicts, quotes, reverse direction and priority stop");
   windowNumbers=make();
   int version=ChoiceRevision,captured=-1,originalEdits=inputChanges,capturedEdits=-1;
   int beforeMark=SpeechMarkId,capturedMark=-1;
   using(var engine=new Offline())
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     engine.Transcript=(s,f,r)=>{throw new Exception("unexpected decoder result");};
     // Interrupt inside the onset callback, before entering native Vosk.
     engine.Started=stamp=>{captured=engine.OnsetChoices??-1;capturedEdits=engine.InputAt(stamp,out capturedMark);engine.Interrupt();};
     using(var queue=new Offline.CaptureQueue(engine,()=>{
       entered.Set();if(!release.Wait(4000))throw new TimeoutException("held packet");
     })){
       var packet=new byte[3200];
       for(int i=1;i<packet.Length;i+=2)packet[i]=10;
       queue.Accept(packet);
       try{
         if(!entered.Wait(1500))throw new TimeoutException("capture worker");
         RecordInputChange();
         indicated=new Reference();
         windowNumbers=make();
       }finally{release.Set();}
     }
     Assert(captured==version&&captured!=ChoiceRevision&&!engine.OnsetChoices.HasValue,
       "blocked decoder kept the choice revision from packet arrival, released after onset");
     Assert(capturedEdits==originalEdits&&inputChanges!=originalEdits,"queued packet kept the bar edit revision from capture");
     Assert(capturedMark==beforeMark&&capturedMark!=SpeechMarkId,"queued packet retained mark revision from capture");
     indicated=null;
   }
   foreach(int ms in new[]{5,10,25,50}){
     var activity=new Offline.Activity();
     for(int n=0;n<100;n+=ms){
       bool triggered=activity.Update(1300,ms*16,n==0?41:42,null,n==0?Int32.MaxValue:Int32.MinValue,n==0?5:6,mark:n==0?70:71);
       if(triggered!=(n+ms==100))throw new Exception("unexpected onset");
     }
     Assert(activity.StartChoices==41&&activity.StartMark==70&&activity.StartInput==5&&activity.StartRequest==Int32.MaxValue&&!activity.Update(0,4800,42)&&activity.StartInput==null&&
       activity.StartChoices==null&&activity.StartMark==null&&activity.StartRequest==null&&activity.Update(1300,1600,43,null,0)&&
       activity.StartChoices==43&&activity.StartRequest==0,"first packet owns onset then releases ms="+ms);
   }
   var split=new Offline.Activity();
   for(int i=0;i<20;i++)split.Update(300,800,21);
   Assert(!split.Update(1400,800,22,null,61)&&!split.Update(650,320,23,null,62)&&split.Update(1400,800,23,null,62)&&
     split.StartChoices==22&&split.StartRequest==61,"20ms dip does not transfer the first packet to another request or list");
   split.Reset();
   Assert(!split.Update(1400,800,24)&&!split.Update(0,160,25)&&split.Update(1400,1600,26)&&
     split.StartChoices==26,"abandoned first burst cannot bind a later onset");
   using(var engine=new Offline())
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     WireVoice(engine);
     windowNumbers=make();busy=true;paused=false;input.Text="草稿";
     var confirmation=pending=new Reply{action="fill"};
     using(var queue=new Offline.CaptureQueue(engine,()=>{
       entered.Set();if(!release.Wait(4000))throw new TimeoutException("split packet");
     })){
       var packet=new byte[1600];
       for(int i=1;i<packet.Length;i+=2)packet[i]=10;
       try{
         queue.Accept(packet);
         if(!entered.Wait(1500))throw new TimeoutException("capture worker");
         windowNumbers=make();
         queue.Accept(packet);LayoutPump(60);
         Assert(busy&&!paused&&pending==confirmation&&!engine.SignalChoices.HasValue,
           "two 50ms packets spanning list replacement never pause the new operation");
       }finally{engine.Interrupt();release.Set();}
     }
     Mute();busy=false;pending=null;
   }
   using(var engine=new Offline()){
     int seen=0;
     WireVoice(engine,(s,f)=>seen++);windowNumbers=make();input.Text="草稿";
     engine.SimulateBoundary();engine.Transcript("第二个",true,engine.Revision);
     windowNumbers=make();previewStart=new IntPtr(35);
     LayoutPump(75);
     Assert(seen==0&&previewStart==new IntPtr(35)&&input.Text=="草稿",
       "stale segment onset preserves a newer preview");
     previewStart=IntPtr.Zero;Mute();
   }
   foreach(string mode in new[]{"posted","speaking","between","dismissed","replaced","uncertain","empty","delayed"}){
     using(var engine=new Offline()){
       int seen=0;
       WireVoice(engine,(s,f)=>seen++);
       input.Text="草稿";status.Text="新目标";busy=true;paused=false;
       windowNumbers=mode=="between"?null:make();
       var confirmation=pending=new Reply{action="fill"};
       int stamp=engine.Revision;
       if(mode=="speaking"){engine.Started(stamp);LayoutPump(45);busy=true;paused=false;pending=confirmation;status.Text="新目标";}
       if(mode=="uncertain"||mode=="empty")engine.Uncertain(mode=="empty"?"":"第二个",stamp);
       else if(mode=="delayed")engine.DelayedReview(stamp);
       else if(mode!="speaking"){
         engine.CaptureSignal(false);engine.Started(stamp);
         engine.Transcript(mode=="replaced"?"第一个窗口不对第二个窗口":"第二个窗口",true,stamp);
       }
       windowNumbers=make();
       if(mode=="between"||mode=="dismissed")windowNumbers=null;
       var current=windowNumbers;
       if(mode=="speaking")engine.Transcript("第二个窗口",true,stamp);
       LayoutPump(90);
       Assert(seen==0&&engine.Revision==stamp&&busy&&!paused&&pending==confirmation&&windowNumbers==current&&
         input.Text=="草稿"&&status.Text=="新目标","stale choice ignored "+mode);
       busy=false;pending=null;windowNumbers=null;
       engine.SimulateBoundary();engine.Transcript("新内容",true,engine.Revision);LayoutPump(70);
       Assert(input.Text=="草稿新内容"&&seen==1,"new dictation accepted after "+mode);
       Mute();
     }
   }
   foreach(string word in new[]{"停止","取消","暂停","关闭麦克风"}){
     using(var engine=new Offline()){
       WireVoice(engine);
       input.Text="草稿";windowNumbers=make();busy=true;paused=false;pending=new Reply{action="fill"};
       engine.Transcript(word,true,engine.Revision);
       windowNumbers=make();LayoutPump(85);
       bool correct=word=="暂停"?paused&&busy:word=="关闭麦克风"?listener==null&&engine.Stopped:!busy&&windowNumbers==null;
       Assert(correct&&input.Text=="草稿"&&pending==null,"priority control survives choice replacement "+word);
       Mute();Stop(false);
     }
   }
   Assert(!bar.IsVisible,"choice tests stayed hidden");
 }
 public static void CheckProviderReads(){
   var one=new IntPtr(711);var two=new IntPtr(712);var three=new IntPtr(713);
   int entered=0,denied=0,leaks=0;
   using(var release=new ManualResetEventSlim()){
     Func<int> blocked=()=>{
       Interlocked.Increment(ref entered);
       if(!release.Wait(10000))throw new TimeoutException("test barrier");
       return 1;
     };
     var tasks=new System.Collections.Generic.List<Task<int>>();
     Action<IntPtr> refuse=h=>{
       var fail=WindowRead(h,()=>Interlocked.Increment(ref leaks));
       try{fail.GetAwaiter().GetResult();}
       catch(InvalidOperationException){denied++;return;}
       throw new Exception("queued a blocked read");
     };
     try{
       tasks.Add(WindowRead(one,blocked));tasks.Add(WindowRead(one,blocked));
       if(!SpinWait.SpinUntil(()=>Volatile.Read(ref entered)==2,3000))throw new TimeoutException("two slots");
       if(ProviderReady(tasks[0],25).GetAwaiter().GetResult())throw new Exception("missing timeout");
       for(int i=0;i<100;i++)refuse(one);
       Assert(CheckWindowRead(two,()=>77).GetAwaiter().GetResult()==77,"stalled window leaves another responsive");
       tasks.Add(WindowRead(two,blocked));tasks.Add(WindowRead(three,blocked));
       if(!SpinWait.SpinUntil(()=>Volatile.Read(ref entered)==4,4000))throw new TimeoutException("four slots");
       for(int i=0;i<100;i++)refuse(new IntPtr(1000+i));
       Assert(denied==200&&leaks==0&&activeReads==4&&readingWindows.Count==3,
         "200 retries refused without queuing, timeout kept its slot, four active maximum");
     }finally{seq++;release.Set();}
     int cancelled=0;
     foreach(var task in tasks)try{task.GetAwaiter().GetResult();}catch(OperationCanceledException){cancelled++;}
     Assert(cancelled==4&&leaks==0&&activeReads==0&&readingWindows.Count==0,
       "four superseded results discarded, no retry ran after release");
   }
   for(int i=0;i<1000;i++){
     int expected=i;
     try{
       var result=WindowRead(new IntPtr(i+1),()=>{
         if(expected%10==0)throw new IOException("probe");
         return expected;
       }).GetAwaiter().GetResult();
       if(result!=expected||expected%10==0)throw new Exception("wrong read");
     }catch(IOException){if(expected%10!=0)throw;}
   }
   Assert(activeReads==0&&readingWindows.Count==0,"1000 different handles, 100 faults, all slots returned");
   var decoding=new TaskCompletionSource<int>();
   var reading=WindowReadAsync(two,()=>decoding.Task);
   Assert(!ProviderReady(reading,20).GetAwaiter().GetResult()&&activeReads==1,"async provider remains reserved after timeout");
   decoding.SetResult(72);
   Assert(reading.GetAwaiter().GetResult()==72&&activeReads==0,"async result returned its slot only on completion");
   var complete=Task.FromResult(5);
   for(int i=0;i<100;i++)ProviderReady(complete,9000).GetAwaiter().GetResult();
   long start=GC.GetAllocatedBytesForCurrentThread();
   for(int i=0;i<10000;i++)if(!ProviderReady(complete,9000).GetAwaiter().GetResult())throw new Exception("completed timeout");
   long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
   Console.WriteLine("completed checks=10000 callerThreadBytes="+bytes);
   var late=new TaskCompletionSource<int>();
   if(ProviderReady(late.Task,15).GetAwaiter().GetResult())throw new Exception("late fault");
   late.SetException(new IOException("after timeout"));
   using(var engine=Offline.PreviewOnlyEngine()){
     listener=engine;
     try{
       scanSource=new SpeechSource(engine);scanToken=seq;scanWindow=one;scanProcess=42;scanningScroll=true;
       scanStarted=int.MaxValue-30;speechScan=Task.FromResult(new View());
       int now=unchecked(scanStarted+2799);
       Assert(ReusableScan(one,42,true,now)&&!ReusableScan(one,42,true,now+1)&&
         !ReusableScan(two,42,true,now)&&!ReusableScan(one,43,true,now)&&!ReusableScan(one,42,false,now),
         "warm scan expires across tick wrap, window, process or purpose change");
       engine.Interrupt();
       Assert(!ReusableScan(one,42,true,now),"speech interruption invalidates old scan");
       scanSource=new SpeechSource(engine);seq++;
       Assert(!ReusableScan(one,42,true,now),"new task invalidates old scan");
     }finally{DropSpeechScan();listener=null;}
   }
 }
 static void CheckWindowActionOverlap(){
   var saved=target;
   try{
     foreach(bool writeFirst in new[]{true,false}){
       int unexpected=0;
       using(var entered=new ManualResetEventSlim())
       using(var release=new ManualResetEventSlim()){
         var window=target=new IntPtr(8810);
         Func<bool> slow=()=>{entered.Set();return release.Wait(5000);};
         Func<bool> blocked=()=>{Interlocked.Increment(ref unexpected);return true;};
         var pending=writeFirst?WriteField(window,seq,true,valid=>slow(),500):new NavigationCall(500).Run(slow);
         try{
           if(!entered.Wait(2000))throw new Exception("provider startup");
           try{pending.GetAwaiter().GetResult();throw new Exception("deadline missing");}catch(TimeoutException){}
           for(int i=0;i<20;i++){
             try{
               (writeFirst?new NavigationCall().Run(blocked):WriteField(window,seq,true,valid=>blocked())).GetAwaiter().GetResult();
               throw new Exception("late action overlap");
             }catch(InvalidOperationException e){if(!e.Message.Contains("尚未返回"))throw;}
           }
           target=new IntPtr(8811);
           Assert(new NavigationCall().Run(()=>true).GetAwaiter().GetResult(),"other window responsive after timeout "+writeFirst);
         }finally{release.Set();}
         if(!SpinWait.SpinUntil(()=>{lock(activeWindowActions)return !activeWindowActions.Contains(window);},2000))
           throw new Exception("window reservation leaked");
         target=window;
         Assert(unexpected==0&&WriteField(window,seq,true,valid=>valid()).GetAwaiter().GetResult()&&
           new NavigationCall().Run(()=>true).GetAwaiter().GetResult(),"20 conflicting requests refused, recovered writeFirst="+writeFirst);
       }
     }
   }finally{target=saved;}
 }
 static void PostHostLine(string line){
   if(!new HostChannel(bar.Dispatcher,Console.Out,()=>{}).Post(line))throw new Exception("test host line rejected");
 }
 sealed class StalledHostWriter:StringWriter {
   internal readonly ManualResetEventSlim entered=new ManualResetEventSlim(),resume=new ManualResetEventSlim();
   int completed;
   internal int Writes{get{return Volatile.Read(ref completed);}}
   internal bool fail,stallFlush;
   internal readonly ManualResetEventSlim flushed=new ManualResetEventSlim();
   void Block(){
     entered.Set();
     if(!resume.Wait(4000))throw new IOException("stalled output");
     if(fail)throw new IOException("simulated output loss");
   }
   public override void WriteLine(string value){
     if(!stallFlush)Block();
     base.WriteLine(value);
     Interlocked.Increment(ref completed);
   }
   public override void Flush(){
     if(stallFlush)Block();
     base.Flush();flushed.Set();
   }
 }
 sealed class HostBytes:MemoryStream {
   internal int chunk=4096;
   internal Action beforeSecond;
   internal Action finish;
   internal HostBytes(byte[] data):base(data){}
   internal HostBytes(string text):base(System.Text.Encoding.UTF8.GetBytes(text)){}
   public override int Read(byte[] buffer,int offset,int count){
     if(Position>0&&beforeSecond!=null){
       var resume=beforeSecond;beforeSecond=null;resume();
     }
     var n=base.Read(buffer,offset,Math.Min(chunk,count));
     if(n==0&&finish!=null)finish();
     return n;
   }
 }
 static void CheckSplitReply(HostChannel channel,StalledHostWriter sink,string response,string cause){
   bool fresh=cause=="replySplitFresh",checkedEnd=false;
   var bytes=System.Text.Encoding.UTF8.GetBytes(response+"\r\n"+(fresh?json.Serialize(new{seq,action="answer",message="新回复"})+"\n":""));
   using(var pipe=new HostBytes(bytes)){
     pipe.chunk=cause=="replySplitCR"?bytes.Length-1:cause=="replySplitUtf8"?Array.FindIndex(bytes,b=>b>=128)+1:1;
     if(pipe.chunk<=0)throw new Exception("no split point "+cause);
     pipe.beforeSecond=()=>{
       pipe.chunk=4096;sink.resume.Set();
       var watch=System.Diagnostics.Stopwatch.StartNew();
       while(sink.Writes<2&&watch.ElapsedMilliseconds<2000)LayoutPump(10);
       if(!sink.ToString().Contains("private-control"))throw new Exception("missing split page "+cause);
     };
     pipe.finish=()=>{
       LayoutPump(55);
       checkedEnd=fresh?!busy&&status.Text=="新回复":busy&&modelDeadline!=null&&modelRead!=null;
     };
     channel.Read(pipe);
     Assert(checkedEnd,"reply bound to first chunk "+cause);
   }
 }
 static void CheckQueuedPages(){
   var original=appHost;var prior=browserHost;var previousModel=opt.model;var previousCustom=opt.custom;
   var oldTarget=target;int oldPid=pid;bool scope=pinned;
   var saved=shared.ToArray();int oldMode=Combo("vision").SelectedIndex;
   try{
     foreach(string cause in new[]{"valid","fixed","background","mode","model","front","title","process","scope",
       "list","editUndo","otherInput","speech","request","provider","backgroundLost","expired","noUI","instructions",
       "readValid","readModel","readSpeech","readUndo","readList","readInstructions","readSuccessor","readProvider",
       "lateModel","lateList","lateCommand","replySplit","replySplitCR","replySplitUtf8","replySplitFresh",
       "replyCommand","replyFrontModel","replyFrontList","replyFrontSuccessor","replyBackgroundSuccessor",
       "replyValid","replyModel","replySpeech","replyUndo","replyList","replyInstructions","replyBackground"}){
       var source=new Shared{handle=new IntPtr(701),process=71,name="模拟来源"};
       var front=CopyWindow(source);var actual=CopyWindow(source);
       uint stamp=12;
       browserHost=new BrowserHost{inputStamp=()=>stamp,front=()=>CopyWindow(front)};
       appHost=new AppHost{identity=h=>CopyWindow(actual),arm=ms=>{}};
       pinned=cause=="fixed"||cause=="title"||cause=="process";
       target=source.handle;pid=source.process;
       shared.Clear();shared.Add(CopyWindow(source));
       background=cause.StartsWith("background",StringComparison.Ordinal)||cause.StartsWith("replyBackground",StringComparison.Ordinal)?CopyWindow(source):null;
       Combo("vision").SelectedIndex=0;opt.model="test/first";opt.custom=previousCustom;input.Clear();
       task="总结当前页面";BeginRoute(task);busy=true;paused=false;answerOnly=true;
       var sink=new StalledHostWriter();
       var channel=hostChannel=new HostChannel(bar.Dispatcher,sink,()=>{});
       using(var engine=Offline.PreviewOnlyEngine()){
         engine.ReadWindow=w=>null;WireVoice(engine);
         try{
           if(cause.StartsWith("read",StringComparison.Ordinal)){
             var deferred=new TaskCompletionSource<View>();int scans=0;
             appHost.inspect=(h,p,m)=>{scans++;return deferred.Task;};
             sink.resume.Set();steps.Clear();Next();
             if(scans!=1)throw new Exception("missing deferred scan "+cause+" "+status.Text);
             if(cause=="readModel")opt.model="test/second";
             if(cause=="readSpeech")engine.HeardInput();
             if(cause=="readUndo"){RecordInputChange();RecordInputChange();}
             if(cause=="readList")shared[0].name="新共享窗口";
             if(cause=="readInstructions")opt.custom="新指令";
             if(cause=="readProvider")browserHost=new BrowserHost{inputStamp=()=>stamp,front=()=>front};
             if(cause=="readSuccessor"){seq++;requestGeneration++;task="新任务";}
             deferred.SetResult(ReviewPage("private-control"));
             var watch=System.Diagnostics.Stopwatch.StartNew();
             bool successor=cause=="readSuccessor",allowed=cause=="readValid";
             do{LayoutPump(10);}while(sink.Writes==0&&watch.ElapsedMilliseconds<(successor?100:2000));
             string sent=sink.ToString();
             Assert(scans==1&&sink.Writes==(successor?0:1)&&sent.Contains("private-control")==allowed&&
               busy==(successor||allowed)&&(modelDeadline!=null)==allowed&&
               (successor?task=="新任务":allowed||sent.Contains("cancel")&&
                 status.Text.Contains(cause=="readProvider"?"观察期间窗口或共享方式已改变":"未发送页面")),
               "deferred page "+cause+" dispatched="+allowed);
             continue;
           }
           channel.Send("first");
           if(!sink.entered.Wait(2000))throw new Exception("missing outbound barrier");
           view=ReviewPage("private-control");
           SendObservation(++seq,background==null?new Observation():null).GetAwaiter().GetResult();
           if(!busy||modelDeadline==null)throw new Exception("no queued observation "+cause);
           if(cause.StartsWith("reply",StringComparison.Ordinal)){
             opt.read=false;
             var response=json.Serialize(new{seq,action="answer",message="模拟回复"});
             if(!channel.Post(response))throw new Exception("missing early reply");
             LayoutPump(30);
             if(!busy||modelDeadline==null||modelRead==null||status.Text=="模拟回复")
               throw new Exception("reply accepted before page write "+cause);
             if(cause.StartsWith("replySplit",StringComparison.Ordinal)){
               CheckSplitReply(channel,sink,response,cause);continue;
             }
             sink.resume.Set();
             var deadline=System.Diagnostics.Stopwatch.StartNew();
             while(sink.Writes<2&&deadline.ElapsedMilliseconds<2000)LayoutPump(10);
             if(!busy||!sink.ToString().Contains("private-control"))throw new Exception("missing page "+cause);
             if(cause=="replyModel")opt.model="test/second";
             if(cause=="replySpeech")engine.HeardInput();
             if(cause=="replyUndo"){RecordInputChange();RecordInputChange();}
             if(cause=="replyList")shared[0].name="新窗口";
             if(cause=="replyInstructions")opt.custom="修改后的指令";
             if(cause=="replyBackground")actual.process++;
             if(cause=="replyCommand")task="替换任务";
             if(cause=="replyFrontModel")browserHost.front=()=>{opt.model="test/changed";return CopyWindow(front);};
             if(cause=="replyFrontList")browserHost.front=()=>{shared.Clear();return CopyWindow(front);};
             if(cause.EndsWith("Successor",StringComparison.Ordinal)){
               PageRead next=null;
               Action replace=()=>{
                 if(next!=null)return;
                 task="后续请求";next=new PageRead();
                 StartModelDeadline(seq,read:next);
               };
               if(background==null)browserHost.front=()=>{replace();return CopyWindow(front);};
               else appHost.identity=h=>{replace();return null;};
               if(!channel.Post(response))throw new Exception("missing successor reply");
               LayoutPump(55);
               Assert(next!=null&&busy&&modelRead==next&&modelDeadline!=null&&task=="后续请求",
                 "reply preserves successor "+cause);
               continue;
             }
             if(!channel.Post(response)||!channel.Post(response))throw new Exception("missing replies");
             LayoutPump(55);
             Assert(!busy&&modelDeadline==null&&modelRead==null&&liveObservation==null&&
               (cause=="replyValid"?status.Text=="模拟回复":status.Text.Contains("忽略旧回复")),
               "bound host reply "+cause);
             continue;
           }
           if(cause=="lateModel")browserHost.inputStamp=()=>{opt.model="test/second";return stamp;};
           if(cause=="lateList")browserHost.inputStamp=()=>{shared[0].name="新窗口";return stamp;};
           if(cause=="lateCommand")browserHost.inputStamp=()=>{task="另一任务";return stamp;};
           if(cause=="mode")Combo("vision").SelectedIndex=1;
           if(cause=="model")opt.model="test/second";
           if(cause=="instructions")opt.custom="新指令";
           if(cause=="front")front.handle=new IntPtr(702);
           if(cause=="title")actual.name="另一页";
           if(cause=="process"||cause=="backgroundLost")actual.process++;
           if(cause=="scope")pinned=!pinned;
           if(cause=="list")shared[0].name="另一处";
           if(cause=="editUndo"){RecordInputChange();RecordInputChange();}
           if(cause=="otherInput")stamp++;
           if(cause=="speech")engine.HeardInput();
           if(cause=="request")requestGeneration++;
           if(cause=="provider")browserHost=new BrowserHost{inputStamp=()=>stamp,front=()=>front};
           if(cause=="expired")Thread.Sleep(1550);
           sink.resume.Set();
           if(cause=="noUI")Thread.Sleep(1100);
           var timer=System.Diagnostics.Stopwatch.StartNew();
           while(sink.Writes<2&&timer.ElapsedMilliseconds<2500)LayoutPump(10);
           bool expected=cause=="valid"||cause=="fixed"||cause=="background";
           var text=sink.ToString();
           Assert(sink.Writes==2&&text.Contains("private-control")==expected&&busy==expected&&
             (expected||status.Text.Contains("未发送页面")&&modelDeadline==null&&text.Contains("cancel")),
             "queued page "+cause+" dispatched="+expected);
         }finally{
           sink.resume.Set();Stop(false);Mute();channel.Disconnect();hostChannel=null;LayoutPump(10);
         }
       }
     }
   }finally{
     appHost=original;browserHost=prior;opt.model=previousModel;opt.custom=previousCustom;Combo("vision").SelectedIndex=oldMode;
     target=oldTarget;pid=oldPid;pinned=scope;shared.Clear();shared.AddRange(saved);background=null;
   }
 }
 static void CheckHostStalls(){
   {
     int closes=0,token=++seq;
     busy=true;paused=false;
     var channel=hostChannel=new HostChannel(bar.Dispatcher,TextWriter.Null,()=>{closes++;Stop();});
     var queue=typeof(HostChannel).GetField("outgoing",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(channel);
     Task cleanup=null;
     try{
       lock(queue){
         cleanup=Task.Run((Action)channel.Disconnect);
         if(!SpinWait.SpinUntil(()=>channel.Closed,2000)||CanCommit(token))throw new Exception("close did not fence writes");
         LayoutPump(65);
         Assert(!cleanup.IsCompleted&&closes==1&&!busy,"host close delivered before stalled queue cleanup");
       }
       if(!cleanup.Wait(2000))throw new Exception("queue cleanup failed");
       channel.Disconnect();LayoutPump(15);
       Assert(closes==1,"queue release cannot duplicate the shutdown callback");
     }finally{hostChannel=null;}
   }
   foreach(string mode in new[]{"write","flush","recover"}){
     int closes=0,token=++seq;
     busy=true;paused=false;
     var sink=new StalledHostWriter{stallFlush=mode=="flush"};
     var channel=hostChannel=new HostChannel(bar.Dispatcher,sink,()=>{closes++;Stop();},mode=="recover"?400:120);
     try{
       channel.Send("first");
       if(!sink.entered.Wait(2000))throw new Exception("missing stalled "+mode);
       for(int n=0;n<1000;n++)channel.Send("private-page-"+n,token);
       if(channel.Closed)throw new Exception("retired pages consumed output capacity");
       if(mode=="recover"){
         seq++;channel.Send("cancel");sink.resume.Set();
         if(!SpinWait.SpinUntil(()=>sink.Writes==2,2000))throw new Exception("write did not recover");
         LayoutPump(480);
         if(closes!=0||channel.Closed||sink.ToString().Contains("private-page"))throw new Exception("stale timer or stale page");
         channel.Send("new");
         if(!SpinWait.SpinUntil(()=>sink.Writes==3,2000))throw new Exception("later write lost");
         channel.Disconnect();
       }else{
         if(!SpinWait.SpinUntil(()=>channel.Closed,2000)||CanCommit(token))throw new Exception("stall not fenced "+mode);
         LayoutPump(65);
         if(closes!=1||busy)throw new Exception("UI waited on stalled writer "+mode+" closes="+closes+" busy="+busy);
         channel.Send("new");sink.resume.Set();
         if(!SpinWait.SpinUntil(()=>sink.Writes==1,2000)||mode=="flush"&&!sink.flushed.Wait(2000))
           throw new Exception("blocked output not released");
       }
       LayoutPump(60);
       Assert(closes==1&&!busy&&sink.ToString()==(mode=="recover"?"first\r\ncancel\r\nnew\r\n":"first\r\n"),
         "host "+mode+" one close, 1000 page replacements, no replay");
     }finally{sink.resume.Set();channel.Disconnect();LayoutPump(10);hostChannel=null;}
   }
   foreach(string mode in new[]{"idle","complete","partial","utf8","next"}){
     int closes=0,token=++seq;
     busy=true;paused=false;
     var channel=hostChannel=new HostChannel(bar.Dispatcher,TextWriter.Null,()=>{closes++;Stop();},120);
     using(var release=new ManualResetEventSlim())
     using(var entered=new ManualResetEventSlim())
     using(var inputPipe=new HostBytes(mode=="utf8"?new byte[]{0xe6}:System.Text.Encoding.UTF8.GetBytes(
       mode=="idle"?"":mode=="complete"?"{}\n":mode=="next"?"{}\n{\"stop\":true}":"{\"stop\":true}"))){
       inputPipe.chunk=1;
       inputPipe.finish=()=>{entered.Set();if(!release.Wait(3000))throw new IOException();};
       // Keep the blocking fake stream independent of pool scheduling after stall tests.
       var reader=Task.Factory.StartNew(()=>channel.Read(inputPipe),CancellationToken.None,
         TaskCreationOptions.LongRunning,TaskScheduler.Default);
       try{
         if(!entered.Wait(2000))throw new Exception("reader not waiting "+mode+" "+reader.Status+" bytes="+inputPipe.Position+" closed="+channel.Closed);
         if(mode=="idle"||mode=="complete"){
           LayoutPump(220);
           if(channel.Closed||closes!=0||!busy)throw new Exception("idle channel timed out "+mode);
         }else{
           if(!SpinWait.SpinUntil(()=>channel.Closed,2000)||CanCommit(token)||hostStops!=0)
             throw new Exception("partial frame not fenced "+mode);
           LayoutPump(50);
           if(closes!=1||busy)throw new Exception("pending read prevented shutdown");
         }
       }finally{release.Set();reader.GetAwaiter().GetResult();LayoutPump(60);hostChannel=null;}
       Assert(closes==1&&!busy,"host input deadline "+mode);
     }
   }
   foreach(bool capacity in new[]{false,true}){
     int token=++seq;busy=true;paused=false;
     var sink=new StalledHostWriter();sink.resume.Set();
     var channel=hostChannel=new HostChannel(bar.Dispatcher,sink,()=>{});
     try{
       string normal=capacity?"{}":new string(' ',1048574)+"{}";
       for(int n=0;n<(capacity?64:2);n++)if(!channel.Post(normal))throw new Exception("early saturation");
       if(channel.Post("{}")||!channel.Post("{\"stop\":true,\"stopRequest\":29}")||CanCommit(token))
         throw new Exception("no reserved stop slot");
       LayoutPump(120);
       if(!SpinWait.SpinUntil(()=>sink.Writes>=2,2000))throw new Exception("missing stop response");
       Assert(!busy&&!channel.Closed&&hostStops==0&&sink.ToString().Contains("\"stopped\":29"),
         "priority stop at full "+(capacity?"message":"character")+" capacity");
     }finally{channel.Disconnect();LayoutPump(15);hostChannel=null;}
   }
 }
 static void CheckHostChannel(){
   CheckHostStalls();
   foreach(var mode in new[]{"eof","broken","bytes","large","count","total"}){
     int closes=0,token=++seq;
     busy=true;paused=false;status.Text="waiting";
     var channel=hostChannel=new HostChannel(bar.Dispatcher,TextWriter.Null,()=>{closes++;Stop();});
     try{
       byte[] data=System.Text.Encoding.UTF8.GetBytes("{\"seq\":"+token+",\"action\":\"answer\",\"message\":\"旧回复\"}\r\n{\"stop\":true}");
       if(mode=="bytes")data=new byte[]{0xC2,10};
       if(mode=="large")data=new byte[1048577];
       if(mode=="count")data=System.Text.Encoding.UTF8.GetBytes(String.Concat(Enumerable.Repeat("{}\n",65)));
       if(mode=="total")data=System.Text.Encoding.UTF8.GetBytes(String.Concat(Enumerable.Repeat(new string(' ',720000)+"\n",3)));
       using(var stream=new HostBytes(data)){
         if(mode!="eof")stream.finish=()=>{throw new Exception("reader reached EOF without enforcing "+mode);};
         if(mode=="broken")stream.Dispose();
         Task.Run(()=>channel.Read(stream)).GetAwaiter().GetResult();
       }
       channel.Disconnect();
       if(!channel.Closed||CanCommit(token)||!busy||closes!=0||hostStops!=0)throw new Exception("no immediate disconnect fence "+mode);
       LayoutPump(65);
       Assert(closes==1&&!busy&&status.Text=="已停止"&&!bar.IsVisible,"disconnect before queued reply, close once "+mode);
     }finally{hostChannel=null;}
   }
   foreach(string mode in new[]{"stop","writeError","overflow"}){
     var sink=new StalledHostWriter{fail=mode=="writeError"};
     int closes=0,token=++seq;
     busy=true;paused=false;
     var channel=hostChannel=new HostChannel(bar.Dispatcher,sink,()=>{closes++;Stop();});
     try{
       channel.Send("first");
       if(!sink.entered.Wait(2000))throw new Exception("writer not started");
       SendHostPage("private-page",token,new HostPage()).GetAwaiter().GetResult();
       if(mode=="stop"){
         using(var release=new ManualResetEventSlim())
         using(var ready=new ManualResetEventSlim())
         using(var stream=new HostBytes("{\"stop\":true,\"stopRequest\":82}\r\n{\"stop\":true}")){
           stream.chunk=1;
           stream.finish=()=>{ready.Set();if(!release.Wait(3000))throw new IOException();};
           var reader=Task.Run(()=>channel.Read(stream));
           try{
             if(!ready.Wait(2000)||hostStops!=1||CanCommit(token))throw new Exception("partial control was dispatched");
             LayoutPump(55);
             if(busy||hostStops!=0||sink.Writes!=0||channel.Closed)throw new Exception("stop waited for stalled output");
             sink.resume.Set();
             if(!SpinWait.SpinUntil(()=>sink.Writes==3,2000))throw new Exception("receipt missing");
             var lines=sink.ToString().Split(new[]{Environment.NewLine},StringSplitOptions.RemoveEmptyEntries);
             if(!lines.SequenceEqual(new[]{"first","{\"cancel\":true}","{\"stopped\":82}"}))throw new Exception("queued page escaped "+sink);
           }finally{release.Set();reader.GetAwaiter().GetResult();}
         }
       }else if(mode=="overflow"){
         for(int i=0;i<1000;i++)channel.Send("queued");
         if(!channel.Closed||CanCommit(token))throw new Exception("unbounded writer");
       }else{
         sink.resume.Set();
         if(!SpinWait.SpinUntil(()=>channel.Closed,2000))throw new Exception("failed writer did not disconnect");
       }
       sink.resume.Set();
       if(mode=="overflow"&&!SpinWait.SpinUntil(()=>sink.Writes>0,2000))throw new Exception("stalled write did not retire");
       LayoutPump(70);
       Assert(closes==1&&!busy&&!sink.ToString().Contains("private-page"),"blocked output discards page "+mode);
     }finally{sink.resume.Set();hostChannel=null;}
   }
 }
 static void CheckHostStopReceipt(){
   const string frame="{\"stop\":true,\"stopRequest\":4294967297}";
   long n;
   Assert(HostStopLine(frame,out n)&&n==4294967297L&&HostStopLine("{\"stop\":true}",out n)&&n==0,
     "numbered stop and legacy stop parsed");
   foreach(string invalid in new[]{"0","-1","01","9007199254740992","1.5","1,\"task\":\"stop\""})
     Assert(!HostStopLine(frame.Replace("4294967297",invalid),out n),"reject malformed priority stop "+invalid);
   var previous=Console.Out;
   using(var replies=new StringWriter()){
     busy=true;paused=false;int token=++seq;
     try{
       Console.SetOut(replies);
       ReportNativeBusy(true);ReportNativeBusy(true);
       Task.Run(()=>{
         PostHostLine("{\"seq\":"+token+",\"action\":\"answer\",\"message\":\"stale\"}");
         PostHostLine(frame);
       }).GetAwaiter().GetResult();
       if(!HostStopPending||CanCommit(token)||!busy||paused)throw new Exception("stop missed pre-dispatch fence");
       LayoutPump(60);
     }finally{Console.SetOut(previous);}
     var messages=replies.ToString().Split(new[]{Environment.NewLine},StringSplitOptions.RemoveEmptyEntries);
     Assert(!busy&&!HostStopPending&&seq!=token&&status.Text=="已停止"&&
       messages.SequenceEqual(new[]{"{\"nativeBusy\":true}","{\"cancel\":true}","{\"nativeBusy\":false}","{\"stopped\":4294967297}"}),
       "stop preempts queued response and acknowledges after cancellation once "+string.Join(" ",messages));
   }
 }
 static void CheckKeyCalls(){
   var saved=target;target=new IntPtr(8739);
   foreach(var cause in new[]{"ok","before","focus","edit","mismatch","lost","after","partial","replay"}){
     int focus=0,batches=0,ups=0;bool valid=true,cancelled=false,partial=false;
     var call=new NavigationCall(label:"按键");
     try{
       call.Run(()=>{
         if(cause=="before")valid=false;
         FocusAndSend(call,"ctrl+shift+tab",()=>valid,()=>{
           focus++;
           if(cause=="focus")call.Cancel();
           if(cause=="edit")RecordInputChange();
         },()=>{
           if(cause=="lost")valid=false;
           if(cause=="after")call.Cancel();
           return cause!="mismatch";
         },keys=>{
           if(++batches==1){
             if(cause=="partial"){call.Cancel();return 2;}
             return (uint)keys.Length;
           }
           if(keys.Any(k=>k.flags!=2))throw new Exception("unexpected key down");
           ups=keys.Length;return (uint)keys.Length;
         });
         if(cause=="replay")call.DispatchKeys();
         return true;
       }).GetAwaiter().GetResult();
     }catch(OperationCanceledException){cancelled=true;}
     catch(Exception e){if(!e.Message.Contains("未完整"))throw;partial=true;}
     bool sent=cause=="ok"||cause=="replay";
     Assert(cancelled==(cause!="ok"&&cause!="partial")&&partial==(cause=="partial")&&
       focus==(cause=="before"?0:1)&&batches==(partial?2:sent?1:0)&&ups==(partial?2:0)&&
       call.Cancel()==(focus!=0)&&call.Cancel()==(focus!=0),"key focus boundary "+cause);
   }
   target=saved;
 }
 static void CheckSwitchCalls(){
   var saved=target;target=new IntPtr(8740);
   foreach(bool desired in new[]{true,false})
   foreach(string cause in new[]{"already","instant","sixth","unchanged","expired","changed","interrupted","during-read","fault"}){
     int reads=0,sends=0,waits=0;
     bool valid=true,already=false,ok=false,cancelled=false,fault=false;
     var call=new NavigationCall(label:"开关");
     Func<Action,bool> read=dispatch=>{
       reads++;
       if(reads==1){
         if(cause=="already")return desired;
         if(cause=="expired")valid=false;
         if(cause=="changed")RecordInputChange();
         dispatch();sends++;
         return !desired;
       }
       if(dispatch!=null)throw new Exception("verification may not toggle");
       if(cause=="during-read")valid=false;
       if(cause=="fault")throw new ApplicationException("provider unavailable");
       return cause=="unchanged"||cause=="sixth"&&reads<7?!desired:desired;
     };
     try{
       ok=call.Run(()=>VerifySwitch(call,desired,read,()=>valid,()=>{
         waits++;if(cause=="interrupted")call.Cancel();
       },out already)).GetAwaiter().GetResult();
     }catch(OperationCanceledException){cancelled=true;}
     catch(ApplicationException){fault=true;}
     bool before=cause=="expired"||cause=="changed";
     bool success=cause=="already"||cause=="instant"||cause=="sixth";
     Assert(ok==success&&already==(cause=="already")&&fault==(cause=="fault")&&
       cancelled==(before||cause=="interrupted"||cause=="during-read")&&
       sends==(before||already?0:1)&&reads==(before||already||cause=="interrupted"?1:
         cause=="sixth"||cause=="unchanged"?7:2)&&waits==reads-1+(cause=="interrupted"?1:0),
       "switch single toggle "+desired+" "+cause);
   }
   target=saved;
 }
 static void CheckNavigationCalls(){
   var saved=target;target=new IntPtr(8841);
   foreach(var label in new[]{"导航","点击","开关","按键","鼠标"})
   foreach(var cause in new[]{"pause","sent","edited","changed","timeout","late"}){
     using(var entered=new ManualResetEventSlim())
     using(var release=new ManualResetEventSlim())
     using(var returned=new ManualResetEventSlim()){
       bool slow=cause=="timeout"||cause=="late",sent=cause=="sent"||cause=="late";
       int sends=0;
       busy=true;paused=false;seq++;
       var call=navigating=new NavigationCall(slow?300:3000,label);
       var worker=call.Run(()=>{
         try{
           if(sent){
             if(label=="按键")call.BeginFocus();
             else{call.Dispatch();Interlocked.Increment(ref sends);}
           }
           entered.Set();
           if(!release.Wait(5000))throw new Exception("navigation barrier");
           if(sent&&label=="按键")call.DispatchKeys();else call.Dispatch();
           Interlocked.Increment(ref sends);return true;
         }finally{returned.Set();}
       });
       try{
         if(!entered.Wait(1800))throw new Exception("navigation worker did not enter");
         if(slow){
           try{worker.GetAwaiter().GetResult();throw new Exception("missing timeout");}
           catch(TimeoutException e){Assert(e.Message.StartsWith(label)&&e.Message.Contains("可能")==sent,label+" deadline "+cause);}
           InterruptNavigation();
         }else if(cause=="edited")RecordInputChange();
         else if(cause=="changed")seq++;
         else{
           Pause();
           Assert(sent?!busy&&!paused&&status.Text.Contains("可能"):busy&&paused,"navigation pause "+cause);
         }
         try{new NavigationCall().Run(()=>true).GetAwaiter().GetResult();throw new Exception("navigation overlap");}
         catch(InvalidOperationException e){if(!e.Message.Contains("尚未")&&!e.Message.Contains("仍未"))throw;}
       }finally{release.Set();}
       if(!slow){
         try{worker.GetAwaiter().GetResult();throw new Exception("late navigation dispatched");}
         catch(OperationCanceledException){}
       }
       if(!returned.Wait(1800))throw new Exception("navigation worker stalled");
       Assert(sends==(sent&&label!="按键"?1:0),label+" single dispatch "+cause);
       InterruptNavigation();busy=false;paused=false;
       Assert(SpinWait.SpinUntil(()=>{
         try{return new NavigationCall(label:"点击").Run(()=>true).GetAwaiter().GetResult();}
         catch(InvalidOperationException){return false;}
       },1500),label+" returned slot "+cause);
       target=new IntPtr(target.ToInt32()+1);
     }
   }
   var fresh=new NavigationCall();
   Assert(fresh.Run(()=>{fresh.Dispatch();return true;}).GetAwaiter().GetResult(),"new navigation after cancellation");
   target=saved;
 }
 static void CheckWrittenScroll(){
   var saved=target;int oldPid=pid;
   target=new IntPtr(998);pid=122;
   var exact=new Shared{handle=target,process=pid,name="编辑器"};
   afterTransfer=true;
   foreach(var row in new[]{"向上滚动 up","向下滚动 down","向左滚动 left","往右滚 right","回到顶部 top","滚动到底部 bottom"}){
     var parts=row.Split(' ');
     route=new[]{"切换到编辑器","打开设置",parts[0]};leg=0;
     batch=new SelectionBatch{destination=exact,navigation=route.ToArray()};
     if(!WrittenNavigationNeedsFocus())throw new Exception("missing scroll focus "+row);
     leg=2;
     var reply=new Reply{action="scroll",text=parts[1]};
     Assert(WrittenScrollMatches(reply),"written scroll "+row);
     reply.fromModel=true;if(WrittenScrollMatches(reply))throw new Exception("external scroll accepted");
     reply.fromModel=false;reply.text=parts[1]=="left"?"right":"left";
     if(WrittenScrollMatches(reply))throw new Exception("wrong direction");
     reply.text=parts[1];route[1]="打开帮助";
     if(WrittenScrollMatches(reply))throw new Exception("mutated route");
     route[1]="打开设置";pid++;
     if(WrittenScrollMatches(reply))throw new Exception("changed process");
     pid--;RecordInputChange();
     Assert(!WrittenScrollMatches(reply),"edited route rejected "+row);
   }
   Assert(WrittenScroll("不要向下滚动")==null&&WrittenScroll("滚到顶部再提交")==null,"written scroll exact intent");
   batch=null;afterTransfer=false;leg=0;route=new string[0];target=saved;pid=oldPid;
 }
 static void CheckDragApprovals(){
   var original=view;string originalTask=task,originalModel=opt.model;
   var originalButton=Btn("approve").Content;
   try{
     foreach(bool stopNow in new[]{false,true}){
       int token=++seq,writes=0;busy=true;paused=false;pending=null;
       try{
         Func<CancellationToken,Task> write=ct=>{writes++;return Task.FromResult(true);};
         CommitMotion(token,write).GetAwaiter().GetResult();
         Assert(moving==null,"worker finished before dispatcher acknowledgement");
         RetireMotion(token-1);
         try{CommitMotion(token,write).GetAwaiter().GetResult();throw new Exception("replayed motion");}
         catch(OperationCanceledException){}
         if(stopNow)Stop(false);else Pause();
         Assert(writes==1&&!busy&&!paused&&seq!=token&&status.Text.Contains("拖动已中断"),
           "released motion cannot resume or replay on pause/stop");
       }finally{RetireMotion(token);}
     }
     foreach(string change in new[]{"valid","undo","task","model","prompt","button","scope","box","end","source",
       "destination","contacts","target","area","replacement","item","message","hidden","request","paused"}){
       busy=true;paused=false;input.Clear();task="拖动图形";opt.model="test/first";
       view=ReviewPage("测试控件");var item=view.controls[0];
       previewContacts=new DragContact[2];previewStart=new IntPtr(100);previewEnd=new IntPtr(200);
       var reply=pending=new Reply{action="drag",id=0,end=new[]{400,600},box=new[]{1,2,3,4},message="预览"};
       status.Text="本次拖动";Btn("approve").Content="确认执行";Panel("systemDrag",true);
       var check=BindDragApproval(reply,item,new PageRead(),status.Text);
       if(change=="undo"){RecordInputChange();RecordInputChange();}
       if(change=="task")task="新的指令";
       if(change=="model")opt.model="test/other";
       if(change=="prompt")status.Text="其他";
       if(change=="button")Btn("approve").Content="继续";
       if(change=="scope")pinned=!pinned;
       if(change=="box")reply.box[1]++;
       if(change=="end")reply.end[1]++;
       if(change=="source")previewStart=IntPtr.Zero;
       if(change=="destination")previewEnd=IntPtr.Zero;
       if(change=="contacts")previewContacts=new DragContact[2];
       if(change=="target")view.controls[0]=ReviewPage("同位置新控件").controls[0];
       if(change=="area")view.area=new System.Windows.Rect(1,2,3,4);
       if(change=="replacement")pending=new Reply{action="drag"};
       if(change=="item")item.rect=new System.Windows.Rect(7,8,9,10);
       if(change=="message")reply.message="已改变";
       if(change=="hidden")Panel("systemDrag",false);
       if(change=="request")requestGeneration++;
       if(change=="paused")paused=true;
       Assert(check()==(change=="valid"),"bound drag approval "+change);
       if(change=="scope")pinned=!pinned;
     }
   }finally{
     previewStart=previewEnd=IntPtr.Zero;previewContacts=null;Panel("systemDrag",false);
     busy=paused=false;pending=null;view=original;task=originalTask;opt.model=originalModel;
     Btn("approve").Content=originalButton;
   }
 }
 public static void CheckFocusRequests(string xaml){
   foreach(int duration in new[]{0,250,450,700,1000}){
     var interval=new InputInterval();
     long start=(long)uint.MaxValue-80;
     if(interval.Active(0))throw new Exception("unarmed interval");
     interval.Start(start,duration);
     Assert(interval.Active(start)==(duration>0)&&(!interval.Active(start+duration))&&
       (duration==0||interval.Active(start+duration-1))&&!interval.Active(start+duration+4294967296L),
       "monotonic input interval ms="+duration);
   }
   Assert(BeyondJitter(new POINT{x=int.MinValue},new POINT{x=int.MaxValue})&&
     !BeyondJitter(new POINT(),new POINT{y=6})&&BeyondJitter(new POINT(),new POINT{x=1,y=6}),
     "signed input displacement and jitter boundary");
   int caller=Thread.CurrentThread.ManagedThreadId,work=0,commits=0;
   Func<Func<bool>,bool> accept=valid=>{
     Interlocked.Increment(ref work);
     if(!valid())return false;
     Interlocked.Increment(ref commits);return true;
   };
   Assert(!RequestFocus(600,()=>false,accept).GetAwaiter().GetResult().HasValue&&work==0,
     "cancelled request never contacted provider");
   foreach(string failure in new[]{"late","fault","stop","staleSuccess"}){
     using(var entered=new ManualResetEventSlim())
     using(var release=new ManualResetEventSlim()){
       int token=++seq;
       bool timed=failure=="late"||failure=="fault";
       var clock=System.Diagnostics.Stopwatch.StartNew();
       var active=RequestFocus(timed?250:2000,()=>seq==token,valid=>{
         if(Thread.CurrentThread.ManagedThreadId==caller)throw new Exception("provider ran on caller");
         Interlocked.Increment(ref work);
         entered.Set();
         if(!release.Wait(4000))throw new TimeoutException("provider barrier");
         if(failure=="fault")throw new IOException("late provider failure");
         if(failure=="staleSuccess")return true;
         if(valid())Interlocked.Increment(ref commits);
         return false;
       });
       try{
         if(!entered.Wait(1500))throw new TimeoutException("provider did not start");
         if(timed&&!active.Wait(1700))throw new TimeoutException("caller did not resume");
         if(!timed)seq++;
         int previousWork=work;
         Assert(!RequestFocus(600,()=>true,accept).GetAwaiter().GetResult().HasValue&&previousWork==work&&
           focusProvider.CurrentCount==0,"no queued request behind "+failure);
       }finally{release.Set();}
       if(active.GetAwaiter().GetResult().HasValue)throw new Exception("stale focus result accepted");
       if(!SpinWait.SpinUntil(()=>focusProvider.CurrentCount==1,2500))throw new TimeoutException("focus gate held");
       Assert(commits==0,"no simulated focus after "+failure+" elapsedMs="+clock.ElapsedMilliseconds);
     }
   }
   Assert(RequestFocus(1800,()=>true,valid=>false).GetAwaiter().GetResult()==false,
     "provider refusal distinguished from timeout");
   Assert(RequestFocus(1800,()=>true,accept).GetAwaiter().GetResult()==true&&commits==1&&work==5,
     "fresh operation after blocked provider runs exactly once");
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;choose=Btn("choose");
   VerifyWindowNumbers();
   VerifyWrittenNavigation();
   var receipt=new BarReceipt();
   receipt.Expect(17,true);
   Assert(receipt.Take(false)==0&&receipt.Take(true)==17&&receipt.Take(true)==0,"visibility receipt emitted once at requested state");
   receipt.Expect(18,false);receipt.Expect(19,true);
   Assert(receipt.Take(false)==0&&receipt.Take(true)==19,"new visibility request supersedes unfinished animation");
   var previousOutput=Console.Out;
   using(var replies=new StringWriter()){
     try{
       Console.SetOut(replies);
       Receive("{\"barState\":\"hide\",\"barRequest\":4294967297}");
       Receive("{\"barState\":\"hide\"}");
     }finally{Console.SetOut(previousOutput);}
     var messages=replies.ToString().Split(new[]{Environment.NewLine},StringSplitOptions.RemoveEmptyEntries);
     Assert(messages.Length==2&&messages[0].Contains("\"barRequest\":4294967297")&&
       messages.All(s=>s.Contains("\"visible\":false"))&&!messages[1].Contains("barRequest")&&!bar.IsVisible,
       "hidden idempotent hide acknowledges 64-bit request and legacy command");
   }
   CheckHostStopReceipt();
   var priorHost=browserHost;
   try{
     browserHost=new BrowserHost{inputStamp=()=>0,front=()=>null};
     CheckHostChannel();
   }finally{browserHost=priorHost;}
   CheckQueuedPages();
   CheckDragApprovals();
   CheckNavigationCalls();
   CheckWindowActionOverlap();
   CheckSwitchCalls();
   CheckKeyCalls();
   CheckWrittenScroll();
   Assert(!bar.IsVisible,"numbered-window and post-write checks stayed hidden");
 }
 static void CheckTileRecovery(Shared first,Shared second){
   var old=new Placement{show=3,normal=new Box{left=10,right=510,top=10,bottom=310}};
   var moved=new Placement{show=1};
   var work=new System.Windows.Rect(0,0,1000,700);
   var clipped=new System.Windows.Rect(0,0,640,700);
   Func<Shared,int,Tile> make=(w,x)=>new Tile{window=CopyWindow(w),before=work,initial=old,
     expected=old,work=work,goal=new System.Windows.Rect(x,0,500,700),side=x==0?"左":"右"};
   var pair=new[]{make(first,0),make(second,500)};
   var prior=undoLayout;
   try{
     busy=true;paused=false;layout=pair;PreviewLayout();
     Assert(pending.validControl(),"fresh layout approval");
     RecordInputChange();RecordInputChange();
     Assert(!pending.validControl(),"layout edit and undo rejected");
     PreviewLayout();shared.Reverse();
     Assert(!pending.validControl(),"layout scope reorder rejected");
     shared.Reverse();PreviewLayout();requestGeneration++;
     Assert(!pending.validControl(),"layout stale request rejected");
     var other=old;other.normal.left++;
     Assert(!SamePlacement(old,other)&&!SamePlacement(old,moved),"layout hidden restore rectangle and show mode checked");
     foreach(var cause in new[]{"stop","refusal","clipped","state","before","check"}){
       undoLayout=null;
       CommitTiles(pair,()=>true,t=>{},t=>{},t=>moved,t=>t.goal,t=>work);
       var restore=undoLayout;
       Assert(restore.Length==2&&restore[0].window!=pair[0].window&&restore[1].before==pair[1].goal,"layout recovery identities "+cause);
       int calls=0;bool live=cause!="before",blocked=false;
       try{
         CommitTiles(restore,()=>live,t=>{if(cause=="check")live=false;},t=>{
           calls++;
           if(cause=="stop")live=false;
           if(cause=="refusal"&&calls==2)throw new InvalidOperationException("refused");
         },t=>cause=="state"&&calls==2?moved:old,t=>cause=="clipped"&&calls==2?clipped:t.goal,t=>work);
       }catch(OperationCanceledException){blocked=cause=="before"||cause=="check"||cause=="stop";}
       catch(InvalidOperationException e){blocked=e.Message=="refused";}
       catch(Exception e){blocked=e.Message.Contains("应用限制");}
       bool untouched=cause=="before"||cause=="check";
       Assert(blocked&&calls==(untouched?0:cause=="stop"?1:2)&&undoLayout.Length==(untouched?2:1),"layout interrupted "+cause);
       if(!untouched){
         var retry=undoLayout[0];
         Assert(SameWindow(retry.window,second)&&retry.goal==work&&SamePlacement(retry.initial,old)&&
           retry.before==(cause=="clipped"?clipped:cause=="state"?work:pair[1].goal),"only unfinished window remains "+cause);
       }
       int count=0;
       CommitTiles(undoLayout,()=>true,t=>{},t=>count++,t=>old,t=>t.goal,t=>work);
       Assert(undoLayout==null&&count==(untouched?2:1),"layout recovery consumed "+cause);
     }
     bool stop=false;
     try{CommitTiles(pair,()=>!stop,t=>{},t=>stop=true,t=>moved,t=>t.goal,t=>work);}
     catch(OperationCanceledException){}
     Assert(undoLayout.Length==1&&SameWindow(undoLayout[0].window,first),"partial arrangement recoverable");
     var saved=undoLayout;
     var same=make(first,0);same.goal=same.before;
     CommitTiles(new[]{same},()=>true,t=>{},t=>{},t=>old,t=>t.goal,t=>work);
     Assert(saved==undoLayout,"unchanged layout preserves last recovery");
     Console.WriteLine("PASS layout approval, partial arrangement, no-op and six interrupted recoveries");
   }finally{undoLayout=prior;layout=null;pending=null;busy=false;Panel("controls",false);}
 }
 public static void CheckWindowBinding(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;
   var a=new Shared{handle=new IntPtr(71),process=11,name="窗口甲"};
   var b=new Shared{handle=new IntPtr(72),process=12,name="编辑器"};
   var c=new Shared{handle=new IntPtr(73),process=12,name="编辑器"};
   target=a.handle;pid=a.process;shared.Clear();shared.Add(a);shared.Add(b);
   CheckTileRecovery(a,b);
   task="切换到编辑器然后打开设置";BeginRoute(task);
   Action<Action,string> reject=(read,label)=>{
     try{read();}catch(InvalidOperationException){Assert(true,label);return;}
     throw new Exception("stale target accepted: "+label);
   };
   Func<Reply> reply=()=>new Reply{seq=seq,action="switch",window=1};
   var offered=new SwitchTargets();
   shared[1]=c;
   reject(()=>offered.Bind(reply()),"replacement between model request and response rejected");
   shared[1]=b;
   var invalid=reply();invalid.seq--;
   reject(()=>offered.Bind(invalid),"reply from older step rejected");
   invalid=reply();invalid.window=-1;
   reject(()=>offered.Bind(invalid),"negative window slot rejected");
   var answer=reply();
   offered.Bind(answer);
   var snapshot=ApprovedWindow(answer);
   Assert(SameWindow(snapshot,b)&&snapshot!=b,"approval returned the frozen destination");
   var changed=reply();
   offered.Bind(changed,()=>{shared[1]=c;return true;});
   reject(()=>ApprovedWindow(changed),"list replacement during enumeration rejected");
   shared[1]=b;
   changed=reply();
   offered.Bind(changed,()=>{changed.window=0;return true;});
   reject(()=>ApprovedWindow(changed),"slot changed during enumeration rejected");
   changed=reply();offered.Bind(changed);changed.seq++;
   reject(()=>ApprovedWindow(changed),"changed reply sequence rejected");
   shared.Reverse();
   reject(()=>ApprovedWindow(answer),"reordered shared list after preview rejected");
   shared.Reverse();b.name="编辑器 - 新标题";
   reject(()=>ApprovedWindow(answer),"in-place title change rejected");
   Assert(snapshot.name=="编辑器","preview did not retain a mutable title");
   b.name="编辑器";b.process++;
   reject(()=>ApprovedWindow(answer),"same handle in another process rejected");
   b.process--;answer.window=0;
   reject(()=>ApprovedWindow(answer),"changed action slot rejected");
   answer.window=1;target=c.handle;
   reject(()=>ApprovedWindow(answer),"different source window rejected");
   target=a.handle;pid++;
   reject(()=>ApprovedWindow(answer),"changed source process rejected");
   pid--;pinned=false;
   reject(()=>ApprovedWindow(answer),"changed sharing scope rejected");
   pinned=true;leg++;
   reject(()=>ApprovedWindow(answer),"advanced route rejected");
   leg--;requestGeneration++;
   reject(()=>ApprovedWindow(answer),"new request invalidated approval");
   foreach(string text in new[]{"不要切换到编辑器","输入切换到编辑器","“切换到编辑器”","告诉我编辑器在哪里",
       "切换到编辑器然后打开设置","切换到编辑器副本","打开帮助然后切换到编辑器"}){
     if(ExplicitWindowSwitch(text,b))throw new Exception("mere mention authorized switch "+text);
   }
   Assert(ExplicitWindowSwitch("切换到编辑器",b)&&ExplicitWindowSwitch("切到「编辑器」",b),
     "automatic switch requires an explicit current clause naming the destination");
   var tabs=new System.Collections.Generic.List<Item>{new Item{id=4,kind="TabItem",name="编辑器"}};
   foreach(var quoted in new[]{"“切换到编辑器”","请“切换到编辑器”","「切换到编辑器」","『切换到编辑器』","‘切换到编辑器’",
       "\"切换到编辑器\"","“切换到编辑器","切换到“编辑器","切换到编辑器”","切换到「编辑器”"}){
     foreach(bool voice in new[]{false,true}){
       BeginRoute(quoted+"然后打开帮助",voice);
       if(route.Length>0)throw new Exception("quoted or partial command created a local route: "+quoted);
     }
     var first=StreamingClauses(quoted+"然后打开帮助")[0];
     if(WindowLabel(first)!=""||Navigation(first,tabs)!=null||NavigationAllowed(quoted))
       throw new Exception("quoted command was eligible for navigation: "+quoted);
   }
   Assert(true,"typed and streamed quoted commands and incomplete titles stay inert");
   foreach(string value in new[]{"输入编辑器","输入“切换到编辑器”","填写打开设置","搜索帮助","不要切换到编辑器","别点击帮助"}){
     if(NavigationAllowed(value))throw new Exception("literal or negated navigation: "+value);
   }
   Assert(NavigationAllowed("打开设置")&&NavigationAllowed("切换到「编辑器」")&&NavigationAllowed("向下滚动"),
     "dictation and negations require review, explicit navigation retained");
   foreach(string label in new[]{"“编辑器”","「编辑器」","『编辑器』","‘编辑器’","\"编辑器\""}){
     BeginRoute("请切换到"+label+"然后打开帮助",true);
     if(route.Length!=2||WindowLabel(route[0])!="编辑器"||route[1]!="打开帮助"||
       Navigation(FirstClause("打开"+label),tabs)==null)throw new Exception("lost quoted destination "+label);
   }
   var compound=StreamingClauses("切换到“项目，然后归档”然后打开帮助");
   Assert(compound.Length==2&&WindowLabel(compound[0])=="项目，然后归档"&&compound[1]=="打开帮助",
     "quoted titles preserve internal separators and work with five quote styles");
   task="切换到编辑器然后打开设置";BeginRoute(task);
   var choices=new System.Collections.Generic.List<Shared>{b,c};
   var list=new WindowNumbers{ticket=seq,until=DateTime.UtcNow.AddSeconds(60)};
   var left=new System.Windows.Rect(-700,50,600,450);
   var right=new System.Windows.Rect(100,50,600,450);
   list.Describe(choices,h=>h==b.handle?left:right);
   choices.Reverse();
   var chosen=list.Resolve(2,choices);
   Assert(chosen==c&&list.captions[0]!=list.captions[1],"numbered titles follow original display order across z-order change");
   shared[1]=c;answer=reply();
   new SwitchTargets().Bind(answer,()=>list.SamePosition(chosen));
   Assert(ApprovedWindow(answer).handle==c.handle,"same-title coordinates kept through approval");
   right.X++;
   reject(()=>list.Resolve(2,choices),"moved same-title window invalidated numbered reply");
   reject(()=>ApprovedWindow(answer),"movement after numbered selection rejected at approval");
   right.X--;right.Width++;
   reject(()=>ApprovedWindow(answer),"resized same-title destination rejected");
   right.Width--;c.name="改名";
   reject(()=>list.Resolve(2,choices),"window list stores independent titles");
   c.name="编辑器";
   int reads=0;
   list.Describe(new System.Collections.Generic.List<Shared>{a,b},h=>{reads++;return left;});
   Assert(list.Resolve(2,new System.Collections.Generic.List<Shared>{b,a})==b&&reads==0,
     "unique titles do not depend on geometry");
   // Exercise the real reply parser. No window lookup, focus or consent.
   route=new string[0];task="输入编辑器";shared[1]=b;
   ((System.Windows.Controls.CheckBox)bar.FindName("auto")).IsChecked=true;
   busy=true;paused=false;requestedWindows=new SwitchTargets();
   StartModelDeadline(seq);
   var originalDeadline=modelDeadline;
   Receive(json.Serialize(new Reply{seq=seq-1,action="answer",message="旧回复"}));
   Assert(modelDeadline==originalDeadline&&originalDeadline.IsEnabled,"stale model reply left active deadline intact");
   Receive(json.Serialize(reply()));
   Assert(modelDeadline==null&&!originalDeadline.IsEnabled,"manual confirmation no longer owns a model timer");
   Assert(pending!=null&&pending.validSwitch!=null&&Shown("controls")&&status.Text.Contains("编辑器"),
     "model mention stayed at manual preview with auto navigation enabled");
   Stop(false);
   busy=true;requestedWindows=new SwitchTargets();shared[1]=c;
   Receive(json.Serialize(reply()));
   Assert(!busy&&pending==null&&requestedWindows==null&&status.Text.Contains("共享窗口已变化")&&!bar.IsVisible,
     "replacement blocked by production reply handler, hidden throughout");
   busy=true;
   StartModelDeadline(++seq,1);
   for(int i=0;i<1000;i++){
     var previous=modelDeadline;
     StartModelDeadline(++seq);
     if(previous.IsEnabled||!modelDeadline.IsEnabled)throw new Exception("obsolete response timer");
   }
   var live=modelDeadline;
   StartModelDeadline(seq-1,1);LayoutPump(50);
   Assert(busy&&modelDeadline==live&&live.IsEnabled,"1000 timer replacements and late writes cannot expire a new request");
   Pause();
   Assert(paused&&modelDeadline==null&&!live.IsEnabled,"pause detached active request timer");
   paused=false;StartModelDeadline(++seq,1);live=modelDeadline;Stop(false);
   Assert(!busy&&modelDeadline==null&&!live.IsEnabled,"stop detached active request timer");
   busy=true;StartModelDeadline(++seq,10);live=modelDeadline;LayoutPump(140);
   Assert(!busy&&modelDeadline==null&&!live.IsEnabled&&status.Text.Contains("模型响应超时"),
     "only the current unanswered model request timed out");
   CheckWindowTrail();
 }
 static void CheckWindowTrail(){
   Action<Action,string> reject=(tryIt,label)=>{
     try{tryIt();}catch(InvalidOperationException){Assert(true,label);return;}
     throw new Exception("accepted invalid switch: "+label);
   };
   choose=Btn("choose");steps.Clear();
   ((System.Windows.Controls.CheckBox)bar.FindName("auto")).IsChecked=false;
   var a=new Shared{handle=new IntPtr(141),process=41,name="资料"};
   var b=new Shared{handle=new IntPtr(142),process=42,name="编辑器"};
   var c=new Shared{handle=new IntPtr(143),process=42,name="日历"};
   var d=new Shared{handle=new IntPtr(144),process=42,name="编辑器"};
   var live=new System.Collections.Generic.List<Shared>{CopyWindow(a),CopyWindow(b),CopyWindow(c)};
   Func<IntPtr,Shared> lookup=h=>live.Find(item=>item.handle==h);
   shared.Clear();shared.Add(CopyWindow(a));shared.Add(CopyWindow(b));shared.Add(CopyWindow(c));
   target=a.handle;pid=a.process;pinned=true;
   input.Clear();
   const string transferText="把选中的文字填到编辑器的备注然后切换到编辑器然后向下滚动然后";
   foreach(int size in new[]{23,24,25}){
     BeginRoute(String.Concat(Enumerable.Repeat("切换到日历然后",size-4))+transferText+"回到最初的窗口");
     Assert(ExcessTransferSteps()==(size>24)&&HasWindowReturn(route),"combined transfer budget "+size);
   }
   foreach(string scenario in new[]{"previous","twoBack","origin","denied","edited","retitled","reused","removed","wrong","stop"}){
     string lastStep=scenario=="previous"?"切回上一个窗口":scenario=="twoBack"?"回到上上个窗口":"回到最初的窗口";
     task="切换到日历然后"+transferText+lastStep;BeginRoute(task,true);
     Assert(route.Length==2&&WrittenReturn(route[1]),"return preserved in selection tail "+scenario);
     var history=windowTrail=new WindowTrail(lookup);
     CompleteRouteSwitch(c,c.handle);
     leg=1;task=CurrentTask();transferPrefix=leg;route=new string[0];leg=0;
     var plan=new SelectionPlan{from=c,to=b};
     batch=new SelectionBatch();batch.plans.Add(plan);
     var rest=TransferParts(task).Skip(1).ToArray();
     reject(()=>batch.PlanNavigation(new[]{"切换到编辑器",lastStep,"打开设置"},b,history),"no steps after return");
     reject(()=>batch.PlanNavigation(new[]{"切换到编辑器","点击提交","切换到日历",lastStep},b,history),"no extra destination");
     reject(()=>batch.PlanNavigation(rest,d,history),"same label cannot replace write destination");
     batch.PlanNavigation(rest,b,history);
     var expected=scenario=="previous"?c:a;
     if(!SameWindow(batch.returnWindow,expected)||!batch.Current(plan))throw new Exception("unexpected planned return");
     reject(StartWrittenNavigation,"no return while write still pending");
     batch.next=1;batch.displayed=()=>true;selection=null;busy=true;paused=false;
     StartWrittenNavigation();
     reject(StartWrittenNavigation,"completed write cannot enter navigation twice");
     Assert(batch.plans.Count==0&&batch.displayed==null&&WrittenRouteCurrent(),"retire write before navigating "+scenario);
     if(scenario=="previous"){
       paused=true;
       var timer=new WrittenWindowWait();
       Assert(timer.Live(unchecked(timer.start+59999))&&!timer.Live(unchecked(timer.start+60000)),
         "written window elapsed deadline");
       Assert(timer.Ready(b,b,w=>true,()=>b.handle,()=>false)&&
         !timer.Ready(b,d,w=>true,()=>b.handle,()=>false)&&
         !timer.Ready(b,b,w=>true,()=>a.handle,()=>false)&&
         !timer.Ready(b,b,w=>true,()=>b.handle,()=>true)&&
         !timer.Ready(b,b,w=>{paused=false;return true;},()=>b.handle,()=>false),
         "written window rechecks identity, foreground, held mouse and pause after lookup");
       paused=false;
     }
     CompleteRouteSwitch(b,b.handle);leg=1;
     if(!WrittenScrollMatches(new Reply{action="scroll",text="down"}))throw new Exception("lost written scroll");
     leg++;
     if(scenario=="edited")RecordInputChange();
     if(scenario=="retitled")live[0].name="改名";
     if(scenario=="reused")live[0].process++;
     if(scenario=="removed")shared.RemoveAt(0);
     if(scenario=="wrong")route[leg]="切回上一个窗口";
     if(scenario=="stop"){
       Stop(false);Assert(windowTrail==null&&batch==null&&!afterTransfer&&pending==null,"stop clears written return");
     }else if(scenario=="edited"||scenario=="retitled"||scenario=="reused"||scenario=="removed"||scenario=="wrong"){
       Assert(!WrittenRouteCurrent(),"stale written return "+scenario);
     }else{
       if(!RouteWindow()||!SameWindow(expected,ApprovedWindow(pending)))throw new Exception("wrong written return proposal");
       var proposal=pending;
       if(scenario=="denied"){
         waitingFocus=CopyWindow(expected);paused=true;focusUntil=DateTime.UtcNow.AddSeconds(60);
         var waiting=new RouteFocus(expected,proposal);
         if(waiting.Take(expected,b.handle)||!waiting.Take(expected,expected.handle))throw new Exception("written focus wait");
         reject(()=>waiting.Take(expected,expected.handle),"written focus resumed once");
       }
       CompleteRouteSwitch(expected,expected.handle);
       Assert(target==expected.handle&&batch.next==1&&batch.plans.Count==0&&!proposal.validSwitch(),
         "verified written return without replay "+scenario);
     }
     live[0]=CopyWindow(a);if(shared.Count==2)shared.Insert(0,CopyWindow(a));
     Stop(false);target=a.handle;pid=a.process;steps.Clear();
   }
   foreach(string mode in new[]{"save","away","resume","verify","retire","restore","after","newRequest","cleared"}){
     task="指出收藏夹然后切换到编辑器然后切回上一个窗口然后点它";
     BeginRoute(task,true);
     Action duringRead=null;
     var path=windowTrail=new WindowTrail(h=>{
       var action=duringRead;duringRead=null;
       if(action!=null)action();
       return lookup(h);
     });
     indicated=new Reference{handle=a.handle,process=a.process,runtime=new[]{3},expires=DateTime.UtcNow.AddSeconds(60)};
     Action replace=()=>{var priorMark=indicated;indicated=new Reference();indicated=priorMark;};
     if(mode=="save"){
       duringRead=replace;
       reject(()=>path.SaveMark(),"changed mark during source check");
     }else{
       path.SaveMark();leg++;
       CompleteRouteSwitch(b,b.handle);leg++;
       if(mode=="away"){
         replace();
         reject(()=>path.Destination(WindowReturn(CurrentTask())),"temporary mark in second window");
       }else{
         var back=path.Destination(WindowReturn(CurrentTask()));
         CompleteRouteSwitch(back,back.handle);leg++;
         if(mode=="resume"){
           duringRead=replace;
           reject(()=>path.ResumeMark(),"changed mark during return check");
         }else{
           path.ResumeMark();
           var approval=CaptureVoiceMark();
           Assert(approval!=null&&approval(),"fresh return approval "+mode);
           if(mode=="cleared"){
             indicated=null;
             reject(()=>path.ResumeMark(),"cleared mark cannot be restored by a retry");
           }
           if(mode=="verify")duringRead=replace;
           if(mode=="retire")duringRead=()=>windowTrail=null;
           if(mode=="restore")replace();
           if(mode=="newRequest")duringRead=()=>requestGeneration++;
           if(mode=="after")duringRead=()=>leg++;
           Assert(!approval()&&!approval(),"changed return approval stays invalid "+mode);
         }
       }
     }
     Stop(false);indicated=null;target=a.handle;pid=a.process;steps.Clear();
   }
   foreach(var bad in new[]{"指出收藏夹然后切换到编辑器然后点它","指出收藏夹然后切换到编辑器然后打开设置然后切回上一个窗口然后点它",
     "指出收藏夹然后切换到编辑器然后切换到资料然后点它","点击收藏夹然后切换到编辑器然后切回上一个窗口然后点它"}){
     BeginRoute(bad);Assert(ReturningReference()<0,"no implicit carry "+bad);
   }
   foreach(string scenario in new[]{"single","group","wrong","expired","request","edit","route","title","scope",
     "runtime","label","frame","renewed","groupOrder","groupName","groupChoice","groupFrame",
     "groupDuringList","groupDuringArrival","changedBeforeReturn"}){
     bool group=scenario.StartsWith("group",StringComparison.Ordinal),multi=group||scenario=="wrong";
     task=(group?"标出所有按钮":"指出收藏夹")+"然后切换到编辑器"+(multi?"然后切到日历":"")+
       (group?"然后回到最初的窗口然后点第二个":"然后切回上一个窗口然后点它");
     if(scenario=="group")task+="然后点上一个";
     BeginRoute(task,true);
     var path=windowTrail=new WindowTrail(lookup);
     var mark=indicated=new Reference{handle=a.handle,process=a.process,name="收藏夹",kind="TabItem",
       frame=new System.Windows.Rect(20,30,80,25),runtime=new[]{1,2},expires=DateTime.UtcNow.AddSeconds(80)};
     if(group)mark.group=new MarkGroup{ids=new[]{new[]{3},new[]{4}},names=new[]{"甲","乙"},
       frames=new[]{new System.Windows.Rect(1,1,10,10),new System.Windows.Rect(20,1,10,10)}};
     var until=mark.expires;
     Assert(MarkThenReference()&&ReturningReference()==route.Length-(scenario=="group"?2:1),"explicit mark route "+scenario);
     path.SaveMark();leg++;
     CompleteRouteSwitch(b,b.handle);leg++;
     Assert(indicated==null,"mark unavailable outside source "+scenario);
     if(multi){CompleteRouteSwitch(c,c.handle);leg++;}
     if(scenario=="wrong"){
       int count=steps.Count;
       reject(()=>path.Destination(WindowReturn(CurrentTask())),"wrong return refused before proposing focus");
       Assert(!path.Guard(b,null)(),"wrong return cannot be approved");
       reject(()=>CompleteRouteSwitch(b,b.handle),"wrong return cannot commit");
       Assert(target==c.handle&&steps.Count==count&&indicated==null,"no wrong intermediate switch");
       Stop(false);target=a.handle;pid=a.process;steps.Clear();continue;
     }
     if(scenario=="changedBeforeReturn"){
       mark.runtime[0]++;
       reject(()=>path.Destination(WindowReturn(CurrentTask())),"changed mark refused before return");
       Stop(false);target=a.handle;pid=a.process;steps.Clear();continue;
     }
     var back=path.Destination(WindowReturn(CurrentTask()));
     if(scenario=="groupDuringList"||scenario=="groupDuringArrival"){
       int count=steps.Count;
       Func<bool> change=()=>{mark.group.names[1]="丙";return true;};
       if(scenario=="groupDuringList")Assert(!path.Guard(back,change)(),"mark changed during candidate lookup");
       else reject(()=>CompleteRouteSwitch(back,back.handle,change),"mark changed during final focus check");
       Assert(target==c.handle&&steps.Count==count&&indicated==null&&!path.Current(),"invalid mark cannot advance history "+scenario);
       Stop(false);target=a.handle;pid=a.process;steps.Clear();continue;
     }
     CompleteRouteSwitch(back,back.handle);leg++;
     if(scenario=="expired")mark.expires=DateTime.UtcNow.AddSeconds(-1);
     if(scenario=="renewed")mark.expires=until.AddSeconds(1);
     if(scenario=="runtime")mark.runtime[0]++;
     if(scenario=="label")mark.fullLabel="同名的另一项";
     if(scenario=="frame")mark.frame.Offset(10,0);
     if(scenario=="groupOrder")Array.Reverse(mark.group.ids);
     if(scenario=="groupName")mark.group.names[1]="丙";
     if(scenario=="groupChoice")mark.group.chosen=1;
     if(scenario=="groupFrame")mark.group.frames[1].Offset(0,2);
     if(scenario=="edit")RecordInputChange();
     if(scenario=="request")requestGeneration++;
     if(scenario=="title")live[0].name="已更名";
     if(scenario=="route")route[leg]="打开它";
     if(scenario=="scope")pinned=false;
     if(scenario=="group"||scenario=="single"){
       path.ResumeMark();
       var guard=CaptureVoiceMark();
       Assert(indicated==mark&&mark.expires==until&&guard!=null&&guard()&&
         MarkIndex(mark,CurrentTask())==(group?2:0),"return requires approval without renewal "+scenario);
       if(group){
         Assert(PublishReference(CurrentTask(),guard,null,()=>true)&&!guard()&&path.Current()&&mark.group.chosen==2,
           "verified return advances relative choice and retires prior approval");
         leg++;
         guard=CaptureMark();
         Assert(CurrentTask()=="点上一个"&&guard!=null&&guard()&&MarkIndex(mark,CurrentTask())==1&&mark.expires==until,
           "relative reference after return uses verified choice without renewal");
         mark.group.ids[1][0]++;
       }
       else{
         var control=new Item{name=mark.name,kind=mark.kind,rect=mark.frame,id=0};
         var page=new View{controls=new System.Collections.Generic.List<Item>{control}};
         Assert(FollowMark(mark,page,0,x=>new[]{1,2})!=null&&FollowMark(mark,page,0,x=>new[]{1,3})==null,
           "same caption replacement rejected");
         var wasKind=mark.kind;
         try{
           mark.kind=control.kind="MenuItem";
           Func<System.Windows.Automation.ExpandCollapseState?,Reply> followMenu=state=>FollowMark(mark,page,0,x=>mark.runtime,x=>state);
           Assert(followMenu(System.Windows.Automation.ExpandCollapseState.Collapsed).action=="expand","marked submenu expands");
           Assert(followMenu(System.Windows.Automation.ExpandCollapseState.Expanded).action=="expand","open menu never toggles");
           Assert(followMenu(System.Windows.Automation.ExpandCollapseState.LeafNode).action=="click"&&followMenu(null).action=="click","leaf menu keeps invoke");
           Assert(followMenu(System.Windows.Automation.ExpandCollapseState.PartiallyExpanded)==null,"ambiguous menu rejected");
           Assert(FollowMark(mark,page,0,x=>new[]{1,3},x=>{throw new Exception("stale menu inspected");})==null,"stale menu rejected");
         }finally{control.kind=mark.kind=wasKind;}
         control.originalName="收藏夹其他";
         Assert(FollowMark(mark,page,0,x=>mark.runtime)==null,"full label drift rejected");
         control.originalName=null;page.controls.Add(control);
         Assert(FollowMark(mark,page,0,x=>mark.runtime)==null,"duplicate identity rejected");
         RecordInputChange();
       }
       Assert(!guard(),"approval invalidated "+scenario);
       End("模拟结束");Assert(indicated==null,"no restored mark after end");
     }else reject(()=>path.ResumeMark(),"return rejected "+scenario);
     live[0].name=a.name;pinned=true;target=a.handle;pid=a.process;windowTrail=null;steps.Clear();
   }
   var hits=new System.Collections.Generic.List<Shared>{b};
   var unique=UniqueSwitch(b,()=>hits);
   Assert(unique(),"one original candidate");
   hits.Add(d);
   Assert(!unique(),"late duplicate after named preview blocks approval");
   hits.RemoveAt(0);
   Assert(!unique(),"sole replacement with same title and process is not the approved HWND");
   hits.Insert(0,b);
   var list=new WindowNumbers{ticket=seq,until=DateTime.UtcNow.AddSeconds(60)};
   var left=new System.Windows.Rect(-123,80,600,450);
   var right=new System.Windows.Rect(123,80,600,450);
   reject(()=>list.Describe(hits,h=>left),"same title and same bounds cannot be distinguished");
   list.Describe(hits,h=>h==b.handle?left:right);
   hits.Reverse();
   Assert(list.StillListed(hits)&&list.Resolve(1,hits)==b,"number stays bound after z-order reversal");
   Assert(list.Resolve(WindowNumber("倒数第二个窗口"),hits)==b&&
     list.Resolve(WindowNumber("选从后往前数第一个窗口"),hits)==d&&
     list.Resolve(WindowNumber("倒数第三个窗口"),hits)==null&&WindowNumber("倒数第二个")==0&&
     WindowNumber("「倒数第二个窗口」")==0,"reverse windows use displayed order only, isolated from marks and quotes");
   Assert(!list.Live(unchecked(Environment.TickCount+60001)),"monotonic window list deadline survives wall clock rollback");
   requestGeneration++;Assert(!list.StillListed(hits),"prior request cannot resolve an identical list");
   list=new WindowNumbers{ticket=seq,until=DateTime.UtcNow.AddSeconds(60)};
   list.Describe(hits,h=>h==b.handle?left:right);
   pinned=!pinned;Assert(!list.StillListed(hits),"scope change invalidates identical choices");pinned=!pinned;
   right.X++;
   Assert(!list.StillListed(hits),"other numbered window moved after selection");
   right.X--;hits.Add(c);
   Assert(!list.StillListed(hits),"numbered preview rejected a new candidate");
   hits.Remove(c);list.until=DateTime.UtcNow.AddSeconds(-1);
   Assert(!list.StillListed(hits),"numbered preview expires after selection too");
   foreach(string word in new[]{"切回上上个窗口","切回到再上一个应用","返回上上一个窗口","回到再前一个窗口"})
     if(WindowReturn(word)!=ReturnTo.TwoBack||WindowLabel(word)!=""||!UnclearSpeech(word,.45))throw new Exception("two-back "+word);
   Assert(WindowLabel("切到“上上个窗口”")=="上上个窗口"&&WindowReturn("输入回到上上个窗口")==ReturnTo.None&&
     WindowReturn("不要切回上上个窗口")==ReturnTo.None,"two-back excludes literal speech and negation");
   const string backPrefix="切到编辑器然后切到日历然后切回上一个窗口";
   string repairBack=backPrefix+"，不对，改成上上个窗口";
   string backRoute="切到编辑器然后切到日历然后切回上上个窗口";
   Assert(RevisedWindow(repairBack)==backRoute&&RevisionTail(repairBack)==backRoute,"repair preserves full switch chain");
   var backGate=new VoiceGate();
   string partialBack=repairBack,finalBack=repairBack;
   Assert(backGate.Correct(ref partialBack,false)&&!backGate.Correct(ref finalBack,true)&&finalBack==backRoute,
     "stable return correction accepted");
   foreach(var changed in new[]{backPrefix,backPrefix+"，不对，改成最初的窗口",repairBack+"然后付款",repairBack.Replace("日历","资料")}){
     partialBack=repairBack;finalBack=changed;
     Assert(backGate.Correct(ref partialBack,false)&&backGate.Correct(ref finalBack,true)&&pending==null,
       "return correction cannot lose or replace route "+changed);
   }
   foreach(var invalid in new[]{backPrefix+"不对改成",backPrefix+"不对改成付款",repairBack.Replace("切到日历","输入日程"),backPrefix+"算了改成最初的窗口"})
     Assert(RevisedWindow(invalid)=="","unsafe return repair refused "+invalid);
   BeginRoute(backRoute,true,true);
   var deep=windowTrail=new WindowTrail(lookup);
   reject(()=>deep.PlanReturn(b,ReturnTo.TwoBack),"no second previous window before first transfer");
   CompleteRouteSwitch(b,b.handle);CompleteRouteSwitch(b,b.handle);
   reject(()=>deep.Destination(ReturnTo.TwoBack),"same window does not create history");
   reject(()=>deep.Arrive(c,b.handle),"failed second switch does not create history");
   reject(()=>deep.Destination(ReturnTo.TwoBack),"failed switch kept depth");
   CompleteRouteSwitch(c,c.handle);
   live.Add(CopyWindow(d));shared.Add(CopyWindow(d));
   Assert(SameWindow(deep.PlanReturn(d,ReturnTo.TwoBack),b),"planned two-back after transfer");
   CompleteRouteSwitch(d,d.handle);
   Assert(SameWindow(deep.Destination(ReturnTo.TwoBack),b)&&SameWindow(deep.Destination(ReturnTo.Origin),a)&&
     SameWindow(deep.Destination(ReturnTo.Previous),c),"four windows distinguish previous, two-back and origin");
   live[1].process++;
   reject(()=>deep.Destination(ReturnTo.TwoBack),"reused two-back handle cannot fall back to origin");
   live[1]=CopyWindow(b);live.RemoveAt(3);shared.RemoveAt(3);
   Stop(false);target=a.handle;pid=a.process;steps.Clear();
   foreach(string word in new[]{"切回刚才的窗口","切回到前一个应用","返回上一个窗口","切换到上一个窗口","再切回刚才窗口"})
     if(WindowReturn(word)!=ReturnTo.Previous||WindowLabel(word)!=""||!UnclearSpeech(word,.45))throw new Exception("previous "+word);
   foreach(string word in new[]{"回到最初的窗口","切回原来的应用","返回到开始时的窗口"})
     if(WindowReturn(word)!=ReturnTo.Origin||!UnclearSpeech(word,.45))throw new Exception("origin "+word);
   foreach(string word in new[]{"不要切回原来的窗口","输入切回刚才的窗口","切换到“上一个窗口”","切到上一个","返回","“切回刚才的窗口”","切回上一个窗口并发送"})
     if(WindowReturn(word)!=ReturnTo.None)throw new Exception("literal "+word);
   Assert(SpokenControl("不要切回原来的窗口")=="stop"&&WindowLabel("切换到“上一个窗口”")=="上一个窗口",
     "eight return forms, weak and negative speech, ordinals and quoted titles isolated");
   string choice,tail;
   Assert(SplitWindowAnswer("第二个然后打开帮助然后切回原来的窗口",out choice,out tail)&&
     tail=="打开帮助然后切回原来的窗口"&&!SplitWindowAnswer("第二个然后切回原来的窗口然后付款",out choice,out tail),
     "numbered continuation permits a return but no payment");
   Assert(RevisedWindow("切到编辑器，不对，改成日历")=="切换到日历"&&
     RevisedWindow("切到日历说错了切到画板不对换成资料")=="切换到资料"&&
     RevisionTail("切换到编辑器不对改为切到画板")=="切换到画板"&&
     RevisedWindow("输入切到编辑器不对改成日历")==null&&RevisedWindow("切到「不对改成日历」")==null,
     "abbreviated and repeated named corrections preserve switch intent and literal text");
   foreach(string suffix in new[]{"","切到","支付订单","删除内容","日历然后发送","第二个窗口","停止","输入消息","不要打开","关闭麦克风"})
     if(RevisedWindow("切到编辑器不对改成"+suffix)!="")throw new Exception("unsafe switch correction "+suffix);
   var gate=new VoiceGate();
   string part="切到编辑器不对改成画板",final="切到编辑器不对改成日历";
   Assert(gate.Correct(ref part,false)&&gate.Correct(ref final,true)&&!busy&&pending==null,
     "changed final cannot replace a complete corrected title");
   string original="切到编辑器";
   Assert(gate.Correct(ref part,false)&&gate.Correct(ref original,true)&&pending==null,
     "rescore cannot revive abandoned window");
   const string revised="切到编辑器，不对，改成日历";
   const string itinerary=revised+"，然后向下滚动，再切回原来的窗口";
   const string normalized="切换到日历然后向下滚动然后切回原来的窗口";
   Assert(RevisionTail(itinerary)==normalized&&UnclearSpeech(itinerary,.69)&&!UnclearSpeech(itinerary,.95),
     "named switch repair permits only scored navigation and return");
   foreach(string unsafeText in new[]{revised+"然后",revised+"然后发送",revised+"然后打开帮助然后付款",
      revised+"然后输入日程",revised+"然后切换到资料","切到资料算了改成日历","切到资料然后点击提交不对改成日历"})
     if(RevisionTail(unsafeText)!="")throw new Exception("unsafe corrected route "+unsafeText);
   foreach(var pair in new[]{new[]{itinerary,revised},new[]{revised+"然后",revised},
      new[]{revised+"接着向下滚动",revised+"然后向上滚动"},new[]{revised+"再改成",revised},
      new[]{revised+"再改成资料",revised},new[]{revised,revised+"助手"}}){
     if(!gate.Correct(ref pair[0],false)||!gate.Correct(ref pair[1],true)||busy||pending!=null)
       throw new Exception("rescored named route accepted");
   }
   part=revised;final=itinerary;
   Assert(gate.Correct(ref part,false)&&!gate.Correct(ref final,true)&&final==normalized,
     "stable named partial extends to a checked local route");
   BeginRoute(final,true,true);
   Assert(confirmWindowChange&&route.SequenceEqual(new[]{"切换到日历","向下滚动","切回原来的窗口"})&&HasWindowReturn(route),
     "corrected route keeps manual switch confirmation and window history");
   part=revised;final=revised+"再改为资料然后打开帮助";
   Assert(gate.Correct(ref part,false)&&!gate.Correct(ref final,true)&&final=="切换到资料然后打开帮助",
     "explicit second repair may replace the first window");
   const string secondChoice="第二个窗口",repair="第一个窗口不对改成第二个窗口";
   const string reverseChoice="倒数第二个窗口";
   Assert(gate.WindowAnswer(repair,false)==null&&
     gate.WindowAnswer(repair+"再改为"+reverseChoice+"然后向下滚动",true)==reverseChoice+"然后向下滚动"&&
     gate.WindowAnswer("倒数第",false)==null&&gate.WindowAnswer(reverseChoice,true)==reverseChoice&&
     gate.WindowAnswer(reverseChoice+"再换成第一个窗口",true)=="第一个窗口",
     "multiple ordinal repairs preserve final direction and local continuation");
   foreach(string rejected in new[]{repair+"再改成",repair+"再换成付款",reverseChoice+"然后提交",
       "选倒数第二个窗口然后打开“帮助”",repair+"再改成第二个再改成第三个再改成第四个再改成第五个"})
     if(gate.WindowAnswer(rejected,true)!="")throw new Exception("unsafe ordinal revision "+rejected);
   var beforeRoute=route;string beforeTask=task;
   reject(()=>ContinueWindowRoute(String.Join("然后",Enumerable.Repeat("向下滚动",24))),"overlong numbered continuation rejected before switch");
   Assert(route==beforeRoute&&task==beforeTask,"overlong reply keeps original route");
   foreach(var veto in new[]{new[]{reverseChoice,secondChoice},new[]{"倒数第",secondChoice},
      new[]{repair+"再改",repair},new[]{repair+"再改成第三个窗口",repair},
      new[]{secondChoice+"再改成"+reverseChoice,secondChoice+"再改成第二个窗口"}}){
     gate.WindowAnswer(veto[0],false);
     if(gate.WindowAnswer(veto[1],true)!="")throw new Exception("window direction or revision lost "+veto[0]);
   }
   foreach(var pair in new[]{new[]{secondChoice,"第三个窗口"},new[]{secondChoice+"然后",secondChoice},
     new[]{secondChoice+"然后打开帮助",secondChoice},new[]{repair+"然后打开帮助",repair+"然后打开设置"},
     new[]{repair+"不对",repair},new[]{repair+"然后向下滚动",repair}}){
     if(gate.WindowAnswer(pair[0],false)!=null||gate.WindowAnswer(pair[1],true)!=""||gate.WindowAnswer(secondChoice,true)!=secondChoice)
       throw new Exception("stale numbered route or state leaked to next utterance");
   }
   Assert(gate.WindowAnswer(secondChoice+"接着打开",false)==null&&
     gate.WindowAnswer(secondChoice+"然后打开帮助",true)==secondChoice+"然后打开帮助"&&
     gate.WindowAnswer(secondChoice,false)==null&&gate.WindowAnswer(secondChoice+"不对改成第三个窗口",true)=="第三个窗口"&&
     gate.WindowAnswer(secondChoice+"算了改成第三个窗口",true)=="",
     "numbered route retains continuation, rejects cancellation and permits explicit repair");
   var focus=new FocusProbe(a.handle,b.handle);
   Assert(focus.Observe(a.handle,0)==FocusResult.Waiting&&focus.Observe(IntPtr.Zero,35)==FocusResult.Waiting&&
     focus.Observe(b.handle,80)==FocusResult.Waiting&&focus.Observe(b.handle,119)==FocusResult.Waiting&&
     focus.Observe(b.handle,120)==FocusResult.Arrived,"stable foreground requires 40 ms between observations");
   foreach(IntPtr lost in new[]{IntPtr.Zero,a.handle,c.handle}){
     focus=new FocusProbe(a.handle,b.handle);focus.Observe(b.handle,0);
     if(focus.Observe(lost,40)!=FocusResult.Interrupted)throw new Exception("transient focus");
   }
   Assert(new FocusProbe(a.handle,b.handle).Observe(a.handle,1120)==FocusResult.Denied&&
     new FocusProbe(a.handle,b.handle).Observe(c.handle,20)==FocusResult.Interrupted&&
     new FocusProbe(a.handle,b.handle).Observe(IntPtr.Zero,1120)==FocusResult.Interrupted&&
     new FocusProbe(a.handle,b.handle).Observe(b.handle,3000)==FocusResult.Interrupted,
     "transient, stolen, absent and stalled focus cannot become a background success");
   task="切换到编辑器然后切到日历然后切回刚才的窗口然后回到最初的窗口";
   BeginRoute(task,true);
   Assert(route.Length==4&&HasWindowReturn(route),"four local clauses without model fallback");
   foreach(bool tracked in new[]{false,true})
   foreach(string cause in new[]{"destination","task","tail","sharing","model","request","trail"}){
     var plan=CopyWindow(b);
     var originalTask=task;var savedClause=route[1];var model=opt.model;
     var savedSharing=shared.Select(CopyWindow).ToArray();
     int request=requestGeneration;
     var owner=windowTrail=tracked?new WindowTrail(lookup):null;
     int calls=0;
     try{
       reject(()=>CompleteRouteSwitch(plan,b.handle,()=>{
         calls++;
         if(cause=="destination")plan.process++;
         if(cause=="task")task="改为切换到资料";
         if(cause=="tail")route[1]="切换到别处";
         if(cause=="sharing")shared.Clear();
         if(cause=="model")opt.model="changed/test";
         if(cause=="request")requestGeneration++;
         if(cause=="trail")windowTrail=new WindowTrail(lookup);
         return true;
       }),"reject final focus change tracked="+tracked+" "+cause);
       if(calls!=1||target!=a.handle||pid!=a.process||steps.Count!=0||leg!=0)
         throw new Exception("invalid switch changed history "+cause);
     }finally{
       task=originalTask;route[1]=savedClause;opt.model=model;requestGeneration=request;
       shared.Clear();shared.AddRange(savedSharing);windowTrail=owner;
     }
     if(tracked)reject(()=>owner.Destination(ReturnTo.Previous),"no history after final focus change "+cause);
   }
   bool mutate=false;
   var changing=windowTrail=new WindowTrail(h=>{
     if(mutate&&h==a.handle)target=c.handle;
     return lookup(h);
   });
   mutate=true;
   Assert(!changing.Current(),"source target changed inside identity lookup");
   target=a.handle;
   windowTrail=null;
   CompleteRouteSwitch(b,b.handle,()=>true);
   Assert(target==b.handle&&pid==b.process&&steps.Count==1,"stable untracked arrival committed once");
   Select(a);steps.Clear();
   var trail=windowTrail=new WindowTrail(lookup);
   reject(()=>trail.Destination(ReturnTo.Previous),"no fabricated history before first switch");
   busy=true;paused=false;
   OfferSwitch(b,b.name);
   var first=pending;
   if(!first.validSwitchPrompt())throw new Exception("initial switch prompt");
   var prompt=status.Text;
   status.Text="其他提示";if(first.validSwitchPrompt())throw new Exception("changed prompt");
   status.Text=prompt;input.Text="用户输入";if(first.validSwitchPrompt())throw new Exception("edited switch");
   input.Clear();switchEdits++;
   Assert(!first.validSwitchPrompt(),"changed prompt, typed input and erased input invalidate approval");
   pending=null;OfferSwitch(b,b.name);
   var accepted=pending;
   var destination=ApprovedWindow(accepted);
   route[1]="切到画板";
   reject(()=>ApprovedWindow(accepted),"changed future step invalidates current switch");
   route[1]="切到日历";
   windowTrail=new WindowTrail(lookup);
   reject(()=>ApprovedWindow(accepted),"replacement trail cannot inherit switch approval");
   windowTrail=trail;
   var stale=trail.Guard(b,()=>{live[0].name="新资料";return true;});
   Assert(!stale(),"source changed during candidate lookup rejected");
   live[0]=CopyWindow(a);
   reject(()=>trail.Arrive(destination,c.handle),"failed focus did not commit history");
   reject(()=>trail.Destination(ReturnTo.Previous),"no history after failed switch");
   // Simulate the focus refusal without touching a window or starting a real timer.
   paused=true;pending=null;waitingFocus=destination;focusUntil=DateTime.UtcNow.AddSeconds(60);
   System.Windows.Controls.TextChangedEventHandler trackEdits=(sender,args)=>RecordInputChange();
   input.TextChanged+=trackEdits;
   try{
     int now=Environment.TickCount;
     var guard=focusWait=new FocusWait(now);
     Assert(guard.Valid()&&!guard.Expired(unchecked(now+59999))&&guard.Expired(unchecked(now+60000)),
       "focus timeout monotonic boundary");
     int nearWrap=Int32.MaxValue-5000;
     Assert(new FocusWait(nearWrap).Expired(unchecked(nearWrap+60000)),"focus timeout across tick wrap");
     string savedModel=opt.model,savedCustom=opt.custom;
     opt.model="fixture/other";Assert(!guard.Valid(),"focus wait rejects changed model");opt.model=savedModel;
     opt.custom="新指令";Assert(!guard.Valid(),"focus wait rejects changed instructions");opt.custom=savedCustom;
     input.Text="继";input.Text="继续";guard.edits.ClearResume();
     Assert(guard.Valid(),"uninterrupted typed resume preserved");
     input.Text="新任务";input.Clear();input.Text="继续";guard.edits.ClearResume();
     Assert(!guard.Valid(),"paused edit undo cannot be masked by typed resume");
     guard=focusWait=new FocusWait(now);
     var oldTail=focusTail;focusTail="打开其他内容";
     Assert(!guard.Valid(),"changed spoken remainder rejected");focusTail=oldTail;
     waitingFocus=CopyWindow(destination);waitingFocus.process++;
     Assert(!guard.Valid(),"wrong process rejected during focus wait");waitingFocus=destination;
     requestGeneration++;
     Assert(!guard.Valid(),"new speech generation invalidates focus wait");requestGeneration--;
   }finally{input.TextChanged-=trackEdits;focusWait=null;}
   var wait=routeFocus=new RouteFocus(destination,accepted);
   Assert(!wait.Take(destination,a.handle)&&steps.Count==0&&leg==0,"wrong front keeps current leg pending");
   route[1]="切到画板";
   reject(()=>wait.Take(destination,b.handle),"edited remaining task rejected");
   route[1]="切到日历";focusUntil=DateTime.UtcNow.AddSeconds(-1);
   reject(()=>wait.Take(destination,b.handle),"expired focus cannot advance");
   focusUntil=DateTime.UtcNow.AddSeconds(60);
   reject(()=>wait.Take(d,b.handle),"same-title replacement cannot resume");
   Assert(wait.Take(destination,b.handle),"manual focus consumes original switch once");
   reject(()=>wait.Take(destination,b.handle),"repeated continue cannot replay switch");
   var verified=focusWait=new FocusWait(Environment.TickCount);
   Func<bool> ready=()=>wait.ReadyToResume(verified,lookup,()=>b.handle);
   Assert(ready(),"stable manual focus after final identity read");
   reject(()=>CompleteRouteSwitch(destination,b.handle,()=>wait.ReadyToResume(verified,lookup,()=>c.handle)),
     "foreground stolen during arrival cannot advance");
   Assert(!wait.ReadyToResume(verified,h=>d,()=>b.handle),"same title substitution during arrival rejected");
   focusWait=new FocusWait(Environment.TickCount);
   Assert(!ready(),"replaced focus wait cannot advance");
   focusWait=verified;
   Assert(!wait.ReadyToResume(verified,lookup,()=>{focusUntil=DateTime.UtcNow.AddSeconds(-1);return b.handle;}),
     "timeout during final foreground read rejected");
   Assert(steps.Count==0&&target==a.handle&&leg==0,"failed final checks preserve original leg");
   reject(()=>trail.Destination(ReturnTo.Previous),"failed final checks leave history untouched");
   focusUntil=DateTime.UtcNow.AddSeconds(60);
   CompleteRouteSwitch(destination,b.handle,ready);leg++;
   Assert(target==b.handle&&steps.Count==1&&SameWindow(trail.Destination(ReturnTo.Previous),a),
     "stable manual arrival committed once after final validation");
   focusWait=null;
   routeFocus=null;waitingFocus=null;paused=false;
   reject(()=>ApprovedWindow(accepted),"old switch approval retired");
   OfferSwitch(c,c.name);var second=pending;
   CompleteRouteSwitch(ApprovedWindow(second),c.handle);leg++;
   Assert(SameWindow(trail.Destination(ReturnTo.Previous),b)&&SameWindow(trail.Destination(ReturnTo.Origin),a),
     "A to B to C resolves previous and original separately");
   live[1].name="另一文档";
   reject(()=>trail.Destination(ReturnTo.Previous),"changed document title refused");
   live[1]=CopyWindow(b);live[1].process++;
   reject(()=>trail.Destination(ReturnTo.Previous),"reused handle refused");
   live[1]=d;
   reject(()=>trail.Destination(ReturnTo.Previous),"matching title cannot replace closed previous window");
   live[1]=CopyWindow(b);shared.RemoveAt(1);
   reject(()=>trail.Destination(ReturnTo.Previous),"unshared history refused");
   shared.Insert(1,CopyWindow(b));pinned=false;
   reject(()=>trail.Destination(ReturnTo.Previous),"sharing mode change refused");
   pinned=true;
   if(!RouteWindow()||!SameWindow(ApprovedWindow(pending),b))throw new Exception("previous route");
   var saved=pending;var previous=ApprovedWindow(saved);
   CompleteRouteSwitch(previous,b.handle);leg++;
   Assert(SameWindow(trail.Destination(ReturnTo.Previous),c)&&RouteWindow()&&SameWindow(ApprovedWindow(pending),a),
     "production route returns C to B, then resolves A");
   CompleteRouteSwitch(ApprovedWindow(pending),a.handle);
   Assert(steps.Count==4&&target==a.handle&&trail.Current()&&!bar.IsVisible,
     "four verified switches, no repeated step, hidden throughout");
   requestGeneration++;
   reject(()=>trail.Destination(ReturnTo.Origin),"history never crosses a new request");
   Stop(false);
   Assert(windowTrail==null&&routeFocus==null&&pending==null,"stop clears history and pending focus");
   BeginRoute("切换到编辑器",true,true);
   ((System.Windows.Controls.CheckBox)bar.FindName("auto")).IsChecked=true;
   busy=true;OfferSwitch(b,b.name);
   Assert(Shown("controls")&&pending.validSwitchPrompt()&&Object.Equals(Btn("approve").Content,"确认切换"),
     "corrected window requires manual confirmation with auto navigation enabled");
   Stop(false);steps.Clear();
 }
 static void CheckManualSharing(Shared a,Shared b){
   pinned=true;shared.Clear();shared.Add(a);Select(a);
   using(var engine=Offline.PreviewOnlyEngine()){
     int seen=0;
     WireVoice(engine,(word,final)=>seen++);
     input.Text="草稿";indicated=new Reference();view=new View();
     int revision=engine.Revision,request=requestGeneration;
     engine.Started(revision);engine.Transcript("旧内容",true,revision);
     engine.Uncertain("旧草稿",revision);engine.DelayedReview(revision);
     Assert(ChangeSharing(b)&&engine.Revision==revision+1&&requestGeneration==request+1&&
       target==b.handle&&pid==b.process&&shared.Count==2&&indicated==null&&view==null,
       "idle manual change retires previous capture and target");
     LayoutPump(50);
     Assert(input.Text=="草稿"&&seen==0&&engine.Revision==revision+1&&!busy,"queued draft and review stayed behind");
     busy=true;var approval=pending=new Reply{action="fill"};
     revision=engine.Revision;request=requestGeneration;
     Assert(!ChangeSharing(b)&&pending==approval&&busy&&requestGeneration==request&&engine.Revision==revision,
       "reselecting the same window preserves a live confirmation");
     var renamed=CopyWindow(b);renamed.name="另一份文档";
     Assert(!PickShared(b,null)&&!PickShared(b,renamed)&&busy&&pending==approval&&engine.Revision==revision,
       "closed or renamed window cannot be selected from a stale menu");
     last="旧文档";view=new View();indicated=new Reference();
     Assert(PickShared(renamed,CopyWindow(renamed))&&!busy&&pending==null&&requestGeneration==request+1&&
       engine.Revision==revision+1&&indicated==null&&view==null&&last==""&&shared.Count==2&&
       shared.Exists(w=>SameWindow(w,renamed))&&!shared.Exists(w=>SameWindow(w,b)),
       "manual selection of new title retires old context and approval without duplicating the HWND");
     busy=true;pending=approval;revision=engine.Revision;
     engine.Transcript("停止",true,revision);
     var reused=new Shared{handle=b.handle,process=b.process+1,name=b.name};
     Assert(ChangeSharing(reused)&&pid==reused.process&&!busy&&pending==null&&engine.Revision==revision+1&&
       shared.Count==2&&!shared.Exists(w=>SameWindow(w,renamed)),
       "request started while menu open revoked even on reused window handle");
     busy=true;pending=approval;LayoutPump(50);
     Assert(busy&&pending==approval&&seen==0,"queued control cannot cancel a new target");
     revision=engine.Revision;request=requestGeneration;
     Select(a);Select(b);
     Assert(request==requestGeneration&&engine.Revision==revision&&busy&&pending==approval,
       "programmatic switches do not revoke a route");
     engine.CaptureSignal(false);engine.Transcript("关闭麦克风",true,revision);
     Assert(ChangeSharing(null)&&!pinned&&shared.Count==0&&target==IntPtr.Zero&&pid==0&&!busy&&pending==null&&
       requestGeneration==request+1&&engine.Revision==revision+1,"unpin cancels current confirmation once");
     LayoutPump(50);
     Assert(listener==engine&&!engine.Stopped&&seen==0&&!ChangeSharing(null)&&engine.Revision==revision+1,
       "stale mute ignored and selecting follow twice is a no-op");
     ChangeSharing(a);
     engine.Transcript("新内容",true,engine.Revision);LayoutPump(60);
     Assert(input.Text=="草稿新内容"&&seen==1,"fresh voice after pin accepted once");
     // Interrupt after a producer takes its generation but before it posts
     // the early pause. The packet must not pause the replacement request.
     engine.ReadWindow=old=>{
       ChangeSharing(b);busy=true;paused=false;pending=approval;return null;
     };
     using(var queue=new Offline.CaptureQueue(engine)){
       var loud=new byte[3200];
       for(int i=1;i<loud.Length;i+=2)loud[i]=10;
       queue.Accept(loud);
     }
     LayoutPump(50);
     Assert(target==b.handle&&busy&&!paused&&pending==approval&&!engine.SignalGeneration.HasValue,
       "old in-flight onset cannot pause the manually selected replacement");
     Stop(false);
     Mute();input.Clear();
   }
   shared.Clear();
 }
 static void CheckSpeechOrigin(Shared a,Shared b){
   pinned=false;
   var active=a;
   Func<SpeechWindow,SpeechWindow> read=old=>old!=null&&old.Matches(active.handle,active.process)?
     old:new SpeechWindow(active.handle,active.process);
   // Keep the first packet behind a barrier. Interrupt at onset, before
   // the decoder can enter any native recognition or device code.
   using(var engine=Offline.PreviewOnlyEngine())
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     engine.ReadWindow=read;
     SpeechWindow first=null;
     engine.Transcript=(s,f,r)=>{throw new Exception("unexpected transcript");};
     engine.Started=stamp=>{first=engine.OnsetWindow;engine.Interrupt();};
     using(var queue=new Offline.CaptureQueue(engine,()=>{
       entered.Set();if(!release.Wait(3000))throw new TimeoutException("queued onset");
     })){
       var loud=new byte[3200];
       for(int i=1;i<loud.Length;i+=2)loud[i]=10;
       queue.Accept(loud);
       try{
         if(!entered.Wait(1500))throw new TimeoutException("no onset packet");
         active=b;
       }finally{release.Set();}
     }
     Assert(first!=null&&first.Matches(a.handle,a.process)&&engine.OnsetWindow==null,
       "first voiced packet owns window even when decoder is late");
     var activity=new Offline.Activity();
     Assert(!activity.Update(1200,800,1,first)&&activity.Update(1200,800,1,engine.SampleWindow())&&
       activity.StartWindow==first&&activity.StartWindow!=engine.LatestWindow,"two onset packets straddling a window change");
   }
   foreach(string mode in new[]{"before","after","returned","process","partial","correction","uncertain","resume","drop"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       int seen=0;
       engine.ReadWindow=read;WireVoice(engine,(word,final)=>seen++);
       active=a;engine.SampleWindow();engine.Started(engine.Revision);
       input.Text="草稿";indicated=new Reference();busy=true;paused=false;pending=new Reply{action="fill"};
       if(mode=="drop"){pending.action="drop";transfer=new Transfer{preview=pending,dispatched=true};}
       if(mode=="resume"){input.Clear();waitingFill=seq;} // Never reach Next, even if the guard fails.
       if(mode!="after")active=mode=="process"?new Shared{handle=a.handle,process=a.process+1}:b;
       if(mode=="returned"){engine.SampleWindow();active=a;engine.SampleWindow();}
       if(mode=="partial"){
         engine.Transcript("打开",false,engine.Revision);LayoutPump(50);
         active=a;
       }
       if(mode=="uncertain")engine.Uncertain("旧内容",engine.Revision);
       else engine.Transcript(mode=="resume"?"继续":mode=="correction"?"打开设置不对改成打开帮助":"旧内容",true,engine.Revision);
       if(mode=="after")active=b;
       LayoutPump(55);
       Assert(seen==0&&!busy&&pending==null&&indicated==null&&status.Text.Contains("当前应用已改变")&&
         input.Text==(mode=="resume"?"":"草稿"),"changed foreground discards whole utterance "+mode);
       if(mode=="resume"||mode=="drop"){
         string warning=status.Text;
         var gate=new VoiceGate();
         gate.RejectWindow(true);Stop(false);
         Assert(NeedsResultCheck()&&status.Text==warning&&warning.Contains(mode=="drop"?"投放请求已发出":"填写可能已发出")&&
           !warning.Contains("重新说")&&!CheckingWrite&&transfer==null,"changed window and dispatched warning retained once "+mode);
       }
       input.Text="草稿";engine.SampleWindow();
       // Uncertain already interrupted the capture and advanced Revision.
       // The mock has no native Feed to consume that reset request.
       if(mode=="uncertain"){
         Assert(engine.Revision==1,"uncertain final already interrupted its own capture");
         engine.Started(engine.Revision);
       }else engine.SimulateBoundary();
       engine.Transcript("新内容",true,engine.Revision);LayoutPump(50);
       Assert(input.Text=="草稿新内容"&&seen==1,"fresh utterance in new foreground "+mode);
       Mute();
     }
   }
   using(var engine=Offline.PreviewOnlyEngine()){
     active=a;engine.ReadWindow=read;WireVoice(engine);input.Text="草稿";
     busy=true;paused=false;pending=new Reply{action="fill"};indicated=new Reference();
     engine.SampleWindow();engine.Started(engine.Revision);
     engine.Transcript("打开设置不对改成打开帮助",false,engine.Revision);LayoutPump(60);
     int cancelled=seq;
     Assert(!busy&&pending==null&&indicated!=null,"correction cancelled old work while retaining reference");
     active=b;engine.SampleWindow();
     engine.Transcript("打开设置不对改成打开帮助",true,engine.Revision);LayoutPump(60);
     Assert(!busy&&seq==cancelled&&input.Text=="草稿"&&indicated==null&&status.Text.Contains("当前应用已改变"),
       "window change during correction expires mark without a second cancellation");
     Mute();
   }
   foreach(var control in new[]{"停止","暂停","静音","关闭麦克风"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=read;WireVoice(engine);input.Text="草稿";
       active=a;engine.SampleWindow();engine.Started(engine.Revision);
       active=b;engine.SampleWindow();busy=true;paused=false;pending=new Reply{action="fill"};
       engine.Transcript(control,true,engine.Revision);LayoutPump(50);
       Assert(input.Text=="草稿"&&pending==null&&(control=="暂停"?busy&&paused:
         control=="停止"?!busy&&listener==engine:listener==null&&engine.Stopped),
         "foreground change allows urgent control "+control);
       Mute();Stop(false);
     }
   }
   pinned=true;input.Clear();
 }
 static void CheckTabPublication(){
   var area=new System.Windows.Rect(0,0,640,480);
   var first=new System.Windows.Rect(10,10,80,30);
   var second=new System.Windows.Rect(100,10,80,30);
   var highlighted=new System.Windows.Rect(98,6,84,34);
   var drift=new System.Windows.Rect(96,2,88,38);
   var third=new System.Windows.Rect(190,10,80,30);
   view=new View{area=area};
   task="点第二个然后点下一个";BeginRoute(task);
   var group=new MarkGroup{area=area,ids=new[]{new[]{1},new[]{2},new[]{3}},frames=new[]{first,second,third},
     kinds=new[]{"TabItem","TabItem","TabItem"},names=new[]{"甲","乙","丙"},chosen=1};
   var saved=indicated=new Reference{handle=target,process=pid,group=group,expires=DateTime.UtcNow.AddMinutes(5)};
   Assert(saved.Active(unchecked(saved.created+89999))&&!saved.Active(unchecked(saved.created+90000)),
     "monotonic mark cutoff even with future wall clock expiry");
   var approved=CaptureMark();
   var received=new[]{first,highlighted,third};
   var onset=new SpokenMarkSnapshot();
   Assert(!onset.Changed(),"fresh spoken group matches");
   group.ids[2][0]=7;
   Assert(onset.Changed(),"spoken group rejects same-index control replacement");
   group.ids[2][0]=3;
   group.names[0]="甲乙";
   Assert(onset.Changed(),"spoken group rejects renamed control");
   group.names[0]="甲";
   group.frames[1]=highlighted;
   Assert(onset.Changed(),"spoken group rejects moved control");
   group.frames[1]=second;
   Assert(!PublishReference("点第三个",approved,received,()=>true)&&group.chosen==1&&group.initialFrames==null,
     "readback cannot substitute another ordinal");
   group.frames[0]=second;
   var overlap=CaptureMark();
   Assert(!PublishReference(CurrentTask(),overlap,new[]{highlighted,highlighted,third},()=>true)&&
     group.chosen==1&&group.initialFrames==null,"coincident tab frames cannot establish a relative choice");
   group.frames[0]=first;
   int reads=0;
   Assert(!PublishReference(CurrentTask(),approved,received,()=>++reads==1)&&group.chosen==1&&group.frames[1]==second,
     "interruption during final guard leaves choice and frames untouched");
   group.ids[2][0]=4;
   Assert(!PublishReference(CurrentTask(),approved,received,()=>true)&&group.chosen==1&&group.initialFrames==null,
     "unselected replacement blocks tab readback");
   group.ids[2][0]=3;
   Assert(PublishReference(CurrentTask(),approved,received,()=>true)&&group.chosen==2&&group.frames[1]==highlighted&&
     !approved()&&MarkIndex(saved,"点下一个")==3,"selected tab expansion committed after old approval, next resolves third");
   received[1]=drift;
   Assert(group.frames[1]==highlighted&&!PublishReference(CurrentTask(),CaptureMark(),received,()=>true)&&
     group.frames[1]==highlighted&&group.chosen==2,"snapshot copied, cumulative expansion blocked");
   leg++;
   var next=CaptureMark();
   var thirdSelected=new System.Windows.Rect(188,6,84,34);
   Assert(PublishReference(CurrentTask(),next,new[]{first,second,thirdSelected},()=>true)&&group.chosen==3&&
     group.frames[1]==second&&MarkIndex(saved,"点上一个")==2,"next tab can restore prior frame and update relative choice");
   task="点第三个";BeginRoute(task);
   var posted=new SpokenMarkSnapshot();
   var repeat=CaptureMark();
   Assert(PublishReference(CurrentTask(),repeat,null,()=>true)&&posted.Changed()&&!repeat()&&
     !new SpokenMarkSnapshot().Changed(),"same-index publication retires old speech and approval only");
   task="点它";BeginRoute(task);
   var single=indicated=new Reference{handle=target,process=pid,kind="TabItem",runtime=new[]{2},
     frame=second,expires=DateTime.UtcNow.AddSeconds(90)};
   var original=CaptureMark();
   var singleStart=new SpokenMarkSnapshot();
   single.runtime[0]=3;
   Assert(singleStart.Changed(),"single spoken mark rejects changed runtime");
   single.runtime[0]=2;
   Assert(PublishReference(CurrentTask(),original,new[]{highlighted},()=>true)&&single.frame==highlighted&&!original()&&
     !PublishReference(CurrentTask(),CaptureMark(),new[]{drift},()=>true)&&single.frame==highlighted&&
     PublishReference(CurrentTask(),CaptureMark(),new[]{second},()=>true),"single tab repeat bounded to original frame");
   var restored=new SpokenMarkSnapshot();
   var beforeRestore=CaptureMark();
   Assert(PublishReference(CurrentTask(),beforeRestore,new[]{highlighted},()=>true)&&
     PublishReference(CurrentTask(),CaptureMark(),new[]{second},()=>true)&&restored.Changed()&&!beforeRestore()&&
     !new SpokenMarkSnapshot().Changed(),"restoring identical tab geometry does not revive old spoken approval");
   indicated=null;view=null;
 }
 public static void CheckReferenceRoutes(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;choose=Btn("choose");
   var a=new Shared{handle=new IntPtr(71),process=11,name="窗口甲"};
   var b=new Shared{handle=new IntPtr(72),process=11,name="窗口乙"};
   CheckManualSharing(a,b);
   CheckSpeechOrigin(a,b);
   Select(a);
   CheckTabPublication();
   foreach(var action in new[]{"expand","collapse","select","check","uncheck","focus"})
   foreach(var phase in new[]{"before","inside","pause","readback","throw","already"}){
     busy=true;paused=false;
     var call=navigating=new NavigationCall(label:action,landing:()=>phase!="before");
     var goal=new GoalPreview{action=action,runtime=new[]{44}};
     int sent=0;
     Func<GoalPreview> inspect=()=>{
       if(sent>0&&phase=="readback")Stop(false);
       return new GoalPreview{action=action,runtime=new[]{44},achieved=phase=="already"||sent>0};
     };
     bool success=false;
     try{
       success=DispatchGoal(call,goal,inspect,()=>{
         sent++;
         if(phase=="inside")Stop(false);
         if(phase=="pause")Pause();
         if(phase=="throw")throw new InvalidOperationException("provider");
       },()=>true,()=>{});
     }catch(OperationCanceledException){}
     catch(InvalidOperationException ex){if(ex.Message!="provider")throw;}
     if(busy)End("核对控件结果");
     bool goalSent=phase!="before"&&phase!="already";
     string warning=status.Text;
     if(sent!=(goalSent?1:0)||success!=(phase=="already")||NeedsResultCheck()!=goalSent||navigating!=null||paused)
       throw new Exception("control dispatch "+action+" "+phase+" "+warning);
     Stop(false);RejectVoiceInput("请重说");
     if(NeedsResultCheck()!=goalSent||goalSent&&status.Text!=warning)
       throw new Exception("control warning lost "+action+" "+phase);
     busy=true;End("下一步");
   }
   Console.WriteLine("PASS 36 control receipt cases including early veto, stop, pause, readback, provider failure and no-op");
   foreach(string phase in new[]{"waiting","focus","dispatched","timeout"})
   foreach(bool voice in new[]{true,false}){
     busy=true;paused=false;
     var probe=navigating=new NavigationCall();
     if(phase=="focus")probe.BeginFocus();
     if(phase=="dispatched"||phase=="timeout")probe.Dispatch();
     if(phase=="timeout")probe.Cancel();
     string warning="无法核对标签切换，请检查窗口";
     End(warning);
     bool sent=phase!="waiting";
     Assert(NeedsResultCheck()==sent&&navigating==null&&!busy,"readback receipt "+phase);
     if(voice)RejectVoiceInput("需要重说");else Stop(false);
     if(NeedsResultCheck()!=sent||status.Text!=(sent?warning:voice?"需要重说":"已停止"))
       throw new Exception("lost dispatch warning "+phase+" voice="+voice);
     busy=true;End("下一条结果");
     if(NeedsResultCheck())throw new Exception("warning leaked to following operation");
   }
   Console.WriteLine("PASS 8 navigation readback failures, stop and rejected speech preserve only dispatched results");
   var mark=indicated=new Reference{handle=a.handle,process=a.process,expires=DateTime.UtcNow.AddMinutes(1),
     group=new MarkGroup{ids=new[]{new[]{7},new[]{9},new[]{11}},chosen=2}};
   view=new View();
   Select(b);Select(a);
   bool stale=indicated!=null||view!=null;
   task="点第二个然后点下一个然后切换到编辑器然后打开帮助";
   BeginRoute(task);
   var tabs=new System.Collections.Generic.List<Item>{new Item{id=0,name="第二个",kind="TabItem"}};
   bool literal=Navigation("打开第二个",tabs)!=null;
   Console.WriteLine("route stale="+stale+" legs="+route.Length+" literalTab="+literal);
   Assert(!stale&&route.Length==4&&!literal,"target changes invalidate references and numbered clauses stay local");
   indicated=mark;Select(a);
   Assert(indicated==mark&&MarkIndex(mark,CurrentTask())==2,"same window kept the selected marker");
   var normalBinding=CaptureMark();
   Assert(normalBinding!=null&&normalBinding()&&CaptureVoiceMark()==null,"ordinary mark has an identity guard independent of correction approval");
   mark.group.ids[0][0]=42;
   Assert(!normalBinding(),"replacement of another numbered item invalidates the displayed order");
   mark.group.ids[0][0]=7;
   mark.group.chosen=1;
   Assert(!normalBinding(),"an intervening choice invalidates an absolute preview too");
   mark.group.chosen=2;
   var expiry=mark.expires;mark.expires=DateTime.UtcNow.AddSeconds(-1);
   Assert(!normalBinding(),"expiry while a provider is reading cancels an ordinary reference");
   mark.expires=expiry;
   Assert(normalBinding(),"unchanged ordinary preview remains usable");
   leg++;
   Assert(!normalBinding(),"prior step cannot invoke after advancing");
   Assert(MarkIndex(mark,CurrentTask())==3&&WindowLabel(route[2])=="编辑器"&&route[3]=="打开帮助",
     "next uses confirmed choice and preserves following window and navigation");
   Select(new Shared{handle=a.handle,process=12,name=a.name});
   Assert(indicated==null,"reused handle in another process cleared its marker");
   Select(a);indicated=mark;
   foreach(int previous in new[]{0,1,3,-1,4}){
     mark.group.chosen=previous;
     task=previous==3?"点下一个":previous==-1?"再点它":"点上一个";
     BeginRoute(task);
     var reading=BindReference(true);
     if(reading==null||!reading()||MarkRuntime(mark,MarkIndex(mark,task))!=null)
       throw new Exception("invalid relative choice resolved "+previous);
     bool rejected=false;
     try{CaptureMark();}catch(Exception e){rejected=e.Message=="标记编号已失效，请重新选择";}
     Assert(rejected,"boundary can be inspected without approval "+previous);
     mark.group.chosen=2;
     Assert(!reading(),"changed choice cannot revive pending boundary "+previous);
   }
   task="点下一个";BeginRoute(task);
   var inspecting=BindReference(true);
   mark.group.ids[0][0]++;
   Assert(!inspecting(),"other item changed during initial window inspection");
   mark.group.ids[0][0]--;
   indicated=new Reference{handle=a.handle,process=a.process,expires=mark.expires,group=mark.group};
   Assert(!inspecting(),"same numbered group on a replacement mark cannot inherit pending read");
   indicated=mark;
   Assert(!inspecting(),"restored group cannot revive earlier inspection");
   foreach(var mode in new[]{"clear","replace","lastProbe","republish"}){
     var approval=CaptureMark();
     int calls=0,old=mark.group.chosen;
     Func<bool> probe=()=>{
       if(++calls==2){
         if(mode=="republish")mark.PublishChoice();
         else{indicated=null;indicated=mark;}
       }
       return true;
     };
     if(mode=="clear"||mode=="replace"){
       indicated=mode=="clear"?null:new Reference();
       indicated=mark;
     }
     if(PublishReference(CurrentTask(),approval,null,probe)||approval()||mark.group.chosen!=old||!CaptureMark()())
       throw new Exception("reused reference approval "+mode);
   }
   Console.WriteLine("PASS 4 restored mark approvals and final readback probes, fresh approvals remain usable");
   BeginRoute("标出所有标签页然后切换到倒数第二个然后请帮我再点击刚才那个然后点下一个",true);
   Assert(route.Length==4&&MarkThenReference()&&WindowLabel(route[1])==""&&MarkIndex(mark,route[1])==2&&
     RefersToMark(route[2])&&MarkIndex(mark,route[2])==2&&MarkIndex(mark,route[3])==3,
     "reverse order, repeated pronoun and next resolve in the displayed group only");
   leg=1;
   var reverse=CaptureMark();
   Assert(reverse!=null&&reverse()&&WindowNumber("倒数第二个")==0,"reverse mark stays separate from window numbering");
   BeginRoute("标出所有标签页然后切换到倒数第二个然后请帮我再点击刚才那个然后点下一个",true);
   leg=1;
   Assert(!reverse(),"same words on a new route cannot inherit the previous preview");
   foreach(string s in new[]{"点倒数第四个","选择倒数第十项","倒数第0个","点倒数第01处"}){
     Assert(RefersToMark(s)&&MarkRuntime(mark,MarkIndex(mark,s))==null,"out-of-range reverse mark stays local "+s);
   }
   Assert(MarkIndex(mark,"选从后往前数第三项")==1&&MarkIndex(mark,"点倒数第一处")==3&&
     MarkRuntime(new Reference{runtime=new[]{7}},MarkIndex(null,"点倒数第一处"))==null,"reverse boundaries and no implicit single target");
   foreach(string s in new[]{"不要点倒数第二个","输入点倒数第二个","“点倒数第二个”","点倒数两个","再来一次","点击刚才那个然后发送","帮我点刚才那个吗"}){
     Assert(!RefersToMark(s),"no implicit marked action "+s);
   }
   BeginRoute("标出所有标签页然后点第二个然后点上一个");
   Assert(route.Length==3&&MarkThenReference()&&Ordinal(route[1])==2&&Neighbour(route[2])==-1,
     "numbered marking followed by explicit choices");
   BeginRoute("标出深色模式然后关掉它然后打开设置");
   Assert(route.Length==3&&MarkThenReference()&&SwitchGoal(route[1])==false,"switch intent scoped to its own step");
   BeginRoute("标出设置然后输入点第二个");
   Assert(!MarkThenReference()&&route.Length==2&&route[1]=="输入点第二个","dictation did not authorize a follow-up click");
   BeginRoute("标出设置然后“点第二个”",true);
   Assert(!MarkThenReference()&&!RefersToMark(route[1])&&SpokenReference("“点她”")=="“点她”",
     "quoted number and pronoun did not authorize a follow-up");
   BeginRoute("点第二个然后再点他然后点下一个",true);
   Assert(route.Length==3&&route[1]=="点它"&&!confirmSpokenReference,"spoken pronoun resolved within a reference chain");
   BeginRoute("再点他然后点下一个",false);
   Assert(route.Length==0,"typed homophone was not rewritten");
   foreach(string word in new[]{"带点他","在点他"}){
     BeginRoute(word+"然后点上一个",true);
     Assert(route.Length==2&&route[0]=="再点它"&&confirmSpokenReference,"spoken repeat hint retained confirmation "+word);
   }
   BeginRoute("点第二个然后输入 A B 然后再点她",true);
   Assert(route.Length==2&&route[1]=="输入 A B 然后再点她","verbatim dictation after marked action");
   var correction=new VoiceGate();
   string heard="点第一个不对改成点第二个然后点上一个",changed="点第一个不对改成点第二个然后点下一个";
   Assert(correction.Correct(ref heard,false)&&correction.Correct(ref changed,true)&&status.Text.Contains("重新说"),
     "rescored relative direction after a correction was rejected");
   BeginRoute("点第二个然后帮我看看这里的 API Key 选项");
   Assert(route.Length==2&&route[1].Contains("API Key"),"free text after a reference preserved spaces");
   BeginRoute("切换到画板然后把选中的文字填到笔记");
   Assert(route.Length==2&&SelectionRequest(route[1]),"local transfer tail retained");
   CheckWindowRevision();
   target=IntPtr.Zero;pid=0;indicated=mark;
   input.Text="点第二个然后点下一个";Submit(null,true,true);
   Assert(!busy&&indicated==null&&pending==null&&status.Text.Contains("没有可用标记")&&steps.Count==0,
     "stale first reference rejected by Submit before any observation or model request");
   task="点第二个然后点下一个";BeginRoute(task);busy=true;paused=false;
   FinishReference("已选择第二项");
   Assert(leg==1&&CurrentTask()=="点下一个"&&busy,"successful reference advanced one step");
   Stop(false);int stoppedAt=seq;
   LayoutPump(350);
   Assert(!busy&&seq==stoppedAt&&pending==null&&status.Text=="已停止","stop between steps prevented continuation");
   Assert(!bar.IsVisible,"route checks stayed hidden");
 }
 static void CheckCorrectionGate(){
   var gate=new VoiceGate();
   const string numbered="点第二个，不对，换成";
   int variants=0;
   foreach(string prefix in new[]{"点第","点倒数第","选从后往前数第"})
   for(int digit=1;digit<=9;digit++){
     var spoken=prefix+"一二三四五六七八九"[digit-1]+"个";
     var numeric=prefix+digit+"个";
     foreach(bool reverse in new[]{false,true}){
       var partial=numbered+(reverse?numeric:spoken);
       var expected=reverse?spoken:numeric;
       var result=numbered+expected;
       if(!gate.Correct(ref partial,false)||gate.Correct(ref result,true)||result!=expected)
         throw new Exception("ordinal spelling changed "+partial+" -> "+result);
       variants++;
     }
   }
   Assert(variants==54,"54 ordinal spelling changes preserve action and counting direction");
   foreach(string changed in new[]{"点第4个","点倒数第3个","选第3个","点第3项","点第03个"}){
     var partial=numbered+"点第三个";
     var result=numbered+changed;
     Assert(gate.Correct(ref partial,false)&&gate.Correct(ref result,true),"changed ordinal blocked "+changed);
   }
   foreach(string unsafeTail in new[]{"发送邮件","点击提交","删除文件","输入密码","点第三个然后付款"}){
     Assert(RevisionTail(numbered+unsafeTail)=="","refuse unrelated marked repair "+unsafeTail);
   }
   Assert(RevisionTail(numbered+"停止")=="停止"&&RevisionTail("输入"+numbered+"发送邮件")==null,
     "numbered repair preserves stop and literal text");
   foreach(string join in new[]{"然后","接着","之后","并且","再帮我","，",",","。"}){
     var choice=numbered+"点第三个";
     foreach(string tail in new[]{"发送","发送然后向下滚动","提交接着点第二个","删除文件，打开帮助"}){
       var partial=choice+join+tail;
       var final=choice;
       if(!gate.Correct(ref partial,false)||!gate.Correct(ref final,true)||!status.Text.Contains("重新说"))
         throw new Exception("lost marked continuation "+partial);
     }
     var growing=choice+join+"向下";
     var completed=choice+"然后向下滚动";
     Assert(gate.Correct(ref growing,false)&&!gate.Correct(ref completed,true)&&completed=="点第三个然后向下滚动",
       "numbered continuation can grow "+join);
   }
   Assert(true,"32 dropped marked continuations blocked across eight separators");
   string heard="打开设置不对改成打开帮助",lost="打开设置";
   int labelled=0;
   foreach(string verb in new[]{"展开","折叠","收起","聚焦","聚焦到","选中"})
   foreach(string marker in new[]{"不对","说错了","不对改成","说错了换成","，不对，改为","再改成"}){
     string head=verb+"项目列表"+marker;
     string partial=head+verb+"收件",result=partial+"人";
     if(!gate.Correct(ref partial,false)||gate.Correct(ref result,true)||result!=verb+"收件人")
       throw new Exception("lost growing control "+head+" -> "+result);
     foreach(string tail in new[]{verb+"发件人",verb+"收件",verb+"收件人然后点击提交"}){
       partial=head+verb+"收件人";result=head+tail;
       if(!gate.Correct(ref partial,false)||!gate.Correct(ref result,true)||!status.Text.Contains("重新说"))
         throw new Exception("changed control escaped "+partial+" -> "+result);
     }
     labelled++;
   }
   Assert(labelled==36,"36 named repairs, growing names and 108 changed, shortened or unsafe results");
   foreach(var sample in new[]{
      new[]{"展开目录不对聚焦收件人再换成选中草稿箱","选中草稿箱"},
      new[]{"展开目录不对聚焦收件人不对展开收藏夹","展开收藏夹"},
      new[]{"向左滚动不对往右滚","往右滚"},
      new[]{"滚到顶部说错了滚到底部","滚到底部"},
      new[]{"选中列表不对改为聚焦标题然后向左滚动","聚焦标题然后向左滚动"}}){
     if(RevisionTail(sample[0])!=sample[1])throw new Exception("missing revised route "+sample[0]+" -> "+RevisionTail(sample[0]));
   }
   foreach(string bad in new[]{"聚焦密码","聚焦验证码","选中付款","展开删除记录","勾选授权","在标题按回车","点击提交","聚焦收件人然后","选中草稿再改成发送邮件"}){
     if(!String.IsNullOrEmpty(RevisionTail("展开目录不对改成"+bad)))throw new Exception("unsafe named repair "+bad);
   }
   foreach(string literal in new[]{"输入聚焦收件人不对聚焦发件人","查找展开目录不对改成选中草稿","填写「聚焦标题不对改成选中列表」"}){
     if(RevisionTail(literal)!=null)throw new Exception("lost literal "+literal);
   }
   Assert(SpokenControl("展开目录不对改成聚焦标题然后停止")=="stop","named control repairs preserve stop and literal boundaries");
   bool blocked=false;
   try{
     blocked=gate.Correct(ref heard,false)&&gate.Correct(ref lost,true);
   }catch(NullReferenceException e){
     throw new Exception("lost correction crashed on a final without replacement",e);
   }
   Assert(blocked&&status.Text.Contains("重新说")&&!busy,"missing final correction stopped without replaying the original");
   string confirmed=NormalizeVoiceCommand("打开设置部队改成打开帮助");
   Assert(gate.Correct(ref heard,false)&&!gate.Correct(ref confirmed,true)&&confirmed=="打开帮助",
     "corroborated final keeps only replacement, not the abandoned step");
   foreach(string tail in new[]{"打开帮助","打开帮助然后向上滚动","打开帮助然后删除文件"}){
     string chain="打开设置不对改成打开帮助然后向下滚动";
     string final="打开设置不对改成"+tail;
     Assert(gate.Correct(ref chain,false)&&gate.Correct(ref final,true),"changed or lost second corrected clause blocked: "+tail);
   }
   string add="打开设置不对改成打开帮助然后向下滚动";
   Assert(gate.Correct(ref heard,false)&&!gate.Correct(ref add,true)&&add=="打开帮助然后向下滚动",
     "matching correction can extend a command after rejection");
   const string first="打开设置不对改成打开帮助",other="打开设置不对改成打开首页";
   const string pair=first+"然后向下滚动",twice=first+"再改成打开首页";
   int checks=0;
   foreach(var join in new[]{"然后","接着","之后","并且","再帮我"}){
     const string app="启动画图不对改成Visual Studio Code";
     const string control="展开目录不对改成聚焦标题";
     foreach(var samples in new[]{
       new[]{app+join+"提",app},
       new[]{app+join+"提",app+"然后总结一下当前内容"},
       new[]{app+join+"提","启动画图不对改成计算器然后提取版本"},
       new[]{control+join+"向左",control},
       new[]{control+join+"向左",control+"然后向右滚动"},
       new[]{first+join+"向下",first+"然后向上滚动"},
       new[]{first+join+"向下",first+"然后删除文件"}}){
       var partial=samples[0];var final=samples[1];
       if(!gate.Correct(ref partial,false)||!gate.Correct(ref final,true)||!status.Text.Contains("重新说"))
         throw new Exception("lost continuation "+samples[0]+" -> "+samples[1]);
       checks++;
     }
     foreach(var samples in new[]{
       new[]{app+join+"提",app+"然后提取 Visual Studio Code 版本","启动应用Visual Studio Code然后提取 Visual Studio Code 版本"},
       new[]{control+join+"向左",control+"然后向左滚动","聚焦标题然后向左滚动"},
       new[]{first+join+"向下",pair,"打开帮助然后向下滚动"}}){
       var partial=samples[0];var final=samples[1];
       if(!gate.Correct(ref partial,false)||gate.Correct(ref final,true)||final!=samples[2])
         throw new Exception("continuation rejected "+samples[0]+" -> "+samples[1]+" result="+final);
       checks++;
     }
   }
   Assert(checks==50,"35 lost or changed continuations blocked, 15 growing questions and actions preserved");
   foreach(var lead in new[]{"再改","再换"}){
     string partial=first+lead,rollback=first,completed=partial+"成打开首页";
     Assert(gate.Correct(ref partial,false)&&gate.Correct(ref rollback,true)&&
       gate.Correct(ref partial,false)&&!gate.Correct(ref completed,true)&&completed=="打开首页",
       "unfinished next correction cannot restore previous goal "+lead);
   }
   foreach(var conflict in new[]{
     new[]{first,other,other},new[]{first,other,first},new[]{pair,first,first},
     new[]{pair,first+"然后向上滚动",first+"然后向上滚动"},
     new[]{first+"然后",first},new[]{first+"然后向",first},
     new[]{twice,first,first},new[]{first+"再改成",first},
     new[]{"展开目录不对聚焦收件然后","展开目录不对聚焦收件人然后向左滚动"},
     new[]{"展开目录不对聚焦标题然后向左滚动","展开目录不对聚焦标题然后向右滚动"},
     new[]{"滚动到顶部不对滚到底部","滚动到顶部不对回到顶部"},
     new[]{"点第一个不对改成点第二个","点第一个不对改成点第三个","点第一个不对改成点第三个"},
     new[]{"启动画图不对改成计算器","启动画图不对改成记事本","启动画图不对改成记事本"}}){
     for(int i=0;i<conflict.Length;i++){
       string word=conflict[i];
       if(!gate.Correct(ref word,i==conflict.Length-1))throw new Exception("rescored repair escaped "+word);
     }
     Assert(!busy&&pending==null&&status.Text.Contains("重新说"),"repair blocked "+String.Join(" / ",conflict));
   }
   foreach(var ok in new[]{new[]{first,twice,"打开首页"},new[]{first+"然后向",pair,"打开帮助然后向下滚动"},
     new[]{"展开目录不对聚焦收件人","展开目录不对聚焦收件人再改成聚焦发件人","聚焦发件人"},
     new[]{"滚到顶部不对往右滚","滚到顶部不对向右滚动","向右滚动"},
     new[]{pair,first+"接着向下滚动","打开帮助接着向下滚动"},
     new[]{"点第一个不对改成点第二个","点第一个不对改成点第二个再换成点第三个","点第三个"},
     new[]{"启动画图不对改成小画","启动画图不对改成小画板","启动应用小画板"}}){
     string partial=ok[0],result=ok[1];
     Assert(gate.Correct(ref partial,false)&&!gate.Correct(ref result,true)&&result==ok[2],
       "repair preserves deliberate change "+ok[2]);
   }
   Assert(RevisionTail("输入打开设置不对改成打开帮助再改成打开首页")==null&&
     RevisionTail(first+"再改成点击提交")==""&&RevisionTail(first+"再改成")==""&&
     RevisionTail("打开设置再换成打开帮助")=="打开帮助","bounded repeated navigation repair");
   foreach(string literal in new[]{"输入不对改成关闭麦克风","请帮我填入第二个不对改为第三个","打开设置然后填写不对换成打开帮助","输入『不对改成打开帮助』","写入‘不对改成删除文件’"}){
     string text=literal;
     Assert(!gate.Correct(ref text,true)&&literal==text,"preserve dictated text "+literal);
   }
 }
 static void CheckVoiceLifetime(){
   foreach(int exitAt in new[]{20,1001,1500,1501,2600}){
     int elapsed=0,kills=0;
     bool forced=false,timedOut=false;
     try{
       forced=Offline.FinishDecoder(ms=>{
         elapsed=Math.Min(exitAt,elapsed+ms);return elapsed==exitAt;
       },()=>kills++);
     }catch(TimeoutException){timedOut=true;}
     Assert(timedOut==(exitAt>2500)&&kills==(exitAt>1500?1:0)&&forced==(kills==1&&!timedOut)&&
       elapsed==Math.Min(exitAt,2500),"bounded decoder exit at "+exitAt+" ms, kills="+kills);
   }
   // Substitute only in-memory barriers for the native load and release.
   // No calls to Offline.Run, Load or any audio API.
   int starts=0,releases=0;
   using(var running=new ManualResetEventSlim())
   using(var finish=new ManualResetEventSlim())
   using(var disposing=new ManualResetEventSlim())
   using(var freed=new ManualResetEventSlim()){
     var old=new Offline();
     var previous=Task.Run(()=>RunVoiceSession(old,()=>{
       Interlocked.Increment(ref starts);running.Set();
       if(!finish.Wait(5000))throw new TimeoutException("old load barrier");
     },()=>{
       disposing.Set();
       if(!freed.Wait(5000))throw new TimeoutException("old release barrier");
       old.Dispose();Interlocked.Increment(ref releases);
     }));
     try{
       if(!running.Wait(3000))throw new TimeoutException("first startup");
       old.Stop();
       var cancelled=new Offline();
       var held=RunVoiceSession(cancelled,()=>Interlocked.Increment(ref starts),cancelled.Dispose);
       cancelled.Stop();
       Assert(held.Wait(1200)&&starts==1&&voiceSlot.CurrentCount==0,"cancelled reopen did not start a second model");
       finish.Set();
       if(!disposing.Wait(3000))throw new TimeoutException("release start");
       var timed=new Offline();
       try{
         RunVoiceSession(timed,()=>Interlocked.Increment(ref starts),timed.Dispose,100).GetAwaiter().GetResult();
         throw new Exception("started during release");
       }catch(TimeoutException){}
       Assert(timed.Stopped&&starts==1&&releases==0&&voiceSlot.CurrentCount==0,"timeout cannot start or free a previous session");
       var next=new Offline();
       var ready=RunVoiceSession(next,()=>{
         if(releases!=1)throw new Exception("model overlap");
         Interlocked.Increment(ref starts);
       },()=>{next.Dispose();Interlocked.Increment(ref releases);});
       Assert(!ready.IsCompleted&&starts==1,"reopen waits for native disposal");
       freed.Set();
       Assert(ready.Wait(3000)&&previous.Wait(3000)&&starts==2&&releases==2&&voiceSlot.CurrentCount==1,
         "release precedes exactly one successful reopen");
     }finally{finish.Set();freed.Set();previous.GetAwaiter().GetResult();}
   }
   foreach(bool failRelease in new[]{false,true}){
     var failure=new Offline();
     try{
       RunVoiceSession(failure,()=>{if(!failRelease)throw new IOException("load");},
         ()=>{failure.Dispose();if(failRelease)throw new IOException("release");}).GetAwaiter().GetResult();
       throw new Exception("lost failure");
     }catch(IOException e){
       Assert(e.Message==(failRelease?"release":"load")&&failure.Stopped&&voiceSlot.CurrentCount==1,
         "failed "+e.Message+" released the voice slot");
     }
   }
 }
 static void CheckSpeechDraftOwnership(){
   System.Windows.Controls.TextChangedEventHandler changed=(s,e)=>RecordInputChange();
   input.TextChanged+=changed;
   try{
     foreach(bool uncertain in new[]{false,true})
     foreach(int remaining in new[]{0,1,2}){
       using(var engine=Offline.PreviewOnlyEngine()){
         string prior=new string('字',input.MaxLength-remaining);
         input.Text=prior;status.Text="";
         engine.ReadWindow=w=>null;WireVoice(engine);
         if(uncertain)engine.Uncertain("补充",engine.Revision);
         else engine.Transcript("补充",true,engine.Revision);
         LayoutPump(60);
         if(input.Text!=prior+(remaining==2?"补充":"")||
            status.Text.Contains("放不下")!=(remaining<2)||busy||pending!=null)
           throw new Exception("partial or oversized append "+uncertain+" "+remaining+" "+status.Text);
         Mute();
       }
     }
     Console.WriteLine("PASS 6 whole-phrase limits for normal and uncertain dictation");
     foreach(string mode in new[]{"clear","replace","undo","empty","partial","correction","uncertain","delayed","held","stop","pause"}){
       using(var engine=Offline.PreviewOnlyEngine()){
         input.Text=mode=="empty"?"":"原草稿";
         engine.ReadWindow=w=>null;
         int calls=0;
         WireVoice(engine,(text,final)=>{
           calls++;
           // If a stale transcript escapes, keep the test inside the draft.
           if(input.Text.Length==0)input.Text="意外回调";
         });
         int stamp=engine.Revision;
         engine.BindTestPacket(requestGeneration);
         bool control=mode=="stop"||mode=="pause";
         if(control){busy=true;paused=false;pending=new Reply{action="fill"};}
         if(mode=="partial")engine.Transcript("原文",false,stamp);
         if(mode=="uncertain")engine.SimulateQueuedUncertain("旧内容");
         else if(mode=="delayed")engine.DelayedReview(stamp);
         else if(mode=="held"){
           speechActing=true;queuedSource=new SpeechSource(engine);queuedFinal="旧内容";
         }else if(mode!="partial")engine.Transcript(mode=="stop"?"停止":mode=="pause"?"暂停":
           mode=="correction"?"打开设置不对改成打开帮助":"旧内容",true,stamp);
         input.Text="手动修改";
         if(mode=="clear")input.Clear();
         if(mode=="undo")input.Text="原草稿";
         string kept=input.Text;
         if(mode=="held")CompleteSpeechAction();
         if(mode=="partial"){engine.BindTestPacket(requestGeneration);engine.Transcript("旧内容",true,stamp);}
         LayoutPump(65);
         if(input.Text!=kept||calls!=(control?1:0)||busy!=(mode=="pause")||paused!=(mode=="pause")||
            pending!=null||speechActing||queuedFinal!=null||bar.IsVisible)
           throw new Exception("speech edited draft "+mode+" calls="+calls+" busy="+busy+" draft="+input.Text);
         if(control)Stop(false);
         if(input.Text.Length==0)input.Text="新草稿";
         kept=input.Text;
         engine.SimulateBoundary();
         engine.Transcript("新内容",true,engine.Revision);
         LayoutPump(65);
         if(input.Text!=kept+"新内容"||busy)throw new Exception("fresh dictation after edit "+mode+" "+input.Text);
         Mute();
         Console.WriteLine("PASS edit during speech "+mode+" fresh append once");
       }
     }
   }finally{input.TextChanged-=changed;input.Clear();}
 }
 static void CheckDraftOnly(){
   var option=(System.Windows.Controls.CheckBox)bar.FindName("voiceDraft");
   Assert(option!=null&&option.IsChecked==false,"draft-only default off");
   System.Windows.Controls.TextChangedEventHandler changed=(s,e)=>RecordInputChange();
   input.TextChanged+=changed;
   try{
     foreach(bool scored in new[]{false,true})
     foreach(string mode in new[]{"chain","repair","number","send","resume","search","changed","stop","pause","mute","late","uncertain","full","pending","duplicate","replaced"}){
       option.IsChecked=true;
       input.Text=mode=="full"?new string('字',1999):mode=="chain"?"":"原草稿";
       string expected=input.Text;
       int now=2000;
       using(var engine=scored?Offline.PreviewOnlyEngine():new Offline()){
         engine.ReadWindow=w=>null;
         WireVoice(engine,ticks:()=>now);
         option.IsChecked=false; // a running listener retains the original policy
         int stamp=engine.Revision,request=requestGeneration;
         string word=mode=="chain"?"切换到编辑器然后向下滚动":mode=="repair"?"打开设置不对改成打开帮助":
           mode=="number"?"点第二个":mode=="send"?"点击发送":mode=="search"?"用百度搜索上海天气":
           mode=="resume"||mode=="pending"?"继续":mode=="mute"?"关闭麦克风":"打开帮助";
         if(mode=="pending"){busy=paused=true;pending=new Reply{action="fill"};}
         if(mode!="mute")engine.Transcript(mode=="stop"?"停止":mode=="pause"?"暂停":word,false,stamp);
         LayoutPump(32);
         if(input.Text!=expected||speechActing||spoken.Count!=0||speechScan!=null)
           throw new Exception("draft partial escaped "+mode);
         if(mode=="uncertain")engine.Uncertain(word,stamp);
         else engine.Transcript(word,true,stamp);
         if(mode=="duplicate")engine.Transcript(word,true,stamp);
         if(mode=="late")now+=801;
         if(mode=="changed"){input.Text="手动";input.Text=expected;}
         if(mode=="replaced")engine.Interrupt();
         if(new[]{"chain","repair","number","send","resume","search","duplicate"}.Contains(mode))expected+=word;
         LayoutPump(80);
         if(input.Text!=expected||request!=requestGeneration||speechActing||speechScan!=null||
            (mode=="pending"?(!paused||!busy||pending==null):busy||pending!=null)||
            (listener==null)!=(mode=="mute")||bar.IsVisible)
           throw new Exception("draft-only "+mode+" scored="+scored+" length="+input.Text.Length+" "+status.Text);
         Console.WriteLine("PASS draft-only "+mode+" scored="+scored);
         if(busy)Stop(false);
         Mute();
       }
     }
   }finally{option.IsChecked=false;input.TextChanged-=changed;input.Clear();}
 }
 static void CheckQueuedCorrections(){
   const string first="打开设置不对改成打开帮助",other="打开设置不对改成打开首页";
   foreach(bool scored in new[]{false,true})
   foreach(string mode in new[]{"same","conflict","stop","partialStop","uncertain","newCapture"}){
     using(var engine=scored?Offline.PreviewOnlyEngine():new Offline()){
       input.Text="原草稿";status.Text="";busy=paused=false;pending=null;
       var seen=new System.Collections.Generic.List<string>();
       engine.ReadWindow=w=>null;
       WireVoice(engine,(word,final)=>seen.Add(word),ticks:()=>50);
       int posts=0,epoch=engine.InputEpoch,stamp=engine.Revision;
       var hooks=bar.Dispatcher.Hooks;
       System.Windows.Threading.DispatcherHookEventHandler count=(s,e)=>{
         if(e.Operation.Priority==System.Windows.Threading.DispatcherPriority.Send)Interlocked.Increment(ref posts);
       };
       hooks.OperationPosted+=count;
       try{
         Task.Run(()=>{
           if(mode=="uncertain")engine.Uncertain("临时听写",stamp);
           else{
             for(int i=0;i<64;i++)engine.Transcript(first,false,stamp);
             if(!SpeechNotice.Waiting()||CanCommit(seq)||engine.InputEpoch-epoch!=64)
               throw new Exception("repair did not hold approval or double-counted input");
             if(mode=="conflict")engine.Transcript(other,false,stamp);
             engine.Transcript(first,true,stamp);
           }
           if(mode=="partialStop"||mode=="stop"||mode=="uncertain"||mode=="newCapture"){
             engine.Transcript("停止",mode!="partialStop",stamp);
             if(mode=="partialStop")engine.Transcript("继续",true,stamp);
             if(mode=="newCapture"){
               engine.Interrupt();
               engine.Transcript("新内容",true,engine.Revision);
             }
           }
         }).GetAwaiter().GetResult();
       }finally{hooks.OperationPosted-=count;}
       LayoutPump(90);
       string expected=mode=="same"?"原草稿打开帮助":mode=="newCapture"?"原草稿新内容":"原草稿";
       bool stopped=mode=="stop"||mode=="partialStop"||mode=="uncertain";
       int wanted=mode=="same"||mode=="uncertain"?2:3;
       if(input.Text!=expected||posts!=wanted||engine.OnsetQueued||SpeechNotice.Waiting()||busy||bar.IsVisible||
          stopped&&(status.Text!="已停止"||seen.Contains(first))||mode=="conflict"&&!seen.Contains(other))
         throw new Exception("queued correction "+mode+" posts="+posts+" seen="+String.Join("/",seen)+" draft="+input.Text+" status="+status.Text);
       Console.WriteLine("PASS queued correction scored="+scored+" mode="+mode+" urgentPosts="+posts+" delivered="+seen.Count);
       Mute();
     }
   }
   input.Clear();
 }
 static void CheckInterruptedResult(){
   foreach(bool draftText in new[]{false,true})
   foreach(string mode in new[]{"stop","pause","repeat","failure","muteFirst","unsent"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       string keep=draftText?"保留草稿":"";
       input.Text=keep;busy=true;paused=false;pending=new Reply{action="drop"};
       transfer=new Transfer{preview=pending,dispatched=mode!="unsent"};
       engine.ReadWindow=w=>null;WireVoice(engine,ticks:()=>50);
       Task.Run(()=>{
         int stamp=engine.Revision;
         if(mode=="muteFirst")engine.Transcript("静音",true,stamp);
         engine.Transcript(mode=="pause"?"暂停":"停止",true,stamp);
         if(mode=="repeat")engine.Transcript("停止",true,stamp);
         if(mode=="failure")engine.Failed(new IOException("模拟错误"));
         else if(mode!="muteFirst")engine.Transcript("关闭麦克风",true,stamp);
       }).GetAwaiter().GetResult();
       LayoutPump(65);
       bool sent=mode!="unsent";
       if(busy||paused||pending!=null||transfer!=null||listener!=null||input.Text!=keep||
          NeedsResultCheck()!=sent||status.Text.Contains("投放请求已发出")!=sent||
          status.Text.Contains("模拟错误")!=(mode=="failure")||engine.OnsetQueued||bar.IsVisible)
         throw new Exception("lost interrupted result "+mode+" "+draftText+" "+status.Text);
       busy=true;End("下一条结果");
       if(NeedsResultCheck()||status.Text!="下一条结果")throw new Exception("old warning reused");
     }
   }
   input.Clear();
   Console.WriteLine("PASS 12 simulated drops, preserve dispatched warning through stop, pause, mute and failure, retire on next result");
 }
 static void CheckMuteThenStop(){
   var option=(System.Windows.Controls.CheckBox)bar.FindName("voiceDraft");
   var previous=option.IsChecked;
   try{
     foreach(bool draftOnly in new[]{false,true})
     foreach(bool scored in new[]{false,true})
     foreach(string first in new[]{"静音","关闭麦克风","暂停"})
     foreach(string mode in new[]{"partial","final","reset","request"}){
       option.IsChecked=draftOnly;
       using(var engine=scored?Offline.PreviewOnlyEngine():new Offline()){
         input.Text="保留草稿";status.Text="待核对";busy=true;paused=false;
         pending=new Reply{action="fill"};indicated=new Reference();
         engine.ReadWindow=w=>null;WireVoice(engine,ticks:()=>50);
         int token=seq,stamp=engine.Revision;
         Task.Run(()=>{
           engine.Transcript(first,true,stamp);
           engine.Transcript("停止",mode!="partial",stamp);
           if(!SpeechNotice.Waiting()||CanCommit(token))throw new Exception("no queued stop protection");
           if(mode=="reset")engine.Interrupt();
         }).GetAwaiter().GetResult();
         if(mode=="request")requestGeneration++;
         LayoutPump(35);
         bool stale=mode=="reset"||mode=="request";
         bool closed=!stale&&first!="暂停";
         if(busy!=stale||paused||(pending!=null)!=stale||(indicated!=null)!=stale||
            (listener==null)!=closed||seq!=unchecked(token+(stale?0:1))||
            input.Text!="保留草稿"||status.Text!=(stale?"待核对":"已停止")||
            engine.OnsetQueued||SpeechNotice.Waiting()||bar.IsVisible)
           throw new Exception("queued control then stop "+draftOnly+" "+scored+" "+first+" "+mode+" "+status.Text);
         if(stale)Stop(false);
         Mute();
       }
     }
   }finally{option.IsChecked=previous;input.Clear();}
   Console.WriteLine("PASS 48 mute/pause then stop cases, partial and final, capture reset and request replacement");
 }
 static void CheckQueuedHolds(){
   CheckInterruptedResult();
   CheckMuteThenStop();
   const string edit="打开设置不对改成打开帮助";
   foreach(bool scored in new[]{false,true})
   foreach(string control in new[]{"暂停","等一下","静音","关闭麦克风"})
   foreach(string mode in new[]{"repair","uncertain","reset","stop","partial"}){
     using(var engine=scored?Offline.PreviewOnlyEngine():new Offline()){
       bool mute=control=="静音"||control=="关闭麦克风";
       input.Text="原草稿";status.Text="";busy=paused=false;pending=null;indicated=null;
       var seen=new System.Collections.Generic.List<string>();
       engine.ReadWindow=w=>null;
       WireVoice(engine,(word,final)=>seen.Add(word),ticks:()=>50);
       Task.Run(()=>{
         int stamp=engine.Revision;
         if(mode=="uncertain")engine.Uncertain("临时听写",stamp);
         else if(mode=="stop")engine.Transcript("停止",true,stamp);
         else{
           engine.Transcript(edit,false,stamp);
           engine.Transcript(edit,true,stamp);
         }
         engine.Transcript(control,mode!="partial",stamp);
         if(mode=="reset"){
           engine.Interrupt();
           engine.Transcript("新内容",true,engine.Revision);
         }
       }).GetAwaiter().GetResult();
       LayoutPump(55);
       bool provisionalMute=mode=="partial"&&mute;
       string expected=mode=="reset"?"原草稿新内容":provisionalMute?"原草稿打开帮助":"原草稿";
       if(input.Text!=expected||engine.OnsetQueued||SpeechNotice.Waiting()||busy||pending!=null||bar.IsVisible||
          mode=="stop"&&!seen.Contains("停止")||mode!="reset"&&mode!="stop"&&!seen.Contains(control)||
          !provisionalMute&&seen.Contains(edit)||mode!="stop"&&(listener==null)!=(mute&&mode!="partial"&&mode!="reset"))
         throw new Exception("queued hold "+mode+" "+control+" seen="+String.Join("/",seen)+" draft="+input.Text+" "+status.Text);
       Mute();
     }
   }
   Console.WriteLine("PASS 40 queued holds: pause, confirmed vs provisional mute, stop, uncertain, correction and capture reset");
 }
 [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
 static void QueueRetiredVoice(int round,System.Collections.Generic.List<WeakReference> retired,Action delivered){
   using(var source=Offline.PreviewOnlyEngine()){
     source.ReadWindow=w=>null;PrepareVoice(source);
     busy=round%2==0;paused=false;
     source.Listening();
     source.Failed(new IOException("旧监听错误"));
     var window=new SpeechWindow(new IntPtr(301+round),90);
     retired.Add(new WeakReference(source));retired.Add(new WeakReference(window));
     for(int i=0;i<16;i++){
       SpeechNotice.Result(source,requestGeneration,source.Revision,ChoiceRevision,inputChanges,
         System.Windows.Threading.DispatcherPriority.Background,()=>{
           GC.KeepAlive(window);GC.KeepAlive(source);delivered();
         });
     }
     if(source.OnsetQueued!=busy||SpeechNotice.Waiting()!=busy)throw new Exception("wrong guard on retired listener");
     Mute();
     if(source.OnsetQueued)throw new Exception("mute retained speech guard");
     busy=false;
   }
 }
 static void CheckVoiceRetirement(){
   int delivered=0,aborted=0,devices=0;
   var retired=new System.Collections.Generic.List<WeakReference>();
   var hooks=bar.Dispatcher.Hooks;
   System.Windows.Threading.DispatcherHookEventHandler count=(s,e)=>{
     if(e.Operation.Priority==System.Windows.Threading.DispatcherPriority.Background)aborted++;
     if(e.Operation.Priority==System.Windows.Threading.DispatcherPriority.Send)devices++;
   };
   hooks.OperationAborted+=count;
   try{
     for(int round=0;round<32;round++)QueueRetiredVoice(round,retired,()=>delivered++);
   }finally{hooks.OperationAborted-=count;}
   GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
   int alive=retired.Count(w=>w.IsAlive);
   Assert(aborted==512&&devices==64&&alive==0&&delivered==0,"before UI drain aborted="+aborted+" device notices="+devices+" retired references alive="+alive+"/"+retired.Count);
   using(var source=Offline.PreviewOnlyEngine()){
     source.ReadWindow=w=>null;WireVoice(source);
     SpeechNotice.Result(source,requestGeneration,source.Revision,ChoiceRevision,inputChanges,
       System.Windows.Threading.DispatcherPriority.Background,()=>delivered++);
     LayoutPump(45);
     Assert(delivered==1&&!source.OnsetQueued&&!SpeechNotice.Waiting(),"only fresh listener callback delivered");
     Mute();
   }
   using(var old=Offline.PreviewOnlyEngine())
   using(var fresh=Offline.PreviewOnlyEngine()){
     PrepareVoice(old);
     var publish=old.Volume;
     publish(.5f);
     Assert(voiceLevel==.5f,"current meter received simulated value");
     Mute();publish(.8f);
     Assert(voiceLevel==0,"retired meter stayed silent");
     PrepareVoice(fresh);
     fresh.Volume(.25f);
     Task.Run(()=>{
       for(int i=0;i<1024;i++)publish(.9f);
       old.Listening();old.Failed(new IOException("旧监听错误"));
       fresh.Listening();fresh.Interrupt();
     }).GetAwaiter().GetResult();
     LayoutPump(55);
     Assert(voiceLevel==.25f&&!voiceStarting&&listener==fresh&&!fresh.OnsetQueued&&
       !status.Text.Contains("旧监听错误"),"1024 stale levels ignored, ready survived capture reset");
     fresh.Stop();
     fresh.Failed(new IOException("当前监听错误"));
     LayoutPump(55);
     Assert(listener==null&&voiceLevel==0&&status.Text.Contains("当前监听错误")&&!bar.IsVisible,
       "device failure delivered after capture stopped");
   }
 }
 static void CheckControlBursts(){
   foreach(bool scored in new[]{true,false})
   foreach(string word in new[]{"暂停","停止"})
   foreach(string mode in new[]{"same","changed","reset","restart","final"}){
     using(var engine=scored?Offline.PreviewOnlyEngine():new Offline()){
       Stop(false);input.Text="保留草稿";busy=true;paused=false;
       pending=new Reply{action="fill"};indicated=new Reference();
       engine.ReadWindow=w=>null;
       WireVoice(engine,ticks:()=>75);
       int token=seq,posts=0,epoch=engine.InputEpoch;
       var hooks=bar.Dispatcher.Hooks;
       System.Windows.Threading.DispatcherHookEventHandler count=(s,e)=>{
         if(e.Operation.Priority==System.Windows.Threading.DispatcherPriority.Send)Interlocked.Increment(ref posts);
       };
       hooks.OperationPosted+=count;
       try{
         Task.Run(()=>{
           int stamp=engine.Revision;
           for(int i=0;i<512;i++){
             engine.Transcript(word,false,stamp);
             if(CanCommit(token))throw new Exception("control burst released pending write");
           }
           if(posts!=1||engine.InputEpoch-epoch!=512)throw new Exception("duplicate control burst "+posts);
           if(mode=="reset"||mode=="restart"){
             engine.Interrupt();
             if(SpeechNotice.Waiting()||engine.OnsetQueued)throw new Exception("retired guard retained");
             if(mode=="restart")engine.Transcript("停止",false,engine.Revision);
           }
           if(mode=="changed")engine.Transcript(word=="暂停"?"停止":"取消",false,stamp);
           if(mode=="final")engine.Transcript(word,true,stamp);
           if((mode=="reset")!=CanCommit(token))throw new Exception("lost control guard "+mode);
         }).GetAwaiter().GetResult();
       }finally{hooks.OperationPosted-=count;}
       LayoutPump(55);
       bool reset=mode=="reset",hold=word=="暂停"&&(mode=="same"||mode=="final");
       if(posts!=(mode=="same"||reset?1:2)||busy!=(reset||hold)||paused!=hold||
          (pending!=null)!=reset||seq!=unchecked(token+(reset?0:1))||engine.OnsetQueued||SpeechNotice.Waiting()||
          input.Text!="保留草稿"||bar.IsVisible)
         throw new Exception("control burst "+word+" "+mode+" posts="+posts+" seq="+(seq-token)+" "+status.Text);
       Stop(false);Mute();
     }
   }
   input.Clear();
   Console.WriteLine("PASS 20 control bursts, 512 partials each, one urgent post per repeated burst, every input guarded");
 }
 static void CheckPartialDispatch(){
   CheckVoiceRetirement();
   CheckControlBursts();
   CheckQueuedHolds();
   CheckQueuedCorrections();
   foreach(bool burst in new[]{true,false})
   foreach(string repair in new[]{"书目打开设置部队改成打开帮助","打开帮助不对改成打开设置"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       input.Text="原草稿";engine.ReadWindow=w=>null;WireVoice(engine);
       busy=true;paused=false;pending=new Reply{action="fill"};indicated=new Reference();
       int stamp=engine.Revision;
       engine.Transcript(repair,false,stamp);
       if(!burst)LayoutPump(45);
       engine.Uncertain(repair,stamp);LayoutPump(90);
       Assert(input.Text=="原草稿"&&!busy&&pending==null&&indicated==null&&!bar.IsVisible,
         "uncertain repair retires mark and preserves draft burst="+burst+" "+repair);
       Mute();
     }
   }
   foreach(bool scored in new[]{false,true})
   foreach(bool burst in new[]{false,true})
   foreach(string mode in new[]{"conflict","shortened","twice","stop"}){
     using(var engine=scored?Offline.PreviewOnlyEngine():new Offline()){
       input.Text="草稿";engine.ReadWindow=w=>null;WireVoice(engine);
       const string first="打开设置不对改成打开帮助",other="打开设置不对改成打开首页";
       int stamp=engine.Revision;
       engine.Transcript(mode=="shortened"?first+"然后向下滚动":first,false,stamp);
       if(!burst)LayoutPump(30);
       engine.Transcript(mode=="conflict"?other:first,false,stamp);
       if(!burst)LayoutPump(30);
       engine.Transcript(mode=="stop"?"停止":mode=="twice"?first+"再改成打开首页":mode=="conflict"?other:first,true,stamp);
       LayoutPump(90);
       string expected=mode=="twice"?"草稿打开首页":"草稿";
       if(input.Text!=expected||busy||pending!=null||bar.IsVisible)
         throw new Exception("repair dispatch "+mode+" burst="+burst+" scored="+scored+" draft="+input.Text+" "+status.Text);
       Mute();
       Console.WriteLine("PASS repair dispatch "+mode+" burst="+burst+" scored="+scored);
     }
   }
   // Do not pump the dispatcher during each burst. Count actual WPF posts,
   // not just callbacks that survived a later generation or priority check.
   foreach(bool scored in new[]{false,true}){
     using(var engine=scored?Offline.PreviewOnlyEngine():new Offline()){
       int posts=0,partials=0,finals=0,now=int.MaxValue-20;
       string last="";
       input.Text="草稿";
       engine.ReadWindow=w=>null;
       WireVoice(engine,(s,f)=>{if(f)finals++;else{partials++;last=s;}},ticks:()=>now);
       var hooks=bar.Dispatcher.Hooks;
       System.Windows.Threading.DispatcherHookEventHandler count=(s,e)=>{
         if(e.Operation.Priority==System.Windows.Threading.DispatcherPriority.Background)Interlocked.Increment(ref posts);
       };
       int epoch=engine.InputEpoch;
       hooks.OperationPosted+=count;
       try{
         for(int batch=0;batch<4;batch++){
           int first=batch*64;
           Task.Run(()=>{
             for(int i=0;i<64;i++)engine.Transcript("今天的记录"+(first+i),false,engine.Revision);
           }).GetAwaiter().GetResult();
           now=unchecked(now+50);
           LayoutPump(50);
           if(last!="今天的记录"+(first+63))throw new Exception("latest provisional caption lost "+last);
         }
         engine.Transcript("今天的记录完成",true,engine.Revision);
       }finally{hooks.OperationPosted-=count;}
       LayoutPump(65);
       if(posts!=5||partials!=4||finals!=1||engine.InputEpoch-epoch!=257||
           input.Text!="草稿今天的记录完成"||bar.IsVisible)
         throw new Exception("partial dispatch posts="+posts+" partials="+partials+" finals="+finals+" draft="+input.Text);
       Console.WriteLine("PASS queued partials scored="+scored+" inputs=257 backgroundPosts="+posts+" previews="+partials+" finals="+finals);
       Mute();
     }
   }
   foreach(bool scored in new[]{false,true})
   foreach(string kind in new[]{"number","tail","repeat","clause","special"}){
     using(var engine=scored?Offline.PreviewOnlyEngine():new Offline()){
       var seen=new System.Collections.Generic.List<string>();
       var gate=new VoiceGate();
       bool list=kind=="number"||kind=="tail"||kind=="repeat";
       string first=kind=="tail"?"第二个然后打开帮助":kind=="number"?"第一个":
         kind=="clause"?"向下滚动然后打开帮助":kind=="special"?"打开设置了后向上滚动":"第二个";
       string second=list?"第二个":"向上滚动";
       input.Clear();engine.ReadWindow=w=>null;
       windowNumbers=list?new WindowNumbers():null;
       try{
         WireVoice(engine,(text,final)=>{
           seen.Add(text);if(list)gate.WindowAnswer(text,false);
         });
         engine.Transcript(first,false,engine.Revision);
         engine.Transcript(second,false,engine.Revision);
         LayoutPump(65);
         if(list){
           if(!seen.SequenceEqual(new[]{first,second})||gate.WindowAnswer(second,true)!=(kind=="repeat"?second:""))
             throw new Exception("number veto lost "+kind+" "+String.Join("/",seen));
         }else if(!seen.SequenceEqual(scored?new[]{second}:new[]{first,second}))
           throw new Exception("streaming boundary lost "+kind+" "+String.Join("/",seen));
         Console.WriteLine("PASS partial ordering "+kind+" scored="+scored+" delivered="+seen.Count);
       }finally{windowNumbers=null;Mute();}
     }
   }
   foreach(string kind in new[]{"quote","focus","request","stamp","urgent","correction","veto","deadline"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       int now=0;var seen=new System.Collections.Generic.List<string>();
       input.Text="草稿";status.Text="";
       engine.ReadWindow=w=>w;
       WireVoice(engine,(s,f)=>seen.Add(s),ticks:()=>now);
       engine.Transcript("第一段",false,engine.Revision);
       if(kind=="quote")engine.Transcript("“第二个”",false,engine.Revision);
       if(kind=="focus")engine.LatestWindow=new SpeechWindow(new IntPtr(9),77);
       if(kind=="request")requestGeneration++;
       if(kind=="stamp")engine.Interrupt();
       if(kind=="urgent")engine.Transcript("停止",false,engine.Revision);
       if(kind=="correction")engine.Transcript("打开设置不对改成打开帮助",false,engine.Revision);
       if(kind=="veto")engine.Transcript("输入",false,engine.Revision);
       if(kind=="deadline")now=799;
       engine.Transcript("第二段",false,engine.Revision);
       if(kind=="urgent")engine.Transcript("继续",true,engine.Revision);
       if(kind=="correction"||kind=="veto")engine.Transcript("打开设置",true,engine.Revision);
       if(kind=="deadline"){
         engine.Transcript("最终内容",true,engine.Revision);now+=800;
       }
       LayoutPump(75);
       bool valid=kind=="quote"?seen.SequenceEqual(new[]{"第一段","“第二个”","第二段"}):
         kind=="focus"?seen.SequenceEqual(new[]{"第一段","第二段"}):
         kind=="stamp"?seen.SequenceEqual(new[]{"第二段"}):
         kind=="request"?seen.Count==0:
         kind=="urgent"?status.Text=="已停止":
         kind=="deadline"?status.Text.Contains("识别延迟"):
         kind=="veto"?status.Text.Contains("不一致"):status.Text.Contains("重新说");
       if(!valid||input.Text!="草稿"||busy||bar.IsVisible)
         throw new Exception("partial barrier "+kind+" "+String.Join("/",seen)+" "+status.Text+" "+input.Text);
       if(kind=="request"){
         // Changing the request does not reassign a segment already in
         // progress. Only a fresh capture may supply the next preview.
         engine.Interrupt();engine.Transcript("新任务",false,engine.Revision);LayoutPump(60);
         if(!seen.SequenceEqual(new[]{"新任务"}))throw new Exception("fresh request lost");
       }
       Mute();
       Console.WriteLine("PASS partial barrier "+kind);
     }
   }
   input.Clear();
 }
 public static void CheckRejectedFinals(string xaml){
   CheckVoiceLifetime();
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;
   CheckCorrectionGate();
   CheckSpeechDraftOwnership();
   CheckDraftOnly();
   CheckPartialDispatch();
   // Only simulate the readiness notification. Run is never called.
   var brand=(System.Windows.Controls.TextBlock)bar.FindName("brand");
   var caption=(System.Windows.Controls.TextBlock)bar.FindName("transcript");
   previewContacts=new[]{new DragContact(),new DragContact()};
   previewStart=previewEnd=new IntPtr(12);
   Stop(false);
   if(previewContacts!=null||previewStart!=IntPtr.Zero||previewEnd!=IntPtr.Zero)
     throw new Exception("cancel retained drag contacts");
   Console.WriteLine("PASS cancelled drag cleared both approved contacts");
   using(var failed=new Offline()){
     PrepareVoice(failed);
     VoiceFailed(failed,new Offline.VoiceIntegrityException());
     if(!voiceNeedsRepair||listener!=null||!failed.Stopped||downloading!=null||bar.IsVisible||!status.Text.Contains("确认修复"))
       throw new Exception("corruption did not stop at repair prompt");
     voiceNeedsRepair=false;
     Console.WriteLine("PASS corrupt voice files require explicit repair without auto-download");
   }
   using(var first=new Offline())
   using(var next=new Offline()){
     PrepareVoice(first);
     if(caption.Text!=preparingVoice||brand.Text!=preparingVoice||status.Text!=preparingVoice)
       throw new Exception("premature listening prompt");
     first.Listening();Mute();
     var confirm=pending=new Reply{action="fill"};
     status.Text="等待确认";
     PrepareVoice(next);LayoutPump(60);
     VoiceFailed(first,new Offline.VoiceIntegrityException());
     if(voiceNeedsRepair||!voiceStarting||listener!=next||brand.Text!=preparingVoice||!first.Stopped||status.Text!="等待确认")
       throw new Exception("cancelled startup leaked into next listener");
     next.Listening();LayoutPump(60);
     if(voiceStarting||caption.Text!="正在听…"||brand.Text!="● 正在听"||status.Text!="等待确认"||pending!=confirm)
       throw new Exception("readiness lost or overwrote confirmation");
     pending=null;
     Mute();next.Listening();LayoutPump(60);
     if(listener!=null||bar.IsVisible||brand.Text!="Skydive"||Shown("live"))
       throw new Exception("ready after mute");
     Console.WriteLine("PASS loading, cancel, rapid reopen, ready with confirmation preserved, late ready ignored");
   }
   using(var engine=new Offline()){
     int uiTime=int.MaxValue-100;
     WireVoice(engine,ticks:()=>uiTime);
     input.Text="草稿";indicated=new Reference();
     engine.Transcript("打开设置不对改成打开帮助",false,engine.Revision);
     engine.Transcript("打开设置",true,engine.Revision);
     LayoutPump(80);
     Assert(input.Text=="草稿"&&!bar.IsVisible&&indicated==null&&status.Text.Contains("重新说"),
       "dispatcher dropped rescored original and cleared obsolete reference");
     engine.Transcript("输入不对改成关闭麦克风",true,engine.Revision);
     LayoutPump(80);
     Assert(input.Text=="草稿输入不对改成关闭麦克风"&&listener==engine&&!engine.Stopped,
       "dispatcher kept full dictated text without muting");
     foreach(string control in new[]{"停止","取消","暂停","不要提交"}){
       foreach(bool delayed in new[]{false,true}){
         engine.Interrupt();
         var stamp=engine.Revision;
         busy=true;paused=false;pending=new Reply{action="fill"};
         input.Text="草稿";status.Text="等待确认";
         engine.Transcript(control,false,stamp);
         if(delayed)engine.DelayedReview(stamp);else engine.Uncertain("打开",stamp);
         LayoutPump(80);
         bool hold=control=="暂停";
         Console.WriteLine("control="+control+" delayed="+delayed+" draft="+input.Text+" state="+status.Text);
         if(bar.IsVisible||pending!=null||input.Text!="草稿"||busy!=hold||paused!=hold||
             (hold?!status.Text.Contains("暂停"):status.Text!="已停止"))
           throw new Exception("rejected final overwrote control");
       }
     }
     var stale=engine.Revision;
     engine.Interrupt();busy=false;paused=false;
     var current=engine.Revision;
     if(engine.TryInterrupt(stale,true)||engine.Revision!=current)throw new Exception("stale interrupt applied");
     engine.DelayedReview(stale);engine.Uncertain("旧内容",stale);LayoutPump(80);
     if(engine.Revision!=current||input.Text!="草稿")throw new Exception("stale review affected new segment");
     Console.WriteLine("PASS stale interrupt and rejected callbacks ignored");
     engine.Uncertain("新内容",engine.Revision);
     uiTime=unchecked(uiTime+799);LayoutPump(80);
     if(input.Text!="草稿新内容")throw new Exception("fresh dictation lost");
     foreach(bool uncertain in new[]{false,true}){
       var stamp=engine.Revision;
       if(uncertain)engine.Uncertain("迟到",stamp);else engine.Transcript("打开设置",true,stamp);
       uiTime=unchecked(uiTime+800);LayoutPump(80);
       if(input.Text!="草稿新内容"||engine.Revision==stamp||!status.Text.Contains("识别延迟"))
         throw new Exception("queued UI callback edited draft");
     }
     busy=true;paused=false;pending=new Reply{action="fill"};
     engine.Transcript("停止",true,engine.Revision);
     uiTime=unchecked(uiTime+5292);LayoutPump(80);
     if(busy||pending!=null||status.Text!="已停止"||input.Text!="草稿新内容")
       throw new Exception("slow dispatcher swallowed stop");
     Console.WriteLine("PASS dispatcher 799ms accepted, 800ms final and uncertain rejected, 5292ms stop delivered");
     foreach(bool alreadyDelayed in new[]{false,true}){
       var stamp=engine.Revision;
       if(alreadyDelayed)engine.BeginBacklog();
       engine.Uncertain("过期内容",stamp);
       if(!alreadyDelayed)engine.BeginBacklog();
       engine.CatchingUp=false;LayoutPump(80);
       if(input.Text!="草稿新内容"||engine.Revision==stamp||!status.Text.Contains("识别延迟"))
         throw new Exception("stale uncertain result edited draft: "+input.Text);
     }
     Console.WriteLine("PASS delayed uncertain dictation held before and during dispatch");
     // The decoder remains blocked until after the failure reaches the
     // dispatcher. A stale transcript must not commit the draft or action.
     using(var entered=new ManualResetEventSlim())
     using(var release=new ManualResetEventSlim())
     using(var queue=new Offline.CaptureQueue(engine,()=>{
       entered.Set();
       if(!release.Wait(5000))throw new TimeoutException("failure barrier");
     })){
       try{
         busy=true;pending=new Reply{action="fill"};indicated=new Reference();
         var packet=new byte[1600];
         queue.Accept(packet);
         if(!entered.Wait(3000))throw new TimeoutException("failure worker");
         for(int i=0;i<64;i++)queue.Accept(packet);
         engine.Transcript("旧内容",true,engine.Revision);
         try{queue.Accept(packet);throw new Exception("overflow accepted");}
         catch(InvalidOperationException e){if(!e.Message.Contains("识别积压"))throw;}
         LayoutPump(80);
         if(bar.IsVisible||listener!=null||busy||pending!=null||indicated!=null||
            input.Text!="草稿新内容"||!status.Text.Contains("识别积压"))
           throw new Exception("overflow did not stop before decoder release");
         Console.WriteLine("PASS overflow cancelled pending task before decoder release, draft preserved");
       }finally{release.Set();}
     }
     Console.WriteLine("PASS rejected finals after interrupt, fresh draft once");
   }
   foreach(string mode in new[]{"partial","final","uncertain","correction","resume"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       engine.ReadWindow=w=>null;WireVoice(engine);
       input.Text="原草稿";status.Text="核对中";
       int ticket=engine.Revision;
       engine.BindTestPacket(requestGeneration);
       engine.BeginBacklog();engine.CatchingUp=false;
       if(mode=="uncertain")engine.Uncertain("积压文字",ticket);
       else engine.Transcript(mode=="resume"?"继续":mode=="correction"?"打开设置不对改成打开帮助":"积压文字",mode!="partial",ticket);
       LayoutPump(60);
       if(input.Text!="原草稿"||busy||pending!=null||mode!="partial"&&
          (engine.Revision==ticket||!status.Text.Contains("识别延迟")))throw new Exception("recovered queue accepted old "+mode+" "+status.Text);
       if(mode=="partial"){
         engine.SimulateBoundary();
         engine.Transcript("新句子",true,engine.Revision);LayoutPump(65);
         if(input.Text!="原草稿新句子")throw new Exception("lost fresh dictation after backlog "+status.Text);
       }
       Mute();
     }
   }
   Console.WriteLine("PASS recovered queue held partial, final, uncertain, correction and resume; fresh dictation accepted");
 }
 sealed class DownloadResponse:WebResponse {
   public bool closed;
   public override void Close(){closed=true;}
 }
 public static void CheckVoiceDownloads(){
   Task.Run((Func<Task>)CheckLostVoiceReply).GetAwaiter().GetResult();
   var check=Task.Run((Func<Task>)SimulateVoiceDownloads);
   if(Task.WhenAny(check,Task.Delay(5000)).GetAwaiter().GetResult()!=check)
     throw new TimeoutException("mock downloads stalled");
   check.GetAwaiter().GetResult();
 }
 sealed class LostVoiceEnd:MemoryStream {
   internal LostVoiceEnd(byte[] data):base(data){}
   public override Task<int> ReadAsync(byte[] b,int offset,int count,CancellationToken cancel){
     if(Position==Length)throw new IOException("simulated EOF loss");
     return base.ReadAsync(b,offset,count,cancel);
   }
 }
 static async Task CheckLostVoiceReply(){
   var bytes=new byte[65537];bytes[0]=17;bytes[65536]=29;
   string digest;
   using(var data=new MemoryStream(bytes))digest=VoiceDigest(data,new byte[4096],CancellationToken.None);
   string root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"lost-voice-"+Guid.NewGuid().ToString("N"))).FullName;
   foreach(string mode in new[]{"eof","closed","timeout","third","short","bad","change","replace","locked","cancel","trust","extra"}){
     var pending=new VoicePending(Path.Combine(root,Guid.NewGuid().ToString("N")+".part"));
     int requests=0,pauses=0,checks=0;
     string result="ok";
     FileStream held=null;
     var saved=pending.path+".old";
     using(var client=new VoiceClient()){
       Func<Task> start=async ()=>{
         requests++;
         if(mode=="third"&&requests<3)throw new WebException("offline",WebExceptionStatus.ConnectFailure);
         var payload=(byte[])bytes.Clone();
         if(requests==1&&mode=="bad")payload[0]++;
         if(requests==1&&mode=="short")Array.Resize(ref payload,65536);
         if(mode=="extra")Array.Resize(ref payload,bytes.Length+1);
         await VoiceClient.ReceivePending(pending,bytes.Length,digest,client.Token,async ()=>{
           using(var input=mode=="eof"?new LostVoiceEnd(payload):new MemoryStream(payload))
             await client.WritePending(input,pending,bytes.Length,-1,n=>{},client.Token);
           if(requests==2&&(mode=="bad"||mode=="short"))return;
           if(mode=="cancel")client.CancelDownload();
           throw new WebException("lost final response",mode=="trust"?WebExceptionStatus.TrustFailure:
             mode=="timeout"?WebExceptionStatus.Timeout:WebExceptionStatus.ConnectionClosed);
         });
       };
       try{
         await client.FetchWithRetry("mock",s=>{},start,()=>{},(ms,t)=>{pauses++;return Task.FromResult(true);},1500,
           recover:()=>{
             checks++;
             if(mode=="change"){var changed=(byte[])bytes.Clone();changed[1]++;File.WriteAllBytes(pending.path,changed);}
             if(mode=="replace"){File.Move(pending.path,saved);File.WriteAllBytes(pending.path,bytes);}
             if(mode=="locked")held=File.Open(pending.path,FileMode.Open,FileAccess.Read,FileShare.None);
             return pending.VerifiedForRetry(bytes.Length,digest,client.Token);
           });
       }catch(OperationCanceledException){result="cancel";}
       catch(WebException e){if(e.Status!=WebExceptionStatus.TrustFailure)throw;result="trust";}
       catch(InvalidDataException){result="invalid";}
       catch(IOException){result="io";}
       finally{if(held!=null)held.Dispose();}
       string expected=mode=="change"||mode=="replace"||mode=="extra"?"invalid":
         mode=="locked"?"io":mode=="cancel"||mode=="trust"?mode:"ok";
       int expectedRequests=mode=="third"?3:mode=="bad"||mode=="short"?2:1;
       if(result!="ok")pending.CleanupFailure(client.Token,bytes.Length,digest);
       bool keep=mode!="extra"&&mode!="trust";
       if(result!=expected||requests!=expectedRequests||pauses!=expectedRequests-1||
          checks!=(keep&&mode!="cancel"?1:0)||File.Exists(pending.path)!=keep||
          keep&&mode!="change"&&!File.ReadAllBytes(pending.path).SequenceEqual(bytes)||
          mode=="change"&&File.ReadAllBytes(pending.path)[1]!=1)
         throw new Exception("lost voice reply "+mode+" result="+result+" requests="+requests+" checks="+checks);
       Assert(true,"lost voice reply "+mode+" result="+result+" requests="+requests+" backoffs="+pauses+" diskChecks="+checks);
     }
     File.Delete(pending.path);File.Delete(saved);
   }
   Directory.Delete(root,false);
 }
 static async Task SimulateVoiceDownloads(){
   await CheckPendingVoiceOwnership();
   await CheckVoiceStreamLimits();
   await CheckStalledVoiceTransport();
   using(var client=new VoiceClient()){
     int opened=0,closed=0,delays=0;
     var pending=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
     try{
       await client.FetchWithRetry("模拟慢连接",s=>{},()=>{opened++;return pending.Task;},
         ()=>{closed++;pending.TrySetResult(true);},(ms,t)=>{delays++;return Task.FromResult(true);},3000,80);
       throw new Exception("attempt limit ignored");
     }catch(IOException ex){if(!ex.Message.Contains("耗时过长"))throw;}
     Assert(opened==1&&closed==1&&delays==0&&pending.Task.IsCompleted,"overall download deadline beats idle timer, no auto-retry or late success");
   }
   var waits=new System.Collections.Generic.List<int>();
   Func<int,CancellationToken,Task> pause=(ms,token)=>{
     token.ThrowIfCancellationRequested();waits.Add(ms);return Task.FromResult(true);
   };
   var labels=new System.Collections.Generic.List<string>();
   int starts=0,aborts=0;
   using(var client=new VoiceClient()){
     var hung=new TaskCompletionSource<bool>();
     await client.FetchWithRetry("模型",labels.Add,()=>{
       if(++starts==1)return hung.Task;
       if(starts==2)throw new WebException("lost",WebExceptionStatus.ConnectionClosed);
       return Task.FromResult(true);
     },()=>{aborts++;hung.TrySetCanceled();},pause,40);
     Assert(starts==3&&aborts==1&&string.Join(",",waits)=="1000,2000"&&
       string.Join(",",labels)=="模型,模型 · 重试 1/2,模型 · 重试 2/2","stalled download aborted, connection dropped, third attempt succeeded");
   }
   using(var client=new VoiceClient()){
     waits.Clear();starts=0;
     var responses=new System.Collections.Generic.List<DownloadResponse>();
     try{
       await client.FetchWithRetry("引擎",labels.Add,()=>{
         starts++;
         var response=new DownloadResponse();responses.Add(response);
         throw new WebException("offline",null,WebExceptionStatus.ConnectFailure,response);
       },()=>{},pause,500);
       throw new Exception("persistent outage accepted");
     }catch(WebException e){if(e.Status!=WebExceptionStatus.ConnectFailure)throw;}
     Assert(starts==3&&waits.Count==2&&responses.TrueForAll(r=>r.closed),"persistent outage stopped after two retries, all responses closed");
   }
   using(var client=new VoiceClient()){
     waits.Clear();starts=0;
     try{
       await client.FetchWithRetry("引擎",labels.Add,()=>{
         starts++;throw new WebException("certificate",WebExceptionStatus.TrustFailure);
       },()=>{},pause,500);
       throw new Exception("certificate error accepted");
     }catch(WebException e){if(e.Status!=WebExceptionStatus.TrustFailure)throw;}
     Assert(starts==1&&waits.Count==0&&!RetryVoice(WebExceptionStatus.ProtocolError,404)&&
       RetryVoice(WebExceptionStatus.ProtocolError,429)&&RetryVoice(WebExceptionStatus.ProtocolError,503),
       "trust failure stopped immediately, HTTP 404 blocked, 429 and 503 retryable");
   }
   using(var client=new VoiceClient()){
     starts=aborts=0;
     var active=new TaskCompletionSource<bool>();
     var transfer=client.FetchWithRetry("模型",labels.Add,()=>{starts++;return active.Task;},
       ()=>{aborts++;active.TrySetCanceled();},pause,1000);
     client.CancelDownload();
     try{await transfer;throw new Exception("active cancellation ignored");}catch(OperationCanceledException){}
     Assert(starts==1&&aborts==1&&waits.Count==0,"user cancellation aborted active download without retry");
   }
   using(var client=new VoiceClient()){
     starts=0;
     var transfer=client.FetchWithRetry("模型",labels.Add,()=>{
       starts++;throw new WebException("receive",WebExceptionStatus.ReceiveFailure);
     },()=>{},(ms,token)=>{waits.Add(ms);return Task.Delay(Timeout.Infinite,token);},500);
     client.CancelDownload();
     try{await transfer;throw new Exception("backoff cancellation ignored");}catch(OperationCanceledException){}
     Assert(starts==1&&waits.Count==1&&waits[0]==1000,"cancel during backoff prevented next download");
   }
 }
 static async Task CheckStalledVoiceTransport(){
   foreach(bool cancel in new[]{true,false}){
     var stalled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
     var response=new DownloadResponse();
     int starts=0,aborts=0,backoffs=0;
     Func<int,CancellationToken,Task> pause=(ms,token)=>{backoffs++;return Task.FromResult(true);};
     using(var release=new ManualResetEventSlim()){
       using(var client=new VoiceClient()){
         var timer=System.Diagnostics.Stopwatch.StartNew();
         var pending=client.FetchWithRetry("模拟",s=>{},()=>{starts++;return stalled.Task;},()=>{
           Interlocked.Increment(ref aborts);
           if(cancel&&!release.Wait(3000))throw new TimeoutException("abort blocked caller");
           if(!cancel)throw new IOException("abort failed");
         },pause,cancel?3000:30);
         if(cancel)client.CancelDownload();
         try{
           await pending;throw new Exception("unclosed download succeeded");
         }catch(OperationCanceledException){if(!cancel)throw;}
         catch(IOException error){if(cancel||!error.Message.Contains("尚未关闭"))throw;}
         Assert(timer.ElapsedMilliseconds<2000&&starts==1&&backoffs==0&&!stalled.Task.IsCompleted,
           "bounded download wait userCancel="+cancel+" ms="+timer.ElapsedMilliseconds+" starts="+starts);
       }
       using(var retry=new VoiceClient()){
         Func<Task> next=()=>retry.FetchWithRetry("模拟",s=>{},()=>{starts++;return Task.FromResult(true);},()=>{},pause,500);
         try{await next();throw new Exception("overlapping retry");}
         catch(IOException error){if(!error.Message.Contains("仍在关闭"))throw;}
         var drain=VoiceClient.Draining;
         Assert(starts==1&&!drain.IsCompleted,"pending close blocks replacement without opening a connection");
         release.Set();
         stalled.SetException(new WebException("late",null,WebExceptionStatus.ReceiveFailure,response));
         await drain;
         await next();
         Assert(aborts==1&&response.closed&&starts==2&&backoffs==0,"late response closed once, next download admitted");
       }
     }
   }
 }
 sealed class FullVoiceDisk:MemoryStream {
   public override Task WriteAsync(byte[] b,int offset,int count,CancellationToken token){
     throw new IOException("scratch full");
   }
 }
 static async Task CheckVoiceStreamLimits(){
   foreach(string mode in new[]{"valid","chunked","header","short","over","cancel","disk"}){
     using(var client=new VoiceClient())
     using(var source=new MemoryStream(new byte[mode=="short"?66000:mode=="over"?70001:70000]))
     using(var output=mode=="disk"?new FullVoiceDisk():new MemoryStream()){
       int reports=0,percent=0;
       string outcome="valid";
       try{
         await client.CopyDownload(source,output,70000,mode=="header"?80000:mode=="valid"?70000:-1,n=>{
           if(n<=percent||n>100)throw new Exception("invalid progress");
           reports++;percent=n;
           if(mode=="cancel")client.CancelDownload();
         });
       }catch(WebException e){if(e.Status!=WebExceptionStatus.ConnectionClosed)throw;outcome="short";}
       catch(InvalidDataException){outcome=source.Position==0?"header":"over";}
       catch(OperationCanceledException){outcome="cancel";}
       catch(IOException e){if(e.Message!="scratch full")throw;outcome="disk";}
       long expected=mode=="valid"||mode=="chunked"?70000:mode=="short"?66000:mode=="cancel"||mode=="over"?65536:0;
       Assert(outcome==(mode=="chunked"?"valid":mode)&&output.Length==expected&&
         (expected!=70000||reports==2&&percent==100),"bounded response "+mode+" bytes="+output.Length);
     }
   }
   using(var client=new VoiceClient()){
     int starts=0,aborts=0;
     var late=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
     await client.FetchWithRetry("引擎",s=>{},()=>{
       if(++starts==1)return late.Task;
       return Task.FromResult(true);
     },()=>{aborts++;late.TrySetResult(true);},(ms,token)=>Task.FromResult(true),30);
     Assert(starts==2&&aborts==1,"a late successful response cannot override a transfer timeout");
   }
 }
 sealed class CancelAfterWrite:MemoryStream {
   public CancellationTokenSource cancel;
   public override void Write(byte[] bytes,int offset,int count){
     base.Write(bytes,offset,count);
     cancel.Cancel();
   }
 }
 static void CheckResumedVoice(string dir,string dest,string saved){
   string unrelated=Path.Combine(dir,"download-other");
   Directory.CreateDirectory(unrelated);
   Directory.Move(dest,Path.Combine(unrelated,"stage"));
   int downloads=0;
   Func<VoiceRepairPlan,Task> offline=plan=>{downloads++;return Task.FromResult(true);};
   Action<CancellationToken> resume=token=>Task.Run(()=>InstallOrRecoverVoice(dest,token,offline)).GetAwaiter().GetResult();
   resume(CancellationToken.None);
   Assert(downloads==1&&!Directory.Exists(dest),"ignored unrelated download directory");
   string temp=Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"));
   Directory.Move(unrelated,temp);
   string stage=Path.Combine(temp,"stage");
   string dll=Path.Combine(stage,"extra.dll");
   File.WriteAllText(dll,"unexpected");
   resume(CancellationToken.None);
   Assert(downloads==2&&File.Exists(dll)&&!Directory.Exists(dest),"recovery rejected extra DLL without removing it");
   File.Delete(dll);
   string config=Path.Combine(stage,"vosk-model-small-cn-0.22","conf","mfcc.conf");
   var bytes=File.ReadAllBytes(config);
   bytes[0]^=1;
   File.WriteAllBytes(config,bytes);
   resume(CancellationToken.None);
   Assert(downloads==3&&VoiceComplete(stage)&&!Directory.Exists(dest),"same-length damage prevented offline promotion");
   bytes[0]^=1;
   File.WriteAllBytes(config,bytes);
   try{resume(new CancellationToken(true));throw new Exception("recovery ignored cancellation");}
   catch(OperationCanceledException){}
   Assert(downloads==3&&Directory.Exists(stage)&&!Directory.Exists(dest),"cancelled recovery retained staged files");
   using(var held=new FileStream(dest+".install.lock",FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
     try{resume(CancellationToken.None);throw new Exception("concurrent installation accepted");}
     catch(IOException){}
     Assert(downloads==3&&Directory.Exists(stage)&&!Directory.Exists(dest),"second installer could not replace in-use stage");
   }
   var timer=System.Diagnostics.Stopwatch.StartNew();
   resume(CancellationToken.None);
   timer.Stop();
   Assert(downloads==3&&!Directory.Exists(temp)&&VoiceVerified(dest,CancellationToken.None)&&
     File.ReadAllText(Path.Combine(saved,"keep.txt"))=="original",
     "offline recovery after interrupted swap, original preserved, elapsedMs="+timer.ElapsedMilliseconds);
   resume(CancellationToken.None);
   Assert(downloads==3&&Directory.GetDirectories(dir,"dest.incomplete-*").Length==1,"healthy install skipped repeat download and backup");
   Directory.CreateDirectory(temp);
   Directory.Move(dest,stage);
   Directory.CreateDirectory(dest);
   File.WriteAllText(Path.Combine(dest,"keep.txt"),"second");
   File.WriteAllText(Path.Combine(temp,"unrelated.txt"),"keep");
   resume(CancellationToken.None);
   Assert(downloads==3&&VoiceComplete(dest)&&File.ReadAllText(Path.Combine(temp,"unrelated.txt"))=="keep"&&
     Array.Exists(Directory.GetDirectories(dir,"dest.incomplete-*"),d=>File.ReadAllText(Path.Combine(d,"keep.txt"))=="second"),
     "offline recovery before swap preserved displaced folder and unrelated download files");
 }
 public static void CheckFillPreview(){
   var settings=new System.Windows.Interop.HwndSourceParameters("Isolated fill approval",450,130){
     WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000080
   };
   using(var host=new System.Windows.Interop.HwndSource(settings)){
     var root=new System.Windows.Controls.Grid();
     var window=host.Handle;int process=System.Diagnostics.Process.GetCurrentProcess().Id;
     int writes=0;
     Func<System.Windows.Controls.TextBox> create=()=>{
       var t=new System.Windows.Controls.TextBox{Text="保留旧内容",Width=320,Height=45};
       System.Windows.Automation.AutomationProperties.SetName(t,"验收备注");
       t.TextChanged+=delegate{writes++;};
       return t;
     };
     var first=create();root.Children.Add(first);host.RootVisual=root;root.UpdateLayout();
     if(IsWindowVisible(window))throw new Exception("unexpected visible field");
     var area=Bounds(window);
     Func<Item> scan=()=>SliderWorker(()=>System.Linq.Enumerable.Single(Scan(window,process),x=>x.kind=="Edit"));
     var edit=scan();
     var plan=SliderWorker(()=>ReadFill(edit,window,process,area,"新内容"));
     if(plan==null)throw new Exception("missing fill approval");
     var reply=new Reply{action="fill",text="新内容",previewFill=plan};
     target=window;pid=process;view=new View{area=area};
     Assert(!ApproveFill(reply,false,true)&&!ApproveFill(reply,true,false)&&ApproveFill(reply,true,true),
       "fill requires manual visible approval");
     reply.text="修改后";bool changed=!ApproveFill(reply,true,true);reply.text="新内容";
     pid++;bool replaced=!ApproveFill(reply,true,true);pid--;
     Assert(changed&&replaced&&!json.Serialize(reply).Contains("保留旧内容"),"preview binds output and owner without serializing the old text");
     first.Text="手动保留";int before=writes;
     Func<Item,FillPreview,Func<bool>,bool> commit=(item,approval,now)=>SliderWorker(()=>
       CommitFill(item,approval,"新内容",now));
     try{commit(edit,plan,()=>true);throw new Exception("old text overwritten");}
     catch(Exception e){if(!e.Message.Contains("原值"))throw;}
     Assert(first.Text=="手动保留"&&writes==before,"changed value blocked on the original element");
     plan=SliderWorker(()=>ReadFill(edit,window,process,area,"新内容"));
     int checks=0;
     try{commit(edit,plan,()=>++checks==1);throw new Exception("late stop ignored");}
     catch(OperationCanceledException){}
     Assert(checks==2&&writes==before,"late cancellation blocked after field review");
     Assert(commit(edit,plan,()=>true)&&first.Text=="新内容"&&writes==before+1,"approved field written and read back once");
     first.Text="手动保留";before=writes;
     try{commit(edit,plan,()=>true);throw new Exception("replayed after restoring old text");}
     catch(OperationCanceledException){}
     Assert(writes==before&&!plan.Current(),"restoring original value cannot revive consumed fill");
     foreach(int changeAt in new[]{1,2}){
       var prior=SliderWorker(()=>ReadFill(edit,window,process,area,"新内容"));
       int visits=0;before=writes;
       try{
         SliderWorker(()=>CommitFill(edit,prior,"新内容",()=>true,landing:()=>{
           if(++visits==changeAt)first.Dispatcher.Invoke(new Action(()=>first.Text="手动编辑"+changeAt));
           return true;
         }));
         throw new Exception("edit while checking landing overwritten");
       }catch(Exception ex){if(!ex.Message.Contains("未写入"))throw;}
       Assert(first.Text=="手动编辑"+changeAt&&writes==before+1&&visits==changeAt,"preserved edit during cursor check "+changeAt);
     }
     plan=SliderWorker(()=>ReadFill(edit,window,process,area,"新内容"));
     Assert(SliderWorker(()=>CommitFill(edit,plan,"新内容",()=>true,landing:()=>true))&&first.Text=="新内容","fresh approval after manual edits");
     before=writes-1;
     plan=SliderWorker(()=>ReadFill(edit,window,process,area,"新内容"));
     Assert(commit(edit,plan,()=>true)&&writes==before+1,"unchanged value not sent twice");
     foreach(var mode in new[]{"append","prepend"}){
       var delta=mode=="append"?" 末尾":"前缀 ";
       var prior=first.Text;
       var add=SliderWorker(()=>ReadFill(edit,window,process,area,delta));
       add.output=MergeEdit(mode,add.old,delta);
       var suggestion=new Reply{action="fill",editMode=mode,text=delta,previewFill=add};
       Assert(ApproveFill(suggestion,true,true)&&!ApproveFill(suggestion,false,true)&&
         !json.Serialize(suggestion).Contains(prior),"manual edit delta only "+mode);
       suggestion.text+="X";
       Assert(!ApproveFill(suggestion,true,true),"reject changed edit "+mode);
       suggestion.text=delta;
       Assert(SliderWorker(()=>CommitFill(edit,add,add.output,()=>true))&&first.Text==MergeEdit(mode,prior,delta),
         "hidden text readback "+mode);
     }
     first.Text="保留旧内容";
     var point=new Item{kind="图像",rect=edit.rect};
     var hit=edit.element;
     Func<POINT,IntPtr,System.Windows.Automation.AutomationElement> locate=(p,w)=>w==window&&edit.rect.Contains(p.x,p.y)?hit:null;
     var imagePlan=SliderWorker(()=>ReadFill(point,window,process,area,"新内容",null,locate));
     if(imagePlan==null||!imagePlan.byPoint)throw new Exception("missing point preview");
     root.Children.Clear();var second=create();root.Children.Add(second);root.UpdateLayout();
     var fresh=scan();hit=fresh.element;before=writes;
     Assert(fresh.rect==edit.rect&&fresh.name==edit.name&&second.Text==first.Text,"same label, location and old value on replacement");
     try{SliderWorker(()=>CommitFill(point,imagePlan,"新内容",()=>true,locate));throw new Exception("point replacement accepted");}
     catch(Exception e){if(!e.Message.Contains("原值"))throw;}
     Assert(writes==before&&second.Text=="保留旧内容","runtime identity blocked a replacement at the same point");
     imagePlan=SliderWorker(()=>ReadFill(point,window,process,area,"新内容",null,locate));
     Assert(SliderWorker(()=>CommitFill(point,imagePlan,"新内容",()=>true,locate))&&writes==before+1&&second.Text=="新内容",
       "new point approval wrote only to the replacement");
     var dest=new Shared{handle=window,process=process,name="隔离的备注"};
     Func<SelectionPlan> field=()=>ReadDestinationField(new SelectionPlan{
       to=dest,label="验收备注",text="核对后的草稿",append=true});
     var append=SliderWorker(field);PrepareOutput(append);before=writes;
     var provider=new DraftHost();
     var cancelled=SliderWorker(field);PrepareOutput(cancelled);
     try{SliderWorker(()=>{provider.Commit(cancelled,field(),()=>true,()=>false);return false;});throw new Exception("ignored final stop");}
     catch(OperationCanceledException){}
     Assert(!cancelled.dispatched&&writes==before&&second.Text==cancelled.old,"stop after final editor read prevents draft dispatch");
     Assert(SliderWorker(()=>{
       var actual=field();
       provider.Commit(append,actual,()=>true);
       return provider.readback(actual)==append.output;
     })&&second.Text=="新内容核对后的草稿"&&writes==before+1&&!IsWindowVisible(window),
       "hidden draft field exact label, append and readback");
     try{SliderWorker(()=>{provider.Commit(append,field(),()=>true);return false;});throw new Exception("repeated append");}
     catch(OperationCanceledException){}
     var stale=SliderWorker(field);PrepareOutput(stale);
     second.Text="保留手动修改";before=writes;
     try{SliderWorker(()=>{provider.Commit(stale,field(),()=>true);return false;});throw new Exception("stale append");}
     catch(Exception e){if(!e.Message.Contains("未写入"))throw;}
     Assert(second.Text=="保留手动修改"&&writes==before&&!IsWindowVisible(window),"draft changed value and duplicate guard");
     second.IsReadOnly=true;
     Assert(SliderWorker(()=>ReadFill(point,window,process,area,"禁止",null,locate))==null,"read-only point rejected");
     second.IsReadOnly=false;
     System.Windows.Automation.AutomationProperties.SetName(second,"API_KEY");
     Assert(SliderWorker(()=>ReadFill(point,window,process,area,"禁止",null,locate))==null&&!IsWindowVisible(window),
       "sensitive point rejected and hidden throughout");
     target=IntPtr.Zero;pid=0;view=null;
   }
 }
 public static void CheckFieldWrites(string xaml){
   CheckFillPreview();
   TransferGuardChecks();
   var a=new IntPtr(713);var b=new IntPtr(714);
   int token=++seq,attempts=0;
   foreach(long returned in new long[]{10999,11000,11001}){
     long now=0;
     bool accepted=false;
     try{
       accepted=WriteField(a,token,true,current=>{now=returned;return true;},11000,()=>now).GetAwaiter().GetResult();
     }catch(TimeoutException){if(returned<11000)throw;}
     Assert(accepted==(returned<11000),"write return before timer callback ms="+returned);
   }
   Func<Func<bool>,bool> count=valid=>{if(!valid())throw new OperationCanceledException();attempts++;return true;};
   try{WriteField(a,token,false,count).GetAwaiter().GetResult();throw new Exception("confirmation bypassed");}
   catch(InvalidOperationException e){if(!e.Message.Contains("确认"))throw;}
   try{WriteField(a,token-1,true,count).GetAwaiter().GetResult();throw new Exception("old token accepted");}
   catch(OperationCanceledException){}
   Assert(attempts==0,"unconfirmed and stale writes never started");
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     var active=WriteField(a,token,true,valid=>{
       if(!valid())throw new OperationCanceledException();
       entered.Set();
       if(!release.Wait(5000))throw new TimeoutException("provider not released");
       return valid();
     });
     try{
       if(!entered.Wait(3000))throw new Exception("provider did not start");
       token=++seq;
       try{WriteField(a,token,true,count).GetAwaiter().GetResult();throw new Exception("overlap after stop");}
       catch(InvalidOperationException e){if(!e.Message.Contains("尚未返回"))throw;}
       Assert(attempts==0&&!active.IsCompleted,"stop invalidated token without unlocking a blocked provider");
       Assert(WriteField(b,token,true,count).GetAwaiter().GetResult()&&attempts==1,"different window stayed usable");
     }finally{release.Set();}
     Assert(!active.GetAwaiter().GetResult()&&WriteField(a,token,true,count).GetAwaiter().GetResult()&&attempts==2,
       "old worker discarded, fresh confirmation accepted after return");
   }
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     bool late=false;
     var slow=WriteField(a,token,true,valid=>{
       entered.Set();
       if(!release.Wait(5000))throw new TimeoutException("release stalled");
       late=valid();throw new IOException("simulated late provider exception");
     },450);
     try{
       if(!entered.Wait(3000))throw new Exception("slow provider did not start");
       try{slow.GetAwaiter().GetResult();throw new Exception("no deadline");}
       catch(TimeoutException){}
       try{WriteField(a,token,true,count).GetAwaiter().GetResult();throw new Exception("overlap after timeout");}
       catch(InvalidOperationException e){if(!e.Message.Contains("尚未返回"))throw;}
       Assert(attempts==2,"timed-out worker still owns destination, no queued retry");
     }finally{release.Set();}
     if(!SpinWait.SpinUntil(()=>{lock(activeWindowActions)return !activeWindowActions.Contains(a);},3000))
       throw new Exception("late provider did not unlock");
     Assert(!late&&WriteField(a,token,true,count).GetAwaiter().GetResult()&&attempts==3,
       "deadline vetoed late send, provider failure released the window");
   }
   try{WriteField(a,token,true,valid=>{throw new IOException("simulated write failure");}).GetAwaiter().GetResult();}
   catch(IOException){}
   Assert(WriteField(a,token,true,count).GetAwaiter().GetResult()&&attempts==4&&activeWindowActions.Count==0,
     "ordinary provider exception released the window");
   CheckFillReadback(xaml);
 }
 static void CheckWordCopy(){
   const string link="https://example.org/info?q=1&amp;b=2";
   const string frame="<pkg:package xmlns:pkg='http://schemas.microsoft.com/office/2006/xmlPackage' "+
     "xmlns:r='http://schemas.openxmlformats.org/officeDocument/2006/relationships' "+
     "xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'>"+
     "<pkg:part pkg:name='/word/_rels/document.xml.rels'><pkg:xmlData><Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'>"+
     "<Relationship Id='h2' TargetMode='External' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink' Target='"+link+"'/>"+
     "</Relationships></pkg:xmlData></pkg:part>"+
     "<pkg:part pkg:name='/word/document.xml'><pkg:xmlData><w:document><w:body><w:p>{content}</w:p><w:sectPr/></w:body></w:document></pkg:xmlData></pkg:part>"+
     "<pkg:part pkg:name='/docProps/core.xml'><pkg:xmlData><private>文档作者</private></pkg:xmlData></pkg:part></pkg:package>";
   const string runs="<w:r><w:rPr><w:b/><w:i/></w:rPr><w:t>甲 &amp; 乙</w:t></w:r>"+
     "<w:hyperlink r:id='h2'><w:r><w:rPr><w:u w:val='single'/><w:strike/></w:rPr><w:t>查看</w:t></w:r></w:hyperlink>";
   const string prefix="<w:r><w:t>原文</w:t></w:r>";
   const string body="甲 & 乙查看";
   string raw=frame.Replace("{content}",runs);
   var piece=WordFragment.Read(raw,body);
   var clean=piece.Package();
   Assert(!clean.Contains("文档作者")&&clean.Contains(link)&&piece.Description.Contains("加粗")&&piece.Description.Contains("下划线")&&
     piece.Description.Contains("删除线")&&piece.Description.Contains("斜体")&&piece.Same(WordFragment.Read(clean,body)),
     "Word Flat OPC rebuilt with escaped text, four direct styles, web link and no author metadata");
   var repeated=WordFragment.Read(frame.Replace("{content}",runs+prefix+runs),body+"原文"+body);
   Assert(repeated.Description.Split(new[]{"链接「查看」 → "},StringSplitOptions.None).Length==3,
     "Word repeated URLs previewed separately across intervening text");
   foreach(var bad in new[]{raw.Replace(link,"file:///C:/a"),raw.Replace(link,"javascript:noop"),raw.Replace(link,"https://a@example.org/"),
     raw.Replace(link,"https://example.org/%0a"),raw.Replace("External","Internal"),raw.Replace("r:id='h2'","r:id='h3'"),
     raw.Replace("<w:b/>","<w:vanish/>"),raw.Replace("<w:b/>","<w:ins/>"),raw.Replace("<w:t>查看","<w:object/><w:t>查看"),
     raw.Replace("<w:r>","<w:r><w:instrText>RUN</w:instrText>"),raw.Replace("<w:p>","<w:tbl/><w:p>"),raw.Replace("甲","丙"),
     "<!DOCTYPE doc [<!ENTITY test 'x'>]>"+raw}){
     try{WordFragment.Read(bad,body);throw new Exception("unsafe Word fragment");}
     catch(InvalidDataException){}catch(System.Xml.XmlException){}
   }
   Assert(true,"Word 13 unsupported, unsafe link, hidden, field, object, DTD and mismatched text cases blocked");
   var from=new Shared{handle=new IntPtr(41),process=31,name="资料"};
   var to=new Shared{handle=new IntPtr(42),process=31,name="笔记"};
   var rect=new System.Windows.Rect(1,1,400,240);
   Func<WordFragment,WordCopy.State> origin=f=>new WordCopy.State(new IntPtr(51),rect,"a.docx",3,12,f);
   Func<WordFragment,WordCopy.State> dest=f=>new WordCopy.State(new IntPtr(52),rect,"b.docx",0,f.Text.Length+1,f);
   var initial=WordFragment.Read(frame.Replace("{content}",prefix),"原文");
   var after=WordFragment.Read(frame.Replace("{content}",prefix+runs),"原文"+body);
   var changed=WordFragment.Read(raw.Replace("<w:b/>",""),body);
   var relinked=WordFragment.Read(raw.Replace("example.org","example.net"),body);
   Func<SelectionPlan> create=()=>WordCopy.Plan(from,to,"",origin(piece),dest(initial));
   foreach(var cause in new[]{"normal","lateError","bold","href","old","stopped","race","lateHref","afterText","afterStyle","afterHref","afterStop"}){
     var plan=create();PrepareOutput(plan);
     int writes=0;
     bool live=cause!="stopped";
     var before=cause=="bold"?changed:cause=="href"?relinked:piece;
     var current=cause=="old"?after:initial;
     Action<WordCopy.State,string,Func<bool>,Action> insert=(prior,xml,valid,sent)=>{
       if(xml!=clean||!prior.fragment.Same(initial))throw new Exception("source package changed");
       if(cause=="lateHref")before=relinked;
       if(!valid())throw new OperationCanceledException();
       if(cause=="race")live=false;
       sent();writes++;
       if(cause!="afterText")current=cause=="afterStyle"?initial.Append(changed):cause=="afterHref"?initial.Append(relinked):after;
       if(cause=="afterStop")live=false;
       if(cause=="lateError")throw new IOException("late");
     };
     Func<bool> apply=()=>plan.rich.Apply(plan,()=>live,()=>origin(before),()=>dest(current),insert);
     bool ok=false;
     try{ok=apply();}catch(OperationCanceledException){}
     if(ok!=(cause=="normal"||cause=="lateError")||writes!=((ok||cause.StartsWith("after"))?1:0))throw new Exception("Word commit guard "+cause);
     if(writes>0){
       try{apply();throw new Exception("Word repeated");}catch(OperationCanceledException){}
       if(writes!=1)throw new Exception("Word retry");
     }
   }
   Assert(true,"Word 12 cases including link change during target review, late error, single dispatch and cancellation");
   var oldTask=task;var restricted=pinned;
   try{
     pinned=false;input.Clear();busy=true;paused=false;seq++;
     Func<string,Shared> resolve=label=>label=="资料"?from:label=="笔记"?to:null;
     foreach(var bad in new[]{"把资料里选中的文字复制到笔记，保留格式然后发送","把资料里选中的文字追加到笔记的密码，保留格式",
       "不要把资料里选中的文字写入笔记，保留格式","把资料里选中的文字写入笔记，保留格式再保存"}){
       task=bad;
       try{BindSelectionBatch(resolve);throw new Exception("unsafe Word request");}catch(FormatException){}
     }
     foreach(var request in new[]{"把资料里选中的文字复制到「笔记」里，保留链接和加粗","把资料里选中的文字保留格式追加到笔记","把资料里这段复制到笔记，保留格式",
       "把资料里选定的内容追加到『笔记』里，保留富文本格式","把资料里这些话追加到笔记，保留样式"}){
       task=request;batch=null;pending=null;selection=null;
       if(!WordCopy.Intent(task)||!SelectionRequest(task))throw new Exception("Word route");
       WaitFileRead(()=>PreviewSelection(seq,resolve,(a,b,l)=>create()));
       if(batch==null||!batch.rich||!batch.displayed()||!selection.append||selection.output!="原文"+body||
          !status.Text.Contains("https://example.org/info?q=1&b=2")||!status.Text.Contains("加粗")||
          !Object.Equals(Btn("approve").Content,"确认追加")||bar.IsVisible)throw new Exception("Word preview "+status.Text);
       Confirm();
       if(!batch.displayed()||selection.dispatched)throw new Exception("Word auto approval");
       selection.rich=WordCopy.Plan(from,to,"",origin(changed),dest(initial)).rich;
       if(batch.displayed())throw new Exception("Word format replacement reused approval");
     }
     Assert(true,"Word hidden manual previews, literal link destination, append only, changed formatting revoked approval, no Office started");
   }finally{batch=null;pending=null;selection=null;busy=paused=false;Panel("controls",false);task=oldTask;pinned=restricted;}
 }
 static void CheckBatchProgress(){
   foreach(string mode in new[]{"failure","paused","sent","return","complete","edited"})
   foreach(bool same in new[]{false,true}){
     busy=true;paused=false;pending=null;selection=null;afterTransfer=false;
     var owner=batch=new SelectionBatch();
     owner.plans.Add(new SelectionPlan{old="原有",output=same?"原有":"新增",dispatched=!same});
     owner.plans.Add(new SelectionPlan{old="第二原值",output="第二追加",append=true});
     owner.next=1;
     bool navigation=mode=="return"||mode=="complete";
     if(navigation){
       owner.next=2;owner.navigation=new[]{"切换到邮件"};
       owner.destination=new Shared{handle=new IntPtr(123),process=11,name="邮件"};
       owner.editable=()=>true;owner.displayed=()=>true;
       StartWrittenNavigation();
       if(owner.editable!=null||owner.displayed!=null||owner.plans.Count!=0||!afterTransfer)
         throw new Exception("write state retained");
       if(mode=="complete")FinishLeg("已切换");else Stop(false);
     }else if(mode=="sent"){
       selection=owner.plans[1];selection.started=selection.dispatched=true;Stop(false);
     }else if(mode=="paused"){
       Pause();Stop(false);
     }else if(mode=="edited"){
       RecordInputChange();AdvanceTransfer();
     }else End("本处改口未通过核对，未填写当前目标");
     string saved=status.Text;
     bool finished=mode=="complete";
     int count=navigation||mode=="edited"?2:1;
     if(busy||batch!=null||afterTransfer||NeedsResultCheck()==finished||bar.IsVisible||
        saved.Contains("原有")||saved.Contains("第二追加")||saved.Contains("第二原值")||
        !finished&&(!saved.Contains("已核对 "+count+" / 2 处，已写入 "+(count-(same?1:0))+" 处")||
           same!=saved.Contains("内容相同")||mode=="sent"&&!saved.Contains("可能已发出")))
       throw new Exception("batch progress "+mode+" "+saved);
     if(!finished){
       Stop(false);RejectVoiceInput("请重说");
       if(!NeedsResultCheck()||status.Text!=saved)throw new Exception("lost batch progress "+mode);
     }
     busy=true;End("新任务");
     if(NeedsResultCheck()||status.Text!="新任务")throw new Exception("stale batch progress");
   }
   leg=0;route=new string[0];
   Assert(true,"12 batch progress cases: interrupted, paused, dispatched, return, success, edited, including identical values");
 }
 static void CheckTransferRecovery(){
   var source=new Shared{handle=new IntPtr(750),process=130,name="来源"};
   var one=new Shared{handle=new IntPtr(751),process=131,name="笔记"};
   var two=new Shared{handle=new IntPtr(752),process=132,name="邮件"};
   task="把来源里选中的文字填到笔记的正文然后追加到邮件的备注";
   foreach(var cause in new[]{"busy","timeout","rejected","other","moved","stopped","input","started","sent","expired"}){
     busy=true;paused=false;selection=null;pending=null;batch=null;seq++;
     bool moved=false;
     Func<string,Shared> resolve=s=>s=="来源"?source:s=="笔记"?one:moved?null:two;
     try{
       WaitFileRead(()=>PreviewSelection(seq,resolve,(a,b,label)=>new SelectionPlan{
         from=a,to=b,label=label,text="新内容",old="旧值",source=new Item{name="正文",kind="Document"},
         field=new Item{name=label,kind="Edit"},sourceId=new[]{1},fieldId=new[]{2}}));
       var completed=selection;AdvanceTransfer();
       var plan=selection;var original=batch.displayed;
       pending=null;batch.review=null;int token=++seq;
       var intact=plan.Freeze();
       Exception fault=new System.Runtime.InteropServices.COMException("busy",
         cause=="rejected"?unchecked((int)0x80010001):unchecked((int)0x8001010A));
       if(cause=="timeout")fault=new TimeoutException();
       if(cause=="other")fault=new InvalidOperationException();
       if(cause=="moved")moved=true;
       if(cause=="stopped")seq++;
       if(cause=="input")RecordInputChange();
       if(cause=="started")plan.started=true;
       if(cause=="sent")plan.dispatched=true;
       bool offered=ReviewBusySelection(fault,batch,plan,token,()=>cause!="expired"&&intact());
       if(offered!=(cause=="busy"||cause=="timeout"||cause=="rejected")||original()||
          batch.next!=1||batch.plans[0]!=completed||selection!=plan||completed.dispatched)
         throw new Exception("preflight recovery "+cause);
       if(offered){
         Confirm();
         if(!batch.displayed()||!status.Text.Contains("本处未写入")||plan.started||plan.dispatched||
            plan.output!="旧值新内容"||bar.IsVisible)throw new Exception("manual recovery "+cause);
         pending=null;batch.review=null;
         if(ReviewBusySelection(fault,batch,plan,token,()=>true))throw new Exception("repeated recovery");
       }else if(pending!=null)throw new Exception("stale recovery");
     }finally{batch=null;pending=null;selection=null;busy=paused=false;Panel("controls",false);}
   }
   Assert(true,"Transfer preflight recovery 10 cases, second step retained, fresh manual approval once, no replay");
   foreach(var cause in new[]{"fast","late","changed","missing","lost","stuck","same"}){
     int reads=0;
     bool result=Task.Run(()=>VerifyWrittenValue("旧值",cause=="same"?"旧值":"新值",()=>{
       reads++;
       if(cause=="missing")return null;
       if(cause=="changed"||cause=="same")return "其他";
       return cause=="fast"||cause=="late"&&reads==4?"新值":"旧值";
     },()=>cause!="lost")).GetAwaiter().GetResult();
     if(result!=(cause=="fast"||cause=="late")||reads!=(cause=="late"||cause=="stuck"?4:1))
       throw new Exception("readback count "+cause+" "+reads);
   }
   Assert(true,"Written value 7 cases, immediate success, late success, bounded reads, no polling after changed text or cancellation");
 }
 static void CheckTransferCorrections(){
   var initialQuery=new DraftQuery();
   var revised=initialQuery.Revise("这一处改为填到笔记的正文，再换成追加到计划的摘要，不对改为替换，再改成另起一行追加");
   Assert(revised!=null&&revised.window=="计划"&&revised.field=="摘要"&&revised.newLine&&revised.append&&
     initialQuery.window==null&&!initialQuery.append,"Four preview revisions keep final destination and mode without mutating original");
   foreach(var bad in new[]{"改为追加再改成","这处改成再改为追加","改成发送再改为追加","改成追加再改成删除再改为替换",
     "改成填到笔记的密码再改成追加","改为追加再改成替换再改成追加再改为替换再改为追加",
     "改为填到「测试再改为追加」的正文","改为追加再改成停止","改为追加再改为替换然后发送"}){
     if(initialQuery.Revise(bad)!=null)throw new Exception("unsafe chained revision "+bad);
   }
   Assert(true,"Nine unsafe, quoted, empty or excessive preview revision chains rejected");
   var from=new Shared{handle=new IntPtr(740),process=120,name="来源"};
   var first=new Shared{handle=new IntPtr(741),process=121,name="笔记"};
   var second=new Shared{handle=new IntPtr(742),process=122,name="邮件"};
   var lastTarget=new Shared{handle=new IntPtr(743),process=123,name="计划"};
   Func<string,Shared> resolve=s=>s=="来源"?from:s=="笔记"?first:s=="邮件"?second:s=="计划"?lastTarget:null;
   System.Windows.Controls.TextChangedEventHandler track=(s,e)=>{
     RecordInputChange();
     if(input.Text.Length>0&&busy&&!paused)Pause("正在输入新指令");
   };
   input.TextChanged+=track;
   var context=SynchronizationContext.Current;
   try{
     SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(bar.Dispatcher));
     foreach(var cause in new[]{"cell","cellAppend","typed","spoken","paused","redirect","middle","dependent","duplicate","drift","unsafe","undo","navigation","stop","scope",
       "split","splitLate","splitEmpty","splitUnsafe","splitUncertain","splitConflict","splitExpired","splitStop","splitRedirect","splitLong","splitMute","splitQueued"}){
       using(var engine=Offline.PreviewOnlyEngine()){
         int tick=Int32.MaxValue-80;
         engine.ReadWindow=w=>null;WireVoice(engine,ticks:()=>tick);
         busy=true;paused=false;selection=null;pending=null;batch=null;seq++;
         task="把来源里选中的文字填到笔记的正文然后把它填到邮件的备注"+(cause=="navigation"?"然后切换到邮件":
           cause=="middle"?"然后追加到笔记的摘要":cause=="dependent"?"然后追加到同一个窗口的摘要":"");
         if(cause.StartsWith("cell"))task=task.Replace("邮件的备注","邮件的第2行第4列");
         int initial=cause=="middle"||cause=="dependent"?3:2;
         int reads=0;
         Func<Shared,Shared,string,SelectionPlan> read=(a,b,label)=>{
           reads++;
           if(cause=="stop"&&reads==3)bar.Dispatcher.Invoke(new Action(()=>Stop(false)));
           if(cause=="scope"&&reads==3)bar.Dispatcher.Invoke(new Action(()=>shared.Add(lastTarget)));
           return new SelectionPlan{from=a,to=b,label=label,text=cause=="drift"&&reads==3?"已变":"原选区",old="旧值",
             source=new Item{name="正文",kind="Document"},field=new Item{name=label,kind="Edit"},sourceId=new[]{1},fieldId=new[]{label=="摘要"?3:2}};
         };
         WaitFileRead(()=>PreviewSelection(seq,resolve,read));
         var completed=selection;
         AdvanceTransfer();
         if(cause=="paused")Pause();
         var before=selection;var oldApproval=batch.displayed;
         var gesture=new ReviewGesture(Btn("approve"),()=>Confirm(true));gesture.Begin(PressKey.None);
         bool redirect=cause=="redirect"||cause=="middle"||cause=="navigation"||cause=="dependent"||cause=="splitRedirect";
         string command=cause=="cell"?"改成第三行第四列":cause=="unsafe"?"改成追加然后发送":cause=="duplicate"?"改成填到笔记的正文":
           redirect?"不对改成追加到计划的摘要":"改为另起一行追加";
         if(cause=="typed"||cause=="paused")command="这处改为替换，再改成另起一行追加";
         if(cause.StartsWith("split")){
           engine.Transcript("这处改为",true,engine.Revision);
           Confirm(true);LayoutPump(20);
           if(batch==null||!batch.review.awaitingTail||oldApproval()||reads!=initial)throw new Exception("split prefix "+cause);
           WatchWriteTail();
           if(!Shown("live")||!((System.Windows.Controls.TextBlock)bar.FindName("transcript")).Text.Contains("接着说"))
             throw new Exception("no correction cue");
           if(cause=="splitMute")CloseMicrophone();
           else if(cause=="splitExpired"){
             batch.review.markerAt=unchecked(Environment.TickCount-8100);WatchWriteTail();
           }else{
             tick=unchecked(tick+(cause=="splitLate"?1501:350));
             engine.SimulateBoundary();
             if(cause=="splitLong")tick=unchecked(tick+8000);
             if(cause=="splitConflict")engine.Transcript("替换",false,engine.Revision);
             string tail=redirect?"追加到计划的摘要":cause=="splitEmpty"?"":cause=="splitUnsafe"?"追加然后发送":
               cause=="splitStop"?"停止":"另起一行追加";
             if(cause=="splitUncertain")engine.Uncertain(tail,engine.Revision);
             else engine.Transcript(tail,true,engine.Revision);
             if(cause=="splitQueued")batch.review.markerAt=unchecked(Environment.TickCount-8100);
           }
         }else if(cause=="spoken"||cause=="paused"){
           engine.Transcript(cause=="paused"?"这处改为替换":"改",false,engine.Revision);Confirm(true);
           if(batch==null||!batch.review.changing||oldApproval())throw new Exception("selection partial");
           engine.Transcript(command,true,engine.Revision);
         }else{
           if(cause=="undo"){input.Text="无关";input.Clear();}
           input.Text=cause=="typed"?"这":"改";Confirm(true);input.Text=command;Submit();
         }
         for(int i=0;i<300&&busy&&selection==before;i++)LayoutPump(10);
         gesture.Release(PressKey.None);gesture.Invoke();Confirm();
         bool success=cause=="cell"||cause=="typed"||cause=="spoken"||cause=="paused"||cause=="redirect"||cause=="middle"||
           cause=="split"||cause=="splitRedirect";
         if(!success&&cause.StartsWith("split")&&reads!=initial)throw new Exception("unexpected read "+cause);
         if(cause.StartsWith("split")&&Shown("live"))throw new Exception("unretired correction caption "+cause);
         if(oldApproval()||before.dispatched||completed.dispatched||busy!=success||bar.IsVisible)
           throw new Exception("transfer correction "+cause+" "+status.Text+" reads="+reads);
         if(success&&(paused||batch==null||batch.next!=1||batch.plans[0]!=completed||!batch.displayed()||reads!=initial+1||
            selection==before||selection.dispatched||!SameWindow(selection.to,redirect?lastTarget:second)||
            selection.output!=(cause=="cell"?"原选区":"旧值"+(redirect?"":Environment.NewLine)+"原选区")||
            cause=="cell"&&(selection.label!="第3行第4列"||!status.Text.Contains("原确认期限内"))))
           throw new Exception("transfer revised preview "+cause+" "+status.Text);
         if(cause=="middle"){
           AdvanceTransfer();
           if(batch.next!=2||!batch.displayed()||!SameWindow(selection.to,first)||selection.label!="摘要")
             throw new Exception("redirect changed next slot");
         }
         if(cause=="scope")shared.Remove(lastTarget);
         if(!success&&batch!=null)throw new Exception("stale transfer "+cause);
         Stop(false);Mute();input.Clear();
       }
     }
     Assert(true,"Transfer cell correction rebinds coordinates within original deadline and rejects append");
     Assert(true,"Transfer corrections 13 cases: typing pause, spoken, paused, redirect, middle, dependent, duplicate, drift, unsafe, undo, navigation, stop and scope without replay");
     Assert(true,"Split transfer corrections 12 cases: mode and redirect across tick wrap, late, empty, unsafe, uncertain, conflict, expired, stop, long tail, mute and queued expiry, caption retired");
   }finally{input.TextChanged-=track;SynchronizationContext.SetSynchronizationContext(context);}
 }
 static void CheckTransferReferences(){
   const string first="把来源里选中的文字填到「笔记」的正文";
   const string command=first+"然后再把它追加到同一个窗口的摘要然后把这段文字填到邮件的正文"+
     "然后将它另起一行追加到第一个目标窗口的备注";
   var origin=new Shared{handle=new IntPtr(730),process=110,name="来源"};
   var notes=new Shared{handle=new IntPtr(731),process=111,name="笔记"};
   var mail=new Shared{handle=new IntPtr(732),process=112,name="邮件"};
   var literal=new Shared{handle=new IntPtr(733),process=113,name="同一个窗口"};
   Func<string,Shared> resolve=s=>s=="来源"?origin:s=="笔记"?notes:s=="邮件"?mail:s=="同一个窗口"?literal:null;
   foreach(var name in new[]{"第一个目标窗口","第2个目标窗口","刚才填写的窗口","最后一个目标窗口"}){
     task=command+"然后切换到"+name+"然后打开帮助";
     var plan=BindSelectionBatch(resolve);
     var expected=name=="第2个目标窗口"?mail:notes;
     if(!SameWindow(plan.destination,expected)||WindowLabel(plan.navigation[0])!=expected.name||
        plan.navigation[1]!="打开帮助"||plan.plans.Count!=4)throw new Exception("transfer reference "+name);
   }
   task=first+"然后把它填到「同一个窗口」的摘要然后追加到刚填的窗口的备注";
   var quoted=BindSelectionBatch(resolve);
   Assert(quoted.plans.Skip(1).All(p=>SameWindow(p.to,literal))&&quoted.plans.Last().label=="备注",
     "Transfer references keep quoted titles literal, distinct window numbering and last written navigation");
   foreach(var bad in new[]{first.Replace("「笔记」","同一个窗口"),first+"然后填到第二个目标窗口的摘要",
     first+"然后切换到第三个目标窗口",first+"然后切换到第十个目标窗口"}){
     task=bad;
     FileRefusal(()=>BindSelectionBatch(resolve),"没有对应","transfer missing reference");
   }
   const string toCell="把来源里选中的文字填到笔记的第二行第三列";
   foreach(var bad in new[]{toCell.Replace("填到","追加到"),toCell.Replace("第三列","第0列"),
     toCell.Replace("第三列",""),toCell.Replace("的第二行第三列","的A1"),toCell.Replace("二行","2 3行"),
     toCell+"然后把它填到同一个窗口的第2行第3列"}){
     task=bad;
     FileRefusal(()=>BindSelectionBatch(resolve),"单元格","transfer rejected unsafe or duplicate cell");
   }
   task=toCell+"然后把它填到同一个窗口的第2行第4列";
   busy=true;paused=false;selection=null;pending=null;batch=null;seq++;
   try{
     WaitFileRead(()=>PreviewSelection(seq,resolve,(a,b,label)=>new SelectionPlan{
       from=a,to=b,label=label,text="同一选区",old="",source=new Item{name="正文",kind="Document"},
       field=new Item{name=label,kind="Edit"},sourceId=new[]{1},fieldId=new[]{2,TableQuery.Parse(label).column}}));
     for(int i=0;i<2;i++){
       if(i>0)AdvanceTransfer();
       if(batch.next!=i||!batch.displayed()||selection.label!="第2行第"+(i+3)+"列"||
          !status.Text.Contains(selection.label)||!status.Text.Contains("自动保存")||selection.output!="同一选区"||
          selection.dispatched||!SameWindow(selection.to,notes))
         throw new Exception("transfer grid preview "+i);
     }
     var revised=new SelectionPlan();
     selection.reviewAgain=true;
     revised.InheritReview(selection);
     Assert(!revised.BeginReview()&&revised.InReview()&&revised.reviewAgain&&!bar.IsVisible,
       "Transfer cell previews resolve same window, distinct coordinates and preserve retry budget and original deadline");
   }finally{batch=null;pending=null;selection=null;busy=paused=false;Panel("controls",false);}
   task=command;
   int hits=0;
   FileRefusal(()=>BindSelectionBatch(s=>s=="笔记"&&++hits==2?literal:resolve(s)),"目标已变化","transfer changed referent");
   busy=true;paused=false;selection=null;pending=null;batch=null;seq++;
   try{
     WaitFileRead(()=>PreviewSelection(seq,resolve,(a,b,label)=>new SelectionPlan{
       from=a,to=b,label=label,text="同一选区",old="旧值",source=new Item{name="正文",kind="Document"},
       field=new Item{name=label,kind="Edit"},sourceId=new[]{1},fieldId=new[]{label=="正文"?2:label=="摘要"?3:4}}));
     for(int i=0;i<4;i++){
       if(i>0)AdvanceTransfer();
       if(batch.next!=i||!batch.displayed()||selection.dispatched||!SameWindow(selection.to,i==2?mail:notes)||
          selection.output!=(i==1?"旧值":i==3?"旧值"+Environment.NewLine:"")+"同一选区")
         throw new Exception("transfer reference preview "+i);
     }
     notes=CopyWindow(notes);notes.handle=new IntPtr(734);
     Assert(!batch.displayed()&&!bar.IsVisible,"Transfer references four hidden previews, same source, distinct fields, replacement revoked last approval");
   }finally{batch=null;pending=null;selection=null;busy=paused=false;Panel("controls",false);}
 }
 static void CheckTransferBatchWindows(){
   CheckWordCopy();
   const string command="把来源里选中的文字填到笔记的正文，然后再另起一行追加到邮件的备注";
   var saved=task;var savedScope=pinned;
   pinned=false;input.Clear();
   CheckTransferReferences();
   CheckTransferRecovery();
   CheckBatchProgress();
   CheckTransferCorrections();
   foreach(var suffix in new[]{"然后","接着，","之后再","并且","再帮我","然后接着填到报告"}){
     try{TransferParts(command+suffix);throw new Exception("incomplete transfer accepted "+suffix);}
     catch(FormatException){}
   }
   Assert(TransferParts(command+"然后，切换到邮件").Length==3,"six unfinished transfers rejected, punctuation still supported");
   foreach(var cause in new[]{"valid","replacement","source","duplicate","pause","changed","late","ambiguous","missing","repeated"}){
     var origin=new Shared{handle=new IntPtr(720),process=100,name="来源"};
     var first=new Shared{handle=new IntPtr(721),process=101,name="笔记"};
     var second=new Shared{handle=new IntPtr(722),process=102,name="邮件"};
     var other=CopyWindow(second);other.handle=new IntPtr(723);
     bool duplicate=false,resolved=false;
     int reads=0;
     task=cause=="repeated"?"把来源里选中的文字填到笔记的正文然后追加到笔记的正文":command;
     busy=true;paused=false;selection=null;pending=null;batch=null;seq++;
     Func<string,Shared> resolve=name=>{
       if(name=="来源")return origin;
       if(name=="笔记")return first;
       if(name!="邮件")throw new Exception("unexpected name "+name);
       resolved=true;
       if(duplicate)throw new InvalidOperationException("ambiguous");
       return cause=="missing"?null:second;
     };
     Func<Shared,Shared,string,SelectionPlan> read=(from,to,label)=>{
       reads++;
       if(!resolved&&cause!="repeated")throw new Exception("read before destination resolution");
       if(reads==1){
         if(cause=="replacement")second=other;
         if(cause=="source")origin.name="来源变更";
         if(cause=="duplicate")duplicate=true;
       }
       if(cause=="pause"&&reads==1||cause=="changed"&&reads==2)
         bar.Dispatcher.Invoke(new Action(()=>Pause()));
       return new SelectionPlan{from=from,to=to,label=label,text="新段落",old=cause=="changed"&&reads>2?"变化":"原文",
         source=new Item{name="正文",kind="Document"},field=new Item{name=label,kind="Edit"},
         sourceId=new[]{10},fieldId=new[]{11}};
     };
     Action prepare=()=>WaitFileRead(()=>PreviewSelection(seq,resolve,read));
     try{
       if(cause=="pause"||cause=="changed"){
         try{prepare();}catch(OperationCanceledException){}
         if(!paused||batch==null||!batch.preparing||pending!=null)throw new Exception("lost paused selection");
         if(cause=="pause")second=other;
         paused=false;seq++;
       }
       if(cause=="valid"||cause=="late"||cause=="ambiguous"){
         prepare();
         if(reads!=2||batch.preparing||!batch.displayed())throw new Exception("missing multi-target preview");
         AdvanceTransfer();
         if(batch.next!=1||!batch.displayed()||selection.output!="原文"+Environment.NewLine+"新段落")
           throw new Exception("missing second approval");
         if(cause=="late")second=other;
         if(cause=="ambiguous")duplicate=true;
         Assert(batch.displayed()==(cause=="valid")&&!bar.IsVisible,"second approval bound "+cause);
       }else{
         var error=cause=="missing"?"未找到":cause=="repeated"?"重复":cause=="changed"?"暂停期间":"已变化";
         FileRefusal(prepare,error,"bound selection batch "+cause);
         int expected=cause=="missing"?0:cause=="repeated"?2:cause=="changed"?3:1;
         if(reads!=expected||pending!=null||selection!=null)throw new Exception("extra selection read "+cause+" "+reads);
       }
     }finally{batch=null;pending=null;selection=null;busy=paused=false;Panel("controls",false);}
   }
   task=saved;pinned=savedScope;
 }
 static void CheckSelectionApproval(){
   CheckTransferBatchWindows();
   var savedTask=task;
   var from=new Shared{handle=new IntPtr(707),process=10,name="来源"};
   var to=new Shared{handle=new IntPtr(708),process=11,name="目标"};
   var full=new string('甲',95)+"乙";
   Func<SelectionPlan> make=()=>new SelectionPlan{
     from=CopyWindow(from),to=CopyWindow(to),text="星河",old="旧值",output="星河",
     source=new Item{name="正文",kind="Document"},field=new Item{name="甲",originalName=full,kind="Edit"},
     sourceId=new[]{1},fieldId=new[]{2}
   };
   var correct=make();
   Assert(SameTransfer(correct,make())&&!correct.AlreadyMatches,"matching source and target require a write");
   foreach(var cause in new[]{"from","to","source","field","old","text","id","runtime","role","provider"}){
     var other=make();
     if(cause=="from")other.from.handle=to.handle;
     if(cause=="to")other.to.process++;
     if(cause=="source")other.sourceId=null;
     if(cause=="field")other.fieldId=new int[0];
     if(cause=="old")other.old+="x";
     if(cause=="text")other.text+="x";
     if(cause=="id")other.sourceId[0]++;
     if(cause=="runtime")other.fieldId[0]++;
     if(cause=="role")other.field.kind="Document";
     if(cause=="provider")other.targetNote=new ClassicNote();
     Assert(!SameTransfer(correct,other),"transfer rejected changed "+cause);
   }
   try{ReadSourceFields(correct,null);throw new Exception("partial source accepted");}
   catch(Exception ex){if(!ex.Message.Contains("完整核对"))throw;}
   Assert(ReviewableSelection(new string('字',4096))&&ReviewableSelection("行一\r\n行二\t好")&&
     !ReviewableSelection("甲\0乙")&&!ReviewableSelection("甲\u202e乙")&&!ReviewableSelection(new string('字',4097)),
     "selection rejects incomplete scan and unsafe preview");
   var now=DateTime.UtcNow;int start=int.MaxValue-500;
   Assert(SelectionPlan.ReviewLive(start,unchecked(start+59999),now.AddSeconds(60),now)&&
     !SelectionPlan.ReviewLive(start,unchecked(start+60000),now.AddSeconds(60),now)&&
     !SelectionPlan.ReviewLive(start,start+1,now,now),"selection review expires on either clock across tick wrap");
   task="把选中的文字填到目标";shared.Add(from);shared.Add(to);
   foreach(var cause in new[]{"prompt","button","step","input","scope","removed","task","request","pending","sent","sequence","identical",
     "extra","fieldId","sourceId","label","old","output","selection","mode","shape","navigation"}){
     var plan=make();batch=new SelectionBatch();batch.plans.Add(plan);batch.plans.Add(make());
     if(cause=="identical")plan.old=plan.output;
     PresentTransfer();
     if(!batch.displayed()||!status.Text.Contains(full))throw new Exception("missing transfer review");
     if(cause=="extra")batch.plans.Add(make());
     if(cause=="fieldId")plan.fieldId[0]++;
     if(cause=="sourceId")plan.sourceId[0]++;
     if(cause=="label")plan.field.originalName+="改";
     if(cause=="old")plan.old="变化";
     if(cause=="output")plan.output="另一项";
     if(cause=="selection")plan.text="不同选区";
     if(cause=="mode")plan.append=true;
     if(cause=="shape")plan.source.rect=new System.Windows.Rect(1,2,3,4);
     if(cause=="navigation")batch.navigation=new[]{"切换到其他"};
     if(cause=="prompt")status.Text+="x";
     if(cause=="button")Btn("approve").Content="继续";
     if(cause=="step")batch.next++;
     if(cause=="input"){RecordInputChange();RecordInputChange();}
     if(cause=="scope")pinned=false;
     if(cause=="removed")shared.Remove(to);
     if(cause=="task")task+="x";
     if(cause=="request")requestGeneration++;
     if(cause=="pending")pending=new Reply{action="selection",seq=seq};
     if(cause=="sent")plan.dispatched=true;
     if(cause=="sequence")seq++;
     if(cause=="identical")Assert(plan.AlreadyMatches&&Object.Equals(Btn("approve").Content,"仅核对"),"identical content readback only");
     else Assert(!batch.displayed(),"selection approval blocked "+cause);
     pinned=true;if(!shared.Contains(to))shared.Add(to);
   }
   shared.Remove(from);shared.Remove(to);batch=null;selection=null;pending=null;task=savedTask;Panel("controls",false);
 }
 static void CheckRangeApproval(){
   var prior=browserHost;
   var oldTarget=target;int oldPid=pid;
   var source=new Shared{handle=new IntPtr(192),process=83,name="本机测试"};
   try{
     foreach(string cause in new[]{"valid","identity","label","bounds","value","min","max","process","handle",
        "missing","substitute","percent","edit","newSequence","newPreview","providerError"}){
       pinned=false;busy=true;paused=false;target=source.handle;pid=source.process;
       task="测试刻度调到75%";status.Text="确认调节";Panel("controls",true);
       var range=new SliderRange{window=target,process=pid,runtime=new[]{8,42},min=10,max=90,value=30,
         label="测试刻度",bounds=new System.Windows.Rect(-80,100,200,40)};
       var reply=pending=new Reply{action="range",id=4,text="75%",previewRange=range};
       var replacement=new Reply{action="range",text="90%"};
       int probes=0;
       browserHost=new BrowserHost{front=()=>{
         if(++probes==2){
           if(cause=="identity")range.runtime[1]++;
           if(cause=="label")range.label+="x";
           if(cause=="bounds")range.bounds.Offset(1,0);
           if(cause=="value")range.value++;
           if(cause=="min")range.min--;
           if(cause=="max")range.max++;
           if(cause=="process")range.process++;
           if(cause=="handle")range.window=new IntPtr(193);
           if(cause=="missing")reply.previewRange=null;
           if(cause=="substitute")reply.previewRange=range.Snapshot();
           if(cause=="percent")reply.text="90%";
           if(cause=="edit")RecordInputChange();
           if(cause=="newSequence"||cause=="newPreview"){
             if(cause=="newSequence")seq++;
             pending=replacement;status.Text="新任务";
           }
           if(cause=="providerError")throw new InvalidOperationException("lost observation");
         }
         return CopyWindow(source);
       }};
       reply.observed=new Observation();
       reply.validControl=BindControlApproval(reply,status.Text);
       if(CheckPendingControl(reply,true)!=(cause=="valid")||probes!=2)
         throw new Exception("slider approval "+cause);
       if(cause=="newSequence"||cause=="newPreview"){
         if(pending!=replacement||status.Text!="新任务"||!busy)throw new Exception("new preview consumed");
       }else if(cause!="valid"&&(busy||pending!=null))throw new Exception("old preview retained "+cause);
     }
     Console.WriteLine("PASS slider confirmation 16 observation cases, updated previews untouched");
   }finally{
     browserHost=prior;target=oldTarget;pid=oldPid;pinned=true;pending=null;busy=false;Panel("controls",false);
   }
 }
 static void CheckFillReadback(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;
   CheckRangeApproval();
   foreach(string change in new[]{"none","undo","text","mode","binding","identity","prompt","task","request","scope","sequence","voice"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       listener=engine;task="填写备注";status.Text="本次替换";view=new View();
       var preview=new FillPreview{window=target,process=pid,area=view.area,output="示例",old="旧值",runtime=new[]{17,33}};
       var reply=pending=new Reply{action="fill",text=preview.output,previewFill=preview};
       var check=BindControlApproval(reply,status.Text);
       if(!check()||!preview.Current(unchecked(preview.started+59999))||preview.Current(unchecked(preview.started+60000)))
         throw new Exception("missing fresh approval or deadline");
       if(change=="undo"){RecordInputChange();RecordInputChange();}
       if(change=="text")reply.text+="x";
       if(change=="mode")reply.editMode="append";
       if(change=="binding")reply.previewFill=preview.Snapshot();
       if(change=="identity")preview.runtime[1]++;
       if(change=="prompt")status.Text+="x";
       if(change=="task")task+="x";
       if(change=="request")requestGeneration++;
       if(change=="scope")pinned=false;
       if(change=="sequence")seq++;
       if(change=="voice")engine.HeardInput();
       Assert(check()==(change=="none"),"ordinary fill preview binding "+change);
       pending=null;listener=null;pinned=true;
     }
   }
   CheckSelectionApproval();
   Action start=()=>{
     busy=true;paused=false;confirmingWrite=true;steps.Clear();
     route=new[]{"填写备注","打开帮助"};leg=0;status.Text="等待核对";
   };
   start();
   var old=new TaskCompletionSource<bool>();
   var oldResult=FinishFill(old.Task,++seq,"fill 备注 旧文本");
   Pause();int held=seq;Confirm();
   Assert(seq==held&&paused&&busy&&CheckingWrite&&!Shown("controls"),"resume blocked while confirming readback");
   old.SetResult(true);LayoutPump(30);
   Assert(oldResult.IsCompleted&&!oldResult.Result&&busy&&paused&&Shown("controls")&&!CheckingWrite&&
     steps.Count==1&&leg==1&&CurrentTask()=="打开帮助","paused successful write recorded once and advanced to next step");
   Stop(false);
   start();
   old=new TaskCompletionSource<bool>();
   oldResult=FinishFill(old.Task,++seq,"fill 备注 旧文本");
   Stop(false);
   Assert(!busy&&!CheckingWrite&&status.Text.Contains("请核对目标"),"stop retained warning for unresolved write");
   start();
   var fresh=new TaskCompletionSource<bool>();
   int current=++seq;
   var freshResult=FinishFill(fresh.Task,current,"fill 备注 新文本");
   old.SetResult(true);LayoutPump(30);
   Assert(oldResult.IsCompleted&&!oldResult.Result&&busy&&!paused&&steps.Count==0&&leg==0&&
     waitingFill==current&&status.Text=="等待核对","late success did not unlock or advance a newer request");
   fresh.SetResult(true);LayoutPump(30);
   Assert(freshResult.IsCompleted&&freshResult.Result&&!CheckingWrite&&steps.Count==1&&steps[0]=="fill 备注 新文本",
     "normal readback recorded only the new write before returning to caller");
   Stop(false);
   start();
   task="填写备注";BeginRoute(task);
   var model=new TaskCompletionSource<bool>();
   var modelResult=FinishFill(model.Task,++seq,"fill 备注 新文本");
   Pause();model.SetResult(true);LayoutPump(30);
   Assert(modelResult.IsCompleted&&!modelResult.Result&&route.Length==0&&paused&&busy&&
     steps.Count==1&&steps[0]=="fill 备注 新文本"&&Shown("controls")&&!CheckingWrite,
     "paused model request kept verified step without starting another action");
   Stop(false);
   start();
   using(var engine=new Offline()){
     WireVoice(engine);
     input.Text="保留草稿";
     var sent=new TaskCompletionSource<bool>();
     var interrupted=FinishFill(sent.Task,++seq,"fill 备注 旧文本");
     engine.CaptureSignal(false);
     engine.Transcript("停止",true,engine.Revision);
     engine.SimulateBoundary();
     LayoutPump(75);
     sent.SetException(new IOException("late provider exception"));LayoutPump(30);
     Assert(interrupted.IsCompleted&&!interrupted.Result&&!busy&&!CheckingWrite&&!Shown("controls")&&
       input.Text=="保留草稿"&&status.Text.Contains("请核对目标")&&steps.Count==0,
       "voice stop across a boundary cleared pending fill and ignored its late fault");
     Mute();input.Clear();
   }
   start();
   var fault=new TaskCompletionSource<bool>();
   var failed=FinishFill(fault.Task,++seq,"fill 备注 失败");
   Pause();fault.SetException(new IOException("late provider failure"));LayoutPump(30);
   Assert(failed.IsCompleted&&!failed.Result&&!busy&&!CheckingWrite&&steps.Count==0&&leg==0&&
     status.Text.Contains("请检查目标")&&!bar.IsVisible,"unverified paused write stopped without replay or navigation");
   var warning=status.Text;
   RejectVoiceInput("需要重说");Stop(false);
   Assert(NeedsResultCheck()&&status.Text==warning,"failed paused fill warning survives rejected speech and stop");
   foreach(string mode in new[]{"stop","fault","paused","late","earlyPause","noop","transfer","timeout","success"}){
     start();
     var log=new StringWriter();var previousOut=Console.Out;
     try{
       Console.SetOut(log);
       if(mode=="transfer"||mode=="timeout"){
         selection=new SelectionPlan{started=true,dispatched=mode=="transfer"};
         UnverifiedSelection(selection,mode=="timeout");
       }else{
         var gate=new TaskCompletionSource<bool>();
         var receipt=new FillPreview();
         var done=FinishFill(gate.Task,++seq,"append 备注 示例",receipt);
         bool withheld=mode=="late"||mode=="earlyPause";
         if(!withheld&&!receipt.Take(mode!="noop"))throw new Exception("missing approval "+mode);
         if(mode=="stop"||mode=="late")Stop(false);
         if(mode=="paused"||mode=="earlyPause")Pause();
         if(withheld&&receipt.Take(true))throw new Exception("late dispatch after stop");
         if(mode=="success"||mode=="noop")gate.SetResult(true);
         else gate.SetException(new OperationCanceledException());
         LayoutPump(30);
         bool good=mode=="success"||mode=="noop";
         if(!done.IsCompleted||done.Result!=good||steps.Count!=(good?1:0)||waitingPreview!=null||CheckingWrite)
           throw new Exception("fill completion "+mode);
         if(good)End("已核对");
       }
       bool verify=mode!="success"&&mode!="noop"&&mode!="late"&&mode!="earlyPause";
       if(mode=="late"&&status.Text!="已停止"||mode=="earlyPause"&&!status.Text.Contains("本次未写入"))
         throw new Exception("false dispatch warning "+mode+" "+status.Text);
       warning=status.Text;
       if(NeedsResultCheck()!=verify||busy||paused||bar.IsVisible)throw new Exception("receipt "+mode+" "+warning);
       if(verify){
         Stop(false);RejectVoiceInput("重说");Stop(false);
         if(!NeedsResultCheck()||status.Text!=warning||
            log.ToString().Split(new[]{"\"cancel\":true"},StringSplitOptions.None).Length!=2)
           throw new Exception("repeated cancellation "+mode+" "+log);
       }
     }finally{Console.SetOut(previousOut);}
     busy=true;End("下一条结果");
     Assert(!NeedsResultCheck(),"retired write receipt "+mode);
   }
 }
 public static void CheckOnset(string folder){
   foreach(int ms in new[]{5,10,20,25,50}){
     foreach(int follow in new[]{270,720,1050}){
       var probe=new Offline.Activity();
       int events=0;
       foreach(var phase in new[]{new[]{5000,270},new[]{200,1800},new[]{300,720},new[]{200,follow}}){
         for(int elapsed=ms;elapsed<=phase[0];elapsed+=ms){
           bool next=probe.Update(phase[1],ms*16,events);
           if(next&&(elapsed!=100||phase[1]<1050))throw new Exception("early or false onset");
           if(next)events++;
         }
       }
       Assert(events==(follow==1050?2:1),"soft interruption after elevated tail packetMs="+ms+" follow="+follow);
     }
   }
   var pcm=File.ReadAllBytes(Path.Combine(folder,"0.pcm"));
   int end=((pcm.Length+1599)/1600)*1600+64000;
   foreach(int packet in new[]{5,10,25,50}){
     var activity=new Offline.Activity();
     var rng=new Random(1729);
     int max=0;
     for(int round=0;round<8;round++){
       int noise=new[]{0,140,300,480}[round%4],first=-1;
       int bytes=packet*32;
       for(int pos=-38400;pos<end;pos+=bytes){
         double energy=0;
         for(int i=pos;i<pos+bytes;i+=2){
           int raw=i<0||i>=pcm.Length?0:BitConverter.ToInt16(pcm,i);
           double sample=Math.Max(-32768,Math.Min(32767,raw+rng.Next(-noise,noise+1)));
           energy+=sample*sample;
         }
         if(activity.Update(Math.Sqrt(energy/(bytes/2)),bytes/2)){
           if(pos<0||pos>=pcm.Length)throw new Exception("onset during noise");
           if(first<0)first=(pos+bytes)/32;
         }
       }
       if(first<0)throw new Exception("missing onset");
       max=Math.Max(max,first);
       Console.WriteLine("onset packetMs={0} round={1} noise={2} firstPcmMs={3}",packet,round+1,noise,first);
     }
     Console.WriteLine("OK onset packetMs={0} maxPcmMs={1} no pre-roll or tail triggers",packet,max);
   }
   Func<Offline.Activity> raised=()=>{
     var a=new Offline.Activity();
     for(int i=0;i<100;i++)if(a.Update(270,800))throw new Exception("ambient trigger");
     return a;
   };
   var dip=raised();
   Assert(!dip.Update(1200,800)&&!dip.Update(720,320)&&!dip.Update(1200,799)&&dip.Update(1200,1),
     "20 ms dip retains evidence without counting as speech");
   var separated=raised();
   Assert(!separated.Update(1200,800)&&!separated.Update(720,160)&&!separated.Update(1200,160)&&
     !separated.Update(720,161)&&!separated.Update(1200,800),"cumulative dip over 20 ms breaks the onset");
   var quiet=raised();
   Assert(!quiet.Update(1200,800)&&!quiet.Update(270,80)&&!quiet.Update(1200,800),"5 ms at background breaks the onset");
   var transient=raised();
   for(int i=0;i<80;i++){
     if(transient.Update(1300,80)||transient.Update(720,160)||transient.Update(720,240))
       throw new Exception("transient triggered onset");
   }
   transient.Update(1300,800);transient.Reset();
   Assert(!transient.Update(1300,800),"transient train and interruption did not trigger onset");
   ActivityChecks();
 }
 static void CheckNavigationTail(){
   const string word="打开设置";
   const string open="打开浏览器";
   foreach(var s in new[]{"停止","暂停","取消","停下","静音","关闭麦克风"})
     Assert(EndpointControl(s)&&EndpointSamples(s)==4800&&EndpointInterrupt(s),"fast control remains independent "+s);
   foreach(var s in new[]{word,open,"向下滚动","输入静音","点击停止","点确认","提交","继续","打开帮助不对"})
     if(EndpointInterrupt(s)||EndpointControl(s))throw new Exception("action classified as interruption "+s);
   foreach(var name in new[]{"请打开浏览器","打开默认浏览器","启动浏览器",open})
     Assert(BrowserEndpoint(name),"standalone browser endpoint candidate "+name);
   foreach(var name in new[]{"先打开浏览器","打开浏览器然后停止","打开浏览器吗","输入打开浏览器","打开浏览器不对","不要打开浏览器",
     "打开浏览器然后向下滚动","启动浏览器再打开设置","浏览器","点击浏览器","“打开浏览器”"})
     if(BrowserEndpoint(name))throw new Exception("not standalone "+name);
   foreach(int size in new[]{80,160,400,800}){
     foreach(int amplitude in new[]{0,140,300,480}){
       double rms=amplitude*.577;
       foreach(string command in new[]{word,open,"向下滚动"})
       foreach(string change in new[]{"none","gap","late","revision","changed","onset","busy","correction","prefix"}){
         var check=new Offline.NavigationTail();
         Func<string,string,bool> sample=(s,p)=>check.Due(false,s,p,false,0,rms,amplitude,size);
         for(int n=0;n<(change=="gap"?6400-size:6400);n+=size)sample("","");
         check.Due(true,"","",false,0,2200,5000,size);
         string verb=change=="prefix"?"输入":command.Substring(0,2);
         sample(verb,"");sample(command,verb);
         int wait=command==open||amplitude<480?13600:12800;
         for(int n=size;n<wait;n+=size)
           if(sample(command,command))throw new Exception("candidate before quiet interval "+command);
         if(change=="late")check.Due(false,command,command,false,1,rms,amplitude,size);
         if(change=="revision")sample(command+"然后",command);
         if(change=="changed")check.Due(false,command,command,false,0,rms,2000,size);
         if(change=="onset")check.Due(true,command,command,false,0,2200,5000,size);
         if(change=="busy")check.Due(false,command,command,true,0,rms,amplitude,size);
         if(change=="correction"){
           sample(command+"不对",command);
           sample(command,command+"不对");
           for(int n=0;n<16000;n+=size)
             if(sample(command,command))throw new Exception("rescore lost correction "+command);
         }
         bool expected=change=="none";
         if(sample(command,command)!=expected)
           throw new Exception("navigation boundary "+command+" "+size+" "+amplitude+" "+change);
       }
     }
     Assert(true,"quiet and browser endpoints require 850 ms, noisy navigation 800 ms, no revised prefix, packetMs="+size/16);
   }
   foreach(int size in new[]{80,160,400,800}){
     var tail=new Offline.NavigationTail();
     Func<string,string,bool> frame=(current,prior)=>tail.Due(false,current,prior,false,0,277,480,size);
     Action<int> start=count=>{
       tail.Reset();
       for(int i=0;i<count;i+=size)frame("","");
       tail.Due(false,"","",false,0,800,3200,800);
       frame("","");
       tail.Due(true,"","",false,0,2100,7600,size);
     };
     Func<string,bool> complete=s=>{
       for(int i=0;i<12800;i+=size)if(frame(s,s))return true;
       return false;
     };
     start(6400);frame("打开","");frame(word,"打开");
     for(int n=size;n<12800;n+=size)if(frame(word,word))throw new Exception("early navigation at "+n);
     Assert(frame(word,word),"navigation waits for full 800 ms after stable command packetMs="+size/16);
     tail.Reset();Assert(!complete(word),"reset discards prior floor "+size);
     start(6400-size);Assert(!complete(word),"requires noise floor before voice "+size);
     foreach(var text in new[]{"不要打开设置","打开设置不对改成打开帮助","打开设置然后向下滚动","点击停止","输入打开设置",
       "停止","关闭麦克风","静音","打开","再点它","下一个窗口","帮我提交","打开设置按钮","设置","打开“设置”"}){
       start(6400);frame(text,"");
       if(complete(text))throw new Exception("split on "+text);
     }
     foreach(var cause in new[]{"repeat","new onset","gap","revision","epoch","control"}){
       start(6400);frame(word,"");frame(word,word);
       if(cause=="repeat")frame("打开设置然后",word);
       if(cause=="new onset")tail.Due(true,word,word,false,0,2500,6900,size);
       if(cause=="gap")tail.Due(false,word,word,true,0,277,480,size);
       if(cause=="epoch")tail.Due(false,word,word,false,1,277,480,size);
       if(cause=="revision")frame("打开帮助",word);
       if(cause=="control")frame("暂停",word);
       if(complete(word))throw new Exception("unexpected endpoint after "+cause);
     }
     start(6400);frame(word,"");
     for(int n=size;n<12800;n+=size)frame(word,word);
     Assert(!tail.Due(false,word,word,false,0,277,650,size)&&!frame(word,word)&&
       !tail.Due(false,word,word,false,0,310.5,510,size)&&!frame(word,word),"peak or floor change restarts guard "+size);
     Assert(true,"no early negative, correction, chained action, second onset, label or control "+size);
   }
   foreach(var cause in new[]{"recovered","natural","no onset","late","new backlog","reset","empty","unscored","weak","during backlog"}){
     var tail=new Offline.NavigationTail();
     Func<int,bool> attempt=e=>{
       tail.Reset();
       for(int i=0;i<8;i++)tail.Due(false,"","",false,e,277,480,800);
       tail.Due(true,"","",false,e,1800,7400,800);
       tail.Due(false,word,"",false,e,1100,7100,800);
       for(int i=0;i<16;i++)if(tail.Due(false,word,word,false,e,277,480,800))return true;
       return false;
     };
     if(attempt(1))throw new Exception("forced navigation on first utterance after backlog");
     if(cause=="no onset"||cause=="reset")tail.Reset();
     if(cause=="during backlog")tail.Due(false,word,word,true,1,277,480,800);
     if(cause!="reset")tail.ObserveFinal(cause=="new backlog"?2:1,cause!="natural",cause!="late",cause=="empty"?"":word,
       cause=="unscored"?0:2,cause=="weak"?.69:1);
     Assert(attempt(cause=="new backlog"?2:1)==(cause=="recovered"),"navigation recovery requires clean final "+cause);
     if(cause=="recovered"&&attempt(2))throw new Exception("previous recovery reused after second backlog");
   }
   Func<string,string,int,double,bool> agrees=Offline.NavigationTail.Agrees;
   Assert(agrees(word,word,2,.70)&&!agrees(word,word,2,.69)&&!agrees(word,word,0,1)&&!agrees(word,word,2,double.NaN)&&
     !agrees(word,"打开帮助",2,1)&&!agrees(word,"提交",1,1),"only matching scored final can navigate");
   foreach(int backgroundLevel in new[]{0,80,173,277})
   foreach(var interruption in new[]{"speech","missing","backlog","old"}){
     int arrival=int.MaxValue-225,now=arrival;
     using(var started=new ManualResetEventSlim())
     using(var release=new ManualResetEventSlim())
     using(var engine=new Offline())
     using(var queue=new Offline.CaptureQueue(engine,()=>{started.Set();release.Wait(3000);},()=>now)){
       var tail=new Offline.NavigationTail();
       var quiet=new byte[1600];
       for(int i=0;i<quiet.Length;i+=2){quiet[i]=(byte)backgroundLevel;quiet[i+1]=(byte)(backgroundLevel>>8);}
       for(int n=0;n<8;n++)tail.Due(false,"","",false,0,backgroundLevel,backgroundLevel,800);
       tail.Due(true,"","",false,0,1800,7400,800);
       try{
         queue.AcceptPacket(quiet,arrival);
         if(!started.Wait(1500))throw new Exception("queue probe timed out");
         if(!queue.ReadyForEndpoint(arrival))throw new Exception("empty fresh queue");
         for(int n=1;n<=10;n++){
           now=unchecked(arrival+n*50);queue.AcceptPacket(quiet,now);
         }
         if(queue.ReadyForEndpoint(arrival)||!queue.StillQuiet(arrival,tail))throw new Exception("quiet queue continuity");
         if(interruption=="speech"){
           var voice=(byte[])quiet.Clone();voice[1]=30;
           now=unchecked(now+50);queue.AcceptPacket(voice,now);
         }
         if(interruption=="missing"){now=unchecked(now+151);queue.AcceptPacket(quiet,now);}
         if(interruption=="backlog")engine.BeginBacklog();
         if(interruption=="old")now=unchecked(now+151);
         if(queue.ReadyForStop(arrival)!=(interruption=="speech"))throw new Exception("stop continuity "+interruption);
         Assert(!queue.StillQuiet(arrival,tail),"reject changed capture during final "+interruption+" rms="+backgroundLevel);
       }finally{engine.Stop();release.Set();}
     }
   }
 }
 static void CheckSpeechFloor(){
   foreach(int count in new[]{80,160,320,400,800}){
     var probe=new SpeechFloorFilter();
     var light=new SpeechFloorFilter();
     byte[] floor=new byte[1600],burst=new byte[count*2];
     var rng=new Random(count);
     for(int i=0;i<count;i++){
       short sample=(short)((i%2==0?1:-1)*rng.Next(80,801));
       burst[2*i]=(byte)sample;burst[2*i+1]=(byte)(sample>>8);
     }
     var saved=(byte[])burst.Clone();
     for(int i=0;i<8;i++){probe.Apply(floor,277,480);light.Apply(floor,277,480);}
     // Disable opening enhancement on the control by simulating a vowel.
     var ordinary=(byte[])light.Apply(burst,1400,2800,false).Clone();
     int active=0;
     for(int elapsed=count;elapsed<=16000;elapsed+=count){
       var actual=probe.Apply(burst,470,800,false);
       bool changed=!actual.SequenceEqual(ordinary);
       if(changed)active+=count;
       int first=((1280+count-1)/count)*count;
       if(changed!=(elapsed>=first&&elapsed<first+9600))
         throw new Exception("opening duration "+count+" "+elapsed);
     }
     if(active!=9600||!burst.SequenceEqual(saved))throw new Exception("opening changed raw PCM");
     probe.Reset();
     if(probe.Apply(burst,470,800,false)!=burst)throw new Exception("stale opening after reset");
     for(int i=0;i<8;i++)probe.Apply(floor,277,480);
     for(int i=0;i<4800;i+=count)probe.Apply(burst,277,480,false);
     for(int i=0;i<3200;i+=count)
       if(!probe.Apply(burst,470,800,false).SequenceEqual(ordinary))throw new Exception("late enhancement");
     Assert(true,"opening mix bounded, original PCM intact, reset and late burst "+count);
   }
   int peak;
   Assert(Offline.PacketLevel(new byte[]{0,128,0,0},out peak)==Math.Sqrt(536870912.0)&&peak==32768,
     "raw packet levels preserve signed minimum and silence");
   Assert(Offline.PacketLevel(new byte[1600],out peak)==0&&peak==0,"silent packet clears previous peak");
   foreach(int count in new[]{80,160,400,800}){
     var filter=new SpeechFloorFilter();
     var data=new byte[count*2];
     new Random(count).NextBytes(data);
     for(int j=1;j<data.Length;j+=2)data[j]=(byte)(data[j]%4-2);
     var saved=(byte[])data.Clone();
     for(int i=0;i<12800/count;i++){
       if(filter.Apply(data,i%2==0?210:290,480)!=data)throw new Exception("unsteady floor");
     }
     filter.Reset();
     Action learn=()=>{
       for(int i=count;i<6400;i+=count)
         if(filter.Apply(data,277,480)!=data)throw new Exception("floor learned too early");
     };
     learn();
     var output=filter.Apply(data,277,480);
     long before=0,after=0;
     for(int j=0;j<data.Length;j+=2){
       int x=BitConverter.ToInt16(data,j),y=BitConverter.ToInt16(output,j);
       before+=x*x;after+=y*y;
     }
     Assert(output!=data&&Convert.ToBase64String(data)==Convert.ToBase64String(saved)&&
       after<before&&after>before*.60,"steady floor reduced at 400 ms, raw PCM intact "+count);
     Assert(filter.Apply(data,210,480)==data,"floor shift drops estimate "+count);
     filter.Reset();learn();
     output=filter.Apply(data,277,480);
     var timer=System.Diagnostics.Stopwatch.StartNew();
     for(int i=0;i<16000;i+=count)
       if(filter.Apply(data,277,480)!=output)throw new Exception("scratch buffer not reused");
     timer.Stop();
     Console.WriteLine("floor packetSamples={0} audioMs=1000 processingMs={1:F3}",count,timer.Elapsed.TotalMilliseconds);
     var loud=new byte[data.Length];
     for(int j=0;j<loud.Length;j+=4){loud[j+1]=128;loud[j+2]=255;loud[j+3]=127;}
     output=filter.Apply(loud,32767,32768);
     for(int j=0;j<loud.Length;j+=4)
       if(BitConverter.ToInt16(output,j)>-25000||BitConverter.ToInt16(output,j+2)<25000)
         throw new Exception("clipped PCM wrapped");
     for(int i=count;i<48000;i+=count)output=filter.Apply(loud,32767,32768);
     Assert(output==loud,"floor expires during sustained speech "+count);
     learn();
     output=filter.Apply(data,277,480);
     Assert(output!=data&&filter.Apply(data,0,0)==data&&filter.Apply(loud,32767,32768)==loud,"silence clears floor "+count);
     learn();output=filter.Apply(data,277,480);
     filter.Reset();
     Assert(output!=data&&Array.TrueForAll(output,b=>b==0)&&filter.Apply(data,277,480)==data,"reset clears floor and output "+count);
     filter.Reset();learn();
     for(int i=0;i<16000;i+=count)
       if(filter.Apply(data,277,480,false)!=data)throw new Exception("learned from voice");
     learn();output=filter.Apply(data,277,480);
     if(output==data)throw new Exception("no fresh idle estimate");
     for(int i=count;i<48000;i+=count)
       if(filter.Apply(data,277,480,false)!=output)throw new Exception("estimate expired too early");
     Assert(filter.Apply(data,277,480,false)==data,"speech cannot renew floor "+count);
   }
   var mixed=new SpeechFloorFilter();
   var frames=new[]{80,160,320,400,800}.Select(size=>Enumerable.Repeat((byte)1,size*2).ToArray()).ToArray();
   for(int n=0;n<8;n++)mixed.Apply(frames[4],257,257);
   var slots=frames.Select(frame=>mixed.Apply(frame,257,257)).ToArray();
   for(int cycle=0;cycle<100;cycle++)
     for(int j=0;j<frames.Length;j++)
       if(slots[j]==frames[j]||mixed.Apply(frames[j],257,257)!=slots[j])throw new Exception("mixed packet reallocation");
   byte[] unusual=mixed.Apply(frames[4].Take(322).ToArray(),257,257);
   if(!unusual.Any(v=>v!=0))throw new Exception("empty processed packet");
   mixed.Apply(new byte[326],257,257);
   Assert(unusual.All(v=>v==0),"unusual packet cleared before replacement");
   var irregular=new[]{161,163,319,799}.Select(size=>Enumerable.Repeat((byte)1,size*2).ToArray()).ToArray();
   var savedSlots=irregular.Select(frame=>mixed.Apply(frame,257,257)).ToArray();
   mixed.ReleaseOutput();
   long allocated=GC.GetAllocatedBytesForCurrentThread();
   for(int i=0;i<2048;i++){
     var frame=irregular[i%4];
     var output=mixed.Apply(frame,257,257);
     if(output!=savedSlots[i%4]||output==frame)throw new Exception("irregular frame cache "+i);
     mixed.ReleaseOutput();
   }
   allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;
   if(allocated!=0||savedSlots.Any(s=>s.Any(v=>v!=0)))throw new Exception("irregular frame allocation "+allocated);
   var fifth=mixed.Apply(new byte[778],257,257);
   if(savedSlots.Contains(fifth)||mixed.Apply(irregular[0],257,257)==savedSlots[0])
     throw new Exception("irregular frame rotation");
   for(int j=0;j<frames.Length;j++)
     if(mixed.Apply(frames[j],257,257)!=slots[j])throw new Exception("common size evicted");
   Assert(true,"2048 irregular filtered frames, zero thread allocation, bounded replacement, no stale PCM");
   mixed.Reset();
   Assert(slots.All(slot=>slot.All(v=>v==0)),"500 mixed frames reuse five buffers cleared on reset");
 }
 public static void CheckStopTail(){
   Offline.CheckPacketNormalization();
   foreach(string prior in new[]{"暂停","静音","关闭麦克风"}){
     foreach(string other in new[]{"","继续","点击提交","打开浏览器","输入文字","确认","请付款","打开麦克风","点击停止"})
       if(Offline.ControlResultAllowed(prior,other))throw new Exception("rescore promoted "+other);
     Assert(Offline.ControlResultAllowed(prior,prior)&&Offline.ControlResultAllowed(prior,"停止")&&
       !Offline.ControlResultAllowed(prior,prior=="暂停"?"静音":"暂停"),"forced control cannot become an unrelated action "+prior);
   }
   Assert(Offline.ControlResultAllowed("关闭麦克风","麦克风")&&!Offline.ControlResultAllowed("静音","麦克风")&&
     Offline.ControlResultAllowed("静音","关闭麦克风"),"mute retains independent acoustic review only for known shape");
   foreach(string notStop in new[]{"停","停滞","停止播放","停止任务管理器","不要继续点击","别动文件","点击停止","输入马上停止","“取消”"})
     if(EndpointStop(notStop)||Offline.ControlTailReady(notStop,16000,true))throw new Exception("forced stop fragment "+notStop);
   var stops=new[]{"停止","取消","停下","停止任务","停止操作","马上停止","不要继续","别动"};
   foreach(int count in new[]{80,160,400,800}){
     int cases=0;
     foreach(string control in stops)
     foreach(string fault in new[]{"none","short","quiet","onset","epoch","level","spike","changed","backlog","empty","navigation","label"}){
       var floor=new Offline.NavigationTail();
       var tail=new Offline.StopTail();
       for(int n=0;n<(fault=="short"?6400-count:6400);n+=count)
         floor.Due(false,"","",false,0,fault=="quiet"?0:277,fault=="quiet"?0:480,count);
       floor.Due(true,"","",false,0,2300,8200,count);
       floor.Due(false,control,"",false,0,980,2400,count);
       for(int n=count;n<=4800;n+=count){
         bool last=n==4800;
         double rms=last&&fault=="level"?315:277;
         int peak=last&&fault=="spike"?610:480;
         string current=fault=="navigation"?"打开帮助":fault=="label"?"点击停止":
           !last?control:fault=="changed"?"继续":fault=="empty"?"":control;
         bool match=floor.StopBackground(last&&fault=="onset",last&&fault=="epoch"?1:0,rms,peak);
         if(tail.Update(current,control,last&&fault=="backlog",rms,peak,count,match)||
            tail.Matched!=(last&&fault=="none"))throw new Exception("background stop "+control+" "+fault+" n="+n);
       }
       cases++;
     }
     Assert(cases==96,"steady pre-speech floor and 300 ms exact stop cases="+cases+" packetMs="+count/16);
   }
   foreach(string word in stops.Concat(new[]{"暂停","静音","关闭麦克风"})){
     Assert(!Offline.ControlTailReady(word,4799)&&Offline.ControlTailReady(word,4800)&&
       Offline.ControlTailReady(word,0,true)==ExactStop(word)&&
       Offline.SegmentStop(true,word,word,4800)==ExactStop(word)&&
       !Offline.SegmentStop(false,word,word,4800)&&!Offline.SegmentStop(true,word,"",4800)&&
       !Offline.SegmentStop(true,word,word,4799),
       "only cold quiet standalone stops can use segment close, control="+word);
   }
   CheckSpeechFloor();
   CheckNavigationTail();
   int arrival=int.MaxValue-100,now=arrival;
   using(var engine=new Offline())
   using(var queue=new Offline.CaptureQueue(engine,null,()=>now)){
     now=unchecked(arrival+150);
     Assert(queue.TimelyForReview(arrival),"optional check allowed at recovery boundary after clock wrap");
     now=unchecked(arrival+151);
     Assert(!queue.TimelyForReview(arrival)&&!engine.CatchingUp,"skip optional check before hard backlog threshold");
   }
   foreach(int size in new[]{80,160,400,800}){
     var tail=new Offline.ShortStopTail();
     Func<string,bool> packet=s=>tail.Due(s,false,277,480,size);
     const string unclear="名词";
     Func<string,int> repeat=word=>{
       int hits=0;
       for(int n=0;n<19200;n+=size)if(packet(word))hits++;
       return hits;
     };
     Assert(repeat(unclear)==0,"no review without onset "+size);
     tail.Reset();tail.Onset();
     if(packet(unclear))throw new Exception("first partial triggered review");
     for(int n=size;n<9600;n+=size)if(packet(unclear))throw new Exception("early control review");
     Assert(packet(unclear)&&repeat(unclear)==0,"one review at 600 ms "+size);
     tail.Reset();tail.Onset();
     for(int n=0;n<6400;n+=size)if(packet("娘"))throw new Exception("prefix-only review");
     if(packet("娘子"))throw new Exception("prefix counted toward quiet tail");
     for(int n=size;n<9600;n+=size)if(packet("娘子"))throw new Exception("early review after prefix");
     Assert(packet("娘子")&&repeat("娘子")==0,"extension gets a fresh 600 ms tail "+size);
     tail.Reset();tail.Onset();
     for(int n=0;n<=6400;n+=size)packet("娘");
     if(repeat("娘子")!=0)throw new Exception("late prefix extension reviewed");
     foreach(string word in new[]{"名词","点击","打开","关麦","不要","暂停","保存","取消","停止"}){
       tail.Reset();tail.Onset();packet(word=="名词"?"娘":word.Substring(0,1));
       if(repeat(word)!=0)throw new Exception("nonmatching or protected extension "+word);
     }
     foreach(string interrupted in new[]{"","名","停","娘子们"}){
       tail.Reset();tail.Onset();packet("娘");packet(interrupted);
       if(repeat("娘子")!=0)throw new Exception("prefix changed "+interrupted);
     }
     tail.Reset();tail.Onset();packet("娘");tail.Due("娘",true,277,480,size);
     Assert(repeat("娘子")==0,"prefix change, age, command and backlog veto "+size);
     tail.Reset();tail.Onset();tail.Due("娘",false,277,480,size,false);
     if(repeat("娘子")!=0)throw new Exception("delayed prefix reviewed");
     tail.Reset();tail.Onset();packet("娘");tail.Due("娘子",false,277,480,size,false);
     if(repeat("娘子")!=0)throw new Exception("delayed extension reviewed");
     tail.Reset();tail.Onset();packet("娘子");
     for(int n=size;n<9600;n+=size)packet("娘子");
     Assert(!tail.Due("娘子",false,277,480,size,false)&&repeat("娘子")==0,"late tail falls back to normal final "+size);
     foreach(string text in new[]{"停止","暂停","取消","静音","点击停止","不要点","点它","继续","保存","第二个","打开设置"}){
       tail.Reset();tail.Onset();
       if(repeat(text)!=0||repeat(unclear)!=0)throw new Exception("reviewed protected text "+text);
     }
     tail.Reset();tail.Onset();packet(unclear);packet("别的");
     if(repeat(unclear)!=0)throw new Exception("unstable short partial reviewed");
     tail.Reset();tail.Onset();packet(unclear);tail.Onset();
     if(repeat(unclear)!=0)throw new Exception("multiple onsets reviewed");
     tail.Reset();tail.Onset();packet(unclear);tail.Due(unclear,true,277,480,size);
     if(repeat(unclear)!=0)throw new Exception("backlog reviewed");
     tail.Reset();tail.Onset();packet(unclear);
     for(int n=0;n<19200;n+=size)if(tail.Due(unclear,false,100,180,size))throw new Exception("clean silence reviewed");
     tail.Reset();
     Assert(repeat(unclear)==0,"revisions, competing commands, quiet, backlog and reset guarded "+size);
   }
   Func<string,int,double,bool> confirmed=Offline.ShortStopTail.Confirmed;
   Assert(confirmed("停止",1,.99)&&!confirmed("停止",1,.989)&&!confirmed("停止",0,1)&&!confirmed("停止",2,1)&&
     !confirmed("停止",1,Double.NaN)&&!confirmed("暂停",1,1)&&!confirmed("点击停止",1,1)&&!confirmed("名词",1,1),
     "review accepts only one scored stop word");
   foreach(int size in new[]{80,160,400,800}){
     var tail=new Offline.StopTail();
     Func<bool> packet=()=>tail.Update("停止","停止",false,277,480,size);
     Action almost=()=>{
       for(int n=size;n<9600;n+=size)if(packet())throw new Exception("early split at "+n);
     };
     almost();
     Assert(packet(),"stop requires 600 ms stable background at packetMs="+size/16);
     tail.Reset();
     foreach(string fragment in new[]{"点击停止","停止播放","打开设置","取消","静音","再点它","输入停止","不要停止",""}){
       almost();
       if(tail.Update(fragment,"停止",false,277,480,size))throw new Exception("split on "+fragment);
     }
     almost();
     if(tail.Update("停止","停止",true,277,480,size))throw new Exception("split during backlog");
     almost();
     if(tail.Update("停止","点击停止",false,277,480,size))throw new Exception("split after label");
     almost();
     if(tail.Update("停止","停止",false,277,650,size))throw new Exception("peak missed");
     almost();
     if(tail.Update("停止","停止",false,340,500,size))throw new Exception("loud frame missed");
     almost();
     if(tail.Update("停止","停止",false,150,420,size)||packet())throw new Exception("unstable level");
     tail.Reset();almost();tail.Reset();almost();
     Assert(packet(),"changed text, backlog, peak, level and reset discard previous tail at packetMs="+size/16);
     foreach(string stop in stops.Skip(1)){
       tail.Reset();almost();
       for(int n=size;n<=9600;n+=size)
         if(tail.Update(stop,stop,false,277,480,size)!=(n==9600))throw new Exception("mixed tail "+stop);
       foreach(string reject in new[]{"暂停","点击取消","取消勾选","不要停下","静音","继续","停"}){
         for(int n=0;n<11200;n+=size)
           if(tail.Update(reject,reject,false,277,480,size))throw new Exception("forced non-stop "+reject);
       }
       almost();
       if(tail.Update("停止","停止",false,double.NaN,0,size)||packet())throw new Exception("invalid level counted");
     }
     Assert(true,"cancel and halt require a fresh steady tail and reject labels at packetMs="+size/16);
   }
 }
 static void CheckPartBudget(string dir,VoiceRepairPlan plan,long bytes){
   if(plan.RequiredBytes!=bytes)throw new Exception("incorrect component budget");
   CheckVoiceSpace(dir,plan.RequiredBytes,(ulong)bytes);
   try{CheckVoiceSpace(dir,plan.RequiredBytes,(ulong)bytes-1);throw new Exception("short component budget accepted");}
   catch(IOException e){if(!e.Message.Contains("空间不足"))throw;}
   Assert(true,"component disk budget and one byte short, bytes="+bytes);
 }
 static async Task CheckPendingReuse(string root){
   var buffer=new byte[4096];
   byte[] bytes;
   using(var content=new MemoryStream()){
     using(var zip=new System.IO.Compression.ZipArchive(content,System.IO.Compression.ZipArchiveMode.Create,true))
     using(var entry=zip.CreateEntry("test").Open())entry.WriteByte(71);
     bytes=content.ToArray();
   }
   string pin;
   using(var content=new MemoryStream(bytes))pin=VoiceDigest(content,buffer,CancellationToken.None);
   string candidate=Guid.NewGuid().ToString("N")+".part";
   var pending=new VoicePending(Path.Combine(root,candidate));
   using(var client=new VoiceClient())
   using(var source=new MemoryStream(bytes)){
     await client.WritePending(source,pending,bytes.Length,bytes.Length,p=>{},client.Token);
     client.CancelDownload();
     pending.CleanupFailure(client.Token,bytes.Length,pin);
   }
   Func<string> discover=()=>VoicePart.FindCache(root,candidate,bytes.Length,pin,buffer,CancellationToken.None);
   string path=discover();
   if(!VoicePendingName(candidate)||path!=pending.path)throw new Exception("cancelled archive missing");
   var plan=new VoiceRepairPlan();
   long initial=plan.RequiredBytes;
   plan.model.archive=path;
   Assert(initial-plan.RequiredBytes==modelBytes,"reuse excludes cached download from space budget");
   CheckPartBudget(root,plan,plan.RequiredBytes);
   if(discover()!=path)throw new Exception("low space consumed cache");
   using(var zip=OpenVoiceArchive(path,bytes.Length,pin,buffer,CancellationToken.None))
   using(var entry=zip.GetEntry("test").Open()){
     if(entry.ReadByte()!=71||entry.ReadByte()!=-1)throw new Exception("wrong cached payload");
     try{using(File.OpenWrite(path)){}throw new Exception("archive replaceable during read");}catch(IOException){}
   }
   Assert(true,"cancel to offline archive read with locked verified handle");
   foreach(int delta in new[]{-1,0,1}){
     byte[] altered=new byte[bytes.Length+delta];altered[0]=42;
     File.WriteAllBytes(path,altered);
     if(discover()!=null)throw new Exception("changed candidate discovered");
     Array.Clear(buffer,0,buffer.Length);
     try{using(OpenVoiceArchive(path,bytes.Length,pin,buffer,CancellationToken.None)){}throw new Exception("changed archive opened");}
     catch(InvalidDataException){
       Assert(buffer[0]==(delta==0?42:0)&&File.ReadAllBytes(path).SequenceEqual(altered),
         "replacement refused before extraction sizeDelta="+delta);
     }
   }
   File.Delete(path);
 }
 static async Task CheckPendingVoiceOwnership(){
   string root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"pending-"+Guid.NewGuid().ToString("N"))).FullName;
   await CheckPendingReuse(root);
   foreach(string mode in new[]{"lastWrite","beforeHash","short","badDigest","notCancelled","changed"}){
     string candidate=Guid.NewGuid().ToString("N")+".part";
     var pending=new VoicePending(Path.Combine(root,candidate));
     byte[] data=new byte[65537];data[0]=17;data[65536]=43;
     string pin;
     using(var expected=new MemoryStream(data))pin=VoiceDigest(expected,new byte[4096],CancellationToken.None);
     using(var client=new VoiceClient())
     using(var source=new MemoryStream(data)){
       try{
         await client.WritePending(source,pending,data.Length,data.Length,p=>{
           if(mode=="lastWrite"&&p==100)client.CancelDownload();
           if(mode=="short"&&p<100)client.CancelDownload();
         },client.Token);
         if(mode=="short"||mode=="lastWrite")throw new Exception("missed cancellation "+mode);
       }catch(OperationCanceledException){if(!client.Token.IsCancellationRequested)throw;}
       if(mode!="notCancelled")client.CancelDownload();
       if(mode=="changed")File.WriteAllBytes(pending.path,new byte[]{19});
       for(int i=0;i<2;i++)pending.CleanupFailure(client.Token,data.Length,mode=="badDigest"?"wrong":pin);
       bool keep=mode=="lastWrite"||mode=="beforeHash"||mode=="changed";
       Assert(File.Exists(pending.path)==keep&&!File.Exists(Path.Combine(root,"vosk.zip"))&&
         (!keep||File.ReadAllBytes(pending.path).SequenceEqual(mode=="changed"?new byte[]{19}:data)),
         "cancelled download candidate "+mode+" retained="+keep);
       if(keep)File.Delete(pending.path);
     }
   }
   foreach(string cause in new[]{"occupied","replace","cancel","failed","invalid","retry","rewrite","append","locked","renamedFolder","short"}){
     string path=null;string saved=null;
     FileStream held=null;
     using(var stop=new CancellationTokenSource()){
       try{
         await ExecuteVoicePlan(new VoiceRepairPlan(),Path.Combine(root,"voice"),stop.Token,async (part,item)=>{
           path=item.path;
           if(cause=="occupied")File.WriteAllText(path,"keep");
           using(var client=new VoiceClient())
           using(var bytes=new MemoryStream(new byte[]{17})){
             await client.WritePending(bytes,item,cause=="short"?2:1,-1,p=>{},stop.Token);
           }
           if(cause=="rewrite")File.WriteAllBytes(path,new byte[]{18});
           if(cause=="append")File.AppendAllText(path,"extra");
           if(cause=="locked")held=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None);
           if(cause=="renamedFolder"){
             string folder=Path.GetDirectoryName(path);
             Directory.Move(folder,folder+".saved");
             saved=Path.Combine(folder+".saved",Path.GetFileName(path));
             Directory.CreateDirectory(folder);File.WriteAllText(path,"keep");
           }
           if(cause=="replace"||cause=="retry"){
             saved=path+".saved";File.Move(path,saved);File.WriteAllText(path,"keep");
             if(cause=="retry")item.Discard();
           }
           if(cause=="cancel")stop.Cancel();
           if(cause=="failed")throw new IOException("failed");
         },s=>{throw new Exception("unexpected installation");},null,p=>ulong.MaxValue);
         throw new Exception("accepted mock bytes");
       }catch(OperationCanceledException){if(cause!="cancel")throw;}
       catch(WebException e){if(cause!="short"||e.Status!=WebExceptionStatus.ConnectionClosed)throw;}
       catch(InvalidDataException){if(cause!="replace"&&cause!="invalid"&&cause!="retry"&&cause!="rewrite"&&cause!="append"&&cause!="renamedFolder")throw;}
       catch(IOException e){if(e.Message!=cause&&cause!="occupied"&&cause!="locked")throw;}
       finally{if(held!=null)held.Dispose();}
       bool keep=cause=="occupied"||saved!=null||cause=="rewrite"||cause=="append"||cause=="locked";
       string expected=cause=="rewrite"?"\u0012":cause=="append"?"\u0011extra":cause=="locked"?"\u0011":"keep";
       Assert(path!=null&&File.Exists(path)==keep&&(!keep||File.ReadAllText(path)==expected)&&
         (saved==null||File.ReadAllBytes(saved).SequenceEqual(new byte[]{17}))&&
         Directory.Exists(Path.GetDirectoryName(path))==keep,"pending voice ownership "+cause);
       if(keep){
         File.Delete(path);if(saved!=null)File.Delete(saved);
         if(cause=="renamedFolder")Directory.Delete(Path.GetDirectoryName(saved));
         Directory.Delete(Path.GetDirectoryName(path));
       }
     }
   }
   Directory.Delete(root);
 }
 // Existing fixture writers use File.Copy/WriteAllText on private test paths.
 static Task ExecuteFixturePlan(VoiceRepairPlan plan,string dest,CancellationToken cancel,
     Func<VoicePart,string,Task> fetch,Action<string> step,ulong? extractionSpace=null,Func<VoicePart,ulong> downloadSpace=null){
   return ExecuteVoicePlan(plan,dest,cancel,async (part,item)=>{
     try{await fetch(part,item.path);}
     finally{if(File.Exists(item.path))using(var file=File.OpenRead(item.path))item.Claim(file);}
   },step,extractionSpace,downloadSpace);
 }
 static void CheckVoicePlanInterruptions(string fixtures,string dir,string dest){
   var none=CancellationToken.None;
   foreach(string cause in new[]{"early-space","model-space","model-cancel","extract-cancel","occupied","late-occupied","late-outage","engine-collision","engine-changed"}){
     var plan=new VoiceRepairPlan();
     using(var stop=new CancellationTokenSource()){
       int requests=0;
       string work=null;
       Func<VoicePart,ulong> space=part=>{
         long budget=VoiceInstallBytes(false)+modelBytes+(part.engine?engineBytes:0);
         if(plan.RemainingBytes(part)!=budget)throw new Exception("wrong remaining budget on retry");
         if(cause==(part.engine?"early-space":"model-space"))budget--;
         return (ulong)budget;
       };
       try{
         Task.Run(()=>ExecuteFixturePlan(plan,dest,stop.Token,(part,path)=>{
           requests++;
           work=Path.GetDirectoryName(path);
           if(!part.engine&&cause.StartsWith("late-")){
             File.WriteAllText(Path.Combine(work,part.name),"keep");
             if(cause=="late-outage"){
               File.WriteAllText(path,"unfinished");
               throw new WebException("simulated outage",WebExceptionStatus.ReceiveFailure);
             }
           }
           if(!part.engine&&cause=="model-cancel"){
             File.WriteAllText(path,"partial");stop.Cancel();
             throw new WebException("interrupted",WebExceptionStatus.RequestCanceled);
           }
           File.Copy(Path.Combine(fixtures,part.name),path);
           if(part.engine&&cause.StartsWith("engine-"))File.WriteAllText(Path.Combine(work,part.name),"keep");
           if(part.engine&&cause=="occupied")File.WriteAllText(Path.Combine(work,"cn.zip"),"keep");
           return Task.FromResult(true);
         },s=>{
           if(cause!="extract-cancel")throw new Exception("unexpected extraction");
           stop.Cancel();
         },null,space)).GetAwaiter().GetResult();
         throw new Exception("missing interruption");
       }catch(OperationCanceledException){if(!stop.IsCancellationRequested)throw;}
       catch(WebException e){if(cause!="late-outage"||e.Status!=WebExceptionStatus.ReceiveFailure)throw;}
       catch(IOException e){
         if(!cause.StartsWith("engine-")&&cause!="late-occupied"&&(cause=="occupied"?!e.Message.Contains("位置已变化"):!cause.EndsWith("-space")||!e.Message.Contains("空间不足")))throw;
       }
       if(cause.StartsWith("engine-")){
         var enginePath=Path.Combine(work,"vosk.zip");
         var saved=Directory.GetFiles(work,"*.part").Single();
         bool changed=cause=="engine-changed";
         if(changed)using(var edit=File.Open(saved,FileMode.Open,FileAccess.ReadWrite)){
           int b=edit.ReadByte();edit.Position=0;edit.WriteByte((byte)(b^1));
         }
         var retry=PrepareVoiceRepair(dest,none);
         Assert(requests==1&&!Directory.Exists(dest)&&File.ReadAllText(enginePath)=="keep"&&
           retry.engine.archive==(changed?null:saved)&&retry.DownloadBytes==modelBytes+(changed?engineBytes:0),
           "engine collision retry rehash changed="+changed+" bytes="+retry.DownloadBytes);
         retry.ReleaseCaches();
         Assert(File.Exists(saved)==changed&&File.ReadAllText(enginePath)=="keep","release only verified pending engine");
         if(changed)File.Delete(saved);
         File.Delete(enginePath);Directory.Delete(work,false);
         continue;
       }
       var next=PrepareVoiceRepair(dest,none);
       if(Directory.Exists(dest))throw new Exception("promoted incomplete install");
       if(cause=="early-space"){
         Assert(requests==0&&next.DownloadBytes==engineBytes+modelBytes&&Directory.GetDirectories(dir,"download-*").Length==0,
           "space lost before engine, no download or work folder");continue;
       }
       string model=Path.Combine(work,"cn.zip");
       bool pair=cause=="extract-cancel",savedModel=cause=="late-occupied";
       bool late=cause.StartsWith("late-"),occupied=late||cause=="occupied";
       Assert(requests==(pair||cause=="model-cancel"||late?2:1)&&next.engine.archive==Path.Combine(work,"vosk.zip")&&
         next.DownloadBytes==(pair||savedModel?0:modelBytes)&&!Directory.Exists(Path.Combine(work,"stage"))&&
         Directory.GetFiles(work,"*.part").Length==(savedModel?1:0)&&(occupied?File.ReadAllText(model)=="keep":File.Exists(model)==pair),
         "repair retry reuses only verified components after "+cause);
       if(savedModel){
         Assert(next.model.archive==Directory.GetFiles(work,"*.part").Single(),"model collision needs zero download bytes");
         next.ReleaseCaches();
       }
       ReleaseVoiceDownloads(work);
       if(occupied){
         Assert(File.ReadAllText(model)=="keep","unexpected model path left untouched");
         File.Delete(model);Directory.Delete(work,false);
       }
       if(Directory.Exists(work))throw new Exception("verified fixture cache not released");
     }
   }
   string folder=Directory.CreateDirectory(Path.Combine(dir,"isolated-stage")).FullName;
   string stage=Directory.CreateDirectory(Path.Combine(folder,"stage")).FullName;
   string graph=Directory.CreateDirectory(Path.Combine(stage,"vosk-model-small-cn-0.22","graph")).FullName;
   string known=Path.Combine(graph,"Gr.fst"),extra=Path.Combine(graph,"personal.txt");
   File.WriteAllText(known,"partial");File.WriteAllText(extra,"preserve");
   RemoveVoiceStage(folder);
   Assert(!File.Exists(known)&&File.ReadAllText(extra)=="preserve","partial extraction cleanup preserves unrelated files");
   File.Delete(extra);RemoveVoiceStage(folder);Directory.Delete(folder,false);
 }
 public static void CheckComponentRepair(string fixtures,string work){
   var parent=Path.GetFullPath(work);
   string dir=Path.GetFullPath(Path.Combine(parent,"parts-"+Guid.NewGuid().ToString("N")));
   if(Path.GetDirectoryName(dir)!=parent||Directory.Exists(dir)||(File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)
     throw new Exception("invalid component scratch path");
   Directory.CreateDirectory(dir);
   try{
     var none=CancellationToken.None;
     string dest=Path.Combine(dir,"voice");
     CheckVoicePlanInterruptions(fixtures,dir,dest);
     string[] requests=new string[16];int count=0;
     Action<VoicePart,string> copy=(part,path)=>{
       requests[count++]=part.name;
       File.Copy(Path.Combine(fixtures,part.name),path);
     };
     Action<CancellationToken,Action<VoicePart,string>> run=(token,fetch)=>
       Task.Run(()=>InstallOrRecoverVoice(dest,token,plan=>ExecuteFixturePlan(plan,dest,token,(part,path)=>{
         fetch(part,path);return Task.FromResult(true);
       },s=>{}))).GetAwaiter().GetResult();
     Action<VoicePart,string> never=(part,path)=>{throw new Exception("unexpected download: "+part.name);};
     foreach(string failure in new[]{"disk","bad-model","denied","extraction-space"}){
       var fresh=new VoiceRepairPlan();
       try{
         Task.Run(()=>ExecuteFixturePlan(fresh,dest,none,(part,path)=>{
           if(part.engine||failure=="extraction-space")File.Copy(Path.Combine(fixtures,part.name),path);
           else{
             File.WriteAllText(path,"partial model");
             if(failure=="disk")throw new IOException("simulated disk full");
             if(failure=="denied")throw new UnauthorizedAccessException("simulated deny");
           }
           return Task.FromResult(true);
         },s=>{throw new Exception("unexpected extraction");},(ulong)VoiceInstallBytes(false)-1)).GetAwaiter().GetResult();
         throw new Exception("missing failure");
       }catch(Exception error){
         if(failure=="bad-model"?!(error is InvalidDataException):
            failure=="disk"?error.Message!="simulated disk full":
            failure=="denied"?error.Message!="simulated deny":!error.Message.Contains("空间不足"))throw;
       }
       var cached=Directory.GetDirectories(dir,"download-*");
       var recovered=PrepareVoiceRepair(dest,none);
       Assert(!Directory.Exists(dest)&&cached.Length==1&&recovered.engine.archive!=null&&
         recovered.model.Missing==(failure!="extraction-space")&&
         Directory.GetFiles(cached[0]).Length==(failure=="extraction-space"?2:1),
         "verified downloads survive "+failure+" without promoting a partial tree");
       ReleaseVoiceDownloads(cached[0]);
     }
     try{
       run(none,(part,path)=>{
         if(part.engine){copy(part,path);return;}
         File.WriteAllText(path,"interrupted");throw new WebException("fixture outage",WebExceptionStatus.ReceiveFailure);
       });
       throw new Exception("outage accepted");
     }catch(WebException e){if(e.Status!=WebExceptionStatus.ReceiveFailure)throw;}
     string[] folders=Directory.GetDirectories(dir,"download-*");
     string first=folders[0],engine=Path.Combine(first,"vosk.zip");
     Assert(count==1&&folders.Length==1&&Directory.GetFiles(first).Length==1&&new FileInfo(engine).Length==engineBytes&&
       !Directory.Exists(dest),"outage retained verified engine only");
     var modelOnly=PrepareVoiceRepair(dest,none);
     Assert(modelOnly.engine.archive==engine&&modelOnly.model.Missing,"next attempt requests only cn.zip");
     try{
       using(modelOnly.model.Open(first,new byte[32],new CancellationToken(true))){}
       throw new Exception("cancelled open accepted");
     }catch(OperationCanceledException){Assert(true,"cancel checked before missing component metadata");}
     CheckPartBudget(dir,modelOnly,166231375);
     using(var stop=new CancellationTokenSource()){
       try{
         run(stop.Token,(part,path)=>{
           if(part.engine)throw new Exception("unnecessary engine");
           File.WriteAllText(path,"cancelled");stop.Cancel();
         });throw new Exception("cancellation accepted");
       }catch(OperationCanceledException){}
       Assert(File.Exists(engine)&&Directory.GetDirectories(dir,"download-*").Length==1&&!Directory.Exists(dest),
         "cancellation removes this attempt, leaves earlier verified input");
     }
     string second=Directory.CreateDirectory(Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"))).FullName;
     string model=Path.Combine(second,"cn.zip");
     File.Copy(Path.Combine(fixtures,"cn.zip"),model);
     string unknown=Path.Combine(first,"personal.txt");File.WriteAllText(unknown,"keep");
     File.WriteAllText(dest,"occupied");
     FileRefusal(()=>run(none,never),"占用","occupied destination blocked before staging");
     if(File.ReadAllText(dest)!="occupied")throw new Exception("destination changed");
     File.Delete(dest);
     var offline=PrepareVoiceRepair(dest,none);
     Assert(offline.engine.archive==engine&&offline.model.archive==model&&offline.DownloadBytes==0,"pair assembled from two different attempts");
     int initial;
     using(var stream=File.Open(engine,FileMode.Open,FileAccess.ReadWrite)){
       initial=stream.ReadByte();stream.Position=0;stream.WriteByte((byte)(initial^1));
     }
     FileRefusal(()=>Task.Run(()=>ExecuteVoicePlan(offline,dest,none,null,s=>{})).GetAwaiter().GetResult(),
       "校验失败","cached archive changed after planning rejected on the extraction handle");
     Assert(!Directory.Exists(dest)&&File.Exists(model)&&Directory.GetDirectories(dir,"download-*").Length==2,"no partial installation after changed input");
     var pendingEngine=Path.Combine(first,Guid.NewGuid().ToString("N")+".part");
     var pendingModel=Path.Combine(second,Guid.NewGuid().ToString("N")+".part");
     var unnamed=Path.Combine(second,"personal.part");
     File.Move(engine,pendingEngine);File.Move(model,unnamed);
     var rejected=PrepareVoiceRepair(dest,none);
     Assert(rejected.DownloadBytes==engineBytes+modelBytes&&File.Exists(unnamed)&&File.Exists(pendingEngine),
       "same-size invalid pending engine and unrelated valid model ignored");
     File.Move(unnamed,pendingModel);
     File.WriteAllText(engine,"occupied");
     using(var stream=File.OpenWrite(pendingEngine))stream.WriteByte((byte)initial);
     using(var held=File.Open(pendingEngine,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
       var partial=PrepareVoiceRepair(dest,none);
       Assert(partial.DownloadBytes==engineBytes&&partial.model.archive==pendingModel,"locked pending archive skipped independently");
     }
     var recoveredPending=PrepareVoiceRepair(dest,none);
     Assert(recoveredPending.engine.archive==pendingEngine&&recoveredPending.model.archive==pendingModel&&
       recoveredPending.RequiredBytes==VoiceInstallBytes(false),"two complete pending archives reused without extra download space");
     run(none,never);
     Assert(VoiceStageVerified(dest,none)&&File.ReadAllText(engine)=="occupied"&&!File.Exists(pendingEngine)&&
       !File.Exists(pendingModel)&&!Directory.Exists(second)&&File.ReadAllText(unknown)=="keep",
       "pending recovery kept occupied cache and unrelated data, released only verified inputs");
     File.Delete(engine);
     // Restore the ordinary split-cache case independently.
     RemoveVoiceStageEntries(dest,"");
     if(Directory.Exists(dest))throw new Exception("unexpected pending install contents");
     Directory.CreateDirectory(second);
     File.Copy(Path.Combine(fixtures,"vosk.zip"),engine);
     File.Copy(Path.Combine(fixtures,"cn.zip"),model);
     run(none,never);
     Assert(VoiceStageVerified(dest,none)&&File.ReadAllText(unknown)=="keep"&&!File.Exists(engine)&&!Directory.Exists(second),
       "offline split recovery released both inputs and kept unrelated files");
     string dll=Path.Combine(dest,"libwinpthread-1.dll");
     string config=Path.Combine(dest,"vosk-model-small-cn-0.22","conf","mfcc.conf");
     var valid=File.ReadAllBytes(dll);
     var bad=(byte[])valid.Clone();bad[0]^=1;
     File.WriteAllBytes(dll,bad);
     var engineOnly=PrepareVoiceRepair(dest,none);
     Assert(engineOnly.engine.Missing&&engineOnly.model.AllFrom(dest),"same-length engine damage reuses verified installed model");
     CheckPartBudget(dir,engineOnly,136330217);
     FileStream busy=null;
     try{
       run(none,(part,path)=>{
         copy(part,path);
         busy=File.Open(config,FileMode.Open,FileAccess.Read,FileShare.None);
       });
       throw new Exception("locked model accepted");
     }catch(IOException){if(busy==null)throw;}
     finally{if(busy!=null)busy.Dispose();}
     var retryEngine=PrepareVoiceRepair(dest,none);
     Assert(retryEngine.DownloadBytes==0&&retryEngine.engine.archive!=null&&retryEngine.model.AllFrom(dest)&&
       !Directory.Exists(Path.Combine(Path.GetDirectoryName(retryEngine.engine.archive),"stage"))&&
       Directory.GetDirectories(dir,"voice.incomplete-*").Length==0,
       "locked model during extraction kept the verified engine only, no partial tree");
     run(none,never);
     var backups=Directory.GetDirectories(dir,"voice.incomplete-*");
     Assert(count==2&&requests[1]=="vosk.zip"&&VoiceStageVerified(dest,none)&&backups.Length==1&&
       File.ReadAllBytes(Path.Combine(backups[0],"libwinpthread-1.dll"))[0]==bad[0],
       "engine-only repair retained previous tree and downloaded no model");
     var damaged=File.ReadAllBytes(config);damaged[0]^=1;File.WriteAllBytes(config,damaged);
     var combined=PrepareVoiceRepair(dest,none);
     const string configKey="vosk-model-small-cn-0.22/conf/mfcc.conf";
     Assert(combined.DownloadBytes==0&&combined.engine.AllFrom(dest)&&combined.model.SourceFor(configKey)==backups[0]&&
       combined.model.SourceFor(voiceReadme)==dest,"missing model file recovered from previous tree, current model and engine reused");
     Assert(combined.gap==configKey&&combined.StageBytes==153,"single damaged model config stages 153 bytes");
     CheckPartBudget(dir,combined,153);
     Action<ulong> replace=size=>Task.Run(()=>ExecuteVoicePlan(combined,dest,none,null,s=>{},size)).GetAwaiter().GetResult();
     FileRefusal(()=>replace(152),"空间不足","damaged config requires full 153 byte staging allowance");
     var later=(byte[])damaged.Clone();later[1]^=1;
     File.WriteAllBytes(config,later);
     FileRefusal(()=>replace(153),"已变化","late same-length config edit refused");
     Assert(File.ReadAllBytes(config).SequenceEqual(later),"later config edit preserved");
     File.Delete(config);
     FileRefusal(()=>replace(153),"已变化","changed patch cannot become missing file repair");
     File.WriteAllBytes(config,damaged);
     using(var held=File.Open(config,FileMode.Open,FileAccess.Read,FileShare.Read)){
       try{replace(153);throw new Exception("locked original unexpectedly replaced");}
       catch(IOException){}
     }
     Assert(File.ReadAllBytes(config).SequenceEqual(damaged)&&Directory.GetDirectories(dir,"voice.incomplete-*").Length==1,
       "locked damaged file keeps original and leaves no empty backup");
     string stray=Path.Combine(backups[0],"unknown.dll");
     File.WriteAllText(stray,"do not load");
     modelOnly=PrepareVoiceRepair(dest,none);
     Assert(modelOnly.model.Missing&&modelOnly.engine.AllFrom(dest),"same-length model damage reuses verified installed engine");
     CheckPartBudget(dir,modelOnly,modelBytes+153);
     FileRefusal(()=>run(none,(part,path)=>{
       copy(part,path);File.WriteAllBytes(dll,bad);
     }),"校验失败","reused installed files changed during mock fetch, staged digest refused");
     Assert(Directory.GetDirectories(dir,"voice.incomplete-*").Length==1&&File.ReadAllBytes(config)[0]==damaged[0]&&
       Directory.GetDirectories(dir,"download-*").Length==2,"failed staging leaves original in place, no extra backup");
     File.WriteAllBytes(dll,valid);
     var retryModel=PrepareVoiceRepair(dest,none);
     Assert(retryModel.DownloadBytes==0&&retryModel.model.archive!=null&&retryModel.engine.AllFrom(dest)&&
       !Directory.Exists(Path.Combine(Path.GetDirectoryName(retryModel.model.archive),"stage")),
       "failed final digest kept verified model without the rejected tree");
     using(var stop=new CancellationTokenSource()){
       try{
         Task.Run(()=>ExecuteVoicePlan(retryModel,dest,stop.Token,null,s=>stop.Cancel())).GetAwaiter().GetResult();
         throw new Exception("cancel before extraction accepted");
       }catch(OperationCanceledException){}
       Assert(File.Exists(retryModel.model.archive)&&Directory.GetDirectories(dir,"download-*").Length==2&&
         File.ReadAllBytes(config)[0]==damaged[0],"cancel before extraction preserved earlier cache and original");
     }
     using(var holdEngine=File.Open(dll,FileMode.Open,FileAccess.Read,FileShare.Read))run(none,never);
     string repairedBackup=Directory.GetDirectories(dir,"voice.incomplete-*").Single(folder=>folder!=backups[0]);
     Assert(File.ReadAllBytes(Path.Combine(repairedBackup,configKey)).SequenceEqual(damaged)&&
       Directory.GetFiles(repairedBackup,"*",SearchOption.AllDirectories).Length==1,
       "single-file repair preserves damaged bytes only and does not move the locked engine");
     Assert(count==3&&requests[2]=="cn.zip"&&VoiceStageVerified(dest,none)&&
       Directory.GetDirectories(dir,"download-*").Length==1&&
       Directory.GetDirectories(dir,"voice.incomplete-*").Length==2,"model-only offline retry verified all files and released cache");
     run(none,never);
     Assert(Directory.GetDirectories(dir,"voice.incomplete-*").Length==2&&File.ReadAllText(unknown)=="keep",
       "healthy retry does not grow backups or touch unrelated files");
     File.Delete(stray);
     File.WriteAllBytes(config,damaged);
     string stageDir=Directory.CreateDirectory(Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"))).FullName;
     string half=Path.Combine(stageDir,"stage");
     Directory.Move(dest,half);
     var salvage=PrepareVoiceRepair(dest,none);
     Assert(salvage.engine.AllFrom(half)&&salvage.model.SourceFor(configKey)==backups[0]&&
       salvage.model.SourceFor(voiceReadme)==half&&salvage.DownloadBytes==0,
       "missing destination reconstructed from partial stage and previous tree");
     run(none,never);
     Assert(VoiceStageVerified(dest,none)&&Directory.Exists(half)&&File.ReadAllBytes(Path.Combine(backups[0],"libwinpthread-1.dll"))[0]==bad[0]&&
       Directory.GetDirectories(dir,"voice.incomplete-*").Length==2&&File.ReadAllText(unknown)=="keep",
       "reconstructed tree fully verified offline, all earlier inputs preserved");
     File.Copy(config,Path.Combine(half,configKey),true);
     Assert(VoiceStageVerified(half,none)&&!PromoteVerifiedVoice(half,dest,none)&&
       Directory.Exists(half)&&Directory.GetDirectories(dir,"voice.incomplete-*").Length==2,
       "healthy destination wins over a previously verified recovery tree");
     File.WriteAllBytes(Path.Combine(half,configKey),damaged);
     CheckTruncatedModel(fixtures,dir,dest);
   }finally{
     var created=new DirectoryInfo(dir);
     if(created.Parent.FullName!=parent||(created.Attributes&FileAttributes.ReparsePoint)!=0||
       (File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)throw new Exception("unexpected component test link");
     Directory.Delete(dir,true);
   }
 }
 static void CheckTruncatedModel(string fixtures,string dir,string dest){
   var none=CancellationToken.None;
   string dll=Path.Combine(dest,"libwinpthread-1.dll");
   foreach(var cause in new[]{"local","empty","archive"}){
     string key="vosk-model-small-cn-0.22/"+(cause=="archive"?"ivector/final.dubm":"conf/mfcc.conf");
     string path=Path.Combine(dest,key);
     var original=File.ReadAllBytes(path);
     var prefix=original.Take(cause=="empty"?0:cause=="local"?73:100123).ToArray();
     var backups=Directory.GetDirectories(dir,"voice.incomplete-*");
     string archive=null;
     if(cause=="archive"){
       string cache=Directory.CreateDirectory(Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"))).FullName;
       archive=Path.Combine(cache,"cn.zip");
       File.Copy(Path.Combine(fixtures,"cn.zip"),archive);
     }
     File.WriteAllBytes(path,prefix);
     var plan=PrepareVoiceRepair(dest,none);
     Assert(plan.gap==key&&plan.model.archive==archive&&plan.DownloadBytes==0&&plan.StageBytes==original.Length,
       "truncated "+cause+" sourceBytes="+prefix.Length+" stageBytes="+plan.StageBytes);
     CheckPartBudget(dir,plan,original.Length);
     Action<ulong> patch=space=>Task.Run(()=>ExecuteVoicePlan(plan,dest,none,null,s=>{},space)).GetAwaiter().GetResult();
     FileRefusal(()=>patch((ulong)original.Length-1),"空间不足","truncated "+cause+" one byte short refused");
     var extended=original.Take(prefix.Length+1).ToArray();
     File.WriteAllBytes(path,extended);
     FileRefusal(()=>patch((ulong)original.Length),"已变化","growing "+cause+" fragment refused");
     Assert(File.ReadAllBytes(path).SequenceEqual(extended)&&Directory.GetDirectories(dir,"voice.incomplete-*").Length==backups.Length,
       "growing "+cause+" file kept without backup");
     if(prefix.Length!=0){
       var changed=(byte[])prefix.Clone();changed[changed.Length-1]^=1;
       File.WriteAllBytes(path,changed);
       Assert(PrepareVoiceRepair(dest,none).gap==null,"unrelated short "+cause+" content not patched");
       FileRefusal(()=>patch((ulong)original.Length),"已变化","changed "+cause+" prefix refused before replacing");
     }
     File.WriteAllBytes(path,prefix);
     using(var hold=File.Open(dll,FileMode.Open,FileAccess.Read,FileShare.Read))
       patch((ulong)original.Length);
     string saved=Directory.GetDirectories(dir,"voice.incomplete-*").Except(backups).Single();
     Assert(File.ReadAllBytes(Path.Combine(saved,key)).SequenceEqual(prefix)&&
       Directory.GetFiles(saved,"*",SearchOption.AllDirectories).Length==1&&VoiceStageVerified(dest,none)&&
       (archive==null||!File.Exists(archive))&&PrepareVoiceRepair(dest,none)==null,
       "truncated "+cause+" recovered, fragment backed up once, healthy retry");
   }
 }
 static void CheckSplitFiles(string dir,string dest){
   var none=CancellationToken.None;
   int priorBackups=Directory.GetDirectories(dir,"voice.incomplete-*").Length;
   string half=Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"),"stage");
   string saved=dest+".incomplete-"+Guid.NewGuid().ToString("N");
   const string engineKey="libwinpthread-1.dll",modelKey="vosk-model-small-cn-0.22/conf/mfcc.conf";
   const string emptyKey="vosk-model-small-cn-0.22/ivector/online_cmvn.conf";
   Action<string,string> split=(key,root)=>{
     string file=Path.Combine(root,key);
     Directory.CreateDirectory(Path.GetDirectoryName(file));
     File.Move(Path.Combine(dest,key),file);
   };
   split(engineKey,half);split(emptyKey,half);split(modelKey,saved);split(voiceReadme,saved);
   var engine=Path.Combine(half,engineKey);var config=Path.Combine(saved,modelKey);
   var extra=Path.Combine(half,"extra.dll");
   File.WriteAllText(extra,"keep");
   var unsafePlan=PrepareVoiceRepair(dest,none);
   Assert(unsafePlan.DownloadBytes==engineBytes&&unsafePlan.engine.SourceFor(engineKey)==null&&
     unsafePlan.model.SourceFor(emptyKey)==null&&!unsafePlan.model.Missing&&File.ReadAllText(extra)=="keep",
     "split repair skips unexpected stage, synthesizes only pinned empty config without model download");
   using(var hold=File.Open(config,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
     Assert(PrepareVoiceRepair(dest,none).DownloadBytes==engineBytes+modelBytes,
       "missing nonempty config still requires a verified source");
   }
   File.Delete(extra);
   using(var hold=File.Open(engine,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
     var locked=PrepareVoiceRepair(dest,none);
     Assert(locked.DownloadBytes==engineBytes&&locked.model.SourceFor(emptyKey)==half,
       "locked engine input does not prevent local model repair");
   }
   var plan=PrepareVoiceRepair(dest,none);
   Assert(plan.DownloadBytes==0&&plan.GapCount==4&&plan.gap==voiceReadme&&plan.RequiredBytes==367142&&
     plan.engine.SourceFor(engineKey)==half&&plan.engine.SourceFor("libvosk.dll")==dest&&
     plan.model.SourceFor(emptyKey)==half&&plan.model.SourceFor(modelKey)==saved&&plan.model.SourceFor(voiceReadme)==saved,
     "split repair combines two broken components across three trees, README first, stagedBytes="+plan.StageBytes+" download=0");
   Action attempt=()=>Task.Run(()=>ExecuteVoicePlan(plan,dest,none,null,s=>{})).GetAwaiter().GetResult();
   File.WriteAllText(extra,"changed");
   FileRefusal(attempt,"已变化","layout changed after split planning");
   File.Delete(extra);
   var original=File.ReadAllBytes(config);var damaged=(byte[])original.Clone();damaged[0]^=1;
   File.WriteAllBytes(config,damaged);
   FileRefusal(attempt,"校验失败","same-length change after split planning refused before swap");
   Assert(PrepareVoiceRepair(dest,none).DownloadBytes==modelBytes&&Directory.GetDirectories(dir,"download-*").Length==2&&
     File.Exists(engine)&&!File.Exists(Path.Combine(dest,engineKey)),"failed split repair preserved sources and removed failed stage");
   File.WriteAllBytes(config,original);
   Task.Run(()=>InstallOrRecoverVoice(dest,none,p=>{throw new Exception("unexpected network");})).GetAwaiter().GetResult();
   Assert(VoiceStageVerified(dest,none)&&File.Exists(engine)&&File.Exists(config)&&
     File.Exists(Path.Combine(half,emptyKey))&&File.Exists(Path.Combine(saved,voiceReadme))&&
     Directory.GetDirectories(dir,"voice.incomplete-*").Length==priorBackups+1,
     "split repair validated entire tree and retained all previous inputs without a new backup");
 }
 static void CheckMixedVoiceBranches(string fixtures,string dir,string dest){
   var none=CancellationToken.None;
   const string root="vosk-model-small-cn-0.22/";
   const string library="libwinpthread-1.dll",other="libgcc_s_seh-1.dll";
   const string folder=root+"conf",empty=root+"ivector/online_cmvn.conf";
   var cache=Directory.CreateDirectory(Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"))).FullName;
   var source=Directory.CreateDirectory(Path.Combine(cache,"stage")).FullName;
   int backups=Directory.GetDirectories(dir,"voice.incomplete-*").Length;
   foreach(var key in new[]{library,empty}){
     string path=Path.Combine(source,key);
     Directory.CreateDirectory(Path.GetDirectoryName(path));
     File.Move(Path.Combine(dest,key),path);
   }
   var noSources=new VoiceRepairPlan();
   noSources.FindGap(dest,new byte[65536],none);
   Assert(noSources.GapCount==2&&noSources.Needs(noSources.engine)&&!noSources.Needs(noSources.model)&&
     noSources.StageBytes==366907&&noSources.DownloadBytes==engineBytes,"missing DLL plus empty config skips model archive");
   File.Move(Path.Combine(dest,other),Path.Combine(source,other));
   Directory.Move(Path.Combine(dest,folder),Path.Combine(source,folder));
   var plan=PrepareVoiceRepair(dest,none);
   Assert(plan.GapCount==4&&plan.gap==folder&&plan.DownloadBytes==0&&plan.StageBytes==973774,
     "mixed local repair stages model directory, empty config and two native dependencies, bytes="+plan.StageBytes);
   CheckPartBudget(dir,plan,973774);
   var last=Path.Combine(source,library);
   var valid=File.ReadAllBytes(last);var bad=(byte[])valid.Clone();bad[0]^=1;
   File.WriteAllBytes(last,bad);
   Action attempt=()=>Task.Run(()=>ExecuteVoicePlan(plan,dest,none,null,s=>{})).GetAwaiter().GetResult();
   FileRefusal(attempt,"校验失败","mixed last library corrupt before first rename");
   File.WriteAllBytes(last,valid);
   var occupied=Path.Combine(dest,library);
   File.WriteAllBytes(occupied,bad);
   FileRefusal(attempt,"已变化","mixed late occupant refused");
   Assert(!Directory.Exists(Path.Combine(dest,folder))&&!File.Exists(Path.Combine(dest,other))&&
     File.ReadAllBytes(occupied).SequenceEqual(bad)&&PrepareVoiceRepair(dest,none).gap==null,
     "damaged native library still requires whole-tree repair");
   File.Delete(occupied);
   var work=Directory.CreateDirectory(Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"))).FullName;
   using(var stop=new CancellationTokenSource()){
     try{
       plan.AddMissing(work,Path.Combine(work,"stage"),dest,stop.Token,(a,b)=>{Directory.Move(a,b);stop.Cancel();});
       throw new Exception("mixed cancellation not observed");
     }catch(OperationCanceledException){}
   }
   var retry=PrepareVoiceRepair(dest,none);
   Assert(Directory.Exists(Path.Combine(dest,folder))&&!File.Exists(occupied)&&!File.Exists(Path.Combine(dest,other))&&
     !File.Exists(Path.Combine(dest,empty))&&retry.GapCount==3&&retry.DownloadBytes==0&&retry.StageBytes==973332,
     "mixed cancellation before native files; resumed bytes="+retry.StageBytes);
   Task.Run(()=>ExecuteVoicePlan(retry,dest,none,null,s=>{},973332)).GetAwaiter().GetResult();
   Assert(VoiceStageVerified(dest,none)&&File.Exists(last)&&File.ReadAllBytes(occupied).SequenceEqual(valid),
     "mixed resume preserved sources and verified complete installation");
   foreach(string path in new[]{work,cache}){RemoveVoiceStage(path);RemoveEmptyVoiceDirectory(path);}

   // Keep the old files outside all cache and backup locations. Mock both
   // downloads using only the pinned fixture archives in project scratch.
   File.Move(occupied,Path.Combine(dir,"mixed-saved-library"));
   File.Move(Path.Combine(dest,folder,"mfcc.conf"),Path.Combine(dir,"mixed-saved-config"));
   var both=PrepareVoiceRepair(dest,none);
   const int payload=367060;
   Assert(both.GapCount==2&&both.DownloadBytes==engineBytes+modelBytes&&both.StageBytes==payload&&
     both.RemainingBytes(both.engine)==engineBytes+modelBytes+payload&&both.RemainingBytes(both.model)==modelBytes+payload,
     "mixed missing sources budget both archives and only missing payload");
   CheckPartBudget(dir,both,engineBytes+modelBytes+payload);
   int requests=0;
   Task.Run(()=>ExecuteFixturePlan(both,dest,none,(part,path)=>{
     if(part.engine!=(requests++==0))throw new Exception("duplicate or unordered archive");
     File.Copy(Path.Combine(fixtures,part.name),path);
     return Task.FromResult(true);
   },s=>{},payload,part=>(ulong)(part.engine?engineBytes+modelBytes+payload:modelBytes+payload))).GetAwaiter().GetResult();
   Assert(requests==2&&VoiceStageVerified(dest,none)&&PrepareVoiceRepair(dest,none)==null&&
     Directory.GetDirectories(dir,"voice.incomplete-*").Length==backups,
     "mixed two mock archives verified, no backup, healthy retry, stagedBytes="+payload);
 }
 static void CheckModelBranch(string fixtures,string dir,string dest){
   var none=CancellationToken.None;
   const string key="vosk-model-small-cn-0.22";
   const string empty="ivector/online_cmvn.conf";
   const long payload=68292271;
   var work=Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"));
   var stage=Directory.CreateDirectory(Path.Combine(work,"stage")).FullName;
   var source=Path.Combine(stage,key);var target=Path.Combine(dest,key);
   int backups=Directory.GetDirectories(dir,"voice.incomplete-*").Length;
   Directory.Move(target,source);
   File.Delete(Path.Combine(source,empty));
   string info=Path.Combine(stage,voiceReadme);
   var original=File.ReadAllBytes(info);
   var damaged=(byte[])original.Clone();damaged[0]^=1;
   File.WriteAllBytes(info,damaged);
   var fetch=PrepareVoiceRepair(dest,none);
   Assert(fetch.gap==key&&fetch.DownloadBytes==modelBytes&&fetch.StageBytes==payload,
     "missing model branch requests only model when local README is damaged");
   CheckPartBudget(dir,fetch,payload+modelBytes);
   File.WriteAllBytes(info,original);
   var plan=PrepareVoiceRepair(dest,none);
   Assert(plan.gap==key&&plan.DownloadBytes==0&&plan.model.SourceFor(voiceReadme)==stage,
     "whole model recovered from interrupted stage without empty config");
   CheckPartBudget(dir,plan,payload);
   Action<ulong> attempt=space=>Task.Run(()=>ExecuteVoicePlan(plan,dest,none,null,s=>{},space)).GetAwaiter().GetResult();
   FileRefusal(()=>attempt(payload-1),"空间不足","one byte short including README refused before extraction");
   using(var stop=new CancellationTokenSource()){
     try{Task.Run(()=>ExecuteVoicePlan(plan,dest,stop.Token,null,s=>stop.Cancel())).GetAwaiter().GetResult();
       throw new Exception("cancelled model branch promoted");}catch(OperationCanceledException){}
   }
   File.WriteAllBytes(info,damaged);
   FileRefusal(()=>attempt(payload),"校验失败","changed model README refused before publishing");
   Assert(!Directory.Exists(target)&&!File.Exists(Path.Combine(source,empty)),"failed branch left engine and source separate");
   File.WriteAllBytes(info,original);
   attempt(payload);
   Assert(VoiceStageVerified(dest,none)&&new FileInfo(Path.Combine(target,empty)).Length==0&&
     Directory.GetDirectories(dir,"voice.incomplete-*").Length==backups&&File.Exists(info)&&!File.Exists(Path.Combine(source,empty)),
     "atomic model branch restored, original input preserved, stagedBytes="+payload+" savedBytes="+(VoiceInstallBytes(false)-payload));
   RemoveVoiceStage(work);RemoveEmptyVoiceDirectory(work);
   // Exercise extraction from the pinned local fixture independently of
   // the interrupted-tree source. Leave all engine files in place.
   Directory.CreateDirectory(stage);
   Directory.Move(target,source);
   RemoveVoiceStage(work);
   File.Copy(Path.Combine(fixtures,"cn.zip"),Path.Combine(work,"cn.zip"));
   plan=PrepareVoiceRepair(dest,none);
   Assert(plan.gap==key&&plan.model.archive!=null&&plan.RequiredBytes==payload,
     "cached model archive counts only expanded model bytes");
   attempt(payload);
   Assert(VoiceStageVerified(dest,none)&&!Directory.Exists(work)&&
     Directory.GetDirectories(dir,"voice.incomplete-*").Length==backups,
     "archive restored model with README, cache released after verification, no duplicate engine");
 }
 static void CheckMultipleVoiceBranches(string dir,string dest){
   var none=CancellationToken.None;
   const string root="vosk-model-small-cn-0.22/";
   const string folder=root+"conf",file=root+"ivector/splice.conf",empty=root+"ivector/online_cmvn.conf";
   int backups=Directory.GetDirectories(dir,"voice.incomplete-*").Length;
   string cache=Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"));
   string source=Path.Combine(cache,"stage");
   Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(source,file)));
   Directory.Move(Path.Combine(dest,folder),Path.Combine(source,folder));
   foreach(string key in new[]{file,empty})File.Move(Path.Combine(dest,key),Path.Combine(source,key));
   var plan=PrepareVoiceRepair(dest,none);
   Assert(plan.GapCount==3&&plan.DownloadBytes==0&&plan.StageBytes==477,"multiple gaps: 3 branches, 477 staged bytes, no download");
   CheckPartBudget(dir,plan,477);
   Action<ulong> run=space=>Task.Run(()=>ExecuteVoicePlan(plan,dest,none,null,s=>{},space)).GetAwaiter().GetResult();
   FileRefusal(()=>run(476),"空间不足","multiple gaps one byte short before staging");
   string last=Path.Combine(dest,file),original=Path.Combine(source,file);
   var bytes=File.ReadAllBytes(original);var changed=(byte[])bytes.Clone();changed[0]^=1;
   File.WriteAllBytes(original,changed);
   FileRefusal(()=>run(477),"校验失败","multiple gaps damaged last source prevents first rename");
   File.WriteAllBytes(original,bytes);
   File.WriteAllText(last,"keep");
   FileRefusal(()=>run(477),"已变化","multiple gaps late occupant refused");
   Assert(File.ReadAllText(last)=="keep"&&!Directory.Exists(Path.Combine(dest,folder))&&!File.Exists(Path.Combine(dest,empty)),
     "multiple gaps late file preserved without publishing earlier branches");
   File.Delete(last);
   string work=Directory.CreateDirectory(Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"))).FullName;
   using(var stop=new CancellationTokenSource()){
     try{
       plan.AddMissing(work,Path.Combine(work,"stage"),dest,stop.Token,(a,b)=>{Directory.Move(a,b);stop.Cancel();});
       throw new Exception("ignored branch cancellation");
     }catch(OperationCanceledException){}
   }
   Assert(Directory.Exists(Path.Combine(dest,folder))&&!File.Exists(last)&&!File.Exists(Path.Combine(dest,empty)),
     "multiple gaps cancel after first verified directory");
   var retry=PrepareVoiceRepair(dest,none);
   Assert(retry.GapCount==2&&retry.DownloadBytes==0&&retry.StageBytes==35,"multiple gaps resumed with only 35 bytes");
   Task.Run(()=>ExecuteVoicePlan(retry,dest,none,null,s=>{},35)).GetAwaiter().GetResult();
   Assert(VoiceStageVerified(dest,none)&&PrepareVoiceRepair(dest,none)==null&&File.Exists(original)&&
     Directory.GetDirectories(dir,"voice.incomplete-*").Length==backups,"multiple gaps complete, no new backup, healthy retry");
   foreach(string path in new[]{work,cache}){RemoveVoiceStage(path);RemoveEmptyVoiceDirectory(path);}
 }
 static void CheckVoiceBranch(string dir,string dest){
   const string key="vosk-model-small-cn-0.22/conf";
   var none=CancellationToken.None;
   string branch=Path.Combine(dest,key);
   string work=Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"));
   string source=Path.Combine(work,"stage",key);
   int backups=Directory.GetDirectories(dir,"voice.incomplete-*").Length;
   Directory.CreateDirectory(Path.GetDirectoryName(source));
   Directory.Move(branch,source);
   var plan=PrepareVoiceRepair(dest,none);
   Assert(plan.gap==key&&plan.DownloadBytes==0,"two missing configs share one recoverable directory");
   CheckPartBudget(dir,plan,442);
   Action<ulong> attempt=bytes=>Task.Run(()=>ExecuteVoicePlan(plan,dest,none,null,s=>{},bytes)).GetAwaiter().GetResult();
   FileRefusal(()=>attempt(441),"空间不足","directory repair refuses one byte short");
   using(var stop=new CancellationTokenSource()){
     try{Task.Run(()=>ExecuteVoicePlan(plan,dest,stop.Token,null,s=>stop.Cancel())).GetAwaiter().GetResult();
       throw new Exception("missing directory cancellation");}catch(OperationCanceledException){}
   }
   Assert(!Directory.Exists(branch)&&Directory.GetFiles(source).Length==2,"no partial config directory after cancellation");
   string config=Path.Combine(source,"model.conf");
   byte[] original=File.ReadAllBytes(config),bad=(byte[])original.Clone();bad[0]^=1;
   File.WriteAllBytes(config,bad);
   FileRefusal(()=>attempt(442),"校验失败","same-size damage in second config blocks entire directory");
   File.WriteAllBytes(config,original);
   Assert(!Directory.Exists(branch),"no first config published before second digest");
   Directory.CreateDirectory(branch);
   string marker=Path.Combine(branch,"desktop.ini");
   File.WriteAllText(marker,"keep");
   FileRefusal(()=>attempt(442),"已变化","late directory arrival prevents merge");
   Assert(File.ReadAllText(marker)=="keep"&&Directory.GetFiles(branch).Length==1,"late directory untouched");
   File.Delete(marker);Directory.Delete(branch);
   attempt(442);
   Assert(VoiceStageVerified(dest,none)&&Directory.GetFiles(source).Length==2&&
     Directory.GetDirectories(dir,"voice.incomplete-*").Length==backups,"atomic config directory repair staged 442 bytes without backup");
   RemoveVoiceStage(work);RemoveEmptyVoiceDirectory(work);
 }
 static void CheckSingleVoiceGap(string fixtures,string dir,string dest){
   var none=CancellationToken.None;
   const string emptyKey="vosk-model-small-cn-0.22/ivector/online_cmvn.conf";
   const string key="vosk-model-small-cn-0.22/conf/mfcc.conf";
   const string dll="libwinpthread-1.dll";
   string empty=Path.Combine(dest,emptyKey),config=Path.Combine(dest,key),engine=Path.Combine(dest,dll);
   int backups=Directory.GetDirectories(dir,"voice.incomplete-*").Length;
   int prior=Directory.GetDirectories(dir,"download-*").Length;
   Action repair=()=>Task.Run(()=>InstallOrRecoverVoice(dest,none,p=>{throw new Exception("unexpected network");})).GetAwaiter().GetResult();
   File.Delete(empty);
   var plan=PrepareVoiceRepair(dest,none);
   Assert(plan.gap==emptyKey&&plan.RequiredBytes==0,"known empty config needs no model archive or payload allocation");
   repair();
   Assert(File.Exists(empty)&&new FileInfo(empty).Length==0&&VoiceStageVerified(dest,none),"empty config regenerated and hashed");
   string cache=Directory.CreateDirectory(Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"))).FullName;
   string source=Path.Combine(cache,"stage",key);
   Directory.CreateDirectory(Path.GetDirectoryName(source));
   File.Move(config,source);
   plan=PrepareVoiceRepair(dest,none);
   Assert(plan.gap==key&&plan.DownloadBytes==0&&plan.model.SourceFor(key)==Path.Combine(cache,"stage"),
     "one absent config uses verified interrupted extraction");
   CheckPartBudget(dir,plan,153);
   Action attempt=()=>Task.Run(()=>ExecuteVoicePlan(plan,dest,none,null,s=>{},153)).GetAwaiter().GetResult();
   FileRefusal(()=>Task.Run(()=>ExecuteVoicePlan(plan,dest,none,null,s=>{},152)).GetAwaiter().GetResult(),
     "空间不足","single config refuses one byte short before staging");
   using(var stop=new CancellationTokenSource()){
     try{Task.Run(()=>ExecuteVoicePlan(plan,dest,stop.Token,null,s=>stop.Cancel())).GetAwaiter().GetResult();
       throw new Exception("missing cancellation");}catch(OperationCanceledException){}
   }
   Assert(!File.Exists(config)&&File.Exists(source),"single file cancellation leaves original and cache unchanged");
   File.WriteAllText(config,"occupied");
   FileRefusal(attempt,"已变化","late arrival never overwritten");
   Assert(File.ReadAllText(config)=="occupied"&&PrepareVoiceRepair(dest,none).gap==null,"existing damaged file requires full swap");
   File.Delete(config);
   var original=File.ReadAllBytes(source);var changed=(byte[])original.Clone();changed[0]^=1;
   File.WriteAllBytes(source,changed);
   FileRefusal(attempt,"校验失败","same-size changed source refused before publishing");
   File.WriteAllBytes(source,original);
   var data=File.ReadAllBytes(engine);var invalid=(byte[])data.Clone();invalid[0]^=1;
   File.WriteAllBytes(engine,invalid);
   FileRefusal(attempt,"已变化","other installed file changed after gap planning");
   Assert(!File.Exists(config)&&PrepareVoiceRepair(dest,none).gap==null,"missing plus corrupt falls back to whole tree");
   File.WriteAllBytes(engine,data);
   attempt();
   Assert(VoiceStageVerified(dest,none)&&File.Exists(source),"config restored in 153 staged bytes and prior source retained");
   File.Move(source,Path.Combine(dir,"saved-config"));
   RemoveVoiceStage(cache);RemoveEmptyVoiceDirectory(cache);
   File.Delete(engine);
   plan=PrepareVoiceRepair(dest,none);
   Assert(plan.gap==dll&&plan.DownloadBytes==engineBytes&&plan.StageBytes==data.Length,"missing DLL requests only wheel");
   CheckPartBudget(dir,plan,engineBytes+data.Length);
   int requests=0;
   Task.Run(()=>ExecuteFixturePlan(plan,dest,none,(part,path)=>{
     if(!part.engine||++requests!=1)throw new Exception("incorrect mock component");
     File.Copy(Path.Combine(fixtures,part.name),path);return Task.FromResult(true);
   },s=>{},(ulong)data.Length)).GetAwaiter().GetResult();
   repair();
   Assert(requests==1&&VoiceStageVerified(dest,none)&&File.ReadAllBytes(engine).SequenceEqual(data)&&
     Directory.GetDirectories(dir,"voice.incomplete-*").Length==backups&&Directory.GetDirectories(dir,"download-*").Length==prior,
     "single DLL repair and healthy retry leave no extra backup or download directory");
 }
 public static void CheckArchiveRecovery(string fixtures,string work){
   foreach(bool download in new[]{false,true}){
     long bytes=download?180228971:122332621;
     Assert(VoiceInstallBytes(download)==bytes,"additional bytes for download="+download+" bytes="+bytes);
     CheckVoiceSpace(work,download,(ulong)bytes);
     try{CheckVoiceSpace(work,download,(ulong)bytes-1);throw new Exception("short disk budget accepted");}
     catch(IOException e){if(!e.Message.Contains("空间不足"))throw;}
     Assert(true,"one byte below payload blocked before extraction, download="+download);
   }
   var parent=Path.GetFullPath(work);
   var dir=Path.GetFullPath(Path.Combine(parent,"archives-"+Guid.NewGuid().ToString("N")));
   if(Path.GetDirectoryName(dir)!=parent||Directory.Exists(dir)||(File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)
     throw new Exception("invalid archive scratch path");
   Directory.CreateDirectory(dir);
   try{
     var none=CancellationToken.None;
     string dest=Path.Combine(dir,"voice");
     Directory.CreateDirectory(dest);
     string old=Path.Combine(dest,"original.txt");
     File.WriteAllText(old,"original");
     string config=Path.Combine(dir,"profile.json");
     File.WriteAllText(config,"unchanged");
     string interrupted=Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"));
     string partial=Path.Combine(interrupted,"stage");
     Directory.CreateDirectory(partial);
     string unknown=Path.Combine(partial,"extra.dll");
     File.WriteAllText(unknown,"old file");
     string wheel=Path.Combine(interrupted,"vosk.zip"),model=Path.Combine(interrupted,"cn.zip");
     File.Copy(Path.Combine(fixtures,"vosk.zip"),wheel);
     int downloads=0;
     long missing=0;
     Action<CancellationToken> recover=token=>Task.Run(()=>InstallOrRecoverVoice(dest,token,plan=>{
       missing=plan.DownloadBytes;
       downloads++;return Task.FromResult(true);
     })).GetAwaiter().GetResult();
     recover(none);
     Assert(downloads==1&&missing==modelBytes&&File.Exists(old)&&File.Exists(wheel),"partial pair preserved, only missing model requested");
     File.Copy(Path.Combine(fixtures,"cn.zip"),model);
     int first;
     using(var file=File.Open(model,FileMode.Open,FileAccess.ReadWrite)){
       first=file.ReadByte();file.Position=0;file.WriteByte((byte)(first^1));
     }
     recover(none);
     Assert(downloads==2&&missing==modelBytes&&File.Exists(old)&&VoiceArchivePair(interrupted)&&Directory.GetDirectories(dir).Length==2,
       "same-size damaged archive rejected before extraction");
     ReleaseVoiceArchive(interrupted,"cn.zip",modelDigest);
     Assert(File.Exists(model),"changed cache file not deleted");
     using(var file=File.OpenWrite(model))file.WriteByte((byte)first);
     using(var locked=File.Open(wheel,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
       Assert(PrepareVoiceRepair(dest,none).DownloadBytes==engineBytes&&File.Exists(old)&&File.Exists(model)&&File.Exists(wheel),
         "locked cache input requests only the engine without touching the destination");
     }
     try{recover(new CancellationToken(true));throw new Exception("cancelled recovery committed");}
     catch(OperationCanceledException){}
     Assert(downloads==2&&File.Exists(old)&&File.Exists(model)&&File.Exists(wheel),"cancel preserved old state and both archives");
     var timer=System.Diagnostics.Stopwatch.StartNew();
     recover(none);
     timer.Stop();
     Assert(downloads==2&&VoiceStageVerified(dest,none)&&!File.Exists(wheel)&&!File.Exists(model),
       "two verified archives recovered offline and released, elapsedMs="+timer.ElapsedMilliseconds);
     var original=Directory.GetDirectories(dir,"voice.incomplete-*");
     Assert(original.Length==1&&File.ReadAllText(Path.Combine(original[0],"original.txt"))=="original"&&
       File.ReadAllText(unknown)=="old file"&&!File.Exists(Path.Combine(dest,"extra.dll"))&&File.ReadAllText(config)=="unchanged",
       "previous installation, partial tree and configuration preserved separately");
     string extra=Path.Combine(dest,"extra.dll");
     File.WriteAllText(extra,"added after install");
     Assert(VoiceComplete(dest)&&!VoiceVerified(dest,none),"extra installed DLL rejected at load");
     File.Delete(extra);
     string metadata=Path.Combine(dest,"desktop.ini");
     File.WriteAllText(metadata,"metadata");
     Assert(VoiceVerified(dest,none)&&!VoiceStageVerified(dest,none),"shell metadata tolerated only after installation");
     File.Delete(metadata);
     // Occupy the name without touching the host or launching a locker.
     string ready=Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"));
     Directory.CreateDirectory(ready);
     string stage=Path.Combine(ready,"stage");
     Directory.Move(dest,stage);
     foreach(var name in new[]{"vosk.zip","cn.zip"})
       File.Copy(Path.Combine(fixtures,name),Path.Combine(ready,name));
     File.WriteAllText(dest,"occupied");
     try{CommitVoice(stage,dest,none);throw new Exception("unexpected replacement");}
     catch(VoiceSwapException){}
     Assert(File.ReadAllText(dest)=="occupied"&&VoiceStageVerified(stage,none)&&VoiceArchivePair(ready),
       "blocked swap leaves verified stage, cached downloads and destination intact");
     File.Delete(dest);
     recover(none);
     Assert(downloads==2&&VoiceVerified(dest,none)&&!Directory.Exists(ready)&&File.ReadAllText(config)=="unchanged",
       "later recovery uses ready stage and releases 57896350 cached bytes without download");
     File.WriteAllBytes(model,new byte[]{3,4});
     using(var hold=File.Open(wheel,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
       hold.WriteByte(31);
       ReleaseVoiceDownloads(interrupted);
     }
     Assert(File.Exists(wheel)&&File.ReadAllBytes(model).Length==2&&File.ReadAllText(unknown)=="old file",
       "locked, changed and unrelated leftovers preserved");
     recover(none);
     Assert(downloads==2&&Directory.GetDirectories(dir,"voice.incomplete-*").Length==1,
       "healthy retry creates no duplicate backup or download");
     CheckSingleVoiceGap(fixtures,dir,dest);
     CheckMultipleVoiceBranches(dir,dest);
     CheckVoiceBranch(dir,dest);
     CheckModelBranch(fixtures,dir,dest);
     CheckMixedVoiceBranches(fixtures,dir,dest);
     CheckSplitFiles(dir,dest);
   }finally{
     var created=new DirectoryInfo(dir);
     if(created.Parent.FullName!=parent||(created.Attributes&FileAttributes.ReparsePoint)!=0||
       (File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)throw new Exception("unexpected test link");
     Directory.Delete(dir,true);
   }
 }
 public static void CheckIsolatedRepair(string archives,string work){
   using(var cancel=new CancellationTokenSource())
   using(var input=new MemoryStream(new byte[200000]))
   using(var output=new CancelAfterWrite{cancel=cancel}){
     try{CopyVoiceBytes(input,output,new byte[65536],cancel.Token);throw new Exception("ignored cancellation");}
     catch(OperationCanceledException){}
     Assert(input.Position==65536&&output.Length==65536,"cancel after first 64 KiB");
   }
   string parent=Path.GetFullPath(work);
   string dir=Path.GetFullPath(Path.Combine(parent,"repair-"+Guid.NewGuid().ToString("N")));
   if(Path.GetDirectoryName(dir)!=parent||Directory.Exists(dir))throw new Exception("invalid scratch path");
   Directory.CreateDirectory(dir);
   try{
     string dest=Path.Combine(dir,"dest"),stage=Path.Combine(dir,"stage");
     Directory.CreateDirectory(dest);
     File.WriteAllText(Path.Combine(dest,"keep.txt"),"original");
     try{InstallVoice(dir,dest,new CancellationToken(true));throw new Exception("ignored early cancel");}
     catch(OperationCanceledException){}
     File.WriteAllBytes(Path.Combine(dir,"vosk.zip"),new byte[]{1,2});
     try{InstallVoice(dir,dest,CancellationToken.None);throw new Exception("bad archive accepted");}
     catch(InvalidDataException){}
     Assert(!Directory.Exists(stage)&&File.Exists(Path.Combine(dest,"keep.txt")),"early cancel and corrupt archive preserved original");
     try{ReplaceVoiceDirectory(stage,dest);throw new Exception("missing stage accepted");}
     catch(IOException){}
     Assert(File.ReadAllText(Path.Combine(dest,"keep.txt"))=="original"&&Directory.GetDirectories(dir,"dest.incomplete-*").Length==0,
       "failed promotion restored original directory");
     foreach(string reason in new[]{"cancel","denied","collision","rollback"}){
       Directory.CreateDirectory(stage);
       string candidate=Path.Combine(stage,"ready.txt");File.WriteAllText(candidate,"ready");
       using(var stop=new CancellationTokenSource()){
         int calls=0;
         try{
           ReplaceVoiceDirectory(stage,dest,stop.Token,(from,to)=>{
             calls++;
             if(calls==1){
               Directory.Move(from,to);
               if(reason=="cancel")stop.Cancel();
               if(reason=="collision")File.WriteAllText(dest,"occupied");
             }else if(from==stage)throw new UnauthorizedAccessException("swap denied");
             else if(reason=="rollback")throw new IOException("restore denied");
             else Directory.Move(from,to);
           });
           throw new Exception("swap unexpectedly accepted");
         }catch(OperationCanceledException){if(reason!="cancel")throw;}
         catch(UnauthorizedAccessException){if(reason!="denied")throw;}
         catch(VoiceSwapException fault){
           var errors=fault.InnerException as AggregateException;
           if(errors==null||errors.InnerExceptions.Count!=2||reason!="collision"&&reason!="rollback")throw;
         }
         var retained=Directory.GetDirectories(dir,"dest.incomplete-*");
         bool failed=reason=="collision"||reason=="rollback";
         Assert(calls==(reason=="cancel"||reason=="collision"?2:3)&&retained.Length==(failed?1:0)&&
           File.ReadAllText(Path.Combine(failed?retained[0]:dest,"keep.txt"))=="original"&&
           File.ReadAllText(candidate)=="ready"&&(reason!="collision"||File.ReadAllText(dest)=="occupied"),
           "swap interruption preserves original and candidate "+reason);
         if(reason=="collision")File.Delete(dest);
         if(failed)Directory.Move(retained[0],dest);
       }
       File.Delete(candidate);Directory.Delete(stage);
     }
     ExtractVoiceArchives(archives,stage,CancellationToken.None);
     CommitVoice(stage,dest,CancellationToken.None);
     var saved=Directory.GetDirectories(dir,"dest.incomplete-*");
     Assert(saved.Length==1&&File.ReadAllText(Path.Combine(saved[0],"keep.txt"))=="original"&&
       VoiceComplete(dest)&&!Directory.Exists(stage)&&File.Exists(Path.Combine(dest,"vosk-model-small-cn-0.22","README")),
       "verified archives installed and original preserved");
     var timer=System.Diagnostics.Stopwatch.StartNew();
     if(!VoiceVerified(dest,CancellationToken.None))throw new Exception("valid installation rejected");
     Console.WriteLine("OK voice digest files="+voiceFiles.Count+" elapsedMs="+timer.ElapsedMilliseconds);
     int checks=0;
     try{VoiceVerified(dest,CancellationToken.None,()=>++checks==2);throw new Exception("ignored stop during verification");}
     catch(OperationCanceledException){}
     Assert(checks==2&&VoiceComplete(dest),"cancel during verification preserved files");
     CheckResumedVoice(dir,dest,saved[0]);
     string config=Path.Combine(dest,"vosk-model-small-cn-0.22","conf","mfcc.conf");
     byte[] bytes=File.ReadAllBytes(config);
     byte first=bytes[0];
     bytes[0]^=1;
     File.WriteAllBytes(config,bytes);
     Assert(VoiceComplete(dest)&&!VoiceVerified(dest,CancellationToken.None),"same-length model configuration damage detected");
     string fresh=Path.Combine(dir,"download-"+Guid.NewGuid().ToString("N"));
     Directory.CreateDirectory(fresh);
     foreach(string archive in new[]{"vosk.zip","cn.zip"})
       File.Copy(Path.Combine(archives,archive),Path.Combine(fresh,archive));
     InstallVoice(fresh,dest,CancellationToken.None);
     Assert(Directory.GetFileSystemEntries(fresh).Length==0,"fresh install released both disposable archives");
     Assert(!Directory.Exists(stage)&&VoiceVerified(dest,CancellationToken.None)&&File.ReadAllBytes(config)[0]==first&&
       Directory.GetDirectories(dir,"dest.incomplete-*").Length==3,"same-length corruption repaired and prior folder retained");
     string dll=Path.Combine(dest,"libwinpthread-1.dll");
     bytes=File.ReadAllBytes(dll);
     bytes[bytes.Length-1]^=1;
     File.WriteAllBytes(dll,bytes);
     Assert(VoiceComplete(dest)&&!VoiceVerified(dest,CancellationToken.None),"same-length DLL damage detected");
     File.WriteAllBytes(dll,new byte[2]);
     Assert(!VoiceComplete(dest),"truncated DLL rejected");
   }finally{
     Directory.Delete(dir,true);
   }
 }
 static void CheckCaptureDuration(int packetMs,bool overflow){
   using(var engine=new Offline())
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     int alerts=0,seen=0,failures=0;
     engine.Failed=e=>{if(e.Message.Contains("识别积压"))failures++;};
     bool above=false,recovered=false;
     int onsets=0;
     engine.CaptureSignal=backlog=>{if(backlog)alerts++;else onsets++;};
     using(var queue=new Offline.CaptureQueue(engine,()=>{
       if(++seen==1){
         entered.Set();
         if(!release.Wait(5000))throw new TimeoutException("duration barrier");
       }
       // The owner clears the alert after processing the packet that
       // brought the outstanding duration down to 150 ms.
       if(seen==1+850/packetMs)above=engine.CatchingUp;
       if(seen==2+850/packetMs)recovered=!engine.CatchingUp;
       engine.SkipLiveDecoder();
     },()=>0)){
       try{
         var packet=new byte[packetMs*32];
         var speech=new byte[packet.Length];
         for(int j=1;j<speech.Length;j+=2)speech[j]=8;
         queue.Accept(packet);
         if(!entered.Wait(3000))throw new TimeoutException("duration worker");
         int limit=overflow?3200:1000;
         for(int ms=packetMs;ms<=limit;ms+=packetMs){
           queue.Accept(ms>800&&ms<=900?speech:packet);
           if(onsets!=(ms>=900?1:0))throw new Exception("onset lost during backlog");
           if(engine.CatchingUp!=(ms>=800)||alerts!=(ms>=800?1:0)||engine.PeakQueueMs!=ms)
             throw new Exception("incorrect audio queue duration at "+ms);
         }
         if(overflow){
           try{queue.Accept(packet);throw new Exception("queue accepted overflow");}
           catch(InvalidOperationException e){if(!e.Message.Contains("识别积压"))throw;}
           if(engine.Revision!=1||failures!=1)throw new Exception("overflow not reported before worker release");
         }
       }finally{
         // Exercise recovery on the live generation in the quiet drain.
         release.Set();
       }
     }
     if(!overflow&&(!above||!recovered||engine.CatchingUp||engine.BacklogEpoch!=1))
       throw new Exception("duration recovery");
     if(overflow&&seen!=1)throw new Exception("overflow kept decoding");
     Console.WriteLine("OK packetMs="+packetMs+" alertMs=800 "+(overflow?"overflowMs=3200 stopped":"recoveryMs=150"));
   }
 }
 static void CheckCaptureTimeline(){
   const int start=int.MaxValue-20;
   var time=new Offline.CaptureTimeline(start);
   int now=unchecked(start+50);
   if(time.Arrival(now,800)!=now)throw new Exception("bad capture clock wrap");
   time.WaitingForDevice();
   now=unchecked(now+900);
   for(int i=0;i<18;i++){
     int arrival=time.Arrival(now,800);
     if(unchecked(now-arrival)!=850-i*50)throw new Exception("capture burst lost age");
   }
   now=unchecked(now+65);
   if(unchecked(now-time.Arrival(now,800))!=15)throw new Exception("missing residual age");
   time.WaitingForDevice();
   now=unchecked(now+10);
   if(time.Arrival(now,160)!=now)throw new Exception("capture drift carried into fresh packet");
   foreach(int late in new[]{799,800,3200,3201,6618}){
     int alert=0,failed=0,onset=0,seen=0;
     now=unchecked(start+late+100);
     var stream=new Offline.CaptureTimeline(start);
     stream.WaitingForDevice();
     int arrival=stream.Arrival(now,1600);
     if(unchecked(now-arrival)!=late)throw new Exception("wrong arrival estimate");
     using(var engine=new Offline()){
       engine.Failed=error=>failed++;
       engine.CaptureSignal=backlog=>{if(backlog)alert++;else onset++;};
       using(var queue=new Offline.CaptureQueue(engine,()=>{seen++;engine.Interrupt();},()=>now)){
         var loud=new byte[3200];
         for(int j=1;j<loud.Length;j+=2)loud[j]=8;
         try{queue.AcceptPacket(loud,arrival);}
         catch(InvalidOperationException e){if(late<=3200||!e.Message.Contains("采集中断"))throw;}
       }
       bool expired=late>3200;
       if(engine.Stopped!=expired||failed!=(expired?1:0)||seen!=(expired?0:1)||onset!=seen||
          alert!=(!expired&&late>=800?1:0)||engine.Revision!=1)
         throw new Exception("unprotected delayed packet "+late);
       Console.WriteLine("OK capture delayMs="+late+" alerts="+alert+" decodedCallbacks="+seen+" stopped="+engine.Stopped);
     }
   }
 }
 static void CheckCaptureAge(int stall,int tail){
   using(var engine=new Offline())
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     int now=int.MaxValue-20,seen=0,alerts=0;
     int extra=(stall-1)/3000;
     bool oldHeld=false,tailHeld=false;
     engine.CaptureSignal=backlog=>{if(backlog)alerts++;};
     using(var queue=new Offline.CaptureQueue(engine,()=>{
       if(++seen==1){
         entered.Set();
         if(!release.Wait(5000))throw new TimeoutException("age barrier");
       }else if(seen==2)oldHeld=engine.CatchingUp;
       else if(seen==3+extra)tailHeld=engine.CatchingUp;
       engine.SkipLiveDecoder();
     },()=>Volatile.Read(ref now))){
       try{
         var packet=new byte[1600];
         queue.Accept(packet);
         if(!entered.Wait(3000))throw new TimeoutException("age worker");
         queue.Accept(packet);
         // Keep capture live during long decoder stalls. A producer
         // disappearing for over 3200 ms is a separate hard failure.
         for(int n=0;n<extra;n++){now=unchecked(now+3000);queue.Accept(packet);}
         now=unchecked(now+stall-3000*extra);
         queue.Accept(packet);
         if(engine.CatchingUp!=(stall>=800)||engine.PeakQueueMs!=100+extra*50)throw new Exception("short queue age ignored");
         now=unchecked(now+tail);
       }finally{release.Set();}
     }
     if(engine.CatchingUp||seen!=3+extra||oldHeld!=(stall>=800)||tailHeld!=(stall>=800&&tail>150)||
        alerts!=(stall>=800?1:0))throw new Exception("stale tail recovered too early");
     Console.WriteLine("OK age stallMs="+stall+" tailMs="+tail+" oldHeld="+oldHeld+" tailHeld="+tailHeld+" tick wrap");
   }
 }
 static void CheckCaptureRestart(int packetMs){
   using(var engine=new Offline())
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     int onsets=0,alerts=0,seen=0;
     engine.CaptureSignal=backlog=>{if(backlog)alerts++;else onsets++;};
     var packet=new byte[packetMs*32];
     for(int j=1;j<packet.Length;j+=2)packet[j]=8;
     int full=3200/packetMs,fresh=100/packetMs;
     using(var queue=new Offline.CaptureQueue(engine,()=>{
       seen++;entered.Set();
       if(!release.Wait(5000))throw new TimeoutException("restart barrier");
     })){
       try{
         queue.Accept(packet);
         if(!entered.Wait(3000))throw new TimeoutException("restart worker");
         for(int i=0;i<full;i++)queue.Accept(packet);
         engine.Interrupt(true);
         if(queue.ProcessedFrames!=full||engine.CatchingUp)throw new Exception("discard waiting for restart");
         for(int i=0;i<fresh;i++)queue.Accept(packet);
         if(engine.CatchingUp||engine.Revision!=1||onsets!=2||alerts!=1||
            queue.ProcessedFrames!=full||engine.PeakQueueMs!=3200)
           throw new Exception("cancelled backlog affected fresh speech");
       }finally{
         engine.Interrupt(true);release.Set();
       }
       if(queue.ProcessedFrames<full+fresh)throw new Exception("second interruption missed fresh queue");
     }
     if(seen!=1)throw new Exception("stale frames reached decoder");
     Console.WriteLine("OK restart packetMs="+packetMs+" discarded="+full+" freshOnsetMs=100");
   }
 }
 static void CheckBlockedCapture(){
   using(var engine=new Offline())
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     int alerts=0;
     engine.CaptureSignal=backlog=>alerts++;
     // The worker always drops these synthetic packets by generation before
     // decoding. No model, microphone or desktop is required.
     using(var capture=new Offline.CaptureQueue(engine,()=>{
       entered.Set();
       if(!release.Wait(5000))throw new TimeoutException("decoder barrier");
     })){
       try{
         var loud=new byte[320];
         for(int i=1;i<loud.Length;i+=2)loud[i]=8;
         capture.Accept(loud);
         if(!entered.Wait(2000))throw new TimeoutException("capture worker");
         for(int i=1;i<10;i++){
           if(alerts!=0)throw new Exception("Early interruption");
           capture.Accept(loud);
         }
         if(alerts!=1)throw new Exception("Missed interruption");
         for(int i=0;i<31;i++)capture.Accept(new byte[1600]);
         if(alerts!=2||engine.BacklogEpoch!=1||!engine.CatchingUp||engine.PeakFrames!=40)
           throw new Exception("Backlog notification");
       }finally{
         engine.Interrupt(true);
         engine.Interrupt();
         release.Set();
       }
     }
     if(engine.CatchingUp||engine.Revision!=2)throw new Exception("Stale capture");
     Console.WriteLine("OK capture onset=100ms backlog=40 alerts=2 cancelled=2 drained");
   }
 }
 static void CheckBurstRecovery(){
   foreach(long elapsed in new long[]{0,4,14,27,48,49,50,51,2421,long.MaxValue})
     if(Offline.CaptureQueue.RemainingWait(elapsed)!=Math.Max(0L,50-elapsed))
       throw new Exception("capacity deadline extended");
   using(var engine=new Offline())
   using(var entered=new ManualResetEventSlim())
   using(var release=new ManualResetEventSlim()){
     int seen=0;
     Offline.CaptureQueue queue=null;
     using(queue=new Offline.CaptureQueue(engine,()=>{
       if(++seen==1){
         entered.Set();
         if(!SpinWait.SpinUntil(()=>Volatile.Read(ref queue.CapacityWaits)>0,3000))
           throw new TimeoutException("capacity wait");
       }else if(!release.Wait(5000))throw new TimeoutException("burst barrier");
     })){
       try{
         var packet=new byte[1600];
         queue.Accept(packet);
         if(!entered.Wait(3000))throw new TimeoutException("burst worker");
         engine.Interrupt();
         for(int i=0;i<65;i++)queue.Accept(packet);
         if(queue.CapacityWaits!=1||engine.PeakQueueMs!=3200||engine.BacklogEpoch!=1)
           throw new Exception("burst was not bounded");
         try{queue.Accept(packet);throw new Exception("sustained overflow accepted");}
         catch(InvalidOperationException e){if(!e.Message.Contains("识别积压"))throw;}
         if(queue.CapacityWindows!=1)throw new Exception("deadline restarted in same backlog");
         Console.WriteLine("OK bounded burst windows="+queue.CapacityWindows+" waits="+queue.CapacityWaits);
       }finally{engine.Interrupt();release.Set();}
     }
     Console.WriteLine("OK shared 50ms deadline, transient burst admitted, sustained overflow stopped");
   }
 }
 public static void CheckCaptureStress(){
   Offline.CheckPartialLifetime();
   CheckBlockedCapture();
   CheckBurstRecovery();
   foreach(int ms in new[]{5,10,25,50}){
     CheckCaptureRestart(ms);
     CheckCaptureDuration(ms,false);
     CheckCaptureDuration(ms,true);
   }
   // Force a generation change before every decode. This exercises the real
   // producer / consumer race but no packet ever enters the native model.
   var clock=System.Diagnostics.Stopwatch.StartNew();
   using(var engine=new Offline()){
     var packets=new[]{new byte[160],new byte[320],new byte[800],new byte[1600]};
     int seen=0,submitted=0;
     long worstDrain=0;
     using(var queue=new Offline.CaptureQueue(engine,()=>{
       engine.Interrupt(true);Interlocked.Increment(ref seen);
     })){
       using(var process=System.Diagnostics.Process.GetCurrentProcess())
       for(int batch=0;batch<1024;batch++){
         int before=Volatile.Read(ref seen);
         for(int j=0;j<48;j++){
           queue.Accept(packets[(batch+j)%4]);submitted++;
         }
         long start=clock.ElapsedMilliseconds;
         if(!SpinWait.SpinUntil(()=>queue.ProcessedFrames>=submitted,5000)){
           queue.CheckWorker();
           throw new Exception("stalled batch "+batch+" outstanding="+(submitted-queue.ProcessedFrames));
         }
         worstDrain=Math.Max(worstDrain,clock.ElapsedMilliseconds-start);
         if(queue.ProcessedFrames!=submitted||engine.Stopped||engine.CatchingUp||Volatile.Read(ref seen)<=before)
           throw new Exception("bad capture accounting at "+batch);
         if(batch==127||(batch+1)%256==0){
           long managed=GC.GetTotalMemory(true);
           process.Refresh();
           Console.WriteLine("capture sample batches="+(batch+1)+" managedAfterGc="+managed+
             " privateBytes="+process.PrivateMemorySize64+" handles="+process.HandleCount+
             " threads="+process.Threads.Count+" peakWaitMs="+queue.PeakWaitMs);
         }
       }
       if(engine.Revision!=seen||queue.CapacityWindows!=0)throw new Exception("capture revision mismatch");
     }
     Console.WriteLine("PASS concurrent cancellation batches=1024 submitted="+submitted+" decoderEntries="+seen+
       " discardedBeforeDecode="+(submitted-seen)+" maxDrainMs="+worstDrain+" elapsedMs="+clock.ElapsedMilliseconds);
   }
 }
 public static void CheckVoiceReferences(string file){
   CheckWindowRevision();
   DragGeometryChecks();
   TransferGuardChecks();
   SpeechGuardChecks();
   Offline.CheckPortableReview();
   Offline.CheckPartialParsing();
   ActivityChecks();
   CheckBlockedCapture();
   CheckBurstRecovery();
   CheckCaptureTimeline();
   CheckCaptureAge(799,0);
   CheckCaptureAge(800,150);
   CheckCaptureAge(800,151);
   CheckCaptureAge(11115,5292);
   foreach(int ms in new[]{5,10,25,50}){
     CheckCaptureRestart(ms);
     CheckCaptureDuration(ms,false);
     CheckCaptureDuration(ms,true);
   }
   CheckHintSamples(file);
 }
 public static void CheckHintSamples(string file){
   int samples=0;
   var levels=new System.Collections.Generic.HashSet<int>{0,140,300,480};
   var window=new IntPtr(27);
   foreach(var line in File.ReadLines(file)){
     var match=Regex.Match(line,@"^\d+ noise=(\d+) expected=再点它 actual=(\S+) ");
     if(!match.Success)continue;
     if(!levels.Remove(int.Parse(match.Groups[1].Value)))throw new Exception("Repeated or unknown noise level");
     var heard=match.Groups[2].Value;
     if(line.Contains(" verifiedRepeat=")&&!line.Contains(" verifiedRepeat=1 "))throw new Exception("Expected acoustic review");
     var hint=NumberHint(heard,true);
     if(NumberHint(heard,false)!=null||hint!="再点它"||UsableVoiceHint(hint,null,window,42))
       throw new Exception("Unexpected reference hint: "+heard);
     var mark=new Reference{handle=window,process=42,expires=DateTime.UtcNow.AddMinutes(1),runtime=new[]{7}};
     var command=RevisionTail("不对改成"+hint);
     BeginRoute(command,true,true);
     if(!confirmSpokenReference||route.Length!=1||!RefersToMark(route[0]))throw new Exception("Repeat lost confirmation");
     if(!RefersToMark(command)||!UsableVoiceHint(hint,mark,window,42)||MarkIndex(mark,command)!=0)
       throw new Exception("Single reference lost");
     target=window;pid=42;indicated=mark;
     var single=CaptureVoiceMark();
     if(single==null||!single())throw new Exception("Single preview invalid");
     mark.runtime[0]=9;
     if(single())throw new Exception("Single preview followed a replaced ID");
     mark.runtime[0]=7;
     mark.runtime=null;
     if(UsableVoiceHint(hint,mark,window,42))throw new Exception("Single repeat accepted without a target identity");
     mark.group=new MarkGroup{ids=new[]{new[]{7},new[]{8}},chosen=2};
     if(!UsableVoiceHint(hint,mark,window,42)||MarkIndex(mark,command)!=2)
       throw new Exception("Numbered reference lost");
     var approval=CaptureVoiceMark();
     if(single()||approval==null||!approval())throw new Exception("Group reused the previous preview");
     var proposed=pending=new Reply{action="click",validVoiceMark=approval};
     busy=true;paused=false;
     Confirm();
     if(pending!=proposed||!busy)throw new Exception("Non-manual approval reached the action");
     pending=null;busy=false;
     mark.group.chosen=1;
     if(approval())throw new Exception("Changed ordinal accepted stale approval");
     mark.group.chosen=2;mark.group.ids[1][0]=91;
     if(approval())throw new Exception("Changed runtime ID accepted stale approval");
     mark.group.ids[1][0]=8;
     pid=43;
     if(approval())throw new Exception("Reused handle accepted stale approval");
     pid=42;target=new IntPtr(28);
     if(approval())throw new Exception("Wrong window accepted stale approval");
     target=window;
     if(!approval())throw new Exception("Correct group preview lost");
     if(UsableVoiceHint(hint,mark,new IntPtr(28),42)||UsableVoiceHint(hint,mark,window,43))
       throw new Exception("Cross-target reference");
     foreach(int n in new[]{0,3}){
       mark.group.chosen=n;
       if(UsableVoiceHint(hint,mark,window,42))throw new Exception("Invalid ordinal");
     }
     mark.group.chosen=2;
     mark.group.ids[1]=new int[0];
     if(UsableVoiceHint(hint,mark,window,42))throw new Exception("Repeat accepted without a target identity");
     mark.group.ids[1]=new[]{7};
     if(UsableVoiceHint(hint,mark,window,42)||UsableVoiceHint("第二个",mark,window,42))
       throw new Exception("Ambiguous identities accepted");
     mark.group.ids[1]=new[]{8};
     mark.expires=DateTime.UtcNow.AddSeconds(-1);
     if(approval())throw new Exception("Expired reference accepted stale approval");
     indicated=null;target=IntPtr.Zero;pid=0;
     if(UsableVoiceHint(hint,mark,window,42)||UsableVoiceHint("第三个",mark,window,42))
       throw new Exception("Expired reference");
     Console.WriteLine("noise={0} heard={1} single=ok numbered=2 invalid=blocked missing=blocked duplicate=blocked confirmation=required",match.Groups[1].Value,heard);
     samples++;
   }
   if(samples!=4)throw new Exception("Expected four homophone samples");
   Console.WriteLine("referenceChecks="+samples);
 }
}
