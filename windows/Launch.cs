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
 static async Task<bool> DispatchLaunch(int token,int edits,int limit,bool shell,Func<bool> send,Func<bool> approved=null){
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
     return send();
   };
   launchingToken=token;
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
 sealed class LaunchWait {
   readonly ReadSettings settings=new ReadSettings();
   public string path,tail;
   public AppEntry app;
   public int request=requestGeneration,mode;
   internal readonly ResumeInput edits=new ResumeInput();
   public DateTime until=DateTime.UtcNow.AddSeconds(60);
   readonly int started=Environment.TickCount;
   public bool checking,webQuestion;
   internal volatile bool changing;
   readonly bool revised;
   internal LaunchWait(){}
   internal LaunchWait(LaunchWait previous,string question){
     path=previous.path;app=previous.app;term=previous.term;provider=previous.provider;webQuestion=previous.webQuestion;
     delivery=previous.delivery;settings=previous.settings;
     mode=previous.mode;until=previous.until;started=previous.started;tail=question;revised=true;
     candidate=previous.candidate==null?null:CopyWindow(previous.candidate);
   }
   internal bool Expired(){
     return DateTime.UtcNow>=until||unchecked((uint)(Environment.TickCount-started))>=60000;
   }
   public DraftDelivery delivery;
   public bool NeedsReview{get{return revised||webQuestion||delivery!=null;}}
   public string webPrompt,term,provider;
   public Shared candidate;
   public bool ReviewVisible(){
     return Shown("controls")&&status.Text==webPrompt&&Object.Equals(Btn("approve").Content,"确认查看");
   }
   public void ShowQuestion(string hint=""){
     webPrompt=hint+(revised?"已修改问题，请在原期限内手动确认。":"")+"请核对"+
       (webQuestion?"前台默认浏览器中的搜索结果":"前台「"+Name+"」的内容")+
       (revised?"。\n":candidate!=null?"，请在原期限内手动确认。\n":"，60 秒内手动确认。\n")+
       (webQuestion?provider+"搜索词「"+term+"」\n":"")+Scope()+(delivery==null?" · 仅回答，不操作页面":" · 仅生成草稿，填写前另行确认")+"\n"+tail+
       (delivery==null?"":"\n"+delivery.Description)+
       (candidate==null?"":"\n请再次核对窗口标题「"+candidate.name+"」");
     status.Text=webPrompt;Btn("approve").Content="确认查看";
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
 static string launchQuestion;
 static Shared browserPage,launchPage;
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
 static void SearchSent(string path,WebSearch search,DraftDelivery delivery){
   ClearLaunchSource();
   if(search.question.Length==0){End("已请求"+search.providerName+"搜索，尚未确认结果页打开");return;}
   waitingLaunch=new LaunchWait{path=path,tail=search.question,term=search.query,provider=search.providerName,
     webQuestion=true,delivery=delivery,mode=Combo("vision").SelectedIndex};
   Pause();waitingLaunch.ShowQuestion();
 }
 static void ApplicationSent(AppEntry entry,string tail,DraftDelivery delivery){
   ClearLaunchSource();
   if(tail.Length==0){End("已请求 Windows 打开「"+entry.name+"」");return;}
   waitingLaunch=new LaunchWait{app=entry,tail=delivery==null?tail:delivery.Question,delivery=delivery,mode=Combo("vision").SelectedIndex};
   if(delivery!=null){Pause();waitingLaunch.ShowQuestion();return;}
   Pause("核对「"+entry.name+"」的窗口和内容，60 秒内点继续或说继续 · "+Scope()+"\n下一步 · "+tail);
 }
 static async Task<bool> CheckLaunch(LaunchWait wait,int process){
   if(wait.app!=null)return await appHost.matches(wait.app,process);
   return String.Equals(await browserHost.executable(process),wait.path,StringComparison.OrdinalIgnoreCase);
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
     if(!manual||!wait.ReviewVisible()){
       wait.ShowQuestion();return;
     }
     if(apps==null){End("当前无法读取来源窗口，请直接核对内容");return;}
   }
   wait.checking=true;
   try{
     var scope=new PageRead();
     var audio=new LaunchAudio();
     var stamp=host.inputStamp();
     var window=host.front();
     if(!current())return;
     if(!scope.PausedReview()||!wait.Valid()){End("应用或共享范围已改变，未继续操作");return;}
     if(window==null||window.handle==IntPtr.Zero||window.process<=0){
       if(wait.NeedsReview)wait.ShowQuestion("没有找到前台窗口。");
       else status.Text="已暂停 · 请切到"+wait.Name+"再继续";
       return;
     }
     window=CopyWindow(window);
     var lookup=identityLookups.Run(()=>CheckLaunch(wait,window.process));
     if(!await ProviderReady(lookup,2000)){
       if(current())End("核对应用超时，已停止后续操作");
       return;
     }
     bool matched=await lookup;
     if(!current())return;
     bool same=scope.PausedReview()&&SameWindow(window,host.front())&&stamp==host.inputStamp();
     if(!current())return;
     if(!same||!scope.PausedReview()||!wait.Valid()){
       End("窗口或指令已改变，请重新下达指令");return;
     }
     if(wait.NeedsReview&&!wait.ReviewVisible()){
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
          System.Text.RegularExpressions.Regex.IsMatch(window.name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")){
         End("来源窗口已变化或标题无法核对，未读取页面");return;
       }
       if(wait.webQuestion){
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
     waitingLaunch=null;requestGeneration++;seq++;CancelSpeech();
     recent=target=window.handle;recentProcess=pid=window.process;
     shared.Clear();shared.Add(CopyWindow(window));
     if(wait.app==null&&!wait.webQuestion){browserPage=CopyWindow(window);browserEdits=inputChanges;}
     else{launchPage=CopyWindow(window);launchMode=wait.mode;}
     if(wait.delivery==null&&(wait.webQuestion||wait.app!=null&&AppQuery.Question(wait.tail)))
       launchQuestion=wait.tail;
     input.ToolTip="当前应用 · "+window.name+"\n"+(browserPage!=null?"本次仅在本机查找浏览器控件":Scope());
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
