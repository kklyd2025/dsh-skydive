using System;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

partial class Dive {
 [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window,out int process);
 [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window,StringBuilder text,int length);
 [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window,StringBuilder text,int length);
 [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr window,int attr,out int value,int size);
 static readonly int ownPid=System.Diagnostics.Process.GetCurrentProcess().Id;
 static IntPtr recent,diagnosticTarget;
 static int recentProcess;
 static void RememberHandle(IntPtr h){
   recent=h;recentProcess=0;
   if(h!=IntPtr.Zero)GetWindowThreadProcessId(h,out recentProcess);
 }
 static bool pinned;
 // Only an explicitly named destination may request accessibility focus.
 // Provider queries can block, so repeat the input and task checks after them.
 static bool FocusNamedWindow(Shared destination,IntPtr origin,uint stamp,Func<bool> current){
   Func<bool> safe=()=>origin!=IntPtr.Zero&&GetForegroundWindow()==origin&&
     LastInput()==stamp&&!MousePressed()&&current();
   if(!safe())return false;
   try{
     var root=System.Windows.Automation.AutomationElement.FromHandle(destination.handle);
     if(root==null||root.Current.ProcessId!=destination.process||root.Current.IsOffscreen||
        !root.Current.IsEnabled||root.Current.NativeWindowHandle!=destination.handle.ToInt32()||
        !ValidWindow(destination)||!safe())return false;
     root.SetFocus();
     return GetForegroundWindow()==destination.handle;
   }catch(System.Windows.Automation.ElementNotAvailableException){return false;}
   catch(InvalidOperationException){return false;}
   catch(System.Runtime.InteropServices.COMException){return false;}
   catch(ArgumentException){return false;}
 }
 static Shared waitingFocus;
 static string focusTail;
 static DateTime focusUntil;
 static void AwaitFocus(Shared w,string tail){
   if(!ValidWindow(w)){End("目标窗口已改变，请重新下达指令");return;}
   CancelSpeech();background=null;indicated=null;
   waitingFocus=w;focusTail=tail;focusUntil=DateTime.UtcNow.AddSeconds(60);
   busy=true;paused=false;Panel("stop",true);
   Pause("请先切到「"+w.name+"」，60 秒内点继续或说继续");
 }
 static void ResumeFocus(){
   if(input.Text.Length!=0)return;
   var w=waitingFocus;
   if(pinned||DateTime.UtcNow>=focusUntil||!ValidWindow(w)){
     End("等待已超时或目标窗口已改变，请重新下达指令");return;
   }
   if(FrontApp()!=w.handle){status.Text="已暂停 · 请先切到「"+w.name+"」再继续";return;}
   var tail=focusTail;
   End("");CancelSpeech();RememberHandle(w.handle);
   shared.Clear();shared.Add(w);target=w.handle;pid=w.process;last="";view=null;
   if(tail.Length==0){End("已切换到 "+w.name);return;}
   input.Text=tail;Submit(null,true);
 }
 static bool Eligible(IntPtr h){
   if(h==IntPtr.Zero||h==hwnd||!IsWindowVisible(h)||IsIconic(h))return false;
   int p,cloaked;
   if(GetWindowThreadProcessId(h,out p)==0||(p==ownPid&&h!=diagnosticTarget))return false;
   if(DwmGetWindowAttribute(h,14,out cloaked,4)==0&&cloaked!=0)return false;
   var c=new StringBuilder(128);GetClassName(h,c,c.Capacity);
   switch(c.ToString()){
     case "Shell_TrayWnd":case "Shell_SecondaryTrayWnd":case "Progman":case "WorkerW":case "#32768":return false;
   }
   Box b;return GetWindowRect(h,out b)&&b.right-b.left>=100&&b.bottom-b.top>=65;
 }
 static IntPtr FrontApp(){
   var foreground=GetForegroundWindow();
   if(Eligible(foreground))return foreground;
   int process;
   if(foreground==hwnd&&Eligible(recent)&&GetWindowThreadProcessId(recent,out process)!=0&&process==recentProcess)return recent;
   return IntPtr.Zero;
 }
 static void RememberApp(){
   RememberHandle(FrontApp());
 }
 static void FollowApp(){
   if(pinned)return;
   RememberApp();
   var h=recent;
   if(!Eligible(h))h=IntPtr.Zero;
   int process=0;
   if(h!=IntPtr.Zero)GetWindowThreadProcessId(h,out process);
   if(h!=target||pid!=process){indicated=null;last="";view=null;ClearMarkers();}
   shared.Clear();target=h;pid=process;
   if(h!=IntPtr.Zero){
     var title=new StringBuilder(150);if(diagnosticTarget==IntPtr.Zero||diagnosticTarget==h)GetWindowText(h,title,title.Capacity);
     var name=title.Length==0?"当前应用":title.ToString();
     shared.Add(new Shared{handle=h,process=pid,name=name});
     input.ToolTip="当前应用 · "+name+"\n"+Scope();
   }else input.ToolTip="当前没有可用窗口，可直接提问";
   choose.Content="跟随当前应用 ▾";
 }
 static bool SpeechTargetMatches(){
   if(pinned)return true;
   if(spokenWindow!=null){
     var current=GetForegroundWindow();
     if(current==spokenWindow.handle)switchOrigin=current;
     return (current==spokenWindow.handle||current==switchOrigin)&&ValidWindow(spokenWindow);
   }
   if(!followingSpeech)return true;
   int process;
   return FrontApp()==target&&(target==IntPtr.Zero||
     (GetWindowThreadProcessId(target,out process)!=0&&process==pid));
 }
 static void Unpin(){
   pinned=false;recent=IntPtr.Zero;
   shared.Clear();target=IntPtr.Zero;last="";view=null;
   FollowApp();
 }
}
