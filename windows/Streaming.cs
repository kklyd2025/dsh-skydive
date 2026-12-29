using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

partial class Dive {
 static Shared spokenWindow;
 static IntPtr switchOrigin;
 static bool followingSpeech;
 static volatile int speechEpoch;
 static string clauseInFlight;
 static readonly List<string> spoken=new List<string>();
 static string latestPartial="";
 static bool provisionalCaption;
 // Keep the final transcript behind the native action until its outcome is known.
 static volatile bool speechActing;
 // A provider may still be resolving a pattern while the decoder revises
 // the clause. Only the last atomic dispatch check can authorize a send.
 sealed class SpokenNavigation {
   readonly string[] expected;
   internal readonly NavigationCall call=new NavigationCall();
   internal bool withdrawn;
   internal volatile bool revised;
   internal SpokenNavigation(string clause){
     expected=spoken.Concat(new[]{clause}).ToArray();
   }
   internal void Update(string text,bool final){
     if(withdrawn)return;
     var parts=final?Clauses(text):StreamingClauses(text);
     if(parts.Take(expected.Length).SequenceEqual(expected)&&(final||parts.Length>expected.Length)&&
        !DeferredSpeechIntent(text,expected[expected.Length-1],parts))return;
     revised=true;
     if(!call.Cancel())withdrawn=true;
   }
 }
 static SpokenNavigation spokenNavigation;
 // A pending switch owns both the original foreground and the named
 // destination until focus settles. A third window invalidates the handoff.
 sealed class SpokenFocus {
   readonly IntPtr before,source;
   readonly int sourcePid;
   readonly Shared destination;
   bool seen,interrupted;
   internal SpokenFocus(IntPtr origin,Shared wanted){
     before=origin;destination=CopyWindow(wanted);source=target;sourcePid=pid;
   }
   internal bool Accepts(IntPtr active){
     if(interrupted)return false;
     if(active==destination.handle)seen=true;
     interrupted=active!=destination.handle&&(seen||active!=before&&active!=IntPtr.Zero);
     return !interrupted;
   }
   internal bool Captured(SpeechWindow window){
     return window==null||window.Matches(source,sourcePid)||window.Matches(destination.handle,destination.process)||
       window.Matches(IntPtr.Zero,0);
   }
   internal async Task<FocusResult> Settle(Func<IntPtr> front,Func<bool> current,Func<long> elapsed,Func<int,Task> delay){
     var probe=new FocusProbe(before,destination.handle);
     long start=elapsed();
     for(;;){
       if(!current()||elapsed()>speechLimitMs)return FocusResult.Interrupted;
       var active=front();
       if(!Accepts(active))return FocusResult.Interrupted;
       var outcome=probe.Observe(active,elapsed()-start,320);
       if(outcome!=FocusResult.Waiting)return outcome;
       await delay(40);
     }
   }
 }
 static SpokenFocus spokenFocus;
 // Once the switch settles, a later clause belongs to this document.
 // The audio producer reuses a SpeechWindow only while focus is stable.
 // Permit its first sample to catch up with the switch, then require
 // the same object so leaving and returning cannot revive a reference.
 sealed class SpokenDestination {
   readonly Shared expected;
   readonly bool fixedScope=pinned;
   readonly int request=requestGeneration,ticket=seq;
   SpeechWindow sample;
   bool lost;
   internal SpokenDestination(Shared window,SpeechWindow first){
     expected=CopyWindow(window);sample=first;
   }
   bool Bound(){
     return request==requestGeneration&&ticket==seq&&fixedScope==pinned&&target==expected.handle&&
       pid==expected.process&&SameWindow(expected,spokenWindow);
   }
   bool AtDestination(SpeechWindow w){return w!=null&&w.Matches(expected.handle,expected.process);}
   internal bool Observe(SpeechWindow latest){
     lock(this){
       if(lost)return false;
       if(!Bound())lost=true;
       else if(!fixedScope&&sample!=latest){
         if(AtDestination(sample)||!AtDestination(latest))lost=true;
         else sample=latest;
       }
       return !lost;
     }
   }
   internal bool Current(Func<SpeechWindow> latest,Func<IntPtr,Shared> identity){
     if(!Observe(latest()))return false;
     if(!SameWindow(expected,identity(expected.handle))){
       lock(this)lost=true;
       return false;
     }
     return Observe(latest());
   }
 }
 static SpokenDestination spokenDestination;
 static SpeechWindow LatestSpokenWindow(){
   var source=listener;
   return source==null?null:source.LatestWindow;
 }
 static bool CurrentSpeechDestination(){
   var destination=spokenDestination;
   return destination==null||destination.Current(LatestSpokenWindow,TrailIdentity)&&destination==spokenDestination;
 }
 static bool waitSpeechFinal;
 static string queuedFinal;
 static bool queuedCorrection;
 // A failure on the capture thread invalidates speech work immediately,
 // before its dispatcher callback can remove the listener and the preview.
 struct SpeechSource {
   readonly Offline engine;
   readonly int revision,backlog,edits,received,request;
   readonly bool delayed,fixedScope;
   public SpeechSource(Offline source,int? tick=null){
     engine=source;
     received=tick??Environment.TickCount;
     edits=inputChanges;
     request=requestGeneration;fixedScope=pinned;
     revision=source==null?0:source.Revision;
     backlog=source==null?0:source.BacklogEpoch;
     delayed=source!=null&&source.CatchingUp;
   }
   public bool SameSegment {get{
     return inputChanges==edits&&listener==engine&&(engine==null||engine.CurrentTranscript(revision));
   }}
   public bool Current {get{
     return !delayed&&SameSegment&&(engine==null||!engine.CatchingUp&&engine.BacklogEpoch==backlog);
   }}
   // A final or partial waiting behind an earlier native action has its
   // own queue delay. Do not give it a new timestamp on each handoff.
   internal bool ReadyToDeliver(int now){return Current&&!Offline.Late(received,now);}
   internal bool ScanCurrent{get{return request==requestGeneration&&fixedScope==pinned&&Current;}}
 }
 static SpeechSource queuedSource,partialSource;
 static Task<View> speechScan;
 static bool scanningScroll;
 static int scanToken,scanProcess,scanStarted;
 static IntPtr scanWindow;
 static SpeechSource scanSource;
 const int speechScanMs=2800;
 static volatile int scanVersion;
 static void DropSpeechScan(){scanVersion++;speechScan=null;scanSource=default(SpeechSource);}
 // WindowRead can sit behind other work on the pool. A discarded partial
 // must not start a native traversal after a correction or capture reset.
 // New words using the same scan do not renew its original deadline.
 struct SpeechRead {
   readonly int version,ticket,process,started;
   readonly IntPtr window;
   readonly SpeechSource source;
   internal SpeechRead(SpeechSource origin,int now){
     source=origin;started=now;ticket=seq;window=target;process=pid;version=++scanVersion;
   }
   internal bool Current(int now){
     return version==scanVersion&&ticket==seq&&window==target&&process==pid&&
       unchecked((uint)(now-started))<speechScanMs&&source.ScanCurrent;
   }
   // Time waiting for a worker counts as delivery delay. Once the
   // provider starts, retain its independent scan deadline.
   internal bool CanStart(int now){return Current(now)&&source.ReadyToDeliver(now);}
   internal View Read(Func<View> inspect){
     if(!CanStart(Environment.TickCount))throw new OperationCanceledException();
     var result=inspect();
     if(!Current(Environment.TickCount))throw new OperationCanceledException();
     return result;
   }
 }
 static bool ReusableScan(IntPtr window,int process,bool scroll,int now){
   return speechScan!=null&&!speechScan.IsFaulted&&!speechScan.IsCanceled&&
     scanningScroll==scroll&&scanToken==seq&&scanWindow==window&&scanProcess==process&&
     scanSource.ScanCurrent&&unchecked((uint)(now-scanStarted))<speechScanMs;
 }
 static readonly char[] normalEdges="。，？！、“”".ToCharArray();
 static readonly char[] clauseEdges="。，？！、".ToCharArray();
 static readonly string[] clausePrefixes={"请帮我","麻烦你","帮我","请","先"};
 static string Normal(string s){return (s??"").Replace(" ","").Trim(normalEdges);}
 static string FirstClause(string s){
   var split=ClauseBreaks(s).FirstOrDefault();
   return ClauseCommand(split==null?s:s.Substring(0,split.Item1));
 }
 static string ClauseCommand(string s){
   // A quote around the command is literal speech. A quote around only
   // its destination belongs to the title and must survive until parsing.
   var part=(s??"").Replace(" ","").Trim(clauseEdges);
   foreach(var prefix in clausePrefixes)if(part.StartsWith(prefix))part=part.Substring(prefix.Length);
   return part;
 }
 static void ResetSpeechState(){
   if(spokenNavigation!=null)spokenNavigation.call.Cancel();
   spokenNavigation=null;spokenFocus=null;spokenDestination=null;waitSpeechFinal=false;
   ForgetHeard();
   speechLead=null;
   provisionalCaption=false;
   queuedSource=partialSource=default(SpeechSource);queuedCorrection=false;
   spokenWindow=null;followingSpeech=false;speechEpoch++;speechActing=false;queuedFinal=null;clauseInFlight=null;DropSpeechScan();spoken.Clear();latestPartial="";
 }
 static void CancelSpeech(){
   ResetSpeechState();ClearMarkers();
   if(bar!=null)Panel("live",false);
 }
 static bool Selected(Item x){
   object p;
   return x.element!=null&&x.element.TryGetCurrentPattern(SelectionItemPattern.Pattern,out p)&&((SelectionItemPattern)p).Current.IsSelected;
 }
 // UI Automation roles are provider supplied. A tab can be an action.
 static bool AutomaticTabLabel(Item item){
   if(String.IsNullOrEmpty(item.name)||(item.originalName??item.name)!=item.name)return false;
   string key;
   try{key=item.name.Normalize(System.Text.NormalizationForm.FormKC);}
   catch(ArgumentException){return false;}
   key=System.Text.RegularExpressions.Regex.Replace(key,@"[\s\p{C}\p{P}\p{S}\p{M}]","");
   return key.Length>=2&&!System.Text.RegularExpressions.Regex.IsMatch(key,
     @"发放|发送|提交|删除|移除|清空|付款|支付|购买|下单|转账|授权|允许|确认|同意|分享|发布|上传|下载|保存|安装|执行|运行|退出|注销|关机|重启|發送|刪除|轉帳|購買|確認|發佈|send|submit|delete|remove|erase|clear|pay|purchase|checkout|buy|transfer|authorize|allow|confirm|approve|share|publish|upload|download|save|install|execute|^run$|logout|shutdown|restart",
     System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant);
 }
 static Reply Navigation(string clause,List<Item> options){
   if(RefersToMark(clause))return null;
   foreach(string prefix in new[]{"切换到","打开","选择","点击","切到","进入"}){
     if(!clause.StartsWith(prefix))continue;
     var label=clause.Substring(prefix.Length);
     if(label.IndexOfAny(windowQuotes)>=0){
       if(!System.Text.RegularExpressions.Regex.IsMatch(label,@"^"+TransferName+@"\z"))return null;
       label=TransferLabel(label);
     }
     if(label.Length<2)return null;
     var match=UniqueNavigationTarget(options,label);
     if(match!=null&&match.kind=="TabItem"&&Normal(match.name)==label&&AutomaticTabLabel(match))
       return new Reply{action="click",id=match.id,message="切换到 "+label};
   }
   return null;
 }
 const int speechLimitMs=3200;
 static string[] StreamingClauses(string text){
   // Recover the Vosk boundary on every partial, including clauses already
   // committed. Leave the final transcript untouched for the prefix check.
   var parts=Clauses(text);
   if(!text.Contains("了后")||text.IndexOfAny(new[]{'“','”','「','」','"'})>=0)return parts;
   var result=new List<string>();
   foreach(var part in parts){
     int cut=part.IndexOf("了后",StringComparison.Ordinal);
     if(cut>=4&&(part.StartsWith("打开")||part.StartsWith("选择")||part.StartsWith("进入"))){
       var next=part.Substring(cut+2);
         bool scroll=IsScroll(next);
         if(scroll||new[]{"请","帮我","看看","再","告诉我","读一下"}.Any(w=>next.StartsWith(w))){
         result.Add(part.Substring(0,cut));
         // A prefix like 请 is evidence of a boundary, not a second action.
           result.Add(scroll?next:"");
         continue;
       }
     }
     result.Add(part);
   }
   return result.ToArray();
 }
 static bool MayCommitPartial(Offline source,int clauses,int completed){
   return clauses>completed+1&&(source==null||!source.RequiresFinalNavigation);
 }
 static bool DeferredSpeechIntent(string text,string clause,string[] parts){
   return HasWindowReturn(parts)||WindowCorrectionHeard(text)||BrowserIntent(clause)||BrowserIntent(text)||
     WebSearch.Possible(text)||DraftQuery.Intent(text)||appHost!=null&&AppQuery.First(text)!=null;
 }
 // Only Navigation, Direct and MarkQuery can consume an ordinary control
 // scan here. Dictation and free-form questions wait for their final.
 static readonly string[] previewVerbs={"切换到","打开","选择","点击","切到","进入","圈出","指向","指出","标出","箭头指向","双击","右键点击"};
 static readonly string[] warmDirections={"向","往","向上","向下","往上","往下","往下滚动","往上滚动"};
 static bool PreviewControls(string clause){
   foreach(string verb in previewVerbs)if(clause.StartsWith(verb,StringComparison.Ordinal))return true;
   return MarkQuery.Parse(clause)!=null;
 }
 static void AbandonPartial(){
   speechEpoch++;clauseInFlight=null;DropSpeechScan();
 }
 static async void Partial(string text,SpeechSource source,string[] prepared=null){
   if(!source.ReadyToDeliver(Environment.TickCount)||!bar.IsVisible||input.Text.Length>0)return;
   Caption(text);
   latestPartial=text;partialSource=source;
   SyncDisplay();
   if(speechActing||waitSpeechFinal)return;
   var parts=prepared??StreamingClauses(text);
   if(parts.Length<=spoken.Count||parts[spoken.Count].Length==0||!parts.Take(spoken.Count).SequenceEqual(spoken)){AbandonPartial();return;}
   string clause=parts[spoken.Count];
   if(DeferredSpeechIntent(text,clause,parts)){
     AbandonPartial();return;
   }
   // A tab can literally be named "第二个". Only the final command can
   // resolve a reference against a fresh snapshot of the marked controls.
   if(RefersToMark(SpokenReference(clause))){AbandonPartial();return;}
   // A separator in a Plus partial is provisional. We may warm providers
   // and mark a candidate, but only the scored final can navigate.
   bool boundary=MayCommitPartial(listener,parts.Length,spoken.Count);
   var label=WindowLabel(clause);
   if(label.Length>0){
     if(speechScan!=null)AbandonPartial();
     // A spoken title can still grow. Only act once the next clause has begun.
     if(!Check("auto")||!boundary){
       if(clauseInFlight!=null){speechEpoch++;clauseInFlight=null;}
       return;
     }
     if(clauseInFlight==clause)return;
     if(chainCheck)Record("chain scheduling switch");
     clauseInFlight=clause;
     var switchEpoch=++speechEpoch;var switchSeq=seq;var before=LastInput();
     Func<bool> currentSwitch=()=>switchEpoch==speechEpoch&&switchSeq==seq&&source.Current;
     try{
       await Task.Delay(Math.Max(220,ActionFlight+15));
       if(!currentSwitch()||!bar.IsVisible||input.Text.Length!=0||!Check("auto"))return;
       if(before!=LastInput()||MousePressed()){
         if(chainCheck)Record("chain switch interrupted by input");
         status.Text="检测到输入，等待完整指令";return;
       }
       if(!CurrentSpeechDestination()||!SpeechTargetMatches()){if(chainCheck)Record("chain switch lost focus");return;}
       var w=FindWindow(label);
       if(w==null||!ValidWindow(w)||chainCheck&&w.handle!=chainTarget){
         if(chainCheck)Record("chain destination unavailable");
         return;
       }
       var origin=GetForegroundWindow();
       if(origin==IntPtr.Zero||!currentSwitch()||before!=LastInput()||MousePressed()||
          focusProvider.CurrentCount==0||!CanCommit(switchSeq)||!CurrentSpeechDestination()||
          !SpeechTargetMatches()||origin!=GetForegroundWindow()||!currentSwitch())return;
       var switching=spokenNavigation=new SpokenNavigation(clause);
       var handoff=spokenFocus=new SpokenFocus(origin,w);
       speechActing=true;
       Func<bool> validSwitch=()=>currentSwitch()&&spokenFocus==handoff&&bar.IsVisible&&input.Text.Length==0&&
         Check("auto")&&before==LastInput()&&!MousePressed()&&CanCommit(switchSeq);
       switching.call.Dispatch();
       var clock=System.Diagnostics.Stopwatch.StartNew();
       bool requested=origin==w.handle||SetForegroundWindow(w.handle);
       Func<Task<FocusResult>> settle=()=>handoff.Settle(GetForegroundWindow,validSwitch,()=>clock.ElapsedMilliseconds,ms=>Task.Delay(ms));
       var outcome=await settle();
       if(outcome==FocusResult.Denied&&!requested&&!pinned&&!switching.revised&&validSwitch()&&
          ValidWindow(w)&&SameWindow(w,FindWindow(label))){
         var result=await RequestFocus(650,()=>currentSwitch()&&!switching.revised&&CanCommit(switchSeq),
           valid=>FocusNamedWindow(w,origin,before,valid));
         if(!result.HasValue)throw new TimeoutException();
         outcome=await settle();
       }
       bool inFront=outcome==FocusResult.Arrived;
       if(outcome==FocusResult.Interrupted||!validSwitch()||!ValidWindow(w)||!SameWindow(w,FindWindow(label))||
          !validSwitch()||GetForegroundWindow()!=(inFront?w.handle:origin))throw new OperationCanceledException();
       var captured=LatestSpokenWindow();
       if(!pinned&&!handoff.Captured(captured))throw new OperationCanceledException();
       ClearMarkers();
       if(!validSwitch())throw new OperationCanceledException();
       switchOrigin=origin;
       spokenWindow=w;
       target=w.handle;pid=w.process;
       spokenDestination=new SpokenDestination(w,captured);
       if(!pinned)shared.Clear();
       if(!shared.Any(i=>i.handle==w.handle&&i.process==w.process))shared.Add(w);
       indicated=null;view=null;DropSpeechScan();
       if(inFront)RememberHandle(target);
       if(!pinned)last="";
       spoken.Add(clause);clauseInFlight=null;
       if(chainCheck)Record("chain switch done "+clause+" foreground="+inFront+" pinned="+pinned);
       status.Text=(inFront?"已切换到 ":"后台定位到 ")+label+" · 正在听";
       CompleteSpeechAction();
     }catch(Exception ex){
       if(chainCheck)Record("chain switch failed "+ex.Message);
       if(switchEpoch!=speechEpoch)return;
       if(spokenFocus!=null){
         if(listener!=null)listener.Interrupt(true);
         CancelSpeech();
         End("切换请求可能已发出，未能核对窗口，已停止后续操作。");
       }else status.Text="等待完整窗口名称";
     }
     return;
   }
   if(target==IntPtr.Zero||chainCheck&&target!=chainTarget||!source.ScanCurrent){AbandonPartial();return;}
   var key=clause+(boundary?"。":"");
   if(clauseInFlight==key)return;
   bool scrolling=IsScroll(clause);
   // A directional prefix only prefetches providers. Never send a scroll
   // until a complete command and the following clause have been heard.
   bool warmScroll=!boundary&&warmDirections.Contains(clause);
   bool findScroll=scrolling||warmScroll;
   if(!findScroll&&!PreviewControls(clause)){AbandonPartial();return;}
   clauseInFlight=key;
   var epoch=++speechEpoch;int token=seq;
   var handle=target;int process=pid;
   var stamp=LastInput();
   if(!ReusableScan(handle,process,findScroll,Environment.TickCount)){
     scanningScroll=findScroll;scanToken=token;scanProcess=process;scanWindow=handle;
     scanSource=source;scanStarted=Environment.TickCount;
     var permit=new SpeechRead(source,scanStarted);
     if(scrollTest!=IntPtr.Zero)Record("scroll scan start "+clause);
     speechScan=WindowRead(handle,()=>permit.Read(()=>findScroll?ScrollView(handle,process):
       new View{area=Bounds(handle),controls=Scan(handle,process,false,true)}));
     // A partial may be abandoned before any caller awaits its result.
     ObserveLateProvider(speechScan);
   }
   if(warmScroll)return;
   var work=speechScan;
   try{
     // Once the next clause is known the cursor flight also provides the
     // stabilization interval. Avoid creating a second, one-frame overlay.
     if(!boundary)await Task.Delay(180);
     if(epoch!=speechEpoch||token!=seq||!source.Current)return;
     uint age=unchecked((uint)(Environment.TickCount-scanStarted));
     if(work!=speechScan||age>=speechScanMs||!await ProviderReady(work,speechScanMs-(int)age)||
        work!=speechScan||!ReusableScan(handle,process,findScroll,Environment.TickCount)){
       if(epoch==speechEpoch&&token==seq){
         clauseInFlight=null;
         if(work==speechScan)DropSpeechScan();
       }
       return;
     }
     var snapshot=await work;
     if(epoch!=speechEpoch||token!=seq||target!=handle||pid!=process||Bounds(handle)!=snapshot.area||!bar.IsVisible||!source.ScanCurrent)return;
     var nav=scrolling?null:Navigation(clause,snapshot.controls);
     var step=scrolling?null:nav??Direct(clause,snapshot.controls,0);
     if(scrollTest!=IntPtr.Zero)Record("scroll scan complete "+clause+" candidates="+snapshot.controls.Count);
     if(scrolling){
       var scroll=snapshot.controls.Count==1?snapshot.controls[0]:null;
       if(epoch!=speechEpoch||token!=seq||scroll==null)return;
       step=new Reply{action="scroll",id=scroll.id,text=clause.Contains("上")?"up":"down"};
     }
     if(step==null)return;
     var x=snapshot.controls[step.id];
     view=snapshot;
     status.Text="正在听 · "+x.name;
     bool button=boundary&&x.kind=="Button"&&SafeNavigation(step,x,clause);
     // Show the candidate immediately, but don't commit an unfinished title.
     if(boundary&&stamp!=LastInput()){status.Text="检测到输入，等待完整指令";return;}
     if(!boundary||(nav==null&&!scrolling&&!button)||!Check("auto")){
       Mark(x.rect,new Reply{action=IsMark(step.action)?step.action:"point"});
       return;
     }
     int flight=ActionFlight;
     ClearMarkers();int travelMs=Fly(x.rect,flight:flight);
     var approach=travel;
     await Task.Delay(SpeechFlightDelay(flight,travelMs,opt.speed));
     if(epoch!=speechEpoch||token!=seq||target!=handle||pid!=process||!bar.IsVisible||input.Text.Length>0||!Check("auto")||!source.ScanCurrent)return;
     var landed=BindLanding(approach,CursorTarget(x.rect));
     if(stamp!=LastInput()||MousePressed()){
       status.Text="检测到输入，等待完整指令";return;
     }
     PulseCursor();
     var fixedTab=nav==null&&!(scrolling&&pinned)?null:pinned?shared.FirstOrDefault(w=>w.handle==handle&&w.process==process):spokenWindow;
     var elapsed=System.Diagnostics.Stopwatch.StartNew();
     Func<bool> current=()=>epoch==speechEpoch&&CanCommit(token)&&pid==process&&elapsed.ElapsedMilliseconds<speechLimitMs&&source.ScanCurrent;
     Func<bool> valid=()=>current()&&target==handle&&stamp==LastInput()&&
       (GetForegroundWindow()==handle||GetForegroundWindow()==hwnd||(fixedTab!=null&&(pinned||GetForegroundWindow()==switchOrigin)&&ValidWindow(fixedTab)))&&current()&&stamp==LastInput();
     if(!valid()||!CurrentSpeechDestination()||!SpeechTargetMatches()||!current())return;
     if(!pinned&&spokenWindow!=null&&GetForegroundWindow()!=handle&&nav==null)return;
     if(scrollTest!=IntPtr.Zero)Record("scroll activating "+clause);
     var attempt=spokenNavigation=new SpokenNavigation(clause);
     speechActing=true;
     try{
       Func<bool> ready=()=>attempt.call.Current()&&valid();
       Action send=()=>{
         if(!landed()||!ready()||Bounds(handle)!=snapshot.area||!CurrentSpeechDestination()||!ready())
           throw new OperationCanceledException();
         attempt.call.Dispatch();
       };
       bool accepted=await attempt.call.Run(()=>{
         if(scrolling){
           var refreshed=ScrollView(handle,process);
           if(!ready()||refreshed.area!=snapshot.area||refreshed.controls.Count!=1||
              refreshed.controls[0].rect!=x.rect||!Automation.Compare(x.element,refreshed.controls[0].element))
             throw new OperationCanceledException();
           return ScrollNative(refreshed.controls[0],step.text,ready,send);
         }
         var fresh=RecheckNavigation(x,handle,process,snapshot.area,ready);
         if(fresh==null)throw new OperationCanceledException();
         if(button)return NativeAction(step,fresh,ready,send);
         SelectTab(fresh,ready,send);
         for(int n=0;n<10;n++){
           if(!ready())throw new OperationCanceledException();
           if(Selected(fresh))return true;
           System.Threading.Thread.Sleep(40);
         }
         throw new Exception("无法核对标签");
       });
       if(!accepted)throw new InvalidOperationException("应用未确认操作");
       if(epoch!=speechEpoch||token!=seq)return;
       if(attempt.withdrawn)throw new OperationCanceledException();
       if(!source.SameSegment){CancelSpeech();return;}
       if(!source.Current)throw new OperationCanceledException();
       if(elapsed.ElapsedMilliseconds>=speechLimitMs)throw new TimeoutException();
       if(scrollTest!=IntPtr.Zero)Record("scroll verified "+clause);
       if(chainCheck)Record("chain action done "+clause);
       spoken.Add(clause);DropSpeechScan();clauseInFlight=null;
       status.Text="已执行 "+clause+" · 正在听";
     }catch(Exception ex){
       if(epoch==speechEpoch){
         if(!source.SameSegment){CancelSpeech();return;}
         if(attempt.withdrawn&&source.Current&&token==seq&&ex is OperationCanceledException)return;
         if(scrollTest!=IntPtr.Zero||chainCheck)Record("speech action stopped "+ex.GetType().Name+" ms="+elapsed.ElapsedMilliseconds);
         if(listener!=null)listener.Interrupt(true);
         CancelSpeech();
         End(elapsed.ElapsedMilliseconds>=speechLimitMs||ex is TimeoutException?
           "等待应用响应超时，已停止后续操作，请核对刚才的结果。":"无法确认刚才的操作，已停止以防重复执行。");
       }
       return;
     }finally{
       if(epoch==speechEpoch){
         if(token!=seq)CancelSpeech();
         else CompleteSpeechAction();
       }
     }
   }catch(Exception){if(epoch==speechEpoch)status.Text="正在听 · 等待完整指令";}
 }
 static int SpeechFlightDelay(int preferred,int actual,int speed){
   return Math.Max(220,(speed==0?Math.Max(preferred,actual):actual)+20);
 }
 static void CompleteSpeechAction(){
   if(spokenNavigation!=null&&(spokenNavigation.withdrawn||spokenNavigation.revised)){
     waitSpeechFinal=true;DropSpeechScan();clauseInFlight=null;ClearMarkers();
     status.Text="听到指令变化，等待完整指令";
   }
   spokenNavigation=null;spokenFocus=null;
   speechActing=false;
   var final=queuedFinal;queuedFinal=null;
   bool corrected=queuedCorrection;queuedCorrection=false;
   var source=queuedSource;queuedSource=default(SpeechSource);
   if(final!=null&&!source.SameSegment){CancelSpeech();return;}
   if(final!=null&&!source.ReadyToDeliver(Environment.TickCount)){
     var completed=String.Join("，",spoken);
     if(listener!=null)listener.Interrupt(true);
     Stop(false);
     status.Text=completed.Length==0?"语音识别延迟，请重新说一遍":
       "已执行"+completed+"。语音识别延迟，请只重说剩余步骤。";
     return;
   }
   if(final!=null){FinishSpeech(final,corrected);return;}
   if(!waitSpeechFinal&&partialSource.ReadyToDeliver(Environment.TickCount)){
     var parts=StreamingClauses(latestPartial);
     if(parts.Length>spoken.Count)Partial(latestPartial,partialSource,parts);
   }
 }
 static void SelectTab(Item x,Func<bool> valid,Action dispatch=null){
   if(!valid())throw new OperationCanceledException();
   object pattern;
   if(x.kind!="TabItem"||x.element==null||!x.element.TryGetCurrentPattern(SelectionItemPattern.Pattern,out pattern))
     throw new Exception("此标签不支持自动切换");
   var c=x.element.Current;
   if(Bounds(target)!=view.area||c.IsPassword||!c.IsEnabled||c.IsOffscreen||c.BoundingRectangle!=x.rect||c.Name!=x.name||
      AutomationElement.FromHandle(target).Current.ProcessId!=pid)throw new Exception("标签已变化，已停止");
   var parent=x.element;
   for(int i=0;i<60&&parent!=null;i++){
     if(parent.Current.NativeWindowHandle==target.ToInt32()){
       if(!valid())throw new OperationCanceledException();
       var tab=(SelectionItemPattern)pattern;
       bool selected=tab.Current.IsSelected;
       if(!valid())throw new OperationCanceledException();
       if(!selected){
         if(dispatch!=null)dispatch();
         tab.Select();
       }
       return;
     }
     parent=TreeWalker.RawViewWalker.GetParent(parent);
   }
   throw new Exception("标签不属于所选窗口");
 }
 static void SpeechEvent(VoiceGate gate,string text,bool final,SpeechRevision syntax=default(SpeechRevision),SpeechControl parsed=default(SpeechControl)){
   var source=new SpeechSource(listener);
   ForgetHeard();
   if(gate.Consume(text,final,parsed)){gate.ApplyStop(final);return;}
   if(busy&&!paused)Pause("听到新的语音指令");
   if(gate.Hold(text,final,parsed)){
     if(waitingLaunch!=null&&waitingLaunch.checking)Pause();
     CancelSpeech();
     if(pageChange!=null)pageChange.Present();
     else if(refreshReview!=null)refreshReview.Present();
     else if(waitingLaunch!=null&&waitingLaunch.NeedsReview)waitingLaunch.ShowQuestion();
     else if(reviewingApp!=null&&reviewingApp.suspended==seq)status.Text=reviewingApp.pausePrompt;
     else if(busy)status.Text="已暂停 · "+ResumeHint;
     return;
   }
   if(gate.changed){
     if(final&&(text=="静音"||text=="关闭麦克风"))CloseMicrophone();
     else gate.RejectWindow(final);
     return;
   }
   bool canRefer=windowNumbers==null&&input.Text.Length==0;
   bool numbered=canRefer&&indicated!=null&&indicated.group!=null;
   var hint=canRefer?NumberHint(text,final):null;
   if(!numbered&&hint!="再点它")hint=null;
   if(hint!=null&&!UsableVoiceHint(hint,indicated,target,pid)){
     Stop(false);End("没有可复用的标记，请重新指出目标。");return;
   }
   if(hint!=null){text="不对改成"+hint;syntax=new SpeechRevision(text);}
   var revision=final?syntax.For(text):null;
   bool corrected=final&&(hint!=null||revision!=null&&(numbered||WindowLabel(FirstClause(revision)).Length>0));
   if(windowNumbers!=null){
     bool changedChoice=WindowCorrectionHeard(text);
     var answer=gate.WindowAnswer(text,final);
     if(answer==null)return;
     if(text=="静音"||text=="关闭麦克风"){CloseMicrophone();return;}
     if(IsPause(text)||IsResume(text)){windowNumbers.Present();return;}
     if(answer.Length==0){windowNumbers.Present("听到改口，请重新说窗口编号");return;}
     text=answer;
     if(input.Text.Length==0&&AnswerWindowNumber(text,changedChoice))return;
     Stop(false);
   }
   if(gate.Correct(ref text,final,syntax))return;
   if(final&&IsResume(text)&&busy&&paused&&input.Text.Length==0){CancelSpeech();Confirm();return;}
   if(waitingFocus!=null||waitingLaunch!=null||pageChange!=null||refreshReview!=null){
     if(!final)return;
     if(IsPause(text)){Pause();return;}
     if(text!="静音"&&text!="关闭麦克风")Stop(false);
   }
   if(spokenFocus==null&&spokenDestination!=null&&text!="静音"&&text!="关闭麦克风"&&
      !spokenDestination.Observe(LatestSpokenWindow())){
     gate.RejectWindow(final);return;
   }
   if((listener!=null||checkingFollow)&&!pinned&&input.Text.Length==0&&text!="静音"&&text!="关闭麦克风"){
     if(!followingSpeech){
       if(!busy)FollowApp();
       followingSpeech=true;
     }
     if(!SpeechTargetMatches()||spokenFocus==null&&spokenWindow==null&&gate.origin!=null&&!gate.origin.Matches(target,pid)){
       if(audioNumbers)Record("audio number focus lost target="+(GetForegroundWindow()==target)+" bar="+(GetForegroundWindow()==hwnd)+" final="+final);
       if(chainCheck)Record("chain first focus mismatch switch="+(spokenWindow!=null));
       gate.RejectWindow(final);return;
     }
   }
   if(speechActing&&spokenNavigation!=null)spokenNavigation.Update(text,final);
   if(!final){Partial(text,source);return;}
   if(speechActing&&text!="静音"&&text!="关闭麦克风"){
     queuedSource=source;
     queuedFinal=text;queuedCorrection=corrected;return;
   }
   FinishSpeech(text,corrected);
 }
 static void FinishSpeech(string text,bool corrected=false){
   if(text!="静音"&&text!="关闭麦克风"){
     int ticket=seq,epoch=speechEpoch,request=requestGeneration;
     var owner=spokenDestination;
     bool current=CurrentSpeechDestination()&&SpeechTargetMatches();
     if(ticket!=seq||epoch!=speechEpoch||request!=requestGeneration||owner!=spokenDestination)return;
     if(!current){CancelSpeech();End("当前应用已改变，已停止，请重新说一遍");return;}
   }
   var destination=spokenWindow;
   var done=spoken.ToArray();
   CancelSpeech();
   if(text=="静音"||text=="关闭麦克风"){CloseMicrophone();return;}
   if(input.Text.Length>0){if(AppendSpeech(text))status.Text="请确认文字，回车发送";return;}
   if(done.Length>0){
     last=Clip(last+"\n说话期间已执行："+String.Join("，",done));
     var parts=Clauses(text);
     if(!parts.Take(done.Length).SequenceEqual(done)){End("听到改口，已停止。此前已执行："+String.Join("，",done));return;}
     if(parts.Length==done.Length&&destination!=null&&!pinned&&GetForegroundWindow()!=destination.handle){
       AwaitFocus(destination,"");return;
     }
     if(parts.Length==done.Length){End("已执行 · "+String.Join("，",done));return;}
     text=Remainder(text,done.Length);
   }
   if(destination!=null&&!pinned&&GetForegroundWindow()!=destination.handle){
     if(!ValidWindow(destination)||!ReadingQuestion(text)){
       AwaitFocus(destination,text);return;
     }
     input.Text=text;Submit(destination);return;
   }
   var resolved=SpokenReference(text);
   input.Text=indicated!=null||resolved=="点它"?resolved:text;Submit(null,true,corrected);
 }
}
