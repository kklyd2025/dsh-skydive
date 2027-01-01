using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

partial class Dive {
 // Local execution receipts only. No control names, URLs, page content
 // or private model reasoning are copied into the progress display.
 static class ExecutionTrail {
   static readonly List<string> events=new List<string>();
   internal static void Reset(){events.Clear();}
   internal static void Record(string stage){
     if(events.Count>0&&events[events.Count-1]==stage)return;
     if(events.Count==12)events.RemoveAt(0);
     events.Add(stage);
   }
   internal static string Summary(){
     int from=Math.Max(0,events.Count-3);
     return String.Join("  ›  ",events.GetRange(from,events.Count-from).ToArray());
   }
   internal static void Paint(bool active,bool detailVisible){
     string text=Summary();
     foreach(string id in new[]{"activityTrail","detailTrail"}){
       var label=bar.FindName(id) as TextBlock;
       if(label==null)continue;
       if(label.Text!=text){
         label.Text=text;
         label.ToolTip=String.Join(" → ",events.ToArray());
       }
       label.Visibility=text.Length>0&&(id=="activityTrail"?active:detailVisible)?Visibility.Visible:Visibility.Collapsed;
     }
   }
 }
 sealed class QuestionTurn {
   internal readonly string goal,field;
   internal string retained,display;
   internal readonly bool readGoal=activeLookup!=null||answerOnly;
   internal AgentTask owner;
   readonly int token=seq,created=Environment.TickCount;
   readonly ReadSettings settings=new ReadSettings();
   internal QuestionTurn(string original,string key){goal=original;field=key;}
   internal bool Live(){
     return seq==token&&!pinned&&unchecked((uint)(Environment.TickCount-created))<60000&&settings.Current();
   }
   internal static string Prompt(string key){
     switch(key){
       case "location":return "想查哪个城市或地区？";
       case "origin":return "从哪里出发？";
       case "destination":return "目的地是哪里？";
       case "date":return "想查哪一天？";
       case "subject":return "具体想查哪个对象？";
       case "target":return "要处理哪个对象？";
       case "application":return "要用哪个应用？";
       case "constraint":return "希望按什么要求处理？";
       default:return null;
     }
   }
 }
 static QuestionTurn waitingDetail,answeringDetail;
 static void ExpireDetail(){
   var turn=waitingDetail;
   if(turn==null)return;
   waitingDetail=null;
   if(busy||clarifyAt!=seq)return;
   clarifyAt=-1;
   if(status.Text!=turn.display)return;
   if(turn.retained!=null){
     status.Text=turn.retained;
     HandoffTrace.Mark("optional-detail-expired");
   }else status.Text="补充时间已过或设置已改变，请重新提问。";
 }
 static void AskForDetail(string original,string key,string reason=null,bool optional=false){
   var prompt=QuestionTurn.Prompt(key);
   if(prompt==null||String.IsNullOrWhiteSpace(original)){End("缺少查询条件，请补充问题。");return;}
   if(optional&&String.IsNullOrWhiteSpace(reason))optional=false;
   ExecutionTrail.Record(optional?"已有部分结果":"等待补充");
   var owner=agentTask;
   if(owner!=null&&owner.Details(original).ContainsKey(key)){
     HandoffTrace.Mark("detail-repeat-blocked");End(optional?reason:"已收到补充，但仍无法核实结果。");return;
   }
   HandoffTrace.Mark("detail-request-"+key);
   if(owner!=null&&!owner.CanAskAgain()){End(optional?reason:"多次补充后仍缺少执行条件，已停止本次任务。");return;}
   if(optional){
     if(key=="location")prompt="要进一步筛选，可补充大致区域。";
     else prompt="如需进一步核对，"+prompt;
     prompt=reason+"\n"+prompt;
   }else if(!String.IsNullOrEmpty(reason))prompt=reason+" "+prompt;
   int before=seq;
   End(prompt+"  60 秒内直接回复即可。");
   if(seq==before+1&&!busy&&!pinned&&input.Text.Length==0){
     waitingDetail=new QuestionTurn(original,key){owner=owner,retained=optional?reason:null,display=status.Text};
     clarifyAt=seq;resultVisible=true;
   }
 }
}
