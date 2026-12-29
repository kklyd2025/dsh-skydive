using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

sealed partial class Offline {
 // The native backend can retain hundreds of MiB of committed memory
 // after model_free. A Plus listening session owns one decoder process.
 // Only the parent captures audio and decides what (if anything) to act on.
 DecoderClient workerDecoder;
 internal int? DecoderExitCode{get;private set;}
 internal bool ForcedDecoderClose{get;private set;}
 // Leave room for a slow native destructor without spending the full
 // 3.2 s reopen budget on shutdown. This runs after capture has stopped.
 internal static bool FinishDecoder(Func<int,bool> exited,Action terminate,int grace=1500,int remaining=1000){
   if(exited(grace))return false;
   // A process may exit between a timed wait and Kill. Recheck before
   // retrying a failed system call, charging each wait to the same budget.
   for(int delay=100;;delay*=2){
     bool forced=false;
     try{terminate();forced=true;}
     catch(InvalidOperationException){}
     catch(System.ComponentModel.Win32Exception){
       int wait=Math.Min(remaining,delay);
       if(exited(wait))return false;
       remaining-=wait;
       if(remaining==0)throw;
       continue;
     }
     if(!exited(remaining))throw new TimeoutException("语音识别器仍在关闭");
     return forced;
   }
 }
 public void LoadForCapture(){
   if(stopped)return;
   if(!SpeechAssets.Portable){Load();return;}
   portable=true;
   workerDecoder=new DecoderClient(this);
   workerDecoder.Start();
 }
 const int decoderProtocol=0x534B4402;
 const int maxAudio=102400,maxText=1048576;
 enum Operation:byte {Startup=0,Packet=1,Final,Reset,Review,MuteReview,CorrectionReview,StopSegment,SecondPass}
 // A packet still requires an independent response. Combine only its
 // header and payload, never audio from different capture timestamps.
 static void WritePacket(BinaryWriter writer,byte[] packet,byte[] scratch){
   int n=packet.Length;
   if(n<=0||n>maxAudio||(n&1)!=0)throw new InvalidDataException();
   scratch[0]=(byte)Operation.Packet;
   for(int i=0;i<4;i++)scratch[1+i]=(byte)((n>>(8*i))&255);
   if(n>scratch.Length-5){
     writer.Write(scratch,0,5);
     writer.Write(packet,0,n);
     return;
   }
   try{
     Buffer.BlockCopy(packet,0,scratch,5,n);
     writer.Write(scratch,0,n+5);
   }finally{Array.Clear(scratch,5,n);}
 }
 static void ConfigureDecoder(ProcessStartInfo info){
   // The recognizer consumes one stream in order. Avoid spawning a BLAS
   // team per child by default. Respect explicit host tuning.
   if(String.IsNullOrWhiteSpace(info.EnvironmentVariables["OPENBLAS_NUM_THREADS"]))
     info.EnvironmentVariables["OPENBLAS_NUM_THREADS"]="1";
 }
 static readonly Encoding wireEncoding=new UTF8Encoding(false,true);
 // Stream.ReadByte can allocate a one-byte array on every call for an
 // unbuffered console pipe. Read just the opcode, preserving clean EOF.
 static int ReadDecoderOpcode(BinaryReader reader,byte[] opcode){
   return reader.Read(opcode,0,1)==0?-1:opcode[0];
 }
 static void ReadExact(BinaryReader reader,byte[] buffer,int length){
   for(int offset=0;offset<length;){
     int n=reader.Read(buffer,offset,length-offset);
     if(n<=0)throw new EndOfStreamException();
     offset+=n;
   }
 }
 static int ReadAudio(BinaryReader reader,byte[] storage,int maximum,out byte[] pcm){
   int size=reader.ReadInt32();
   if(size<=0||size>maximum||(size&1)!=0)throw new InvalidDataException();
   pcm=size<=storage.Length?storage:new byte[size];
   try{ReadExact(reader,pcm,size);return size;}
   catch{Array.Clear(pcm,0,size);throw;}
 }
 // Repeated partials are common. Keep a single small UTF-8 comparison
 // buffer per session. Every reply still carries its own scores and state.
 sealed class ReplyBuffer:IDisposable {
   const int retainedLimit=8192;
   readonly byte[] scratch=new byte[2048];
   byte[] extended,cached;
   int used;
   string value;
   // Grow only for longer utterances. Never retain an exceptional
   // megabyte-sized frame, or change the protocol's maximum text length.
   byte[] Storage(int length){
     if(length<=scratch.Length)return scratch;
     if(length>retainedLimit)return new byte[length];
     return extended??(extended=new byte[retainedLimit]);
   }
   public void Clear(){
     if(used!=0)Array.Clear(cached,0,used);
     used=0;value=null;
   }
   public void Dispose(){
     Clear();Array.Clear(scratch,0,scratch.Length);
     if(extended!=null)Array.Clear(extended,0,extended.Length);
   }
   public void WriteAnswer(BinaryWriter output,int state,string text,int words,double score){
     text=text??"";
     int length=wireEncoding.GetByteCount(text);
     if(length>maxText)throw new InvalidDataException();
     var bytes=Storage(length);
     try{
       wireEncoding.GetBytes(text,0,text.Length,bytes,0);
       output.Write((byte)state);output.Write(words);output.Write(score);
       output.Write(length);output.Write(bytes,0,length);
     }finally{if(length>0)Array.Clear(bytes,0,length);}
   }
   public ShortReview ReadAnswer(BinaryReader reader,Operation operation,out int state){
     // BinaryWriter and Windows use little endian. Request the fixed header
     // together without reading ahead into another response or the body.
     const int header=17;
     try{
       ReadExact(reader,scratch,header);
       state=scratch[0];
       int words=BitConverter.ToInt32(scratch,1);
       double score=BitConverter.ToDouble(scratch,5);
       int length=BitConverter.ToInt32(scratch,13);
       if(state>1||state==0&&operation!=Operation.Packet||words<0||!(score>=0&&score<=1)||
          length<0||length>maxText)throw new InvalidDataException("离线识别器返回了无效结果");
       return new ShortReview{Text=ReadText(reader,state,length),Words=words,Score=score};
     }catch{Clear();throw;}
     finally{Array.Clear(scratch,0,header);}
   }
   string ReadText(BinaryReader reader,int state,int length){
     if(length==0){Clear();return "";}
     var bytes=Storage(length);
     try{
       ReadExact(reader,bytes,length);
       if(state==0&&used==length){
         int i=0;
         while(i<length&&cached[i]==bytes[i])i++;
         if(i==length)return value;
       }
       Clear();
       var text=wireEncoding.GetString(bytes,0,length);
       if(state==0&&length<=retainedLimit){
         if(cached==null||cached.Length<length)cached=new byte[bytes.Length];
         Buffer.BlockCopy(bytes,0,cached,0,length);used=length;value=text;
       }
       return text;
     }finally{Array.Clear(bytes,0,length);}
   }
 }
 // This entry point never initializes WPF, tray, DSH, settings or waveIn.
 // EOF on the private stdin pipe ends the worker if the owner disappears.
 internal static int DecoderMain(){
   try{
     if(!SpeechAssets.Portable||!Console.IsInputRedirected||!Console.IsOutputRedirected)return 2;
     using(var input=new BinaryReader(Console.OpenStandardInput()))
     using(var output=new BinaryWriter(new BufferedStream(Console.OpenStandardOutput())))
     using(var wire=new ReplyBuffer())
     using(var engine=new Offline()){
       if(input.ReadInt32()!=decoderProtocol)return 2;
       try{engine.Load();}
       catch(VoiceIntegrityException){output.Write(-2);output.Flush();return 3;}
       output.Write(decoderProtocol);output.Write(engine.ParserSetupMs);output.Flush();
       var opcode=new byte[1];
       for(;;){
         int code=ReadDecoderOpcode(input,opcode);
         if(code<0)return 0;
         var op=(Operation)code;
         if(op==Operation.Reset){
           engine.ForgetPartial();engine.ResetRecognizer();
           output.Write((byte)op);
         }else if(op==Operation.StopSegment){
           // Close only a previously published stop. Do not flush the
           // acoustic stream or reuse this operation for ordinary commands.
           var stop=engine.Decode(vosk_recognizer_result(engine.rec),true);
           wire.WriteAnswer(output,1,Dive.ExactStop(stop)?stop:"",engine.scoredWords,engine.confidence);
         }else if(op==Operation.Final){
           var result=engine.FinishPacket();
           wire.WriteAnswer(output,1,result,engine.scoredWords,engine.confidence);
         }else if(op==Operation.Packet||op==Operation.Review||op==Operation.MuteReview||op==Operation.CorrectionReview){
           // Only the parent tracks recent speech. The child's unused ring
           // is scratch space, never pass its capacity as the sample length.
           byte[] pcm;
           int length=ReadAudio(input,engine.recent,op==Operation.Packet?maxAudio:engine.recent.Length,out pcm);
           try{
             if(op==Operation.Packet){
               int state;
               var result=engine.DecodeNative(pcm,length,out state);
               wire.WriteAnswer(output,state,result,engine.scoredWords,engine.confidence);
             }else{
               var review=engine.ReviewClip(pcm,length,op==Operation.MuteReview,op==Operation.CorrectionReview);
               wire.WriteAnswer(output,1,review.Text,review.Words,review.Score);
             }
           }finally{Array.Clear(pcm,0,length);}
         }else return 2;
         output.Flush();
       }
     }
   }catch(Exception){return 1;}
 }

