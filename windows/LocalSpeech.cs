using System;
using System.Diagnostics;
using System.Text;
using System.IO;
using System.Threading.Tasks;

static class LocalSpeech {
 static Process worker;
 static readonly object gate=new object();
 static int generation;
 static System.Threading.Timer expiry;
 static void Retire(){
   if(expiry!=null){expiry.Dispose();expiry=null;}
   var old=worker;worker=null;
   if(old==null)return;
   // Detach before waiting for Python. Never wait on the WPF dispatcher.
   Task.Run(()=>{
     using(old){
       try{old.StandardInput.Close();}catch{}
       try{if(!old.WaitForExit(2000))old.Kill();}catch{}
     }
   });
 }
 static void ScheduleRelease(int ticket,int delay){
   if(expiry!=null)expiry.Dispose();
   expiry=new System.Threading.Timer(_=>{
     lock(gate){if(ticket==generation)Retire();}
   },null,delay,System.Threading.Timeout.Infinite);
 }
 public static void ReleaseOnHide(){
   int ticket=System.Threading.Volatile.Read(ref generation);
   Task.Run(()=>{lock(gate){if(ticket==generation)Retire();}});
 }
 internal static int WorkerId{get{lock(gate){return worker==null?0:worker.Id;}}}
 public static byte[] Synthesize(string text){
   lock(gate){
    var ticket=System.Threading.Interlocked.Increment(ref generation);
    try{
     if(worker==null||worker.HasExited){
       Retire();
       var root=SpeechAssets.Root;
       var python=File.ReadAllText(Path.Combine(root,"python.txt")).Trim();
       var start=new ProcessStartInfo(python,"-I -B speak.py"){
         UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
         RedirectStandardOutput=true,WorkingDirectory=root
       };
       worker=Process.Start(start);
     }
     worker.StandardInput.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(text)));
     worker.StandardInput.Flush();
     var response=worker.StandardOutput.ReadLineAsync();
     if(!response.Wait(20000))throw new TimeoutException();
     var bytes=Convert.FromBase64String(response.Result);
     if(bytes.Length<=44)throw new Exception("空语音");
     ScheduleRelease(ticket,45000);
     return bytes;
    }catch{Retire();throw;}
   }
 }
}
