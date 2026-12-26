using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;

static class FallbackVoice {
 static FallbackVoice(){SpeechAssets.Load("espeak-ng.dll");}
 [UnmanagedFunctionPointer(CallingConvention.Cdecl)]delegate int Handler(IntPtr data,int samples,IntPtr events);
 [DllImport("espeak-ng",CallingConvention=CallingConvention.Cdecl)]static extern int espeak_Initialize(int output,int duration,byte[] path,int options);
 [DllImport("espeak-ng",CallingConvention=CallingConvention.Cdecl)]static extern int espeak_SetVoiceByName(string lang);
 [DllImport("espeak-ng",CallingConvention=CallingConvention.Cdecl)]static extern void espeak_SetSynthCallback(Handler callback);
 [DllImport("espeak-ng",CallingConvention=CallingConvention.Cdecl)]static extern int espeak_Synth(byte[] text,UIntPtr size,int position,int type,int end,uint flags,IntPtr id,IntPtr user);
 static int rate;
 static readonly object sync=new object();
 public static byte[] Wav(string text){
   lock(sync){
     if(rate<=0){
       rate=espeak_Initialize(2,0,Encoding.UTF8.GetBytes(SpeechAssets.Root.TrimEnd('\\')+"\0"),0);
       if(rate<=0||espeak_SetVoiceByName("cmn")!=0)throw new Exception("无法启动离线朗读");
     }
     using(var stream=new MemoryStream())
     using(var writer=new BinaryWriter(stream)){
       stream.Position=44;
       Handler cb=(ptr,n,evt)=>{
         if(ptr!=IntPtr.Zero&&n>0){var buf=new byte[n*2];Marshal.Copy(ptr,buf,0,n*2);stream.Write(buf,0,n*2);}
         return 0;
       };
       espeak_SetSynthCallback(cb);
       var bytes=Encoding.UTF8.GetBytes(text+"\0");
       int code=espeak_Synth(bytes,(UIntPtr)bytes.Length,0,1,0,1,IntPtr.Zero,IntPtr.Zero);
       GC.KeepAlive(cb);
       if(code!=0||stream.Length<=44)throw new Exception("朗读失败");
       int size=(int)stream.Length-44;stream.Position=0;
       writer.Write(Encoding.ASCII.GetBytes("RIFF"));writer.Write(36+size);writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
       writer.Write(16);writer.Write((short)1);writer.Write((short)1);writer.Write(rate);writer.Write(rate*2);writer.Write((short)2);writer.Write((short)16);
       writer.Write(Encoding.ASCII.GetBytes("data"));writer.Write(size);
       return stream.ToArray();
     }
   }
 }
}
