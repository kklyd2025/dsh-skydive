using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

partial class Dive {
 // Optional local diagnostic for this dev launch only. No query, title,
 // command, exception message, pixels or page text. Never overwrite a file.
 static class HandoffTrace {
   static StreamWriter output;
   static int remaining=192;
   internal static void Start(Application app){
     const string variable="DSH_SKYDIVE_HANDOFF_REPORT";
     var file=Environment.GetEnvironmentVariable(variable);
     if(String.IsNullOrEmpty(file))return;
     Environment.SetEnvironmentVariable(variable,null);
     try{
       if(!Path.IsPathRooted(file)||Path.GetFileName(Path.GetDirectoryName(file))!="test-output"||
          !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(file),@"\Askydive-handoff-[a-z0-9-]{1,40}\.log\z"))return;
       output=new StreamWriter(new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.Read));
       output.AutoFlush=true;
       app.DispatcherUnhandledException+=(s,e)=>Failure(e.Exception);
       AppDomain.CurrentDomain.UnhandledException+=(s,e)=>Failure(e.ExceptionObject as Exception);
       AppDomain.CurrentDomain.ProcessExit+=(s,e)=>Mark("process-exit");
       Mark("started");
     }catch(Exception){}
   }
   internal static void Failure(Exception error){
     try{
       if(error==null)return;
       Mark("fault "+error.GetType().Name+" "+error.HResult);
       var frames=new System.Diagnostics.StackTrace(error,false).GetFrames();
       if(frames==null)return;
       foreach(var frame in frames.Take(24)){
         var method=frame.GetMethod();
         if(method!=null&&method.Module.Assembly==typeof(Dive).Assembly)
           Mark("frame "+method.DeclaringType.Name+"."+method.Name);
       }
     }catch(Exception){}
   }
   internal static void Mark(string stage){
     if(output==null)return;
     try{lock(output){if(remaining-->0)output.WriteLine(DateTime.UtcNow.ToString("O")+" "+stage);}}catch(Exception){}
   }
 }
 static IntPtr hwnd;
 static Forms.NotifyIcon tray;
 static System.Drawing.Icon trayIcon;
 [DllImport("user32")]static extern bool DestroyIcon(IntPtr icon);
 static System.Drawing.Icon CreateIcon(){
   using(var bitmap=new System.Drawing.Bitmap(48,48))
   using(var graphics=System.Drawing.Graphics.FromImage(bitmap)){
     graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
     graphics.FillEllipse(System.Drawing.Brushes.Black,0,0,47,47);
     for(int i=0;i<8;i++){
       var angle=2*Math.PI*i/8;
       graphics.FillEllipse(System.Drawing.Brushes.White,13+(int)(Math.Cos(angle)*10),13+(int)(Math.Sin(angle)*10),22,22);
     }
     graphics.FillPolygon(System.Drawing.Brushes.Black,new[]{new System.Drawing.Point(15,15),new System.Drawing.Point(35,22),new System.Drawing.Point(27,26),new System.Drawing.Point(23,35)});
     var icon=bitmap.GetHicon();
     try{return (System.Drawing.Icon)System.Drawing.Icon.FromHandle(icon).Clone();}finally{DestroyIcon(icon);}
   }
 }
 static string pref=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DSH-Skydive","settings.json");
 class Options {
   public int settingsVersion{get{return 1;}}
   public int dock{get;set;}
   public int animations{get;set;}
   public string custom{get;set;} public int speed{get;set;} public int hot{get;set;}
   public bool? autoNavigate{get;set;} public bool read{get;set;} public string model{get;set;}
   public bool voiceDraft{get;set;}
 }
 static Options opt=new Options{speed=1};
 static ComboBox Combo(string n){return (ComboBox)bar.FindName(n);}
 static bool Check(string n){return ((CheckBox)bar.FindName(n)).IsChecked==true;}
 static void Panel(string n,bool yes){((FrameworkElement)bar.FindName(n)).Visibility=yes?Visibility.Visible:Visibility.Collapsed;}
 static bool WatchPixels(){
   return bar!=null&&bar.Dispatcher.CheckAccess()&&Combo("vision").SelectedIndex>0&&Check("watchPixels");
 }
 static string Scope(){return new[]{"发送控件名称","发送控件名称和本机识别的文字","截图将存入 DSH 并发送给模型"}[Combo("vision").SelectedIndex]+(WatchPixels()?" · 本机核对画面变化":"");}
 [DllImport("user32")]static extern bool UnregisterHotKey(IntPtr h,int id);
 static int activeHot=-1;
 static bool stopHot;
 static uint HotMods(int index){return (uint)new[]{3,6,5}[index];}
 static uint HotKey(int index){return index==2?83u:32u;}
 static string HotName(int index){return (string)((ComboBoxItem)Combo("hot").Items[index]).Content;}
 static string HotWarning(){
   return (activeHot<0?"呼出键不可用，请右键浮窗换键。":"")+
     (stopHot?"":"Ctrl + Alt + Esc 不可用，请用停止按钮。");
 }
 static void HotNotice(string failure){
   var notice=(TextBlock)bar.FindName("hotNotice");
   notice.Text=failure??((preferences==null?"":preferences.warning)+HotWarning());
   notice.Foreground=System.Windows.Media.Brushes.DarkRed;
   if(notice.Text==""){
     notice.Text="停止任务   Ctrl + Alt + Esc";
     notice.Foreground=System.Windows.Media.Brushes.DimGray;
   }
   if(tray!=null)tray.Text="DSH · Skydive   "+(activeHot<0?"呼出快捷键不可用":HotName(activeHot))+(stopHot?"":" · 停止键不可用");
 }
 static bool Hot(int index){
   if(!stopHot)stopHot=RegisterHotKey(hwnd,2,0x4003,27);
   if(index!=activeHot){
     if(index<0||index>3||index<3&&!RegisterHotKey(hwnd,10+index,0x4000u|HotMods(index),HotKey(index))){
       HotNotice(activeHot<0?null:"所选组合不可用，仍使用「"+HotName(activeHot)+"」。"+HotWarning());
       return false;
     }
     if(activeHot>=0&&activeHot<3)UnregisterHotKey(hwnd,10+activeHot);
     activeHot=index;
   }
   HotNotice(null);
   return true;
 }
 static void HotMessage(int id,long value){
   if(id==2&&stopHot){Stop();return;}
   if(activeHot<0||activeHot>=3||id!=10+activeHot)return;
   if((value&15)==HotMods(activeHot)&&((value>>16)&65535)==HotKey(activeHot))Toggle();
 }
 static void ReadModelChoice(){
   var id=Combo("models").SelectedItem as string;
   if(!String.IsNullOrEmpty(id))opt.model=id;
 }
 static void ReadOptions(){
   opt.dock=Combo("dock").SelectedIndex-1;
   opt.animations=Combo("animations").SelectedIndex;
   opt.custom=((TextBox)bar.FindName("custom")).Text;
   opt.autoNavigate=Check("auto");opt.read=Check("read");opt.hot=Combo("hot").SelectedIndex;opt.speed=Combo("speed").SelectedIndex;
   opt.voiceDraft=Check("voiceDraft");
   ReadModelChoice();
 }
 static bool Save(bool explicitSave=false){
   if(!explicitSave&&preferences.warning!=""){
     HotNotice(preferences.warning);return false;
   }
   if(!Hot(Combo("hot").SelectedIndex)){Combo("hot").Focus();return false;}
   int prior=opt.dock;
   ReadOptions();
   if(prior!=opt.dock)ApplyDock(DockWork(hwnd),opt.dock);
   try{preferences.Store(opt,true);}
   catch(Exception e){
     HotNotice("当前设置仅本次有效，保存失败。"+e.Message);return false;
   }
   HotNotice(null);Panel("options",false);
   status.Text=preferences.recovery==null?Scope():"设置已保存，原文件副本位于 "+preferences.recovery;
   return true;
 }
 static void Reset(){
   recentArea=null;Stop();Mute();undoLayout=null;shared.Clear();target=IntPtr.Zero;last="";task="";steps.Clear();view=null;input.Clear();
   pinned=false;recent=IntPtr.Zero;choose.Content="跟随当前应用 ▾";choose.ToolTip=null;status.Text="对话和共享已清空";
 }
 static void LoadOptions(){
   opt=preferences.Load();
   Combo("hot").SelectedIndex=opt.hot;Combo("speed").SelectedIndex=opt.speed;
   opt.dock=Math.Sign(opt.dock);
   Combo("dock").SelectedIndex=opt.dock+1;
   Combo("animations").SelectedIndex=opt.animations>=0&&opt.animations<=2?opt.animations:0;
   ((CheckBox)bar.FindName("auto")).IsChecked=opt.autoNavigate??true;
   ((CheckBox)bar.FindName("read")).IsChecked=opt.read;
   ((CheckBox)bar.FindName("voiceDraft")).IsChecked=opt.voiceDraft;
   ((TextBox)bar.FindName("custom")).Text=opt.custom??"";
 }
 // A prepared submission is explicit, single-use, and bound to the
 // editor revision. TextChanged alone must never dispatch a command.
 static async System.Threading.Tasks.Task<bool> SubmitPrepared(string expected){
   if(String.IsNullOrWhiteSpace(expected)||input.Text!=expected||busy||dismissing||
      filming||Shown("options")||Shown("controls")||!bar.IsVisible)return false;
   int edit=inputChanges,turn=seq,generation=requestGeneration;
   var valid=ReviewGesture.CaptureFor(send);
   if(valid==null)return false;
   await bar.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);
   if(edit!=inputChanges||seq!=turn||generation!=requestGeneration||input.Text!=expected||
      !bar.IsVisible||!send.IsVisible||!valid()||busy||dismissing||filming)return false;
   SubmitInput();
   return input.Text.Length==0&&requestGeneration!=generation&&seq!=turn;
 }
 static async void SendDraft(){
   // Editing a paused task and saving settings have separate confirmation
   // semantics. They must remain synchronous with the original gesture.
   if(busy||Shown("options")||Shown("controls")){SubmitInput();return;}
   try{
     bool submitted=await SubmitPrepared(input.Text);
     HandoffTrace.Mark(submitted?"submit-accepted":"submit-superseded");
   }catch(Exception ex){HandoffTrace.Failure(ex);}
 }
 static void SubmitInput(){
   if(filming||dismissing||String.IsNullOrWhiteSpace(input.Text)){HandoffTrace.Mark("submit-ignored");return;}
   HandoffTrace.Mark("submit-input");
   Submit();
 }
 static void Init(){
   Motion();
   EnableFileInput();
   preferences=new Preferences(pref);
   LoadOptions();
   ((DockPanel)bar.FindName("header")).MouseLeftButtonDown+=DragBar;
   BindGuide();
   input.TextChanged+=delegate{
     RecordInputChange();
     ForgetHeard();if(input.Text.Length>0)CloseGuide(false);
   };
   var editHeard=bar.FindName("editHeard") as Button;
   if(editHeard!=null)new ReviewGesture(editHeard,EditHeard).Bind();
   send.PreviewMouseLeftButtonDown+=delegate{HandoffTrace.Mark("send-down");};
   send.Click+=delegate{HandoffTrace.Mark("send-click");};
   new ReviewGesture(send,SendDraft).Bind();choose.Click+=delegate{Pick();};
   Btn("stop").Click+=delegate{Stop();};Btn("close").Click+=delegate{Toggle();};
   Btn("mic").Click+=delegate{MicClick();};Btn("reset").Click+=delegate{Reset();};
   new ReviewGesture(Btn("approve"),()=>Confirm(true),confirmOnRelease:true).Bind();Btn("reject").Click+=delegate{Stop();};
   Btn("clear").Click+=delegate{Stop();Panel("options",false);};
   Btn("quit").Click+=delegate{bar.Close();};
   Btn("settings").Click+=delegate{
     if(busy)Stop();Mute();
     if(((FrameworkElement)bar.FindName("options")).IsVisible)Save();else Panel("options",true);
   };
   Btn("save").Click+=delegate{Save(true);};
   bar.PreviewKeyDown+=(s,e)=>{
     if(filming){e.Handled=true;if(e.Key==Key.Escape)HideBar();return;}
     if(dismissing){e.Handled=true;return;}
     if(guideWindow!=null&&e.Key==Key.Escape){e.Handled=true;CloseGuide(true);return;}
     if(busy&&!paused&&input.IsFocused&&e.Key!=Key.Enter&&e.Key!=Key.Escape&&!(e.Key==Key.D&&Keyboard.Modifiers==ModifierKeys.Control)&&e.Key!=Key.LeftCtrl&&e.Key!=Key.RightCtrl)Pause("正在输入新指令");
     if(e.Key==Key.Escape){e.Handled=true;if(busy||CanStopSpeech())Stop();else if(Shown("options"))Panel("options",false);else DismissBar();}
     if(e.Key==Key.Enter){
       HandoffTrace.Mark("enter-received");
       // Keyboard focus can sit on the editor host after UI Automation
       // sets a value. Never redirect Enter from a confirmation or settings.
       bool editor=input.IsKeyboardFocusWithin||input.IsFocused;
       bool explicitSend=Keyboard.Modifiers==ModifierKeys.Control&&
         (Keyboard.FocusedElement==bar||Keyboard.FocusedElement==send)&&
         !busy&&!Shown("options")&&send.IsVisible;
       if(editor||explicitSend){
         e.Handled=true;
         if(!e.IsRepeat){
           if(Keyboard.Modifiers==ModifierKeys.Control)SendDraft();else SubmitInput();
         }
       }
     }
     if(e.Key==Key.D&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;Voice();}
   };
   hwnd=new WindowInteropHelper(bar).Handle;
   Btn("approve").PreviewGotKeyboardFocus+=(s,e)=>{
     if(Mouse.LeftButton==MouseButtonState.Pressed&&ReviewPointerActive()&&GetForegroundWindow()!=hwnd)
       e.Handled=true;
   };
   HwndSource.FromHwnd(hwnd).AddHook((IntPtr h,int msg,IntPtr wp,IntPtr lp,ref bool handled)=>{
     // WM_MOUSEACTIVATE arrives before the bar becomes foreground.
     // WM_ACTIVATE can omit the previous HWND across input queues.
     if(msg==0x100&&wp.ToInt32()==13)HandoffTrace.Mark("enter-native");
     if(msg==0x201)HandoffTrace.Mark("pointer-native");
     if(msg==0x21&&busy&&paused&&!pinned&&waitingLaunch!=null){
       var previous=GetForegroundWindow();
       var source=Eligible(previous)?WindowIdentity(previous):null;
       bool review=source!=null&&KeepReviewForeground(lp);
       waitingLaunch.click.BeforeClick(source,Environment.TickCount,review);
       // MA_NOACTIVATE delivers the click without moving the foreground
       // away from the window the user is about to approve.
       if(review){
         handled=true;return new IntPtr(3);
       }
     }
     if(msg==6&&(wp.ToInt64()&65535)!=0&&!pinned){
       if(draft!=null)draft.BarActivated(lp);
       // Clicking the bar makes it foreground before the approval event.
       // Capture only its immediate predecessor. ResumeLaunch still checks
       // executable identity, title and user takeover before a single read.
       if(busy&&paused&&waitingLaunch!=null){
         var previous=waitingLaunch.click.OnActivation(lp,Environment.TickCount,WindowIdentity,(wp.ToInt64()&65535)==2,Mouse.LeftButton==MouseButtonState.Pressed);
         RememberHandle(Eligible(previous)?previous:IntPtr.Zero);
       }
       else if(!busy&&Eligible(lp))RememberHandle(lp);
       if(WatchingAnswer)WatchAnswer(lp);
     }
     if(msg==786){HotMessage(wp.ToInt32(),lp.ToInt64());handled=true;}return IntPtr.Zero;
   });
   var menu=new Forms.ContextMenu();
   menu.MenuItems.Add("打开 Skydive",(s,e)=>Show());
   menu.MenuItems.Add("隐藏 Skydive",(s,e)=>DismissBar());
   var positions=menu.MenuItems.Add("浮窗位置");
   positions.MenuItems.Add("左上角",(s,e)=>ChooseDock(-1));
   positions.MenuItems.Add("顶部中央",(s,e)=>ChooseDock(0));
   positions.MenuItems.Add("右上角",(s,e)=>ChooseDock(1));
   menu.MenuItems.Add("设置",(s,e)=>{Show();OptionsPanel();});
   menu.MenuItems.Add("停止任务",(s,e)=>Stop());
   menu.MenuItems.Add("退出",(s,e)=>bar.Close());
   trayIcon=CreateIcon();
   bar.Icon=Imaging.CreateBitmapSourceFromHIcon(trayIcon.Handle,Int32Rect.Empty,System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
   tray=new Forms.NotifyIcon{Icon=trayIcon,Text="DSH · Skydive",ContextMenu=menu,Visible=true};
   Hot(opt.hot);
   tray.Click+=delegate(object s,EventArgs e){var m=e as Forms.MouseEventArgs;if(m!=null&&m.Button==Forms.MouseButtons.Left)Toggle();};
   bar.StateChanged+=delegate{if(bar.WindowState==WindowState.Minimized)HideBar();};
   bar.Closed+=delegate{if(activeHot>=0&&activeHot<3)UnregisterHotKey(hwnd,10+activeHot);if(stopHot)UnregisterHotKey(hwnd,2);Mute();Silence();tray.Dispose();trayIcon.Dispose();};
   var tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
   tick.Tick+=delegate{MonitorInput();ReportNativeBusy(busy||CanStopSpeech());};
   WhileVisible(tick);
 }
 static bool reportedBusy;
 static void ReportNativeBusy(bool value){
   if(reportedBusy==value)return;
   reportedBusy=value;
   Say(new{nativeBusy=value});
 }
 static int hostStops;
 static bool HostStopPending{get{
   var channel=hostChannel;
   return System.Threading.Volatile.Read(ref hostStops)!=0||channel!=null&&channel.Closed;
 }}
 static bool HostStopLine(string line,out long number){
   number=0;
   if(line=="{\"stop\":true}")return true;
   const string prefix="{\"stop\":true,\"stopRequest\":";
   if(line==null||line.Length<=prefix.Length+1||line.Length>prefix.Length+17||
      !line.StartsWith(prefix,StringComparison.Ordinal)||line[line.Length-1]!='}'||line[prefix.Length]=='0')return false;
   return long.TryParse(line.Substring(prefix.Length,line.Length-prefix.Length-1),System.Globalization.NumberStyles.None,
     System.Globalization.CultureInfo.InvariantCulture,out number)&&number>0&&number<=9007199254740991L;
 }
 [STAThread] static void Main(string[] args){
   if(args.Length==1&&args[0]=="--voice-decoder"){
     Environment.ExitCode=Offline.DecoderMain();
     return;
   }
   SpeechAssets.ConfigureTemp();
   SetProcessDPIAware();
   if(args.Length==2&&args[0]=="--selection-sample"){SelectionSample(args[1]);return;}
   if(args.Length==2&&args[0]=="--scroll-sample"){ScrollSample(args[1]);return;}
   if(args.Length==2&&args[0]=="--mark-sample"){MarkSample(args[1]);return;}
   if(args.Length==2&&args[0]=="--drag-sample"){DragSample(args[1]);return;}
   if(args.Length==2&&args[0]=="--chain-target"){ChainSample(args[1]);return;}
   if(args.Length==2&&args[0]=="--sample-drop"){DropReceiver.Run(args[1]);return;}
   if(args.Length==2&&(args[0]=="--sample-tabs"||args[0]=="--sample-form")){SampleWindow(args[1],args[0]=="--sample-form");return;}
   Console.SetIn(new StreamReader(Console.OpenStandardInput(),Encoding.UTF8));
   Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true});
   Console.SetError(new StreamWriter(Console.OpenStandardError(),new UTF8Encoding(false)){AutoFlush=true});
   if(args.Length==1&&args[0]=="--hidden-switch"){HiddenTabs(switches:true);return;}
   if(args.Length==1&&(args[0]=="--hidden-pair"||args[0]=="--hidden-pair-audio"||args[0]=="--hidden-tabs"||args[0]=="--hidden-transfer"||args[0]=="--hidden-field")){
     try{
       if(args[0]=="--hidden-transfer")VerifyHiddenTransfer();
       else if(args[0]=="--hidden-field")HiddenTabs(true);
       else if(args[0]=="--hidden-tabs")HiddenTabs();
       else VerifyHiddenPair(args[0]=="--hidden-pair-audio").GetAwaiter().GetResult();
     }catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=1;}
     return;
   }
   if(args.Contains("--tail-check")||args.Contains("--speech-idle-check")){
     try{(args.Contains("--tail-check")?VerifyDiscardTail():VerifySpeechIdle()).GetAwaiter().GetResult();}
     catch(Exception ex){Console.Error.WriteLine(ex);Environment.ExitCode=1;}
     return;
   }
   if(args.Contains("--reference-audio")){ReferenceAudio().GetAwaiter().GetResult();return;}
   var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
   bar=(Window)XamlReader.Parse(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Bar.xaml")));
   bar.Left=SystemParameters.WorkArea.Left+(SystemParameters.WorkArea.Width-bar.Width)/2;bar.Top=SystemParameters.WorkArea.Top+6;
   status=(TextBlock)bar.FindName("status");input=(TextBox)bar.FindName("input");send=BindDraftButton(Btn("send"));ReplaceButton(Btn("approve"),new SearchButton(),"approve");choose=Btn("choose");
   if(args.Length==1&&(args[0]=="--hidden-intent"||args[0]=="--visible-intent")){
     bar.Dispatcher.BeginInvoke(new Action(()=>HiddenIntent(app,args[0]=="--visible-intent")));
     Environment.ExitCode=app.Run();return;
   }
   if(args.Length==1&&args[0]=="--hidden-guide"){
     try{VerifyGuide();}catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=1;}
     return;
   }
   if(args.Length==1&&args[0]=="--hidden-stop"){
     try{HiddenStop();}catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=1;}
     return;
   }
   if(args.Contains("--hidden-layout")){
     try{HiddenLayout();}catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=1;}
     return;
   }
   if(args.Contains("--fixture")){Fixture();return;}
   if(args.Contains("--test")){SelfTest();return;}
   appHost=new AppHost{worker=true,find=InstalledApplications.Find,activate=InstalledApplications.Activate};
   bar.SourceInitialized+=delegate{Init();};
   if(args.Contains("--sidebar-host"))sidebarUntil=DateTime.UtcNow.AddSeconds(50);
   if(DateTime.UtcNow<sidebarUntil)Record("SIDEBAR BEGIN "+System.Diagnostics.Process.GetCurrentProcess().Id);
   bar.IsVisibleChanged+=delegate{
     if(!bar.IsVisible){
       ReportNativeBusy(false);
       previousTip=null;
       LocalSpeech.ReleaseOnHide();
     }
     if(DateTime.UtcNow<sidebarUntil)bar.Dispatcher.BeginInvoke(new Action(delegate{
       var handle=new WindowInteropHelper(bar).Handle;
       Box rect;bool ok=GetWindowRect(handle,out rect);
       Record("SIDEBAR visible="+bar.IsVisible+" native="+IsWindowVisible(handle)+" size="+(ok?(rect.right-rect.left)+"x"+(rect.bottom-rect.top):"unknown"));
     }));
     if(bar.IsLoaded)ReportVisibility();
   };
   // Keep the hotkey registered without showing a temporary taskbar window.
   if(args.Contains("--tray"))HandoffTrace.Start(app);
   ApplicationProcess.trace=HandoffTrace.Mark;
   bar.Closed+=delegate{HandoffTrace.Mark("closed");};
   app.MainWindow=bar;
   new WindowInteropHelper(bar).EnsureHandle();
   if(!args.Contains("--tray"))Show();
   var channel=hostChannel=new HostChannel(bar.Dispatcher,Console.Out,CloseDisconnectedHost);
   Say(new{visible=bar.IsVisible,barProtocol=1,stopProtocol=1});
   Task.Run(()=>channel.Read(Console.OpenStandardInput()));
   if(args.Contains("--verify-scroll"))bar.Dispatcher.BeginInvoke(new Action(ScrollCheck));
   if(args.Contains("--verify-marks"))bar.Dispatcher.BeginInvoke(new Action(MarkCheck));
   if(args.Contains("--verify-drag"))bar.Dispatcher.BeginInvoke(new Action(DragCheck));
   if(args.Contains("--verify-layout"))bar.Dispatcher.BeginInvoke(new Action(LayoutCheck));
   if(args.Contains("--verify-note"))bar.Dispatcher.BeginInvoke(new Action(NoteCheck));
   if(args.Contains("--verify-selection"))bar.Dispatcher.BeginInvoke(new Action(SelectionCheck));
   if(args.Contains("--verify-interrupt"))bar.Dispatcher.BeginInvoke(new Action(InterruptCheck));
   if(args.Contains("--verify-follow"))bar.Dispatcher.BeginInvoke(new Action(FollowCheck));
   if(args.Contains("--motion-check"))bar.Dispatcher.BeginInvoke(new Action(MotionCheck));
   if(args.Contains("--film-check"))bar.Dispatcher.BeginInvoke(new Action(FilmCheck));
   if(args.Contains("--verify-chain"))bar.Dispatcher.BeginInvoke(new Action(ChainCheck));
   if(args.Contains("--verify-live"))bar.Dispatcher.BeginInvoke(new Action(LiveCheck));
   app.Run();
 }
}
