using System;
using System.Threading;
using System.Threading.Tasks;

partial class Dive {
 // Monitor only the authorized observation while its reply is outstanding.
 // A sample has no image, is never serialized and cannot authorize an action.
 static LiveObservation liveObservation;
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
   internal LiveObservation(View page,int now){
     initial=page;
     if(draft!=null&&draft.sources!=null&&!draft.sources.Complete){
       var item=draft.sources.CurrentSource;
       window=item.handle;process=item.process;
     }
     identityAt=scanAt=now;
   }
   bool Current(){
     return liveObservation==this&&seq==token&&modelView==origin&&busy&&!paused;
   }
   static async void LocalRead(AppHost provider,IntPtr handle,int processId,TaskCompletionSource<View> completion){
     View result=null;
     try{result=await provider.inspect(handle,processId,0).ConfigureAwait(false);}
     catch(Exception){}
     finally{Interlocked.Exchange(ref sampling,0);}
     completion.TrySetResult(result);
   }
   static bool Matches(View before,View after){
     if(after==null||after.controls==null||before.area!=after.area||!String.IsNullOrEmpty(after.image))return false;
     // OCR entries are appended after native controls. The local probe
     // must never take a second screenshot, even in image or OCR mode.
     int i=0;
     foreach(var a in before.controls){
       if(a.kind=="OCR")continue;
       if(i>=after.controls.Count)return false;
       var b=after.controls[i++];
       if(a.id!=b.id||a.kind!=b.kind||a.name!=b.name||a.originalName!=b.originalName||a.rect!=b.rect)return false;
     }
     return i==after.controls.Count;
   }
   bool Identity(){
     if(!Current()||!ReplyScopeCurrent())return false;
     bool same=origin.Current();
     if(!Current()||!ReplyScopeCurrent(false))return false;
     if(!same){
       if(!OfferChangedPage(origin,null)&&Current()){
         indicated=null;view=null;last="";
         End("等待回复时窗口或共享方式已改变，已停止");
       }
       return false;
     }
     if(draft!=null){
       bool valid=draft.Current();
       if(!Current()||!ReplyScopeCurrent(false))return false;
       if(!valid){End("生成草稿期间目标改变，未填写");return false;}
     }
     return true;
   }
   void Changed(bool failed){
     if(!Current())return;
     indicated=null;view=null;last="";
     if(draft!=null||input.Text.Length!=0){
       End("等待期间内容已改变或无法核对，已停止，未填写");return;
     }
     Pause();
     if(!busy||!paused||pausedView!=origin)return;
     refreshReview=new RefreshReview(origin,failed);
     refreshReview.Present();
   }
   bool FinishScan(bool identityChecked=false){
     var work=scan;
     if(work==null||!identityChecked&&!Identity()||scan!=work||!Current())return false;
     scan=null;
     var found=work.Status==TaskStatus.RanToCompletion?work.Result:null;
     if(Matches(initial,found))return true;
     Changed(found==null);return false;
   }
   internal void Tick(int now){
     if(ticking||!Current())return;
     ticking=true;
     try{
       if(YieldToSpeech())return;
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
       LocalRead(host,window,process,completion);
       if(!receiving&&Current()&&scan==completion.Task&&scan.IsCompleted)FinishScan();
     }catch(Exception){if(Current())End("无法核对当前窗口，已停止");}
     finally{ticking=false;}
   }
   // A reply can beat the next UI tick. Consume an outstanding sample
   // first, with a bounded wait. Stop and pause never await this path.
   internal async Task<bool> AcceptReply(){
     if(!Current()||receiving)return false;
     receiving=true;
     if(scan==null)return true;
     if(!scan.IsCompleted)await ProviderReady(scan,400);
     if(!Current())return false;
     return FinishScan();
   }
 }
 sealed class RefreshReview {
   readonly PageRead scope=new PageRead();
   readonly int shown=Environment.TickCount,step=leg,completed=steps.Count;
   readonly string question=launchQuestion;
   readonly Observation source;
   internal DateTime until=DateTime.UtcNow.AddSeconds(60);
   internal bool Expired(){return !SelectionPlan.ReviewLive(shown,Environment.TickCount,until,DateTime.UtcNow);}
   readonly string command=task;
   readonly string prompt;
   internal RefreshReview(Observation snapshot,bool failed){
     source=snapshot;
     prompt=(failed?"暂时无法核对当前页面":"页面内容已变化")+"，已取消旧请求。请在 60 秒内核对页面后手动确认重新查看。\n"+Scope();
   }
   internal void Present(){
     status.Text=prompt;Btn("approve").Content="重新查看";
   }
   internal async Task Resume(bool manual){
     int token=seq;
     try{
       var window=source.Source();
       if(this!=refreshReview||seq!=token)return;
       if(!scope.PausedReview()||Expired()||pausedView!=source||task!=command||launchQuestion!=question||
          leg!=step||steps.Count!=completed||pending!=null||window==null){
         End("页面或指令再次改变，请重新指定");return;
       }
       if(!manual||!Shown("controls")||status.Text!=prompt||!Object.Equals(Btn("approve").Content,"重新查看")){
         Present();return;
       }
       // Only send a new observation. Re-entering routing here could
       // replay a launch or turn the same words into a local click.
       refreshReview=null;requestGeneration++;CancelSpeech();
       token=++seq;paused=false;cancelledOnPause=null;Panel("controls",false);
       var read=new PageRead(browserHost.inputStamp());
       var fresh=new Observation();
       bool same=SameWindow(window,fresh.Source());
       if(token!=seq||!busy||paused)return;
       if(!same||!scope.SameScope()||!read.Valid()||Expired()||task!=command||launchQuestion!=question){
         End("窗口或共享方式已变化，未发送页面");return;
       }
       pausedView=fresh;
       if(launchQuestion!=null){await ReadLaunchPage(token,fresh);return;}
       status.Text="正在重新查看当前窗口…";
       var work=appHost.inspect(target,pid,Combo("vision").SelectedIndex);
       if(!await ProviderReady(work,9000)){
         if(token==seq)End("重新查看超时，未发送页面");
         return;
       }
       var page=await work;
       if(token!=seq||!busy||paused)return;
       if(!read.Valid()||!fresh.Current()||task!=command){
         End("页面、输入或共享方式已改变，未发送页面");return;
       }
       view=page;pausedView=null;
       await SendObservation(token,fresh,read);
     }catch(Exception){if(token==seq)End("无法重新查看当前窗口，已停止");}
   }
 }
}
