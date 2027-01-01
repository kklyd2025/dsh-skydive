using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;

// Test-only entry compiled in scratch. Never linked into the shipping app.
// Fixed public fixture; no DSH credentials, IPC, microphone, or input injection.
partial class Dive {
 static int PeerCount(AutomationPeer peer,int depth){
   if(depth>30)throw new Exception("recursive peers");
   if(peer==null)return 0;
   peer.GetName();peer.GetAutomationControlType();peer.GetBoundingRectangle();
   var children=peer.GetChildren();
   return 1+(children==null?0:children.Sum(p=>PeerCount(p,depth+1)));
 }
 static void CheckForegroundSearch(string[] args){
   if(args.Length==2&&args[0]=="--sample-tabs"){SampleWindow(args[1],false);return;}
   if(args.Length==2&&args[0]=="--sample-form"){SampleWindow(args[1],true);return;}
   if(args.Length!=1||(args[0]!="--chromium"&&args[0]!="--desktop"&&args[0]!="--probe"&&args[0]!="--layout"&&args[0]!="--public-search"))throw new ArgumentException();
   string dir=AppDomain.CurrentDomain.BaseDirectory;
   using(var log=new StreamWriter(Path.Combine(dir,"../../test-output/"+new DirectoryInfo(dir).Name+".log"),false)){
     log.AutoFlush=true;
     var sw=Stopwatch.StartNew();
     Action<string> record=s=>log.WriteLine(sw.ElapsedMilliseconds+" "+s);
     try{
       SetProcessDPIAware();
       if(args[0]=="--probe"){
         var path=DefaultBrowserPath();
         record("conflict="+BrowserWindowAccess(path)+" browser="+Path.GetFileName(path)+" self="+ElevatedProcess(ownPid));
         EnumWindows((h,d)=>{
           int id;GetWindowThreadProcessId(h,out id);
           if(IsWindowVisible(h)&&String.Equals(ProcessImage(id),path,StringComparison.OrdinalIgnoreCase)){
             var flag=ElevatedProcess(id);
             int error=System.Runtime.InteropServices.Marshal.GetLastWin32Error();
             record("window owner="+id+" elevated="+flag+" error="+(flag.HasValue?0:error));
           }
           return true;
         },IntPtr.Zero);
         try{
           var resolved=browserHost.resolve().GetAwaiter().GetResult();
           record("resolution="+(BrowserPath(resolved)?"available":"unsupported"));
         }catch(BrowserAccessException ex){
           record("blocked before launch: "+ex.Message);
         }
         foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path))){
           using(p){
             var elevated=ElevatedProcess(p.Id);
             if(p.MainWindowHandle!=IntPtr.Zero||elevated!=false)
               record("pid="+p.Id+" window="+p.MainWindowHandle+" elevated="+(elevated.HasValue?elevated.ToString():"unknown")+" samePath="+String.Equals(ProcessImage(p.Id),path,StringComparison.OrdinalIgnoreCase));
           }
         }
         return;
       }
       var output=new StringWriter();Console.SetOut(output);
       var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
       System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
       bar=(Window)XamlReader.Parse(File.ReadAllText(Path.Combine(dir,"Bar.xaml")));
       bar.Title="Skydive · 搜索验收";
       bar.Left=SystemParameters.WorkArea.Left+16;bar.Top=SystemParameters.WorkArea.Top+120;
       status=(TextBlock)bar.FindName("status");input=(TextBox)bar.FindName("input");send=Btn("send");choose=Btn("choose");
       hwnd=new WindowInteropHelper(bar).EnsureHandle();
       appHost=new AppHost{worker=true};opt.read=false;
       Motion();
       input.TextChanged+=delegate{RecordInputChange();};
       new ReviewGesture(Btn("approve"),()=>Confirm(true),confirmOnRelease:true).Bind();
       Btn("reject").Click+=delegate{Stop();};Btn("stop").Click+=delegate{Stop();};
       bar.PreviewKeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Escape)Stop();};
       BindLaunchTestHook();
       if(args[0]=="--desktop"){
         bar.Title="Skydive · 连续操作验收";
         ((CheckBox)bar.FindName("auto")).IsChecked=true;
         Combo("vision").SelectedIndex=0;
         var run=DesktopCheck();
         while(!run.IsCompleted&&sw.ElapsedMilliseconds<45000)LayoutPump(40);
         if(!run.IsCompleted)throw new Exception("desktop deadline");
         run.GetAwaiter().GetResult();
         record("PASS foreground desktop");return;
       }
       bar.Show();Appear();LayoutPump(420);
       record("shown="+bar.IsVisible+" active="+bar.IsActive+" transparent="+bar.AllowsTransparency);
       var peer=UIElementAutomationPeer.CreatePeerForElement(bar);
       record("idlePeers="+PeerCount(peer,0));
       bool isolated=args[0]=="--chromium";
       const string question="北京故宫的开放时间是什么", keyword="北京故宫开放时间";
       var browser=isolated?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"ms-playwright\chromium-1223\chrome-win64\chrome.exe"):DefaultBrowserPath();
       if(isolated){
         if(!File.Exists(browser)||BrowserWindowAccess(browser)!=BrowserAccess.Available)throw new Exception("test browser unavailable");
         browserHost.resolve=()=>System.Threading.Tasks.Task.FromResult(browser);
       }
       task=question;BeginRoute(question);busy=true;paused=false;seq++;
       if(isolated){
         input.Text="用必应搜索"+keyword+"然后总结搜索结果";busy=false;Submit();
         LayoutPump(600);
       }else if(!OfferLookup(question,keyword))throw new Exception("preview routing failed");
       SyncDisplay();LayoutPump(350);
       record("previewPeers="+PeerCount(peer,0)+" visible="+Btn("approve").IsVisible+" review="+reviewingSearch.Displayed());
       if(!bar.IsVisible||!Btn("approve").IsVisible||!reviewingSearch.Displayed()||pending.search.search.query!=keyword)throw new Exception("not ready");
       // Use only the selected test browser.
       record("selfElevated="+ElevatedProcess(ownPid)+" conflict="+BrowserWindowAccess(browser));
       foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(browser))){
         using(p)if(p.MainWindowHandle!=IntPtr.Zero)
           record("browserOwner="+p.Id+" elevated="+(ElevatedProcess(p.Id).HasValue?ElevatedProcess(p.Id).ToString():"unknown")+" samePath="+String.Equals(ProcessImage(p.Id),browser,StringComparison.OrdinalIgnoreCase)+" dialog="+(p.MainWindowTitle=="Microsoft Edge"));
       }
       if(args[0]=="--layout"){record("PASS layout");return;}
       var approved=isolated?"https://www.bing.com/search?q="+Uri.EscapeDataString(keyword):AddressSearch.Arguments(keyword);
       int starts=0;
       var start=browserHost.start;
       browserHost.start=info=>{
         if(info.Arguments!=approved||++starts!=1)throw new Exception("out of scope");
         if(isolated){
           if(info.FileName!=browser)throw new Exception("browser changed");
           info.Arguments="--user-data-dir=\""+Path.Combine(dir,"profile")+"\" --no-first-run --no-default-browser-check --disable-gpu --mute-audio --force-renderer-accessibility --disk-cache-size=1048576 "+approved;
           info.RedirectStandardError=true;
           using(var browserProcess=Process.Start(info)){
             if(browserProcess==null)return false;
             browserProcess.ErrorDataReceived+=(sender,e)=>{
               if(e.Data!=null&&e.Data.Contains("ERROR"))record("browser diagnostic "+e.Data.Split(']').First().Substring(0,Math.Min(110,e.Data.Split(']').First().Length)));
             };
             browserProcess.BeginErrorReadLine();
             if(browserProcess.WaitForExit(1800)){record("browser exit="+browserProcess.ExitCode);return false;}
             return true;
           }
         }
         return start(info);
       };
       var button=Btn("approve");
       record("first WPF click, fixture query="+keyword);
       button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
       for(int i=0;i<140&&busy&&waitingLaunch==null;i++)LayoutPump(60);
       record("dispatch="+starts+" waiting="+(waitingLaunch!=null)+" paused="+paused);
       if(starts!=1||!busy||!paused||waitingLaunch==null)throw new Exception("dispatch failed");
       Shared page=null;string priorState="";
       for(int i=0;i<155&&waitingLaunch!=null;i++){
         LayoutPump(100);
         var w=browserHost.front();
         var active=GetForegroundWindow();
         bool matched=w!=null&&String.Equals(ProcessImage(w.process),waitingLaunch.path,StringComparison.OrdinalIgnoreCase);
         bool topic=w!=null&&w.name.IndexOf(keyword,StringComparison.OrdinalIgnoreCase)>=0;
         string state="active="+(active==IntPtr.Zero?"none":active==hwnd?"bar":"other")+" eligible="+Eligible(active)+" front="+(w!=null)+" browser="+matched+" topic="+topic+
           " prefix="+(w!=null&&w.name.StartsWith(keyword))+" provider="+(w!=null&&System.Text.RegularExpressions.Regex.IsMatch(w.name,@"必应|Bing|搜索|Search"))+" titleSize="+(w==null?0:w.name.Length);
         if(state!=priorState){
           string category="other";
           if(w!=null)try{category=Path.GetFileName(ProcessImage(w.process));}catch{}
           record(state+" frontApp="+category);priorState=state;
         }
         if(!matched||!topic||!System.Text.RegularExpressions.Regex.IsMatch(w.name,@"必应|Bing|搜索|Search"))continue;
         if(!String.Equals(ProcessImage(w.process),waitingLaunch.path,StringComparison.OrdinalIgnoreCase))continue;
         page=w;break;
       }
       if(page==null)throw new Exception("no matching front result");
       record("matched front default browser and term, activeBar="+bar.IsActive);
       LayoutPump(1400);
       if(waitingLaunch==null||!SameWindow(page,browserHost.front())||!waitingLaunch.ReviewVisible())throw new Exception("review changed");
       record("reviewPeers="+PeerCount(peer,0));
       // Do not force the foreground away from the browser for this
       // in-process button check. Physical pointer activation is separate.
       LayoutPump(160);
       record("barActive="+bar.IsActive+" previousMatches="+SameWindow(page,browserHost.front()));
       if(waitingLaunch==null||!waitingLaunch.ReviewVisible()||!button.IsVisible)throw new Exception("review expired");
       if(!SameWindow(page,browserHost.front()))throw new Exception("unexpected window");
       record("second WPF click");
       button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
       for(int i=0;i<220&&busy&&modelRead==null;i++){
         LayoutPump(60);
         if(waitingLaunch!=null&&!waitingLaunch.checking)break;
       }
       var text=output.ToString();
       record("reviewStillVisible="+(waitingLaunch!=null)+" noFront="+status.Text.Contains("未找到前台结果页")+" readOnly="+answerOnly+" controls="+(view==null?0:view.controls.Count)+" handoff="+text.Contains("\"reviewedSource\":true"));
       if(waitingLaunch!=null||!answerOnly||!text.Contains("\"reviewedSource\":true")||!text.Contains(isolated?"总结搜索结果":question)||starts!=1)throw new Exception("handoff failed");
       record("PASS browser handoff; content withheld, no model");
     }catch(Exception ex){record("FAIL "+ex.GetType().Name+" "+(ex.GetType()==typeof(Exception)?ex.Message:"")+" "+ex.StackTrace);Environment.ExitCode=1;}
     finally{if(bar!=null)bar.Close();}
   }
 }
}
