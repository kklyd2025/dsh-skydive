using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

partial class Dive {
 // The request supplies a display name only. No user text, window content
 // or model output is ever evaluated as a path, argument or shell verb.
 sealed class AppQuery {
   public string label;
   public string tail="";
   public bool explicitApp;
   // A revised launch can carry one question, never an action or a
   // destination for a draft. Keep the original word breaks for display.
   internal static bool Question(string text){
     if(text==null||text.Length>220)return false;
     text=text.Trim().TrimEnd('。','！','!');
     return text.Length!=0&&text.IndexOfAny(windowQuotes)<0&&
       !Regex.IsMatch(text,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|://|再帮我|再改|再换|说错了|算了|换成|改为")&&
       !ClauseBreaks(text,true).Any()&&DraftQuery.ReadOnly(text)&&!DraftQuery.Intent(text)&&
       SpokenControl(text)==""&&!EndpointInterrupt(text);
   }
   const string correction=@"[ ，,。]*(?:不对|说错了|算了|再(?=改成|改为|换成))[ ，,。]*(?:(?:改成|改为|换成)[ ，,。]*)?";
   // Compare what was actually heard. The canonical command can include
   // an inherited question, which is not part of a growing spoken name.
   internal static string Progress(string text){
     if(text.Length>512)return "";
     var last=Regex.Split(text,correction).Last().Trim().TrimEnd('。','！','!');
     last=Regex.Replace(last,@"\A(?:既|嗯|啊)?(?:改成|改为|换成)[ ，,。]*","");
     return last=="改"||last=="换"?"":last;
   }
   internal string Edit(string text,out int changes){
     changes=0;
     if(!SpeechBoundary.EditIntent(text))return null;
     if(text.Length>256||text.IndexOfAny(windowQuotes)>=0||tail.Length!=0&&!Question(tail))return "";
     var edit=Regex.Replace(text,@"\A(?:既|嗯|啊)?[ ，,。]*","");
     if(Regex.IsMatch(edit,@"\A(?:再[ ，,。]*)?"+WebSearch.changeVerb))
       edit="不对"+Regex.Replace(edit,@"\A再[ ，,。]*","");
     var question=Regex.Replace(edit,@"\A(?:不对|说错了)[ ，,。]*(?:(?:改成|改为|换成)[ ，,。]*)?","").Trim().TrimEnd('。','！','!');
     if(tail.Length!=0&&Question(question)){
       changes=1;
       return "启动应用"+label+"然后"+question;
     }
     if(ReadingQuestion(question))return "";
     var command=Revision("启动应用"+label+edit,out changes)??"";
     if(command.Length==0||tail.Length==0||command.Contains("然后"))return command;
     return command+"然后"+tail;
   }
   // A corrected app name is still an application request. Never hand a
   // bare suffix to the planner or reinterpret a discarded write as a name.
   // null = another grammar, empty = cancel without a replacement.
   internal static string Revision(string text,out int changes){
     changes=0;
     if(String.IsNullOrEmpty(text)||text.Length>512||text.IndexOfAny(windowQuotes)>=0||
        !text.Contains("不对")&&!text.Contains("说错了")&&!text.Contains("算了")&&!text.Contains("再改")&&!text.Contains("再换成"))return null;
     var pieces=Regex.Split(text,correction);
     if(pieces.Length<2)return null;
     var first=Parse(pieces[0]);
     if(first==null||RefersToMark(SpokenReference(pieces[0])))return null;
     changes=pieces.Length-1;
     if(changes>4||text.Contains("算了")||SpeechBoundary.UnsafeChange(first.label))return "";
     string command="";
     string question="";
     for(int i=1;i<pieces.Length;i++){
       var phrase=pieces[i].Trim().TrimEnd('。','！','!');
       var follow=Regex.Match(phrase,@"[ ，,。]*(?:然后|接着|之后|并且|再帮我)[ ]*");
       if(follow.Success){
         if(i!=pieces.Length-1)return "";
         question=phrase.Substring(follow.Index+follow.Length).Trim();
         if(!Question(question))return "";
         phrase=phrase.Substring(0,follow.Index).Trim();
       }
       var parsed=Parse(phrase);
       var name=parsed==null?phrase:parsed.label;
       if(name.Length<2||name.Length>64||SpeechBoundary.UnsafeChange(name)||NavigationButtonLabel(name)||ReadingQuestion(name)||
          Regex.IsMatch(name,@"浏览器|部队|补电|不对|算了|说错|然后|接着|之后|并且|再帮我|^改|^换|^第|^它$|^这个|^那个"))return "";
       command="启动应用"+name;
       var check=Parse(command);
       if(check==null||!check.explicitApp||check.label!=name)return "";
     }
     return question.Length==0?command:command+"然后"+question;
   }
   public static AppQuery First(string text){
     if(String.IsNullOrEmpty(text)||!text.Contains("打开")&&!text.Contains("启动")&&!text.Contains("开启"))return null;
     var direct=Parse(text);
     if(direct!=null||text.Length>2000||BrowserIntent(text))return direct;
     var parts=ClauseSpans(text).Take(2).ToArray();
     if(parts.Length<2||parts[0].Item1!=0)return null;
     var query=Parse(parts[0].Item2);
     if(query==null)return null;
     string tail=text.Substring(parts[1].Item1).Trim();
     if(String.IsNullOrEmpty(tail)||SpokenControl(tail)!=""||RevisionTail(tail)!=null||
        RefersToMark(FirstClause(tail))||EndpointInterrupt(tail)||IsResume(tail))return null;
     query.tail=tail;
     return query;
   }
   static string Key(string name){return name.Replace(" ","").ToUpperInvariant();}
   public int Rank(string display){
     if(String.IsNullOrWhiteSpace(display)||display.Length>100||
        Regex.IsMatch(display,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]"))return 0;
     if(Key(label)==Key(display))return 2;
     // Allow an omitted publisher in e.g. "Microsoft Edge". Do not match
     // arbitrary substrings or prefixes of longer app names.
     return label.Length>=3&&display.EndsWith(" "+label,StringComparison.OrdinalIgnoreCase)?1:0;
   }
   public static AppQuery Parse(string text){
     if(String.IsNullOrEmpty(text)||text.Length>95||BrowserIntent(text))return null;
     var match=Regex.Match(text.Trim(),@"\A(?:请[你您]?|麻烦[你您]?)?(?:帮我|给我|为我)?(?:先)?(启动|打开|开启)(?:一下)? *(应用程序|应用|软件|程序)? *([\p{L}\p{Nd}][\p{L}\p{Nd} .+#()（）_-]{0,63}?)(?:吧)?[。！!]?\z");
     if(!match.Success)return null;
     var label=match.Groups[3].Value.Trim();
     bool specific=match.Groups[1].Value=="启动"||match.Groups[2].Success;
     if(label.Length==0||label.Contains("..")||label.Contains("算了")||Regex.IsMatch(label,
       @"(?:然后|接着|之后|并且|再帮我|不对|改成|改为|换成|说错了|不要|怎么|如何|为什么|吗$|么$|[.][A-Za-z0-9]{2,8}$|^www[.]|^https? | --?|^第.+个$)",RegexOptions.IgnoreCase))return null;
     if(!specific&&(NavigationButtonLabel(label)||RefersToMark(text)||
       Regex.IsMatch(label,@"^(?:它|这个|那个|文件|文件夹|网页|窗口|标签页|开关|按钮|菜单|链接|麦克风|摄像头|静音|声音|音量|控制面板选项)$")))return null;
     return new AppQuery{label=label,explicitApp=specific};
   }
 }
 sealed class AppEntry {
   internal string name,identity,executable;
   internal byte[] item;
   internal AppEntry Snapshot(){
     return new AppEntry{name=name,identity=identity,executable=executable,item=(byte[])item.Clone()};
   }
   internal bool Same(AppEntry other){
     return other!=null&&name==other.name&&identity==other.identity&&executable==other.executable&&
       !String.IsNullOrEmpty(identity)&&item!=null&&other.item!=null&&item.SequenceEqual(other.item);
   }
 }
 sealed class AppHost {
   internal bool worker;
   internal int startLimit=4000;
   internal DraftHost drafts=new DraftHost();
   internal Func<AppQuery,Task<AppEntry[]>> find;
   internal Func<AppEntry,bool> activate;
   internal Func<AppEntry,int,Task<bool>> matches=VerifyLaunchedApp;
   internal Func<IntPtr,int,int,Task<View>> inspect=ReadPage;
   internal Func<View,Task<SourceLink[]>> links=VisibleLinks;
   internal Action<int> arm=Arm;
   internal Func<int,Task<bool>> ready=ReadyForAction;
   internal Func<int,Task> delay=ms=>Task.Delay(ms);
   internal Func<IntPtr,Shared> identity=WindowIdentity;
   internal Func<string,List<Shared>> namedWindows=MatchingWindows;
 }
 static AppHost appHost;
 sealed class AppRequest {
   readonly ReadSettings settings=new ReadSettings();
   internal AppHost host=appHost;
   internal int generation=requestGeneration,sourcePid=pid;
   internal IntPtr source=target;
   internal bool fixedWindow=pinned;
   internal string original=task;
   internal AppQuery query;
   internal bool agentLaunch;
   internal AgentTask continuing;
   internal PageRead originalRead;
   internal Observation originWindow;
   readonly int completed=steps.Count;
   internal bool GoalCurrent(){
     return continuing==null?steps.Count==0:
       continuing==agentTask&&continuing.Owns(task)&&continuing.scope==originalRead&&
       steps.Count==completed;
   }
   internal AppEntry preview;
   internal DraftDelivery delivery;
   internal string prompt;
   internal DateTime until;
   internal int shown,edits=inputChanges;
   internal bool revised;
   internal volatile bool changing;
   internal readonly SpeechWindow origin=listener==null?null:listener.LatestWindow;
   internal int? suspended;
   internal string pausePrompt;
   internal bool Displayed(){
     return applicationRequest==this&&pending!=null&&pending.action=="application"&&pending.seq==seq&&
       Shown("controls")&&status.Text==prompt&&Object.Equals(Btn("approve").Content,"确认打开");
   }
   internal bool Editable(bool voice){
     if(reviewingApp!=this||!busy||preview==null||Expired()||host!=appHost||generation!=requestGeneration||
        original!=task||target!=source||sourcePid!=pid||fixedWindow!=pinned||!Shown("controls")||Shown("options"))return false;
     if(!settings.Current()||voice&&(!SameScope()||origin!=null&&(listener==null||listener.LatestWindow!=origin||listener.ReadWindow(origin)!=origin)))return false;
     return paused?suspended==seq&&pending==null&&status.Text==pausePrompt&&Object.Equals(Btn("approve").Content,"继续"):Displayed();
   }
   internal bool Expired(){return DateTime.UtcNow>=until||unchecked((uint)(Environment.TickCount-shown))>=60000;}
   internal bool Current(int token){
     return applicationRequest==this&&host==appHost&&busy&&!paused&&seq==token&&generation==requestGeneration&&
       task==original&&leg==0&&GoalCurrent()&&background==null&&!afterTransfer;
   }
   internal bool SameScope(){
     return (continuing==null||originalRead.SameScope()&&originWindow.Bound())&&fixedWindow==pinned&&target==source&&pid==sourcePid&&input.Text.Length==0&&edits==inputChanges&&
       (query.tail.Length==0||settings.Current())&&(delivery==null||delivery.Current());
   }
 }
 static AppRequest applicationRequest;
 static volatile AppRequest reviewingApp;
 static async void ChangeApplication(AppRequest old,string command,bool voice){
   var query=AppQuery.First(command);
   if(old==null||!old.Editable(voice)||old.delivery!=null||query==null||!query.explicitApp||
      old.query.tail.Length!=0&&(!AppQuery.Question(old.query.tail)||query.tail.Length==0)||
      query.tail.Length!=0&&!AppQuery.Question(query.tail)){
     End("应用改口未确认，请重新说完整指令");return;
   }
   // Never activate an edited name on the strength of the previous click.
   // Use a new request and preview but keep the original approval deadline.
   reviewingApp=null;pending=null;Panel("controls",false);
   if(!voice)input.Clear();
   requestGeneration++;task=command;BeginRoute(task);
   CancelSpeech();paused=false;pausedView=null;cancelledOnPause=null;
   var next=applicationRequest=new AppRequest{query=query,revised=true,shown=old.shown,until=old.until};
   await ResolveApplication(++seq,next);
 }
 static async Task<bool> ResolveApplication(int token,AppRequest request){
   bool approved=request.preview!=null;
   try{
     if(!request.Current(token))return true;
     if(!request.SameScope()||(approved||request.revised)&&request.Expired()){
       End("打开应用的确认已失效，请重新指定");return true;
     }
     status.Text=approved?"正在核对启动目标…":"正在查找本机应用…";
     var audio=new LaunchAudio();
     if(approved)request.host.arm(0);
     var lookup=request.host.find(request.query);
     if(!await ProviderReady(lookup,3500)){
       if(request.Current(token))End("查询 Windows 应用列表超时，已停止");
       return true;
     }
     var entries=await lookup;
     if(!request.Current(token))return true;
     if(!request.SameScope()||request.revised&&request.Expired()){End("窗口或指令已变化，或确认已超时，请重新指定应用");return true;}
     int rank=entries.Length==0?0:entries.Max(x=>request.query.Rank(x.name));
     if(!approved&&request.agentLaunch&&!request.revised&&!pinned&&agentTask!=null&&
        (rank==0||entries.Count(x=>request.query.Rank(x.name)==rank)>1)){
       if(request.continuing!=null){
         applicationRequest=null;
         request.continuing.Ask("application",request.originWindow);return true;
       }
       AskForDetail(request.original,"application",rank==0?"没有找到该应用。":"有多个匹配项，请提供完整名称。");
       return true;
     }
     if(rank==0){
       if(approved||request.query.explicitApp||DraftQuery.Intent(request.query.tail)){
         End("没有找到匹配的应用，请核对开始菜单中的名称");return true;
       }
       // An ordinary “打开…” may refer to an in-app tab or control.
       applicationRequest=null;
       return false;
     }
     var matches=entries.Where(x=>request.query.Rank(x.name)==rank).ToArray();
     if(matches.Length!=1){End("有多个匹配的应用，请说出完整应用名");return true;}
     if(pinned&&request.query.tail.Length!=0){End("已固定共享窗口，请改为跟随当前应用后再连续操作");return true;}
     var entry=matches[0];
     if(entry.item==null||entry.item.Length<4||String.IsNullOrEmpty(entry.identity)){
       End("无法核对应用身份，已停止");return true;
     }
     if(!approved){
       if(!request.agentLaunch&&DraftQuery.Intent(request.query.tail)&&!TextEdit.Intent(request.query.tail)){
         try{request.delivery=new DraftDelivery(request.query.tail);}
         catch(Exception){End("请先核对草稿指令和唯一的目标窗口，未启动应用");return true;}
       }
       request.preview=entry.Snapshot();
       if(!request.revised){request.until=DateTime.UtcNow.AddSeconds(60);request.shown=Environment.TickCount;}
       pending=new Reply{action="application",seq=token};
       request.prompt=(request.revised?"已修改指令，请重新确认。\n":"")+"打开 Windows 应用「"+entry.name+"」"+(pinned?"，保留固定窗口":"")+
         (request.delivery!=null?"\n另行确认查看 · "+request.delivery.Question+"\n"+request.delivery.Description:
           request.agentLaunch?"\n查看后继续原任务，操作逐次确认 · "+request.original:request.query.tail.Length==0?"":"\n核对窗口后继续 · "+request.query.tail);
       status.Text=request.prompt;
       Btn("approve").Content="确认打开";Panel("controls",true);reviewingApp=request;return true;
     }
     if(!request.preview.Same(entry)){End("应用身份已变化，请重新指定");return true;}
     if(!await request.host.ready(token)||!request.Current(token))return true;
     if(!request.SameScope()||request.Expired()||!request.preview.Same(entry)){
       End("打开应用的确认已失效，请重新指定");return true;
     }
     if(YieldToSpeech())return true;
     if(!audio.Current()){End("确认期间语音已变化，未启动应用，请重新指定");return true;}
     if(!CanCommit(token)){Pause("检测到新的语音，请核对后再打开应用");return true;}
     if(request.continuing!=null){
       bool same=request.originWindow.Current();
       if(!request.Current(token))return true;
       if(!same||!request.SameScope()||!request.continuing.MayLaunch(request.query.label)){
         End("原窗口、共享范围或任务已变化，未启动应用");return true;
       }
     }
     var activate=request.host.activate;
     var launch=request.host.worker?entry.Snapshot():entry;
     bool sent;
     try{
       sent=request.host.worker?await DispatchLaunch(token,request.edits,request.host.startLimit,true,
         ()=>activate(launch),()=>audio.Current()&&!request.Expired()&&request.preview.Same(launch)):activate(launch);
     }catch(LaunchExitException e){if(request.Current(token))End(e.Message,verifyResult:true);return true;}
     catch(LaunchBusyException e){if(request.Current(token))End(e.Message,verifyResult:true);return true;}
     catch(TimeoutException){if(request.Current(token))End("启动应用响应超时，可能已打开，请先核对。未重复启动。",verifyResult:true);return true;}
     catch(OperationCanceledException){if(request.Current(token))End("启动条件已变化，请重新核对应用");return true;}
     if(!request.Current(token))return true;
     if(!sent){End("启动应用失败，请检查 Windows 应用设置");return true;}
     if(!request.SameScope()||request.Expired()||!request.preview.Same(launch)||!audio.Current()||!CanCommit(token)){
       End("应用请求已发出，指令或窗口已变化，已停止后续操作",verifyResult:true);return true;
     }
     if(request.agentLaunch&&agentTask!=null)agentTask.NoteLaunch(request.query.label);
     ApplicationSent(launch,request.query.tail,request.delivery,request.agentLaunch);
   }catch(Exception){
     if(request.Current(token))End("无法核对或启动应用，请检查 Windows 开始菜单");
   }
   return true;
 }
 static void ClearLaunchSource(){
   publicRead=null;
   if(pinned)return;
   CancelSpeech();indicated=null;view=null;last="";shared.Clear();
   recent=target=IntPtr.Zero;recentProcess=pid=0;
   input.ToolTip="打开后请核对当前应用";
 }

 // Only the interactive host installs this provider. A single bounded STA
 // owns the Shell automation objects. Never return COM objects to the UI.
 static class InstalledApplications {
   static int reading;
   internal static Task<AppEntry[]> Find(AppQuery query){
     if(Interlocked.CompareExchange(ref reading,1,0)!=0)throw new InvalidOperationException();
     int token=seq,request=requestGeneration,edits=inputChanges;
     Func<bool> current=()=>token==seq&&request==requestGeneration&&edits==inputChanges;
     var completion=new TaskCompletionSource<AppEntry[]>(TaskCreationOptions.RunContinuationsAsynchronously);
     try{
       var worker=new Thread(()=>{
         AppEntry[] entries=null;Exception failure=null;
         try{
           if(!current())throw new OperationCanceledException();
           entries=Enumerate(query,Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)),Identifier,current);
         }
         catch(Exception e){failure=e;}
         finally{Interlocked.Exchange(ref reading,0);}
         if(failure!=null)completion.TrySetException(failure);
         else completion.TrySetResult(entries);
       });
       worker.IsBackground=true;worker.SetApartmentState(ApartmentState.STA);worker.Start();
       return completion.Task;
     }catch{Interlocked.Exchange(ref reading,0);throw;}
   }
   static object Member(object obj,string name,params object[] args){
     return obj.GetType().InvokeMember(name,BindingFlags.GetProperty|BindingFlags.InvokeMethod|
       BindingFlags.Public|BindingFlags.Instance,null,obj,args);
   }
   static void Release(object obj){
     if(obj!=null&&Marshal.IsComObject(obj))Marshal.ReleaseComObject(obj);
   }
   [DllImport("shell32.dll")] static extern int SHGetIDListFromObject(
     [MarshalAs(UnmanagedType.IUnknown)]object obj,out IntPtr list);
   [DllImport("shell32.dll")] static extern uint ILGetSize(IntPtr list);
   static byte[] Identifier(object item){
     IntPtr list;
     if(SHGetIDListFromObject(item,out list)!=0||list==IntPtr.Zero)return null;
     try{
       uint size=ILGetSize(list);
       if(size<4||size>65536)return null;
       var copy=new byte[size];Marshal.Copy(list,copy,0,copy.Length);return copy;
     }finally{Marshal.FreeCoTaskMem(list);}
   }
   static string TargetExecutable(object item){
     try{
       var path=Member(item,"ExtendedProperty","System.Link.TargetParsingPath") as string;
       if(String.IsNullOrEmpty(path)||!Regex.IsMatch(path,@"\A[A-Za-z]:\\[^:""<>|?*\r\n]+\.exe\z",RegexOptions.IgnoreCase))return null;
       return System.IO.Path.GetFullPath(path);
     }catch(Exception){return null;}
   }
   internal static AppEntry[] Enumerate(AppQuery query,object shell,Func<object,byte[]> identifier,Func<bool> current=null){
     object folder=null,items=null;
     var found=new List<AppEntry>();
     try{
       if(current!=null&&!current())throw new OperationCanceledException();
       folder=Member(shell,"NameSpace","shell:::{4234d49b-0245-4df3-b780-3893943456e1}");
       items=Member(folder,"Items");
       int count=(int)Member(items,"Count");
       if(count<0||count>8192)throw new InvalidOperationException();
       for(int i=0;i<count;i++){
         if(current!=null&&!current())throw new OperationCanceledException();
         var item=Member(items,"Item",i);
         try{
           string name=Member(item,"Name") as string;
           if(query.Rank(name)==0)continue;
           if(current!=null&&!current())throw new OperationCanceledException();
           found.Add(new AppEntry{name=name,identity=Member(item,"Path") as string,item=identifier(item),
             executable=query.tail.Length==0?null:TargetExecutable(item)});
         }finally{Release(item);}
       }
       if(current!=null&&!current())throw new OperationCanceledException();
       if((int)Member(items,"Count")!=count)throw new InvalidOperationException();
       return found.ToArray();
     }finally{Release(items);Release(folder);Release(shell);}
   }
   [StructLayout(LayoutKind.Sequential)]
   struct ExecuteInfo {
     public int size,mask;
     public IntPtr window,verb,file,parameters,directory;
     public int show;
     public IntPtr instance,list,kind,key;
     public int hotKey;
     public IntPtr icon,process;
   }
   [DllImport("shell32.dll",ExactSpelling=true)] static extern bool ShellExecuteExW(ref ExecuteInfo info);
   internal static int ExecuteSize{get{return Marshal.SizeOf(typeof(ExecuteInfo));}}
   internal static bool Activate(AppEntry app){
     // Use only the freshly enumerated absolute PIDL. No command line,
     // URL, filename, caller-supplied verb or elevation request.
     ApplicationProcess.ProtectTransport();
     var pin=GCHandle.Alloc(app.item,GCHandleType.Pinned);
     try{
       // The dedicated STA has no message loop after ShellExecuteExW.
       const int noAsync=0x100,returnProcessHandle=0x40;
       var request=new ExecuteInfo{size=ExecuteSize,mask=0x0000000C|0x400|noAsync|returnProcessHandle,
         window=hwnd,show=1,list=pin.AddrOfPinnedObject()};
       bool dispatched=ShellExecuteExW(ref request);
       return ApplicationProcess.Accept(dispatched,request.process);
     }finally{pin.Free();}
   }
 }
}