 // Both decoder transports are synchronous. A watchdog must cover a
 // stalled write as well as the reply, including during shutdown.
 sealed class PipeDeadline:IDisposable {
   readonly Offline owner;
   readonly Action terminate;
   readonly object gate=new object();
   readonly Timer watch;
   int started,limit,retryDelay,lastAttempt;
   Operation pending;
   TimeoutException expired;
   bool retired;
   internal PipeDeadline(Offline session,Action abort,bool automatic=true){
     owner=session;terminate=abort;
     if(automatic)watch=new Timer(_=>Check(),null,100,100);
   }
   internal void Begin(Operation operation,int timeout=3200,int? now=null){
     lock(gate){
       if(owner.stopped)throw new OperationCanceledException();
       if(retired||expired!=null||limit!=0)throw new IOException("离线识别器不可用");
       pending=operation;started=now??Environment.TickCount;limit=timeout;
     }
   }
   void Expire(uint elapsed,string source){
     expired=new TimeoutException("离线识别器响应超时，已停止");
     expired.Data["operation"]=pending.ToString();
     expired.Data["deadlineSource"]=source;
     expired.Data["limitMs"]=limit;
     expired.Data["expiredMs"]=elapsed;
   }
   internal void End(int? now=null,bool complete=true){
     lock(gate){
       // A partial write or rejected reply leaves unknown bytes on a
       // synchronous pipe. Never let a new request consume that tail.
       if(!complete)retired=true;
       uint elapsed=unchecked((uint)((now??Environment.TickCount)-started));
       if(expired==null&&limit>0&&elapsed>=limit)Expire(elapsed,"return");
       limit=0;
       if(expired!=null&&!owner.stopped){
         expired.Data["requestMs"]=elapsed;
         throw expired;
       }
     }
   }
   internal void Check(int? tick=null){
     lock(gate){
       if(limit==0)return;
       // Sample after taking the gate. A queued callback can outlive the
       // previous request and must not predate the next one's start.
       var stop=Volatile.Read(ref owner.stopStamp);
       int now=tick??Environment.TickCount;
       if(expired==null){
         uint elapsed=unchecked((uint)(now-started));
         if(elapsed<limit&&(stop==null||unchecked((uint)(now-stop.tick))<400))return;
         Expire(elapsed,"watchdog");
       }
       // A failed process query or termination must not disable the only
       // mechanism capable of waking the pipe. Preserve the first deadline.
       if(retryDelay>0&&unchecked((uint)(now-lastAttempt))<retryDelay)return;
       lastAttempt=now;
       retryDelay=retryDelay==0?100:Math.Min(1000,retryDelay*2);
       try{terminate();limit=0;}catch(Exception){}
     }
   }
   public void Dispose(){
     if(watch!=null)watch.Dispose();
     lock(gate){retired=true;limit=0;}
   }
 }
 sealed partial class DecoderClient : IDisposable {
   readonly Offline owner;
   Process child;
   BinaryWriter input;
   BinaryReader output;
   readonly ReplyBuffer answers=new ReplyBuffer();
   readonly byte[] packetBuffer=new byte[deviceBytes+5];
   System.Threading.Tasks.Task errorDrain;
   PipeDeadline deadline;
   internal DecoderClient(Offline session){owner=session;}
   internal Process Child{get{return child;}}
   internal void Start(){
     string dir=AppDomain.CurrentDomain.BaseDirectory;
     var info=new ProcessStartInfo(Path.Combine(dir,"Skydive.exe"),"--voice-decoder"){
       WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,
       RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
     };
     ConfigureDecoder(info);
     child=Process.Start(info);
     if(child==null)throw new IOException("无法启动离线识别器");
     // Drain native diagnostics without retaining lines or leaving an
     // asynchronous Process stream waiting for a later GC to close it.
     var errors=child.StandardError;
     errorDrain=System.Threading.Tasks.Task.Run(()=>{
       using(errors){
         try{errors.BaseStream.CopyTo(Stream.Null,4096);}
         catch(IOException){}
       }
     });
     input=new BinaryWriter(child.StandardInput.BaseStream);
     output=new BinaryReader(child.StandardOutput.BaseStream);
     deadline=new PipeDeadline(owner,()=>{
       if(!child.HasExited){child.Kill();owner.ForcedDecoderClose=true;}
     });
     bool complete=false;
     deadline.Begin(Operation.Startup,30000);
     try{
       input.Write(decoderProtocol);input.Flush();
       int hello=output.ReadInt32();
       if(hello==-2)throw new VoiceIntegrityException();
       if(hello!=decoderProtocol)throw new InvalidDataException("离线识别器版本不匹配");
       owner.ParserSetupMs=output.ReadInt64();
       complete=true;
     }finally{deadline.End(complete:complete);}
   }
   void EndExchange(bool complete){
     deadline.End(complete:complete);
     // Stop can race a successful synchronous read. Drop the result
     // before the caller updates confidence or publishes any text.
     if(complete&&owner.stopped){
       answers.Clear();
       throw new OperationCanceledException();
     }
   }
   ShortReview Request(Operation operation,byte[] pcm,out int state){
     bool complete=false;
     deadline.Begin(operation);
     try{
       if(operation==Operation.Packet)WritePacket(input,pcm,packetBuffer);
       else{
         input.Write((byte)operation);
         if(operation!=Operation.Final&&operation!=Operation.StopSegment)owner.WriteReview(input,operation==Operation.CorrectionReview);
       }
       input.Flush();
       var result=answers.ReadAnswer(output,operation,out state);
       complete=true;
       return result;
     }catch(IOException ex){
       if(owner.stopped)throw new OperationCanceledException();
       throw new IOException("语音识别进程已中断，请重新打开麦克风。",ex);
     }finally{EndExchange(complete);}
   }
   internal string Accept(byte[] samples,out int state){
     var answer=Request(Operation.Packet,samples,out state);
     if(state==1){owner.confidence=answer.Score;owner.scoredWords=answer.Words;}
     return answer.Text;
   }
   internal string Finish(){
     return Finish(Operation.Final);
   }
   internal string FinishStopSegment(){
     return Finish(Operation.StopSegment);
   }
   string Finish(Operation operation){
     int state;
     var answer=Request(operation,null,out state);
     owner.confidence=answer.Score;owner.scoredWords=answer.Words;
     return answer.Text;
   }
   internal ShortReview Review(bool mute,bool correction){
     int state;
     return Request(correction?Operation.CorrectionReview:mute?Operation.MuteReview:Operation.Review,null,out state);
   }
   internal void Reset(){
     bool complete=false;
     deadline.Begin(Operation.Reset);
     try{
       answers.Clear();
       input.Write((byte)Operation.Reset);input.Flush();
       if(output.ReadByte()!=(byte)Operation.Reset)throw new InvalidDataException();
       complete=true;
     }catch(IOException){
       if(owner.stopped)throw new OperationCanceledException();
       throw;
     }finally{EndExchange(complete);}
   }
   public void Dispose(){
     answers.Dispose();
     if(deadline!=null)deadline.Dispose();
     if(child==null)return;
     try{
       // EOF is the normal shutdown signal. Do not hold the voice slot
       // indefinitely on a hung native destructor.
       try{if(input!=null)input.Close();}catch(IOException){}
       owner.ForcedDecoderClose|=FinishDecoder(child.WaitForExit,child.Kill);
       owner.DecoderExitCode=child.ExitCode;
       if(errorDrain!=null)errorDrain.Wait(300);
     }finally{
       try{if(output!=null)output.Close();}
       finally{child.Dispose();child=null;}
     }
   }
 }
}
