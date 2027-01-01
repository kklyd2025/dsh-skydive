using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

partial class Dive {
 // Follow the authorized source through planning and navigation preview.
 // A sample has no image, is never serialized and cannot authorize an action.
 static LiveObservation liveObservation;
 static async void RefreshResult(Observation source){await Reload(source);}
 static RefreshReview refreshReview;
 sealed class LiveObservation {
   static int sampling;
   readonly int token=seq;
   readonly Observation origin=modelView;
   readonly AppHost host=appHost;
   readonly IntPtr window=target;
   readonly int process=pid;
   readonly View initial;
   int identityAt,scanAt;
   uint interval=720;
   Task<View> scan;
   bool receiving,ticking;
   readonly Reply preview;
   readonly PageRead previewScope;
   internal static void WatchNavigation(Reply proposal,int now){
     if(!proposal.fromModel||proposal.observed==null||appHost==null||view==null||
        pending!=proposal||!busy||paused||background!=null||draft!=null||afterTransfer||
        (proposal.action!="click"&&proposal.action!="right"&&proposal.action!="double"&&proposal.action!="scroll"))return;
     liveObservation=new LiveObservation(view,now,proposal);
   }
   internal LiveObservation(View page,int now,Reply proposal=null){
     preview=proposal;
     if(preview!=null){
       origin=preview.observed;
       previewScope=new PageRead();
     }
     initial=page;
     if(draft!=null&&draft.sources!=null&&!draft.sources.Complete){
       var item=draft.sources.CurrentSource;
       window=item.handle;process=item.process;
     }
     identityAt=scanAt=now;
   }
   bool Current(){
     return liveObservation==this&&seq==token&&busy&&!paused&&
       (preview==null?modelView==origin:pending==preview&&preview.observed==origin);
   }
   static async void LocalRead(AppHost provider,IntPtr handle,int processId,TaskCompletionSource<View> completion,bool visual){
     View result=null;
     try{

       if(!visual||WatchPixels())result=await provider.inspect(handle,processId,visual?LocalVisualProbe:0).ConfigureAwait(false);
     }
     catch(Exception){}
     finally{Interlocked.Exchange(ref sampling,0);}
     completion.TrySetResult(result);
   }
   readonly WebSearch document=publicRead;
   bool Matches(View before,View after){
     if(after==null||after.unstable||after.controls==null||before.area!=after.area||!String.IsNullOrEmpty(after.image))return false;
     if(before.localDigest!=null&&(after.localDigest==null||!before.localDigest.SequenceEqual(after.localDigest)))return false;
     // Browser toolbar, tab and bookmark changes are outside the public
     // document. Compare the text we sent, never reuse old link targets.
     if(document!=null&&document==publicRead&&modelRead!=null&&modelRead.DocumentOnly()){
       return before.controls.Where(x=>x.documentText).Select(x=>new{x.kind,x.name,x.originalName})
         .SequenceEqual(after.controls.Where(x=>x.documentText).Select(x=>new{x.kind,x.name,x.originalName}));
     }
     // Only the primary authorized frame has OCR entries.
     int i=0;
     foreach(var a in before.controls){
       if(a.kind=="OCR")continue;
       if(i>=after.controls.Count)return false;
       var b=after.controls[i++];
       if(a.id!=b.id||a.kind!=b.kind||a.name!=b.name||a.originalName!=b.originalName||a.rect!=b.rect)return false;
     }
     return i==after.controls.Count;
   }
   bool PreviewValid(){
     if(preview==null)return true;
     if(!Current())return false;
     if(view==initial&&previewScope.command==task&&previewScope.Valid(false))return true;
     End("预览期间输入、共享范围或模型已改变，未执行操作");return false;
   }
   internal async Task<bool> ConfirmNavigation(Reply proposal,int now){
     if(proposal==null||proposal!=preview||!PreviewValid()||receiving)return false;
     try{
       if(!await AcceptReply(true,now)||!Current()||!PreviewValid()||!Identity())return false;
       if(!Current()||!PreviewValid())return false;
       liveObservation=null;
       return true;
     }catch(Exception){if(Current())End("无法核对预览，未执行操作");return false;}
   }
   bool Identity(){
     if(!Current()||!PreviewValid()||!ReplyScopeCurrent())return false;
     bool same=origin.Current();
     if(!Current()||!PreviewValid()||!ReplyScopeCurrent(false))return false;
     if(!same){
       if(ReviewInterruptedRead(origin,modelRead))return false;
       if(!OfferChangedPage(origin,null)&&Current()){
         indicated=null;view=null;last="";
         End("等待回复时窗口或共享方式已改变，已停止");
       }
       return false;
     }
     if(draft!=null){
       bool valid=draft.Current();
       if(!Current()||!PreviewValid()||!ReplyScopeCurrent(false))return false;
       if(!valid){End("生成草稿期间目标改变，未填写");return false;}
     }
     return true;
   }
   bool pendingRewrite;
   void Changed(bool failed){
     if(!Current())return;
     indicated=null;view=null;last="";
     // A changing control tree can invalidate a model decision mid-turn.
     // Refresh only the already shared controls, never a preview or new title.
     bool retryAgent=AgentRunning&&agentTask.scope==modelRead&&modelRead!=null&&
       modelRead.stamp.HasValue&&Combo("vision").SelectedIndex==0&&modelRead.Valid()&&
       agentTask.Owns(task)&&!agentTask.Exhausted;
     if(!Current())return;
     if(!failed&&preview==null&&(retryAgent||activeLookup!=null&&launchQuestion==task&&answerOnly)&&
        draft==null&&input.Text.Length==0&&reloads<maxReloads&&origin.Current()&&Current()){
       // Do not replay the step that produced this view.
       if(retryAgent){
         if(!modelRead.Valid()||!Current())return;
         ExecutionTrail.Record("窗口更新，重新判断");
       }
       if(pendingRewrite&&modelRead!=null&&modelRead.DocumentOnly()){
         Receipt("reviewQuery","unconfirmed");
         HandoffTrace.Mark("rewrite-invalidated-before-dispatch");
       }
       CancelModelDeadline();Say(new{cancel=true});
       RefreshResult(origin);return;
     }
     if(draft!=null||input.Text.Length!=0){
       End("等待期间内容已改变或无法核对，已停止，未填写");return;
     }
     Pause();
     if(!busy||!paused||pausedView!=origin)return;
     HandoffTrace.Mark(failed?"refresh-scan-failed":"refresh-content-changed");
     refreshReview=new RefreshReview(origin,failed);
     refreshReview.Present();
   }
   bool FinishScan(bool identityChecked=false){
     var work=scan;
     if(work==null||!identityChecked&&!Identity()||scan!=work||!Current())return false;
     scan=null;
     var found=work.Status==TaskStatus.RanToCompletion?work.Result:null;
     if(Matches(initial,found))return true;
     if(found==null)HandoffTrace.Mark(work.IsCompleted?"refresh-no-view":"refresh-incomplete");
     Changed(found==null);return false;
   }
   internal void Tick(int now){
     if(ticking||!Current())return;
     ticking=true;
     try{
       if(YieldToSpeech())return;
       // Public text is already frozen. Validate the live target at reply
       // time before any follow-up action, not during read-only inference.
       if(preview==null&&document!=null&&document==publicRead&&modelRead!=null&&modelRead.DocumentOnly()){
         ReplyScopeCurrent(false);return;
       }
       bool checkedNow=unchecked((uint)(now-identityAt))>=120;
       if(checkedNow){
         identityAt=now;
         if(!Identity())return;
       }
       if(receiving||initial==null)return;
       uint elapsed=unchecked((uint)(now-scanAt));
       if(scan!=null){
         if(scan.IsCompleted)FinishScan(checkedNow);
         else if(elapsed>=2500)Changed(true);
         return;
       }
       if(elapsed<interval||!checkedNow&&!Identity()||receiving||Interlocked.CompareExchange(ref sampling,1,0)!=0)return;
       scanAt=now;interval=Math.Min(3000u,interval*2);
       // A provider can dispatch a reply before inspect returns its task.
       var completion=new TaskCompletionSource<View>();
       scan=completion.Task;
       LocalRead(host,window,process,completion,initial.localDigest!=null);
       if(!receiving&&Current()&&scan==completion.Task&&scan.IsCompleted)FinishScan();
     }catch(Exception){if(Current())End("无法核对当前窗口，已停止");}
     finally{ticking=false;}
   }
   // A reply can beat the next UI tick. Consume an outstanding sample
   // first, with a bounded wait. Stop and pause never await this path.
   internal async Task<bool> AcceptReply(bool verify=false,int now=0,bool freshVisual=false,bool rewrite=false){
     if(!Current()||receiving)return false;
     pendingRewrite=rewrite;
     receiving=true;
     // Close the gap between periodic probes and a decision based on an
     // older frame. Reuse any in-flight scan and never request pixels.
     if(freshVisual&&scan!=null){
       if(!scan.IsCompleted)await ProviderReady(scan,400);
       if(!Current()||!FinishScan())return false;
     }
     if(scan==null&&verify&&initial!=null&&(freshVisual||unchecked((uint)(now-scanAt))>=250)){
       if(!Identity())return false;
       if(Interlocked.CompareExchange(ref sampling,1,0)!=0){Changed(true);return false;}
       var completion=new TaskCompletionSource<View>();
       scan=completion.Task;
       LocalRead(host,window,process,completion,initial.localDigest!=null);
       if(!Current())return false;
     }
     if(scan==null)return true;
     bool documentScan=preview==null&&document!=null&&document==publicRead&&modelRead!=null&&modelRead.DocumentOnly();
     if(!scan.IsCompleted&&!await ProviderReady(scan,documentScan?2500:400)&&Current())
       HandoffTrace.Mark("refresh-timeout");
     if(!Current())return false;
     return FinishScan();
   }
 }
 static bool ReviewInterruptedRead(Observation origin,PageRead read,bool sensitive=false){
   if(!busy||paused||read==null||!read.Valid(false)||read.command!=task||origin==null||!origin.Bound()||
      !answerOnly||launchQuestion!=task||launchPage==null||!SameWindow(launchPage,origin.Binding())||
      draft!=null||pending!=null||background!=null||afterTransfer||pinned||steps.Count!=0)return false;
   view=null;last="";liveObservation=null;modelView=null;pausedView=origin;
   Pause();
   if(!busy||!paused||pausedView!=origin)return true;
   refreshReview=new RefreshReview(origin,false,sensitive?"结果可能含隐私或无法隔离正文，未发送。请核对后确认共享当前窗口控件名称。":"窗口或输入发生变化，已保留问题。切回原页面后点重新查看。",sensitive);
   refreshReview.Present();ExecutionTrail.Record("等待核对原页面");return true;
 }
 sealed class RefreshReview {
   readonly PageRead scope=new PageRead();
   readonly int shown=Environment.TickCount,step=leg,completed=steps.Count;
   readonly string question=launchQuestion;
   readonly Observation source;
   internal DateTime until=DateTime.UtcNow.AddSeconds(60);
   internal bool Expired(){return !SelectionPlan.ReviewLive(shown,Environment.TickCount,until,DateTime.UtcNow);}
   readonly string command=task;
   string prompt;
   bool awaiting;
   string lastFailure;
   internal void NoteFailure(string code){
     if(code!=lastFailure){lastFailure=code;HandoffTrace.Mark("refresh-front-"+code);}
   }
   int lastCheck;
   internal void CheckReturn(int now){
     if(!awaiting||refreshReview!=this||unchecked((uint)(now-lastCheck))<150)return;
     lastCheck=now;
     if(!scope.PausedReview()||Expired()||pausedView!=source||task!=command||launchQuestion!=question||
        !scope.DocumentOnly()||!source.Bound()||!Shown("controls")||status.Text!=prompt||
        !Object.Equals(Btn("approve").Content,"重新查看")||HostStopPending){awaiting=false;return;}
     try{
       if(source.Source()!=null&&refreshReview==this&&awaiting){
         awaiting=false;HandoffTrace.Mark("refresh-returned");ContinueReview();
       }
     }catch(Exception){awaiting=false;}
   }
   async void ContinueReview(){await ResumeCore(false,true);}
   readonly bool interrupted,expand;
   internal RefreshReview(Observation snapshot,bool failed,string reason=null,bool expandScope=false){
     source=snapshot;interrupted=reason!=null;expand=expandScope;
     prompt=reason!=null?reason+"（60 秒内）\n"+Scope(): (failed?"暂时无法核对当前页面":"页面内容已变化")+"，已取消旧请求。请在 60 秒内核对页面后手动确认重新查看。\n"+Scope();
   }
   internal void Present(){
     status.Text=prompt;Btn("approve").Content="重新查看";
   }
   internal Task Resume(bool manual){return ResumeCore(manual,false);}
   async Task ResumeCore(bool manual,bool returning){
     int token=seq;
     try{
       var window=source.Source();
       if(this!=refreshReview||seq!=token)return;
       if(!scope.PausedReview()||Expired()||pausedView!=source||task!=command||launchQuestion!=question||
          leg!=step||steps.Count!=completed||pending!=null||!source.Bound()||window==null&&!interrupted&&publicRead==null){
         End("页面或指令再次改变，请重新指定");return;
       }
       if((!manual&&!returning)||!Shown("controls")||status.Text!=prompt||!Object.Equals(Btn("approve").Content,"重新查看")){
         Present();return;
       }
       if(window==null){
         HandoffTrace.Mark("refresh-await-source");
         awaiting=!expand&&scope.DocumentOnly()&&!HostStopPending;
         lastCheck=Environment.TickCount;
         prompt=(awaiting?"已收到确认。请切回原页面，核对一致后自动重新读取，无需再点。":
           "未找到原窗口。请切回原页面后再点重新查看。")+"原确认期限不变。\n"+Scope();
         Present();return;
       }
       awaiting=false;
       // Only send a new observation. Re-entering routing here could
       // replay a launch or turn the same words into a local click.
       if(expand)publicRead=null;
       refreshReview=null;requestGeneration++;CancelSpeech();
       token=++seq;paused=false;cancelledOnPause=null;Panel("controls",false);
       var read=new PageRead(browserHost.inputStamp());
       var fresh=new Observation();
       bool same=SameWindow(window,fresh.Source());
       if(token!=seq||!busy||paused)return;
       if(!same||!scope.SameScope()||!read.Valid()||Expired()||task!=command||launchQuestion!=question){
         End("窗口或共享方式已变化，未发送页面");return;
       }
       await Reobserve(token,fresh,read,ObservationCause.refresh);
     }catch(Exception){if(token==seq)End("无法重新查看当前窗口，已停止");}
   }
 }
}
