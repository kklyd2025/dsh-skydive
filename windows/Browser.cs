using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

partial class Dive {
 // Never interpret arbitrary app names, URLs, titles or a model reply as a launch target.
 const string browserPhrase=@"(?:请(?:你|您)?|麻烦(?:你|您)?)?(?:帮我|给我|为我)?(?:先)?(?:打开|启动|开启)(?:一下|一个|个)?(?:系统)?(?:默认的?)?(?:网页)?浏览器(?:吧)?";
 static bool BrowserRequest(string text){
   return text!=null&&text.Length<=48&&Regex.IsMatch(text.Trim().Replace(" ",""),
     @"\A"+browserPhrase+@"[。！!]?\z");
 }
 static bool BrowserIntent(string text){
   return text!=null&&(text.Contains("浏览器")&&Regex.IsMatch(text.TrimStart().Replace(" ",""),@"\A"+browserPhrase)||
     WebSearch.Intent(text));
 }
 internal static bool BrowserEndpoint(string text){
   // Leave requests starting with 先 and every continuation, question and
   // correction to the full decoder. No prediction from a partial alone.
   return text!=null&&text.EndsWith("浏览器",StringComparison.Ordinal)&&
     !text.Contains("先")&&BrowserRequest(text);
 }
 // A low-score leading verb can disappear or change into an unrelated
 // word. Never promote a partial to a launch or submit that fragment.
 static bool BrowserFragment(string text){
   if(String.IsNullOrEmpty(text)||text.Length>16||!text.EndsWith("浏览器",StringComparison.Ordinal))return false;
   var command=WithoutAddress(text);
   return !Regex.IsMatch(command,literalRequest);
 }
 static bool CompetingLaunchPhrase(string text){
   return CompetingLaunchBody(SpeechRequestBody(text==null?null:text.Replace(" ","")));
 }
 static bool CompetingLaunchBody(string command){
   if(command.Length==0||"你您输键填写听录追搜查不别五服我点单双右关选怎如禁千".IndexOf(command[0])<0)return false;
   return Regex.IsMatch(command,literalRequest+@"|^(?:不|"+negativePrefix+@"|服药|五给我|我要|我想要|点击|点一下|单击|双击|右键|关闭|选择|怎么|如何)");
 }
 // Empty means launch only. Null means the rest of the request cannot be
 // safely executed locally, so neither half of the request should run.
 const string browserBreak=@"(?:[，,。]?(?:然后|接着|之后|再帮我|并且|再)|[，,。])";
 static string BrowserTail(string text){
   if(BrowserRequest(text))return "";
   if(text==null||text.Length>512)return null;
   var match=Regex.Match(text.Trim().Replace(" ",""),@"\A"+browserPhrase+
     browserBreak+@"(.+?)[。！!]?\z");
   if(!match.Success)return null;
   var steps=Regex.Split(match.Groups[1].Value,browserBreak);
   if(steps.Length>23)return null;
   for(int i=0;i<steps.Length;i++){
     string step=steps[i];
     if(step.Length==0||step.IndexOfAny(new[]{'，',',','。','！','!'})>=0)return null;
     if(IsScroll(step)||ScrollGoal(step)!=null||step=="打开设置"||step=="打开帮助")continue;
     // A marker is a final result. Never reinterpret its label as a command.
     var mark=MarkQuery.Parse(step);
     if(mark==null||i!=steps.Length-1)return null;
     steps[i]=mark.command;
   }
   return String.Join("然后",steps);
 }
 static bool BrowserTask(){
   return leg==0&&steps.Count==0&&background==null&&!afterTransfer&&BrowserIntent(task);
 }
 [DllImport("shlwapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
 static extern int AssocQueryStringW(uint flags,uint kind,string name,string verb,StringBuilder value,ref uint size);
 static string QueryBrowserPath(string verb){
   const uint protocol=0x1000,executable=2;
   uint length=32768;
   var path=new StringBuilder((int)length);
   // Query the user's HTTPS handler without navigating to a web address.
   if(AssocQueryStringW(protocol,executable,"https",verb,path,ref length)!=0)return null;
   return path.ToString();
 }
 sealed class MissingBrowserException:IOException {}
 static string ResolveBrowserPath(Func<string,string> query,Func<string,bool> exists){
   var value=query("open");
   // Some registrations expose only the default verb. Stay on HTTPS,
   // and never substitute another handler for an explicit unsupported one.
   if(String.IsNullOrWhiteSpace(value))value=query(null);
   if(String.IsNullOrWhiteSpace(value))return null;
   if(BrowserPath(value)&&!exists(value))throw new MissingBrowserException();
   return value;
 }
 static string DefaultBrowserPath(){
   return ResolveBrowserPath(QueryBrowserPath,File.Exists);
 }
 static bool BrowserPath(string path){
   if(String.IsNullOrEmpty(path)||!Regex.IsMatch(path,@"\A[A-Za-z]:\\")||
      path.IndexOfAny(Path.GetInvalidPathChars())>=0||path.IndexOf(':',2)>=0||
      path.Contains("/")||path.Contains(@"\\")||path.Contains(@"\..\")||path.Contains(@"\.\"))return false;
   if(Regex.IsMatch(path,@"[?*\p{Cf}\p{Zl}\p{Zp}]|[. ]\\|\\(?:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.[^\\]*)?\\",RegexOptions.IgnoreCase))return false;
   switch(Path.GetFileName(path).ToLowerInvariant()){
     case "msedge.exe":case "chrome.exe":case "firefox.exe":case "brave.exe":
     case "opera.exe":case "vivaldi.exe":case "qqbrowser.exe":case "360se.exe":
     case "360chrome.exe":case "360chromex.exe":case "sogouexplorer.exe":case "quark.exe":return true;
   }
   return false;
 }
 // Only reconcile proven pointer jitter once, on the UI thread. The launch
 // worker still requires the exact stamp accepted here.
 static Func<uint,bool> CaptureSearchPointer(){
   POINT origin;
   var focus=GetForegroundWindow();
   int excursions=pointerExcursions;
   if(focus==IntPtr.Zero||MousePressed()||!GetCursorPos(out origin))return null;
   return stamp=>{
     POINT pos;
     return excursions==pointerExcursions&&GetForegroundWindow()==focus&&!MousePressed()&&
       GetCursorPos(out pos)&&!BeyondJitter(origin,pos)&&SamePixelMotion(pos,stamp)&&LastInput()==stamp;
   };
 }
 // Reconcile only a move in the same foreground context, after ReadyForAction.
 // Clicks, edits, scope changes and non-public actions keep the original gate.
 static Func<uint,bool> CapturePublicMotion(){
   var focus=GetForegroundWindow();
   int epoch=nonMotionInputs;
   if(focus==IntPtr.Zero||MousePressed())return null;
   return stamp=>{
     POINT pos;
     return epoch==nonMotionInputs&&GetForegroundWindow()==focus&&!MousePressed()&&
       GetCursorPos(out pos)&&SamePixelMotion(pos,stamp)&&LastInput()==stamp;
   };
 }
 sealed class BrowserHost {
   internal Func<Func<uint,bool>> capturePublicMotion;
   internal Func<Func<uint,bool>> capturePointer;
   internal bool worker,settleSearch;
   internal int startLimit=4000;
   internal Func<AddressSearch,ProcessStartInfo,string,Func<bool>,bool> address;
   internal Func<System.Collections.Generic.HashSet<IntPtr>,string,string,Shared,Task<bool>> lateMatch;
   internal Func<Task<string>> resolve=()=>Task.Run((Func<string>)CheckedBrowserPath);
   internal Action<int> arm=Arm;
   internal Func<int,Task<bool>> ready=ReadyForAction;
   internal Func<int,Task> delay=ms=>Task.Delay(ms);
   internal Func<Shared> front=BrowserForeground;
   internal Func<Shared,bool> returnFocus=ReturnToResult;
   internal Func<uint> inputStamp=LastInput;
   internal Func<int,Task<string>> executable=id=>Task.Run(()=>ProcessImage(id));
   internal Func<IntPtr,int,Task<View>> inspect=(window,process)=>ReadPage(window,process,0);
   internal Func<Shared,bool,Task<View>> scrollView=(page,horizontal)=>
     CheckWindowRead(page.handle,()=>ScrollView(page.handle,page.process,horizontal,true));
   internal Func<Item,Item,bool> same=(a,b)=>a.element!=null&&b.element!=null&&
     System.Windows.Automation.Automation.Compare(a.element,b.element);
   internal Func<Item,string,Func<bool>,Action,bool> scroll=(item,direction,valid,send)=>
     ScrollNative(item,direction,valid,send,true);
   internal Action<Item,Reply> mark=(item,reply)=>Mark(item.rect,reply);
   internal Func<Item,Task<Func<bool>>> approach=async item=>{
     Fly(item.rect,flight:ActionFlight);
     var trip=travel;
     await trip.WaitForArrival();
     var landed=BindLanding(trip,CursorTarget(item.rect));
     return ()=>trip.destination==item.rect&&landed();
   };
   internal Action pulse=PulseCursor;
   internal Func<ProcessStartInfo,bool> start;
 }
 // A browser document can have thousands of nodes before its scroll area.
 // Query only scroll providers, then bind the exact provider again after flight.
 static async Task PreviewBrowserScroll(int token,string direction){
   var host=browserHost;var page=browserPage;int index=leg;
   var command=CurrentTask();uint stamp=host.inputStamp();
   int request=requestGeneration,edits=inputChanges;
   var audio=new LaunchAudio();
   Func<bool> bound=()=>!pinned&&request==requestGeneration&&edits==inputChanges&&audio.Current()&&
     host==browserHost&&page==browserPage&&index==leg&&page.handle==target&&page.process==pid;
   bool horizontal=direction=="left"||direction=="right";
   var found=await host.scrollView(page,horizontal);
   if(token!=seq||!busy||paused||!LaunchPageCurrent())return;
   if(!bound()||stamp!=host.inputStamp()){
     End("浏览器或输入已变化，未滚动");return;
   }
   if(found.controls.Count!=1||SensitiveField(found.controls[0].originalName??found.controls[0].name)){
     End("未找到唯一可核对的浏览器滚动区域，请重新指定");return;
   }
   view=found;var item=found.controls[0];
   var reply=new Reply{seq=token,action="scroll",text=direction,id=item.id};
   bool automatic=Check("auto")&&!ExtraScroll(reply);
   int created=Environment.TickCount;
   Func<bool> live=()=>bound()&&unchecked((uint)(Environment.TickCount-created))<60000;
   var prompt="默认浏览器 · "+command;
   status.Text=prompt;host.mark(item,new Reply{action="preview"});
   pending=reply;
   reply.validBrowser=()=>pending==reply&&token==seq&&reply.text==direction&&reply.id==item.id&&
     reply.action=="scroll"&&index==leg&&CurrentTask()==command&&view==found&&page==browserPage&&host==browserHost&&
     status.Text==prompt&&live()&&
     (automatic?!Shown("controls")&&Check("auto"):Shown("controls")&&Object.Equals(Btn("approve").Content,"确认滚动"));
   reply.browserScroll=async ticket=>{
     host.arm(0);
     uint approved=host.inputStamp();
     var arrived=await host.approach(item);
     if(ticket!=seq||!busy||paused||!LaunchPageCurrent())return;
     if(!live()||!arrived()||approved!=host.inputStamp()||!CanCommit(ticket))throw new OperationCanceledException();
     var fresh=await host.scrollView(page,horizontal);
     if(ticket!=seq||!busy||paused||!LaunchPageCurrent())return;
     if(!arrived()||approved!=host.inputStamp()||!CanCommit(ticket))throw new OperationCanceledException();
     if(!live()||view!=found||command!=CurrentTask()||
        automatic&&!Check("auto")||fresh.area!=found.area||fresh.controls.Count!=1||
        !SameTransferItem(item,fresh.controls[0])){
       End("浏览器滚动区域或预览已改变，未滚动");return;
     }
     host.pulse();
     var call=navigating=new NavigationCall();
     Func<bool> valid=()=>call.Current()&&live()&&host.inputStamp()==approved&&SameWindow(page,host.front())&&
       host.inputStamp()==approved&&live()&&call.Current();
     bool ok=await call.Run(()=>{
       if(!valid()||!host.same(item,fresh.controls[0])||!valid())return false;
       return host.scroll(fresh.controls[0],direction,valid,()=>{
         if(!arrived()||!valid())throw new OperationCanceledException();
         call.Dispatch();
       });
     });
     if(ticket!=seq||!busy||paused)return;
     if(!ok||!bound()||!call.Unedited()||host.inputStamp()!=approved||!CanCommit(ticket)){
       if(ticket==seq)End("未能核对浏览器滚动结果，已停止后续操作");return;
     }
     navigating=null;
     if(!LaunchPageCurrent())return;
     steps.Add("scroll "+direction);FinishLeg("已核对浏览器滚动 · "+command);
   };
   if(!automatic){Btn("approve").Content="确认滚动";Panel("controls",true);return;}
   await host.delay(Delay);
   if(token!=seq||pending!=reply||!busy||paused)return;
   if(!await host.ready(token)||token!=seq||pending!=reply)return;
   if(host.inputStamp()!=stamp){Pause("检测到输入，已暂停浏览器滚动");return;}
   Confirm(false,reply);
 }
 static BrowserHost browserHost=new BrowserHost{worker=true,settleSearch=true,capturePointer=CaptureSearchPointer,capturePublicMotion=CapturePublicMotion,
   lateMatch=(previous,path,term,expected)=>Task.Run(()=>AddressSearch.UniqueLateResult(previous,path,term,expected)),start=ApplicationProcess.Start};
 static Reply BrowserNavigation(string command,View found){
   if(command!="打开设置"&&command!="打开帮助")return null;
   var item=UniqueNavigationTarget(found.controls,command.Substring(2));
   if(item==null||item.element==null)return null;
   var reply=new Reply{action="click",id=item.id,message=command};
   return RequestedNavigation(reply,item,command,found.controls)?reply:null;
 }
 static void BrowserPreview(int token){
   HandoffTrace.Mark("launch-preview");
   var command=task;var host=browserHost;int request=requestGeneration,edits=inputChanges;
   var source=target;int process=pid;bool scope=pinned;
   int shown=Environment.TickCount;
   var tail=BrowserTail(command);
   var prompt="用默认浏览器打开空白页"+(scope?"，保留已固定的共享窗口":"")+
     (String.IsNullOrEmpty(tail)?"":"\n核对窗口后继续 · "+tail);
   Func<bool> live=()=>unchecked((uint)(Environment.TickCount-shown))<60000;
   pending=new Reply{seq=token,action="browser",localBrowser=true,launchLive=live,validBrowser=()=>
     host==browserHost&&requestGeneration==request&&task==command&&scope==pinned&&source==target&&process==pid&&
     input.Text.Length==0&&inputChanges==edits&&live()&&
     status.Text==prompt&&Object.Equals(Btn("approve").Content,"确认打开")};
   status.Text=prompt;
   Btn("approve").Content="确认打开";Panel("controls",true);
 }
 static async Task OpenDefaultBrowser(int token,bool manual,SearchApproval approval=null,Func<bool> launchLive=null){
   if(!BrowserTask()||!busy||paused||token!=seq)return;
   var search=approval==null?WebSearch.Parse(task):approval.search;
   if(search==null&&WebSearch.Intent(task)){
     End("请核对搜索词，去掉敏感信息、网址或额外动作后重试");return;
   }
   var tail=search==null?BrowserTail(task):search.question;
   if(tail==null){End("请单独说“打开浏览器”，核对页面后再下达下一条指令");return;}
   if((tail.Length>0||search!=null)&&pinned){End("当前已固定共享窗口，请先改为跟随当前应用或单独说“打开浏览器”");return;}
   if(search!=null){
     if(approval==null||!manual&&!PublicLookup(search)){PreviewSearch(token,search);return;}
     if(!approval.Current()){End("搜索确认已失效，请重新指定");return;}
   }
   var host=browserHost;
   string original=task;int request=requestGeneration,edits=inputChanges;
   var source=target;int process=pid;bool scope=pinned;
   Func<bool> current=()=>busy&&!paused&&token==seq&&request==requestGeneration&&
     task==original&&BrowserTask()&&browserHost==host;
   if(!manual&&(pinned||!Check("auto"))){BrowserPreview(token);return;}
   status.Text="准备打开默认浏览器…";
   try{
     host.arm(manual?0:250);
     uint approvedAt=manual||approval!=null?host.inputStamp():0;
     var motion=!manual&&approval!=null&&PublicLookup(search)&&host.capturePublicMotion!=null?host.capturePublicMotion():null;
     var jitter=approval!=null&&host.capturePointer!=null?host.capturePointer():null;
     var audio=new LaunchAudio();
     Func<bool> approved=()=>host==browserHost&&host.inputStamp()==approvedAt&&audio.Current()&&
       (approval!=null?approval.Live():!manual||launchLive!=null&&launchLive());
     var lookup=browserLookups.Run(host.resolve);
     if(!await ProviderReady(lookup,3000)){
       if(current())End("查询默认浏览器超时，请检查 Windows 默认应用设置");
       return;
     }
     string path;
     try{path=await lookup;}
     catch(BrowserAccessException denied){
       // Only a failed preflight is safe to offer again. Preserve the
       // original deadline and require a new explicit search approval.
       if(!current())return;
       if(approval==null||!manual||!audio.Current()||!approval.Current()||!CanCommit(token)){
         if(current())End(denied.Message);return;
       }
       if(!current())return;
       confirmingWrite=false;
       PreviewSearch(++seq,search,approval,blocked:denied.Message);
       ExecutionTrail.Record("等待浏览器就绪");
       return;
     }
     if(!current())return;
     if(!BrowserPath(path)){
       End(path==null?"无法识别默认浏览器，请在 Windows 默认应用中设置 HTTPS 的打开方式。":
         "无法识别默认浏览器，当前 HTTPS 关联的程序或路径不受支持。");return;
     }
     if(!manual)await host.delay(Delay);
     if(!current()||!await host.ready(token)||!current())return;
     if(edits!=inputChanges||input.Text.Length!=0||source!=target||process!=pid||manual&&scope!=pinned){
       End("指令或窗口已变化，未启动浏览器");return;
     }
     if(approval!=null){
       if(!approval.Current()){End("搜索确认已过期或设置已变化，未发送搜索词");return;}
       uint observed=host.inputStamp();
       if(observed!=approvedAt){
         if(motion!=null&&motion(observed)&&PublicLookup(search)){
           HandoffTrace.Mark("launch-public-motion");approvedAt=observed;
         }else if(jitter!=null&&jitter(observed))approvedAt=observed;
         else{
           if(YieldToSpeech())return;
           if(!audio.Current()||!CanCommit(token)){End("语音已变化，未发送搜索词");return;}
           confirmingWrite=false;
           PreviewSearch(++seq,search,approval,true);return;
         }
       }
     }
     if(pinned&&tail.Length>0){End("当前已固定共享窗口，已停止");return;}
     if(!manual&&(pinned||!Check("auto"))){BrowserPreview(token);return;}
     if(!manual&&approval==null)approvedAt=host.inputStamp();
     if(!manual&&search!=null&&!PublicLookup(search)){PreviewSearch(token,search);return;}
     // Dispatch once. Process.Start does not prove a page became visible.
     var address=search!=null&&search.useAddress?new AddressSearch():null;
     if(address!=null&&!AddressSearch.Supported(path)){
       End("暂不支持此浏览器的默认搜索。可明确指定搜索引擎，未发送搜索词。");return;
     }
     var info=new ProcessStartInfo(path,search==null?"about:blank":address==null?search.url:AddressSearch.Arguments(search.query)){
       UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path)
     };
     if(YieldToSpeech())return;
     if(!approved()){End("浏览器确认已过期，或输入、语音已变化，未启动浏览器");return;}
     if(!CanCommit(token)){Pause("检测到新的语音，请核对后再打开浏览器");return;}
     bool sent;
     HandoffTrace.Mark(manual?"launch-manual":"launch-auto");
     HandoffTrace.Mark(search==null?"browser":search.question.Length==0?"search-only":"search-with-goal");
     var start=host.start;
     try{
       if(address==null)sent=host.worker?await DispatchLaunch(token,edits,host.startLimit,false,()=>start(info),approved):start(info);
       else{
         // The input stamp guards submission only. After the browser
         // accepts, bind the result again before allowing any read.
         Func<bool> observeOnly=()=>address.submitted&&search.question.Length>0&&
           host==browserHost&&audio.Current()&&approval.Live();
         ExecutionTrail.Record("等待结果页");
         status.Text="正在等待浏览器显示匹配结果…";
         if(host.address!=null)sent=host.address(address,info,search.query,approved);
         else if(host.worker)sent=await DispatchLaunch(token,edits,8000,false,null,()=>approved()||observeOnly(),
           valid=>address.Run(info,search.query,valid,start));
         else sent=false;
         if(!current())return;
         if(address.AwaitingPage&&observeOnly()&&approval.Current()&&CanCommit(token)){
           SearchSent(path,search,approval.delivery,null,address.priorWindows,(!manual||approval.includePublicRead)&&!launchTakeover);return;
         }
         if(!sent||search.question.Length>0&&!AddressSearch.Matches(address.source,search.query)){
           End(address.dispatched?"已请求浏览器搜索，但未核对到匹配结果。未读页面，未重复提交。":"启动条件已改变，未提交搜索。",verifyResult:address.dispatched);return;
         }
         // Browser dispatch must never manufacture a new input stamp.
       }
     }
     catch(OperationCanceledException){if(current())End("启动条件已变化，请重新核对浏览器");return;}
     catch(LaunchExitException e){if(current())End(e.Message,verifyResult:true);return;}
     catch(TimeoutException){if(current())End("浏览器启动响应超时，可能已打开，请先核对。未重复启动。",verifyResult:true);return;}
     catch(LaunchBusyException e){if(current())End(e.Message,verifyResult:true);return;}
     catch(Exception){
       if(address==null)throw;
       if(current())End(address.dispatched?"搜索可能已提交，请核对浏览器，未重复发送。":"无法发起默认搜索，已停止。",verifyResult:address.dispatched);
       return;
     }
     if(!current())return;
     bool reviewOnly=sent&&search!=null&&search.question.Length>0&&(manual||PublicLookup(search))&&audio.Current()&&approval.Current();
     if(inputChanges!=edits||input.Text.Length!=0||source!=target||process!=pid||scope!=pinned||(!reviewOnly&&!approved())||!CanCommit(token)){
       // A successful handoff can itself change foreground/input. A receipt
       // does not authorize reading or acting in the newly opened window.
       if(!sent){End("无法启动默认浏览器，请检查默认应用设置");return;}
       if(tail.Length==0){
         End(search==null?"已请求默认浏览器打开空白页":"已向默认浏览器发送"+search.providerName+"搜索请求");return;
       }
       End("已向浏览器发送请求，输入或窗口已变化，未继续操作",verifyResult:true);return;
     }
     if(sent&&search!=null&&!approval.Current()){
       End("搜索请求已发出，设置或目标已改变，未继续查看页面",verifyResult:true);return;
     }
     if(sent&&search!=null)SearchSent(path,search,approval.delivery,address==null?null:address.source,automatic:!manual||approval.includePublicRead);
     else if(sent)BrowserSent(path,tail);
     else End("无法启动默认浏览器，请检查默认应用设置");
   }catch(BrowserAccessException error){
     if(current())End(error.Message);
   }catch(MissingBrowserException){
     if(current())End("默认浏览器的程序文件不存在或不可访问，请修复浏览器或重新设置 HTTPS 默认应用。");
   }catch(LaunchBusyException){
     if(current())End("此前的默认浏览器查询仍未返回，请稍后重试");
   }catch(Exception){
     if(current())End("无法启动默认浏览器，请检查 Windows 默认应用设置");
   }
 }
}
