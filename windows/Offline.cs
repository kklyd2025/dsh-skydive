using System;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

sealed partial class Offline : IDisposable {
 static readonly Lazy<bool> loaded=new Lazy<bool>(()=>{SpeechAssets.Load("libvosk.dll");return true;});
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern IntPtr vosk_model_new(byte[] path);
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern void vosk_model_free(IntPtr model);
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern IntPtr vosk_recognizer_new(IntPtr model,float rate);
 [DllImport("libvosk",CallingConvention=CallingConvention.Cdecl)]static extern void vosk_recognizer_free(IntPtr rec);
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
 [DllImport("winmm")]static extern uint waveInClose(IntPtr h);
 IntPtr model,rec;
 volatile bool stopped;
 public Action<string,bool> Result;
 public Action<float> Volume;
 public Action Onset;
 int above,quiet;
 bool talking;
 double noise=90;
 public static string ModelDir{get{return Path.Combine(SpeechAssets.Root,"vosk-model-small-cn-0.22");}}
 public void Load(){
   if(!loaded.Value)throw new InvalidOperationException("离线语音不可用");
   StartPass();vosk_set_log_level(-1);
   model=vosk_model_new(System.Text.Encoding.UTF8.GetBytes(ModelDir+"\0"));
   if(model==IntPtr.Zero)throw new Exception("中文语音模型无法加载");
   rec=vosk_recognizer_new(model,16000);
   if(rec==IntPtr.Zero)throw new Exception("语音识别初始化失败");
 }
 static string Decode(IntPtr p,bool final){
   int n=0;while(n<1048576&&Marshal.ReadByte(p,n)!=0)n++;
   var bytes=new byte[n];Marshal.Copy(p,bytes,0,n);
   var data=new JavaScriptSerializer().Deserialize<System.Collections.Generic.Dictionary<string,object>>(System.Text.Encoding.UTF8.GetString(bytes));
   return ((string)data[final?"text":"partial"]).Replace(" ","");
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
 string Refine(byte[] data,string first){
   if(SpeechAssets.Portable)return first;
   if(pass==null||pass.HasExited)throw new Exception("中文复核模型启动失败");
   pass.StandardInput.WriteLine(Convert.ToBase64String(data));pass.StandardInput.Flush();
   var result=pass.StandardOutput.ReadLineAsync();
   if(!result.Wait(12000))throw new Exception("离线语音处理超时");
   string corrected=System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(result.Result));
   return String.IsNullOrWhiteSpace(corrected)?first:corrected;
 }
 public string Test(byte[] audio){
   var handle=GCHandle.Alloc(audio,GCHandleType.Pinned);
   try{vosk_recognizer_accept_waveform(rec,handle.AddrOfPinnedObject(),audio.Length);return Refine(audio,Decode(vosk_recognizer_final_result(rec),true));}
   finally{handle.Free();}
 }
 static void Check(uint result){if(result!=0)throw new Exception("麦克风不可用 · "+result);}
 public void Stop(){stopped=true;}
 string previous="";
 readonly MemoryStream utterance=new MemoryStream();
 public void Feed(byte[] samples){Feed(samples,Volatile.Read(ref captureGeneration));}
 void Feed(byte[] samples,int generation){
       if(stopped)return;
       int stamp,reset;
       // A stale frame must never consume a newer interruption's reset.
       lock(reviewLock){
         if(generation!=captureGeneration)return;
         stamp=revision;
         reset=Interlocked.Exchange(ref resetRequested,0);
       }
       if(reset!=0)ResetInput(reset==2);
       int peak=0;
       for(int j=0;j+1<samples.Length;j+=2)peak=Math.Max(peak,Math.Abs((int)BitConverter.ToInt16(samples,j)));
       if(Volume!=null)Volume(peak/7600f);
       double power=0;
       for(int j=0;j+1<samples.Length;j+=2){double value=BitConverter.ToInt16(samples,j);power+=value*value;}
       double rms=Math.Sqrt(power/Math.Max(1,samples.Length/2));
       bool loud=rms>Math.Max(340,noise*3.5);
       if(draining){
         drainQuiet=loud?0:drainQuiet+samples.Length/2;
         if(drainQuiet>=9600)draining=false; // 600 ms at 16 kHz, including short packets
         return;
       }
       if(loud){
         quiet=0;
         if(++above>=2&&!talking){
           talking=true;
           if(Transcript!=null){
             if(stamp!=Revision)return;
             if(!NewSegment(ref stamp))return;
             if(Started!=null)Started(stamp);
           }
           if(Onset!=null)Onset();
         }
       }else{
         above=0;noise=noise*.95+rms*.05;
         if(++quiet>=6)talking=false;
       }
       utterance.Write(samples,0,samples.Length);
       if(utterance.Length>16000*2*35){
         var tail=utterance.ToArray();utterance.SetLength(0);utterance.Write(tail,tail.Length-960000,960000);
       }
       int state;
       var pinned=GCHandle.Alloc(samples,GCHandleType.Pinned);
       try{state=vosk_recognizer_accept_waveform(rec,pinned.AddrOfPinnedObject(),samples.Length);}
       finally{pinned.Free();}
       if(state<0)throw new Exception("语音解码失败");
       var text=Decode(state==1?vosk_recognizer_result(rec):vosk_recognizer_partial_result(rec),state==1);
       if(stamp!=Revision)return;
       if(Transcript!=null&&text.Length>0&&atBoundary){if(!NewSegment(ref stamp))return;}
       if(state==1){
         if(text.Length>0||previous.Length>0){
           if(text=="停止"||text=="停滞"||text=="停下")Publish("停止",true,stamp);
           else FinishSegment(utterance.ToArray(),text,stamp);
           atBoundary=true;
         }
         utterance.SetLength(0);
       }else if(text.Length>0&&text!=previous)Publish(text,false,stamp);
       if(state==1)previous="";
       else if(text.Length>0)previous=text;

 }
 public void Run(){
   Load();if(stopped)return;
   var fmt=new Format{type=1,channels=1,rate=16000,bytes=32000,align=2,bits=16};
   IntPtr mic;
   Check(waveInOpen(out mic,0xffffffff,ref fmt,IntPtr.Zero,IntPtr.Zero,0));
   var buffers=new IntPtr[80];int size=Marshal.SizeOf(typeof(Header));
   try{
     for(int i=0;i<buffers.Length;i++){
       var p=buffers[i]=Marshal.AllocHGlobal(size+1600);
       Marshal.StructureToPtr(new Header{data=IntPtr.Add(p,size),length=1600},p,false);
       Check(waveInPrepareHeader(mic,p,size));Check(waveInAddBuffer(mic,p,size));
     }
     if(stopped)return;
     Check(waveInStart(mic));int index=0;
     using(var capture=new CaptureQueue(this))
     while(!stopped){
       capture.CheckWorker();
       var p=buffers[index];var header=(Header)Marshal.PtrToStructure(p,typeof(Header));
       if((header.flags&1)==0){Thread.Sleep(10);continue;}
       var samples=new byte[header.recorded];Marshal.Copy(header.data,samples,0,samples.Length);
       Check(waveInAddBuffer(mic,p,size));index=(index+1)%buffers.Length;
       capture.Accept(samples);
     }
   }finally{
     waveInReset(mic);
     foreach(var p in buffers)if(p!=IntPtr.Zero){waveInUnprepareHeader(mic,p,size);Marshal.FreeHGlobal(p);}
     waveInClose(mic);
   }
 }
 public void Dispose(){
   stopped=true;ReviewsDone().Wait();
   if(pass!=null){try{pass.StandardInput.Close();if(!pass.WaitForExit(500))pass.Kill();}catch{}pass.Dispose();pass=null;}
   if(rec!=IntPtr.Zero)vosk_recognizer_free(rec);
   if(model!=IntPtr.Zero)vosk_model_free(model);
   rec=model=IntPtr.Zero;
 }
}
