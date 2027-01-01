using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Text.RegularExpressions;

partial class Dive {
 static bool DocumentAddress(AutomationElement document,string expected){
   try{
     if(document==null||document.Current.IsOffscreen||document.Current.IsPassword)return false;
     var raw=document.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string;
     return !String.IsNullOrEmpty(expected)&&SourceLink.PublicLink(raw)==expected;
   }catch(Exception){return false;}
 }
 static bool PublicOverlap(Item item,string excerpt){
   if(item==null||!item.documentText||String.IsNullOrEmpty(excerpt))return false;
   string label=item.originalName??item.name;
   if(String.IsNullOrWhiteSpace(label)||label.Length>800||PrivateText(label))return false;
   var key=Regex.Replace(label.Trim(),@"\s+"," ");
   return key.Length>=2&&excerpt.IndexOf(key,StringComparison.Ordinal)>=0;
 }
 static async Task ReobserveAfterFailure(PageRead read,Observation before,string tool){
   if(!read.Valid()||!before.Current()||read.sourceStamp!=browserHost.inputStamp()||
      agentTask==null||agentTask.Exhausted||HostStopPending){End("来源核对期间任务变化，已停止");return;}
   agentTask.ResumeObservation(activeLookup);
   Receipt(tool,"unconfirmed");
   HandoffTrace.Mark(tool=="sources"?"sources-unavailable":"link-unavailable");
   CancelModelDeadline();requestedWindows=null;modelView=null;
   int ticket=++seq;
   try{await SendObservation(ticket,before,new PageRead(),ObservationCause.refresh);}
   catch(Exception){if(ticket==seq)End("无法重新核对原页面");}
 }
 // An effect must be observed against its original task, not against
 // whatever application happens to be foreground after dispatch.
 static async Task ObserveLinkEffect(PageRead prior,string excerpt){
   var lookup=publicRead;var owner=agentTask;var host=browserHost;
   var original=launchPage;
   if(lookup==null||owner==null||owner.Exhausted||prior!=modelRead||!prior.Valid(false)||
      original==null||HostStopPending){if(prior==modelRead)End("任务已变化，未读取目标");return;}
   string url=DisplaySource(prior.confirmedLinks,1);
   if(url==null){End("目标已失效");return;}
   CancelModelDeadline();requestedWindows=null;modelView=null;pausedView=null;
   int ticket=++seq;
   var read=new PageRead(prior.sourceStamp);
   bool empty=false;
   lookup.observedUrl=url;lookup.publicExcerpt=excerpt;
   Receipt("openLink","dispatched");
   HandoffTrace.Mark("effect-dispatched");
   ExecutionTrail.Record("观察操作结果");status.Text="正在核对目标页面…";
   Func<bool> owns=()=>ticket==seq&&busy&&!paused&&owner==agentTask&&host==browserHost&&
     lookup==publicRead&&lookup==activeLookup&&lookup.observedUrl==url&&!HostStopPending&&
     read.DocumentOnly()&&read.Valid(false)&&CanCommit(ticket)&&host.inputStamp()==prior.sourceStamp;
   var clock=System.Diagnostics.Stopwatch.StartNew();
   try{
     for(int probe=0;probe<38&&owns()&&clock.ElapsedMilliseconds<7500;probe++){
       await host.delay(200);
       if(!owns())break;
       var window=host.front();
       if(window==null||window.handle!=original.handle||window.process!=original.process)break;
       var snapshot=new Observation();
       if(!SameWindow(window,snapshot.Binding())||!owns())continue;
       var scan=appHost.inspect(target,pid,0);
       if(!await ProviderReady(scan,Math.Max(1,7500-(int)clock.ElapsedMilliseconds))||!owns())break;
       var found=await scan;
       empty=false;
       if(!snapshot.Current()||!owns()||found==null||found.unstable)continue;
       if(ResultRows(found).Length==0){empty=true;continue;}
       if(found.controls.Any(x=>!PublicOverlap(x,excerpt)))break;
       if(!owns())break;
       launchPage=reviewedSearchWindow=CopyWindow(window);
       shared.Clear();shared.Add(CopyWindow(window));
       owner.ResumeObservation(lookup);
       Receipt("openLink","bound");reloads=0;
       HandoffTrace.Mark("effect-bound");
       view=found;
       // The source URL, visible content and preflight excerpt agree.
       // This is no longer a search page. The previous PageRead captured
       // the old title, so bind a fresh permit to the new observation.
       var proof=new PageRead(prior.sourceStamp);
       if(!snapshot.Current()||!proof.DocumentOnly()||!proof.Valid(false)||HostStopPending||
          owner!=agentTask||lookup!=activeLookup||lookup.observedUrl!=url){
         End("原文核对范围已变化，未发送");return;
       }
       requestedWindows=new SwitchTargets{planning=true};
       modelView=snapshot;proof.evidenceOnly=true;proof.boundOriginal=true;
       var boundPermit=new HostPage(proof);
       var boundPayload=new{seq,task,model=opt.model,answerOnly=true,reviewedSource=true,lookupBinding="objective",
         agent=owner.Frame("read"),calendarDate=lookup.calendarDate,searchGoal=lookup.objective,searchTerm=lookup.query,
         bindings=owner.Details(lookup.objective),controls=new object[0],
         approvedSources=new{publicLookup=true,route=prior.routeKey,urls=new[]{url},publicExcerpt=excerpt,boundOriginal=true}};
       HandoffTrace.Mark("original-bound-review");
       await SendHostPage(json.Serialize(boundPayload),ticket,boundPermit);
       StartModelDeadline(ticket,read:proof);
       return;
     }
     if(empty&&owns()&&!owner.Exhausted){
       // No document identity: only the already fetched anonymous excerpt
       // may be used. Never share the new window title, UI tree or pixels.
       var frame=new Observation();
       if(frame.Current()&&owns()){
         Receipt("openLink","unconfirmed");
         HandoffTrace.Mark("effect-public-only");
         ExecutionTrail.Record("仅核对已获取的公开资料");
         requestedWindows=new SwitchTargets{planning=true};
         modelView=frame;read.evidenceOnly=true;
         var permission=new HostPage(read);
         var payload=new{seq,task,model=opt.model,answerOnly=true,reviewedSource=true,lookupBinding="objective",
           agent=owner.Frame("read"),calendarDate=lookup.calendarDate,searchGoal=lookup.objective,searchTerm=lookup.query,
           bindings=owner.Details(lookup.objective),controls=new object[0],
           approvedSources=new{publicLookup=true,route=prior.routeKey,urls=new[]{url},publicExcerpt=excerpt}};
         await SendHostPage(json.Serialize(payload),ticket,permission);
         StartModelDeadline(ticket,read:read);return;
       }
     }
     if(ticket==seq&&busy&&!paused){
       HandoffTrace.Mark("effect-unconfirmed");
       End("已请求打开链接，未能核实目标页面，未读取其他窗口。");
     }
   }catch(Exception){if(ticket==seq&&busy&&!paused)End("无法核对操作结果，未继续执行");}
 }
 static string[] ResultRows(View page){
   if(page==null||page.unstable||page.controls==null)return new string[0];
   return page.controls.Where(x=>x.documentText&&(x.kind=="Text"||x.kind=="Hyperlink")&&
     !String.IsNullOrWhiteSpace(x.name)).Take(32).Select(x=>x.kind+" "+x.name).ToArray();
 }
 static bool ResultReady(string[] before,string[] now){
   return now.Length>0&&before.SequenceEqual(now)&&
     (now.Any(s=>s.StartsWith("Hyperlink "))||now.Count(s=>s.StartsWith("Text "))>=2);
 }
 static async Task<View> SettleResult(int ticket,View first,Observation snapshot,PageRead read){
   var owner=appHost;var lookup=publicRead;
   Func<bool> current=()=>ticket==seq&&busy&&!paused&&owner==appHost&&lookup!=null&&
     lookup==publicRead&&read.DocumentOnly()&&read.Valid()&&snapshot.Current();
   var timer=System.Diagnostics.Stopwatch.StartNew();
   var before=ResultRows(first);
   HandoffTrace.Mark("results-settling");status.Text="正在等待结果内容稳定…";
   for(int attempt=0;attempt<6&&current();attempt++){
     await Task.Delay(attempt==0?420:320);
     if(!current())return null;
     var remaining=5500-(int)timer.ElapsedMilliseconds;
     if(remaining<=0)break;
     var scan=owner.inspect(target,pid,0);
     if(!await ProviderReady(scan,remaining)||!current())return null;
     var page=await scan;
     var now=ResultRows(page);
     if(ResultReady(before,now)&&current()){
       HandoffTrace.Mark("results-ready");status.Text="正在核对页面依据…";return page;
     }
     before=now;
   }
   HandoffTrace.Mark("results-not-ready");return null;
 }
 internal sealed class SourceLink {
   internal int id;
   internal string url;
   internal string Rejection(){
     if(PublicLink(url)!=url||String.IsNullOrEmpty(url))return "format";
     var u=new Uri(url);
     if(Regex.IsMatch(u.Host,@"\.(local|localhost|internal|lan|home|arpa|onion)$",RegexOptions.IgnoreCase))return "local";
     if(Regex.IsMatch(url,@"(?:^|[./_-])(?:accounts?|session|profile|settings|admin|invite|verify|payment|checkout|orders?|users?|members?|customers?|private|billing|inbox|download|upload|redirect|out|share|signin|signout|cart|subscribe|purchase|pay|send|join|edit|create)(?:[./_-]|$)|\.(?:exe|msi|zip|bat|cmd|ps1|scr|js|vbs|lnk|iso|dmg|apk|docm|xlsm)$",RegexOptions.IgnoreCase))return "restricted";
     // Only normalize a static document basename for classification.
     // Keep the actual address intact for target binding and revalidation.
     var classified=Regex.Replace(Uri.UnescapeDataString(url),@"/[1-9][0-9]{6,8}(?=\.s?html?$)","/document",RegexOptions.IgnoreCase);
     if(PrivateText(classified))return "sensitive";
     return null;
   }
   internal bool Automatic(){
     return Rejection()==null;
   }
   internal static string PublicLink(string raw){
     Uri uri;
     // Decode only canonical non-ASCII path letters. No escaped ASCII,
     // authority changes, traversal, parameters, fragments or double encoding.
     if(String.IsNullOrEmpty(raw)||raw.Length>360||
        !Regex.IsMatch(raw,@"\Ahttps://[A-Za-z0-9.-]+(?:/(?:[\p{L}\p{M}0-9._~/-]|%[89A-Fa-f][0-9A-Fa-f])*)?\z"))return null;
     string decoded=Uri.UnescapeDataString(raw);
     if(!Regex.IsMatch(decoded,@"\Ahttps://[A-Za-z0-9.-]+(?:/[\p{L}\p{M}0-9._~/-]*)?\z")||
        decoded.Normalize(System.Text.NormalizationForm.FormKC)!=decoded||
        Regex.IsMatch(decoded,@"(?:^|/)\.{1,2}(?:/|$)")||SensitiveField(decoded)||
        Regex.IsMatch(decoded,@"登录|注销|删除|支付|下单|订阅|退订|授权|下载|上传|转账|重置|激活|验证|邀请|私信|设置|账户|个人中心")||
        !Uri.TryCreate(raw,UriKind.Absolute,out uri)||uri.HostNameType!=UriHostNameType.Dns||
        !uri.Host.Contains(".")||uri.Host.EndsWith(".")||raw.Contains("..")||SensitiveField(raw)||
        Regex.IsMatch(raw,@"(?:^|/)(?:logout|unsubscribe|delete|remove|reset|activate|confirm|auth|login|token)(?:[./_-]|$)",RegexOptions.IgnoreCase))return null;
     return uri.AbsoluteUri.Length<=360?uri.AbsoluteUri:null;
   }
   internal static SourceLink[] ScanLinks(System.Collections.IEnumerable raw){
     var reasons=new System.Collections.Generic.HashSet<string>();
     var links=raw.Cast<Item>().Select(x=>{
       try{
         var e=x.element;
         if(e==null||e.Current.IsPassword||e.Current.IsOffscreen||e.Current.ControlType!=ControlType.Hyperlink||
            e.Current.Name!=(x.originalName??x.name)||e.Current.BoundingRectangle!=x.rect)return null;
         var address=e.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string;
         var url=PublicLink(address);
         if(url==null)reasons.Add(address==null?"anchor-unavailable":"anchor-"+(address.StartsWith("http://",StringComparison.OrdinalIgnoreCase)?"insecure":address.Contains("?")?"parameters":address.Contains("%")?"encoding":address.Contains("#")?"fragment":"format"));
         if(url!=null)return new SourceLink{id=x.id,url=url};
       }catch(Exception){}
       return null;
     }).Where(x=>x!=null).ToArray();
     foreach(var reason in reasons)HandoffTrace.Mark(reason);
     return links;
   }
 }
 static async Task<SourceLink[]> VisibleLinks(View page){
   var items=page.controls.Where(x=>x.kind=="Hyperlink"&&x.element!=null&&page.area.IntersectsWith(x.rect)).Take(24).ToArray();
   if(items.Length<1)return new SourceLink[0];
   var work=WindowRead(target,()=>SourceLink.ScanLinks(items));
   return await ProviderReady(work,1800)?await work:new SourceLink[0];
 }
 static SourceLink[] ChooseSources(SourceLink[] links,int[] ids){
   if(links==null||ids==null||ids.Length<1||ids.Length>3||ids.Distinct().Count()!=ids.Length)return null;
   var chosen=ids.Select(i=>links.SingleOrDefault(x=>x.id==i)).ToArray();
   if(chosen.Any(x=>x==null)||chosen.Select(x=>new Uri(x.url).Host).Distinct().Count()!=ids.Length)return null;
   return chosen;
 }
 // A model can only refer to a position in the batch rechecked on this
 // exact page. Never pass model text, search snippets or arbitrary URLs.
 static string DisplaySource(SourceLink[] batch,int ordinal){
   if(batch==null||ordinal<1||ordinal>batch.Length)return null;
   var link=batch[ordinal-1];
   if(link==null||!link.Automatic()||SourceLink.PublicLink(link.url)!=link.url||
      Regex.IsMatch(link.url,@"(?:^|/)(?:download|upload|redirect|out|share|signin|signout|orders?|cart|subscribe|purchase|pay|send|join|edit|create)(?:[./_-]|$)|\.(?:exe|msi|zip|bat|cmd|ps1|scr|js|vbs|lnk|iso|dmg|apk|docm|xlsm)$",RegexOptions.IgnoreCase))return null;
   return link.url;
 }
 static bool PresentOriginal(PageRead receipt,int ordinal,Observation snapshot){
   string url=DisplaySource(receipt.confirmedLinks,ordinal);
   if(url==null||publicRead==null||!browserHost.settleSearch||!receipt.DocumentOnly()||
      !receipt.Valid(false)||HostStopPending||!snapshot.Current()||pinned||!busy||paused)return false;
   var path=publicRead.verifiedBrowser;
   var w=snapshot.Binding();
   if(w==null||!AddressSearch.Supported(path)||!String.Equals(ProcessImage(w.process),path,StringComparison.OrdinalIgnoreCase)||
      GetForegroundWindow()!=w.handle||!SameWindow(w,WindowIdentity(w.handle))||!CanCommit(seq)||
      MousePressed()||receipt.sourceStamp!=browserHost.inputStamp()||HostStopPending)return false;
   receipt.openOnly=false;
   try{
     return browserHost.start(new System.Diagnostics.ProcessStartInfo(path,"\""+url+"\""){
       UseShellExecute=false,WorkingDirectory=System.IO.Path.GetDirectoryName(path)});
   }catch(Exception){return false;}
 }
 static void OfferSources(Reply a,PageRead read,Observation snapshot){
   if(!a.fromModel||snapshot==null||read==null||!read.Valid(false)||!answerOnly||agentTask==null||
      !agentTask.CanConsult(activeLookup)||pinned||activeLookup==null||launchQuestion!=task||task!=activeLookup.question||
      !Regex.IsMatch(a.carryRoute??"",@"\A[a-f0-9-]{36}\z")||pending!=null){End("无法核对来源范围，未打开链接");return;}
   var selected=ChooseSources(read.links,a.sourceIds);
   if(a.action=="openLink"&&(selected==null||selected.Length!=1||publicRead==null||publicRead!=activeLookup||
      !browserHost.settleSearch||activeLookup.continueTask||!read.DocumentOnly()||DisplaySource(selected,1)==null)){End("链接超出当前授权范围");return;}
   if(selected==null){End("未找到不同来源的有效链接");return;}
   string prompt="后台打开以下公开网页，将正文节选交给当前模型交叉核对。不使用登录状态，不跳转。60 秒内确认。\n"+String.Join("\n",selected.Select(x=>x.url));
   int start=Environment.TickCount;
   a.sourceLinks=read.links;
   Func<bool> live=()=>unchecked((uint)(Environment.TickCount-start))<60000&&read.Valid(false)&&read.command==task&&snapshot.Current();
   pending=a;
   if(publicRead!=null&&publicRead==activeLookup&&PublicLookup(publicRead,true)&&read.Valid()&&
      selected.All(x=>x.Automatic())){
     a.validSources=()=>live()&&read.Valid()&&pending==a&&publicRead==activeLookup&&PublicLookup(publicRead,true);
     status.Text="正在核对公开来源…";Panel("controls",false);
     ExecutionTrail.Record("核对公开来源");HandoffTrace.Mark("public-sources");
     ReadPublicSources(a);return;
   }
   if(publicRead!=null){HandoffTrace.Mark("public-source-invalid");End("来源核对条件已改变，未打开网页");return;}
   a.validSources=()=>live()&&Shown("controls")&&status.Text==prompt&&Object.Equals(Btn("approve").Content,"确认核验");
   status.Text=prompt;Btn("approve").Content="确认核验";Panel("controls",true);
   ExecutionTrail.Record("等待确认来源");
 }
 static async void ReadPublicSources(Reply a){await ConfirmSources(a,true);}
 static async Task ConfirmSources(Reply a,bool automatic=false){
   int ticket=seq;
   try{
     if(a.validSources==null||!a.validSources()||!CanCommit(ticket)){End("来源确认已失效，未打开网页");return;}
     var stamp=browserHost.inputStamp();
     var selected=ChooseSources(a.sourceLinks,a.sourceIds);
     var fresh=ChooseSources(await appHost.links(view),a.sourceIds);
     if(ticket!=seq||pending!=a||paused||!busy)return;
     if(automatic&&(publicRead!=activeLookup||!PublicLookup(publicRead,true))||fresh==null||selected==null||!selected.Select(x=>x.url).SequenceEqual(fresh.Select(x=>x.url))||
        !a.validSources()||!CanCommit(ticket)||(!automatic&&stamp!=browserHost.inputStamp())||!LaunchPageCurrent()){
       if(ticket==seq)End("来源、输入或窗口已改变，未打开网页");return;
     }
     if(ticket!=seq||pending!=a||!busy||paused)return;
     if(agentTask==null||!agentTask.CommitSources(activeLookup,selected)){
       End("来源已核对或当前任务已变化，未重复打开");return;
     }
     pending=null;Panel("controls",false);
     status.Text="正在读取公开来源并核对原文…";HandoffTrace.Mark("sources-approved");
     ticket=++seq;var scope=new PageRead(stamp);
     if(automatic){
       scope.confirmedLinks=selected;scope.sourceStamp=stamp;
       scope.openOnly=a.action=="openLink";scope.routeKey=a.carryRoute;
     }
     await SendObservation(ticket,a.observed,scope,ObservationCause.handoff,false,
       new{route=a.carryRoute,publicLookup=automatic,openOnly=scope.openOnly,
         hasAlternatives=automatic&&a.sourceLinks.Any(x=>x.Automatic()&&!selected.Any(y=>x.url==y.url)),urls=selected.Select(x=>x.url).ToArray()});
   }catch(Exception){if(seq==ticket)End("无法核对公开来源，已停止");}
 }
}

