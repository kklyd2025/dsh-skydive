using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Linq;
partial class Dive {
 static bool checkingFollow;
 static Shared followSample;
 static async Task FocusSample(Shared w){
   if(!ValidWindow(w))throw new Exception("sample closed");
   Record("focus "+w.name);
   var before=LastInput();var started=Stopwatch.StartNew();
   var source=GetForegroundWindow();
   bool requested=source==w.handle||SetForegroundWindow(w.handle);
   while(GetForegroundWindow()!=w.handle&&started.ElapsedMilliseconds<4500){
     if(LastInput()!=before||MousePressed())throw new Exception("input while awaiting sample foreground");
     if(!ValidWindow(w))throw new Exception("sample disappeared during focus");
     await Task.Delay(75);
   }
   Record("sample foreground requested="+requested+" acquired="+(GetForegroundWindow()==w.handle)+" inputChanged="+(LastInput()!=before)+" ms="+started.ElapsedMilliseconds);
   if(GetForegroundWindow()!=w.handle)throw new Exception("foreground denied "+w.process);
 }
 static async Task VerifyFocusResume(){
   var exe=Process.GetCurrentProcess().MainModule.FileName;
   string id=Guid.NewGuid().ToString("N").Substring(0,8),one="源窗口"+id,two="目标窗口"+id;
   Process a=null,b=null;
   try{
     b=Process.Start(new ProcessStartInfo(exe,"--chain-target "+two){UseShellExecute=false});
     var to=await WaitSample(b,two);
     a=Process.Start(new ProcessStartInfo(exe,"--chain-target "+one){UseShellExecute=false});
     var from=await WaitSample(a,one);
     Reset();Combo("vision").SelectedIndex=0;
     ((System.Windows.Controls.CheckBox)bar.FindName("auto")).IsChecked=true;
     Show();await Task.Delay(250);await FocusSample(from);
     checkingFollow=true;followSample=to;
     target=to.handle;pid=to.process;shared.Clear();shared.Add(to);
     var prefix="切换到"+two;
     spokenWindow=to;switchOrigin=from.handle;spoken.Add(prefix);
     FinishSpeech(prefix+"然后打开设置");
     var gate=new VoiceGate();
     SpeechEvent(gate,"继",false);Confirm();
     if(!paused||waitingFocus!=to||focusTail!="打开设置")throw new Exception("wrong app "+status.Text);
     Record("wrong foreground blocked");
     if(GetForegroundWindow()!=from.handle||!ValidWindow(from))throw new Exception("source changed");
     a.CloseMainWindow();await Task.Delay(450);
     await FocusSample(to);await Task.Delay(250);
     var rows=await Task.Run(()=>Scan(to.handle,to.process));
     if(!paused||rows.Any(x=>x.name.Contains("进入次数 1")))throw new Exception("auto resume");
     Record("manual switch held");
     SpeechEvent(gate,"继续",true);
     for(int i=0;i<100&&busy;i++)await Task.Delay(80);
     rows=await Task.Run(()=>Scan(to.handle,to.process));
     if(busy||!rows.Any(x=>x.name.Contains("进入次数 1")))throw new Exception("resume failed "+status.Text);
     Record("voice resume once");
     AwaitFocus(to,"打开设置");focusUntil=DateTime.UtcNow.AddSeconds(-1);Confirm();
     if(busy||waitingFocus!=null||!status.Text.Contains("超时"))throw new Exception("expiry");
     AwaitFocus(to,"打开设置");Stop(false);Confirm();
     if(busy||waitingFocus!=null||focusTail!=null)throw new Exception("cancel");
     Record("expiry and stop cleared");
   }finally{
     checkingFollow=false;followSample=null;
     foreach(var child in new[]{a,b})if(child!=null){if(!child.HasExited)child.CloseMainWindow();child.Dispose();}
   }
 }
 static async void FollowCheck(){
   var exe=Process.GetCurrentProcess().MainModule.FileName;
   var nonce=Guid.NewGuid().ToString("N").Substring(0,8);
   Process a=null,b=null;
   try{
     Record("BEGIN "+ownPid);
     var one="源窗口"+nonce;var two="目标窗口"+nonce;
     a=Process.Start(new ProcessStartInfo(exe,"--chain-target "+one){UseShellExecute=false});
     b=Process.Start(new ProcessStartInfo(exe,"--chain-target "+two){UseShellExecute=false});
     var from=await WaitSample(a,one);var to=await WaitSample(b,two);
     Reset();Combo("vision").SelectedIndex=0;
     ((System.Windows.Controls.CheckBox)bar.FindName("auto")).IsChecked=true;await FocusSample(from);Show();await Task.Delay(220);
     FollowApp();
     if(target!=from.handle||pid!=a.Id||pinned)throw new Exception("first app lost");
     Record("opened first=True bar="+(GetForegroundWindow()==hwnd));
     input.Text="打开设置";
     await FocusSample(to);await Task.Delay(180);
     FollowApp();
     if(target!=to.handle||pid!=b.Id||shared.Count!=1)throw new Exception("stale draft");
     Record("draft retarget=True");
     input.Clear();await FocusSample(from);await Task.Delay(210);
     if(FrontApp()!=from.handle)throw new Exception("return lost");
     await FocusSample(to);bar.Activate();await Task.Delay(160);FollowApp();
     if(target!=to.handle||pid!=b.Id||pinned)throw new Exception("fast focus lost");
     Record("fast return=True bar="+(GetForegroundWindow()==hwnd));
     await FocusSample(to);
     checkingFollow=true;followSample=to;
     var gate=new VoiceGate();
     SpeechEvent(gate,"打开设置",false);
     await Task.Delay(50);await FocusSample(from);
     SpeechEvent(gate,"打开设置",true);await Task.Delay(550);
     if(busy||!status.Text.Contains("应用已改变"))throw new Exception("voice target drift");
     Record("drift stopped=True");
     await FocusSample(to);
     SpeechEvent(gate,"打开设置",true);
     for(int i=0;i<100&&busy;i++)await Task.Delay(80);
     var rows=await Task.Run(()=>Scan(to.handle,to.process));
     if(target!=to.handle||!rows.Any(x=>x.name.Contains("进入次数 1")))throw new Exception("final only failed "+status.Text);
     Record("final only=True");
   }catch(Exception e){Record("follow error "+e.GetBaseException().Message);}
   finally{
     checkingFollow=false;
     foreach(var child in new[]{a,b})if(child!=null){if(!child.HasExited)child.CloseMainWindow();child.Dispose();}
     Reset();HideBar();Record("END");bar.Close();
   }
 }
}
