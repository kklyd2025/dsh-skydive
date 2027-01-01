using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Automation;

partial class Dive {
 delegate bool Visit(IntPtr h,IntPtr data);
 [DllImport("user32")] static extern bool EnumWindows(Visit callback,IntPtr data);
 static readonly string[] separators={"然后","接着","之后","再帮我","并且","，","。"};
 static string[] Clauses(string s){
   return RawClauses(s).Select(FirstClause).ToArray();
 }
 // Use the same boundaries for the preview, committed prefix and remaining
 // task. An open quote in a partial keeps all following words literal.
 static IEnumerable<Tuple<int,int>> ClauseBreaks(string text,bool transfer=false){
   const string open="“「『‘\"";
   const string close="”」』’\"";
   var ends=new Stack<char>();
   for(int i=0;i<text.Length;i++){
     char c=text[i];
     if(ends.Count!=0&&c==ends.Peek()){ends.Pop();continue;}
     int quote=open.IndexOf(c);
     if(quote>=0){ends.Push(close[quote]);continue;}
     if(transfer&&close.IndexOf(c)>=0)throw new FormatException("请检查窗口名或字段名的引号");
     if(ends.Count!=0)continue;
     if(transfer&&c==','){yield return Tuple.Create(i,1);continue;}
     foreach(var sep in separators){
       if(c!=sep[0]||i+sep.Length>text.Length||String.CompareOrdinal(text,i,sep,0,sep.Length)!=0)continue;
       yield return Tuple.Create(i,sep.Length);
       i+=sep.Length-1;
       break;
     }
   }
   if(transfer&&ends.Count!=0)throw new FormatException("请补全窗口名或字段名的引号");
 }
 static IEnumerable<Tuple<int,string>> ClauseSpans(string text){
   int start=0;
   foreach(var split in ClauseBreaks(text).Concat(new[]{Tuple.Create(text.Length,0)})){
     string raw=text.Substring(start,split.Item1-start);
     if(ClauseCommand(raw).Length>0)yield return Tuple.Create(start,raw);
     start=split.Item1+split.Item2;
   }
 }
 static string[] RawClauses(string text){return ClauseSpans(text).Select(x=>x.Item2).ToArray();}
 static string Remainder(string text,int count){
   if(count<=0)return text;
   var next=ClauseSpans(text).Skip(count).FirstOrDefault();
   return next==null?"":text.Substring(next.Item1).TrimStart();
 }
 static bool HasLocalFiles(string text){
   return DropRequest(text)||Regex.IsMatch(text,@"(?:拖放文件|拖入文件|[A-Za-z]:\\|(?:选中|选择|选好)(?:的)?(?:这些)?文件.*(?:拖到|拖入|投放到|放到))")||
     FileQuery.ContainsRequest(text);
 }
 static bool LocalTail(string text){
   return DropRequest(text)||FileQuery.Intent(text)||SelectionRequest(text)||LayoutRequest(text)||DraftQuery.Intent(text);
 }
 static string WindowLabel(string s){
   if(WindowReturn(s)!=ReturnTo.None||Neighbour(s)!=0||Ordinal(s)!=0||ReverseMark(s)!=0)return "";
   var m=Regex.Match(s,@"^(?:切换到|切到|切换至|转到|切换窗口到)("+TransferName+@")\z");
   return m.Success?TransferLabel(m.Groups[1].Value):"";
 }
 static bool MatchesWindow(string name,string label){
   return name.Split(new[]{" - "," — "," – "," | "},StringSplitOptions.None)
     .Concat(new[]{name}).Any(x=>Normal(x).Equals(label,StringComparison.OrdinalIgnoreCase));
 }
 static List<Shared> MatchingWindows(string label){
   label=Normal(label);
   var hits=new List<Shared>();
   if(label.Length<2)return hits;
   EnumWindows((h,unused)=>{
     if(!Eligible(h))return true;
     int process;GetWindowThreadProcessId(h,out process);
     if(pinned&&!shared.Any(w=>w.handle==h&&w.process==process))return true;
     var found=WindowIdentity(h);
     if(found!=null&&found.process==process&&(MatchesWindow(found.name,label)||ClassicNote.MatchesFile(h,found.name,label)))
       hits.Add(found);
     return true;
   },IntPtr.Zero);
   return hits;
 }
 static Shared FindWindow(string label){
   var hits=MatchingWindows(label);
   if(hits.Count>1)throw new Exception("有多个同名窗口，请给出完整标题。");
   return hits.SingleOrDefault();
 }
 static bool ValidWindow(Shared w){
   return w!=null&&Eligible(w.handle)&&SameWindow(w,WindowIdentity(w.handle));
 }
 static Shared CopyWindow(Shared w){return new Shared{handle=w.handle,process=w.process,name=w.name};}
 static bool SameWindow(Shared expected,Shared current){
   return expected!=null&&current!=null&&expected.handle==current.handle&&expected.process==current.process&&
     expected.name==current.name;
 }
 // A numeric reply belongs to the window list sent with that request.
 // Freeze its entries before serialization and bind approval to one slot.
 sealed class SwitchTargets {
   internal bool planning,lookupPreview,canLaunch;
   public readonly Shared[] windows=shared.Select(CopyWindow).ToArray();
   readonly int ticket=seq,request=requestGeneration,sourcePid=pid,step=leg;
   readonly IntPtr source=target;
   readonly bool fixedScope=pinned;
   readonly string command=CurrentTask();
   readonly string[] path=(string[])route.Clone();
   bool Current(int index){
     return index>=0&&index<windows.Length&&index<shared.Count&&SameWindow(windows[index],shared[index])&&
       requestGeneration==request&&target==source&&pid==sourcePid&&pinned==fixedScope&&
       leg==step&&CurrentTask()==command&&path.SequenceEqual(route);
   }
   public Shared Bind(Reply answer,Func<bool> position=null){
     int index=answer.window;
     if(answer.action!="switch"||answer.seq!=ticket||!Current(index))
       throw new InvalidOperationException("共享窗口已变化，请重新指定");
     Func<bool> unchanged=()=>answer.seq==ticket&&answer.action=="switch"&&answer.window==index&&Current(index);
     // Enumerating candidates can yield to changes in the route or list.
     answer.validSwitch=()=>unchanged()&&(position==null||position()&&unchanged());
     return windows[index];
   }
 }
 static SwitchTargets requestedWindows;
 static Shared ApprovedWindow(Reply answer){
   if(answer.validSwitch==null||!answer.validSwitch())
     throw new InvalidOperationException("切换目标已变化，请重新指定");
   return answer.proposal!=null?answer.proposal.Destination():CopyWindow(shared[answer.window]);
 }
 static bool ExplicitWindowSwitch(string command,Shared destination){
   if(String.IsNullOrWhiteSpace(command)||String.IsNullOrWhiteSpace(destination.name))return false;
   var label=WindowLabel(command.Trim());
   return label.Length>0&&Normal(destination.name).Equals(Normal(label),StringComparison.OrdinalIgnoreCase);
 }
 static bool IsScroll(string s){
   return new[]{"向下滚动","向上滚动","往下滚动","往上滚动","往下滚","往上滚","向上滚","向下滚","下滚","上滚"}.Contains(s);
 }
 // Ask UI Automation for scroll providers directly. Walking every row of
 // a document can take longer than the next spoken clause.
 static View ScrollView(IntPtr handle,int process,bool horizontal=false,bool identify=false){
   var area=Bounds(handle);
   var root=AutomationElement.FromHandle(handle);
   if(root.Current.ProcessId!=process)throw new OperationCanceledException();
   var found=new View{area=area,controls=new List<Item>()};
   var providers=root.FindAll(TreeScope.Subtree,new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty,true));
   foreach(AutomationElement a in providers){
     var c=a.Current;
     if(c.ProcessId!=process||c.IsOffscreen||c.IsPassword||!c.IsEnabled)continue;
     object obj;
     if(!a.TryGetCurrentPattern(ScrollPattern.Pattern,out obj))continue;
     var scroll=((ScrollPattern)obj).Current;
     if(!(horizontal?scroll.HorizontallyScrollable:scroll.VerticallyScrollable))continue;
     var box=c.BoundingRectangle;
     if(box.IsEmpty||box.Width<2||box.Height<2||!area.IntersectsWith(box))continue;
     var parent=a;
     for(int depth=0;depth<45&&parent!=null&&!Automation.Compare(parent,root);depth++){
       if(parent.Current.IsPassword||parent.Current.ProcessId!=process){parent=null;break;}
       parent=TreeWalker.RawViewWalker.GetParent(parent);
     }
     if(parent==null||!Automation.Compare(parent,root))continue;
     var item=new Item{element=a,id=found.controls.Count,name="滚动区域",kind="Pane",rect=box};
     if(identify){
       item.originalName=c.Name??"";
       item.kind=c.ControlType.ProgrammaticName.Substring(12);
     }
     found.controls.Add(item);
     if(found.controls.Count>1)break;
   }
   return found;
 }
 static string ScrollGoal(string command){
   switch(ClauseCommand(command)){
     case "向左滚动":case "往左滚":return "left";
     case "向右滚动":case "往右滚":return "right";
     case "滚到顶部":case "滚动到顶部":case "回到顶部":return "top";
     case "滚到底部":case "滚动到底部":return "bottom";
   }
   return null;
 }
 static bool ExtraScroll(Reply a){return a.action=="scroll"&&a.text!="up"&&a.text!="down";}
 static bool MovedScroll(string direction,double before,double after){
   if(!(before>=0&&before<=100&&after>=0&&after<=100))return false;
   switch(direction){
     case "top":return after==0;
     case "bottom":return after==100;
     case "left":case "up":return after<before;
     case "right":case "down":return after>before;
     default:return false;
   }
 }
 static Item Scroller(View v,bool horizontal=false){
   Item hit=null;
   foreach(var x in v.controls){
     object obj;
     if(x.element!=null&&x.element.TryGetCurrentPattern(ScrollPattern.Pattern,out obj)&&
        (horizontal?((ScrollPattern)obj).Current.HorizontallyScrollable:((ScrollPattern)obj).Current.VerticallyScrollable)){
       if(hit!=null)throw new Exception("有多个可滚动区域，请先明确位置");
       hit=x;
     }
   }
   return hit;
 }
 // Pause and the provider compete for the last check before a native action.
 // Once a send wins, resuming the same step could move twice.
 sealed class NavigationCall {
   readonly int token=seq,edits=inputChanges;
   readonly IntPtr handle=target;
   readonly SelectionBatch written=afterTransfer?batch:null;
   readonly System.Diagnostics.Stopwatch elapsed=System.Diagnostics.Stopwatch.StartNew();
   readonly int limit;
   int state; // 0 waiting, 4 focusing, 1 dispatched; bit 1 cancels any phase
   internal readonly string label;
   readonly Func<bool> landing;
   internal NavigationCall(int timeout=speechLimitMs,string label="导航",Func<bool> landing=null){
     limit=timeout;this.label=label;this.landing=landing;
   }
   internal bool Unedited(){return edits==inputChanges;}
   internal bool Current(){
     return (System.Threading.Volatile.Read(ref state)&2)==0&&elapsed.ElapsedMilliseconds<limit&&
       Unedited()&&CanCommit(token)&&handle==target&&
       (written==null||written.Unedited()&&ValidWindow(written.destination));
   }
   void Advance(int before,int after){
     if(!Current()||landing!=null&&(!landing()||!Current())||
        System.Threading.Interlocked.CompareExchange(ref state,after,before)!=before)
       throw new OperationCanceledException();
   }
   internal void Dispatch(){Advance(0,1);}
   internal void BeginFocus(){Advance(0,4);}
   internal void DispatchKeys(){Advance(4,1);}
   internal bool Cancel(){
     // Preserve the receipt for Pause/End but stop further verification.
     int prior;
     do{prior=System.Threading.Volatile.Read(ref state);}
     while(System.Threading.Interlocked.CompareExchange(ref state,prior|2,prior)!=prior);
     return (prior&5)!=0;
   }
   internal async Task<bool> Run(Func<bool> operation){
     var work=RunWindowAction(handle,()=>{
       if(!Current())throw new OperationCanceledException();
       return operation();
     });
     if(!await ProviderReady(work,limit).ConfigureAwait(false)){
       bool sent=Cancel();
       throw new TimeoutException(label+(sent?"响应超时，操作可能已发出，请核对窗口":"超时，未发出操作"));
     }
     return await work.ConfigureAwait(false);
   }
 }
 static NavigationCall navigating;
 static bool InterruptNavigation(){
   var call=navigating;navigating=null;
   return call!=null&&call.Cancel();
 }
 static bool ScrollNative(Item x,string direction,Func<bool> valid,Action dispatch=null,bool exact=false){
   if(x.element==null)return false;
   bool horizontal=direction=="left"||direction=="right";
   bool absolute=direction=="top"||direction=="bottom";
   if(!horizontal&&!absolute&&direction!="up"&&direction!="down")return false;
   if((exact||horizontal||absolute)&&(!PlainField(x,pid)||!InWindow(x.element,target)))return false;
   var parent=x.element;
   for(int i=0;i<25&&parent!=null;i++){
     var c=parent.Current;
     if(c.ProcessId!=pid||c.IsPassword||!c.IsEnabled||c.IsOffscreen)return false;
     object obj;
     if(parent.TryGetCurrentPattern(ScrollPattern.Pattern,out obj)&&
        (horizontal?((ScrollPattern)obj).Current.HorizontallyScrollable:((ScrollPattern)obj).Current.VerticallyScrollable)){
       if(!valid()||Bounds(target)!=view.area)throw new OperationCanceledException();
       var control=(ScrollPattern)obj;
       double before=horizontal?control.Current.HorizontalScrollPercent:control.Current.VerticalScrollPercent;
       if(!(before>=0&&before<=100)||!valid())throw new OperationCanceledException();
       if(absolute){
         if(MovedScroll(direction,before,before))return true;
         if(dispatch!=null)dispatch();
         control.SetScrollPercent(ScrollPattern.NoScroll,direction=="top"?0:100);
       }else{
         bool earlier=direction=="up"||direction=="left";
         if(earlier?before<=0:before>=100)throw new Exception("已到滚动边界");
         var amount=earlier?ScrollAmount.LargeDecrement:ScrollAmount.LargeIncrement;
         if(dispatch!=null)dispatch();
         control.Scroll(horizontal?amount:ScrollAmount.NoAmount,horizontal?ScrollAmount.NoAmount:amount);
       }
       for(int retry=0;retry<12;retry++){
         if(!valid())throw new OperationCanceledException();
         double after=horizontal?control.Current.HorizontalScrollPercent:control.Current.VerticalScrollPercent;
         if(MovedScroll(direction,before,after)&&valid())return true;
         System.Threading.Thread.Sleep(40);
       }
       throw new Exception("无法核对滚动位置，已停止以免重复滚动");
     }
     if(exact||c.NativeWindowHandle==target.ToInt32())break;
     parent=TreeWalker.ControlViewWalker.GetParent(parent);
   }
   return false;
 }
 static string[] route=new string[0];
 static int leg;
 static string CurrentTask(){return leg<route.Length?route[leg]:task;}
 static void BeginRoute(string text,bool voice=false,bool corrected=false){
   transferPrefix=0;
   windowTrail=null;
   confirmWindowChange=corrected;
   var raw=RawClauses(text);
   var parts=raw.Select(FirstClause).ToArray();
   confirmSpokenReference=voice&&corrected;
   // Only rewrite whole spoken clauses. Remainder below always uses the
   // original transcript, including spaces and literal dictation.
   for(int i=0;i<parts.Length;i++){
     if(raw[i].IndexOfAny(windowQuotes)>=0){
       if(RefersToMark(parts[i]))parts[i]=raw[i];
       continue;
     }
     if(!voice)continue;
     if(NumberHint(parts[i])=="再点它"){
       parts[i]="再点它";confirmSpokenReference=true;
     }else parts[i]=SpokenReference(parts[i]);
   }
   route=new string[0];
   if(parts.Length>0){
     int prefix=Array.FindIndex(parts,s=>WindowReturn(s)==ReturnTo.None&&WindowLabel(s).Length==0&&!IsScroll(s)&&ScrollGoal(s)==null&&!RefersToMark(s)&&!SliderRequest(s).Success&&!IsControlClause(s)&&
       !Regex.IsMatch(s,"^(打开|选择|点击|进入|指出|指向|圈出|标出).+"));
     if(prefix<0)route=parts;
     else if(prefix>0)
       route=parts.Take(prefix).Concat(new[]{Remainder(text,prefix)}).ToArray();
   }
   if(!DropRequest(text)){
     for(int i=1;i<route.Length;i++){
       var tail=Remainder(text,i);
       if(!DropRequest(tail)&&!FileQuery.Intent(tail)&&!SelectionRequest(FirstClause(tail))&&!LayoutRequest(FirstClause(tail))&&!DraftQuery.Intent(tail))continue;
       route=route.Take(i).Concat(new[]{tail}).ToArray();
       break;
     }
   }
   leg=0;
 }
 static bool MarkThenReference(){
   return ReturningReference()>=0||leg+1<route.Length&&RefersToMark(route[leg+1])&&
     Regex.IsMatch(CurrentTask(),@"^(?:指出|指向|圈出|标出).+");
 }
 static void FinishReference(string message){
   confirmingWrite=false;
   if(leg+1<route.Length)FinishLeg(message);
   else End(message);
 }
 static async void FinishLeg(string message,bool verifyResult=false){
   if(++leg>=route.Length){last=Clip(last+"\n"+task+" → "+message);End(message,verifyResult);return;}
   status.Text="下一步 · "+CurrentTask();
   if(browserPage!=null){
     int ticket=seq;var host=browserHost;
     try{
       host.arm(0);await host.delay(240);
       if(ticket==seq&&busy&&!paused&&host==browserHost&&await host.ready(ticket)&&ticket==seq&&LaunchPageCurrent())Next();
     }catch{if(ticket==seq)End("浏览器无法继续，请核对页面");}
     return;
   }
   int token=seq;Arm(0);
   await Task.Delay(240);
   if(await ReadyForAction(token))Next();
 }
 static bool RouteWindow(){
   if(leg>=route.Length)return false;
   var back=WindowReturn(CurrentTask());
   if(back!=ReturnTo.None){
     if(windowTrail==null)throw new InvalidOperationException("缺少本次任务的窗口记录，请指定窗口名");
     var saved=windowTrail.Destination(back);
     if(afterTransfer&&(!WrittenRouteCurrent()||leg!=route.Length-1||!SameWindow(batch.returnWindow,saved)))
       throw new InvalidOperationException("已填写，返回窗口已变化，已停止");
     return OfferSwitch(saved,saved.name);
   }
   var label=WindowLabel(CurrentTask());
   if(label.Length==0)return false;
   var hits=MatchingWindows(label);
   if(hits.Count>1){
     if(afterTransfer||hits.Count>9)throw new Exception("有多个同名窗口，请给出完整标题。");
     AskWindowNumber(label,hits);
     return true;
   }
   var w=hits.SingleOrDefault();
   if(afterTransfer&&(w==null||batch==null||batch.destination.handle!=w.handle||batch.destination.process!=w.process||!ValidWindow(batch.destination)))
     throw new Exception("填写目标已改变，停止后续导航");
   if(w==null&&(confirmWindowChange||windowTrail!=null))
     throw new InvalidOperationException("未找到指定窗口，已停止切换");
   if(w==null)return false;
   return OfferSwitch(w,w.name,UniqueSwitch(w,()=>MatchingWindows(label)));
 }
 static Func<bool> UniqueSwitch(Shared window,Func<List<Shared>> find){
   var expected=CopyWindow(window);
   return ()=>{
     var hits=find();
     return hits!=null&&hits.Count==1&&SameWindow(expected,hits[0]);
   };
 }
 static bool OfferSwitch(Shared w,string label,Func<bool> position=null){
   if(windowTrail!=null)position=windowTrail.Guard(w,position);
   if(position!=null&&!position())throw new InvalidOperationException("窗口候选已变化，请重新指定");
   if(!confirmWindowChange&&target==w.handle&&pid==w.process&&GetForegroundWindow()==target){
     if(FilesAfterSwitch())fileHandoff=CopyWindow(w);
     FinishLeg("已在 "+label);return true;
   }
   int index=shared.FindIndex(i=>i.handle==w.handle&&i.process==w.process);
   if(index<0){index=shared.Count;shared.Add(w);}else shared[index]=w;
   pending=new Reply{action="switch",window=index,seq=seq};
   new SwitchTargets().Bind(pending,position);
   status.Text="切换到 "+label;
   BindSwitchPreview(pending);
   if(Check("auto")&&!confirmWindowChange)AfterDelay(seq);
   else{Btn("approve").Content="确认切换";Panel("controls",true);}
   return true;
 }
}
