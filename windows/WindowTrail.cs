using System;
using System.Linq;
using System.Text.RegularExpressions;

partial class Dive {
 internal enum ReturnTo {None,Previous,TwoBack,Origin}
 const string returnLabel=@"(?:(?<twoBack>(?:上上|再上|再前)一?个)|(?<previous>上一?个|前一个|刚才的?(?:那个)?|刚刚的?(?:那个)?)|(?:最初的?|原来的?|开始时的?)(?:那个)?)(?:窗口|应用)";
 static ReturnTo ReturnKind(Match match){
   if(!match.Success)return ReturnTo.None;
   if(match.Groups["twoBack"].Success)return ReturnTo.TwoBack;
   return match.Groups["previous"].Success?ReturnTo.Previous:ReturnTo.Origin;
 }
 static string ReturnName(ReturnTo kind){
   return kind==ReturnTo.TwoBack?"上上个窗口":kind==ReturnTo.Previous?"上一个窗口":kind==ReturnTo.Origin?"起始窗口":"";
 }
 const string returnVerb=@"(?:再)?(?:切回到?|切换回到?|返回到?|回到|切换到|切到)";
 // These longer forms are navigation only. Keep the grammar for writing
 // to a relative destination separate, even when a title sounds similar.
 const string navigationReturnLabel=@"(?:(?<previous>(?:上一次|上次|刚才)切换前)|(?<twoBack>上上次切换前)|起始|一开始|(?:本次)?任务开始时)的?(?:那个)?(?:窗口|应用)";
 // A quoted title is always a name, even if the title is "上一个窗口".
 // Never interpret text inside dictation, questions or a negative command.
 static ReturnTo WindowReturn(string clause){
   if(String.IsNullOrEmpty(clause)||clause.IndexOfAny(windowQuotes)>=0)return ReturnTo.None;
   return ReturnKind(Regex.Match(clause,@"\A"+returnVerb+"(?:"+returnLabel+"|"+navigationReturnLabel+@")\z"));
 }
 static bool HasWindowReturn(string[] clauses,int first=0){
   return clauses.Skip(first).Any(part=>WindowReturn(part)!=ReturnTo.None||DraftQuery.NeedsTrail(part)||WrittenReturn(part));
 }
 // Restrict an abbreviated repair to a switch that already names a
 // window. Never turn arbitrary dictation or a second action into a name.
 static bool confirmWindowChange;
 const string switchVerb=@"(?:切换到|切到|切换至|切换窗口到|转到)";
 const string switchEdit=@"(?:不对|说错了|算了|再(?=改成|改为|换成))";
 // Repair only the last return in a chain of named switches. Never
 // discard a write, click or dictation in order to keep the return.
 static string RevisedReturn(string clean){
   var parts=Regex.Split(clean,windowConnector);
   if(parts.Length<2||parts.Length>24)return null;
   var pieces=Regex.Split(parts.Last(),@"[，,。]*"+switchEdit+@"[，,。]*(?:(?:改成|改为|换成)[，,。]*)?");
   if(pieces.Length<2||WindowReturn(pieces[0])==ReturnTo.None)return null;
   if(pieces.Length>5||clean.Contains("算了"))return "";
   for(int i=0;i<parts.Length-1;i++){
     var name=WindowLabel(parts[i]);
     if(name.Length==0||!Regex.IsMatch(name,@"\A[\p{L}\p{N}_·.\-]{2,96}\z")||
        WindowCorrectionHeard(name)||SpeechBoundary.UnsafeChange(name)||WindowNumber(name)!=0)return "";
   }
   for(int i=1;i<pieces.Length;i++){
     string next=pieces[i];
     if(WindowReturn(next)==ReturnTo.None)next="切回"+next;
     if(WindowReturn(next)==ReturnTo.None)return "";
     parts[parts.Length-1]=next;
   }
   return String.Join("然后",parts);
 }
 static string RevisedWindow(string text){
   if(String.IsNullOrEmpty(text)||text.Length>512||text.IndexOfAny(windowQuotes)>=0||
      !WindowCorrectionHeard(text)&&!text.Contains("再改")&&!text.Contains("再换成"))return null;
   string clean=ClauseCommand(text);
   if(!Regex.IsMatch(clean,@"\A"+switchVerb))return null;
   var repaired=RevisedReturn(clean);
   if(repaired!=null)return repaired;
   var split=Regex.Match(clean,windowConnector);
   string head=split.Success?clean.Substring(0,split.Index):clean;
   var pieces=Regex.Split(head,@"[，,。]*"+switchEdit+@"[，,。]*(?:(?:改成|改为|换成)[，,。]*)?");
   if(clean.Contains("算了")||split.Success&&pieces.Length==1&&Regex.IsMatch(clean,switchEdit))return "";
   if(pieces.Length==1)return null;
   if(pieces.Length>5)return "";
   string tail="";
   if(split.Success&&!WindowSteps(clean.Substring(split.Index+split.Length),out tail))return "";
   string label=null;
   for(int i=0;i<pieces.Length;i++){
     string name=Regex.Replace(pieces[i],@"\A"+switchVerb,"");
     if(!Regex.IsMatch(name,@"\A[\p{L}\p{N}_·.\-]{2,96}\z")||
        Regex.IsMatch(name,@"(?:然后|接着|之后|并且|再帮我|不对|改成|改为|换成|部队)")||
        SpeechBoundary.UnsafeChange(name)||WindowNumber(name)!=0||WindowReturn("切换到"+name)!=ReturnTo.None)
       return "";
     label=name;
   }
   return "切换到"+label+(tail.Length==0?"":"然后"+tail);
 }
 // A mark can travel only through named switches and an explicit return.
 static int ReturningReference(){
   if(leg+3>=route.Length||!Regex.IsMatch(CurrentTask(),@"^(?:指出|指向|圈出|标出).+")||
      MarkQuery.Parse(CurrentTask())==null)return -1;
   int i=leg+1;
   while(i<route.Length&&WindowLabel(route[i]).Length>0)i++;
   return i>leg+1&&i+1<route.Length&&WindowReturn(route[i])!=ReturnTo.None&&
     RefersToMark(route[i+1])?i+1:-1;
 }
 // Only a completed foreground switch can replace the previous window.
 sealed class WindowTrail {
   readonly Func<IntPtr,Shared> identity;
   readonly int request=requestGeneration;
   readonly bool fixedScope=pinned;
   readonly Shared origin;
   Shared twoBack,previous,current;
   int version;
   Reference savedMark;
   Func<bool> unchangedMark;
   Shared markedWindow;
   string[] markedPath;
   int resumeAt,departed,edits;
   // While the mark is parked, even a temporary replacement breaks the
   // explicit return. Only this route may restore the original mark.
   int? parkedRevision;
   internal void SaveMark(){
     int step=ReturningReference();
     if(step<0)return;
     int revision=SpeechMarkId,source=leg,typed=SpeechInputId;
     var path=(string[])route.Clone();
     if(!Current()||windowTrail!=this||revision!=SpeechMarkId||source!=leg||!path.SequenceEqual(route)||
        typed!=SpeechInputId||!CurrentVoiceMark(indicated,target,pid)||input.Text.Length!=0||
        MarkRuntime(indicated,MarkIndex(indicated,route[step]))==null)
       throw new InvalidOperationException("无法核对返回后的标记，请重新指定");
     savedMark=indicated;unchangedMark=BindMarkIdentity(savedMark);indicated=null;
     parkedRevision=SpeechMarkId;
     markedWindow=current;markedPath=path;
     resumeAt=step;departed=version;edits=SpeechInputId;
   }
   internal bool Owns(Reference item){return savedMark!=null&&item==savedMark;}
   // A verified click changes the relative choice and can resize a tab.
   // Keep the route's snapshot in sync without renewing its lifetime.
   internal void Published(Reference item){
     if(Owns(item))unchangedMark=BindMarkIdentity(item);
   }
   internal bool MarkCurrent(){
     int step=leg;
     return windowTrail==this&&version>=departed+2&&step>=resumeAt&&SameWindow(markedWindow,current)&&
       Current()&&windowTrail==this&&step==leg;
   }
   internal void ResumeMark(){
     if(savedMark==null||leg!=resumeAt)return;
     if(!MarkCurrent()||!parkedRevision.HasValue&&indicated!=savedMark||
        input.Text.Length!=0||!CurrentVoiceMark(savedMark,target,pid)||
        indicated!=null&&indicated!=savedMark)
       throw new InvalidOperationException("返回窗口或标记已变化，请重新标出");
     indicated=savedMark;parkedRevision=null;confirmSpokenReference=true;
   }
   internal WindowTrail(Func<IntPtr,Shared> read){
     identity=read;
     var source=identity(target);
     if(source==null||source.handle!=target||source.process!=pid||!Allowed(source))
       throw new InvalidOperationException("无法核对起始窗口，请先指定当前窗口");
     current=origin=CopyWindow(source);
   }
   // Only an already checked draft can carry its route through the next
   // request increment. Leave the old guards, marks and approvals behind.
   WindowTrail(WindowTrail prior){
     request=unchecked(prior.request+1);
     identity=prior.identity;
     origin=CopyWindow(prior.origin);current=CopyWindow(prior.current);
     previous=CopyWindow(prior.previous);
     twoBack=prior.twoBack==null?null:CopyWindow(prior.twoBack);
     version=prior.version;
   }
   internal WindowTrail RevisedDraft(){
     if(windowTrail!=this||savedMark!=null||previous==null||!Bound())
       throw new InvalidOperationException("无法核对原窗口记录，未填写");
     return new WindowTrail(this);
   }
   bool Allowed(Shared w){
     return w!=null&&w.handle!=IntPtr.Zero&&w.process>0&&!String.IsNullOrWhiteSpace(w.name)&&
       !Regex.IsMatch(w.name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")&&
       request==requestGeneration&&fixedScope==pinned&&(!fixedScope||shared.Any(item=>SameWindow(w,item)));
   }
   bool Available(Shared w){
     if(!Allowed(w))return false;
     var seen=identity(w.handle);
     return SameWindow(w,seen)&&Allowed(w);
   }
   // Freeze the window that a return will mean *after* the planned switch.
   // No history is committed until the foreground switch actually succeeds.
   internal Shared PlanReturn(Shared destination,ReturnTo kind){
     int step=version;
     var expected=kind==ReturnTo.Origin?origin:kind==ReturnTo.Previous?current:kind==ReturnTo.TwoBack?previous:null;
     if(!Current()||!Available(destination)||!Available(expected)||
        !Allowed(destination)||step!=version||!Bound()||SameWindow(current,destination)||SameWindow(expected,destination))
       throw new InvalidOperationException("无法核对填写后要返回的窗口，请重新指定");
     return CopyWindow(expected);
   }
   internal bool Retains(Shared expected){
     int step=version;
     return Current()&&Available(expected)&&step==version&&Bound();
   }
   // Final focus callbacks can dispatch UI changes. Check the parked
   // reference locally without starting another window lookup.
   internal bool ResumeBound(){
     return windowTrail==this&&Bound();
   }
   bool Bound(int? beforeResume=null){
     return current.handle==target&&current.process==pid&&Allowed(current)&&
       (!parkedRevision.HasValue||parkedRevision.Value==SpeechMarkId)&&
       (savedMark==null||edits==(beforeResume??SpeechInputId)&&markedPath.SequenceEqual(route)&&
        savedMark.Active()&&unchangedMark()&&Allowed(markedWindow));
   }
   // Only the exact resume text consumed by this focus wait may cross
   // the input boundary. Never refresh a saved mark or its expiration.
   internal bool AcceptResume(int prior,FocusWait wait){
     if(savedMark==null)return true;
     if(windowTrail!=this||afterTransfer||!wait.Valid()||!Bound(prior))return false;
     edits=SpeechInputId;
     return true;
   }
   // A return followed by a mark reference must lead to the window
   // that presented it. Reject a wrong hop before asking for focus.
   bool CanArrive(Shared destination){
     return savedMark==null||leg+1!=resumeAt||SameWindow(markedWindow,destination);
   }
   internal bool Current(){
     int step=version;
     return Bound()&&SameWindow(current,identity(current.handle))&&
       (savedMark==null||SameWindow(markedWindow,identity(markedWindow.handle)))&&step==version&&Bound();
   }
   internal Shared Destination(ReturnTo kind){
     var saved=kind==ReturnTo.Origin?origin:kind==ReturnTo.Previous?previous:kind==ReturnTo.TwoBack?twoBack:null;
     if(kind==ReturnTo.TwoBack&&saved==null)throw new InvalidOperationException("本次任务还没有完成两次窗口切换，请指定窗口名");
     if(previous==null||saved==null)throw new InvalidOperationException("本次任务还没有切换过窗口，请指定窗口名");
     if(!CanArrive(saved))throw new InvalidOperationException("返回的窗口与标记所在窗口不同，请重新指定");
     if(!Retains(saved))throw new InvalidOperationException("之前的窗口或共享范围已变化，请重新指定");
     return CopyWindow(saved);
   }
   internal Func<bool> Guard(Shared destination,Func<bool> listed){
     var expected=CopyWindow(destination);int step=version;
     return ()=>windowTrail==this&&version==step&&CanArrive(expected)&&Current()&&SameWindow(expected,destination)&&
       (listed==null||listed())&&Available(expected)&&windowTrail==this&&version==step&&
       SameWindow(expected,destination)&&Current()&&windowTrail==this&&version==step&&
       SameWindow(expected,destination)&&Allowed(expected)&&CanArrive(expected);
   }
   internal void Arrive(Shared destination,IntPtr foreground,Func<bool> stillReady=null){
     int step=version;
     var expected=CopyWindow(destination);
     if(foreground!=expected.handle||!Current()||!Available(expected)||
        stillReady!=null&&!stillReady()||windowTrail!=this||step!=version||!Bound()||
        !Allowed(expected)||!CanArrive(expected)||!SameWindow(expected,destination))
       throw new InvalidOperationException("无法核对切换结果，已停止后续操作");
     if(!SameWindow(current,destination)){
       twoBack=previous;previous=current;current=CopyWindow(destination);version++;
     }
   }
 }
 static WindowTrail windowTrail;
 static Shared TrailIdentity(IntPtr handle){
   return Eligible(handle)?WindowIdentity(handle):null;
 }
 static void PrepareWindowTrail(){
   if(windowTrail==null&&HasWindowReturn(route,leg)){
     if(leg!=0||afterTransfer||browserPage!=null||launchPage!=null||background!=null)
       throw new InvalidOperationException("当前任务无法核对原窗口，请直接指定窗口名");
     windowTrail=new WindowTrail(TrailIdentity);
   }
   if(windowTrail!=null&&!windowTrail.Current())
     throw new InvalidOperationException("当前窗口或共享范围已变化，已停止后续操作");
 }
 static void CompleteRouteSwitch(Shared destination,IntPtr foreground,Func<bool> stillReady=null){
   if(stillReady!=null){
     var check=stillReady;
     var expected=CopyWindow(destination);
     var trail=windowTrail;
     var read=new PageRead();
     int step=leg;
     var remaining=route.Skip(step).ToArray();
     // The final focus query may dispatch another command. Validate only
     // captured state after it, without another foreground query.
     stillReady=()=>check()&&windowTrail==trail&&read.Current()&&read.SameScope()&&
       read.command==task&&step==leg&&remaining.SequenceEqual(route.Skip(leg))&&SameWindow(expected,destination);
   }
   if(windowTrail!=null)windowTrail.Arrive(destination,foreground,stillReady);
   else if(stillReady!=null&&!stillReady())throw new InvalidOperationException("切换期间窗口已变化，请重新指定");
   if(FilesAfterSwitch())fileHandoff=CopyWindow(destination);
   Select(destination);
   steps.Add("切换到 "+destination.name);
 }
 static int switchEdits;
 static void BindSwitchPreview(Reply answer){
   int edits=switchEdits;
   string prompt=status.Text;
   int index=answer.window;
   answer.validSwitchPrompt=()=>answer.window==index&&answer.action=="switch"&&
     input.Text.Length==0&&edits==switchEdits&&status.Text==prompt;
 }
 // A focus refusal does not start a second request. Keep the same
 // confirmation, step limit and history until the user actually switches.
 sealed class RouteFocus {
   readonly Shared expected;
   readonly Reply answer;
   readonly WindowTrail trail=windowTrail;
   readonly FocusWait originalWait=focusWait;
   readonly int request=requestGeneration,ticket=seq,step=leg,edits=switchEdits;
   readonly bool fixedScope=pinned;
   readonly bool written=afterTransfer;
   readonly SelectionBatch completedBatch=batch;
   readonly string command=task;
   readonly string[] path=(string[])route.Clone(),completed=steps.ToArray();
   readonly Shared[] scope=shared.Select(CopyWindow).ToArray();
   readonly ReadSettings settings=new ReadSettings();
   readonly DateTime until=focusUntil;
   int typed=SpeechInputId;
   bool used,advanced;
   internal RouteFocus(Shared window,Reply proposal){
     expected=CopyWindow(window);answer=proposal;
   }
   bool PlanCurrent(bool committed){
     bool added=committed&&answer!=null;
     return ticket==seq&&request==requestGeneration&&fixedScope==pinned&&step==leg&&
       written==afterTransfer&&completedBatch==batch&&
       (!written||batch!=null&&batch.plans.Count==0&&selection==null)&&
       command==task&&path.SequenceEqual(route)&&trail==windowTrail&&edits==switchEdits&&
       DateTime.UtcNow<until&&DateTime.UtcNow<focusUntil&&settings.Current()&&
       scope.Length==shared.Count&&!scope.Where((w,i)=>!SameWindow(w,shared[i])).Any()&&
       steps.Count==completed.Length+(added?1:0)&&!completed.Where((s,i)=>s!=steps[i]).Any()&&
       (!added||steps[completed.Length]=="切换到 "+expected.name);
   }
   internal bool ResumeInputAccepted(FocusWait wait){
     if(used||routeFocus!=this||wait==null||wait!=originalWait||!wait.Valid()||!PlanCurrent(false)||
        trail!=null&&!trail.AcceptResume(typed,wait))return false;
     typed=SpeechInputId;return true;
   }
   internal bool Take(Shared actual,IntPtr foreground){
     if(used||input.Text.Length!=0||!busy||!paused||!PlanCurrent(false)||!SameWindow(expected,waitingFocus)||
        !SameWindow(expected,actual)||trail!=null&&!trail.Current()||
        (answer!=null?!SameWindow(expected,ApprovedWindow(answer)):target!=expected.handle||pid!=expected.process))
       throw new InvalidOperationException("等待超时、任务或窗口已变化，请重新下达指令");
     if(foreground!=expected.handle||!CanCommit(ticket))return false;
     used=true;return true;
   }
   internal void Resume(){
     var wait=focusWait;
     var attempt=new FocusAttempt();
     var actual=TrailIdentity(expected.handle);
     var active=FrontApp();
     if(routeFocus!=this||wait!=focusWait)return;
     if(!attempt.Current()||!ResumeInputAccepted(wait))throw new InvalidOperationException("等待期间任务已变化，请重新指定");
     bool arrived=Take(actual,active);
     if(routeFocus!=this||wait!=focusWait)return;
     if(!attempt.Current())throw new InvalidOperationException("输入已变化，已停止切换");
     if(!arrived){
       status.Text="已暂停 · 请先切到「"+expected.name+"」再继续";return;
     }
     Func<bool> ready=()=>ReadyToResume(wait,TrailIdentity,FrontApp,attempt);
     if(answer!=null)CompleteRouteSwitch(expected,expected.handle,ready);
     else if(!ready())throw new InvalidOperationException("等待期间窗口已变化，请重新指定");
     if(routeFocus!=this||wait!=focusWait)return;
     Panel("controls",false);RememberHandle(expected.handle);
     if(routeFocus!=this||wait!=focusWait)return;
     if(!AdvanceOnce(wait,attempt,TrailIdentity,FrontApp))
       throw new InvalidOperationException("切换期间任务或窗口已变化，已停止后续操作");
     routeFocus=null;waitingFocus=null;focusTail=null;focusWait=null;paused=false;background=null;confirmingWrite=false;
     if(answer==null)Next();
     else FinishLeg("已切换到 "+expected.name);
   }
   internal bool ReadyToResume(FocusWait wait,Func<IntPtr,Shared> identity,Func<IntPtr> front,FocusAttempt attempt=null){
     return used&&wait!=null&&routeFocus==this&&SameWindow(expected,waitingFocus)&&
       wait.CheckFocus(identity,front,attempt)==FocusResult.Arrived&&routeFocus==this&&PlanCurrent(false)&&
       (trail==null||trail.ResumeBound());
   }
   // Select changes the target and resets speech once. Recheck the
   // committed state after the controls close, before starting any tail.
   internal bool AdvanceOnce(FocusWait wait,FocusAttempt attempt,Func<IntPtr,Shared> identity,Func<IntPtr> front){
     if(!used||advanced||routeFocus!=this||wait==null||wait!=focusWait||
        !SameWindow(expected,identity(expected.handle))||front()!=expected.handle||!CanCommit(ticket)||
        advanced||routeFocus!=this||wait!=focusWait||!busy||!paused||!PlanCurrent(true)||
        wait.Expired(Environment.TickCount)||!SameWindow(expected,waitingFocus)||
        target!=expected.handle||pid!=expected.process||!attempt.Current(answer!=null)||trail!=null&&!trail.ResumeBound())return false;
     advanced=true;return true;
   }
 }
 static RouteFocus routeFocus;
 static void AwaitRouteFocus(Shared destination,Reply proposal){
   AwaitFocus(destination,"");
   if(busy&&paused&&waitingFocus==destination)routeFocus=new RouteFocus(destination,proposal);
 }
}
