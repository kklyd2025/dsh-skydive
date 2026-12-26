using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Threading.Tasks;

partial class Dive {
 // Use an independent, hidden registration owner. Never inject global keystrokes.
 static bool Claim(IntPtr probe,int index){
   return RegisterHotKey(probe,42,0x4000u|HotMods(index),HotKey(index));
 }
 static async Task DispatchShortcut(int index){
   int id=index==3?2:10+index;
   uint payload=index==3?(27u<<16)|3u:(HotKey(index)<<16)|HotMods(index);
   if(!PostMessage(hwnd,786,new IntPtr(id),new IntPtr((long)payload)))throw new Exception("shortcut post failed");
   await Task.Delay(380);
 }
 static async Task VerifyShortcuts(){
   int saved=opt.hot;
   Record("keys startup selected="+saved+" registered="+activeHot+" stop="+stopHot);
   if(bar.IsVisible||busy||listener!=null)throw new Exception("shortcut check requires idle tray");
   using(var probe=new HwndSource(new HwndSourceParameters("Skydive shortcut probe"){WindowStyle=0,Width=1,Height=1})){
     try{
       int first=activeHot;
       if(first<0||first==3){
         for(int i=0;i<3;i++)if(Hot(i)){first=i;break;}
       }
       if(first<0||first==3||Claim(probe.Handle,first))throw new Exception("no exclusive shortcut");
       Record("keys exclusive binding verified");
       int next=-1;
       for(int i=0;i<3;i++)if(i!=first&&Claim(probe.Handle,i)){next=i;break;}
       if(next<0)throw new Exception("no spare shortcut for conflict test");
       await DispatchShortcut(first);
       if(!bar.IsVisible||!IsWindowVisible(hwnd))throw new Exception("shortcut open");
       OptionsPanel();
       Combo("hot").SelectedIndex=next;
       if(Hot(next)||activeHot!=first||!Shown("options")||
           !((TextBlock)bar.FindName("hotNotice")).Text.Contains(HotName(first)))
         throw new Exception("failed replacement lost previous binding");
       if(!UnregisterHotKey(probe.Handle,42)||Claim(probe.Handle,first))throw new Exception("old shortcut lost");
       Record("keys collision retained original and showed warning");
       await DispatchShortcut(first);
       if(bar.IsVisible||IsWindowVisible(hwnd))throw new Exception("shortcut hide");
       if(!Hot(next)||!Claim(probe.Handle,first))throw new Exception("old shortcut not released");
       UnregisterHotKey(probe.Handle,42);
       await DispatchShortcut(first);
       if(bar.IsVisible)throw new Exception("stale shortcut reopened");
       await DispatchShortcut(next);
       if(!IsWindowVisible(hwnd))throw new Exception("new shortcut failed");
       Record("keys replacement reopened stale ignored");
       if(!Hot(3)||!Claim(probe.Handle,next))throw new Exception("disabled key not released");
       UnregisterHotKey(probe.Handle,42);
       await DispatchShortcut(next);
       if(!bar.IsVisible||!stopHot)throw new Exception("stop unavailable or disabled key still active");
       busy=true;
       int stamp=seq;
       await DispatchShortcut(3);
       if(busy||stamp==seq)throw new Exception("stop did not cancel");
       Record("keys disabled open retained stop");
     }finally{
       UnregisterHotKey(probe.Handle,42);
       Combo("hot").SelectedIndex=saved;
       HideBar();
       if(!Hot(saved))Record("keys original preference unavailable");
     }
   }
   if(activeHot!=saved||opt.hot!=saved)throw new Exception("shortcut restore failed");
   Record("keys restored saved preference");
 }
}
