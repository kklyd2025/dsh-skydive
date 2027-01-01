using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

partial class Dive {
 static readonly Dictionary<string,string> goalNames=new Dictionary<string,string>{
   {"focus","聚焦"},{"expand","展开"},{"collapse","折叠"},{"select","选中"},
   {"check","勾选"},{"uncheck","取消勾选"}
 };
 static string MarkedAction(Item item,Func<Item,ExpandCollapseState?> inspect){
   if(item.kind!="MenuItem")return "click";
   ExpandCollapseState? state;
   if(inspect!=null)state=inspect(item);
   else{
     if(item.element==null)return null;
     object pattern;
     if(!item.element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern,out pattern))return "click";
     state=((ExpandCollapsePattern)pattern).Current.ExpandCollapseState;
   }
   if(!state.HasValue||state==ExpandCollapseState.LeafNode)return "click";
   return state==ExpandCollapseState.Expanded||state==ExpandCollapseState.Collapsed?"expand":null;
 }
 static bool ControlGoal(string action){return action!=null&&goalNames.ContainsKey(action);}
 static bool CanTarget(string action,string kind){
   if(String.IsNullOrEmpty(kind)||kind=="OCR"||kind=="图像")return false;
   switch(action){
     case "check":case "uncheck":return kind=="CheckBox";
     case "select":return new[]{"ListItem","TabItem","RadioButton","TreeItem","DataItem"}.Contains(kind);
     case "focus":case "key":case "expand":case "collapse":return kind!="Text";
   }
   return false;
 }
 static readonly Regex namedGoal=new Regex(@"\A(取消勾选|勾选|展开|折叠|收起|聚焦到|聚焦|选中)(.{1,92})\z");
 static readonly Regex namedKey=new Regex(@"\A在(.{1,92}?)(?:中|上)?按(?:下)?([a-zA-Z0-9+]+)\z");
 static bool IsControlClause(string command){
   return namedGoal.IsMatch(command)||namedKey.IsMatch(command);
 }
 static Reply ControlCommand(string command,List<Item> items){
   var clause=ClauseCommand(command);
   if(!IsControlClause(clause)||ReadingQuestion(command)||SpokenControl(command)!=""||
      SelectionRequest(command)||RefersToMark(clause))return null;
   var key=namedKey.Match(clause);
   var goal=namedGoal.Match(clause);
   string label=key.Success?key.Groups[1].Value:goal.Groups[2].Value;
   if(label.IndexOfAny(windowQuotes)>=0){
     if(!Regex.IsMatch(label,@"\A"+TransferName+@"\z"))return null;
     label=TransferLabel(label);
   }
   string action="key",value=null;
   if(key.Success){
     value=key.Groups[2].Value.ToLowerInvariant();
     if(!keyPlans.ContainsKey(value))return new Reply{action="answer",message="该按键组合不在支持范围内。"};
   }else{
     string verb=goal.Groups[1].Value;
     if(verb=="聚焦到")verb="聚焦";
     if(verb=="收起")verb="折叠";
     action=goalNames.Single(x=>x.Value==verb).Key;
   }
   var matches=items.Where(x=>CanTarget(action,x.kind)&&!SensitiveField(x.name)&&
     (x.originalName??x.name)==x.name&&String.Equals(Normal(x.name),Normal(label),StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
   if(matches.Length!=1)return matches.Length==0?null:
     new Reply{action="answer",message="有多个同名控件，请先指定唯一目标。"};
   return new Reply{action=action,id=matches[0].id,text=value};
 }
 // Only keep the edit delta in the reply and in model-visible step history.
 static string MergeEdit(string action,string original,string delta){
   if(action=="fill")return delta;
   if((action!="append"&&action!="prepend")||original==null||original.Length>4096||
      String.IsNullOrWhiteSpace(delta)||delta.Length>2000||
      Regex.IsMatch(delta,@"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F-\x9F\u202A-\u202E\u2066-\u2069]"))
     throw new Exception("无法安全合并文本，请核对内容和输入框长度");
   return action=="append"?original+delta:delta+original;
 }
 internal sealed class GoalPreview {
   internal int[] runtime;
   internal string action;
   internal bool achieved;
   internal bool Same(GoalPreview other){
     return other!=null&&runtime!=null&&runtime.Length!=0&&other.runtime!=null&&
       runtime.SequenceEqual(other.runtime)&&action==other.action;
   }
 }
 static GoalPreview InspectGoal(Item item,string action,IntPtr handle,int process,out Action apply){
   apply=null;
   var element=item.element;
   if(element==null||!CanTarget(action,item.kind)||!PlainField(item,process)||!InWindow(element,handle))
     throw new Exception("请重新指定可读取的非敏感控件");
   var result=new GoalPreview{action=action,runtime=element.GetRuntimeId()};
   if(result.runtime==null||result.runtime.Length==0)throw new Exception("无法核对控件身份");
   object provider;
   if(action=="focus"||action=="key"){
     if(!element.Current.IsKeyboardFocusable)throw new Exception("控件无法获得键盘焦点");
     result.achieved=element.Current.HasKeyboardFocus;
     apply=element.SetFocus;
   }else if(action=="expand"||action=="collapse"){
     if(!element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern,out provider))throw new Exception("控件不支持展开或折叠");
     var pattern=(ExpandCollapsePattern)provider;
     var state=pattern.Current.ExpandCollapseState;
     if(state!=ExpandCollapseState.Collapsed&&state!=ExpandCollapseState.Expanded)
       throw new Exception("无法核对当前展开状态");
     result.achieved=(state==ExpandCollapseState.Expanded)==(action=="expand");
     if(action=="expand")apply=pattern.Expand;else apply=pattern.Collapse;
   }else if(action=="select"){
     if(!element.TryGetCurrentPattern(SelectionItemPattern.Pattern,out provider))throw new Exception("控件无法单独选中");
     var pattern=(SelectionItemPattern)provider;
     result.achieved=pattern.Current.IsSelected;
     apply=pattern.Select;
   }else{
     if(!element.TryGetCurrentPattern(TogglePattern.Pattern,out provider))throw new Exception("控件不支持切换");
     var pattern=(TogglePattern)provider;
     var state=pattern.Current.ToggleState;
     if(state!=ToggleState.Off&&state!=ToggleState.On)throw new Exception("勾选状态不确定");
     result.achieved=(state==ToggleState.On)==(action=="check");
     apply=pattern.Toggle;
   }
   return result;
 }
 static bool CommitGoal(GoalPreview approved,Func<GoalPreview> read,Action act,Func<bool> current,Action wait){
   if(!current())throw new OperationCanceledException();
   var actual=read();
   if(!approved.Same(actual)||!current())throw new OperationCanceledException();
   if(actual.achieved)return true;
   if(approved.achieved)throw new Exception("目标状态已改变，请重新确认");
   act();
   for(int i=0;i<6;i++){
     if(i!=0)wait();
     if(!current())throw new OperationCanceledException();
     actual=read();
     if(!approved.Same(actual)||!current())throw new OperationCanceledException();
     if(actual.achieved)return true;
   }
   return false;
 }
 static bool DispatchGoal(NavigationCall call,GoalPreview approved,Func<GoalPreview> read,Action apply,
     Func<bool> valid,Action wait){
   Func<bool> current=()=>call.Current()&&valid()&&call.Current();
   return CommitGoal(approved,read,()=>{
     if(!current())throw new OperationCanceledException();
     call.Dispatch();
     apply();
   },current,wait);
 }
 static async System.Threading.Tasks.Task ApplyGoal(Reply reply,Item item,int token,Func<bool> landing){
   var handle=target;int process=pid;var area=view.area;var inputStamp=baseline;
   if(!confirmingWrite||handle==IntPtr.Zero||token!=seq)throw new OperationCanceledException();
   var call=navigating=new NavigationCall(label:goalNames[reply.action],landing:landing);
   try{
     Func<bool> valid=()=>target==handle&&pid==process&&GetForegroundWindow()==handle&&Bounds(handle)==area&&
          LastInput()==inputStamp&&!MousePressed();
     bool reached=await call.Run(()=>{
       Action apply=null;
       return DispatchGoal(call,reply.goal,()=>InspectGoal(item,reply.action,handle,process,out apply),
         ()=>apply(),valid,()=>Thread.Sleep(75));
     });
     if(token!=seq||!busy||paused||navigating!=call)return;
     if(!reached||!valid()||!call.Current()){
       End("未核实目标状态，请检查应用。没有重复操作。");return;
     }
     navigating=null;
     confirmingWrite=false;
     string outcome="已核对 · "+goalNames[reply.action]+"「"+item.name+"」";
     steps.Add(outcome);Receipt(reply.action,"verified",AgentRunning?AgentTask.Anchor(item,view):null);
     if(leg<route.Length){FinishLeg(outcome);return;}
     if(!reply.fromModel){End(outcome);return;}
     status.Text=outcome;
     await System.Threading.Tasks.Task.Delay(Delay);
     if(token==seq&&busy&&!paused)Next();
   }catch(Exception){
     if(token==seq&&busy)End("控件或输入状态已变化，无法核实结果，请检查应用。没有重复操作。");
   }
 }
 // A pending preview binds one operation, the visible description and
 // the observed window. It cannot silently accept edits or another target.
 static Func<bool> BindControlApproval(Reply reply,string prompt){
   var action=reply.action;var text=reply.text;int id=reply.id,request=requestGeneration;
   var scope=view;var handle=target;var process=pid;var fixedWindow=pinned;
   var command=task;var mode=reply.editMode;var preview=reply.previewFill;
   var snapshot=preview==null?null:preview.Snapshot();
   var range=reply.previewRange;
   var rangeSnapshot=range==null?null:range.Snapshot();
   int started=Environment.TickCount,edits=inputChanges,ticket=seq;
   var expires=DateTime.UtcNow.AddSeconds(60);
   return ()=>reply==pending&&reply.action==action&&reply.id==id&&reply.text==text&&
     ticket==seq&&command==task&&edits==inputChanges&&mode==reply.editMode&&preview==reply.previewFill&&
     (preview==null||preview.Current()&&snapshot.Matches(preview))&&
     range==reply.previewRange&&(range==null?action!="range":rangeSnapshot.Matches(range))&&
     request==requestGeneration&&scope==view&&target==handle&&pid==process&&fixedWindow==pinned&&
     input.Text.Length==0&&status.Text==prompt&&SelectionPlan.ReviewLive(started,Environment.TickCount,expires,DateTime.UtcNow);
 }
}
