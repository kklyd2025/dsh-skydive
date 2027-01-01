using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

partial class Dive {
 static DateTime sidebarUntil;
 public class Reply {
   public Reply(){window=-1;}
   public string barState{get;set;}
   public long barRequest{get;set;}
   public bool show{get;set;} public bool stop{get;set;} public string[] models{get;set;}
   public int seq{get;set;} public string action{get;set;} public int id{get;set;}
   public int[] box{get;set;} public int[] end{get;set;} public int window{get;set;}
   public string publicText{get;set;} public string message{get;set;} public string text{get;set;}
   public string expect{get;set;}
   public bool verifiedSnapshot{get;set;} public bool verifiedPartial{get;set;}
   public bool copyable{get;set;} public bool visualProof{get;set;}
   public string appLabel{get;set;} public bool continueTask{get;set;} public bool requiresOriginal{get;set;} public string datePhrase{get;set;} public int? dayOffset{get;set;} public string lookupSpan{get;set;} public string lookupQuery{get;set;}
   public string lookupGap{get;set;} public string lookupMethod{get;set;} public bool isolatedRewrite{get;set;} public bool equivalentTopic{get;set;} public string evidenceField{get;set;}
   public bool clarifyLocation{get;set;}
   public string missingField{get;set;}
   public bool continuesGoal{get;set;}
   public Dictionary<string,string> constraints{get;set;}
   internal Observation observed;
   internal bool fromModel;
   internal SliderRange previewRange;
   internal FillPreview previewFill;
   internal GoalPreview goal;
   internal string editMode;
   internal Func<bool> validControl;
   internal Func<bool> validVoiceMark;
   internal Func<bool> validMark;
   internal WindowProposal proposal;
   public int? carryId{get;set;} public string carryRoute{get;set;}
   internal WindowExcerpt excerpt;
   public int[] sourceIds{get;set;}
   internal SourceLink[] sourceLinks;
   internal Func<bool> validSources;
   internal Func<bool> validSwitch;
   internal Func<bool> validSwitchPrompt;
   internal bool requiresPointer;
   internal bool localBrowser;
   internal Func<int,Task> browserScroll;
   internal Func<bool> validBrowser;
   internal Func<bool> launchLive;
   internal SearchApproval search;
 }
 static Reply pending;
 sealed class Reference {
   public string fullLabel;
   public int[] runtime;
   public MarkGroup group;
   public Rect frame;
   public Rect? initialFrame;
   public IntPtr handle;
   public int process;
   public string name,kind;
   public DateTime expires;
   internal readonly int created=Environment.TickCount;
   // An approved selection may later return to the same index and frame.
   // Old utterances and approvals still belong to the earlier selection.
   int publication;
   internal int Publication{get{return System.Threading.Volatile.Read(ref publication);}}
   internal void PublishChoice(){
     System.Threading.Interlocked.Increment(ref publication);
     if(this==indicated)System.Threading.Interlocked.Increment(ref markRevision);
   }
   internal bool Active(int? tick=null){
     return DateTime.UtcNow<expires&&unchecked((uint)((tick??Environment.TickCount)-created))<90000;
   }
 }
 // Packets carry only a revision, never a control or a copy of the group.
 // Clearing and restoring the same mark still invalidates earlier speech.
 static int markRevision;
 internal static int SpeechMarkId{get{return System.Threading.Volatile.Read(ref markRevision);}}
 static volatile Reference visibleMark;
 static Reference indicated{
   get{return visibleMark;}
   set{
     if(value==visibleMark)return;
     visibleMark=value;
     System.Threading.Interlocked.Increment(ref markRevision);
   }
 }
 static int[] MarkRuntime(Reference mark,int number){
   if(mark.group==null)return number==0?mark.runtime:null;
   var ids=mark.group.ids;
   int index=number<0?ids.Length-1:number-1;
   return index>=0&&index<ids.Length?ids[index]:null;
 }
 // Snapshot the actual UI Automation identity shown for a spoken correction.
 // A replacement group or a different choice must require another approval.
 static Func<bool> CaptureVoiceMark(){
   return confirmSpokenReference?CaptureMark():null;
 }
 static bool SameMarkValues<T>(T[] snapshot,T[] values){
   return snapshot==null?values==null:values!=null&&snapshot.SequenceEqual(values);
 }
 // Keep the presented labels, geometry and order, including choices not
 // selected yet. A group can be updated in place after a tab selection.
 static Func<bool> BindMarkIdentity(Reference mark){
   int publication=mark.Publication;
   var group=mark.group;var expires=mark.expires;var handle=mark.handle;int process=mark.process;
   var name=mark.name;var label=mark.fullLabel;var kind=mark.kind;var frame=mark.frame;
   var initial=mark.initialFrame;
   var runtime=mark.runtime==null?null:mark.runtime.ToArray();
   Func<bool> same=()=>mark.Publication==publication&&mark.group==group&&mark.expires==expires&&mark.handle==handle&&mark.process==process&&
     mark.name==name&&mark.fullLabel==label&&mark.kind==kind&&mark.frame==frame&&mark.initialFrame==initial&&SameMarkValues(runtime,mark.runtime);
   if(group==null)return same;
   if(!DistinctMarkIds(group.ids))return ()=>false;
   var order=group.ids.Select(id=>id.ToArray()).ToArray();
   var names=group.names==null?null:group.names.ToArray();
   var kinds=group.kinds==null?null:group.kinds.ToArray();
   var frames=group.frames==null?null:group.frames.ToArray();
   var originals=group.initialFrames==null?null:group.initialFrames.ToArray();
   var area=group.area;var role=group.role;var description=group.label;int chosen=group.chosen;
   return ()=>same()&&group.chosen==chosen&&group.area==area&&role==group.role&&description==group.label&&
     SameMarkValues(names,group.names)&&SameMarkValues(kinds,group.kinds)&&SameMarkValues(frames,group.frames)&&SameMarkValues(originals,group.initialFrames)&&
     group.ids!=null&&order.Length==group.ids.Length&&!order.Where((id,i)=>!SameMarkValues(id,group.ids[i])).Any();
 }
 static Func<bool> CaptureMark(){
   return BindReference(false);
 }
 // Reading an out-of-range choice may redisplay the original numbers.
 // It must never turn that read into an approval for a replacement group.
 static Func<bool> BindReference(bool reading){
   string command=CurrentTask();
   if(!RefersToMark(command))return null;
   var mark=indicated;var handle=target;int process=pid;
   if(!CurrentVoiceMark(mark,handle,process))throw new Exception("标记已失效，请重新定位");
   int number=MarkIndex(mark,command);
   var runtime=MarkRuntime(mark,number);
   if(!reading&&runtime==null)throw new Exception("标记编号已失效，请重新选择");
   var unchanged=BindMarkIdentity(mark);
   var path=route;int step=leg,request=requestGeneration,revision=SpeechMarkId;
   var trail=windowTrail!=null&&windowTrail.Owns(mark)?windowTrail:null;
   // Looking up a window may pump messages. Recheck the exact step and
   // publication after the lookup, without performing another lookup.
   Func<bool> bound=()=>revision==SpeechMarkId&&indicated==mark&&target==handle&&pid==process&&
     request==requestGeneration&&path==route&&step==leg&&(step<path.Length?path[step]:task)==command&&
     (trail==null||windowTrail==trail);
   return ()=>bound()&&(trail==null||trail.MarkCurrent()&&bound())&&
     CurrentVoiceMark(mark,handle,process)&&unchanged();
 }
 static bool RefersToMark(string command){
   if(String.IsNullOrEmpty(command)||command.IndexOfAny(windowQuotes)>=0)return false;
   if(SwitchGoal(command).HasValue)return true;
   return Ordinal(command)!=0||Neighbour(command)!=0||ReverseMark(command)!=0||
     System.Text.RegularExpressions.Regex.IsMatch(Normal(command),@"^(?:请)?(?:帮我)?(?:再点一次|(?:再)?(?:点一下|点击|点)(?:它|这个|刚才的?那个))$");
 }
 static void RememberMark(Item item){
   indicated=null;
   if(item.element==null||String.IsNullOrWhiteSpace(item.name))return;
   try{
     var runtime=item.element.GetRuntimeId();
     if(runtime!=null&&runtime.Length>0)indicated=new Reference{handle=target,process=pid,runtime=runtime,
       name=item.name,fullLabel=item.originalName??item.name,kind=item.kind,frame=item.rect,expires=DateTime.UtcNow.AddSeconds(90)};
   }catch(System.Windows.Automation.ElementNotAvailableException){}
 }
 static bool OriginalLabel(Reference saved,Item item){
   return (saved.fullLabel??saved.name)==(item.originalName??item.name);
 }
 static Reply FollowMark(Reference previous,View found,int ordinal,Func<Item,int[]> runtime=null,Func<Item,System.Windows.Automation.ExpandCollapseState?> inspect=null){
   if(!CurrentVoiceMark(previous,target,pid))return null;
   if(previous.group!=null){
     var selected=MatchOrdinal(previous,found.controls,ordinal);
     if(selected==null)return null;
     return new Reply{action="click",id=selected.id,message="刚才标出的第 "+(ordinal<0?previous.group.ids.Length:ordinal)+" 项"};
   }
   if(ordinal!=0)return null;
   if(runtime==null)runtime=x=>x.element==null?null:x.element.GetRuntimeId();
   var matches=found.controls.Where(x=>x.rect==previous.frame&&x.kind==previous.kind&&x.name==previous.name&&
     OriginalLabel(previous,x)&&previous.runtime.SequenceEqual(runtime(x)??new int[0])).Take(2).ToArray();
   if(matches.Length!=1)return null;
   var action=MarkedAction(matches[0],inspect);
   return action==null?null:new Reply{action=action,id=matches[0].id,message="刚才标出的位置 · "+previous.name};
 }
 static Shared background;
 static bool BackgroundAllowed(Reply a,Item x){
   if(pinned&&leg<route.Length&&IsScroll(CurrentTask())&&a.action=="scroll"&&x.element!=null&&
      shared.Any(w=>w.handle==target&&w.process==pid&&ValidWindow(w)))return true;
   if(pinned&&leg<route.Length&&a.action=="click"&&x.kind=="TabItem"&&x.element!=null&&
      shared.Any(w=>w.handle==target&&w.process==pid&&ValidWindow(w))){
     var exact=Navigation(CurrentTask(),view.controls);
     if(exact!=null&&exact.id==x.id)return true;
   }
   if(pinned&&RefersToMark(CurrentTask())&&a.action=="click"&&x.kind=="TabItem"&&
      indicated!=null&&indicated.handle==target&&indicated.process==pid&&
      indicated.Active()&&(indicated.group!=null||x.name==indicated.name)&&x.element!=null)return true;
   return background!=null&&background.handle==target&&background.process==pid&&
      leg<route.Length&&a.action=="click"&&SafeNavigation(a,x)&&ValidWindow(background);
 }
 static volatile bool paused;
 static bool answerOnly;
 static bool ReadingQuestion(string command){
   return System.Text.RegularExpressions.Regex.IsMatch(Normal(command),@"^(?:请)?(?:帮我)?(?:告诉我|读一下|看看|看一下|检查一下|总结一下|当前页面有什么|这里有哪些)")||
     DraftQuery.ReadOnly(command);
 }
 static int Delay{get{return new[]{1450,700,280}[opt.speed];}}
 const string ResumeHint="继续时会重新查看窗口，也可以直接改口";
 static int? cancelledOnPause;
 static int? waitingFill;
 static FillPreview waitingPreview;
 static bool CheckingWrite{get{return waitingFill.HasValue||selection!=null&&selection.started;}}
 // Pausing changes seq, but a provider may already have accepted the text.
 // Account for its readback once. A stop or replacement clears waitingFill.
 static async Task<bool> FinishFill(Task<bool> write,int token,string step,FillPreview preview=null){
   waitingPreview=preview;
   waitingFill=token;
   try{
     if(!await write)throw new Exception("未能确认填写结果");
     if(waitingFill!=token||!busy||!paused&&token!=seq)return false;
     // Record success before returning to the dispatcher. An onset can
     // pause the request before Confirm's continuation runs.
     waitingPreview=null;
     steps.Add(step);Receipt("fill","verified");
     confirmingWrite=false;
     if(!paused)return true;
     if(leg<route.Length&&++leg>=route.Length){
       End("已填写并核对，未执行其他操作");return false;
     }
     status.Text="已暂停 · 填写已核对，继续时只处理剩余步骤";
     Btn("approve").Content="继续";Panel("controls",true);
     return false;
   }catch(Exception){
     if(waitingFill!=token||!busy)return false;
     bool sent=preview!=null&&preview.CloseWrite();
     if(!paused&&!sent)throw;
     if(preview!=null&&!sent)End("已停止后续操作，本次未写入");
     else End("已停止后续操作，未能核对本次填写，请检查目标",verifyResult:true);
     return false;
   }finally{
     if(waitingFill==token){waitingFill=null;waitingPreview=null;}
   }
 }
 // Keep the original read permission through the reply, without holding
 // onto the serialized screenshot or the suspended Next stack.
 static PageRead modelRead;
 static bool ReplyScopeCurrent(bool checkWindow=true){
   var read=modelRead;
   if(read==null)return true;
   bool valid=read.command==task&&read.Valid(false)&&(!AgentRunning||agentTask.Owns(task));
   if(valid&&checkWindow&&background!=null){
     int token=seq;
     var actual=appHost==null?null:appHost.identity(background.handle);
     // A provider can pump the dispatcher. Never end a successor's request.
     if(token!=seq||read!=modelRead||!busy||paused)return false;
     valid=read.command==task&&read.Valid(false)&&SameWindow(background,actual);
   }
   if(valid)return true;
   view=null;indicated=null;
   End("等待回复时模型、输入或共享条件已改变，已忽略旧回复");
   return false;
 }
 static System.Windows.Threading.DispatcherTimer modelDeadline;
 static int modelStartedAt;
 static void CancelModelDeadline(){
   liveObservation=null;modelRead=null;
   var timer=modelDeadline;modelDeadline=null;
   if(timer!=null)timer.Stop();
 }
 static void StartModelDeadline(int token,int milliseconds=50000,View watched=null,PageRead read=null){
   if(token!=seq||!busy||paused)return;
   CancelModelDeadline();
   modelRead=read;
   if(modelView!=null&&appHost!=null&&!(requestedWindows!=null&&requestedWindows.planning))liveObservation=new LiveObservation(watched,Environment.TickCount);
   var timer=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal);
   timer.Interval=TimeSpan.FromMilliseconds(milliseconds);
   timer.Tick+=delegate{
     timer.Stop();
     if(modelDeadline!=timer)return;
     modelDeadline=null;
     if(token==seq&&busy&&!paused)End("模型响应超时，任务已停止");
   };
   modelStartedAt=Environment.TickCount;modelDeadline=timer;timer.Start();
 }
 static void Pause(string reason=ResumeHint){
   if(waitingPreview!=null)waitingPreview.CloseWrite();
   if(draft!=null&&draft.RetryingRead){
     End("重新核对已中断，本处未填写，请检查已完成的步骤");return;
   }
   if(batch!=null&&batch.revising){End("已中断改口，未填写当前目标");return;}
   if(draft!=null&&draft.sources!=null&&!draft.sources.Complete){
     End("已停止汇集，未填写。请重新确认来源");return;
   }
   if(fileOrder!=null){End(fileOrder.writing?fileOrder.Progress():"已取消整理，请重新核对文件",verifyResult:fileOrder.writing);return;}
   if(transfer!=null&&transfer.dispatched){End("投放请求已发出，已停止后续操作，请核对目标应用",verifyResult:true);return;}
   if(InterruptNavigation()){End("控件操作可能已发出，已停止后续操作，请核对窗口",verifyResult:true);return;}
   if(LaunchPending()){
     HandoffTrace.Mark(reason=="检测到鼠标操作"?"dispatch-mouse":reason=="当前应用已改变"?"dispatch-focus":
       reason=="执行前检测到其他输入"?"dispatch-input":reason=="正在输入新指令"?"dispatch-edit":"dispatch-paused");
     End("启动请求可能已发出，已停止后续操作，请核对窗口",verifyResult:true);return;
   }
   if(paused&&waitingLaunch!=null&&waitingLaunch.observing){
     var held=waitingLaunch;
     held.observing=false;HandoffTrace.Mark("window-watch-paused");
     Panel("controls",true);
     if(held.NeedsReview)held.ShowQuestion("已暂停自动核对。");
     else status.Text="已暂停，切回目标窗口后再继续。";
     return;
   }
   // A drag may have moved content before the interruption. Continuing
   // must not repeat it or silently start the next step.
   if(InterruptDrag()){End("拖动已中断，请核对落点后重新指定",verifyResult:true);return;}
   if(draft!=null&&draft.writing){
     End("已停止后续操作 · 填写可能已发出，请核对目标",verifyResult:true);return;
   }
   if(reviewing!=null&&!reviewing.sent){
     End("已停止后续操作 · 刚才的操作可能已发出，请核对结果",verifyResult:true);return;
   }
   if(paused&&waitingLaunch!=null&&waitingLaunch.checking){
     End("已停止核对应用，请重新下达指令");return;
   }
   if(!busy||paused)return;
   CancelModelDeadline();
   if(tracingTransfer)Record("transfer pause reason "+reason);
   var search=reviewingSearch;
   var application=reviewingApp;
   var writing=reviewingDraft;
   var transferReview=batch==null?null:batch.review;
   if(transferReview!=null&&!batch.editable()){End("选区确认已变化，未填写当前目标");return;}
   if(writing!=null&&(draft==null||!draft.Displayed()||!Shown("controls"))){End("草稿确认已改变，未填写");return;}
   if(application!=null&&!application.Displayed()){End("应用确认已改变，请重新指定");return;}
   bool keep=search!=null&&pending!=null&&pending.search==search&&pending.seq==seq&&search.LabelMatches();
   pausedView=modelView??(pending==null?pausedView:pending.observed);
   seq++;paused=true;pending=null;requestedWindows=null;applicationRequest=null;modelView=null;
   CancelDropRead();
   Say(new{cancel=true});cancelledOnPause=seq;
   ClearMarkers();
   if(CheckingWrite){
     status.Text="已暂停 · 正在核对本次填写，不会重复写入";
     Panel("controls",false);return;
   }
   status.Text=reviewing==null?"已暂停 · "+reason:"已暂停 · 继续时只核对结果，不重复刚才的操作";
   Btn("approve").Content="继续";Panel("controls",true);
   if(keep)search.Suspended();
   if(application!=null){application.suspended=seq;application.pausePrompt=status.Text;}
   if(writing!=null){writing.suspended=seq;writing.pausePrompt=status.Text;}
   if(transferReview!=null){transferReview.suspended=seq;transferReview.pausePrompt=status.Text;}
 }
 static bool ReachedStepLimit(int count){return count>=24;}
 static async void Next(View reviewed=null,Observation observed=null){
   CancelModelDeadline();modelView=pausedView=null;
   if(observed!=null&&!observed.Current()){End("页面再次改变，已停止后续操作");return;}
   if(ReachedStepLimit(Math.Max(steps.Count,leg))){End("已完成 24 步，本次任务已结束。请核对后重新下达剩余指令。");return;}
   reviewingSearch=null;reviewingApp=null;reviewingDraft=null;
   var token=++seq;var handle=target;var process=pid;
   answerOnly=false;confirmingWrite=false;busy=true;paused=false;pending=null;requestedWindows=null;Panel("stop",true);Panel("controls",false);
   if(agentTask!=null&&agentTask.Exhausted){End("已达到任务观察上限，请核对进度");return;}
   if(AgentRunning){
     if(!agentTask.Owns(task)){End("原任务目标已改变，已停止");return;}
     if(!LaunchPageCurrent())return;
     if(appHost==null||target==IntPtr.Zero||background!=null||afterTransfer){End("当前没有可核对的共享目标");return;}
     try{
       var binding=observed??new Observation();
       var scope=new PageRead(browserHost.inputStamp());
       appHost.arm(0);
       if(reviewed!=null&&!reviewed.unstable&&observed!=null&&Combo("vision").SelectedIndex==0){
         view=reviewed;
         await SendObservation(token,binding,scope,ObservationCause.refresh);
       }else await Reobserve(token,binding,scope,ObservationCause.refresh);
     }catch(Exception){if(token==seq)End("无法核对任务目标，已停止");}
     return;
   }
   if(launchQuestion!=null){await ReadLaunchPage(token,observed);return;}
   if(BrowserTask()){await OpenDefaultBrowser(token,false);return;}
   if(BrowserIntent(CurrentTask())){End("请单独说“打开浏览器”，再继续操作");return;}
   if(!LaunchPageCurrent())return;
   if(appHost!=null&&leg==0&&steps.Count==0&&background==null&&!afterTransfer&&browserPage==null&&launchPage==null){
     var query=AppQuery.First(task);
     if(query!=null){
       applicationRequest=new AppRequest{query=query};
       if(await ResolveApplication(token,applicationRequest)||token!=seq||!busy||paused)return;
     }
   }
   ExecutionTrail.Record("观察窗口");
   status.Text="正在查看窗口…";
   if(browserPage!=null)browserHost.arm(250);else if(appHost!=null)appHost.arm(250);else Arm(250);
   try{
     if(ExcessTransferSteps()){End("切换、填写和后续导航合计不能超过 24 步");return;}
     PrepareWindowTrail();
     if(browserPage!=null){
       var marker=MarkQuery.Parse(CurrentTask());
       if(marker!=null){await MarkBrowserControl(token,marker);return;}
       string direction=WrittenScroll(CurrentTask());
       if(direction!=null){await PreviewBrowserScroll(token,direction);return;}
     }
     if(scrollTest!=IntPtr.Zero&&(handle!=scrollTest||!Clauses(task).All(x=>x=="打开设置"||x=="打开帮助"||IsScroll(x)))){End("滚动测试未识别");return;}
     if(spokenMarkTest!=IntPtr.Zero&&(handle!=spokenMarkTest||!ExpectedSpokenMark(task))){End("语音编号测试指令不匹配");return;}
     if(revisionWindow!=IntPtr.Zero&&(handle!=revisionWindow||task!="打开帮助")){End("非预期改口指令");return;}
     if(chainCheck&&handle!=chainTarget){End("测试目标不匹配");return;}
     if(checkingFollow&&(handle!=followSample.handle||process!=followSample.process||!ValidWindow(followSample))){End("验收窗口已改变");return;}
     if(afterTransfer&&(!WrittenRouteCurrent()||!ValidWindow(batch.destination))){
       End("填写后目标窗口已改变，停止导航");return;
     }
     bool localLater=false;
     if(!afterTransfer&&browserPage==null){
       if(leg>0&&leg==route.Length-1&&LocalTail(CurrentTask())){
         transferPrefix=Math.Max(leg,steps.Count);
         task=CurrentTask();route=new string[0];leg=0;
       }
       if(FileQuery.Intent(task)){await PrepareFileQuery(token);return;}
       if(WordCopy.Intent(CurrentTask())){await PreviewSelection(token);return;}
       if(draft!=null||DraftQuery.Intent(task)){await PrepareDraft(token);return;}
       if(DropRequest(task)){await PrepareDrop(token);return;}
       localLater=leg+1<route.Length&&LocalTail(route[route.Length-1]);
       if(!localLater&&(FileQuery.ContainsRequest(task)||HasLocalFiles(task)&&task.Contains("拖"))){End("请单独指定要查找或投放的文件");return;}
       if(!localLater&&SelectionRequest(task)){await PreviewSelection(token);return;}
       if(!localLater&&LayoutRequest(task)){PrepareLayout();return;}
     }
     if(browserPage==null&&(!afterTransfer||leg==0||WindowReturn(CurrentTask())!=ReturnTo.None)&&RouteWindow())return;
     if(windowTrail!=null)windowTrail.ResumeMark();
     string command=CurrentTask();
     var namedDrag=NamedDrag.Parse(command);
     if(namedDrag!=null&&(browserPage!=null||afterTransfer||background!=null||handle==IntPtr.Zero)){
       End("请在当前应用窗口内指定两个可见控件");return;
     }
     if(RefersToMark(command)&&!CurrentVoiceMark(indicated,handle,process)){
       indicated=null;End("当前窗口没有可用标记，请重新指出目标。");return;
     }
     var markRead=BindReference(true);
     int mode=browserPage==null&&!afterTransfer&&background==null&&markRead==null&&namedDrag==null?Combo("vision").SelectedIndex:0;
     if(background!=null&&!ValidWindow(background)){End("后台窗口已改变");return;}
     var snapshot=appHost!=null&&handle!=IntPtr.Zero&&browserPage==null&&background==null&&!afterTransfer?
       (observed??new Observation()):null;
     if(snapshot!=null&&!snapshot.Current()){End("无法核对目标窗口，请重新指定");return;}
     BindEarlierAnswer(snapshot);
     if(token!=seq||!busy||paused)return;
     pausedView=snapshot;
     var read=new PageRead();
     bool noWindow=handle==IntPtr.Zero&&!pinned&&shared.Count==0&&background==null&&browserPage==null&&
       !afterTransfer&&launchPage==null&&appHost!=null;
     if(agentTask!=null&&(agentTask.First||answeringDetail!=null)&&(snapshot!=null||noWindow)&&reviewed==null&&markRead==null&&
        namedDrag==null&&!localLater&&route.Length==0&&!chainCheck&&!checkingFollow&&requestedAnswer==null&&
        !SensitiveField(task)&&!HasLocalFiles(task)&&!FileQuery.ContainsRequest(task)&&!DraftQuery.HasDestination(task)&&
        task.Length<=512&&!IsScroll(command)&&!IsControlClause(command)&&!SliderRequest(command).Success&&
        !WebSearch.Intent(task)&&!WebSearch.Veto(task)&&!RefersToMark(command)){
       answerOnly=ReadingQuestion(command);
       view=null;
       await SendObservation(token,snapshot,read,intentOnly:true);
       return;
     }
     var work=reviewed!=null&&snapshot!=null&&mode==0?Task.FromResult(reviewed):
       browserPage!=null?browserHost.inspect(handle,process):
       snapshot!=null?appHost.inspect(handle,process,mode):
       handle==IntPtr.Zero?Task.FromResult(new View{area=new Rect(0,0,1,1),controls=new List<Item>()}):ReadPage(handle,process,mode);
     if(!await ProviderReady(work,9000)){
       if(token==seq)End("窗口没有响应，请稍后再试");return;
     }
     var found=await work;
     if(token!=seq)return;
     pausedView=null;
     if(handle!=target||process!=pid){End("目标窗口已改变，请重新指定");return;}
     if(!LaunchPageCurrent())return;
     if(snapshot!=null&&!snapshot.Current()){End("观察期间窗口或共享方式已改变，请重新指定");return;}
     if(background!=null&&!ValidWindow(background)){End("后台窗口已改变");return;}
     if(found==null||found.unstable){End("窗口控件正在更新，未执行操作");return;}
     view=found;
     int completed=leg<route.Length?0:steps.Count;
     if(namedDrag!=null){
       if(completed!=0||!read.Valid()){End("窗口或任务已变化，未开始拖动");return;}
       var drag=namedDrag.ResolvePair(found);
       modelView=snapshot;drag.seq=seq;Receive(json.Serialize(drag));return;
     }
     if(afterTransfer){
       if(!WrittenRouteCurrent()||!ValidWindow(batch.destination)){End("已填写，指令或目标已变化，停止导航");return;}
       var local=Navigation(command,found.controls);
       var direction=WrittenScroll(command);
       if(direction!=null){
         var area=await CheckWindowRead(handle,()=>Scroller(found,direction=="left"||direction=="right"));
         if(token!=seq)return;
         if(area!=null&&GetForegroundWindow()==handle)local=new Reply{action="scroll",id=area.id,text=direction};
       }
       if(local==null){End("已填写，没有找到唯一标签或可滚动的前台区域");return;}
       local.seq=seq;Receive(json.Serialize(local),writtenLocal:true);return;
     }
     if(markRead!=null){
       if(completed!=0||!markRead()){End("查看期间标记已变化，请重新定位");return;}
       var reference=indicated;
       int requested=MarkIndex(reference,command);
       var follow=await CheckWindowRead(handle,()=>FollowMark(reference,found,requested));
       if(token!=seq)return;
       if(!markRead()||MarkIndex(reference,command)!=requested){
         End("标记已失效，请重新定位");return;
       }
       if(follow==null){
         if(reference!=null&&reference.group!=null&&(requested==0||requested>reference.group.ids.Length)){
           var valid=await CheckWindowRead(handle,()=>MatchOrdinal(reference,found.controls,1)!=null);
           if(token!=seq)return;
           if(!markRead()){End("标记已失效，请重新定位");return;}
           if(valid){
             End("请指定标记范围内的编号");
             if(reference==indicated&&CurrentVoiceMark(reference,target,pid))ShowNumbers(reference.group);
             return;
           }
         }
         indicated=null;End("没有找到刚才标记的控件，请重新指出位置。");return;
       }
       follow.seq=seq;Receive(json.Serialize(follow));return;
     }
     if(browserPage==null&&completed==0&&NumberTargets(command,found))return;
     var fast=completed==0&&browserPage==null?SliderCommand(command,view.controls)??Direct(command,view.controls,completed):null;
     if(completed==0&&fast==null&&browserPage==null&&background==null)
       fast=ControlCommand(command,view.controls);
     var scrollGoal=ScrollGoal(command);
     if(completed==0&&scrollGoal!=null&&background==null){
       var area=await ReadDragProvider(()=>Scroller(found,scrollGoal=="left"||scrollGoal=="right"));
       if(token!=seq||paused||!busy)return;
       if(area==null){End("未找到唯一可核对的滚动区域，请指定目标");return;}
       fast=new Reply{action="scroll",text=scrollGoal,id=area.id};
     }
     if(completed==0&&fast==null)fast=browserPage==null?
       Navigation(command,view.controls)??LocalButton(command,view.controls):BrowserNavigation(command,found);
     if(completed==0&&IsScroll(command)){
       var scroller=await CheckWindowRead(handle,()=>Scroller(found));
       if(token!=seq)return;
       if(scroller!=null)fast=new Reply{action="scroll",id=scroller.id,text=command.Contains("上")?"up":"down"};
     }
     answerOnly=ReadingQuestion(command);
     if(browserPage!=null){
       if(!LaunchPageCurrent())return;
       if(fast==null||fast.action=="scroll"&&Resolve(fast).element==null){End("未找到唯一的浏览器控件，请核对页面后重新指定");return;}
       fast.seq=seq;Receive(json.Serialize(fast),true);return;
     }
     if(fast==null&&background!=null&&!(answerOnly&&ValidWindow(background)&&background.handle==handle)){
       if(!pinned&&!afterTransfer&&leg>0&&leg<route.Length){AwaitRouteFocus(background,null);return;}
       End("未找到可在后台操作的导航控件");return;
     }
     if(fast==null&&leg<route.Length&&WindowLabel(command).Length>0){End("没有找到匹配的可见窗口或标签，请核对名称。");return;}
     if(fast==null&&localLater){End("无法确认前一步操作，请单独执行本地任务");return;}
     if(fast==null&&leg<route.Length){
       if(HasWindowReturn(route,leg)){End("前一步无法在本机核对，已停止切回窗口");return;}
       if(leg>0&&!read.BindRemainder(route,leg)){
         if(token==seq&&busy&&!paused)End("已完成前面的步骤，剩余任务或共享范围已改变，未发送页面");
         return;
       }
       route=new string[0];leg=0;
     }
     if(revisionWindow!=IntPtr.Zero&&(fast==null||fast.action!="click"||view.controls[fast.id].kind!="TabItem")){End("改口验收目标不匹配");return;}
     if(fast!=null){modelView=snapshot;fast.seq=seq;Receive(json.Serialize(fast));return;}
     status.Text=found.warning==""?(handle==IntPtr.Zero?"正在思考…":"正在分析 · "+view.controls.Count+" 个控件"):found.warning;
     if(checkingFollow||scrollTest!=IntPtr.Zero){End("未识别本地测试指令");return;}
     if(chainCheck){
       if(target!=chainTarget||mode!=0||!answerOnly||shared.Any(w=>w.handle!=chainTarget&&!pinned)){End("测试窗口或问题不匹配");return;}
       chainCalls++;Record("chain model request "+chainCalls+" remaining="+task+" steps="+String.Join(",",steps));
     }
     // A local route that cannot resolve a control still belongs to the
     // same goal. Continue with observation and verified single steps.
     if(agentTask!=null&&!AgentRunning&&snapshot!=null&&!answerOnly&&!chainCheck&&
        background==null&&!afterTransfer&&draft==null&&browserPage==null&&launchQuestion==null&&activeLookup==null&&
        route.Length==0&&read.command==task&&requestedAnswer==null&&!CanSuggestLookup()){
       agentTask.Begin(task,launchPage!=null||steps.Count>0||confirmWindowChange);
       ExecutionTrail.Record("继续未完成的任务");
     }
     await SendObservation(token,snapshot,read);
   }catch(Exception e){if(token==seq)End(e.GetBaseException().Message);}
 }
 static async Task SendObservation(int token,Observation snapshot,PageRead read=null,ObservationCause cause=ObservationCause.initial,bool intentOnly=false,object approvedSources=null){
     if(token!=seq||!busy||paused)return;
     if(read==null)read=new PageRead();
     if(FileQuery.ContainsRequest(task)){End("请单独指定本地文件任务");return;}
     pausedView=snapshot;
     if(YieldToSpeech()||PossibleOnset()&&!await WaitForOnset(token))return;
     if(token!=seq||!busy||paused)return;
     if(!read.Valid()){End("读取期间模型、输入或共享条件已改变，未发送页面");return;}
     if(snapshot!=null&&!snapshot.Current()){End("发送前窗口或共享方式已变化，请重新指定");return;}
     if(browserHost.settleSearch&&approvedSources==null&&publicRead!=null&&snapshot!=null&&read.DocumentOnly()){
       var stable=await SettleResult(token,view,snapshot,read);
       if(token!=seq||!busy||paused)return;
       if(stable==null||!read.Valid()||!snapshot.Current()){
         if(!snapshot.Current()&&ReviewInterruptedRead(snapshot,read))return;
         End("结果页尚未稳定，未发送页面。");return;
       }
       view=stable;
       if(YieldToSpeech()||!CanCommit(token))return;
     }
     bool lookup=cause==ObservationCause.initial&&!AgentRunning&&CanSuggestLookup();
     requestedWindows=new SwitchTargets{planning=lookup||intentOnly,lookupPreview=lookup,canLaunch=intentOnly&&!pinned&&!answerOnly&&(answeringDetail==null||answeringDetail.field=="application"&&!ReadingQuestion(answeringDetail.goal))};
     modelView=snapshot;pausedView=null;
     HostPage permission;
     if(requestedWindows.planning){
       // Keep the window binding for a possible desktop follow-up, but
       // never serialize the page or watch its content for a text decision.
       status.Text="正在分析问题…";
       ExecutionTrail.Record("分析问题");
       permission=HostPage.Plan(read);
       if(view!=null)view.image=null;
       await SendHostPage(permission.intent,token,permission);
       StartModelDeadline(token,read:read);
       return;
     }
     var outgoing=view;
     if(publicRead!=null){
       if(publicRead!=activeLookup||!PublicLookup(publicRead,true)||!answerOnly||snapshot==null||
          launchQuestion!=task||view==null||view.image!=null||!SameWindow(launchPage,snapshot.Binding())){
         End("公开查询范围已改变，未发送");return;
       }
       var text=view.controls.Where(x=>x.documentText).ToList();
       if(publicRead.observedUrl!=null&&text.Any(x=>!PublicOverlap(x,publicRead.publicExcerpt))){End("当前内容超出已核对的公开范围");return;}
       if(text.Count==0||text.Any(x=>PrivateText(x.originalName??x.name))){
         HandoffTrace.Mark("public-review-needed");
         if(ReviewInterruptedRead(snapshot,read,true))return;
         End("无法核对公开正文，未发送");return;
       }
       outgoing=new View{area=view.area,controls=text,limited=view.limited};
     }
     if(activeLookup!=null&&answerOnly&&!pinned&&snapshot!=null&&agentTask!=null&&agentTask.CanConsult(activeLookup)&&view!=null){
       var linkOwner=agentTask;
       var linkLookup=activeLookup;
       var candidates=await appHost.links(outgoing);
       if(seq!=token||!busy||paused||agentTask!=linkOwner||activeLookup!=linkLookup)return;
       read.links=linkOwner.UnreadLinks(linkLookup,candidates);
       if(read.DocumentOnly()&&read.links!=null){
         int available=outgoing.controls.Count(x=>x.kind=="Hyperlink");
         HandoffTrace.Mark(available==0?"anchors-none":available==1?"anchors-one":"anchors-many");
         if(outgoing.limited)HandoffTrace.Mark("document-limited");
         foreach(var reason in read.links.Select(x=>x.Rejection()).Where(x=>x!=null).Distinct())
           HandoffTrace.Mark("link-reject-"+reason);
         var safe=read.links.Where(x=>x.Automatic()).ToArray();
         if(safe.Length!=read.links.Length)HandoffTrace.Mark("public-links-filtered");
         read.links=safe;
         HandoffTrace.Mark(safe.Length==0?"links-none":safe.Length==1?"links-single":"links-multiple");
       }
       if(seq!=token||!busy||paused)return;
       if(!read.Valid()||!snapshot.Current()||modelView!=snapshot){
         if(seq==token&&modelView==snapshot&&ReviewInterruptedRead(snapshot,read))return;
         if(seq==token)End("来源页面已变化，未发送");return;
       }
     }
     permission=hostChannel==null?null:new HostPage(read);
     ExecutionTrail.Record(activeLookup!=null?"核对结果":"分析页面");
     if(AgentRunning){agentTask.scope=read;agentTask.observedSource=snapshot==null?null:snapshot.Binding();}
     bool repeatedEvidence=activeLookup!=null&&activeLookup==publicRead&&approvedSources==null&&read.DocumentOnly()&&
       activeLookup.RepeatedEvidence(outgoing.controls.Where(x=>x.documentText&&x.kind=="Text").Select(x=>x.name).ToArray());
     if(repeatedEvidence)HandoffTrace.Mark("evidence-unchanged");
     var payload=new{seq,task,repeatedEvidence,approvedSources,canRecoverSource=approvedSources!=null&&read.confirmedLinks!=null&&publicRead!=null&&read.DocumentOnly(),publicLookup=publicRead!=null&&read.DocumentOnly()&&approvedSources==null,canOpenLink=publicRead!=null&&publicRead==activeLookup&&!activeLookup.continueTask&&read.DocumentOnly()&&approvedSources==null&&browserHost.settleSearch,sourceChoices=read.links==null?null:read.links.Select(x=>new{x.id,host="site-"+Array.FindIndex(read.links,y=>new Uri(y.url).Host==new Uri(x.url).Host)}).ToArray(),agent=agentTask==null?null:agentTask.Frame(answerOnly?"read":steps.Count==0?"observe":"verify",outgoing,read),
       last=agentTask==null?last:requestedAnswer!=null&&requestedAnswer.carrying&&requestedAnswer.source==snapshot&&!requestedAnswer.Expired&&requestedAnswer.scope.Current()?requestedAnswer.text:"",steps=agentTask==null?steps.ToArray():new string[0],answerOnly,lookupPreview=requestedWindows.lookupPreview,queryPlanning=1,reviewedSource=launchQuestion!=null&&answerOnly,controlActions=1,canRequestWindow=CanRequestWindow(),canRequestApplication=CanRequestApplication(),canCarry=AgentRunning&&!answerOnly&&snapshot!=null&&background==null&&!afterTransfer,
       visualReview=AgentRunning&&!answerOnly&&snapshot!=null&&view.image!=null&&view.localDigest!=null&&WatchPixels(),
       allowRecall=answerOnly&&snapshot!=null,instructions=chainCheck?"":opt.custom,model=opt.model,
       // Bind at the owner. Never infer scope from a localized display sentence.
       calendarDate=activeLookup==null?null:activeLookup.calendarDate,lookupBinding=activeLookup==null?null:launchQuestion!=task||task!=activeLookup.question?"invalid":activeLookup.continueTask?"topic":"objective",
       environmentSource=activeLookup==null||activeLookup.environment==null?null:activeLookup.environment.source,
       bindings=activeLookup==null||agentTask==null?null:agentTask.Details(activeLookup.objective),evidenceField=activeLookup==null?null:activeLookup.evidenceField,requiresOriginal=activeLookup!=null&&activeLookup.requiresOriginal,searchGoal=activeLookup==null?null:activeLookup.objective,searchTerm=activeLookup==null?null:activeLookup.query,
       canRefine=!repeatedEvidence&&activeLookup!=null&&activeLookup.CanRefine,attemptedMethods=activeLookup==null?null:activeLookup.methods,attemptedGaps=activeLookup==null?null:activeLookup.gaps,
       observation=snapshot==null?null:ObservationData(view,cause),
       windows=requestedWindows.windows.Select((w,i)=>new{id=i,title=w.name,active=w.handle==target}),
       controls=outgoing.controls.Select(x=>new{x.id,x.kind,x.name,box=Region(x.rect,outgoing.area)}),image=outgoing.image};
     string line=json.Serialize(payload);view.image=null;
     await SendHostPage(line,token,permission);
     StartModelDeadline(token,watched:view,read:read);
 }
 static bool confirmSpokenReference;
 // Unlike seq, this does not change while pausing or advancing a single
 // request. A callback already in the UI queue must not control a new one.
 static volatile int requestGeneration;
 static void Submit(Shared readWindow=null,bool voice=false,bool corrected=false){
   var text=input.Text.Trim();
   if(text.Length==0)return;
   if(IsStop(text)||WebSearch.Veto(text)){Stop();input.Clear();return;}
   if(!voice&&readWindow==null&&batch!=null&&batch.review!=null&&DraftQuery.ChangeIntent(text)){
     ChangeTransfer(batch.review,text,false);return;
   }
   if(!voice&&readWindow==null&&reviewingDraft!=null&&DraftQuery.ChangeIntent(text)){
     ChangeDraft(reviewingDraft,text,false);return;
   }
   if(!voice&&readWindow==null&&waitingLaunch!=null&&SpeechBoundary.EditIntent(text)){
     ChangeLaunchQuestion(waitingLaunch,SpeechBoundary.ChangeQuestion(text),false);return;
   }
   if(!voice&&readWindow==null&&reviewingApp!=null&&SpeechBoundary.EditIntent(text)){
     var old=reviewingApp;int changes;
     ChangeApplication(old,old.query.Edit(text,out changes),false);return;
   }
   if(!voice&&readWindow==null&&reviewingSearch!=null&&SpeechBoundary.EditIntent(text)){
     var approval=reviewingSearch;
     var term=SpeechBoundary.ChangeTerm(text,true);
     if(term==null){End("请重新核对搜索词，未发送");return;}
     input.Clear();RefreshSearch(approval,term,false);return;
   }
   if(readWindow==null&&ReviseAgent(text))return;
   if(AnswerWindowNumber(text))return;
   var correctedWindow=RevisedWindow(text);
   if(correctedWindow!=null){
     if(correctedWindow.Length==0){Stop();status.Text="窗口改口不完整，请单独指定目标窗口";return;}
     text=correctedWindow;corrected=true;
   }
   if(busy&&IsPause(text)){input.Clear();Pause();return;}
   if(busy&&paused&&IsResume(text)){
     if(!voice&&waitingLaunch!=null&&!waitingLaunch.NeedsReview)waitingLaunch.edits.ClearResume();
     else if(!voice&&waitingFocus!=null&&focusWait!=null&&!afterTransfer)focusWait.edits.ClearResume();
     else input.Clear();
     Confirm();return;
   }
   if(text=="清除标注"||text=="清除标记"){Stop();input.Clear();status.Text="已清除";return;}
   if(((FrameworkElement)bar.FindName("options")).IsVisible){
     if(preferences!=null&&preferences.warning!=""){
       HotNotice("请先核对并手动保存设置，再发送任务。");return;
     }
     if(!Save())return;
   }
   if(readWindow!=null){
     if(!ReadingQuestion(text)||target!=readWindow.handle||pid!=readWindow.process||!ValidWindow(readWindow)){End("目标窗口已改变");return;}
   }else if(!voice&&!BrowserIntent(text))FollowApp();
   var continuation=waitingDetail;
   waitingDetail=null;
   if(continuation!=null&&(busy||readWindow!=null||!continuation.Live()||BrowserIntent(text)||
      SensitiveField(text)||HasLocalFiles(text)||text.Length>96))continuation=null;
   var recall=TakeAnswer(text);
   if(!FileOrder.Undo(text))fileUndo=null;
   var files=TakeFiles(text);
   requestGeneration++;
   BeginRoute(text,voice,corrected);
   bool startsWithMark=RefersToMark(route.Length==0?text:route[0]);
   if(!startsWithMark)indicated=null;
   if(busy){
     if(!BrowserIntent(task)&&applicationRequest==null&&waitingLaunch==null&&!HasLocalFiles(task)&&!SelectionRequest(task)&&draft==null&&!DraftQuery.Intent(task)&&!RawClauses(task).Any(TextEdit.Intent))
       last=Clip(last+"\n先前任务："+task+" 已执行："+String.Join(",",steps));
     Stop(!voice&&readWindow==null,startsWithMark);
   }
   answeringDetail=continuation;
   agentTask=continuation==null?new AgentTask():continuation.owner??new AgentTask();
   if(continuation==null)ExecutionTrail.Reset();
   ExecutionTrail.Record(continuation==null?"收到任务":"收到补充");
   requestedAnswer=recall;
   requestedFiles=files;
   resultVisible=false;CancelSpeech();Silence();ClearMarkers();task=text;background=readWindow;input.Clear();steps.Clear();Next();
 }
 static Reply Direct(string text,List<Item> options,int completed){
   if(completed!=0)return null;
   var mark=MarkQuery.Parse(text);
   if(mark!=null)return mark.Match(options);
   var words=new Dictionary<string,string>{{"圈出","circle"},{"指向","point"},{"指出","point"},{"标出","circle"},{"箭头指向","arrow"},{"点击","click"},{"双击","double"},{"右键点击","right"}};
   foreach(var pair in words){
     if(!text.StartsWith(pair.Key))continue;
     var label=text.Substring(pair.Key.Length).Trim(' ','“','”','。','？','"');
     if(label.Length==0)return null;
     var found=options.Where(i=>String.Equals(label,i.name,StringComparison.OrdinalIgnoreCase)).ToList();
     // WPF exposes both the checkbox and its caption as named elements.
     var boxes=found.Where(i=>i.kind=="CheckBox").ToArray();
     if(boxes.Length==1&&found.All(i=>i==boxes[0]||i.kind=="Text"&&boxes[0].rect.Contains(i.rect)))
       found=boxes.ToList();
     if(found.Count>1&&pair.Value=="click")found=found.Where(i=>i.kind!="Text").ToList();
     if(found.Count==1)return new Reply{action=pair.Value,id=found[0].id,message=pair.Key+"「"+label+"」"};
   }
   return null;
 }
 static string Clip(string s){return s.Substring(Math.Max(0,s.Length-3800));}
 static Item Resolve(Reply a){
   if(a.id>=0)return view.controls[a.id];
   if(Combo("vision").SelectedIndex!=2)throw new Exception("需要截图模式");
   return new Item{rect=PixelRegion(a.box,view.area),kind="图像",name="截图中的位置"};
 }
 static async void Receive(string line,bool browserLocal=false,bool writtenLocal=false,bool fromHost=false,object receipt=null){
   int owner=seq;
   try{
     var a=json.Deserialize<Reply>(line);
     if(a.models!=null){
       var combo=Combo("models");
       var index=Array.IndexOf(a.models,opt.model);
       if(index<0&&!String.IsNullOrEmpty(opt.model)){
         // Never silently redirect a saved choice when discovery is incomplete.
         var choices=new object[a.models.Length+1];
         choices[0]=new System.Windows.Controls.ComboBoxItem{Content=opt.model+"（暂不可用）",IsEnabled=false};
         Array.Copy(a.models,0,choices,1,a.models.Length);
         combo.ItemsSource=choices;combo.SelectedIndex=0;
       }else{
         combo.ItemsSource=a.models;
         combo.SelectedIndex=a.models.Length==0?-1:Math.Max(0,index);
         ReadModelChoice();
       }
       return;
     }
     if(diagnostic!=null&&a.seq==-770){diagnostic.TrySetResult(a);return;}
     if(a.barState=="show"||a.barState=="hide"){
       barReceipt.Expect(a.barRequest,a.barState=="show");
       if(DateTime.UtcNow<sidebarUntil)Record("SIDEBAR REQUEST "+a.barState);
       if(a.barState=="show"){
         if(!bar.IsVisible||dismissing)Show(takeFocus:false);else ReportVisibility();
       }else if(!bar.IsVisible)ReportVisibility();
       else if(!dismissing)DismissBar();
       return;
     }
     if(a.show){Toggle();return;}
     if(a.stop){Stop();return;}
     if(a.action=="draftRetry"||draft!=null&&draft.RetryingRead||
        a.action=="organizeFiles"||fileOrder!=null||batch!=null&&batch.rich||a.action=="draftSources"||
        draft!=null&&draft.sources!=null&&!draft.sources.approved)return;
     if(!busy||a.seq!=seq||paused)return;
     var permission=modelRead;
     if(fromHost&&(permission==null||receipt!=permission.receipt))return;
     if(afterTransfer!=writtenLocal)return;
     if(a.action=="application"||applicationRequest!=null||
        a.action=="browser"||BrowserTask()||browserPage!=null&&!browserLocal)return;
     if(YieldToSpeech()||PossibleOnset()&&!await WaitForOnset(a.seq))return;
     if(a.seq!=seq||!busy||paused||permission!=modelRead||!ReplyScopeCurrent())return;
     if(permission!=null&&permission.evidenceOnly){
       if(!fromHost)return;
       bool supported=permission.DocumentOnly()&&permission.Valid(false)&&!HostStopPending&&
         a.action=="answer"&&a.verifiedSnapshot&&!a.copyable&&DraftText(a.message)&&a.message.Length<=900&&
         a.missingField==null&&a.lookupSpan==null&&a.lookupQuery==null;
       if(permission.boundOriginal){
         HandoffTrace.Mark(supported?"original-answer-delivered":"original-proof-failed");
         ExecutionTrail.Record(supported?"核实原文":"原文证据不足");
         End(supported?a.message:"已打开原文，未能核实结论。");return;
       }
       End("未能核实前台页面。"+(supported?"依据已获取的公开资料，"+a.message:"现有资料不足以核实结果。"));return;
     }
     if(a.action=="presentLink"||a.action=="linkUnavailable"||a.action=="sourcesUnavailable"){
       bool batchFailed=a.action=="sourcesUnavailable";
       if(!fromHost||permission==null||permission.openOnly==batchFailed)return;
       if(permission.displayOnly||permission.confirmedLinks==null||
          (batchFailed?permission.confirmedLinks.Length<1:permission.confirmedLinks.Length!=1)||!answerOnly||publicRead==null||
          activeLookup!=publicRead||activeLookup.continueTask||launchQuestion!=task||modelView==null||
          pending!=null||requestedWindows==null||steps.Count!=0||!SameWindow(launchPage,modelView.Binding())){End("展示条件已改变，未请求打开。");return;}
       if(batchFailed||a.action=="linkUnavailable"){
         permission.openOnly=false;
         await ReobserveAfterFailure(permission,modelView,batchFailed?"sources":"openLink");return;
       }
       if(String.IsNullOrWhiteSpace(a.publicText)||a.publicText.Length>6500){End("未核实公开来源");return;}
       bool opened=PresentOriginal(permission,1,modelView);
       permission.openOnly=false;
       HandoffTrace.Mark(opened?"original-tab-requested":"original-tab-skipped");
       if(!opened){End("未能派发打开请求，已停止");return;}
       await ObserveLinkEffect(permission,a.publicText);
       return;
     }
     if(permission!=null&&permission.displayOnly&&(!fromHost||!permission.DocumentOnly()||a.action!="answer"||
        !a.verifiedSnapshot||!a.copyable||a.missingField!=null||a.lookupSpan!=null||a.lookupQuery!=null||a.clarifyLocation)){
       End("已接管桌面，未获得可核实的答复，已停止后续操作。");return;
     }
     if(requestedWindows!=null&&requestedWindows.planning){
       var bound=modelView;
       bool canLookup=requestedWindows.lookupPreview,canLaunch=requestedWindows.canLaunch;
       CancelModelDeadline();requestedWindows=null;modelView=null;
       int nextToken=++seq;
       var context=answeringDetail;answeringDetail=null;
       if(context!=null){
         HandoffTrace.Mark(a.continuesGoal?"detail-continued":"detail-replaced");
         if(!a.continuesGoal)agentTask=new AgentTask();
         else if(agentTask!=null&&context.owner==agentTask)agentTask.BindDetail(context.field,task);
       }
       if(a.action=="appPlan"){
         var label=a.appLabel;
         var launch=AppQuery.Parse("启动应用"+label);
         bool currentWindow=bound!=null?bound.Current():target==IntPtr.Zero&&pid==0&&shared.Count==0&&background==null;
         if(nextToken!=seq||!busy||paused)return;
         if(!canLaunch||agentTask==null||answerOnly||pinned||appHost==null||launch==null||launch.label!=label||String.IsNullOrWhiteSpace(label)||
            !task.Contains(label)||route.Length!=0||!currentWindow||permission==null||!permission.SameScope()){
           End("无法从原任务核对应用名称，未启动");return;
         }
         if(context!=null||a.continuesGoal){
           if(context==null||context.field!="application"||!a.continuesGoal||task.Trim()!=label||
              ReadingQuestion(context.goal)||context.goal.Length+label.Length>490){
             End("应用补充与原任务不匹配，未启动");return;
           }
           task=context.goal;
           BeginRoute(task);route=new string[0];
         }
         launch.tail=task;
         applicationRequest=new AppRequest{query=launch,agentLaunch=true};
         await ResolveApplication(nextToken,applicationRequest);return;
       }
       if(a.action=="desktopPlan"){
         if(a.continuesGoal){
           if(context==null||context.goal.Length+task.Length>511){End("原任务已失效，请重新指定");return;}
           task=context.goal+" "+task;answerOnly=answerOnly||context.readGoal||ReadingQuestion(context.goal);
           BeginRoute(task);route=new string[0];
         }
         if(agentTask!=null&&!answerOnly&&bound!=null&&route.Length==0)agentTask.Begin(task,false);
         if(bound==null&&target==IntPtr.Zero&&agentTask!=null&&shared.Count==0&&!pinned){
           // A desktop decision needs a real source. Keep the original
           // goal for the next user turn instead of sending an empty page.
           if(context!=null&&context.field=="application"&&a.continuesGoal){
             End("仍未找到可核对的应用窗口，未读取任何页面。");return;
           }
           AskForDetail(task,"application");return;
         }
         if(bound==null&&view==null)view=new View{area=new Rect(0,0,1,1),controls=new List<Item>()};
         var nextRead=new PageRead(browserHost.inputStamp());
         if(bound!=null)await Reobserve(nextToken,bound,nextRead,ObservationCause.refresh);
         else if(target==IntPtr.Zero)await SendObservation(nextToken,null,nextRead,ObservationCause.refresh);
         else End("无法核对当前窗口，未发送页面");
         return;
       }
       if(a.action!="answer"){End("问题分析未返回有效结果，未执行操作");return;}
       string areaReply=fromHost&&a.continuesGoal&&context!=null&&context.field=="location"?task:null;
       if(a.continuesGoal){
         if(context==null||context.goal.Length+task.Length>254){End("补充问题已失效，请重新提问。");return;}
         task=context.goal+" "+task;
         answerOnly=answerOnly||context.readGoal||ReadingQuestion(context.goal);
         // The objective belongs to this turn. Only a multi-step task can
         // separately propose an exact excerpt for public discovery.
         if(a.lookupSpan!=null&&a.lookupSpan!=task&&
            (!a.continueTask||answerOnly||agentTask==null||ReadingQuestion(task)||
             String.IsNullOrWhiteSpace(a.lookupSpan)||!task.Contains(a.lookupSpan))){
           HandoffTrace.Mark("detail-invalid-scope");End("无法核对补充内容，未搜索。");return;
         }
       }
       // Only task-only proposals may label exact excerpts. Never learn
       // constraints from a page, and never use them as an action permit.
       if(agentTask!=null&&a.constraints!=null){
         foreach(var pair in a.constraints)
           if(!String.IsNullOrWhiteSpace(pair.Value)&&task.Contains(pair.Value)&&
              !agentTask.Details(task).ContainsKey(pair.Key))agentTask.BindDetail(pair.Key,pair.Value);
       }
       if(a.clarifyLocation||a.missingField!=null){
         AskForDetail(task,a.clarifyLocation?"location":a.missingField);return;
       }
       if(a.lookupSpan==null){End(a.message??"未收到查询建议");return;}
       if(!canLookup||!OfferLookup(a.lookupSpan,a.lookupQuery,a.continueTask&&!answerOnly&&agentTask!=null&&!ReadingQuestion(task),a.evidenceField,areaReply,fromHost&&areaReply==null&&!a.continueTask,fromHost?a.datePhrase:null,fromHost?a.dayOffset:null,fromHost&&a.requiresOriginal))End("无法核对搜索范围，未联网。请明确指定搜索词。");
       return;
     }
     // A verified, display-only answer is about the previously authorized
     // document. It never authorizes another observation, link or action.
     if(fromHost&&a.verifiedSnapshot&&a.action=="answer"&&a.copyable&&a.lookupSpan==null&&
        a.lookupQuery==null&&!a.clarifyLocation&&a.missingField==null&&DraftText(a.message)&&a.message.Length<=900&&
        permission!=null&&permission.DocumentOnly()&&permission.Valid(false)&&!HostStopPending&&
        modelView!=null&&modelView.Bound()&&SameWindow(launchPage,modelView.Binding())&&
        requestedWindows!=null&&pending==null&&steps.Count==0&&!pinned&&activeLookup!=null&&!activeLookup.continueTask){
       var source=modelView;
       bool same=source.Current();
       if(a.seq!=seq||!busy||paused||modelRead!=permission||modelView!=source||HostStopPending||
          !permission.DocumentOnly()||!permission.Valid(false)||!source.Bound())return;
       CancelModelDeadline();
       ExecutionTrail.Record("返回答复");
       int done=seq;
       End((activeLookup.environment==null?"":activeLookup.environment.Prefix())+(same?"":"根据刚才读取的公开页面，")+a.message);
       if(seq==unchecked(done+1)&&!busy){
         HandoffTrace.Mark(same?"answer-delivered":"snapshot-delivered");
         if(same)recentAnswer=new SavedAnswer{source=source,text=a.message};
       }
       return;
     }
     if(permission!=null&&permission.displayOnly){End("已接管桌面，回复未通过核对。");return;}
     var live=liveObservation;
     bool verify=requestedWindows!=null&&draft==null&&a.action!="wait"&&(a.action!="answer"||launchQuestion!=null||AgentRunning);
     // A plain question carries no page content and cannot dispatch an action.
     // Keep the normal identity, epoch and scope checks below, without a second tree read.
     if(verify&&fromHost&&requestedWindows!=null&&a.action=="answer"&&permission!=null&&permission.DocumentOnly()&&
        !a.copyable&&!a.verifiedPartial&&!a.verifiedSnapshot&&!a.visualProof&&!a.clarifyLocation&&
        a.lookupSpan==null&&a.lookupQuery==null&&pending==null&&modelView!=null&&
        EnvironmentTools.PublicField(a.missingField)){
       HandoffTrace.Mark("detail-identity-only");verify=false;
     }
     // Frozen public evidence cannot authorize an action. A link batch has
     // its own fresh element/name/bounds/URL check in ConfirmSources.
     if(verify&&fromHost&&answerOnly&&permission!=null&&permission.DocumentOnly()&&
        activeLookup!=null&&activeLookup==publicRead&&!activeLookup.continueTask&&
        launchQuestion==task&&modelView!=null&&pending==null&&!HostStopPending&&
        !pinned&&steps.Count==0&&!a.visualProof&&a.lookupSpan==null&&a.lookupQuery==null){
       if(a.action=="answer"&&a.verifiedPartial&&!a.copyable&&!a.verifiedSnapshot&&!a.clarifyLocation&&
          EnvironmentTools.PublicField(a.missingField)&&DraftText(a.message)&&a.message.Length<=360&&!SensitiveField(a.message)){
         HandoffTrace.Mark("partial-frozen");verify=false;
       }else if((a.action=="sources"||a.action=="openLink")&&permission.links!=null&&a.sourceIds!=null&&
                ChooseSources(permission.links,a.sourceIds)!=null){
         HandoffTrace.Mark("sources-recheck-links");verify=false;
       }
     }
     if(a.visualProof&&(live==null||!AgentRunning||answerOnly||a.action!="answer"||view==null||
        view.localDigest==null||!WatchPixels())){End("画面核对条件已改变，未确认结果");return;}
     if(live!=null&&(!await live.AcceptReply(verify,Environment.TickCount,a.visualProof,fromHost&&a.action=="reviewQuery")||liveObservation!=live||!busy||a.seq!=seq||paused))return;
     if(YieldToSpeech()||PossibleOnset()&&!await WaitForOnset(a.seq))return;
     if(a.seq!=seq||!busy||paused||permission!=modelRead||!ReplyScopeCurrent())return;
     var snapshot=modelView;
     bool changed=snapshot!=null&&!snapshot.Current();
     if(a.seq!=seq||!busy||paused||permission!=modelRead||snapshot!=modelView||!ReplyScopeCurrent(false))return;
     if(changed){
       if(ReviewInterruptedRead(snapshot,permission))return;
       if(!OfferChangedPage(snapshot,null))End("模型回复时窗口或共享方式已改变，已停止");
       return;
     }
     if(!LaunchPageCurrent())return;
     if(YieldToSpeech())return;
     if(a.seq!=seq||!busy||paused||permission!=modelRead||snapshot!=modelView||!ReplyScopeCurrent(false))return;
     CancelModelDeadline();
     var offered=requestedWindows;requestedWindows=null;
     modelView=null;
     a.observed=snapshot;
     a.fromModel=offered!=null;
     if(writtenLocal&&(!WrittenRouteCurrent()||a.fromModel||!ValidWindow(batch.destination)||
        a.action=="scroll"&&(!WrittenScrollMatches(a)||GetForegroundWindow()!=target))){
       End("已填写，后续导航已失效");return;
     }
     if(draft!=null){
       var active=draft;
       if(snapshot!=active.snapshot||pending!=null||active.text!=null||!answerOnly)return;
       int token=++seq;
       try{
         bool ready=active.Current(true);
         if(!active.Owns(token))return;
         if(!ready){End("来源或目标已变化，未填写");return;}
         if(a.action=="wait"){await Reload(snapshot);return;}
         if(a.action!="draft"||!DraftText(a.text)||a.box!=null||a.end!=null||a.window!=-1||a.id!=0||a.expect!=null){
           End(a.action=="answer"&&!String.IsNullOrWhiteSpace(a.message)?"未填写 · "+a.message:"没有收到可核对的草稿，未填写");return;
         }
         active.text=active.sources==null?a.text:active.sources.Accept(a.text);
         if(active.text==null){reloads=0;Next();return;}
         await active.Present(token);
       }catch(Exception e){if(token==seq&&draft==active)End(e.GetBaseException().Message);}
       return;
     }
     if(a.action=="answer"&&a.missingField!=null&&activeLookup!=null&&EnvironmentTools.PublicField(a.missingField)&&
        a.fromModel&&answerOnly&&launchQuestion==task&&snapshot!=null&&pending==null){
       bool useful=fromHost&&a.verifiedPartial&&!a.copyable&&!a.verifiedSnapshot&&!a.clarifyLocation&&
         a.lookupSpan==null&&a.lookupQuery==null&&activeLookup.lookup&&!activeLookup.continueTask&&
         permission!=null&&!HostStopPending&&DraftText(a.message)&&a.message.Length<=360&&!SensitiveField(a.message);
       HandoffTrace.Mark(useful?"agent-partial":"agent-clarify");
       AskForDetail(activeLookup.objective,a.missingField,useful?a.message:null,useful);return;
     }
     if(a.action=="sources"||a.action=="openLink"){OfferSources(a,permission,snapshot);return;}
     if(a.action=="requestApplication"){await RequestApplication(a,permission,snapshot);return;}
     if(a.action=="requestWindow"){RequestWindow(a,permission,snapshot);return;}
     if(a.action=="reobserve"){
       if(!a.fromModel||!AgentRunning||answerOnly||!agentTask.Recover(permission,snapshot)){
         End("无法在原授权范围内重新观察，未重复操作。");return;
       }
       await Reload(snapshot);return;
     }
     if(a.action=="clarify"){
       if(!AgentRunning||answerOnly||!a.fromModel||snapshot==null||pending!=null){End("无法核对补充请求");return;}
       agentTask.Ask(a.missingField,snapshot);return;
     }
     if(a.action=="draft"||a.action=="draftPreview"){End("没有对应的待填写请求，已停止");return;}
     if(a.action=="wait"){
       if(offered==null||snapshot==null||pending!=null){End("无法核对等待请求，已停止");return;}
       await Reload(snapshot);return;
     }
     if(a.action=="reviewQuery"||a.clarifyLocation){
       var original=activeLookup;
       if(!a.fromModel||!answerOnly||original==null||snapshot==null||launchQuestion!=task||
          original.question!=task||pinned||pending!=null||input.Text.Length!=0){
         End("无法核对原问题，未继续搜索");return;
       }
       if(a.clarifyLocation){AskForDetail(original.objective,"location");return;}
       string nextCommand;
       var alternate=WebSearch.Lookup(original.originalTerm,original.objective,out nextCommand,false,a.lookupQuery);
       if(String.IsNullOrWhiteSpace(a.lookupQuery)||alternate==null||!alternate.After(original,a.lookupMethod,a.lookupGap)){
         End("没有可核对的新搜索词，未重复查询。");return;
       }
       alternate.isolatedRewrite=fromHost&&a.isolatedRewrite&&permission!=null&&permission.DocumentOnly()&&
         original==publicRead&&(alternate.SamePublicTopic(original)||a.equivalentTopic&&alternate.EquivalentDiscovery(original));
       HandoffTrace.Mark(alternate.isolatedRewrite?"public-rewrite":
         !fromHost||!a.isolatedRewrite?"rewrite-untrusted":permission==null||!permission.DocumentOnly()||original!=publicRead?
         "rewrite-scope-changed":"rewrite-topic-review");
       activeLookup=null;launchPage=null;launchQuestion=null;
       ClearLaunchSource();requestGeneration++;task=nextCommand;BeginRoute(task);answerOnly=false;
       StartLookup(++seq,alternate);return;
     }
     if(answerOnly&&a.action!="answer"){End("本次只查看页面，未执行额外操作。");return;}
     owner=++seq;
     if(a.fromModel&&a.action=="answer"&&a.lookupSpan!=null){
       End("页面回复不能发起搜索，未联网。");
       return;
     }
     if(a.action=="answer"||a.action=="clear"||IsMark(a.action)){
       if(IsMark(a.action)&&MarkThenReference()){
         if(ReturningReference()>=0&&(a.fromModel||windowTrail==null||a.id<0)){
           End("无法核对跨窗口标记，已停止");return;
         }
         var marked=Resolve(a);
         RememberMark(marked);
         if(indicated==null){End("无法核对标记身份，请重新指定目标");return;}
         if(windowTrail!=null)windowTrail.SaveMark();
         Mark(marked.rect,a);FinishLeg(a.message);return;
       }
       if(a.action=="answer"&&a.fromModel)ExecutionTrail.Record(a.message!=null&&a.message.StartsWith("请求失败")?"请求失败":"返回答复");
       last=Clip(last+"\n"+task+" → "+a.message);
       var earlier=requestedAnswer;
       bool keep=earlier!=null&&earlier.carrying&&earlier.source==snapshot&&
         !earlier.Expired&&earlier.scope.Current()&&ReadingQuestion(task);
       End(a.message);
       if(a.action=="answer"&&a.copyable&&answerOnly&&snapshot!=null&&offered!=null&&
          seq==unchecked(owner+1)&&!busy&&DraftText(a.message)&&a.message.Length<=900)
         recentAnswer=new SavedAnswer{source=snapshot,text=a.message,older=keep?earlier:null};
       if(IsMark(a.action)){
         var item=Resolve(a);
         if(browserLocal)browserHost.mark(item,a);
         else{SetForegroundWindow(target);Mark(item.rect,a);}
         RememberMark(item);
       }
       Speak(a.message);return;
     }
     if(a.action=="switch"){
       if(offered==null)throw new InvalidOperationException("切换请求已过期");
       var destination=offered.Bind(a);
       if(AgentRunning&&!agentTask.CanSwitchTo(destination)){
         if(agentTask.Recover(permission,snapshot)){await Reload(snapshot);return;}
         End("没有新的操作结果，已停止重复切换窗口。");return;
       }
       a.excerpt=ExcerptFor(a);
       pending=a;
       status.Text="切换窗口 · "+destination.name+(a.excerpt==null?"":a.excerpt.Notice());
       BindSwitchPreview(a);
       if(a.excerpt==null&&!(AgentRunning&&agentTask.Manual)&&!confirmWindowChange&&Check("auto")&&destination.handle!=target&&ExplicitWindowSwitch(CurrentTask(),destination)){AfterDelay(seq);return;}
     }else{
       var item=Resolve(a);
       if(a.fromModel&&RepeatsActivation(a,item,view)){
         if(AgentRunning&&agentTask.Recover(permission,snapshot)){await Reload(snapshot);return;}
         End("已拦截重复操作，请核对上一步的结果");return;
       }
       bool goalAction=ControlGoal(a.action);
       bool guarded=goalAction||a.action=="key"||a.action=="append"||a.action=="prepend"||a.action=="range"||ExtraScroll(a);
       if(ExtraScroll(a)){
         if(!new[]{"left","right","top","bottom"}.Contains(a.text))throw new Exception("不支持该滚动方向");
         a.message="仅滚动可读取的区域，完成后核对位置。";
       }
       if(guarded&&(a.id<0||a.box!=null||item.element==null||background!=null||afterTransfer&&!WrittenScrollMatches(a)||
          (item.originalName??item.name)!=item.name||SensitiveField(item.name))){
         End("请指定当前窗口内可核对的非敏感控件");return;
       }
       if(goalAction||a.action=="key"){
         if(a.action=="key"&&(a.text==null||!keyPlans.ContainsKey(a.text)))throw new Exception("不支持该按键组合");
         int stamp=seq,process=pid;var handle=target;
         var goalPreview=await ReadDragProvider(()=>{
           Action unused;
           return InspectGoal(item,a.action,handle,process,out unused);
         });
         if(stamp!=seq||!busy||paused)return;
         if(goalPreview==null||process!=pid||handle!=target){
           End("无法核对控件状态或此控件不支持该操作");return;
         }
         a.goal=goalPreview;
         if(goalAction){
           a.text=null;
           a.message=goalPreview.achieved?"当前已是目标状态，确认后只核对。":
             a.action=="select"?"将单独选中此项，可能取消其他选择。":"将核对操作后的控件状态。";
         }else a.message="将聚焦到该控件并发送一次按键，请核对目标和应用快捷键。";
       }
       if(a.action=="append"||a.action=="prepend"){
         if(item.kind!="Edit"||steps.Contains(a.action+" "+item.name+" "+a.text)){
           End("目标不是输入框或已追加过相同内容，请核对后重试");return;
         }
         a.editMode=a.action;a.action="fill";
       }
       if(a.action=="fill"){
         int stamp=seq,process=pid;var handle=target;var bounds=view.area;
         var readScope=new PageRead();
         var approved=await ReadDragProvider(()=>ReadFill(item,handle,process,bounds,a.text));
         if(stamp!=seq||!busy||paused)return;
         if(approved==null||!readScope.Valid()||handle!=target||process!=pid||view==null||view.area!=bounds){
           End("无法核对输入框或原值，请重新指定可编辑的非敏感输入框");return;
         }
         a.previewFill=approved;
         if(a.editMode!=null)approved.output=MergeEdit(a.editMode,approved.old,a.text);
         a.message=approved.old.Length==0?"目标输入框为空":"将替换已有的 "+approved.old.Length+" 个字符，内容变动后需重新确认";
       }
       if(a.action=="range"){
         int percent;
         if(item.kind!="Slider"||item.element==null||!int.TryParse((a.text??"").TrimEnd('%'),out percent)||percent<0||percent>100)
           throw new Exception("无效的滑块或百分比");
         int stamp=seq,process=pid;var handle=target;
         var binding=new PageRead();
         var preview=await InspectSlider(stamp,item,handle,process);
         if(stamp!=seq||!busy||paused)return;
         if(preview==null||!binding.Valid(false)||binding.command!=task){End("无法核对当前滑块，请重新指定");return;}
         a.previewRange=preview;
         a.message="当前 "+preview.value.ToString("G6")+"，目标 "+preview.Goal(percent).ToString("G6")+" · 不移动系统鼠标";
       }
       a.validMark=CaptureMark();
       var goal=SwitchGoal(CurrentTask());
       if(goal.HasValue&&(Normal(CurrentTask())!="打开它"||item.kind=="CheckBox")){
         if(item.kind!="CheckBox"||a.action!="click"||indicated==null)throw new Exception("请先标出可读取状态的复选框");
         int stamp=seq;
         bool current;
         try{current=await CheckWindowRead(target,()=>ReadSwitch(item));}
         catch{if(stamp==seq)End("无法核对开关状态，已停止");return;}
         if(stamp!=seq||!busy)return;
         if(a.validMark==null||!a.validMark()){End("标记目标已变化，请重新定位");return;}
         if(current==goal.Value){FinishReference("已是目标状态 · "+item.name+" · "+(current?"已开启":"已关闭"));return;}
         a.text=goal.Value?"开启":"关闭";
       }
       var names=new Dictionary<string,string>{{"click","点击"},{"double","双击"},{"right","右键"},{"fill","替换输入"},{"key","按键"},{"range","调节滑块"},{"drag","拖动 · 白点到蓝点"},{"scroll","滚动"}};
       if(a.action!="fill")status.Text=(goalAction?goalNames[a.action]:names[a.action])+" · "+
         (String.IsNullOrEmpty(item.name)?item.kind:item.name)+(String.IsNullOrEmpty(a.text)?"":" → "+a.text)+"\n"+a.message;
       if(a.action=="fill"){
         var name=ReviewFieldName(a.previewFill.name,a.previewFill.old);
         string mode=a.editMode=="append"?"末尾追加":a.editMode=="prepend"?"开头插入":"替换输入";
         if(a.editMode!=null)a.message="保留原有 "+a.previewFill.old.Length+" 个字符，原文改变后需重新确认";
         status.Text=mode+" · "+(name.Length==0?"未命名输入框":name)+" · 60 秒内确认\n"+a.message+
           "\n"+(a.text.Length==0?"将清空输入框":"写入内容\n"+a.text);
       }
       a.validVoiceMark=confirmSpokenReference?a.validMark:null;
       a.requiresPointer=NeedsSystemPointer(a.action,item.element!=null);
       bool mouseOption=OffersSystemPointer(a.action,item,RefersToMark(CurrentTask()));
       if(!guarded&&a.validVoiceMark==null&&!mouseOption&&a.action!="drag"&&a.action!="fill"&&!BackgroundAllowed(a,item))SetForegroundWindow(target);
       if(a.action=="drag"){
         if(!await PreviewDrag(a,item,seq))return;
       }else Mark(item.rect,new Reply{action="preview"});
       pending=a;
       ExecutionTrail.Record("核对操作目标");
       LiveObservation.WatchNavigation(a,Environment.TickCount);
       if(a.validVoiceMark!=null)status.Text="请确认"+(goalAction?goalNames[a.action]:"点击")+"「"+item.name+"」 · "+a.message;
       else if(!(AgentRunning&&agentTask.Manual)&&!guarded&&Check("auto")&&SafeNavigation(a,item)){AfterDelay(seq,item);return;}
       if(guarded||a.action=="fill")a.validControl=BindControlApproval(a,status.Text);
       if(mouseOption){
         ((CheckBox)bar.FindName("systemDrag")).IsChecked=false;
         Panel("systemDrag",true);
         status.Text+=a.requiresPointer?"\n需勾选本次使用系统鼠标。":"\n默认独立点击，勾选后才允许用系统鼠标补充。";
       }
     }
     Btn("approve").Content="确认执行";Panel("controls",true);
   }catch(Exception e){if(owner==seq)End(e.Message);}
 }
 // A delayed navigation may consume only the original resolved request.
 // In particular, a visible confirmation panel is never proof of approval.
 static Func<bool> CaptureNavigation(int token){
   var proposed=pending;
   if(proposed==null||proposed.validVoiceMark!=null||
      (proposed.action!="click"&&proposed.action!="scroll"&&proposed.action!="switch"))return ()=>false;
   var action=proposed.action;var text=proposed.text;var id=proposed.id;var window=proposed.window;
   var command=CurrentTask();var handle=target;var process=pid;var snapshot=view;
   return ()=>token==seq&&busy&&!paused&&pending==proposed&&proposed.validVoiceMark==null&&
     action==proposed.action&&id==proposed.id&&window==proposed.window&&text==proposed.text&&
     handle==target&&process==pid&&view==snapshot&&command==CurrentTask()&&
     (proposed.validMark==null||proposed.validMark())&&Check("auto")&&!Shown("controls");
 }
 static async void AfterDelay(int token,Item destination=null){
   var original=pending;
   var approved=CaptureNavigation(token);
   CursorTravel preview=null;
   if(destination!=null&&approved()&&PreviewFlight(opt.speed,original.action,RefersToMark(CurrentTask()))){
     try{
       Fly(destination.rect,flight:ActionFlight);
       preview=travel;
     }catch(Exception e){if(token==seq&&pending==original)End(e.Message);return;}
   }
   await Task.Delay(Delay);
   if(token!=seq||pending!=original||!await ReadyForAction(token))return;
   if(token!=seq||pending!=original||paused||!busy)return;
   if(!approved()){Pause("自动导航预览已变化，请核对后继续");return;}
   Confirm(false,original,preview);
 }
 static bool SafeNavigation(Reply a,Item item,string spokenClause=null){
   if(a.fromModel&&activations.Any(x=>x.Here&&x.evidence=="unconfirmed"))return false;
   return item.element!=null&&RequestedNavigation(a,item,spokenClause??CurrentTask(),view==null?null:view.controls);
 }
 // Use the same narrow set of explicit navigation requests as the
 // execution guard. Never broaden what unfinished speech can commit.
 static Reply LocalButton(string command,List<Item> options){
   if(!NavigationAllowed(command)||command.IndexOfAny(new[]{'？','?'})>=0)return null;
   foreach(var x in options){
     if(x.kind!="Button"||!navigationButtons.Contains(x.name))continue;
     var a=new Reply{action="click",id=x.id,message="点击「"+x.name+"」"};
     if(RequestedNavigation(a,x,command,options))return a;
   }
   return null;
 }
 static readonly string[] navigationButtons={"设置","帮助","主页","首页","下一页","上一页","展开","收起","Settings","Help","Home","Next page","Previous page"};
 static bool NavigationButtonLabel(string label){
   return navigationButtons.Any(x=>Normal(x).Equals(label,StringComparison.OrdinalIgnoreCase));
 }
 // Spaces, letter case and the UI role cannot disambiguate a spoken label.
 static Item UniqueNavigationTarget(List<Item> options,string label){
   if(options==null||String.IsNullOrEmpty(label))return null;
   Item found=null;
   foreach(var option in options){
     if(option.kind!="TabItem"&&option.kind!="Button")continue;
     if(!Normal(option.name).Equals(label,StringComparison.OrdinalIgnoreCase))continue;
     if(found!=null)return null;
     found=option;
   }
   return found;
 }
 // Re-read the candidate set after the preview delay and cursor flight.
 // Compare the underlying UIA object, never the old list position alone.
 static Item RecheckNavigation(Item expected,IntPtr window,int process,Rect area,Func<bool> current){
   if(!current()||expected.element==null||Bounds(window)!=area||
      (expected.originalName??expected.name)!=expected.name)return null;
   var controls=Scan(window,process,false,true,true);
   if(!current())return null;
   var fresh=UniqueNavigationTarget(controls,Normal(expected.name));
   if(fresh==null||fresh.kind!=expected.kind||fresh.name!=expected.name||fresh.rect!=expected.rect||
      !System.Windows.Automation.Automation.Compare(expected.element,fresh.element)||
      !PlainField(fresh,process)||!InWindow(fresh.element,window)||Bounds(window)!=area||!current())return null;
   return fresh;
 }
 static bool RequestedNavigation(Reply a,Item item,string command,List<Item> options){
   if(!NavigationAllowed(command))return false;
   var clause=ClauseCommand(command);
   if(a.action=="scroll")return IsScroll(clause)&&a.text==(clause.Contains("上")?"up":"down");
   if(a.action!="click"||a.id!=item.id||String.IsNullOrEmpty(item.name))return false;
   if(item.kind=="Button"){
     if(!navigationButtons.Contains(item.name))return false;
     var match=System.Text.RegularExpressions.Regex.Match(clause,@"^(?:打开|进入|选择|点击|点开|点|切换到|切到)("+TransferName+@")\z");
     string label=match.Success?TransferLabel(match.Groups[1].Value):clause;
     return UniqueNavigationTarget(options,label)==item;
   }
   if(item.kind!="TabItem"||options==null)return false;
   var exact=Navigation(clause,options);
   return exact!=null&&exact.id==item.id;
 }
 static bool NavigationAllowed(string command){
   var clause=ClauseCommand(command);
   if(clause.Length==0||Array.IndexOf(windowQuotes,clause[0])>=0||SpokenControl(command)!="")return false;
   if(System.Text.RegularExpressions.Regex.IsMatch(clause,@"^(?:输入|填写|填入|写入|键入|听写|搜索|查找)"))return false;
   if(clause.IndexOfAny(windowQuotes)<0)return true;
   return System.Text.RegularExpressions.Regex.IsMatch(clause,@"^(?:打开|选择|点击|进入|切换到|切到)"+TransferName+@"\z");
 }
 static bool CanApprovePreview(Reply proposal,bool manual,Reply automatic,bool visible,bool enabled,bool pointerGranted=false){
   if(proposal==null||proposal.requiresPointer&&(!manual||!pointerGranted))return false;
   if(manual)return visible&&automatic==null;
   return !visible&&enabled&&proposal==automatic&&proposal.validVoiceMark==null&&
     (proposal.action=="switch"||proposal.action=="click"||proposal.action=="scroll");
 }
 static bool CheckPendingControl(Reply proposal,bool manual){
   if(proposal==null||proposal!=pending||!busy||paused)return false;
   int ticket=seq;
   var observed=proposal.observed;
   var check=proposal.validControl;
   string action=proposal.action;
   bool valid=check==null?action!="range":manual&&check();
   if(ticket!=seq||pending!=proposal||!busy||paused)return false;
   bool same=true;
   try{if(valid&&observed!=null)same=observed.Current();}
   catch(Exception){same=false;}
   // A foreground lookup can dispatch Stop or install another preview.
   // Do not clear the replacement or give it the previous button press.
   if(ticket!=seq||pending!=proposal||!busy||paused)return false;
   if(!same||proposal.observed!=observed){
     End("确认前窗口或共享方式已改变，请重新下达指令");return false;
   }
   if(valid&&action=="range")valid=proposal.previewRange!=null&&Shown("controls")&&check();
   if(ticket!=seq||pending!=proposal||!busy||paused)return false;
   if(!valid||proposal.action!=action||proposal.validControl!=check){
     End("操作预览已过期或输入有变，请重新指定目标");return false;
   }
   return true;
 }
 static async void Confirm(bool manual=false,Reply automatic=null,CursorTravel preview=null){
   if(!busy)return;
   if(AgentRunning&&agentTask.missing!=null)return;
   if(automatic!=null&&(manual||paused||pending!=automatic))return;
   // A quiet correction has already revoked this button. A late click
   // must not turn the preview into a different pause/resume prompt.
   var searchReview=reviewingSearch;
   var appReview=reviewingApp;
   var draftReview=ActiveWriteReview;
   if(draftReview!=null&&(draftReview.changing||DraftQuery.TypingChange(input.Text.TrimStart())))return;
   if(searchReview!=null&&searchReview.changing||appReview!=null&&appReview.changing)return;
   if(YieldToSpeech())return;
   if(afterTransfer&&!WrittenRouteCurrent()){End("已填写，输入或任务已改变，停止后续操作");return;}
   if(windowNumbers!=null){windowNumbers.Present();return;}
   if(paused&&refreshReview!=null){await refreshReview.Resume(manual&&automatic==null);return;}
   if(paused&&waitingLaunch!=null){await ResumeLaunch(manual);return;}
   if(paused&&pageChange!=null){
     if(manual&&automatic==null&&Shown("controls")&&input.Text.Length==0)await ConfirmChangedPage(pageChange);
     else pageChange.Present();
     return;
   }
   if(!LaunchPageCurrent())return;
   if(paused&&reviewing!=null){
     if(input.Text.Length==0)await ResumeReview();
     return;
   }
   if(paused&&waitingFocus!=null&&afterTransfer&&routeFocus==null){
     if(input.Text.Length==0)ResumeWrittenNavigation(waitingFocus);
     return;
   }
   if(paused&&waitingFocus!=null){ResumeFocus();return;}
   if(paused){
     if(input.Text.Length!=0||CheckingWrite)return;
     if(reviewingSearch!=null){
       if(!reviewingSearch.changing)RefreshSearch(reviewingSearch,null,false);
       return;
     }
     if(reviewingApp!=null){
       var app=reviewingApp;
       if(app.changing)return;
       if(!app.Editable(false)||!app.SameScope()){End("应用确认已失效，请重新指定");return;}
       paused=false;cancelledOnPause=null;pausedView=null;applicationRequest=app;
       pending=new Reply{action="application",seq=++seq};
       status.Text=app.prompt;Btn("approve").Content="确认打开";return;
     }
     if(pausedView!=null&&!pausedView.Current()){End("暂停期间页面或共享方式已改变，请重新下达指令");return;}
     ClearMarkers();Next(null,pausedView);return;
   }
   if(pending==null||!manual&&automatic==null||AgentRunning&&agentTask.Manual&&!manual)return;
   if(pending.action=="sources"){if(manual&&automatic==null)await ConfirmSources(pending);return;}
   if(pending.action=="draftRetry"||draft!=null&&draft.RetryingRead){
     if(manual&&automatic==null&&draft!=null&&draft.RetryingRead)await draft.RetryRead();
     return;
   }
   if(pending.action=="draftSources"){
     if(manual&&automatic==null&&draft!=null&&draft.sources!=null)draft.sources.ConfirmRead(draft);
     return;
   }
   if(fileOrder!=null||pending.action=="organizeFiles"){
     if(manual&&automatic==null&&fileOrder!=null)await fileOrder.ConfirmOrder();
     return;
   }
   if(pending.action=="draftPreview"){
     if(!manual||automatic!=null||draft==null||pending.seq!=seq||!Shown("controls"))return;
     if(!draft.Displayed()){End("草稿确认内容已改变，未填写");return;}
     reviewingDraft=null;pending=null;Panel("controls",false);confirmingWrite=true;
     await draft.ConfirmWrite(++seq);return;
   }
   if(pending.action=="application"){
     var approval=applicationRequest;
     if(approval!=null&&approval.changing)return;
     if(!manual||automatic!=null||pending.seq!=seq||!Shown("controls")||
        approval==null||approval.preview==null||!approval.Current(seq))return;
     if(!approval.SameScope()){End("应用确认范围已失效，未启动");return;}
     if(status.Text!=approval.prompt||!Object.Equals(Btn("approve").Content,"确认打开")){
       End("打开应用的确认内容已改变，未启动");return;
     }
     reviewingApp=null;pending=null;Panel("controls",false);confirmingWrite=true;
     await ResolveApplication(++seq,approval);return;
   }
   if(pending.localBrowser){
     if(!manual||automatic!=null||pending.seq!=seq||!Shown("controls")||!BrowserTask())return;
     var approval=pending.search;
     if(approval!=null&&approval.changing)return;
     if(approval==null&&(pending.validBrowser==null||!pending.validBrowser())){
       End("浏览器确认已变化或过期，未启动");return;
     }
     if(approval!=null&&!approval.Displayed()){End("搜索确认已失效，请重新指定");return;}
     var launchLive=pending.launchLive;
     reviewingSearch=null;
     pending=null;Panel("controls",false);confirmingWrite=true;
     await OpenDefaultBrowser(++seq,true,approval,launchLive);return;
   }
   // A coordinate-only or right-click preview must stay available until
   // consent. Do not activate the target or start a flight on a missed tick.
   bool systemDrag=PointerConsent(manual,Shown("controls"),Shown("systemDrag"),Check("systemDrag"));
   if(!CanApprovePreview(pending,manual,automatic,Shown("controls"),Check("auto"),systemDrag))return;
   var watch=liveObservation;
   if(watch!=null&&pending.fromModel&&pending.observed!=null){
     var proposal=pending;
     var stillApproved=ReviewGesture.CaptureFor(Btn("approve"));
     if(stillApproved==null||!await watch.ConfirmNavigation(proposal,Environment.TickCount))return;
     if(!busy||paused||pending!=proposal)return;
     if(!stillApproved()||!CanApprovePreview(proposal,manual,automatic,Shown("controls"),Check("auto"),systemDrag)){
       Pause("确认期间预览或输入已变化，未执行操作");return;
     }
   }
   if(pending.action=="selection"&&(batch==null||batch.displayed==null||!batch.displayed())){
     End("选区确认已过期或指令已变化，未填写当前目标");return;
   }
   if(pending.action=="switch"&&(pending.validSwitchPrompt==null||!pending.validSwitchPrompt())){
     End("窗口预览或输入已变化，请重新指定");return;
   }
   if(pending.browserScroll!=null){
     var scroll=pending;
     if(scroll.validBrowser==null||!scroll.validBrowser()||!manual&&(!Check("auto")||ExtraScroll(scroll))){
       End("浏览器滚动预览已变化，请重新指定");return;
     }
     pending=null;Panel("controls",false);ClearMarkers();
     int ticket=++seq;
     try{await scroll.browserScroll(ticket);}
     catch(OperationCanceledException){if(ticket==seq)Pause("浏览器或输入已变化，请核对页面");}
     catch(Exception e){if(ticket==seq)End(e.Message);}
     return;
   }
   if(pending.excerpt!=null){
     if(!manual||automatic!=null||!Shown("controls"))return;
     if(!pending.excerpt.Live()||pending.validSwitchPrompt==null||!pending.validSwitchPrompt()){
       End("跨窗口引用已过期或内容已改变，未切换");return;
     }
   }
   if(pending.proposal!=null){
     if(!manual||automatic!=null||!Shown("controls"))return;
     if(!Object.Equals(Btn("approve").Content,"确认共享并切换")||!pending.proposal.Current()){
       End("共享确认已失效，未切换");return;
     }
   }
   if(!CheckPendingControl(pending,manual))return;
   var approvedRange=pending.action=="range"?pending.previewRange.Snapshot():null;
   string rangeText=approvedRange==null?null:pending.text;
   if(pending.action=="fill"&&!ApproveFill(pending,manual,Shown("controls"))){
     if(manual)End("填写预览已失效，请重新核对目标和内容");
     return;
   }
   if(pending.action=="drop"&&!ApproveDrop(transfer,pending,manual,Shown("controls")))return;
   if(pending.action=="drop"&&!DropPreviewCurrent(transfer)){
     End("投放光标未停在预览位置，请重新指定");return;
   }
   if(pending.action=="drag"&&(!manual||!Shown("controls")||pending.validControl==null||!DragPreviewCurrent())){
     End("拖动预览已变化，请重新指定起点和终点");return;
   }
   if(pending.validVoiceMark!=null){
     if(!manual||!Shown("controls"))return;
     if(!pending.validVoiceMark()){indicated=null;End("标记目标已变化，请重新定位");return;}
   }
   if(pending.validMark!=null&&!pending.validMark()){indicated=null;End("标记目标已变化，请重新定位");return;}
   confirmingWrite=Shown("controls");
   if(pending.action=="selection"&&batch!=null)batch.review=null;
   if(confirmingWrite)Arm(0);
   var a=pending;pending=null;
   ExecutionTrail.Record("核对执行条件");
   string command=CurrentTask();
   bool referenceAction=RefersToMark(command);
   Rect[] tabUpdate=null;
   var origin=previewStart;var dropTarget=previewEnd;
   var approvedDrag=previewContacts;var approvedDisplays=previewDisplays;
   var token=++seq;
   var motionScope=a.action=="drag"||a.action=="range"?new PageRead():null;
   bool reuse=automatic!=null&&preview!=null&&preview==travel&&!referenceAction;
   Panel("controls",false);ClearMarkers(reuse);
   try{
     if(a.action=="layout"){await Arrange(layout,token);return;}
     if(a.action=="selection"){await SendSelection(selection,token);return;}
     if(a.action=="drop"){
       if(!confirmingWrite)throw new Exception("文件投放必须确认");
       if(transfer!=null&&transfer.ole&&!systemDrag)throw new Exception("未授权使用系统鼠标，已取消投放");
       var job=transfer;
       await ExclusiveDrag(()=>SendDrop(job,token));return;
     }
     if(a.action=="switch"){
       if(!CanCommit(token)&&!await WaitForOnset(token))return;
       var destination=ApprovedWindow(a);
       if(!ValidWindow(destination))throw new Exception("窗口已变化，请重新指定");
       if(focusProvider.CurrentCount==0){Pause("上次窗口请求仍在返回，请稍后核对目标再继续");return;}
       var before=GetForegroundWindow();
       var inputStamp=LastInput();
       if(YieldToSpeech())return;
       if(!CanCommit(token)||!a.validSwitchPrompt())throw new OperationCanceledException();
       bool accepted=before==destination.handle||SetForegroundWindow(destination.handle);
       if(!accepted&&afterTransfer&&batch!=null&&batch.destination!=null&&
          batch.destination.handle==destination.handle&&batch.destination.process==destination.process){
         // Ask the exact application's accessibility provider for focus once.
         // Never synthesize a key or repeat the preceding write.
         await Task.Delay(130);
         if(token!=seq||!busy||paused)return;
         if(before!=IntPtr.Zero&&GetForegroundWindow()==before&&LastInput()==inputStamp&&!MousePressed()){
           if(!a.validSwitch())throw new Exception("切换目标已变化，请重新指定");
           var result=await RequestFocus(1800,()=>CanCommit(token),
             valid=>FocusNamedWindow(destination,before,inputStamp,valid));
           if(token!=seq||!busy||paused)return;
           if(!result.HasValue){
             if(windowTrail!=null)AwaitRouteFocus(destination,a);
             else WaitForWrittenWindow(destination);
             return;
           }
           accepted=result.Value;
         }
       }
       var probe=new FocusProbe(before,destination.handle);
       var clock=System.Diagnostics.Stopwatch.StartNew();
       FocusResult resultFocus;
       for(;;){
         if(token!=seq||paused||!busy)return;
         if(LastInput()!=inputStamp||!a.validSwitchPrompt()){Pause("检测到用户输入，请核对目标后继续");return;}
         if(YieldToSpeech())return;
         resultFocus=probe.Observe(GetForegroundWindow(),clock.ElapsedMilliseconds);
         if(resultFocus==FocusResult.Interrupted){Pause("焦点已改变，请核对目标后继续");return;}
         if(resultFocus!=FocusResult.Waiting)break;
         await Task.Delay(40);
       }
       if(afterTransfer&&Environment.GetCommandLineArgs().Any(x=>x=="--note-first"||x=="--note-focus"))
         Record("switch accepted="+accepted+" active="+(GetForegroundWindow()==destination.handle));
       if(token!=seq)return;
       if(!a.validSwitch()||!ValidWindow(destination)||!a.validSwitchPrompt())throw new Exception("切换目标或输入已变化，请重新指定");
       if(!CanCommit(token)||LastInput()!=inputStamp)throw new OperationCanceledException();
       var foreground=GetForegroundWindow();
       if(foreground!=(resultFocus==FocusResult.Arrived?destination.handle:before))throw new OperationCanceledException();
       background=foreground==destination.handle?null:destination;
       if(background!=null&&(windowTrail!=null||FilesAfterSwitch())){
         AwaitRouteFocus(destination,a);return;
       }
       if(background!=null&&WrittenNavigationNeedsFocus()){
         AwaitFocus(destination,"");
         if(waitingFocus==destination)status.Text="已填写并核对，请在 60 秒内切到「"+destination.name+"」并继续。下一步 · "+route[1];
         return;
       }
       if(background!=null&&afterTransfer&&leg+1==route.Length){WaitForWrittenWindow(destination);return;}
       if(background!=null&&!pinned&&!afterTransfer&&leg<route.Length&&WindowLabel(CurrentTask()).Length>0&&(leg+1>=route.Length||!Check("auto"))){
         AwaitRouteFocus(destination,a);return;
       }
       if(background!=null&&(leg+1>=route.Length||!Check("auto")))throw new Exception("未能切换窗口，已停止");
       CompleteRouteSwitch(destination,foreground,()=>GetForegroundWindow()==foreground&&
         LastInput()==inputStamp&&CanCommit(token)&&a.validSwitchPrompt()&&
         (a.proposal==null||a.proposal.Current()));
       if(a.proposal!=null)a.proposal.Commit();
       if(a.excerpt!=null&&AgentRunning){agentTask.Remember(a.excerpt);}
     }else{
       var x=Resolve(a);
       if(a.action=="fill"&&!confirmingWrite)throw new Exception("请先确认填写内容");
       if(a.action=="range"){
         if(!confirmingWrite||approvedRange==null||a.text!=rangeText||!approvedRange.Matches(a.previewRange))
           throw new Exception("需要确认滑块操作");
         await ExclusiveDrag(()=>AdjustSlider(x,int.Parse(rangeText.TrimEnd('%')),token,approvedRange,motionScope));
         if(token!=seq)return;
         if(!motionScope.Valid()||!CanCommit(token)){End("滑块操作可能已发出，请核对结果，已停止后续操作");return;}
         RetireMotion(token);
         steps.Add("调节 "+x.name+" "+a.text);Receipt("range","dispatched",AgentRunning?AgentTask.Anchor(x,view):null);
         confirmingWrite=false;
         if(leg<route.Length)FinishLeg("已调整 "+x.name+" 至 "+a.text);
         else if(a.fromModel)Next();
         else End("已调整 "+x.name+" 至 "+a.text);
         return;
       }
       bool independentDrag=a.action=="drag"&&!systemDrag&&confirmingWrite;
       var initialFocus=GetForegroundWindow();
       bool nativeOnly=independentDrag||BackgroundAllowed(a,x);
       if(YieldToSpeech())return;
       if(preview!=null&&(!reuse||!PreviewArrived(preview,x.rect))){
         Pause("光标或预览目标已变化，请核对后继续");return;
       }
       if(!nativeOnly&&!SetForegroundWindow(target)&&GetForegroundWindow()!=target)throw new Exception("无法激活目标窗口");
       Arm(0);
       var approach=preview;
       if(!reuse){
         int flight=ActionFlight;
         Fly(x.rect,flight:flight);
         approach=travel;
         if(manual||opt.speed==0)await Task.Delay(flight+30);
         await approach.WaitForArrival();
       }else await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
       if(token!=seq||!busy)return;
       if(!await ReadyForAction(token))return;
       RequireArrival(approach,CursorTarget(x.rect));
       if(!manual&&!Check("auto")){Pause("自动导航已关闭，请核对后继续");return;}
       if((independentDrag?initialFocus==IntPtr.Zero||GetForegroundWindow()!=initialFocus:GetForegroundWindow()!=target&&!BackgroundAllowed(a,x))||Bounds(target)!=view.area){Pause("窗口位置或焦点已改变");return;}
       if((!manual||browserPage!=null||afterTransfer)&&a.action=="click"&&!referenceAction){
         var handle=target;var process=pid;var area=view.area;var stamp=baseline;
         Func<bool> current=()=>token==seq&&handle==target&&process==pid&&LastInput()==stamp;
         var fresh=await ReadDragProvider(()=>RecheckNavigation(x,handle,process,area,current));
         if(token!=seq||!busy)return;
         if(!current()||GetForegroundWindow()!=handle&&!BackgroundAllowed(a,x))throw new OperationCanceledException();
         if(fresh==null||!SafeNavigation(a,x))throw new Exception("无法确认原导航目标仍然唯一，已停止，请重新指定");
       }
       if(referenceAction){
         var saved=indicated;int number=MarkIndex(saved,command);
         if(saved==null)throw new Exception("标记已失效，请重新定位");
         var fresh=await CheckWindowRead(target,()=>{
           var match=FollowMark(saved,new View{controls=Scan(saved.handle,saved.process)},number);
           if(match==null||x.element==null)return null;
           var expected=MarkRuntime(saved,number);
           return expected!=null&&expected.SequenceEqual(x.element.GetRuntimeId())?match:null;
         });
         if(token!=seq||!busy)return;
         if(fresh==null||fresh.action!=a.action||saved!=indicated||!CurrentVoiceMark(saved,target,pid)||
            a.validMark==null||!a.validMark()||LastInput()!=baseline){
           indicated=null;throw new Exception("标记目标已变化，请重新定位");
         }
       }
       var landed=BindLanding(approach,CursorTarget(x.rect));
       var originalTarget=target;var originalArea=view.area;var originalInput=baseline;
       var originalFocus=GetForegroundWindow();
       Func<bool> landing=()=>landed()&&token==seq&&target==originalTarget&&Bounds(originalTarget)==originalArea&&
         GetForegroundWindow()==originalFocus&&(a.action!="key"||KeysReleased(a.text))&&
         LastInput()==originalInput&&!MousePressed()&&(!referenceAction||a.validMark());
       if(a.action=="drag"){
         if(!motionScope.Valid())throw new Exception("拖动确认后输入或共享条件已变化，请重新指定");
         bool located=await Drag(a,x,token,systemDrag,origin,dropTarget,approvedDrag,approach,motionScope,approvedDisplays);
         if(token!=seq)return;
         if(!motionScope.Valid()||!CanCommit(token)||GetForegroundWindow()!=originalFocus||Bounds(originalTarget)!=originalArea||
            MousePressed()||LastInput()!=(systemDrag?baseline:originalInput)){
           End("拖动期间窗口或输入已变化，请核对落点，已停止后续操作");return;
         }
         FinishDragResult(token,located);return;
       }
       if(!LaunchPageCurrent())return;
       if(YieldToSpeech())return;
       PulseCursor();
       if(ControlGoal(a.action)){
         if(!manual||!confirmingWrite||a.goal==null)throw new Exception("需要核对并确认控件操作");
         await ApplyGoal(a,x,token,landing);return;
       }
       var desired=SwitchGoal(command);
       if(desired.HasValue&&x.kind=="CheckBox"&&a.action=="click"){
         await SetMarkedSwitch(x,desired.Value,token,a.validMark,landing);return;
       }
       var review=BeginActionReview(a,x);
       uint dispatched=baseline;
       NavigationCall call=null;
       if(a.action=="scroll"||a.action=="click"&&x.kind=="TabItem"){
         if(afterTransfer&&!WrittenRouteCurrent()){End("已填写，输入或任务已改变，停止导航");return;}
         navigating=call=new NavigationCall(landing:landing);
       }
       Func<bool> navigationCurrent=()=>call.Current()&&LastInput()==dispatched&&
         (GetForegroundWindow()==target||BackgroundAllowed(a,x))&&CanCommit(token);
       if(a.action=="scroll"&&await call.Run(()=>ScrollNative(x,a.text,navigationCurrent,call.Dispatch))){
         if(token!=seq)return;
       }else if(token!=seq||LastInput()!=baseline){if(token==seq)Pause();return;}
       else if(a.action=="scroll"&&x.element!=null){
         End("未找到支持独立滚动的控件。");return;
       }else if(a.action=="click"&&x.kind=="TabItem"){
         await call.Run(()=>{
           SelectTab(x,()=>navigationCurrent()&&(!referenceAction||a.validMark())&&CanCommit(token),call.Dispatch);
           return true;
         });await Task.Delay(120);
         if(token!=seq||!busy)return;
         if(!await CheckWindowRead(target,()=>Selected(x)))throw new Exception("未能确认标签切换，已停止");
         if(token!=seq||!busy)return;
         var groupRef=indicated;
         if(referenceAction&&groupRef!=null&&groupRef.group!=null){
           var frames=await CheckWindowRead(target,()=>TabFrames(groupRef,x));
           if(token!=seq||!busy)return;
           if(groupRef!=indicated||frames==null){
             indicated=null;End("已选择标签，原标记已变化，请重新定位");return;
           }
           tabUpdate=frames;
         }else if(referenceAction&&groupRef!=null){
           var area=view.area;
           var frame=await CheckWindowRead(target,()=>SingleTabFrame(groupRef,x,area));
           if(token!=seq||!busy)return;
           if(groupRef!=indicated||!frame.HasValue){
             indicated=null;End("已选择标签，原标记已变化，请重新定位");return;
           }
           tabUpdate=new[]{frame.Value};
         }
         if(referenceAction&&(!navigationCurrent()||MousePressed()||GetForegroundWindow()!=originalFocus||Bounds(originalTarget)!=originalArea)){
           indicated=null;End("标签已选择，窗口或输入已改变，请重新定位");return;
         }
       }else if(a.action=="fill"){
         if(!await FinishFill(FillConfirmed(a,x,token,landing),token,(a.editMode??a.action)+" "+x.name+" "+a.text,a.previewFill))return;
       }else if(a.action=="click"){
         navigating=call=new NavigationCall(label:"点击",landing:landing);
         bool invoked=await call.Run(()=>NativeAction(a,x,()=>navigationCurrent()&&
           (!referenceAction||a.validMark())&&CanCommit(token),call.Dispatch));
         if(!invoked&&token==seq){
           if(LastInput()!=dispatched){Pause();return;}
           if(referenceAction||Check("auto")&&SafeNavigation(a,x))throw new Exception("该控件不支持独立点击，已停止");
           if(!call.Current())throw new OperationCanceledException();
           await Perform(a,x,systemDrag,token,call);
           dispatched=baseline;
         }
       }else{
         if(call==null)navigating=call=new NavigationCall(label:a.action=="key"?"按键":"鼠标",landing:landing);
         await Perform(a,x,systemDrag,token,call);
         dispatched=baseline;
       }
       if(token!=seq)return;
       if(call!=null&&navigating==call){
         if(!call.Unedited()||afterTransfer&&!WrittenRouteCurrent()){
           if(token==seq)End(call.label+"期间输入已改变，请核对窗口，已停止后续操作");return;
         }
         if(token!=seq||navigating!=call)return;
         navigating=null;
       }
       if(a.action!="fill"){steps.Add(a.action+" "+x.name+" "+a.text);Receipt(a.action,a.action=="click"&&x.kind=="TabItem"?"verified":"dispatched",AgentRunning&&a.id>=0?AgentTask.Anchor(x,view):null);}
       if(review!=null){
         confirmingWrite=false;
         await ReviewActivation(review,token,dispatched);return;
       }
     }
     confirmingWrite=false;
     if(referenceAction){
       if(!PublishReference(command,a.validMark,tabUpdate,()=>CanCommit(token)&&busy&&!paused)){
         if(token==seq){indicated=null;End("操作可能已发出，标记已变化，请重新定位",verifyResult:true);}
         return;
       }
       if(indicated!=null&&indicated.group!=null){
         FinishReference("已选择第 "+indicated.group.chosen+" 项 · 可接着说“点上一个”或“点下一个”");
       }else FinishReference("已点击刚才标记的控件");
       return;
     }
     if(leg<route.Length){FinishLeg((a.action=="key"||a.action=="click"&&Resolve(a).kind!="TabItem"?"已发出操作，请核对结果 · ":"已完成 · ")+CurrentTask());return;}
     if(!AgentRunning&&a.action=="click"&&steps.Count==1&&Navigation(Normal(task),view.controls)!=null&&Resolve(a).kind=="TabItem"){
       last=Clip(last+"\n"+task+" → 已选中 "+Resolve(a).name);End("已选中 "+Resolve(a).name);return;
     }
     status.Text="正在核对操作结果…";Arm(0);
     await Task.Delay(Delay);
     if(busy&&token==seq)Next();
   }catch(OperationCanceledException){if(token==seq)Pause("操作前检测到输入或窗口变化");}
   catch(Exception e){if(token==seq)End(e.Message);}
   finally{if(motionScope!=null)RetireMotion(token);}
 }
}
