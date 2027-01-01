using System;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Runtime.InteropServices;

partial class Dive {
 // A launcher may return immediately, stay alive, or delegate to an
 // existing application. None of these receipts authorizes a window read.
 static class ApplicationProcess {
 internal enum State { Delegated, Running, Returned }
 internal static Action<string> trace;
 [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int kind);
 [DllImport("kernel32.dll")] static extern bool GetHandleInformation(IntPtr handle,out uint flags);
 [DllImport("kernel32.dll")] static extern bool SetHandleInformation(IntPtr handle,uint mask,uint flags);
 internal static void ProtectTransport(){
   foreach(int kind in new[]{-10,-11,-12}){
     var h=GetStdHandle(kind);
     if(h==IntPtr.Zero||h==new IntPtr(-1))continue;
     uint flags;
     if(!GetHandleInformation(h,out flags)||(flags&1)!=0&&!SetHandleInformation(h,1,0))
       throw new IOException("无法隔离宿主通信，未启动应用");
   }
 }
 [StructLayout(LayoutKind.Sequential)]
 struct ExternalStartInfo {
   internal int cb;
   internal IntPtr reserved,desktop,title;
   internal int x,y,width,height,cols,rows,fill,flags;
   internal short show,reservedLength;
   internal IntPtr reservedBytes,input,output,error;
 }
 [StructLayout(LayoutKind.Sequential)]
 struct ExternalProcessInfo {
   internal IntPtr process,thread;
   internal uint processId,threadId;
 }
 [DllImport("kernel32.dll",EntryPoint="CreateProcessW",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
 static extern bool CreateExternalProcess(string application,StringBuilder command,IntPtr pa,IntPtr ta,bool inherit,
   uint flags,IntPtr environment,string cwd,ref ExternalStartInfo startup,out ExternalProcessInfo created);
 [DllImport("kernel32.dll",EntryPoint="WaitForSingleObject")]
 static extern uint WaitExternalProcess(IntPtr process,uint timeout);
 [DllImport("kernel32.dll",EntryPoint="GetExitCodeProcess")]
 static extern bool ExternalProcessCode(IntPtr process,out int code);
 [DllImport("kernel32.dll",EntryPoint="CloseHandle")]
 static extern bool CloseExternalHandle(IntPtr handle);
 internal static bool Start(ProcessStartInfo info){
   ProtectTransport();
   if(info.UseShellExecute||!Path.IsPathRooted(info.FileName)||info.FileName.IndexOf('"')>=0||
      info.FileName.IndexOf('\0')>=0||info.Arguments.IndexOf('\0')>=0)return false;
   var command=new StringBuilder("\""+info.FileName+"\" "+info.Arguments);
   var startup=new ExternalStartInfo{cb=Marshal.SizeOf(typeof(ExternalStartInfo))};
   ExternalProcessInfo child;
   if(!CreateExternalProcess(info.FileName,command,IntPtr.Zero,IntPtr.Zero,false,info.CreateNoWindow?0x08000000u:0u,
       IntPtr.Zero,String.IsNullOrEmpty(info.WorkingDirectory)?null:info.WorkingDirectory,ref startup,out child))
     throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
   try{return Accept(true,child.process);}
   finally{CloseExternalHandle(child.thread);}
 }
 // Borrowed for inspection. Accept owns and releases the original handle.
 internal static State Observe(IntPtr process){
   if(process==IntPtr.Zero)return State.Delegated;
   int code;
   uint wait=WaitExternalProcess(process,350);
   if(wait==258)return State.Running;
   if(wait!=0||!ExternalProcessCode(process,out code))throw new LaunchExitException();
   if(code!=0)throw new LaunchExitException(code);
   return State.Returned;
 }
 internal static bool Accept(bool dispatched,IntPtr process){
   try{
     if(!dispatched)return false;
     var state=Observe(process);
     if(trace!=null)trace("launcher-"+state);
     return true;
   }catch(LaunchExitException failure){
     if(trace!=null)trace("launcher-exit-"+failure.code);
     throw;
   }finally{
     if(process!=IntPtr.Zero)CloseExternalHandle(process);
   }
 }
 }
 sealed class LaunchExitException:IOException {
   internal readonly int? code;
   internal LaunchExitException(int value):base("启动进程提前退出（代码 "+value+"），请核对窗口，未重复启动"){code=value;}
   internal LaunchExitException():base("无法核对启动进程状态，请核对窗口，未重复启动"){}
 }
}
