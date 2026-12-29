using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;

partial class Dive {
 const string PutVerb=@"(?:复制到|粘贴到|填到|填入|填写到|放到|贴到|拖到|拖入|写入|追加到|另起一行追加到)";
 sealed class SelectionBatch {
   int edits=inputChanges;
   internal readonly int request=requestGeneration;
   internal volatile DraftReview review;
   internal Func<bool> editable;
   internal Func<string,Shared> resolveWindow;
   internal Func<bool> sourceCurrent;
   internal Func<Shared,Shared,string,SelectionPlan> readPlan;
   internal bool revising;
   internal int lastReference=-1;
   int typed;
   bool invalidEdit;
   internal void Edited(){
     if(review==null)return;
     if(!DraftQuery.TypingChange(input.Text.TrimStart())||inputChanges!=unchecked(edits+typed+1))invalidEdit=true;
     typed++;
   }
   internal bool AcceptEdit(bool voice){
     if(invalidEdit||inputChanges!=unchecked(edits+typed)||voice!=(typed==0)||!editable())return false;
     review=null;
     if(!voice)input.Clear();
     edits=inputChanges;typed=0;
     return true;
   }
   internal readonly bool restricted=pinned;
   internal readonly string command=task;
   public Func<bool> displayed;
   public bool Unedited(){return edits==inputChanges&&request==requestGeneration&&restricted==pinned;}
   public bool Current(SelectionPlan plan){
     return Unedited()&&command==task&&input.Text.Length==0&&ReturnCurrent()&&
       plan.Bound()&&
       (!restricted||shared.Any(w=>SameWindow(w,plan.from))&&shared.Any(w=>SameWindow(w,plan.to)));
   }
   public List<SelectionPlan> plans=new List<SelectionPlan>();
   public int next;
   // Only counts survive the transition to navigation. Never keep an
   // editor, its prior value or the selected text for a progress message.
   int unchangedCount,retiredCount;
   internal void RetireWrites(){
     retiredCount=plans.Count;
     unchangedCount=plans.Count(p=>p.AlreadyMatches);
     review=null;displayed=null;editable=null;readPlan=null;resolveWindow=null;
     sourceCurrent=()=>false;
     plans.Clear();
   }
   internal string Progress(){
     int total=retiredCount>0?retiredCount:plans.Count;
     if(next<1||next>total)return null;
     int skipped=retiredCount>0?unchangedCount:plans.Take(next).Count(p=>p.AlreadyMatches);
     return "已核对 "+next+" / "+total+" 处，已写入 "+(next-skipped)+" 处"+
       (skipped>0?"，另有 "+skipped+" 处内容相同，未重复填写":"");
   }
   internal bool AtStep(int index,int count,SelectionPlan plan){
     return index==next&&index>=0&&index<count&&plans.Count==count&&plans[index]==plan;
   }
   internal bool preparing;
   internal bool rich;
   public string[] navigation=new string[0];
   public Shared destination;
   internal Shared returnWindow;
   WindowTrail trail;
   internal bool ReturnCurrent(){
     return returnWindow==null||trail!=null&&trail==windowTrail&&trail.Retains(returnWindow);
   }
   internal void PlanNavigation(string[] tail,Shared dest,WindowTrail history){
     if(tail.Length==0||WindowLabel(tail[0])==""||dest==null||!plans.Any(p=>SameWindow(p.to,dest)))
       throw new InvalidOperationException("填写后请切换到本次填写的窗口");
     var kind=WindowReturn(tail.Last());
     int end=tail.Length-(kind==ReturnTo.None?0:1);
     for(int i=1;i<end;i++){
       if(WindowReturn(tail[i])!=ReturnTo.None||
          !Regex.IsMatch(tail[i],@"^(?:选择|打开|进入|点击).+$")&&WrittenScroll(tail[i])==null)
         throw new InvalidOperationException("填写后仅支持选择标签、滚动和最后切回原窗口");
     }
     if(kind!=ReturnTo.None){
       if(history==null)throw new InvalidOperationException("没有可核对的起始窗口");
       returnWindow=history.PlanReturn(dest,kind);trail=history;
     }
     destination=CopyWindow(dest);navigation=tail.ToArray();
   }
 }
 static bool WrittenReturn(string text){
   if(String.IsNullOrEmpty(text)||!text.Contains("窗口")&&!text.Contains("应用")||!SelectionRequest(text))return false;
   var parts=RawClauses(text);
   return parts.Length>=3&&WindowReturn(FirstClause(parts.Last()))!=ReturnTo.None;
 }
 static int transferPrefix;
 static bool TransferFits(int count){return count>0&&transferPrefix>=0&&count<=24-transferPrefix;}
 static bool ExcessTransferSteps(){
   if(leg!=0||afterTransfer||route.Length<2||!SelectionRequest(route.Last()))return false;
   return route.Length-1+TransferParts(route.Last()).Length>24;
 }
 static volatile SelectionBatch batch;
 static DraftReview ActiveWriteReview{
   get{var current=batch;return reviewingDraft??(current==null?null:current.review);}
 }
 static bool afterTransfer;
 static string WrittenScroll(string command){
   return IsScroll(command)?(command.Contains("上")?"up":"down"):ScrollGoal(command);
 }
 static bool WrittenRouteCurrent(){
   return afterTransfer&&batch!=null&&batch.destination!=null&&batch.plans.Count==0&&
     selection==null&&batch.Unedited()&&batch.ReturnCurrent()&&input.Text.Length==0&&leg>=0&&leg<route.Length&&
     route.SequenceEqual(batch.navigation)&&
     (leg==0||target==batch.destination.handle&&pid==batch.destination.process);
 }
 static bool WrittenScrollMatches(Reply reply){
   return WrittenRouteCurrent()&&leg>0&&reply.action=="scroll"&&reply.text!=null&&
     WrittenScroll(CurrentTask())==reply.text&&!reply.fromModel&&background==null;
 }
 // A denied switch must never re-submit the original transfer or let a
 // navigation-only continuation fall back to a model-generated action.
 static bool WrittenNavigationNeedsFocus(){
   return afterTransfer&&batch!=null&&batch.destination!=null&&selection==null&&
     batch.plans.Count==0&&leg==0&&route.Length>1&&WindowLabel(route[0]).Length>0&&
     (!Check("auto")||route.Skip(1).Any(s=>WrittenScroll(s)!=null));
 }
 static bool ContinueWrittenNavigation(Shared exact){
   if(!WrittenRouteCurrent()||
      selection!=null||leg!=0||route.Length<2||WindowLabel(route[0]).Length==0||
      exact==null||exact.handle!=batch.destination.handle||exact.process!=batch.destination.process||
      exact.name!=batch.destination.name||!route.SequenceEqual(batch.navigation))return false;
   waitingFocus=null;focusTail=null;focusWait=null;background=null;
   Select(exact);leg=1;steps.Add("切换到 "+exact.name);
   return true;
 }
 static void ResumeWrittenNavigation(Shared destination){
   if(focusWait==null||!focusWait.Valid()||!WrittenRouteCurrent()||!SameWindow(destination,batch.destination)||!ValidWindow(destination)){
     End("已填写，等待已超时或目标窗口已改变");return;
   }
   try{
     var exact=FindWindow(WindowLabel(CurrentTask()));
     if(FrontApp()!=destination.handle){
       status.Text="已填写，请先切到「"+destination.name+"」再继续";return;
     }
     if(!CanCommit(seq)||!focusWait.Valid()||!ContinueWrittenNavigation(exact)){End("已填写，无法确认原目标，已停止导航");return;}
     Next();
   }catch(Exception){End("已填写，无法核对目标，已停止导航");}
 }
 // A refused last switch leaves no writes or navigation to replay. Observe
 // only the requested destination, and only while this exact pause is live.
 sealed class WrittenWindowWait {
   readonly int token=seq;
   internal readonly int start=Environment.TickCount;
   readonly DateTime until=DateTime.UtcNow.AddSeconds(60);
   internal bool Current{get{return token==seq&&paused&&busy&&afterTransfer;}}
   internal bool Live(int now){return SelectionPlan.ReviewLive(start,now,until,DateTime.UtcNow);}
   internal bool Ready(Shared expected,Shared exact,Func<Shared,bool> valid,Func<IntPtr> front,Func<bool> pressed){
     return Current&&SameWindow(expected,exact)&&WrittenRouteCurrent()&&SameWindow(expected,batch.destination)&&
       valid(expected)&&front()==expected.handle&&!pressed()&&Current&&WrittenRouteCurrent()&&
       SameWindow(expected,batch.destination)&&CanCommit(token)&&Live(Environment.TickCount);
   }
 }
 static async void WaitForWrittenWindow(Shared destination){
   if(!WrittenRouteCurrent()||!SameWindow(destination,batch.destination)||
      leg+1!=route.Length||WindowLabel(CurrentTask()).Length==0||
      destination.handle!=batch.destination.handle||destination.process!=batch.destination.process){
     Pause("窗口未切换，请核对目标");return;
   }
   background=null;
   Pause("已填写并核对。60 秒内切到「"+destination.name+"」即可完成，也可重试切换");
   var wait=new WrittenWindowWait();
   var expected=CopyWindow(destination);
   Btn("approve").Content="重试切换";
   int stable=0;
   while(true){
     await Task.Delay(140);
     if(!wait.Current||!bar.IsVisible)return;
     if(!WrittenRouteCurrent()){End("已填写，指令已变化，停止切换");return;}
     if(!wait.Live(Environment.TickCount)){End("已填写，等待切换超时");return;}
     try{
       if(!ValidWindow(destination)){End("已填写，目标窗口已改变，停止切换");return;}
       if(GetForegroundWindow()!=destination.handle||input.Text.Length!=0||MousePressed()){
         stable=0;continue;
       }
       if(++stable<2)continue;
       var exact=FindWindow(WindowLabel(CurrentTask()));
       if(!wait.Ready(expected,exact,ValidWindow,GetForegroundWindow,MousePressed)){
         if(wait.Current)End("已填写，无法确认目标窗口");return;
       }
       paused=false;Select(expected);FinishLeg("已填写并核对，已切换到 "+expected.name);return;
     }catch(Exception){if(wait.Current)End("已填写，无法核对当前窗口");return;}
   }
 }
 static string[] TransferParts(string text){
   text=text.Replace(" ","").Trim('。','，','？','！','、');
   var parts=new List<string>();
   int start=0;
   bool continuation=false;
   foreach(var split in ClauseBreaks(text,true).Concat(new[]{Tuple.Create(text.Length,0)})){
     var part=text.Substring(start,split.Item1-start);
     if(start>0&&part.StartsWith("再"))part=part.Substring(1);
     if(part.Length>0){parts.Add(part);continuation=false;}
     if(split.Item2>1){
       if(continuation||parts.Count==0)throw new FormatException("填写步骤不完整，请补全指令");
       continuation=true;
     }
     start=split.Item1+split.Item2;
   }
   if(continuation)throw new FormatException("请补全填写后的步骤，或去掉末尾连接词");
   return parts.ToArray();
 }
 // Keep 的 inside a quoted window title. An explicitly quoted field
 // called 输入框 must never become the unnamed-field wildcard.
 const string TransferName=@"(?:“[^”]+”|「[^」]+」|『[^』]+』|‘[^’]+’|""[^""]+""|[^“”「」『』‘’""]+?)";
 static string TransferLabel(string raw){
   return raw.Length>1&&"“「『‘\"".IndexOf(raw[0])>=0?raw.Substring(1,raw.Length-2):raw;
 }
 static Match TransferTarget(string part){
   return Regex.Match(part,@"^(?:再|并)?(?<verb>"+PutVerb+@")(?<to>"+TransferName+@")(?:的(?<field>"+TransferName+@"))?$");
 }
 static Match TransferSource(string part){
   return Regex.Match(part,@"^(?:请)?(?:帮我)?(?:把|将)?(?:(?<from>"+TransferName+@")(?:里|中|上|的))??(?:当前)?"+SelectionNoun+@"(?<tail>"+PutVerb+@".+)$");
 }
 static string TransferField(string raw){
   return raw=="输入框"||raw=="文本框"?"":TransferLabel(raw);
 }
 static TableQuery SelectionCell(string label,bool append){
   var address=TableQuery.Parse(label);
   if(address!=null?append:TableQuery.Reserved(label))
     throw new FormatException("请用“填到窗口名的第2行第3列”指定单个单元格，不支持追加");
   return address;
 }
 static void PresentTransfer(){
   var plan=batch.plans[batch.next];
   if(!batch.Current(plan))throw new Exception("指令或共享窗口已变化，请重新指定");
   if(plan.started||plan.dispatched)throw new Exception("已尝试上次写入，为避免重复请先检查目标");
   bool firstReview=plan.BeginReview();
   selection=plan;pending=new Reply{action="selection",seq=seq};confirmingWrite=false;
   var count=batch.plans.Count;
   var progress=count==1?"":(batch.next+1)+" / "+count+"  ·  ";
   var verb=plan.append?(plan.newLine?"另起一行追加":"追加"):plan.old.Length>0?"替换原有 "+plan.old.Length+" 字":"填入";
   if(plan.AlreadyMatches)verb="核对相同内容";
   status.Text=progress+"从「"+plan.from.name+"」"+verb+" → 「"+plan.to.name+"」"+ReviewFieldName(plan.field.originalName??plan.field.name,plan.old)+
     (batch.navigation.Length>0?"\n填写后还将"+String.Join("，",batch.navigation):"")+
     (batch.returnWindow==null?"":"\n最后返回「"+batch.returnWindow.name+"」")+
     "\n不按回车。请在"+(firstReview?" 60 秒内":"原确认期限内")+"核对以下 "+plan.text.Length+" 字\n"+plan.text;
   if(plan.rich!=null)status.Text="Word 正文末尾追加 · 只保留基本字符格式和网页链接，字体、颜色和段落样式不保留\n"+
     plan.rich.Description+"\n"+status.Text;
   if(TableQuery.Parse(plan.label)!=null&&!plan.AlreadyMatches)
     status.Text="只写入当前单元格。目标应用可能自动保存。\n"+status.Text;
   if(plan.reviewAgain)status.Text="上次读取暂时失败，本处未写入。手动确认后重新核对一次\n"+status.Text;
   Btn("approve").Content=plan.AlreadyMatches?"仅核对":plan.append?"确认追加":plan.old.Length>0?"确认替换":"确认填写";
   Panel("controls",true);
   var prompt=status.Text;var button=Btn("approve").Content;
   var owner=batch;var reply=pending;var index=batch.next;
   var unchanged=plan.Freeze();
   var navigation=owner.navigation.ToArray();
   var audio=new LaunchAudio();
   var review=owner.review=owner.rich?null:new DraftReview();
   owner.editable=()=>batch==owner&&busy&&selection==plan&&owner.AtStep(index,count,plan)&&
     owner.request==requestGeneration&&owner.restricted==pinned&&owner.command==task&&
     unchanged()&&navigation.SequenceEqual(owner.navigation)&&!plan.started&&!plan.dispatched&&plan.InReview()&&
     Shown("controls")&&(paused?pending==null&&review!=null&&review.suspended==seq&&review.pausePrompt==status.Text&&
       Object.Equals(Btn("approve").Content,"继续"):pending==reply&&reply.seq==seq&&reply.action=="selection"&&
       status.Text==prompt&&Object.Equals(button,Btn("approve").Content));
   batch.displayed=()=>batch==owner&&selection==plan&&pending==reply&&reply.seq==seq&&
     (review==null||owner.review==review&&!review.changing)&&
     owner.AtStep(index,count,plan)&&
     audio.Current()&&unchanged()&&navigation.SequenceEqual(owner.navigation)&&
     !plan.started&&!plan.dispatched&&plan.InReview()&&owner.Current(plan)&&
     status.Text==prompt&&Object.Equals(button,Btn("approve").Content);
 }
 // Keep the original (possibly quoted) lookup key. A later reference must
 // resolve to the same window, including when navigation resumes after a pause.
 static string TransferReference(string raw,List<string> names,List<SelectionPlan> plans,Func<string,Shared> resolve,out Shared targetWindow){
   int index;
   if(Regex.IsMatch(raw,@"^(?:同一个|同一|刚才填写的|刚填的|上一个目标|最后一个目标)窗口$"))
     index=plans.Count-1;
   else{
     var m=Regex.Match(raw,@"^第([一二两三四五六七八九十百零0-9]+)个目标窗口$");
     if(!m.Success){targetWindow=resolve(TransferLabel(raw));return raw;}
     int number=Ordinal("第"+m.Groups[1].Value+"个");
     var distinct=Enumerable.Range(0,plans.Count).GroupBy(i=>plans[i].to.handle).Select(group=>group.First()).ToArray();
     index=number<1||number>9||number>distinct.Length?-1:distinct[number-1];
   }
   if(index<0)throw new FormatException("本次没有对应的填写目标，请明确指定窗口名");
   string key=names[index];
   targetWindow=resolve(TransferLabel(key));
   if(!SameWindow(plans[index].to,targetWindow))
     throw new InvalidOperationException("引用的填写目标已变化，请重新指定");
   return key;
 }
 static SelectionBatch BindSelectionBatch(Func<string,Shared> resolve){
   if(TableQuery.SplitNumber(task))throw new FormatException("请明确单元格的行号和列号，数字中间不能有空格");
   bool rich=WordCopy.Intent(task);
   var parts=TransferParts(rich?WordCopy.Command(task):task);
   if(rich&&parts.Length!=1)throw new FormatException("保留格式时请单独指定一个 Word 目标");
   if(!TransferFits(parts.Length))throw new Exception("切换、填写和后续导航合计不能超过 24 步");
   if(WindowReturn(parts.Last())!=ReturnTo.None&&windowTrail==null)
     windowTrail=new WindowTrail(TrailIdentity);
   var first=TransferSource(parts[0]);
   if(!first.Success)throw new Exception("请说“把选中的文字填到目标窗口的备注”");
   var name=first.Groups["from"].Value;
   string sourceName=name==""||name=="这"||name=="这里"||name=="当前窗口"||name=="当前应用"?null:TransferLabel(name);
   var from=sourceName==null?CurrentSource():resolve(sourceName);
   if(from==null)throw new Exception("未找到来源窗口");
   from=CopyWindow(from);
   parts[0]=first.Groups["tail"].Value;
   var prepared=new SelectionBatch{preparing=true,rich=rich,resolveWindow=resolve};
   prepared.sourceCurrent=()=>sourceName==null?SameWindow(from,TrailIdentity(from.handle)):SameWindow(from,resolve(sourceName));
   var names=new List<string>();
   // Resolve all destinations before the first asynchronous provider read.
   // A later same-title window must not inherit a slot in this batch.
   foreach(var part in parts){
     int index=prepared.plans.Count;
     if(index>0&&WindowLabel(part)!=""){
       var tail=parts.Skip(index).ToArray();
       string raw=Regex.Replace(part,@"^(?:切换到|切到|切换至|转到|切换窗口到)","");
       Shared dest;
       string key=TransferReference(raw,names,prepared.plans,resolve,out dest);
       if(key!=raw)tail[0]="切换到"+key;
       if(WindowLabel(tail[0])!=TransferLabel(key))throw new FormatException("请用完整窗口名指定切换目标");
       prepared.PlanNavigation(tail,dest,windowTrail);
       break;
     }
     var instruction=index==0?part:Regex.Replace(part,@"^(?:再|并)?(?:把|将)(?:它|这段文字|这段|这些文字|同一段文字)(?="+PutVerb+@")","");
     instruction=Regex.Replace(instruction,@"^((?:再|并)?"+PutVerb+@")(?:刚才填写的|刚填的)窗口(?=的|$)","${1}同一窗口");
     var match=TransferTarget(instruction);
     if(!match.Success)throw new Exception("请用“然后追加到窗口名的备注”指定下一个目标");
     if(!match.Groups["field"].Success&&TableQuery.Reserved(match.Groups["to"].Value)&&
        TransferLabel(match.Groups["to"].Value)==match.Groups["to"].Value)
       throw new FormatException("请在窗口名后用“的第2行第3列”指定单元格");
     Shared to;
     var targetKey=TransferReference(match.Groups["to"].Value,names,prepared.plans,resolve,out to);
     if(targetKey!=match.Groups["to"].Value)prepared.lastReference=index;
     var targetName=TransferLabel(targetKey);
     if(to==null)throw new Exception("未找到第 "+(index+1)+" 个目标窗口");
     if(to.handle==from.handle)throw new Exception("请确认来源和目标是两个不同窗口");
     var expected=CopyWindow(to);
     names.Add(targetKey);
     var label=TransferField(match.Groups["field"].Value);
     var verb=match.Groups["verb"].Value;
     if(rich&&match.Groups["field"].Success&&label!="正文")throw new FormatException("保留格式仅支持追加到 Word 正文");
     var address=SelectionCell(label,rich||verb.EndsWith("追加到",StringComparison.Ordinal));
     if(address!=null)label=address.Label;
     if(address!=null&&prepared.plans.Any(p=>p.to.handle==expected.handle&&p.label==label))
       throw new FormatException("同一单元格重复出现，请核对目标");
     prepared.plans.Add(new SelectionPlan{from=CopyWindow(from),to=CopyWindow(expected),label=label,
       append=rich||verb.EndsWith("追加到",StringComparison.Ordinal),newLine=verb.StartsWith("另起一行",StringComparison.Ordinal),
       bound=()=>SameWindow(expected,resolve(targetName))&&prepared.sourceCurrent()});
   }
   return prepared;
 }
 static async Task PreviewSelection(int token,Func<string,Shared> resolve=null,
     Func<Shared,Shared,string,SelectionPlan> read=null){
   if(batch!=null&&!batch.preparing){PresentTransfer();return;}
   var scope=new PageRead();
   // Pause may interrupt the first read. Keep the original identities but
   // require a fresh read of each selection and prior value on resume.
   var prepared=batch??BindSelectionBatch(resolve??FindWindow);
   if(read==null){
     if(prepared.rich)read=WordCopy.Read;else read=ReadSelection;
   }
   prepared.readPlan=read;
   if(!scope.Valid()||prepared.plans.Any(p=>!prepared.Current(p)))
     throw new Exception("来源或目标已变化，请重新指定");
   batch=prepared;
   for(int index=0;index<prepared.plans.Count;index++){
     var slot=prepared.plans[index];
     if(!scope.Valid()||!prepared.Current(slot))throw new Exception("读取前窗口或指令已变化，请重新指定");
     var work=WindowRead(slot.from.handle,()=>read(CopyWindow(slot.from),CopyWindow(slot.to),slot.label));
     if(!await ProviderReady(work,8000)){throw new Exception("读取选区超时");}
     var plan=await work;
     if(token!=seq||batch!=prepared)return;
     if(!scope.Valid()||!prepared.Current(slot)||!SameWindow(slot.from,plan.from)||!SameWindow(slot.to,plan.to)||
        slot.label!=plan.label||prepared.rich!=(plan.rich!=null))throw new Exception("读取期间窗口或指令已变化，请重新指定");
     if(index>0&&!SameSource(prepared.plans[0],plan))throw new Exception("来源选区发生变化，请重新指定");
     if(slot.source!=null&&!SameTransfer(slot,plan))throw new Exception("暂停期间选区或目标已变化，请重新指定");
     if(prepared.plans.Take(index).Any(x=>x.to.handle==plan.to.handle&&x.fieldId.SequenceEqual(plan.fieldId)))
       throw new Exception("同一输入框重复出现，请核对目标或单元格");
     plan.append=slot.append;plan.newLine=slot.newLine;plan.bound=slot.bound;
     PrepareOutput(plan);
     prepared.plans[index]=plan;
   }
   if(token!=seq||batch!=prepared)return;
   prepared.preparing=false;PresentTransfer();
 }
 static async void ChangeTransfer(DraftReview review,string text,bool voice){
   var owner=batch;var old=selection;int token=seq;
   if(review==null||owner==null||review!=owner.review||old==null)return;
   try{
     var change=new DraftQuery{table=TableQuery.Parse(old.label),field=old.label}.Revise(text);
     if(change==null||owner.rich||owner.revising||!voice&&review.changing||!owner.AcceptEdit(voice)||!owner.Current(old))
       throw new InvalidOperationException();
     owner.revising=true;pending=null;paused=false;cancelledOnPause=null;pausedView=null;
     token=++seq;Panel("controls",false);
     var scope=new PageRead();
     var unchanged=old.Freeze();
     int index=owner.next;
     var dest=CopyWindow(old.to);
     string label=change.table==null?old.label:change.field;
     Func<bool> bound=old.bound;
     if(change.window!=null){
       // A redirected slot may otherwise silently change the meaning of
       // later references or leave a switch pointing at the old window.
       if(Regex.IsMatch(change.window,@"同一|目标窗口|刚填|刚才填"))throw new InvalidOperationException();
       var found=owner.resolveWindow(change.window);
       if(found==null)throw new InvalidOperationException();
       dest=CopyWindow(found);
       if(!SameWindow(old.to,dest)&&(owner.lastReference>index||owner.navigation.Length!=0))
         throw new InvalidOperationException();
       if(dest.handle==old.from.handle||pinned&&!shared.Any(w=>SameWindow(w,dest)))throw new InvalidOperationException();
       label=change.field;
       bound=()=>owner.sourceCurrent()&&SameWindow(dest,owner.resolveWindow(change.window));
     }
     var address=SelectionCell(label,change.append||change.newLine);
     if(address!=null)label=address.Label;
     if(!bound()||!scope.Valid())throw new OperationCanceledException();
     status.Text="正在重新核对本处选区和目标";
     var work=WindowRead(old.from.handle,()=>owner.readPlan(CopyWindow(old.from),CopyWindow(dest),label));
     if(!await ProviderReady(work,8000))throw new TimeoutException();
     var fresh=await work;
     if(token!=seq||batch!=owner)return;
     if(!scope.Valid()||selection!=old||!unchanged()||!old.InReview()||
        owner.next!=index||owner.plans[index]!=old||!owner.Current(old)||!bound()||
        !SameSource(old,fresh)||!SameWindow(dest,fresh.to)||fresh.label!=label||fresh.rich!=null||
        fresh.started||fresh.dispatched||SameWindow(old.to,dest)&&old.label==label&&!SameTransfer(old,fresh)||
        owner.plans.Where((p,i)=>i!=index).Any(p=>p.to.handle==dest.handle&&
          (address!=null&&p.label==label||SameTransferId(p.fieldId,fresh.fieldId))))
       throw new OperationCanceledException();
     fresh.append=change.append;fresh.newLine=change.newLine;fresh.bound=bound;
     PrepareOutput(fresh);
     fresh.InheritReview(old);
     owner.plans[index]=fresh;owner.revising=false;PresentTransfer();
   }catch(Exception){
     if(token==seq&&batch==owner)End("本处改口未通过核对，未填写当前目标。请重新指定剩余操作");
   }
 }
 static void PrepareOutput(SelectionPlan plan){
   string prefix=plan.append?plan.old:"";
   string insert=(plan.newLine&&prefix.Length>0?Environment.NewLine:"")+plan.text;
   if(plan.targetNote!=null)insert=Regex.Replace(insert,@"\r\n|\r|\n",Environment.NewLine);
   plan.output=prefix+insert;
 }
 static bool SameSource(SelectionPlan a,SelectionPlan b){
   return SameWindow(a.from,b.from)&&(a.sourceNote==null)==(b.sourceNote==null)&&
     SameTransferId(a.sourceId,b.sourceId)&&a.text==b.text&&SameTransferItem(a.source,b.source);
 }
 static void PausedTransfer(){
   status.Text="已暂停 · 已核对 "+batch.next+" 处，继续时只处理剩余步骤";
   Btn("approve").Content="继续";Panel("controls",true);
 }
 static void AdvanceTransfer(){
   batch.review=null;
   selection=null;ClearMarkers();
   var completed=++batch.next;
   if(!batch.Unedited()){End("输入或共享范围已改变，停止后续操作",verifyResult:true);return;}
   if(completed<batch.plans.Count){if(paused)PausedTransfer();else PresentTransfer();return;}
   if(batch.destination==null){
     if(batch.rich){End("已追加并核对 Word 正文、基本字符格式和链接，未主动保存");return;}
     var skipped=batch.plans.Count(p=>p.AlreadyMatches);
     if(skipped>0){End("已核对 "+completed+" 处，其中 "+skipped+" 处内容相同，未重复填写");return;}
     End("已填写并核对"+(completed>1?" "+completed+" 处":"")+"，未按回车");return;
   }
   if(!ValidWindow(batch.destination)){End("目标窗口已变化，停止后续导航",verifyResult:true);return;}
   if(!batch.ReturnCurrent()){End("返回窗口已变化，停止后续导航",verifyResult:true);return;}
   StartWrittenNavigation();
   if(paused)PausedTransfer();else Next();
 }
 static void StartWrittenNavigation(){
   if(afterTransfer||batch==null||selection!=null||batch.next==0||batch.next!=batch.plans.Count||
      batch.destination==null||batch.navigation.Length==0||!batch.Unedited()||!batch.ReturnCurrent())
     throw new InvalidOperationException("填写进度或窗口已变化，已停止后续操作");
   batch.RetireWrites();
   route=batch.navigation.ToArray();leg=0;task=String.Join("然后",route);
   afterTransfer=true;steps.Clear();confirmingWrite=false;
 }
}
