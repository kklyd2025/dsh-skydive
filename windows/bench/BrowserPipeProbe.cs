using System;
using System.Diagnostics;
using System.Threading;
partial class Dive {
 [System.Runtime.InteropServices.DllImport("kernel32.dll")]
 static extern IntPtr GetStdHandle(int number);
 [System.Runtime.InteropServices.DllImport("kernel32.dll")]
 static extern bool SetHandleInformation(IntPtr handle,uint mask,uint flags);
 static int Main(string[] args){
   if(args[0]=="writer"){
     // A synthetic launcher which emits bytes that are not UTF-8 JSON.
     try{var output=args.Length==1?Console.OpenStandardOutput():new System.IO.FileStream(
       new Microsoft.Win32.SafeHandles.SafeFileHandle(new IntPtr(long.Parse(args[1])),false),System.IO.FileAccess.Write,4096,false);output.WriteByte(255);output.WriteByte(10);output.Flush();}catch(Exception){}
     return 0;
   }
   Console.WriteLine("{\"visible\":false,\"barProtocol\":1,\"stopProtocol\":1}");
   Console.Out.Flush();
   if(Console.ReadLine()==null)return 21;
   var info=new ProcessStartInfo(typeof(Dive).Assembly.Location,"writer"){UseShellExecute=false,CreateNoWindow=true};
   if(args[0]!="baseline"&&!SetHandleInformation(GetStdHandle(-11),1,1))return 24;
   if(args[0]!="baseline")info.Arguments+=" "+GetStdHandle(-11).ToInt64();
   if(args[0]!="isolated"){
     using(var process=Process.Start(info)){if(!process.WaitForExit(3000))return 22;}
   }else{
     if(!ApplicationProcess.Start(info))return 23;
   }
   Thread.Sleep(250);
   Console.WriteLine("{\"visible\":true}");
   Console.Out.Flush();
   Thread.Sleep(250);
   return 0;
 }
}
