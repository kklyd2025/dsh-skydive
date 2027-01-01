using System;
using System.Linq;
using System.Text.RegularExpressions;

partial class Dive {
 // A window outside the current scope needs an exact user-supplied name
 // and a fresh click. Never send a list of other desktop windows.
 static bool CanRequestWindow(){
   return AgentRunning&&!pinned&&!answerOnly&&windowTrail==null&&draft==null&&
     !afterTransfer&&background==null&&browserPage==null&&launchQuestion==null&&activeLookup==null&&
     (launchPage==null||agentTask.Manual)&&
     route.Length==0&&target!=IntPtr.Zero&&shared.Count<9;
 }
 static bool CanRequestApplication(){
   return CanRequestWindow()&&appHost!=null&&appHost.find!=null&&appHost.activate!=null&&
     batch==null&&pending==null&&!CheckingWrite&&!agentTask.Exhausted&&agentTask.CanLaunchMore;
 }
 static async System.Threading.Tasks.Task RequestApplication(Reply a,PageRead read,Observation source){
   var name=a.appLabel;
   var query=String.IsNullOrWhiteSpace(name)?null:AppQuery.Parse("启动应用"+name);
   if(!a.fromModel||!CanRequestApplication()||source==null||read==null||read!=agentTask.scope||
      !read.Valid(false)||!agentTask.Owns(task)||query==null||query.label!=name||
      !agentTask.NamesTarget(name)||SensitiveField(name)||a.carryId.HasValue){
     End("无法从当前任务核对应用名称，未启动");return;
   }
   int token=seq;
   var owner=agentTask;
   var hits=appHost.namedWindows(name);
   if(seq!=token||!busy||paused||agentTask!=owner)return;
   if(!source.Current()||!read.Valid(false)){
     if(seq==token&&busy&&!paused)End("原窗口或授权已变化，未启动");return;
   }
   if(seq!=token||!busy||paused||owner!=agentTask)return;
   // Existing windows and new activations have distinct consent paths.
   if(hits.Count!=0){RequestWindow(a,read,source);return;}
   if(!owner.MayLaunch(name)){owner.Ask("application",source);return;}
   query.tail=task;
   applicationRequest=new AppRequest{query=query,agentLaunch=true,continuing=owner,
     originalRead=read,originWindow=source};
   await ResolveApplication(token,applicationRequest);
 }
 internal sealed class WindowProposal {
   readonly AgentTask owner=agentTask;
   readonly int request=requestGeneration,created=Environment.TickCount;
   readonly PageRead permission;
   readonly string label;
   readonly Shared destination;
   internal readonly string prompt;
   internal WindowProposal(string name,Shared selected,WindowExcerpt excerpt){
     label=name;destination=CopyWindow(selected);permission=owner.scope;
     prompt="切换并共享「"+selected.name+"」？\n"+Scope()+"，后续操作逐次确认。60 秒内手动确认。"+(excerpt==null?"":excerpt.Notice());
   }
   internal bool Expired(){return unchecked((uint)(Environment.TickCount-created))>=60000;}
   internal bool Current(){
     return request==requestGeneration&&owner==agentTask&&owner.Owns(task)&&
       !Expired()&&CanRequestWindow()&&
       permission==owner.scope&&permission.command==task&&permission.SameScope()&&
       target!=destination.handle&&status.Text==prompt;
   }
   internal bool Unique(){
     if(!Current())return false;
     var hits=appHost.namedWindows(label);
     return hits.Count==1&&SameWindow(destination,hits[0])&&Current();
   }
   internal Shared Destination(){return CopyWindow(destination);}
   internal void Commit(){
     // Called only after verified focus. Publish the new scope atomically.
     shared.Add(CopyWindow(destination));
     owner.RequireManual();
     ExecutionTrail.Record("已核对目标窗口");
   }
 }
 static void RequestWindow(Reply a,PageRead permission,Observation source){
   string name=a.appLabel;
   if(!a.fromModel||!CanRequestWindow()||source==null||permission==null||
      permission!=agentTask.scope||!permission.Valid(false)||String.IsNullOrWhiteSpace(name)||
      !Regex.IsMatch(name,@"\A[\p{L}\p{Nd}][\p{L}\p{Nd} .+#()（）_-]{1,63}\z")||
      name!=name.Trim()||!agentTask.NamesTarget(name)||SensitiveField(name)){
     End("无法从原任务核对窗口名，未扩大共享范围");return;
   }
   int token=seq;
   var hits=appHost.namedWindows(name);
   if(token!=seq||!busy||paused)return;
   bool current=source.Current();
   if(token!=seq||!busy||paused)return;
   if(!current||!permission.Valid(false)){End("来源或共享范围已改变，未切换");return;}
   if(hits.Count!=1){
     agentTask.Ask("application",source);return;
   }
   var to=hits[0];
   if(!agentTask.CanSwitchTo(to)||shared.Any(w=>w.handle==to.handle)||to.handle==target||to.name.Length>140||
      Regex.IsMatch(to.name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")||SensitiveField(to.name)){
     End("目标已在共享范围内或标题无法安全核对，未增加窗口");return;
   }
   var excerpt=ExcerptFor(a);
   var proposal=new WindowProposal(name,to,excerpt);
   var next=new Reply{action="switch",seq=token,fromModel=true,observed=source,proposal=proposal,excerpt=excerpt};
   next.validSwitch=()=>next.proposal==proposal&&next.action=="switch"&&proposal.Unique();
   pending=next;
   status.Text=proposal.prompt;
   BindSwitchPreview(next);
   Btn("approve").Content="确认共享并切换";Panel("controls",true);
   ExecutionTrail.Record("等待确认共享窗口");
 }
}
