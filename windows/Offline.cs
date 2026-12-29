using System;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;

sealed partial class Offline : IDisposable {
 static readonly Lazy<bool> loaded=new Lazy<bool>(()=>{SpeechAssets.Load("libvosk.dll");return true;});
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern IntPtr vosk_model_new(byte[] path);
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern void vosk_model_free(IntPtr model);
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern IntPtr vosk_recognizer_new(IntPtr model,float rate);
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern void vosk_recognizer_free(IntPtr rec);
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern void vosk_recognizer_set_words(IntPtr rec,int words);
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern IntPtr vosk_recognizer_new_grm(IntPtr model,float rate,byte[] grammar);
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern int vosk_recognizer_accept_waveform(IntPtr rec,IntPtr bytes,int length);
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern IntPtr vosk_recognizer_result(IntPtr rec);
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern IntPtr vosk_recognizer_partial_result(IntPtr rec);
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern IntPtr vosk_recognizer_final_result(IntPtr rec);
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern void vosk_set_log_level(int level);
 [StructLayout(LayoutKind.Sequential)]struct Format{public ushort type,channels;public uint rate,bytes;public ushort align,bits,extra;}
 [StructLayout(LayoutKind.Sequential)]struct Header{public IntPtr data;public uint length,recorded;public IntPtr user;public uint flags,loops;public IntPtr next,reserved;}
 [DllImport("winmm")]static extern uint waveInOpen(out IntPtr h,uint id,ref Format fmt,IntPtr cb,IntPtr instance,uint flags);
 [DllImport("winmm")]static extern uint waveInPrepareHeader(IntPtr h,IntPtr p,int size);
 [DllImport("winmm")]static extern uint waveInUnprepareHeader(IntPtr h,IntPtr p,int size);
 [DllImport("winmm")]static extern uint waveInAddBuffer(IntPtr h,IntPtr p,int size);
 [DllImport("winmm")]static extern uint waveInStart(IntPtr h);
 [DllImport("winmm")]static extern uint waveInReset(IntPtr h);
 [DllImport("winmm")]static extern uint waveInStop(IntPtr h);
 [DllImport("winmm")]static extern uint waveInClose(IntPtr h);
 IntPtr model,rec;
 sealed class StopStamp {
   internal readonly int tick;
   internal StopStamp(int value){tick=value;}
 }
 StopStamp stopStamp;
 bool stopped{get{return Volatile.Read(ref stopStamp)!=null;}}
 public Action Listening;
 public bool Stopped{get{return stopped;}}
 public Action<string,bool> Result;
 public Action<float> Volume;
 public Action Onset;
 readonly Activity activity=new Activity();
 double idleFloor=90;
 public static string ModelDir{get{return Path.Combine(SpeechAssets.Root,"vosk-model-small-cn-0.22");}}
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern uint GetShortPathName(string path,System.Text.StringBuilder shortPath,uint length);
 // Vosk 0.3.45 on Windows opens model files with the native narrow-path API.
 // Recognition results remain UTF-8. Never allow a lossy path substitution.
 static byte[] ModelPathBytes(string path){
   var encoding=System.Text.Encoding.Default;
   if(encoding.GetString(encoding.GetBytes(path))!=path){
     var buffer=new System.Text.StringBuilder(32768);
     uint size=GetShortPathName(path,buffer,(uint)buffer.Capacity);
     if(size==0||size>=buffer.Capacity||encoding.GetString(encoding.GetBytes(buffer.ToString()))!=buffer.ToString())
       throw new IOException("当前 Windows 系统编码无法表示语音模型目录，请检查用户目录名称");
     path=buffer.ToString();
   }
   return encoding.GetBytes(path+"\0");
 }
 bool portable;
 // Plus obtains usable word scores only from a completed recognition.
 internal bool RequiresFinalNavigation {get{return portable;}}
 internal sealed class VoiceIntegrityException:IOException {
   public VoiceIntegrityException():base("中文语音文件校验失败，请点击麦克风确认修复。"){}
 }
 public void Load(){
   portable=SpeechAssets.Portable;
   if(portable&&!Dive.VoiceVerified(SpeechAssets.Root,CancellationToken.None,()=>stopped))
     throw new VoiceIntegrityException();
   if(stopped)return;
   if(!loaded.Value)throw new InvalidOperationException("离线语音不可用");
   StartPass();vosk_set_log_level(-1);
   model=vosk_model_new(ModelPathBytes(ModelDir));
   if(model==IntPtr.Zero)throw new Exception("中文语音模型无法加载");
   if(stopped)return;
   rec=vosk_recognizer_new(model,16000);
   if(rec==IntPtr.Zero)throw new Exception("语音识别初始化失败");
   if(portable)vosk_recognizer_set_words(rec,1);
   if(stopped)return;
   var preparing=System.Diagnostics.Stopwatch.StartNew();
   PrepareResults();
   ParserSetupMs=preparing.ElapsedMilliseconds;
 }
 // The first portable final also initializes WinRT array enumeration,
 // object projection and numeric conversion. Run that path before saying
 // the device is ready. No PCM, recognizer calls or transcript callbacks.
 void PrepareResults(){
   if(!portable){
     JsonObject.Parse("{\"partial\":\"\"}").GetNamedString("partial");
     return;
   }
   var bytes=wireEncoding.GetBytes("{\"text\":\"\",\"result\":[{\"word\":\"\",\"conf\":0}]}\0");
   var pin=GCHandle.Alloc(bytes,GCHandleType.Pinned);
   try{
     if(Decode(pin.AddrOfPinnedObject(),true)!=""||scoredWords!=1||confidence!=0)
       throw new InvalidDataException("离线识别结果解析初始化失败");
   }finally{
     pin.Free();ForgetPartial();
     scoredWords=0;confidence=1;correctionEligible=false;
   }
 }
 public Action<string,int> Uncertain;
 public Action<int> RejectedStop;
 internal void RejectStop(int stamp){
   if(stopped||stamp!=Revision)return;
   if(RejectedStop!=null)RejectedStop(stamp);
   else if(Uncertain!=null)Uncertain("",stamp);
 }
 // The standalone stop partial has already requested cancellation. A
 // decoder rescore must close that turn without creating a new action,
 // inventing a successful transcript or silently dropping its outcome.
 internal void FinishStop(string final,int stamp){
   if(final=="停止"||final=="停滞"||final=="停下")Publish("停止",true,stamp);
   else if(Dive.ExactStop(final))Publish(final,true,stamp);
   else RejectStop(stamp);
 }
 // Retain a bounded, in-memory tail for ambiguous short controls only.
 // Include competing phrases and unknown words so "点击停止" isn't a stop.
 const string controlWords="[\"暂停\",\"取消\",\"停止\",\"静音\",\"关闭 麦克风\",\"点击 停止\",\"再 点 它\",\"打开 设置\",\"打开 帮助\",\"向上 滚动\",\"向下 滚动\",\"[unk]\"]";
 readonly byte[] recent=new byte[32000*3];
 int recentPos,recentSize;
 void ForgetAudio(){
   if(recentSize>0)Array.Clear(recent,0,recentSize);
   recentPos=recentSize=0;
 }
 IntPtr controls;
 bool noControls;
 void RememberAudio(byte[] frame){
   int length=Math.Min(frame.Length,recent.Length);
   int first=Math.Min(length,recent.Length-recentPos);
   Buffer.BlockCopy(frame,frame.Length-length,recent,recentPos,first);
   if(first<length)Buffer.BlockCopy(frame,frame.Length-length+first,recent,0,length-first);
   recentPos=(recentPos+length)%recent.Length;
   recentSize=Math.Min(recent.Length,recentSize+length);
 }
 internal static bool ReviewMute(string partial,string final){
   // Observed incomplete finals only request an acoustic check. They never
   // authorize mute by themselves and must not become a new desktop task.
   return partial=="关闭麦克风"&&(final=="我麦克风"||final=="麦克风"||final=="的麦克风"||final=="我的麦克风"||final=="我安定麦克风");
 }
 internal static string ResolveMute(string original,string review,double score){
   return review=="关闭麦克风"&&score>=.95&&score<=1?"关闭麦克风":original;
 }
 internal struct ShortReview {
   public string Text;
   public double Score;
   public int Words;
   public bool RepeatConfirmed {get{return Text=="再点它"&&Words==3&&Score>=.95&&Score<=1;}}
   public bool QuietCommand {get{return Words==1&&Text=="静音"&&Score>=.95&&Score<=1;}}
   public string Control(string original,double primary=0){
     // Never let a narrow vocabulary overrule a clearly recognized noun.
     if(QuietCommand&&primary>0&&primary<.90)return Text;
     if(Words>0&&Score>=.95&&Score<=1&&(Text=="暂停"||Text=="取消"||Text=="停止"))return Text;
     return original;
   }
 }
 // The control-only grammar can give 禁烟 and 戒烟 a perfect "静音"
 // score. An independent vocabulary may veto, never authorize, a mute.
 const string quietAlternatives="[\"静音\",\"禁烟\",\"戒烟\",\"建议\",\"经营\",\"简约\",\"践约\",\"别 静音\",\"不要 静音\",\"输入 静音\",\"点击 静音\",\"搜索 静音\",\"静音 设置\",\"[unk]\"]";
 static bool VetoQuiet(ShortReview other){
   return other.Words!=1||String.IsNullOrEmpty(other.Text)||other.Text=="[unk]"||
     !(other.Score>0&&other.Score<=1)||other.Text!="静音"&&other.Score>=.90;
 }
 bool QuietConflict(IntPtr audio,int length){
   var reader=vosk_recognizer_new_grm(model,16000,System.Text.Encoding.UTF8.GetBytes(quietAlternatives+"\0"));
   if(reader==IntPtr.Zero)return true;
   try{
     vosk_recognizer_set_words(reader,1);
     if(vosk_recognizer_accept_waveform(reader,audio,length)<0)return true;
     string answer=Decode(vosk_recognizer_final_result(reader),true);
     return VetoQuiet(new ShortReview{Text=answer,Words=scoredWords,Score=confidence});
   }finally{vosk_recognizer_free(reader);}
 }
 public int VerifiedRepeats{get;private set;}
 ShortReview ReviewShortAudio(bool muteOnly=false,bool correction=false){
   if(noControls||CatchingUp||recentSize==0)return new ShortReview();
   if(workerDecoder!=null)return workerDecoder.Review(muteOnly,correction);
   var pcm=ReviewAudio(correction);
   try{return ReviewClip(pcm,pcm.Length,muteOnly,correction);}
   finally{Array.Clear(pcm,0,pcm.Length);}
 }
 ShortReview ReviewClip(byte[] pcm,int length,bool muteOnly,bool correction){
   if(noControls||CatchingUp||stopped||length==0)return new ShortReview();
   if(length<0||length>pcm.Length||(length&1)!=0)throw new InvalidDataException();
   // When a worker is active only it sees the per-word scores. The
   // eligibility belongs to the immediately preceding main final only.
   if(correction&&!correctionEligible)return new ShortReview();
   correctionEligible=false;
   bool temporary=muteOnly||correction;
   var recognizer=temporary?IntPtr.Zero:controls;
   if(recognizer==IntPtr.Zero){
     const string muteWords="[\"关闭 麦克风\",\"打开 麦克风\",\"我 麦克风\",\"我 的 麦克风\",\"麦克风\",\"不要 关闭 麦克风\",\"[unk]\"]";
     string vocabulary=correction?correctionWords:muteOnly?muteWords:controlWords;
     try{recognizer=vosk_recognizer_new_grm(model,16000,System.Text.Encoding.UTF8.GetBytes(vocabulary+"\0"));}
     catch(EntryPointNotFoundException){noControls=true;return new ShortReview();}
     if(recognizer==IntPtr.Zero){if(!temporary)noControls=true;return new ShortReview();}
     if(!temporary)controls=recognizer;
     vosk_recognizer_set_words(recognizer,1);
   }
   var handle=GCHandle.Alloc(pcm,GCHandleType.Pinned);
   int primaryWords=scoredWords;
   double primaryScore=confidence;
   try{
     if(vosk_recognizer_accept_waveform(recognizer,handle.AddrOfPinnedObject(),length)<0){
       if(!temporary)noControls=true;
       return new ShortReview();
     }
     string check=Decode(vosk_recognizer_final_result(recognizer),true);
     var answer=new ShortReview{Text=check,Words=scoredWords,Score=confidence};
     if(!temporary&&answer.QuietCommand&&QuietConflict(handle.AddrOfPinnedObject(),length))
       return new ShortReview();
     return answer;
   }finally{
     confidence=primaryScore;scoredWords=primaryWords;correctionEligible=false;
     handle.Free();if(temporary)vosk_recognizer_free(recognizer);
   }
 }
 byte[] RecentAudio(){
   var pcm=new byte[recentSize];
   int start=recentSize==recent.Length?recentPos:0;
   Buffer.BlockCopy(recent,start,pcm,0,recentSize-start);
   if(start>0)Buffer.BlockCopy(recent,0,pcm,recentSize-start,start);
   return pcm;
 }
 double confidence=1;
 int scoredWords;
 public long ParserSetupMs{get;private set;}
 // Vosk often returns identical partial JSON for consecutive PCM packets.
 // Cache only one small partial, never a final or its word confidences.
 const int smallResultLimit=2048;
 byte[] partialBytes,resultA,resultB;
 char[] partialChars;
 int partialLength;
 string partialValue;
 void ForgetPartial(){
   if(partialBytes!=null)Array.Clear(partialBytes,0,partialLength);
   partialBytes=null;partialValue=null;partialLength=0;
 }
 string Decode(IntPtr p,bool final){
   correctionEligible=false;
   if(final){confidence=0;scoredWords=0;}
   bool same=!final&&partialBytes!=null;
   int n=0;
   for(;n<1048576;n++){
     byte value=Marshal.ReadByte(p,n);
     if(value==0)break;
     if(same&&(n>=partialLength||partialBytes[n]!=value))same=false;
   }
   if(same&&n==partialLength)return partialValue;
   // Only the decoder accesses these slots. Wipe a superseded hypothesis
   // before copying the next one, including after a failed native reply.
   bool second=resultA!=null&&partialBytes==resultA;
   ForgetPartial();
   if(n==1048576)throw new InvalidDataException("离线识别结果过长");
   byte[] bytes;
   if(n>smallResultLimit)bytes=new byte[n];
   else if(second)bytes=resultB??(resultB=new byte[smallResultLimit]);
   else bytes=resultA??(resultA=new byte[smallResultLimit]);
   try{
     Marshal.Copy(p,bytes,0,n);
     return DecodeResult(bytes,final,n);
   }finally{if(bytes!=partialBytes)Array.Clear(bytes,0,n);}
 }
 // Only the single, unescaped partial field can bypass the WinRT object
 // graph. Keep the original JSON parser for finals and all other shapes.
 static int SkipJsonSpace(byte[] bytes,int i,int end){
   while(i<end&&(bytes[i]==32||bytes[i]==9||bytes[i]==10||bytes[i]==13))i++;
   return i;
 }
 static string PlainPartial(byte[] bytes,int end,char[] scratch){
   if(end<14||end>smallResultLimit||bytes[0]!='{')return null;
   const string key="\"partial\"";
   int i=SkipJsonSpace(bytes,1,end);
   if(end-i<key.Length)return null;
   for(int k=0;k<key.Length;k++)if(bytes[i++]!=key[k])return null;
   i=SkipJsonSpace(bytes,i,end);
   if(i==end||bytes[i++]!=':')return null;
   i=SkipJsonSpace(bytes,i,end);
   if(i==end||bytes[i++]!='"')return null;
   int start=i;
   bool spaced=false;
   while(i<end&&bytes[i]!='"'){
     byte b=bytes[i++];
     if(b<32||b=='\\')return null;
     if(b==32)spaced=true;
   }
   if(i==end)return null;
   int length=i-start;
   i=SkipJsonSpace(bytes,i+1,end);
   if(i==end||bytes[i]!='}'||SkipJsonSpace(bytes,i+1,end)!=end)return null;
   if(spaced&&scratch!=null){
     try{
       int chars=wireEncoding.GetChars(bytes,start,length,scratch,0),kept=0;
       for(int k=0;k<chars;k++)if(scratch[k]!=' ')scratch[kept++]=scratch[k];
       return new string(scratch,0,kept);
     }finally{Array.Clear(scratch,0,length);}
   }
   var text=wireEncoding.GetString(bytes,start,length);
   return spaced?text.Replace(" ",""):text;
 }
 string DecodeResult(byte[] bytes,bool final,int size){
   bool cache=!final&&size<=smallResultLimit;
   if(cache){
     if(partialChars==null)partialChars=new char[smallResultLimit];
     var partial=PlainPartial(bytes,size,partialChars);
     if(partial!=null){partialBytes=bytes;partialLength=size;partialValue=partial;return partial;}
   }
   var data=JsonObject.Parse(wireEncoding.GetString(bytes,0,size));
   var result=data.GetNamedString(final?"text":"partial").Replace(" ","");
   if(final){
     IJsonValue words;
     if(portable&&data.TryGetValue("result",out words)&&words.ValueType==JsonValueType.Array){
       double lowest=1;
       bool complete=true;
       foreach(var row in words.GetArray()){
         if(row.ValueType!=JsonValueType.Object){complete=false;continue;}
         var word=row.GetObject();
         IJsonValue score;
         if(!word.TryGetValue("conf",out score)||score.ValueType!=JsonValueType.Number){complete=false;continue;}
         double value=score.GetNumber();
         if(!(value>=0&&value<=1)){complete=false;continue;}
         scoredWords++;
         lowest=Math.Min(lowest,value);
       }
       if(complete&&scoredWords>0)confidence=lowest;
       if(scoredWords==7&&confidence>0&&confidence<.70)
         correctionEligible=CheckCorrectionScores(result,words.GetArray());
     }
   }
   if(cache){partialBytes=bytes;partialLength=size;partialValue=result;}
   return result;
 }
 System.Diagnostics.Process pass;
 void StartPass(){
   if(SpeechAssets.Portable)return;
   var root=SpeechAssets.Root;
   var start=new System.Diagnostics.ProcessStartInfo(File.ReadAllText(Path.Combine(root,"python.txt")).Trim(),"-I -B listen.py"){
     UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,WorkingDirectory=root
   };
   pass=System.Diagnostics.Process.Start(start);
 }
 string Refine(byte[] data,string first,int length,ReviewWork work=null){
   if(portable)return first;
   var child=pass;
   if(child==null||child.HasExited)throw new Exception("中文复核模型启动失败");
   return ExchangeReview(data,first,child.StandardInput,child.StandardOutput,
     ()=>{if(!child.HasExited)child.Kill();},length:length,work:work);
 }
 // Preserve one line per sentence. Only the last block may have padding.
 // The review worker owns this storage until both pipe directions finish.
 const int reviewChars=16384;
 char[] reviewBuffer;
 void WriteReviewLine(byte[] data,int length,TextWriter writer,char[] buffer){
   if(length<0||length>data.Length)throw new InvalidDataException();
   const int chunk=reviewChars/4*3;
   for(int offset=0;offset<length;offset+=chunk){
     if(stopped)throw new OperationCanceledException();
     int count=Math.Min(chunk,length-offset);
     int written=Convert.ToBase64CharArray(data,offset,count,buffer,0);
     writer.Write(buffer,0,written);
   }
   if(stopped)throw new OperationCanceledException();
   writer.WriteLine();writer.Flush();
 }
 string ExchangeReview(byte[] data,string first,TextWriter writer,TextReader reader,Action abort,int limit=12000,int? length=null,ReviewWork work=null){
   using(var deadline=new PipeDeadline(this,abort)){
     var buffer=reviewBuffer??(reviewBuffer=new char[reviewChars]);
     deadline.Begin(Operation.SecondPass,limit);
     try{
       try{WriteReviewLine(data,length??data.Length,writer,buffer);}
       finally{ReleaseReviewAudio(work);}
       Array.Clear(buffer,0,buffer.Length);
       int used=0;
       for(;;){
         if(stopped)throw new OperationCanceledException();
         int c=reader.Read();
         if(c<0)throw new EndOfStreamException("语音复核进程已断开");
         if(c=='\n')break;
         if(used>=buffer.Length)throw new InvalidDataException("语音复核结果过长");
         buffer[used++]=(char)c;
       }
       var bytes=Convert.FromBase64CharArray(buffer,0,used);
       try{
         string corrected=wireEncoding.GetString(bytes);
         if(stopped)throw new OperationCanceledException();
         return String.IsNullOrWhiteSpace(corrected)?first:corrected;
       }finally{Array.Clear(bytes,0,bytes.Length);}
     }catch(OperationCanceledException){
       // A partially written line must not become a request on close.
       if(stopped)try{abort();}catch(Exception){}
       throw;
     }finally{Array.Clear(buffer,0,buffer.Length);deadline.End();}
   }
 }
 public string Test(byte[] audio){
   var handle=GCHandle.Alloc(audio,GCHandleType.Pinned);
   try{vosk_recognizer_accept_waveform(rec,handle.AddrOfPinnedObject(),audio.Length);return Refine(audio,Decode(vosk_recognizer_final_result(rec),true),audio.Length);}
   finally{handle.Free();}
 }
 static void Check(uint result){if(result!=0)throw new Exception("麦克风不可用 · "+result);}
 volatile AutoResetEvent deviceReady;
 public void Stop(){StopAt(Environment.TickCount);}
 void StopAt(int tick){
   // Publish cancellation and its original time together. A second close
   // must not buy a blocked decoder another grace period.
   if(!stopped)Interlocked.CompareExchange(ref stopStamp,new StopStamp(tick),null);
   var signal=deviceReady;
   if(signal!=null){
     try{signal.Set();}catch(ObjectDisposedException){}
   }
   lock(reviewLock){
     DropPendingReview();
     var retire=captureRetired;
     if(retire!=null)retire();
   }
 }
 string previous="";
 // Keep an already published stop in force. A single 停 can still grow
 // into a complete stop so the stable-tail timer can recognize it.
 static bool StopLatched(string word){
   return !String.IsNullOrEmpty(word)&&Dive.ExactStop(word);
 }
 // Keep cancellation in force for the rest of this utterance, even if
 // several competing partials arrive before the decoder's final answer.
 void ForwardPartial(string text,int stamp){
   if(text.Length==0||text==previous||stopped||stamp!=Revision)return;
   if(portable&&previous=="停止"&&text.StartsWith(previous,StringComparison.Ordinal)&&Dive.EndpointStop(text)){
     // The stop was already published. Let the longer command earn its
     // own quiet tail without issuing another cancellation.
     previous=text;return;
   }
   if(portable&&StopLatched(previous)&&!(previous=="停"&&text[0]=='停'&&StopLatched(text)))return;
   previous=text;
   Publish(text,false,stamp);
 }
 int silentSamples;
 // A cold full-final call can stall the decoder beyond the queue budget.
 // Close a confirmed quiet stop without flushing the acoustic stream.
 bool stopEndpointReady;
 internal static bool SegmentStop(bool cold,string word,string prior,int quiet){
   return cold&&quiet>=Dive.controlSamples&&word==prior&&StopLatched(prior)&&Dive.EndpointControl(word);
 }
 internal static bool ControlTailReady(string word,int quiet,bool steady=false){
   if(!Dive.EndpointControl(word))return false;
   return quiet>=Dive.controlSamples||steady&&StopLatched(word);
 }
 internal static bool ControlResultAllowed(string prior,string final){
   if(Dive.ExactStop(final))return true;
   if(prior=="暂停")return final=="暂停";
   return (prior=="静音"||prior=="关闭麦克风")&&
     (final=="静音"||final=="关闭麦克风"||ReviewMute(prior,final));
 }
 string partialSource,partialCommand;
 string NormalizePacket(string word,bool final){
   if(!final&&word==partialSource)return partialCommand;
   partialSource=partialCommand=null;
   var command=Dive.NormalizeVoiceCommand(word);
   if(!final&&word.Length<=128){partialSource=word;partialCommand=command;}
   return command;
 }
 // A steady background can prevent Vosk from ending a stop until well
 // into the next command. Allow an earlier decoder final only for a stop
 // already reported as a partial. Never apply this to navigation or text.
 internal sealed class StopTail {
   int quiet,matched;
   double mean;
   string candidate;
   public void Reset(){quiet=matched=0;mean=0;candidate=null;}
   public bool Matched{get{return matched>=Dive.controlSamples;}}
   public bool Update(string current,string prior,bool catchingUp,double rms,int peak,int count,bool background=false){
     if(current!=candidate)Reset();
     bool eligible=!catchingUp&&current==prior&&Dive.EndpointStop(current);
     bool due=Steady(eligible,rms,peak,count);
     if(quiet>0)candidate=current;
     matched=background?Math.Min(quiet,matched+count):0;
     return due;
   }
   internal bool Steady(bool eligible,double rms,int peak,int count){
     const int minimum=9600; // 600 ms at 16 kHz, independent of packet duration.
     if(!eligible||count<=0||count>800||peak<0||peak>=650||!(rms>=0&&rms<340)){
       Reset();return false;
     }
     if(quiet>0&&Math.Abs(rms-mean)>Math.Max(35,mean*.22))Reset();
     quiet=Math.Min(minimum,quiet+count);
     mean+=(rms-mean)*count/quiet;
     return quiet>=minimum;
   }
 }
 readonly StopTail stopTail=new StopTail();
 // Learn a stable background BEFORE the onset. A quiet-looking passage
 // inside a sentence is never sufficient to establish the noise floor.
 internal sealed class NavigationTail {
   double floor;
   double baseline;
   int learned,gap,age,tail,epoch;
   int recoveredEpoch;
   int? cleanOnset;
   bool started,blocked,hasBaseline;
   int limit;
   string candidate,skipped;
   public void Reset(){
     floor=baseline=0;learned=gap=age=tail=0;started=blocked=false;candidate=skipped=null;cleanOnset=null;
     hasBaseline=false;limit=0;
   }
   // Normal decoder endpoints do not exercise the costly full-final call.
   // After overload, defer optional noisy navigation until that same call
   // has succeeded promptly for an ordinary quiet ending or a control.
   internal void ObserveFinal(int current,bool full,bool timely,string text,int words,double score){
     if(full&&cleanOnset==current&&timely&&text.Length>0&&words>0&&score>=.70&&score<=1)
       recoveredEpoch=current;
   }
   internal bool Matches(double rms,int peak){
     if(floor<205)return rms>=0&&rms<205&&peak<Math.Max(90,Math.Min(480,floor*3))&&
       Math.Abs(rms-floor)<=Math.Max(9,floor*.12);
     return rms>=205&&rms<320&&peak<600&&Math.Abs(rms-floor)<=floor*.12;
   }
   // Borrow only the idle baseline measured before this utterance. Never
   // infer a new floor from a pause between words or after a backlog.
   internal bool StopBackground(bool onset,int current,double rms,int peak){
     if(onset||epoch!=current)blocked=true;
     return !blocked&&started&&candidate==null&&floor>=205&&Matches(rms,peak);
   }
   public bool Due(bool onset,string word,string prior,bool backlog,int backlogEpoch,double rms,int peak,int count){
     if(backlog)cleanOnset=null;
     else if(onset)cleanOnset=backlogEpoch;
     if(recoveredEpoch!=backlogEpoch)blocked=true;
     if(blocked)return false;
     if(count<=0||count>800||backlog||started&&epoch!=backlogEpoch){blocked=true;return false;}
     if(onset){
       if(started||!hasBaseline||age>4800||prior.Length!=0){blocked=true;return false;}
       floor=baseline;started=true;epoch=backlogEpoch;return false;
     }
     if(!started){
       if(word.Length!=0){blocked=true;return false;}
       // A soft consonant can interrupt the background for a packet
       // before onset debounce finishes. Keep the last qualified floor
       // for at most 300 ms, never replace it with a single quiet packet.
       age=Math.Min(4801,age+count);
       if(rms>=205&&rms<320&&peak<600||rms>=0&&rms<205&&peak<Math.Max(90,Math.Min(480,rms*3))){
         if(gap!=0||!Matches(rms,peak))learned=0;
         learned=Math.Min(16000,learned+count);
         floor+=(rms-floor)*count/learned;gap=0;
         if(learned>=6400){baseline=floor;hasBaseline=true;age=0;}
       }else if((gap+=count)>4800){learned=gap=0;}
       return false;
     }
     // A revision, competing prefix, quotation or second onset should
     // have the full normal endpoint interval to resolve.
     if(word!=prior){
       if(candidate!=null||!word.StartsWith(prior,StringComparison.Ordinal))blocked=true;
       tail=0;return false;
     }
     if(candidate==null){
       if(word.Length==0||word==skipped)return false;
       bool browser=Dive.BrowserEndpoint(word);
       if(!browser&&Dive.EndpointSamples(word)!=Dive.navigationSamples){
         if(word.Length<=128)skipped=word;
         return false;
       }
       // A 600 ms quiet gap can split “打开设置 … 不对改成打开帮助”.
       // Count a stable tail only after the complete command was heard.
       limit=browser||floor<205?Dive.quietNavigationSamples:Dive.navigationSamples;
       candidate=word;
     }
     if(!Matches(rms,peak)){tail=0;return false;}
     tail=Math.Min(limit,tail+count);
     return tail==limit;
   }
   internal static bool Agrees(string prior,string final,int words,double score){
     return prior==final&&words>0&&score>=.70&&score<=1;
   }
 }
 readonly NavigationTail navigationTail=new NavigationTail();
 // A short, unclear partial can persist in steady noise long after speech
 // ends. It is only a reason to check the audio, never evidence of a stop.
 internal sealed class ShortStopTail {
   readonly StopTail tail=new StopTail();
   bool started,blocked;
   string first,prefix;
   int prefixSamples;
   public void Reset(){started=blocked=false;first=prefix=null;prefixSamples=0;tail.Reset();}
   public void Onset(){if(started)blocked=true;started=true;}
   public bool Due(string word,bool backlog,double rms,int peak,int samples,bool timely=true){
     if(blocked)return false;
     if(backlog){blocked=true;return false;}
     if(first==null){
       if(word.Length==0&&prefix==null)return false;
       if(!started||samples<=0||samples>800){blocked=true;return false;}
       // A single character may precede the unchanged two-character
       // hypothesis. Never count this time towards the 600 ms quiet tail.
       if(word.Length==1){
         if(!timely){blocked=true;return false;}
         if(prefix==null){
           if(!Dive.UnclearSpeech(word,1)){blocked=true;return false;}
           prefix=word;
         }
         prefixSamples+=samples;
         if(word!=prefix||prefixSamples>6400)blocked=true;
         return false;
       }
       if(word.Length!=2||prefix!=null&&(!timely||word[0]!=prefix[0])||!Dive.ShortStopCandidate(word)){blocked=true;return false;}
       first=word;
       return false;
     }
     if(word!=first){blocked=true;return false;}
     if(!tail.Steady(rms>=205,rms,peak,samples))return false;
     blocked=true;
     return timely;
   }
   public static bool Confirmed(string check,int words,double score){
     return check=="停止"&&words==1&&score>=.99&&score<=1;
   }
 }
 readonly ShortStopTail shortStop=new ShortStopTail();
 internal static double UpdateIdleFloor(double floor,double rms,int count){
   double keep=count==800?.9:Math.Pow(.9,count/800.0);
   return floor*keep+rms*(1-keep);
 }
 MemoryStream utterance=new MemoryStream(),spareSentence;
 void ClearUtterance(){WipeSentence(utterance);}
 static void WipeSentence(MemoryStream sentence){
   if(sentence.Length==0)return;
   Array.Clear(sentence.GetBuffer(),0,(int)sentence.Length);
   sentence.SetLength(0);
 }
 MemoryStream TakeSentence(){
   var completed=utterance;
   utterance=Interlocked.Exchange(ref spareSentence,null)??new MemoryStream();
   return completed;
 }
 void ReturnSentence(MemoryStream sentence){
   if(sentence==null)return;
   WipeSentence(sentence);
   Interlocked.CompareExchange(ref spareSentence,sentence,null);
 }
 void AppendUtterance(byte[] samples){
   // MemoryStream grows by replacing its backing array. Wipe the old
   // audio and cap normal growth at one maximum sentence plus a packet.
   var prior=utterance.GetBuffer();
   int used=(int)utterance.Length;
   int required=checked(used+samples.Length);
   if(required>prior.Length){
     utterance.Capacity=Math.Max(required,Math.Min(16000*2*35+deviceBytes,prior.Length*2));
     Array.Clear(prior,0,used);
   }
   utterance.Write(samples,0,samples.Length);
   if(utterance.Length<=16000*2*35)return;
   const int keep=16000*2*30;
   var data=utterance.GetBuffer();
   int length=(int)utterance.Length;
   Buffer.BlockCopy(data,length-keep,data,0,keep);
   Array.Clear(data,keep,length-keep);
   utterance.SetLength(keep);
 }
 readonly SpeechFloorFilter speechFilter=new SpeechFloorFilter();
 string DecodePacket(byte[] samples,out int state){
   if(workerDecoder!=null)return workerDecoder.Accept(samples,out state);
   return DecodeNative(samples,samples.Length,out state);
 }
 string DecodeNative(byte[] samples,int length,out int state){
   if(length<=0||length>samples.Length||(length&1)!=0)throw new InvalidDataException();
   var pinned=GCHandle.Alloc(samples,GCHandleType.Pinned);
   try{state=vosk_recognizer_accept_waveform(rec,pinned.AddrOfPinnedObject(),length);}
   finally{pinned.Free();}
   if(state<0)throw new Exception("语音解码失败");
   return Decode(state==1?vosk_recognizer_result(rec):vosk_recognizer_partial_result(rec),state==1);
 }
 string FinishPacket(){
   if(workerDecoder!=null){
     var result=workerDecoder.Finish();
     stopEndpointReady=true;
     return result;
   }
   var answer=vosk_recognizer_final_result(rec);
   return Decode(answer,true);
 }
 // The producer already needs these levels for immediate interruption.
 // Reuse them on the decoder thread and always measure the original PCM.
 internal static double PacketLevel(byte[] samples,out int peak){
   // waveIn supplies little-endian PCM16. Widen before negating -32768.
   // Even maxAudio fits exactly in the accumulator and in a double.
   int low=0,high=0;
   long power=0;
   for(int j=1;j<samples.Length;j+=2){
     int value=unchecked((short)(samples[j-1]|samples[j]<<8));
     if(value<low)low=value;
     if(value>high)high=value;
     power+=value*value;
   }
   peak=Math.Max(-low,high);
   return Math.Sqrt((double)power/Math.Max(1,samples.Length/2));
 }
 public void Feed(byte[] samples){
   if(stopped)return;
   int generation=Volatile.Read(ref captureGeneration),request=Dive.SpeechRequestId,edits=Dive.SpeechInputId,mark=Dive.SpeechMarkId,peak;
   double rms=PacketLevel(samples,out peak);
   Feed(samples,generation,null,0,null,rms,peak,SampleWindow(generation),request,edits,mark);
 }
 internal int? OnsetChoices{get;private set;}
 internal Dive.SpeechWindow OnsetWindow{get;private set;}
 void Feed(byte[] samples,int generation,CaptureQueue queue,int arrival,int? choices,double rms,int peak,Dive.SpeechWindow window,int request,int? edits=null,int? mark=null){
       if(stopped)return;
       int stamp;
       InputReset reset;
       // A stale frame must never consume a newer interruption's reset.
       lock(reviewLock){
         if(generation!=captureGeneration)return;
         stamp=revision;
         if(endpointZeros>=0)
           endpointZeros=peak==0&&!CatchingUp&&samples.Length%2==0?endpointZeros-samples.Length/2:-1;
         reset=resetRequested;resetRequested=InputReset.None;
       }
       if(reset!=InputReset.None){
         ResetInput(reset);
         if(stopped||stamp!=Revision)return;
       }
       if(Volume!=null){
         Volume(peak/7600f);
         if(stopped||stamp!=Revision)return;
       }
       if(draining){
         drainQuiet=activity.Loud(rms)?0:drainQuiet+samples.Length/2;
         if(drainQuiet>=9600)draining=false; // 600 ms at 16 kHz, including short packets
         return;
       }
       int packetEpoch=BacklogEpoch;
       bool packetLate=CatchingUp;
       bool onset=activity.Update(rms,samples.Length/2,choices,window,request,edits,packetEpoch,packetLate,mark);
       if(onset){
           if(portable)shortStop.Onset();
           if(Transcript!=null){
             if(stamp!=Revision)return;
             if(!NewSegment(ref stamp,activity.StartRequest,activity.StartInput,activity.StartEpoch,activity.StartDelayed,activity.StartMark))return;
             if(Started!=null){
               OnsetChoices=activity.StartChoices;OnsetWindow=activity.StartWindow;
               try{Started(stamp);}finally{OnsetChoices=null;OnsetWindow=null;}
               if(stopped||stamp!=Revision)return;
             }
           }
           if(Onset!=null){
             Onset();
             if(stopped||stamp!=Revision)return;
           }
       }
       // Only learn a low, steady idle floor. Never chase the speaker's
       // volume or a sudden burst of noise while a command is in progress.
       if(!activity.Talking&&previous.Length==0&&rms<200&&peak<750)
         idleFloor=UpdateIdleFloor(idleFloor,rms,samples.Length/2);
       double threshold=Math.Max(110,Math.Min(205,idleFloor*1.3));
       silentSamples=rms<threshold&&peak<Math.Max(650,threshold*4)?Math.Min(32000,silentSamples+samples.Length/2):0;
       if(portable){TrackCorrectionTail(samples.Length,rms,peak);RememberAudio(samples);}
       else AppendUtterance(samples);
       int state;
       string text;
       try{
         var decoded=portable?speechFilter.Apply(samples,rms,peak,LearnBackground()):samples;
         if(stopped||stamp!=Revision)return;
         text=DecodePacket(decoded,out state);
       }finally{
         // The decoder is synchronous. Endpoint checks below use only the
         // source length and levels, never the filtered waveform.
         if(portable)speechFilter.ReleaseOutput();
       }
       if(stopped||stamp!=Revision)return;
       // A slow native call can outlast the packet budget even if capture
       // is descheduled. Do not start a second decode on an expired result.
       if(queue!=null){
         queue.CheckDecodedAge(generation,arrival);
         if(stopped||stamp!=Revision)return;
       }
       bool natural=state==1;
       bool forcedControl=false;
       bool stopSegment=false;
       bool latched=portable&&StopLatched(previous);
       bool noiseEndpoint=state==0&&portable&&stopTail.Update(text,previous,CatchingUp,rms,peak,samples.Length/2,
         latched&&navigationTail.StopBackground(onset,BacklogEpoch,rms,peak));
       bool navigationEndpoint=state==0&&portable&&!latched&&
         navigationTail.Due(onset,text,previous,CatchingUp,BacklogEpoch,rms,peak,samples.Length/2)&&
         stamp==Revision&&(queue==null||queue.ReadyForEndpoint(arrival));
       if(state==0&&latched&&stopTail.Matched&&!activity.Talking&&!CatchingUp&&
          workerDecoder!=null&&stamp==Revision&&(queue==null||queue.ReadyForStop(arrival))){
         // Flush decoder context in noise. A segment-only close can leave
         // a spurious prefix on the next command. Never emit a replacement
         // action from a stop, even if the full decoder changes its mind.
         text=FinishPacket();
         if(!Dive.ExactStop(text))text="";
         state=1;
       }else if(state==0&&portable&&!CatchingUp&&silentSamples>=Dive.controlSamples&&text.Length>0&&
          text==previous&&ControlTailReady(text,silentSamples)&&
          (queue==null||queue.ReadyForEndpoint(arrival))){
         // Ask the decoder for its final hypothesis. Never submit a partial.
         forcedControl=!latched;
         if(SegmentStop(workerDecoder!=null&&!stopEndpointReady,text,previous,silentSamples)){
           stopSegment=true;
           text=workerDecoder.FinishStopSegment();
           stopEndpointReady=Dive.ExactStop(text);
         }else text=FinishPacket();
         state=1;
       }else if(state==0&&(navigationEndpoint||noiseEndpoint&&
          ControlTailReady(text,silentSamples,true)&&
          (queue==null||queue.ReadyForEndpoint(arrival)))&&!CatchingUp){
         int epoch=BacklogEpoch;
         text=FinishPacket();
         if(navigationEndpoint&&!Dive.EndpointInterrupt(text)&&
            (!NavigationTail.Agrees(previous,text,scoredWords,confidence)||epoch!=BacklogEpoch||CatchingUp||
             queue!=null&&!queue.StillQuiet(arrival,navigationTail)))text="";
         state=1;
       }
       bool rejectedStop=false;
       if(state==0&&portable&&!latched&&shortStop.Due(text,CatchingUp,rms,peak,samples.Length/2,
           queue==null||queue.TimelyForReview(arrival))&&stamp==Revision){
         int epoch=BacklogEpoch;
         var review=ReviewShortAudio();
         if(queue!=null)queue.CheckDecodedAge(generation,arrival);
         if(ShortStopTail.Confirmed(review.Text,review.Words,review.Score)&&!CatchingUp&&epoch==BacklogEpoch&&stamp==Revision){
           // Require the unrestricted decoder to agree. A disagreeing
           // forced final must never launch a command or edit the draft.
           text=FinishPacket();
           if(text!="停止")text="";
           rejectedStop=text.Length==0;
           state=1;
         }
       }
       bool rejectedControl=forcedControl&&!ControlResultAllowed(previous,Dive.NormalizeVoiceCommand(text));
       if(rejectedControl)text="";
       if(state==1){
         if(!natural&&queue!=null)queue.CheckDecodedAge(generation,arrival);
         if(stopped||stamp!=Revision)return;
         if(portable&&queue!=null&&!onset&&stamp==Revision){
           int current=BacklogEpoch;
           navigationTail.ObserveFinal(current,!natural&&!stopSegment,!CatchingUp&&queue.TimelyForReview(arrival),text,scoredWords,confidence);
         }
         silentSamples=0;stopTail.Reset();shortStop.Reset();navigationTail.Reset();
       }
       bool repeatHint=false,unresolvedMute=false,verifiedCorrection=false;
       bool afterStop=state==1&&latched;
       if(state==1)partialSource=partialCommand=null;
       if(natural&&afterStop&&Dive.ExactStop(text))stopEndpointReady=true;
       if(portable&&!afterStop){
         text=NormalizePacket(text,state==1);
         // A stable pause or mute rescored as an unrelated short noun must
         // never become a new task. Never promote a partial action or resume.
         if(!rejectedControl&&state==1&&text.Length<=2&&Dive.UnclearSpeech(text,confidence)&&
            previous=="暂停")text=previous;
         if(state==1&&Dive.ShortMute(text)){
           if(natural&&Dive.ConfirmShortMute(previous,text,scoredWords,confidence))text="关闭麦克风";
           else unresolvedMute=true;
         }else if(state==1&&ReviewMute(previous,text)){
           var review=ReviewShortAudio(true);
           text=ResolveMute(text,review.Text,review.Words==2?review.Score:0);
           unresolvedMute=text!="关闭麦克风";
         }else if(state==1&&confidence>0&&confidence<.70&&CorrectionShape(text)&&!SegmentDelayed(stamp)){
           verifiedCorrection=TryCorrection(text,stamp,queue,arrival);
           if(verifiedCorrection&&AbandonedHome(text))text="打开主页不对"+text.Substring(6);
         }else if(state==1&&confidence>0&&confidence<.70&&Dive.RepeatSoundHint(text)&&!SegmentDelayed(stamp)){
           // Keep the original transcript. Only the voice gate may resolve
           // this hint, after checking the live mark and requiring approval.
           int epoch=BacklogEpoch;
           repeatHint=(queue==null||queue.TimelyForReview(arrival))&&ReviewShortAudio().RepeatConfirmed&&
             !CatchingUp&&epoch==BacklogEpoch&&stamp==Revision;
         }
         // Only review an unclear noun. A weak action such as "继续" must
         // never inherit a higher confidence from a different recognition pass.
         else if(state==1&&text.Length>0&&text.Length<=2&&Dive.UnclearSpeech(text,1))
           text=ReviewShortAudio().Control(text,confidence);
       }
       if(portable&&state==1)ForgetCorrection();
       if(portable&&state==1)ForgetAudio();
       if(stopped||stamp!=Revision)return;
       if(queue!=null)queue.CheckDecodedAge(generation,arrival);
       if(stopped||stamp!=Revision)return;
       // Quiet speech can produce text without a confirmed activity onset.
       // Bind that first result to the input packet, not decoder return time.
       if(Transcript!=null&&text.Length>0&&(atBoundary||previous.Length==0)){
         if(!NewSegment(ref stamp,activity.Rising?activity.StartRequest:request,activity.Rising?activity.StartInput:edits,
             activity.Rising?activity.StartEpoch:packetEpoch,activity.Rising?activity.StartDelayed:packetLate,
             activity.Rising?activity.StartMark:mark))return;
       }
       if(state==1){
         if(text.Length>0||previous.Length>0){
           if(afterStop)FinishStop(text,stamp);
           else if(rejectedStop)RejectStop(stamp);
           else if(rejectedControl){if(Uncertain!=null)Uncertain("",stamp);}
           else if(text=="停止"||text=="停滞"||text=="停下")Publish("停止",true,stamp);
           else if(unresolvedMute){if(Uncertain!=null)Uncertain(text,stamp);}
           else if(portable&&Uncertain!=null&&!repeatHint&&!verifiedCorrection&&Dive.UnclearSpeech(text,confidence)){
             if(natural&&workerDecoder!=null)MarkUncertainEndpoint(stamp,queue!=null&&Transcript!=null);
             Uncertain(text,stamp);
           }
           else if(repeatHint){VerifiedRepeats++;FinishSegment(text,stamp);}
           else FinishSegment(text,stamp,!portable);
           atBoundary=true;
         }else if(Transcript!=null&&SegmentDelayed(stamp)){
           // A genuine empty decoder final ends an expired onset too.
           // Otherwise its delay could poison the next independent phrase.
           atBoundary=true;
         }
         previous="";ClearUtterance();
       }else ForwardPartial(text,stamp);

 }
 const int deviceBytes=1600;
 const int deviceBuffers=80;
 // Drain a burst of completed empty headers without delaying real PCM
 // behind it. A driver continuously returning empties still gets throttled.
 static bool ThrottleEmpty(int count,ref int emptyRun){
   if(count!=0){emptyRun=0;return false;}
   if(emptyRun<deviceBuffers)emptyRun++;
   return emptyRun==deviceBuffers;
 }
 static readonly int recordedOffset=Marshal.OffsetOf(typeof(Header),"recorded").ToInt32();
 static readonly int flagsOffset=Marshal.OffsetOf(typeof(Header),"flags").ToInt32();
 static int RecordedBytes(IntPtr header){
   if((Marshal.ReadInt32(header,flagsOffset)&1)==0)return -1;
   int length=Marshal.ReadInt32(header,recordedOffset);
   if(length<0||length>deviceBytes||(length&1)!=0)throw new InvalidDataException("录音缓冲区长度无效");
   return length;
 }
 const uint callbackEvent=0x00050000;
 delegate uint OpenCapture(out IntPtr handle,uint device,ref Format format,IntPtr callback,IntPtr instance,uint flags);
 bool OpenDevice(OpenCapture open,AutoResetEvent ready,ref Format format,out IntPtr handle){
   uint result=open(out handle,0xffffffff,ref format,ready.SafeWaitHandle.DangerousGetHandle(),IntPtr.Zero,callbackEvent);
   // Fall back only when the driver rejects the notification mode.
   // Device busy, access denied and other failures are never retried.
   if((result==8||result==10||result==11)&&!stopped)
     result=open(out handle,0xffffffff,ref format,IntPtr.Zero,IntPtr.Zero,0);
   Check(result);
   return !stopped;
 }
 bool WaitForDevice(AutoResetEvent ready){
   // An event is a hint only. Always recheck WHDR_DONE, even for spurious
   // notifications. Keep the previous polling bound for silent drivers.
   return !stopped&&ready.WaitOne(10)&&!stopped;
 }
 // A driver may still own headers after a failed reset. Keep both their
 // storage and the event handle alive until the driver releases them.
 sealed class DeviceLease {
   public readonly AutoResetEvent ready=new AutoResetEvent(false);
   public readonly IntPtr[] buffers=new IntPtr[deviceBuffers];
   public int prepared;
   public IntPtr handle;
   public bool opened;
   internal bool retiring; // Protected by the pending-device list.
   static readonly byte[] silence=new byte[deviceBytes];
   public bool Release(Func<IntPtr,uint> reset,Func<IntPtr,uint> stop,
       Func<IntPtr,IntPtr,int,uint> unprepare,Func<IntPtr,uint> close,Action<IntPtr> free){
     int size=Marshal.SizeOf(typeof(Header));
     for(int attempt=0;opened&&attempt<2;attempt++){
       if(reset(handle)!=0)stop(handle);
       bool pending=false;
       for(int i=0;i<buffers.Length;i++){
         var p=buffers[i];
         if(p==IntPtr.Zero)continue;
         if(i<prepared&&unprepare(handle,p,size)!=0){pending=true;continue;}
         Marshal.Copy(silence,0,IntPtr.Add(p,size),deviceBytes);
         free(p);buffers[i]=IntPtr.Zero;
       }
       if(!pending&&close(handle)==0)opened=false;
       // Give asynchronous buffer returns one bounded notification window.
       // A wake is only a hint. The next unprepare still decides ownership.
       if(pending&&attempt==0)ready.WaitOne(10);
     }
     if(opened)return false;
     ready.Dispose();
     return true;
   }
   public bool ReleaseNative(){
     return Release(waveInReset,waveInStop,waveInUnprepareHeader,waveInClose,Marshal.FreeHGlobal);
   }
 }
 static readonly System.Collections.Generic.List<DeviceLease> pendingDevices=new System.Collections.Generic.List<DeviceLease>();
 // Never hold the list lock around a driver call. A delayed retry and a
 // manual reopen can race, but only one may touch the headers or handle.
 static bool RetireDevice(System.Collections.Generic.List<DeviceLease> pending,DeviceLease lease,Func<DeviceLease,bool> retire){
   lock(pending){
     if(!pending.Contains(lease))return true;
     if(lease.retiring)return false;
     lease.retiring=true;
   }
   bool released=false;
   try{return released=retire(lease);}
   finally{
     lock(pending){
       if(released)pending.Remove(lease);
       lease.retiring=false;
     }
   }
 }
 // A completed waveInReset can precede the last header return. Give the
 // driver a bounded chance to finish even if the user never reopens voice.
 // The pending list retains ownership if all attempts fail.
 static async Task RetryDeviceClose(System.Collections.Generic.List<DeviceLease> pending,DeviceLease lease,
     Func<DeviceLease,bool> retire,Func<int,Task> delay){
   foreach(int ms in new[]{100,400,1500,5000}){
     await delay(ms).ConfigureAwait(false);
     if(RetireDevice(pending,lease,retire))return;
   }
 }
 static async void DeferDeviceClose(DeviceLease lease){
   lock(pendingDevices)pendingDevices.Add(lease);
   try{await RetryDeviceClose(pendingDevices,lease,item=>item.ReleaseNative(),ms=>Task.Delay(ms)).ConfigureAwait(false);}
   catch(Exception){
     // The next explicit reopen must still retire this exact lease
     // successfully before it is allowed to load a model or open a device.
   }
 }
 bool PrepareCapture(System.Collections.Generic.List<DeviceLease> pending,Func<DeviceLease,bool> retire,Action load){
   while(!stopped){
     DeviceLease lease;
     lock(pending){
       if(pending.Count==0)break;
       lease=pending[0];
     }
     if(stopped)return false;
     if(!RetireDevice(pending,lease,retire)&&!stopped)
       throw new InvalidOperationException("上次麦克风仍在关闭，请稍后再试");
   }
   // Avoid starting a decoder process or loading the model when a
   // previous device is still busy or reopening has been cancelled.
   if(stopped)return false;
   load();
   return !stopped;
 }
 public void Run(){
   if(!PrepareCapture(pendingDevices,item=>item.ReleaseNative(),LoadForCapture))return;
   var lease=new DeviceLease();
   deviceReady=lease.ready;
   try{RunDevice(lease);}
   finally{deviceReady=null;}
 }
 void RunDevice(DeviceLease lease){
   var ready=lease.ready;
   var fmt=new Format{type=1,channels=1,rate=16000,bytes=32000,align=2,bits=16};
   IntPtr mic;
   var buffers=lease.buffers;int size=Marshal.SizeOf(typeof(Header));
   CaptureQueue capture=null;
   try{
     if(stopped)return;
     bool active=OpenDevice(waveInOpen,ready,ref fmt,out mic);
     lease.handle=mic;lease.opened=true;
     if(!active)return;
     // Start the decoder consumer while the native buffers are prepared.
     capture=new CaptureQueue(this);
     for(int i=0;i<buffers.Length;i++){
       if(stopped)return;
       var p=buffers[i]=Marshal.AllocHGlobal(size+deviceBytes);
       Marshal.StructureToPtr(new Header{data=IntPtr.Add(p,size),length=deviceBytes},p,false);
       Check(waveInPrepareHeader(mic,p,size));lease.prepared++;
       Check(waveInAddBuffer(mic,p,size));
     }
     if(!capture.PrepareDevice()||stopped)return;
     var timeline=new CaptureTimeline(Environment.TickCount);
     Check(waveInStart(mic));int index=0,emptyRun=0;
     if(!stopped&&Listening!=null)Listening();
     while(!stopped){
       capture.CheckWorker();
       var p=buffers[index];
       int count=RecordedBytes(p);
       if(count<0){timeline.WaitingForDevice();capture.CheckDevice();WaitForDevice(ready);continue;}
       // Empty buffers are not a new point of reference for audio age.
       int arrival=count==0?Environment.TickCount:timeline.Arrival(Environment.TickCount,count/2);
       var samples=count==0?null:capture.Rent(count);
       try{
         if(samples!=null)Marshal.Copy(IntPtr.Add(p,size),samples,0,count);
         Check(waveInAddBuffer(mic,p,size));index=(index+1)%buffers.Length;
       }catch{if(samples!=null)capture.Return(samples);throw;}
       bool throttle=ThrottleEmpty(count,ref emptyRun);
       if(samples==null){capture.CheckDevice();if(throttle&&!stopped)Thread.Sleep(10);}
       else capture.AcceptOwned(samples,arrival);
     }
   }catch(Exception e){
     if(capture!=null)Fail(e);
     throw;
   }finally{
     // Only managed PCM copies reach the decoder. Never hold the device
     // open while waiting for a slow or failed decode to return.
     try{
       if(!lease.ReleaseNative())DeferDeviceClose(lease);
     }finally{if(capture!=null)capture.Dispose();}
   }
 }
 public void Dispose(){
   Stop();
   try{ReviewsDone().GetAwaiter().GetResult();}
   finally{
     try{if(workerDecoder!=null)workerDecoder.Dispose();}
     finally{workerDecoder=null;ReleaseRecognition();}
   }
 }
 // Successful requests flush explicitly. On cancellation abandon any
 // unfinished text in the writer instead of flushing it on shutdown.
 static void CloseReviewPipes(Stream input,TextReader output){
   try{input.Close();}catch(IOException){}
   finally{try{output.Close();}catch(IOException){}}
 }
 void ReleaseRecognition(){
   try{
     if(pass!=null){
       try{
         CloseReviewPipes(pass.StandardInput.BaseStream,pass.StandardOutput);
         FinishDecoder(pass.WaitForExit,pass.Kill,500,500);
       }finally{pass.Dispose();pass=null;}
     }
   }finally{ReleaseLocalModel();}
 }
 void ReleaseLocalModel(){
   spareSentence=null;
   ForgetPartial();resultA=resultB=null;partialChars=null;
   ClearUtterance();utterance.Capacity=0;reviewBuffer=null;
   previous="";partialSource=partialCommand=null;
   if(controls!=IntPtr.Zero){vosk_recognizer_free(controls);controls=IntPtr.Zero;}
   Array.Clear(recent,0,recent.Length);recentPos=recentSize=0;
   ForgetCorrection();
   speechFilter.Reset();
   if(rec!=IntPtr.Zero)vosk_recognizer_free(rec);
   if(model!=IntPtr.Zero)vosk_model_free(model);
   rec=model=IntPtr.Zero;
 }
}
