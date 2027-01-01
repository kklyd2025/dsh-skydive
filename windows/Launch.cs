using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

partial class Dive {
 // A timeout only stops waiting. Keep the slot until Windows returns,
 // and leave one slot for recovery from a single stuck provider.
 sealed class LaunchReads {
   int active;
   internal async Task<T> Run<T>(Func<Task<T>> lookup){
     if(Interlocked.Increment(ref active)>2){
       Interlocked.Decrement(ref active);
       throw new LaunchBusyException();
     }
     try{return await lookup().ConfigureAwait(false);}
     finally{Interlocked.Decrement(ref active);}
   }
 }
 static readonly LaunchReads browserLookups=new LaunchReads(),identityLookups=new LaunchReads();
 sealed class LaunchAudio {
   readonly Offline source;
   readonly int epoch;
   internal LaunchAudio(){
     source=listener;
     epoch=source==null?0:source.InputEpoch;
   }
   internal bool Current(){
     return listener==source&&(source==null||!source.Stopped&&!source.CatchingUp&&source.InputEpoch==epoch);
   }
 }
 // A Shell activation may return after the UI has stopped waiting. Keep
 // one in-flight launch across both launch paths, with no deferred queue.
 static Task<bool> launching;
 static int launchingToken;
 static volatile int dispatchedToken;
 static bool launchTakeover;
 static bool RecordLaunchTakeover(string kind){
   if(!LaunchPending()||dispatchedToken!=seq)return false;
   if(!launchTakeover)HandoffTrace.Mark("launch-takeover-"+kind);
   launchTakeover=true;
   return true;
 }
 static bool LaunchPending(){return launching!=null&&launchingToken==seq;}
 static Task<bool> StartShellWorker(Func<bool> run){
   var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
   var thread=new Thread(()=>{
     try{result.TrySetResult(run());}
     catch(OperationCanceledException){result.TrySetCanceled();}
     catch(Exception e){result.TrySetException(e);}
   });
   thread.IsBackground=true;
   thread.SetApartmentState(ApartmentState.STA);
   thread.Start();
   return result.Task;
 }
 sealed class LaunchBusyException:InvalidOperationException {
   internal LaunchBusyException():base("上一次启动尚未完成，请先核对窗口"){}
 }
 static async Task<bool> DispatchLaunch(int token,int edits,int limit,bool shell,Func<bool> send,Func<bool> approved=null,Func<Func<bool>,bool> guarded=null){
   if(launching!=null&&!launching.IsCompleted)throw new LaunchBusyException();
   var clock=System.Diagnostics.Stopwatch.StartNew();
   int generation=requestGeneration,expired=0;
   bool scope=pinned;
   Func<bool> current=()=>generation==requestGeneration&&scope==pinned&&inputChanges==edits&&
     Volatile.Read(ref expired)==0&&clock.ElapsedMilliseconds<limit&&CanCommit(token);
   Func<bool> run=()=>{
     // The last approval can query a provider. Recheck the complete
     // request after it returns, even if the token did not change.
     if(!current()||approved!=null&&!approved()||!current())
       throw new OperationCanceledException();
     dispatchedToken=token;HandoffTrace.Mark("launch-enter");
     try{return guarded==null?send():guarded(()=>current()&&(approved==null||approved())&&current());}
     finally{HandoffTrace.Mark("launch-return");}
   };
   launchTakeover=false;dispatchedToken=unchecked(token-1);launchingToken=token;
   var work=launching=shell?StartShellWorker(run):Task.Run(run);
   try{
     if(!await ProviderReady(work,limit))throw new TimeoutException();
     bool sent=await work;
     if(clock.ElapsedMilliseconds>=limit)throw new TimeoutException();
     return sent;
   }finally{
     Volatile.Write(ref expired,1);
     if(launching==work&&work.IsCompleted)launching=null;
   }
 }
 // Only the remainder of a user request can cross an application boundary.
 // A successful launch alone says nothing about the new foreground window.
 static bool ReviewPointerActive(){
   var wait=waitingLaunch;
   return busy&&paused&&!pinned&&wait!=null&&wait.NeedsReview&&!wait.returning&&wait.ReviewVisible();
 }
 static bool ReviewMouseMessage(long message){
   // WM_MOUSEACTIVATE: HTCLIENT and WM_LBUTTONDOWN.
   return (message&65535)==1&&((message>>16)&65535)==0x201;
 }
 static bool KeepReviewForeground(IntPtr details){
   if(!ReviewMouseMessage(details.ToInt64())||!ReviewPointerActive())return false;
   var button=Btn("approve");
   POINT pt;
   if(!button.IsVisible||!button.IsEnabled||!GetCursorPos(out pt))return false;
   try{
     var local=button.PointFromScreen(new System.Windows.Point(pt.x,pt.y));
     return button.InputHitTest(local)!=null;
   }catch(InvalidOperationException){return false;}
 }
 sealed class LaunchClick {
   Shared beforeClick;
   int clickTime;
   bool reviewPress;
   internal void BeforeClick(Shared source,int now,bool onReview=false){
     reviewPress=onReview;
     beforeClick=source;clickTime=now;
   }
   internal IntPtr OnActivation(IntPtr prior,int now,Func<IntPtr,Shared> identity,bool mouse,bool leftDown=false){
     var saved=beforeClick;beforeClick=null;
     // WPF can activate programmatically (WA_ACTIVE) during a held
     // review click. Trust only the same physical press and source.
     bool pointer=mouse||reviewPress&&leftDown;
     reviewPress=false;
     if(!pointer||prior!=IntPtr.Zero||saved==null||unchecked((uint)(now-clickTime))>250)return prior;
     return SameWindow(saved,identity(saved.handle))?saved.handle:IntPtr.Zero;
   }
 }
 sealed class LaunchWait {
   readonly ReadSettings settings=new ReadSettings();
   public Shared browserSource;
   internal System.Collections.Generic.HashSet<IntPtr> priorWindows;
   public WebSearch searchPlan;
   public string path,tail;
   public AppEntry app;
   public int request=requestGeneration,mode;
   internal readonly ResumeInput edits=new ResumeInput();
   public DateTime until=DateTime.UtcNow.AddSeconds(60);
   readonly int started=Environment.TickCount;
   public bool checking,webQuestion,requireResultTitle,automatic,observing;
   internal volatile bool changing;
   readonly bool revised;
   internal readonly LaunchClick click=new LaunchClick();
   // Only a visible, matching result seen in the foreground before the
   // gesture may bridge a missing WM_ACTIVATE predecessor. No page reads.
   Shared foregroundResult;
   int seenAt;
   internal void ObserveFront(Shared item,int now){
     foregroundResult=null;
     if(!webQuestion||checking||changing||Expired()||item==null||
        browserSource!=null&&(item.handle!=browserSource.handle||item.process!=browserSource.process)||
        SearchPageTitle(null,item,term,provider)!=SearchPageState.Normal||
        !AddressSearch.Matches(item,term))return;
     foregroundResult=CopyWindow(item);seenAt=now;
   }
   internal Shared RecentResult(int now){
     return unchecked((uint)(now-seenAt))<=600&&!Expired()?foregroundResult:null;
   }
   internal LaunchWait(){}
   internal LaunchWait(LaunchWait previous,string question){
     priorWindows=previous.priorWindows;browserSource=previous.browserSource;searchPlan=previous.searchPlan;
     path=previous.path;app=previous.app;term=previous.term;provider=previous.provider;webQuestion=previous.webQuestion;requireResultTitle=previous.requireResultTitle;
     delivery=previous.delivery;settings=previous.settings;
     mode=previous.mode;until=previous.until;started=previous.started;tail=question;revised=true;
     candidate=previous.candidate==null?null:CopyWindow(previous.candidate);
   }
   internal bool Expired(){
     return DateTime.UtcNow>=until||unchecked((uint)(Environment.TickCount-started))>=60000;
   }
   public DraftDelivery delivery;
   internal bool agentLaunch;
   internal bool ContinueTask {get{return !revised&&delivery==null&&((agentLaunch&&app!=null)||webQuestion&&searchPlan!=null&&
     searchPlan.continueTask&&searchPlan.question==tail&&searchPlan.objective!=null);}}
   public bool NeedsReview{get{return agentLaunch||revised||webQuestion||delivery!=null;}}
   int missed;
   internal string frontFailure;
   internal bool returning;
   internal string ReviewLabel{get{return returning?"切回结果页":"确认查看";}}
   internal bool CanReturn(Shared seen){
     return webQuestion&&returning&&browserSource!=null&&seen!=null&&
       seen.handle==browserSource.handle&&seen.process==browserSource.process&&
       AddressSearch.Matches(seen,term)&&SearchPageTitle(null,seen,term,provider)==SearchPageState.Normal;
   }
   internal void MissingResult(){
     missed++;
     if(browserSource!=null&&missed==1){
       returning=true;
       ShowQuestion("浮窗未能核对前台。可切回本次结果窗口，切回不会读取内容。\n");
       return;
     }
     ShowQuestion("第 "+missed+" 次核对未找到前台结果页，未读取内容。请点搜索结果页空白处，再点「确认查看」。\n");
   }
   public string webPrompt,term,provider;
   public Shared candidate;
   public bool ReviewVisible(){
     return Shown("controls")&&status.Text==webPrompt&&Object.Equals(Btn("approve").Content,ReviewLabel);
   }
   public void ShowQuestion(string hint=""){
     webPrompt=hint+(revised?"已修改问题，请在原期限内手动确认。":"")+"请核对"+
       (webQuestion?"前台默认浏览器中的搜索结果":"前台「"+Name+"」的内容")+
       (revised?"。\n":candidate!=null||missed>0?"，请在原期限内手动确认。\n":"，60 秒内手动确认。\n")+
       (webQuestion?provider+"搜索词「"+term+"」\n":"")+Scope()+(ContinueTask?" · 继续原任务，操作逐次确认":delivery==null?" · 仅回答，不操作页面":" · 仅生成草稿，填写前另行确认")+"\n"+(ContinueTask&&webQuestion?searchPlan.objective:tail)+
       (delivery==null?"":"\n"+delivery.Description)+
       (candidate==null?"":"\n请再次核对窗口标题「"+candidate.name+"」");
     status.Text=webPrompt;Btn("approve").Content=ReviewLabel;
   }
   public string Name{get{return app==null?"默认浏览器":app.name;}}
   public bool Valid(bool typing=false){
     return !pinned&&request==requestGeneration&&(typing?edits.Editing:edits.Clean)&&!Expired()&&
       (app==null&&!webQuestion||settings.Current()&&mode==Combo("vision").SelectedIndex)&&
       (delivery==null||delivery.Question==tail&&delivery.Current());
   }
 }
 static volatile LaunchWait waitingLaunch;
 // Never re-run the launch or search to change a question. Retire the
 // old identity lookup and require a new manual review on the same source.
 static void ChangeLaunchQuestion(LaunchWait wait,string question,bool voice){
   if(wait==null||waitingLaunch!=wait)return;
   int token=seq,owner=requestGeneration,edits=inputChanges;
   bool eligible=busy&&paused&&(wait.webQuestion||wait.app!=null&&wait.delivery==null)&&
     AppQuery.Question(wait.tail)&&AppQuery.Question(question)&&wait.Valid(!voice);
   // Checking the bound draft recipient can pump the dispatcher. A late
   // edit must never dismiss or replace a newer request.
   if(waitingLaunch!=wait||seq!=token||requestGeneration!=owner)return;
   if(!eligible||!busy||!paused||wait.Expired()||edits!=inputChanges||
      !Shown("controls")||Shown("options")||wait.NeedsReview&&!wait.ReviewVisible()||
      voice&&input.Text.Length!=0){
     End("无法确认新问题，未查看页面，请重新指定");return;
   }
   if(!voice)input.Clear();
   if(waitingLaunch!=wait||seq!=token||requestGeneration!=owner)return;
   if(wait.delivery!=null&&!wait.delivery.ChangeSearchQuestion(wait.tail,question)){
     End("只能改为一个只读问题，未查看页面或填写草稿");return;
   }
   requestGeneration++;seq++;CancelSpeech();
   waitingLaunch=new LaunchWait(wait,question);
   waitingLaunch.ShowQuestion();
 }
 // When the bar has taken focus, only the directly underlying app
 // can recover a missing predecessor. Never enumerate for a matching title.
 [DllImport("user32.dll",EntryPoint="GetWindow")] static extern IntPtr NextTopWindow(IntPtr current,uint direction);
 // The bar can own activation above transparent overlays. Never walk
 // past another interactive window to find the requested destination.
 internal static bool DirectlyBehind(IntPtr barHandle,IntPtr expected,Func<IntPtr,IntPtr> next,Func<IntPtr,bool> pass){
   var h=barHandle;
   var visited=new System.Collections.Generic.HashSet<IntPtr>{barHandle};
   for(int i=0;i<512;i++){
     h=next(h);
     if(h==IntPtr.Zero||!visited.Add(h))return false;
     if(h==expected)return true;
     if(!pass(h))return false;
   }
   return false;
 }
 // A floating tool may take clicks in its own tiny rectangle without
 // being an application covering the target. Never skip an owned dialog,
 // a tool from the target process, or a normal application window.
 static bool PeripheralTool(int flags,int width,int height,int process,int source,bool owned){
   const int topmostTool=0x8|0x80;
   return (flags&topmostTool)==topmostTool&&(flags&0x40000)==0&&
     width>0&&height>0&&width<100&&height<65&&!owned&&
     process>0&&source>0&&process!=source;
 }
 static bool PassiveLayer(IntPtr h,int source,ref bool peripheral){
   if(!IsWindowVisible(h)||IsIconic(h))return true;
   int cloaked;
   if(DwmGetWindowAttribute(h,14,out cloaked,4)==0&&cloaked!=0)return true;
   int flags=GetWindowLong(h,-20);
   if((flags&0x08000020)==0x08000020)return true;
   Box box;int process;
   if((flags&0x88)==0x88&&GetWindowRect(h,out box)&&GetWindowThreadProcessId(h,out process)!=0&&
      PeripheralTool(flags,box.right-box.left,box.bottom-box.top,process,source,NextTopWindow(h,4)!=IntPtr.Zero)){
     peripheral=true;return true;
   }
   var cls=new StringBuilder(128);
   return GetClassName(h,cls,cls.Capacity)>0&&(cls.ToString()=="Shell_TrayWnd"||cls.ToString()=="Shell_SecondaryTrayWnd");
 }
 static Shared ReviewFrontFailure(string code){
   if(refreshReview!=null)refreshReview.NoteFailure(code);
   if(waitingLaunch!=null&&waitingLaunch.checking&&waitingLaunch.frontFailure!=code){
     waitingLaunch.frontFailure=code;HandoffTrace.Mark("front-"+code);
   }
   return null;
 }
 // When activation supplied no predecessor, only the first real surface
 // can be the target. Never scan past a dialog or another application.
 static IntPtr FirstSurface(IntPtr barHandle,Func<IntPtr,IntPtr> next,Func<IntPtr,bool> passive){
   var seen=new System.Collections.Generic.HashSet<IntPtr>{barHandle};
   var h=barHandle;
   for(int n=0;n<512;n++){
     h=next(h);
     if(h==IntPtr.Zero||!seen.Add(h))break;
     if(!passive(h))return h;
   }
   return IntPtr.Zero;
 }
 static Shared BrowserForeground(){
   var foreground=GetForegroundWindow();
   var wait=waitingLaunch;
   if(foreground!=hwnd){
     if(!Eligible(foreground))return ReviewFrontFailure(foreground==IntPtr.Zero?"none":"ineligible");
     return WindowIdentity(foreground)??ReviewFrontFailure("identity");
   }
   var recentResult=wait==null?null:wait.RecentResult(Environment.TickCount);
   var bound=wait!=null?(wait.browserSource??recentResult):
     activeLookup!=null||AgentRunning&&agentTask.Manual||launchQuestion!=null&&reviewedSearchWindow==launchPage?launchPage:null;
   if(bound==null&&wait!=null&&wait.priorWindows!=null&&!pinned&&wait.webQuestion){
     bool skipped=false;
     var first=FirstSurface(hwnd,h=>NextTopWindow(h,2),h=>PassiveLayer(h,0,ref skipped));
     if(first==IntPtr.Zero||AddressSearch.Excluded(wait.priorWindows,first)||!Eligible(first)||!IsWindowEnabled(first))
       return ReviewFrontFailure("blocked-surface");
     bound=WindowIdentity(first);
     if(!AddressSearch.Matches(bound,wait.term))return ReviewFrontFailure("pending-surface");
     // This is only a candidate. CheckLaunch still verifies the executable
     // and uniqueness across two observations before content is available.
     if(wait.checking&&wait.frontFailure!="surface"){wait.frontFailure="surface";HandoffTrace.Mark("front-surface");}
   }
   if(bound==null)return WindowIdentity(FrontApp())??ReviewFrontFailure("unbound");
   if(pinned||!Eligible(bound.handle)||!IsWindowEnabled(bound.handle))return ReviewFrontFailure("unavailable");
   bool peripheral=false;
   if(!DirectlyBehind(hwnd,bound.handle,h=>NextTopWindow(h,2),h=>PassiveLayer(h,bound.process,ref peripheral)))return ReviewFrontFailure("obstructed");
   if(peripheral&&wait!=null&&wait.checking)HandoffTrace.Mark("front-past-tool");
   var seen=WindowIdentity(bound.handle);
   if(seen==null||seen.process!=bound.process||GetForegroundWindow()!=hwnd)return ReviewFrontFailure("changed");
   if((wait==null||wait.browserSource==null)&&!SameWindow(bound,seen))return ReviewFrontFailure("title");
   return seen;
 }
 static bool ReturnToResult(Shared expected){
   if(!Eligible(expected.handle)||!IsWindowEnabled(expected.handle)||!SameWindow(expected,WindowIdentity(expected.handle)))return false;
   var active=GetForegroundWindow();
   if(active==expected.handle)return true;
   return active==hwnd&&SetForegroundWindow(expected.handle);
 }
 static string launchQuestion;
 static WebSearch activeLookup;
 static Shared browserPage,launchPage,reviewedSearchWindow;
 static int browserEdits;
 static int launchMode;
 static bool LaunchPageCurrent(){
   var page=browserPage??launchPage;
   if(page==null)return true;
   if(browserPage!=null&&(browserEdits!=inputChanges||input.Text.Length!=0)){
     End("浏览器指令已修改，已停止后续操作");return false;
   }
   if(!pinned&&target==page.handle&&pid==page.process&&(launchPage==null||launchMode==Combo("vision").SelectedIndex)&&
      SameWindow(page,browserHost.front()))return true;
   End((browserPage==null?"应用":"浏览器")+"窗口已改变，请重新下达指令");return false;
 }
 static void BrowserSent(string path,string tail){
   ClearLaunchSource();
   if(tail.Length==0){End("已请求默认浏览器打开空白页");return;}
   waitingLaunch=new LaunchWait{path=path,tail=tail};
   Pause("请切到默认浏览器并核对页面，60 秒内点继续或说继续 · "+tail);
 }
 static void SearchSent(string path,WebSearch search,DraftDelivery delivery,Shared browserSource=null,System.Collections.Generic.HashSet<IntPtr> priorWindows=null,bool automatic=false){
   ClearLaunchSource();
   ExecutionTrail.Record(browserSource==null?"已提交搜索":"已匹配结果页");
   if(browserSource!=null&&search.question.Length==0){End("已打开匹配的搜索结果页，未读取页面内容。");return;}
   if(search.question.Length==0){End("已请求"+search.providerName+"搜索，尚未确认结果页打开");return;}
   waitingLaunch=new LaunchWait{priorWindows=priorWindows,browserSource=browserSource,searchPlan=search,path=path,tail=search.question,term=search.query,provider=search.providerName,
     webQuestion=true,requireResultTitle=search.lookup||search.useAddress,delivery=delivery,mode=Combo("vision").SelectedIndex};
   HandoffTrace.Mark(priorWindows==null?"review":"late-review");
   var handoff=waitingLaunch;
   bool allowRead=automatic&&PublicLookup(search,true);
   bool watching=allowRead&&priorWindows!=null&&browserHost.worker;
   HandoffTrace.Mark(watching?"read-auto-watch":"read-review-start");
   ExecutionTrail.Record(watching?"等待目标窗口":"等待确认查看");Pause();
   if(waitingLaunch!=handoff||!busy||!paused)return;
   if(!watching)handoff.ShowQuestion(priorWindows==null?"":"已提交一次，正在等待搜索页。结果出现后再确认。\n");
   if(priorWindows!=null&&browserHost.worker){
     ObserveLaunch(handoff,w=>AddressSearch.Matches(w,handoff.term),matched=>{
       handoff.browserSource=matched;
       if(allowRead&&PublicLookup(search,true)){
         handoff.automatic=true;ResumePublicRead(handoff);
       }else{
         Panel("controls",true);handoff.ShowQuestion("已匹配结果窗口，未读取内容。");
       }
     },allowRead);return;
   }
   if(automatic&&browserSource!=null&&PublicLookup(search,true)&&SameWindow(browserSource,browserHost.front())){
     handoff.automatic=true;Panel("controls",false);
     ResumePublicRead(handoff);
   }
 }
 static void ApplicationSent(AppEntry entry,string tail,DraftDelivery delivery,bool agentLaunch=false){
   ClearLaunchSource();
   if(tail.Length==0){End("已请求 Windows 打开「"+entry.name+"」");return;}
   waitingLaunch=new LaunchWait{app=entry,agentLaunch=agentLaunch,tail=delivery==null?tail:delivery.Question,delivery=delivery,mode=Combo("vision").SelectedIndex};
   var arrival=waitingLaunch;
   if(agentLaunch||delivery!=null){Pause();if(waitingLaunch==arrival)arrival.ShowQuestion();}
   else
     Pause("核对「"+entry.name+"」的窗口和内容，60 秒内点继续或说继续 · "+Scope()+"\n下一步 · "+tail);
   if(appHost!=null&&appHost.worker&&waitingLaunch==arrival&&paused)
     ObserveLaunch(arrival,w=>true,matched=>{
       if(arrival.NeedsReview){arrival.candidate=matched;arrival.ShowQuestion("已匹配应用窗口，未读取内容。");}
       else status.Text="已匹配「"+entry.name+"」的窗口，请核对后继续 · "+tail;
     });
 }
 static async Task<bool> CheckLaunch(LaunchWait wait,int process,Shared expected=null){
   if(wait.app!=null)return await appHost.matches(wait.app,process);
   var host=browserHost;
   if(!String.Equals(await host.executable(process),wait.path,StringComparison.OrdinalIgnoreCase))return false;
   if(wait.priorWindows==null)return true;
   return host.lateMatch!=null&&await host.lateMatch(wait.priorWindows,wait.path,wait.term,expected);
 }
 static async void ResumePublicRead(LaunchWait wait){
   try{await ResumeLaunch(false);}
   finally{wait.automatic=false;if(waitingLaunch==wait&&busy&&paused)Panel("controls",true);}
 }
 static async Task ResumeLaunch(bool manual){
   var wait=waitingLaunch;
   if(wait==null||wait.checking||wait.changing||input.Text.Length!=0)return;
   var host=browserHost;var apps=appHost;
   int token=seq;
   Func<bool> current=()=>waitingLaunch==wait&&!wait.changing&&busy&&paused&&seq==token;
   if(!wait.Valid()){
     End("等待已超时、目标窗口或模型与共享设置已改变，请重新下达指令");return;
   }
   if(wait.NeedsReview){
     if(!wait.automatic&&(!manual||!wait.ReviewVisible())){
       wait.ShowQuestion();return;
     }
     if(apps==null){End("当前无法读取来源窗口，请直接核对内容");return;}
   }
   wait.observing=false;wait.checking=true;
   if(wait.NeedsReview){
     ExecutionTrail.Record("核对前台窗口");
     wait.frontFailure=null;
     HandoffTrace.Mark(wait.returning?"return-request":"confirm");
     if(wait.webQuestion){
       wait.webPrompt=wait.returning?"正在核对原窗口，不读取页面…":"已收到确认，正在核对「"+wait.term+"」的结果页…\n"+Scope();
       status.Text=wait.webPrompt;
     }
   }
   try{
     var scope=new PageRead();
     var audio=new LaunchAudio();
     var stamp=host.inputStamp();
     if(wait.returning){
       // Separate permission to raise the exact original window. This
       // gesture must never inspect content or consume the read approval.
       var bound=wait.browserSource;
       var seen=bound==null?null:apps.identity(bound.handle);
       if(!wait.CanReturn(seen)){
         if(current())End("原结果窗口或搜索内容已变化，未切换或读取");return;
       }
       var verify=identityLookups.Run(()=>CheckLaunch(wait,seen.process,seen));
       bool ready=await ProviderReady(verify,2000);
       bool ok=ready&&await verify;
       if(!current())return;
       if(!audio.Current()||!scope.PausedReview()||!wait.Valid()||!wait.ReviewVisible()||!CanCommit(token)){
         HandoffTrace.Mark("return-scope-changed");
         if(current())End("指令或共享范围已变化，未切换或读取");return;
       }
       var failure=!ok?(ready?"identity":"timeout"):stamp!=host.inputStamp()?"input":
         !SameWindow(seen,apps.identity(seen.handle))?"window":null;
       if(failure!=null){
         HandoffTrace.Mark("return-"+failure);
         if(current()){
           wait.returning=false;
           wait.ShowQuestion("暂未核实原窗口，未切换或读取。请切回原结果页后确认。\n");
         }
         return;
       }
       if(!current())return;
       bool raised=host.returnFocus(seen);
       if(!current())return;
       wait.returning=false;
       HandoffTrace.Mark(raised?"return-accepted":"return-denied");
       wait.ShowQuestion(raised?"已请求切回，未读取内容。请核对页面再确认。\n":"系统未切回。请手动切到原结果页再确认。\n");
       return;
     }
     var window=host.front();
     // Sample again during a transient activation gap. Never activate a
     // window or read a background tab to recover from missing focus.
     for(int sample=0;sample<4&&window==null&&wait.NeedsReview&&manual&&current();sample++){
       await host.delay(80+sample*40);
       if(!current())return;
       if(stamp!=host.inputStamp()||!audio.Current()||!scope.PausedReview()||!wait.Valid()){
         wait.ShowQuestion("检测到新输入，未读取页面。");return;
       }
       window=host.front();
     }
     if(!current())return;
     if(!scope.PausedReview()||!wait.Valid()){End("应用或共享范围已改变，未继续操作");return;}
     if(window==null||window.handle==IntPtr.Zero||window.process<=0){
       if(wait.webQuestion){HandoffTrace.Mark("no-result");ExecutionTrail.Record("未读取页面");wait.MissingResult();}
       else if(wait.NeedsReview)wait.ShowQuestion("没有找到前台窗口。");
       else status.Text="已暂停 · 请切到"+wait.Name+"再继续";
       return;
     }
     if(wait.priorWindows!=null&&(AddressSearch.Excluded(wait.priorWindows,window.handle)||!AddressSearch.Matches(window,wait.term))){
       wait.ShowQuestion("请等待本次搜索页显示匹配结果，未读取当前页面。\n");return;
     }
     if(wait.browserSource!=null&&(window.handle!=wait.browserSource.handle||window.process!=wait.browserSource.process)){
       wait.ShowQuestion("请切回本次搜索页，未读取其他窗口。\n");return;
     }
     window=CopyWindow(window);
     var lookup=identityLookups.Run(()=>CheckLaunch(wait,window.process,window));
     if(!await ProviderReady(lookup,2000)){
       if(current())End("核对应用超时，已停止后续操作");
       return;
     }
     bool matched=await lookup;
     if(!current())return;
     bool same=scope.PausedReview()&&SameWindow(window,host.front())&&(wait.automatic||stamp==host.inputStamp());
     if(!current())return;
     if(!same||!scope.PausedReview()||!wait.Valid()){
       if(wait.NeedsReview&&wait.browserSource!=null&&scope.PausedReview()&&wait.Valid()&&current()){
         HandoffTrace.Mark("window-changed-during-check");
         wait.ShowQuestion("核对时窗口或输入发生变化。请切回原窗口再确认。");return;
       }
       End("窗口或指令已改变，请重新下达指令");return;
     }
     if(wait.NeedsReview&&!wait.automatic&&!wait.ReviewVisible()){
       End("确认内容已变化，未读取页面");return;
     }
     if(!matched){
       if(wait.NeedsReview){wait.ShowQuestion("无法核对前台应用身份。");return;}
       status.Text=wait.app==null?"已暂停 · 当前窗口不是默认浏览器，请切换后再继续":
         "已暂停 · 无法核对「"+wait.Name+"」的身份。请切到目标窗口继续，或停止后重新下达后续指令。";
       return;
     }
     if(wait.NeedsReview){
       if(String.IsNullOrWhiteSpace(window.name)||
          System.Text.RegularExpressions.Regex.IsMatch(wait.webQuestion?SearchTitleForReview(window.name):window.name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")){
         End("来源窗口已变化或标题无法核对，未读取页面");return;
       }
       if(wait.webQuestion){
         // A second click can arrive while the browser still shows its
         // previous tab. Never bind unrelated content as lookup evidence.
         if(wait.requireResultTitle&&window.name.IndexOf(wait.term,StringComparison.OrdinalIgnoreCase)<0){
           wait.ShowQuestion("请等待匹配的搜索结果页，未读取当前标签。");return;
         }
         var state=SearchPageTitle(wait.candidate,window,wait.term,wait.provider);
         if(state==SearchPageState.Reject){End("搜索词或来源页面不匹配，未读取页面");return;}
         if(state==SearchPageState.Waiting||state==SearchPageState.ReviewAgain){
           wait.candidate=window;
           wait.ShowQuestion(state==SearchPageState.Waiting?"搜索结果尚未载入，请等待页面刷新。":"页面已刷新，请重新确认。");
           return;
         }
       }else if(wait.candidate!=null&&!SameWindow(wait.candidate,window)){
         End("来源窗口已变化或标题无法核对，未读取页面");return;
       }
       if(wait.candidate==null&&window.name.IndexOf(wait.webQuestion?wait.term:wait.Name,StringComparison.OrdinalIgnoreCase)<0){
         wait.candidate=window;wait.ShowQuestion();return;
       }
     }
     // The identity check can outlast the first audio packet. Do not retire
     // the old capture or authorize a read while a correction is queued.
     if(!current())return;
     if(!audio.Current()||!CanCommit(token)){
       if(wait.NeedsReview)wait.ShowQuestion("检测到新的语音，未读取页面。");
       else status.Text="已暂停 · 检测到新的语音，请核对后再继续";
       return;
     }
     if(wait.automatic&&(!PublicLookup(wait.searchPlan,true)||!SameWindow(wait.browserSource,window))){
       wait.ShowQuestion("请核对当前页面。");return;
     }
     publicRead=wait.automatic?wait.searchPlan:null;
     if(publicRead!=null)publicRead.verifiedBrowser=wait.path;
     waitingLaunch=null;requestGeneration++;seq++;CancelSpeech();
     recent=target=window.handle;recentProcess=pid=window.process;
     shared.Clear();shared.Add(CopyWindow(window));
     if(wait.app==null&&!wait.webQuestion){browserPage=CopyWindow(window);browserEdits=inputChanges;}
     else{launchPage=CopyWindow(window);launchMode=wait.mode;}
     if(wait.delivery==null&&(wait.webQuestion||wait.app!=null&&AppQuery.Question(wait.tail)))
       launchQuestion=wait.tail;
     input.ToolTip="当前应用 · "+window.name+"\n"+(browserPage!=null?"本次仅在本机查找浏览器控件":Scope());
     activeLookup=wait.searchPlan!=null&&wait.searchPlan.lookup&&wait.searchPlan.question==launchQuestion?wait.searchPlan:null;
     reviewedSearchWindow=wait.webQuestion?launchPage:null;
     HandoffTrace.Mark("approved-source");
     Receipt(wait.webQuestion?"search":"launch","bound");
     if(wait.ContinueTask){
       if(!manual||agentTask==null||!wait.agentLaunch&&activeLookup==null){End("请重新核对任务及窗口");return;}
       task=wait.agentLaunch?wait.tail:activeLookup.objective;launchQuestion=null;activeLookup=null;
       // Keep the goal user-authored. The app title belongs to the observation.
       if(agentTask.Managed){
         if(!wait.agentLaunch||!agentTask.Owns(task)){End("原任务已改变，未继续");return;}
         agentTask.RequireManual();
       }else agentTask.Begin(task,true);
       BeginRoute(task);route=new string[0];paused=false;
       Next();return;
     }
     task=wait.tail;BeginRoute(task);steps.Clear();paused=false;
     if(browserPage!=null)route=task.Split(new[]{"然后"},StringSplitOptions.None);
     if(wait.delivery!=null){
       int ticket=seq;
       bool attached=wait.delivery.Attach();
       if(ticket!=seq||!busy||paused)return;
       if(!attached){End("无法核对来源和草稿目标，未发送页面");return;}
     }
     Next();
   }catch(LaunchBusyException){if(current())End("此前的窗口身份查询仍未返回，已停止后续操作");}
   catch(Exception){if(current())End("无法核对应用，已停止后续操作");}
   finally{wait.checking=false;}
 }
 [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
 [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
 [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
 static extern int GetApplicationUserModelId(IntPtr process,ref uint length,StringBuilder id);
 [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
 static extern bool QueryFullProcessImageNameW(IntPtr process,uint flags,StringBuilder image,ref uint length);
 static string ProcessImage(IntPtr handle){
   var name=new StringBuilder(32768);
   uint size=(uint)name.Capacity;
   return QueryFullProcessImageNameW(handle,0,name,ref size)?name.ToString():null;
 }
 // Query the image with limited access, including a 64-bit browser from
 // a 32-bit helper. Do not enumerate modules or trust a matching basename.
 static string ProcessImage(int process){
   if(process<=0)return null;
   var handle=OpenProcess(0x1000,false,process);
   if(handle==IntPtr.Zero)return null;
   try{return ProcessImage(handle);}finally{CloseHandle(handle);}
 }
 static bool AppMatches(AppEntry entry,string identity,string executable){
   // Shared host executables and window titles cannot disambiguate apps.
   if(String.IsNullOrEmpty(entry.identity))return false;
   if(!String.IsNullOrEmpty(identity))return String.Equals(identity,entry.identity,StringComparison.OrdinalIgnoreCase);
   if(entry.identity.Contains("!")||String.IsNullOrEmpty(entry.executable)||String.IsNullOrEmpty(executable)||
      !String.Equals(entry.executable,executable,StringComparison.OrdinalIgnoreCase))return false;
   switch(Path.GetFileName(executable).ToLowerInvariant()){
     case "applicationframehost.exe":case "explorer.exe":case "rundll32.exe":case "dllhost.exe":case "svchost.exe":
     case "cmd.exe":case "powershell.exe":case "pwsh.exe":case "wscript.exe":case "cscript.exe":return false;
   }
   return true;
 }
 static Task<bool> VerifyLaunchedApp(AppEntry entry,int process){
   return Task.Run(()=>{
     var handle=OpenProcess(0x1000,false,process);
     if(handle==IntPtr.Zero)return false;
     try{
       var id=new StringBuilder(512);
       uint size=(uint)id.Capacity;
       int result=GetApplicationUserModelId(handle,ref size,id);
       if(result==0)return AppMatches(entry,id.ToString(),null);
       if(result!=15703)return false; // APPMODEL_ERROR_NO_APPLICATION
       return AppMatches(entry,null,ProcessImage(handle));
     }finally{CloseHandle(handle);}
   });
 }
}
