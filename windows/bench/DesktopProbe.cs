using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;

// Bench only. Never switch the input desktop or request global foreground.
partial class Dive {
 static partial class DesktopProbe {
   [DllImport("user32",CharSet=CharSet.Unicode,SetLastError=true)]
   static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,uint flags,uint access,IntPtr security);
   [DllImport("user32",SetLastError=true)] static extern bool SetThreadDesktop(IntPtr desktop);
   [DllImport("user32",SetLastError=true)] static extern bool CloseDesktop(IntPtr desktop);
   [DllImport("user32")] static extern IntPtr GetThreadDesktop(uint thread);
   [DllImport("kernel32")] static extern uint GetCurrentThreadId();
   [DllImport("user32",CharSet=CharSet.Unicode,SetLastError=true)]
   static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder value,uint size,out uint needed);
   [DllImport("user32",CharSet=CharSet.Unicode,SetLastError=true)]
   static extern IntPtr CreateWindowEx(uint ex,string cls,string name,uint style,int x,int y,int width,int height,
     IntPtr parent,IntPtr menu,IntPtr instance,IntPtr param);
   [DllImport("user32")] static extern bool ShowWindow(IntPtr window,int command);
   [DllImport("user32")] static extern IntPtr SetActiveWindow(IntPtr window);
   [DllImport("user32")] static extern IntPtr GetActiveWindow();
   [DllImport("user32")] static extern bool DestroyWindow(IntPtr window);
   [DllImport("user32",CharSet=CharSet.Unicode)] static extern bool SetWindowText(IntPtr window,string text);
   static Exception Failure(string stage){
     return new Exception(stage+" Win32="+Marshal.GetLastWin32Error());
   }
   static void Bind(IntPtr desk,string name){
     if(!SetThreadDesktop(desk))throw Failure("SetThreadDesktop");
     var bound=GetThreadDesktop(GetCurrentThreadId());
     var actual=new StringBuilder(128);uint needed;
     if(!GetUserObjectInformation(bound,2,actual,256,out needed)||actual.ToString()!=name)
       throw Failure("unverified desktop");
   }
   static IntPtr Make(string title,int x,IntPtr parent){
     bool top=parent==IntPtr.Zero;
     IntPtr h=CreateWindowEx(0,top?"STATIC":"EDIT",title,top?0x80c00000u:0x50000000u,
       x,40,top?340:210,top?180:26,parent,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
     if(h==IntPtr.Zero)throw Failure("CreateWindowEx");
     if(top)ShowWindow(h,4);
     return h;
   }
   static void Exercise(Action stop){
     IntPtr a=IntPtr.Zero,b=IntPtr.Zero;
     try{
       a=Make("记录甲",20,IntPtr.Zero);
       b=Make("记录乙",400,IntPtr.Zero);
       var field=Make("保留原文",10,b);
       var left=WindowIdentity(a);var right=WindowIdentity(b);
       Assert(left!=null&&right!=null&&left.process==ownPid&&right.process==ownPid,"native identities");
       diagnosticTarget=b;
       Assert(ValidWindow(right)&&SameClient(field,b,ownPid)&&!SameClient(field,a,ownPid),"child ownership");
       Func<bool> unique=UniqueSwitch(right,()=>new[]{WindowIdentity(a),WindowIdentity(b)}
         .Where(w=>w!=null&&MatchesWindow(w.name,"记录乙")).ToList());
       Assert(unique(),"unique target");
       Assert(SetWindowText(a,right.name)&&!unique(),"duplicate title blocks");
       Assert(SetWindowText(a,left.name)&&unique(),"unique again");
       Assert(SetWindowText(b,"替换文档")&&!ValidWindow(right)&&!unique(),"renamed document blocks");
       Assert(SetWindowText(b,right.name)&&ValidWindow(right),"restored title");
       Console.WriteLine("PASS desktop native identities, child ownership, duplicate and renamed titles");
       SetActiveWindow(a);
       Assert(GetActiveWindow()==a,"local activation A");
       var probe=new FocusProbe(a,b);
       SetActiveWindow(b);
       var watch=System.Diagnostics.Stopwatch.StartNew();
       Assert(GetActiveWindow()==b&&probe.Observe(GetActiveWindow(),0)==FocusResult.Waiting,"local activation B");
       Thread.Sleep(55);
       Assert(probe.Observe(GetActiveWindow(),watch.ElapsedMilliseconds)==FocusResult.Arrived,"stable B");
       var interrupted=new FocusProbe(b,a);
       SetActiveWindow(a);
       Assert(GetActiveWindow()==a&&interrupted.Observe(GetActiveWindow(),0)==FocusResult.Waiting,"return A");
       SetActiveWindow(b);
       Assert(GetActiveWindow()==b&&interrupted.Observe(GetActiveWindow(),1)==FocusResult.Interrupted,"return interrupted");
       Console.WriteLine("PASS desktop thread-local activation A-B-A-B, stable arrival and interrupted return");
       int token=seq;
       Func<bool> allowed=()=>CanCommit(token)&&ValidWindow(right)&&unique()&&SameClient(field,b,ownPid);
       Assert(allowed(),"guard available before stop");
       stop();
       Assert(!allowed()&&!CanCommit(token)&&WindowIdentity(field).name=="保留原文","stop revoked pending operation");
       var old=b;
       Assert(DestroyWindow(b),"close old window");
       b=IntPtr.Zero;
       Assert(WindowIdentity(old)==null&&!SameClient(field,old,ownPid),"retire destroyed handles");
       b=Make(right.name,400,IntPtr.Zero);
       Assert(WindowIdentity(b)!=null&&!unique()&&!SameWindow(right,WindowIdentity(b)),"same-title replacement blocked");
       Console.WriteLine("PASS desktop stop revoked approval, closed child rejected, same-title replacement rejected");
     }finally{
       diagnosticTarget=IntPtr.Zero;
       if(b!=IntPtr.Zero)DestroyWindow(b);
       if(a!=IntPtr.Zero)DestroyWindow(a);
     }
   }
   internal static void Run(){
     var name="SkydiveBench"+Guid.NewGuid().ToString("N");
     // CREATEWINDOW, READOBJECTS, WRITEOBJECTS, ENUMERATE. No SWITCHDESKTOP.
     IntPtr desk=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0xc3,IntPtr.Zero);
     if(desk==IntPtr.Zero)throw Failure("CreateDesktop");
     try{
       using(var request=new ManualResetEvent(false))
       using(var resume=new ManualResetEvent(false)){
         Exception failure=null;
         var worker=new Thread(()=>{
           try{
             Bind(desk,name);
             Console.WriteLine("privateDesktop=verified globalForeground=false userInput=false");
             Exercise(()=>{
               request.Set();
               if(!resume.WaitOne(5000))throw new TimeoutException("stop");
             });
           }catch(Exception e){failure=e;}
           finally{request.Set();}
         });
         worker.IsBackground=true;
         worker.Start();
         try{
           if(!request.WaitOne(10000))throw new TimeoutException("desktop test");
           if(failure==null){Stop();Assert(!busy&&pending==null&&status.Text=="已停止","stop completed");}
         }finally{
           resume.Set();
           if(!worker.Join(6000))throw new TimeoutException("desktop cleanup");
         }
         if(failure!=null)throw new Exception("private desktop failed",failure);
       }
     }finally{if(!CloseDesktop(desk))throw Failure("CloseDesktop");}
     Console.WriteLine("PASS private desktop released");
   }
 }
 public static void CheckPrivateDesktop(string xaml){
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(System.IO.File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");
   opt.read=false;busy=true;pending=new Reply{action="click"};
   DesktopProbe.Run();
 }
}
