using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

partial class Dive {
 // A title change may be navigation, a document switch or unrelated activity.
 // The old observation cannot authorize any action on the new page.
 sealed class PageChange {
   readonly PageRead scope=new PageRead();
   readonly int shown=Environment.TickCount;
   internal bool Expired(){return !SelectionPlan.ReviewLive(shown,Environment.TickCount,until,DateTime.UtcNow);}
   internal bool SameScope(){return scope.SameScope()&&leg==step&&steps.Count==completed&&task==command&&!Expired();}
   internal readonly Observation original;
   internal readonly Shared proposed;
   internal readonly ActionReview check;
   internal readonly Activation action;
   internal readonly int ticket=seq,completed=steps.Count,step=leg;
   internal readonly string command=task;
   internal readonly string prompt;
   internal DateTime until=DateTime.UtcNow.AddSeconds(60);
   internal PageChange(Observation snapshot,Shared renamed,ActionReview active,Activation sent){
     original=snapshot;proposed=renamed;check=active;action=sent;
     prompt="操作后标题改变，请核对新页面。60 秒内手动确认，原操作不会重发。\n"+
       Scope()+"\n窗口标题「"+proposed.name+"」";
   }
   internal void Present(){
     status.Text=prompt;
     Btn("approve").Content="确认新页面";
   }
   internal bool Current(){
     return this==pageChange&&scope.PausedReview()&&!Expired()&&task==command&&
       leg==step&&steps.Count==completed&&pending==null&&
       reviewing==check&&action.Here&&!action.pageConfirmed&&
       (check==null?activations.LastOrDefault()==action:check.Attached()&&check.sent)&&
       SameWindow(proposed,original.Renamed());
   }
 }
 static PageChange pageChange;
 static bool OfferChangedPage(Observation source,ActionReview check){
   if(!busy||paused||source==null||pageChange!=null||pending!=null||input.Text.Length!=0||
      background!=null||browserPage!=null||draft!=null||afterTransfer||reviewing!=check)return false;
   var action=check==null?activations.LastOrDefault():check.activation;
   if(action==null||!action.Here||action.pageConfirmed||
      (check==null?action.completed!=steps.Count:!check.sent||!check.Attached()||!check.model&&leg+1>=route.Length))
     return false;
   var proposed=source.Renamed();
   if(proposed==null||Regex.IsMatch(proposed.name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")||
      action.stamp!=browserHost.inputStamp())return false;
   Pause();
   if(!paused||!busy)return false;
   pageChange=new PageChange(source,proposed,check,action);
   indicated=null;view=null;last="";
   pageChange.Present();
   return true;
 }
 static async Task ConfirmChangedPage(PageChange change){
   int token=seq;
   try{
     bool current=change.Current();
     if(token!=seq||pageChange!=change)return;
     if(!current||!change.SameScope()){End("新页面或共享范围已改变，未继续操作");return;}
     if(status.Text!=change.prompt||!Object.Equals(Btn("approve").Content,"确认新页面")){
       change.Present();return;
     }
     pageChange=null;pausedView=null;
     requestGeneration++;
     CancelSpeech();
     var window=change.proposed;
     var fresh=new Observation();
     bool same=SameWindow(window,fresh.Source());
     if(token!=seq||!busy||!paused)return;
     if(!same||!change.SameScope()){End("确认时页面再次改变，未继续操作");return;}
     shared.Clear();shared.Add(CopyWindow(window));
     if(launchPage!=null)launchPage=CopyWindow(window);
     recent=window.handle;recentProcess=window.process;
     input.ToolTip="当前应用 · "+window.name+"\n"+Scope();
     change.action.pageConfirmed=true;
     // The title is not evidence that the requested action succeeded.
     // Re-evaluate the expectation using only the newly authorized page.
     change.action.evidence="unconfirmed";
     if(change.check!=null){
       change.check.origin=fresh;
       change.check.evidence="unconfirmed";
       await ResumeReview();
     }else{
       Next(null,fresh);
     }
   }catch(Exception){if(token==seq)End("无法重新核对页面，请检查操作结果");}
 }
}
