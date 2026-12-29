using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;

partial class Dive {
 static void CheckStoppedDispatch(){
   int cases=0;
   foreach(bool drop in new[]{true,false})
   foreach(bool drain in new[]{false,true})
   foreach(string mode in new[]{"partial","conflict","final","repeat","uncertain","blank","late",
     "repair","lostRepair","uncertainRepair","draftUncertain","draftBlank","draftLate"})
   using(var engine=Offline.PreviewOnlyEngine())
   using(var log=new StringWriter()){
     Stop(false);input.Text="保留草稿";busy=true;paused=false;
     pending=new Reply{action=drop?"drop":"fill"};
     if(drop)transfer=new Transfer{preview=pending,dispatched=true};
     else waitingFill=seq;
     int now=100;
     var option=(CheckBox)bar.FindName("voiceDraft");
     var previous=option.IsChecked;
     option.IsChecked=mode.StartsWith("draft",StringComparison.Ordinal);
     engine.ReadWindow=w=>null;WireVoice(engine,ticks:()=>now);
     var writer=Console.Out;
     try{
       Console.SetOut(log);
       bool tail=mode=="partial"||mode=="conflict"||mode=="final"||mode=="repeat";
       const string repair="打开设置不对改成打开帮助";
       Task.Run(()=>{
         int stamp=engine.Revision;
         if(!tail){
           if(drain)engine.CaptureSignal(false);
           if(mode=="lostRepair"||mode=="uncertainRepair")engine.Transcript(repair,false,stamp);
           return;
         }
         if(mode=="partial"){engine.Transcript("停止",false,stamp);engine.FinishStop("继续",stamp);}
         else if(mode=="conflict")engine.RejectStop(stamp);
         else engine.Transcript("停止",true,stamp);
       }).GetAwaiter().GetResult();
       if(drain)LayoutPump(45);
       Task.Run(()=>{
         now+=150;
         if(tail){
           engine.SimulateBoundary();
           engine.Transcript(mode=="repeat"?"停止":"提交",true,engine.Revision);
         }else if(mode=="late"||mode=="draftLate")engine.DelayedReview(engine.Revision);
         else if(mode=="repair"||mode=="lostRepair")engine.Transcript(mode=="repair"?repair:"打开设置",true,engine.Revision);
         else engine.Uncertain(mode=="blank"||mode=="draftBlank"?"":"临时听写",engine.Revision);
       }).GetAwaiter().GetResult();
       LayoutPump(65);
     }finally{Console.SetOut(writer);option.IsChecked=previous;}
     int aborts=log.ToString().Split(new[]{"\"cancel\":true"},StringSplitOptions.None).Length-1;
     if(aborts!=1||!NeedsResultCheck()||!status.Text.Contains(drop?"投放请求已发出":"填写可能已发出")||
        busy||pending!=null||transfer!=null||CheckingWrite||input.Text!="保留草稿"||bar.IsVisible)
       throw new Exception("dispatch stop "+mode+" drop="+drop+" drain="+drain+" cancels="+aborts+" "+status.Text);
     Mute();cases++;
   }
   Console.WriteLine("PASS "+cases+" dispatched drops and writes retain verification warning with one cancel");
 }
 static void CheckRejectedStopTail(){
   CheckStoppedDispatch();
   int cases=0;
   foreach(bool latched in new[]{true,false})
   foreach(bool drain in new[]{false,true})
   foreach(string mode in new[]{"submit","resume","repair","blank","rescore","limit","fresh","expiry","cap","manual","request"})
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);input.Text="保留草稿";busy=true;paused=false;
     pending=new Reply{action="fill"};indicated=new Reference();
     int now=Int32.MaxValue-20,observed=0;
     engine.ReadWindow=w=>null;
     WireVoice(engine,(word,final)=>{if(final)observed++;},ticks:()=>now);
     Task.Run(()=>{
       int stamp=engine.Revision;
       if(latched){
         engine.Transcript("停止",false,stamp);
         engine.FinishStop("继续",stamp);
       }else engine.RejectStop(stamp);
     }).GetAwaiter().GetResult();
     if(drain||mode=="manual"||mode=="request")LayoutPump(35);
     if(mode=="manual")engine.Interrupt(true);
     if(mode=="request")requestGeneration++;
     string tail=mode=="resume"?"继续":mode=="repair"?"然后提交":
       mode=="fresh"?"新内容":mode=="rescore"?"新文字":"提交";
     bool blocked=mode=="submit"||mode=="resume"||mode=="repair"||mode=="blank"||mode=="rescore"||mode=="limit";
     Task.Run(()=>{
       for(int i=0;i<(mode=="cap"?8:mode=="blank"?1:0);i++){
         now=unchecked(now+(mode=="cap"?1000:60));engine.SimulateBoundary();
         engine.Uncertain("",engine.Revision);
       }
       now=unchecked(now+(mode=="expiry"?1501:mode=="limit"?1500:150));if(mode=="manual")engine.Started(engine.Revision);else engine.SimulateBoundary();
       if(mode=="rescore")engine.Transcript("提交",false,engine.Revision);
       engine.Transcript(tail,true,engine.Revision);
     }).GetAwaiter().GetResult();
     LayoutPump(45);
     if(busy||pending!=null||indicated!=null||engine.OnsetQueued||SpeechNotice.Waiting()||bar.IsVisible||
        observed!=(blocked?0:1)||input.Text!="保留草稿"+(blocked?"":tail))
       throw new Exception("rejected stop tail "+mode+" latched="+latched+" drain="+drain+
         " delivered="+observed+" draft="+input.Text+" status="+status.Text);
     Mute();cases++;
   }
   input.Clear();
   Console.WriteLine("PASS "+cases+" rejected stop tails, queued or drained, no rescore dispatch, fresh input and resets preserved");
 }
 static void CheckCommitDuringRetirement(){
   using(var empty=Offline.PreviewOnlyEngine()){
     empty.Interrupt(true);
     try{empty.Feed(new byte[160]);throw new Exception("empty decoder reset accepted");}
     catch(InvalidOperationException error){if(!error.Message.Contains("未就绪"))throw;}
   }
   Console.WriteLine("PASS uninitialized decoder reset refused before native call");
   int cases=0;
   foreach(int ms in new[]{5,10,20,25,50})
   foreach(string mode in new[]{"rising","knock","confirmed"})
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);busy=true;paused=false;
     engine.ReadWindow=w=>null;WireVoice(engine,ticks:()=>40);
     using(var release=new ManualResetEventSlim())
     using(var queue=new Offline.CaptureQueue(engine,()=>{
       if(!release.Wait(5000))throw new TimeoutException("synthetic consumer blocked");
     },()=>40)){
       var loud=new byte[ms*32];
       for(int i=1;i<loud.Length;i+=2)loud[i]=8;
       int injected=0,token=seq;
       var hooks=bar.Dispatcher.Hooks;
       DispatcherHookEventHandler post=(s,e)=>{
         if(Interlocked.Increment(ref injected)!=1)return;
         queue.Accept(loud);
         if(mode=="knock")queue.Accept(new byte[loud.Length]);
         if(mode=="confirmed")for(int n=ms;n<100;n+=ms)queue.Accept(loud);
       };
       hooks.OperationAborted+=post;
       try{
         Task.Run(()=>{
           int generation;
           if(!engine.TryCaptureStamp(engine.Revision,out generation))throw new Exception("capture missing");
           SpeechNotice.Post(engine,generation,requestGeneration,null,null,()=>{throw new Exception("obsolete delivery");});
           engine.Interrupt(true);
           bool allowed=CanCommit(token);
           if(injected!=1||PossibleOnset()!=(mode=="rising")||SpeechNotice.Waiting()!=(mode=="confirmed")||
              allowed!=(mode=="knock"))throw new Exception("commit during retirement ms="+ms+" mode="+mode+" allowed="+allowed);
           if(mode=="rising"){
             queue.Accept(new byte[loud.Length]);
             if(!CanCommit(token))throw new Exception("cleared packet still blocks commit");
           }
         }).GetAwaiter().GetResult();
       }finally{
         hooks.OperationAborted-=post;
         engine.Stop();release.Set();
       }
     }
     Mute();busy=false;cases++;
   }
   Console.WriteLine("PASS "+cases+" first-packet commit races during retirement, provisional and confirmed speech blocked, noise released");
 }
 static void CheckIdleCaptionRelease(){
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);busy=paused=false;engine.ReadWindow=w=>null;WireVoice(engine,ticks:()=>30);
     const int rounds=2048,width=16;
     var refs=new WeakReference[rounds];
     int stale=0,device=0,aborted=0;
     var hooks=bar.Dispatcher.Hooks;
     DispatcherHookEventHandler count=(s,e)=>Interlocked.Increment(ref aborted);
     hooks.OperationAborted+=count;
     try{
       Task.Run(()=>{
         SpeechNotice.Device(engine,()=>device++);
         for(int i=0;i<rounds;i++){
           int capture;
           if(!engine.TryCaptureStamp(engine.Revision,out capture))throw new Exception("missing idle generation");
           var payload=new byte[1024];
           refs[i]=new WeakReference(payload);
           Action callback=()=>{GC.KeepAlive(payload);stale++;};
           for(int j=0;j<width;j++)
             SpeechNotice.Post(engine,capture,requestGeneration,null,null,callback,guard:false);
           engine.Interrupt(true);
         }
       }).GetAwaiter().GetResult();
     }finally{hooks.OperationAborted-=count;}
     // No Waiting(), no new generation and no dispatcher pump yet:
     // the final group is still queued, earlier payloads must be collectable.
     GC.Collect();
     int retained=0;
     foreach(var item in refs)if(item.IsAlive)retained++;
     bool lastAlive=refs[rounds-1].IsAlive;
     LayoutPump(90);
     GC.Collect();
     bool remaining=refs[rounds-1].IsAlive;
     Console.WriteLine("idle backlog posts="+(rounds*width)+" retired="+aborted+
       " retainedBeforePump="+retained+" lastAliveAfterPump="+remaining+" stale="+stale+" device="+device);
     if(retained!=1||!lastAlive||remaining||aborted!=(rounds-1)*width||stale!=0||
        device!=1||SpeechNotice.Waiting()||engine.OnsetQueued||bar.IsVisible)
       throw new Exception("idle caption lifetime");
     Mute();
   }
 }
 static void CheckCaptionLifetime(){
   foreach(bool guarded in new[]{false,true})
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);input.Text="保留";busy=paused=false;
     engine.ReadWindow=w=>null;WireVoice(engine,ticks:()=>30);
     int stale=0,fresh=0,device=0,retired=0,peak=0;
     var hooks=bar.Dispatcher.Hooks;
     DispatcherHookEventHandler abort=(s,e)=>Interlocked.Increment(ref retired);
     hooks.OperationAborted+=abort;
     const int rounds=256,width=16;
     try{
       Task.Run(()=>{
         SpeechNotice.Device(engine,()=>device++);
         for(int i=0;i<rounds;i++){
           int capture;
           if(!engine.TryCaptureStamp(engine.Revision,out capture))throw new Exception("caption generation");
           for(int j=0;j<width;j++)
             SpeechNotice.Post(engine,capture,requestGeneration,null,null,()=>stale++,guard:false,replaceableOrder:j+1);
           engine.Interrupt(true);
           if(!engine.TryCaptureStamp(engine.Revision,out capture))throw new Exception("next generation");
           if(guarded)SpeechNotice.Post(engine,capture,requestGeneration,null,null,()=>fresh++);
           if(SpeechNotice.Waiting()!=guarded)throw new Exception("wrong fresh guard");
           peak=Math.Max(peak,(i+1)*(width+(guarded?1:0))-retired);
         }
       }).GetAwaiter().GetResult();
     }finally{hooks.OperationAborted-=abort;}
     LayoutPump(100);
     Console.WriteLine("caption backlog guarded="+guarded+" rounds="+rounds+" peakPending="+peak+
       " retired="+retired+" stale="+stale+" fresh="+fresh+" device="+device);
     if(peak!=(guarded?1:0)||stale!=0||device!=1||fresh!=(guarded?1:0)||engine.OnsetQueued||
        SpeechNotice.Waiting()||bar.IsVisible||input.Text!="保留")throw new Exception("stale caption backlog");
     Mute();
   }
 }
 static void CheckRetiredNotices(){
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);input.Text="保留";busy=true;paused=false;
     engine.ReadWindow=w=>null;
     WireVoice(engine,ticks:()=>30);
     int aborted=0,obsolete=0,device=0,fresh=0;
     var hooks=bar.Dispatcher.Hooks;
     DispatcherHookEventHandler count=(s,e)=>{
       if(Interlocked.Increment(ref aborted)!=512)return;
       int generation;
       if(!engine.TryCaptureStamp(engine.Revision,out generation))throw new Exception("fresh generation missing");
       SpeechNotice.Post(engine,generation,requestGeneration,null,null,()=>fresh++);
     };
     hooks.OperationAborted+=count;
     try{
       Task.Run(()=>{
         SpeechNotice.Device(engine,()=>device++);
         for(int cycle=1;cycle<=16;cycle++){
           int generation;
           if(!engine.TryCaptureStamp(engine.Revision,out generation))throw new Exception("old generation missing");
           for(int i=0;i<32;i++)
             SpeechNotice.Post(engine,generation,requestGeneration,null,null,()=>obsolete++,guard:i%2==0,replaceableOrder:i+1);
           engine.Interrupt(true);
           bool waiting=SpeechNotice.Waiting();
           if(aborted!=cycle*32||waiting!=(cycle==16)||engine.OnsetQueued!=waiting)
             throw new Exception("retired queue cycle="+cycle+" aborted="+aborted+" waiting="+waiting);
         }
       }).GetAwaiter().GetResult();
     }finally{hooks.OperationAborted-=count;}
     LayoutPump(65);
     if(device!=1||fresh!=1||obsolete!=0||engine.OnsetQueued||SpeechNotice.Waiting()||bar.IsVisible||input.Text!="保留")
       throw new Exception("retired queue delivery");
     Mute();
   }
   Console.WriteLine("PASS 512 stale dispatcher operations aborted across 16 resets, device and reentrant guard preserved");
 }
 public static void CheckStopQueue(string xaml){
   bar=(Window)XamlReader.Parse(File.ReadAllText(xaml));
   input=(TextBox)bar.FindName("input");status=(TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;Combo("vision").SelectedIndex=0;
   CheckRetiredNotices();
   CheckCaptionLifetime();
   CheckIdleCaptionRelease();
   CheckCommitDuringRetirement();
   foreach(bool final in new[]{false,true})
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);input.Text="原草稿";busy=true;paused=false;pending=new Reply{action="fill"};
     int delivered=0,aborted=0,unrelated=0;
     engine.ReadWindow=w=>null;
     WireVoice(engine,(word,done)=>{if(word!="停止")delivered++;},ticks:()=>30);
     var hooks=bar.Dispatcher.Hooks;
     DispatcherHookEventHandler count=(s,e)=>Interlocked.Increment(ref aborted);
     hooks.OperationAborted+=count;
     var token=seq;
     try{
       Task.Run(()=>{
         int stamp=engine.Revision;
         int generation;
         if(!engine.TryCaptureStamp(stamp,out generation))throw new Exception("missing capture");
         SpeechNotice.Post(engine,generation,requestGeneration-1,stamp,ChoiceRevision,()=>unrelated++,
           guard:false,replaceableOrder:1);
         for(int i=0;i<128;i++){
           engine.DelayedReview(stamp);
           engine.Transcript(i%2==0?"打开设置不对改成打开帮助":"打开设置不对改成打开首页",false,stamp);
         }
         engine.Transcript("停止",final,stamp);
         if(CanCommit(token)||!SpeechNotice.Waiting()||aborted!=256)
           throw new Exception("stop expiry or guard gap, retired="+aborted);
       }).GetAwaiter().GetResult();
     }finally{hooks.OperationAborted-=count;}
     LayoutPump(80);
     if(engine.OnsetQueued||SpeechNotice.Waiting()||input.Text!="原草稿"||busy||pending!=null||
        unrelated!=1||delivered!=0||status.Text!="已停止"||bar.IsVisible)
       throw new Exception("stop queue delivery "+status.Text);
     Mute();
   }
   Console.WriteLine("PASS partial and final stop each aborted 256 queued results, retained unrelated request and continuous guard");
   foreach(string control in new[]{"停止","暂停","静音","关闭麦克风"})
   foreach(bool alert in new[]{false,true})
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);input.Text="保留";busy=true;paused=false;pending=new Reply{action="fill"};
     engine.ReadWindow=w=>null;WireVoice(engine,ticks:()=>100);
     int original=engine.Revision;
     speechActing=true;
     Task.Run(()=>{
       if(alert)engine.CaptureSignal(true);else engine.DelayedReview(original);
       engine.Transcript(control,true,original);
     }).GetAwaiter().GetResult();
     LayoutPump(80);
     bool closed=control=="静音"||control=="关闭麦克风";
     if(input.Text!="保留"||engine.OnsetQueued||SpeechNotice.Waiting()||bar.IsVisible||
        (listener==null)!=closed||control=="停止"&&(busy||pending!=null||status.Text!="已停止")||
        control=="暂停"&&(!busy||!paused)||status.Text.Contains("识别延迟"))
       throw new Exception("late alert invalidated control "+control+" "+alert+" "+status.Text);
     Stop(false);Mute();
   }
   Console.WriteLine("PASS 8 queue alerts and delayed reviews preserve stop, pause and mute during streaming");
   var option=(CheckBox)bar.FindName("voiceDraft");
   var before=option.IsChecked;
   try{
     foreach(string mode in new[]{"draft","late","stop","veto"})
     using(var engine=Offline.PreviewOnlyEngine()){
       Stop(false);option.IsChecked=mode!="veto";input.Text="原稿";status.Text="";
       if(mode=="stop"||mode=="veto"){busy=true;pending=new Reply{action="fill"};}
       int posts=0,now=100,seen=0;
       engine.ReadWindow=w=>null;
       WireVoice(engine,(word,done)=>seen++,ticks:()=>now);
       int stamp=engine.Revision,epoch=engine.InputEpoch;
       var hooks=bar.Dispatcher.Hooks;
       DispatcherHookEventHandler count=(s,e)=>{
         if(e.Operation.Priority==DispatcherPriority.Background)Interlocked.Increment(ref posts);
       };
       hooks.OperationPosted+=count;
       try{
         Task.Run(()=>{
           if(mode=="veto")engine.Transcript("不要",false,stamp);
           for(int i=0;i<128;i++)engine.Transcript("记录「文档"+i+"」",false,stamp);
           if(posts!=1||engine.InputEpoch-epoch!=(mode=="veto"?129:128)||
              busy&&(!SpeechNotice.Waiting()||CanCommit(seq)))
             throw new Exception("quoted caption backlog "+mode+" posts="+posts);
           engine.Transcript(mode=="stop"?"停止":"最终文字",true,stamp);
         }).GetAwaiter().GetResult();
       }finally{hooks.OperationPosted-=count;}
       if(mode=="late")now+=801;
       LayoutPump(80);
       if(input.Text!=(mode=="draft"?"原稿最终文字":"原稿")||seen!=0||busy||pending!=null||
          engine.OnsetQueued||SpeechNotice.Waiting()||bar.IsVisible||
          mode=="stop"&&status.Text!="已停止"||mode=="late"&&!status.Text.Contains("延迟"))
         throw new Exception("quoted caption delivery "+mode+" "+status.Text);
       Mute();
     }
   }finally{option.IsChecked=before;}
   Console.WriteLine("PASS 128 quoted partials per caption, draft final, delayed rejection, stop and negative veto");
   CheckHoldBacklog();
   CheckChainedStopQueue();
   CheckDelayedControlSyntax();
   CheckQueuedVetoLoss();
   CheckControlBurst();
   CheckAbortedPartial();
 }
 static void CheckHoldBacklog(){
   foreach(string command in new[]{"暂停","等一下","静音","关闭麦克风"})
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);input.Text="原稿";busy=true;paused=false;pending=new Reply{action="fill"};
     engine.ReadWindow=w=>null;WireVoice(engine,ticks:()=>100);
     int aborted=0,rejection=0,other=0,device=0,later=0,token=seq;
     var hooks=bar.Dispatcher.Hooks;
     DispatcherHookEventHandler count=(s,e)=>Interlocked.Increment(ref aborted);
     hooks.OperationAborted+=count;
     try{
       Task.Run(()=>{
         int stamp=engine.Revision,generation;
         if(!engine.TryCaptureStamp(stamp,out generation))throw new Exception("missing hold capture");
         SpeechNotice.Post(engine,generation,requestGeneration,stamp,ChoiceRevision,()=>rejection++,replaceableOrder:1);
         SpeechNotice.Post(engine,generation,requestGeneration-1,stamp,ChoiceRevision,()=>other++,replaceableOrder:1,retireOnHold:true);
         SpeechNotice.Post(engine,generation,requestGeneration,stamp,ChoiceRevision,()=>later++,replaceableOrder:500,retireOnHold:true);
         SpeechNotice.Device(engine,()=>device++);
         for(int i=0;i<96;i++){
           engine.DelayedReview(stamp);
           engine.Transcript(i%2==0?"打开设置不对改成打开帮助":"打开设置不对改成打开首页",false,stamp);
         }
         engine.Transcript(command,true,stamp);
         if(aborted!=192||CanCommit(token)||!SpeechNotice.Waiting())
           throw new Exception("hold retirement "+command+" aborted="+aborted);
       }).GetAwaiter().GetResult();
     }finally{hooks.OperationAborted-=count;}
     LayoutPump(80);
     bool close=command=="静音"||command=="关闭麦克风";
     if(engine.OnsetQueued||SpeechNotice.Waiting()||input.Text!="原稿"||rejection!=1||other!=1||device!=1||
        later!=1||bar.IsVisible||(listener==null)!=close||!close&&(!busy||!paused))
       throw new Exception("hold crossed guard "+command+" "+status.Text);
     Stop(false);Mute();
   }
   Console.WriteLine("PASS 4 pause or mute finals each retired 192 old results, preserved safety, request, device and newer notice");
 }
 static void CheckQueuedVetoLoss(){
   foreach(bool drain in new[]{false,true})
   foreach(string start in new[]{"打开设置然后不要发","打开帮助，禁止授","向下滚动接着请先别提","切回上一个窗口之后不要发送"})
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);input.Text="保留";busy=true;paused=false;pending=new Reply{action="fill"};
     int forwarded=0;
     engine.ReadWindow=w=>null;
     WireVoice(engine,(word,final)=>{if(final&&word=="发送"){forwarded++;input.Text="拦截测试";}},ticks:()=>100);
     int stamp=engine.Revision;
     Task.Run(()=>engine.Transcript(start,false,stamp)).GetAwaiter().GetResult();
     if(drain)LayoutPump(50);
     Task.Run(()=>engine.Transcript("发送",true,stamp)).GetAwaiter().GetResult();
     LayoutPump(70);
     if(forwarded!=0||engine.OnsetQueued||SpeechNotice.Waiting()||bar.IsVisible||input.Text!="保留"||busy||pending!=null)
       throw new Exception("chained veto delivery "+start+" drained="+drain+" forwarded="+forwarded+" "+status.Text);
     Mute();
   }
   Console.WriteLine("PASS 8 chained veto rescores, queued and drained, no forwarded send or pending fill");
 }
 static void CheckDelayedControlSyntax(){
   foreach(string word in new[]{"暂停然后打开设置改成取消","打开设置改成先停一下","静音","关闭麦克风","打开设置不对改成打开帮助"}){
     using(var engine=Offline.PreviewOnlyEngine()){
       Stop(false);input.Text="保留";busy=true;paused=false;pending=new Reply{action="fill"};
       int now=100,duplicates=0;
       engine.ReadWindow=w=>null;WireVoice(engine,ticks:()=>now);
       var original=engine.Immediate;
       engine.Immediate=text=>{duplicates++;return original(text);};
       int stamp=engine.Revision;
       Task.Run(()=>engine.Transcript(word,true,stamp)).GetAwaiter().GetResult();
       now+=801;
       LayoutPump(80);
       bool stop=word=="暂停然后打开设置改成取消",pause=word=="打开设置改成先停一下";
       bool closed=word=="静音"||word=="关闭麦克风";
       if(duplicates!=0||engine.OnsetQueued||SpeechNotice.Waiting()||bar.IsVisible||input.Text!="保留"||
          (listener==null)!=closed||stop&&(busy||pending!=null||status.Text!="已停止")||
          pause&&(!busy||!paused)||status.Text.Contains("延迟")!=(!stop&&!pause&&!closed))
         throw new Exception("delayed control handoff "+word+" duplicates="+duplicates+" "+status.Text);
       Stop(false);Mute();
     }
   }
   Console.WriteLine("PASS 5 delayed finals, no UI reparse, stop, pause and mute retained, stale navigation rejected");
 }
 static void CheckChainedStopQueue(){
   foreach(bool drain in new[]{false,true})
   foreach(string text in new[]{"暂停然后打开设置改成取消","暂停，打开帮助，，改为，，停止","暂停接着向下滚动补电换成不要提交"})
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);input.Text="保留";busy=true;paused=false;pending=new Reply{action="fill"};
     engine.ReadWindow=w=>null;
     WireVoice(engine,ticks:()=>100);
     int stamp=engine.Revision;
     Task.Run(()=>engine.Transcript("暂停",false,stamp)).GetAwaiter().GetResult();
     if(drain){
       LayoutPump(60);
       if(!paused||!busy)throw new Exception("missing pause before chained stop");
     }
     Task.Run(()=>engine.Transcript(text,true,stamp)).GetAwaiter().GetResult();
     LayoutPump(80);
     if(busy||pending!=null||engine.OnsetQueued||SpeechNotice.Waiting()||bar.IsVisible||
        input.Text!="保留"||status.Text!="已停止")
       throw new Exception("chained stop dispatch "+text+" drained="+drain+" "+status.Text);
     Mute();
   }
   Console.WriteLine("PASS 6 chained stops with pause queued or delivered, no outstanding fill or notice");
 }
 static void CheckControlBurst(){
   foreach(bool stop in new[]{false,true})
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);input.Text="保留";busy=true;paused=false;pending=new Reply{action="fill"};
     int seen=0,posts=0,stamp=engine.Revision;
     long allocated=0,elapsed=0;
     engine.ReadWindow=w=>null;WireVoice(engine,(word,final)=>seen++,ticks:()=>100);
     var hooks=bar.Dispatcher.Hooks;
     DispatcherHookEventHandler count=(s,e)=>{if(e.Operation.Priority==DispatcherPriority.Send)Interlocked.Increment(ref posts);};
     hooks.OperationPosted+=count;
     try{
       Task.Run(()=>{
         int epoch=engine.InputEpoch;
         long frequencyStart=System.Diagnostics.Stopwatch.GetTimestamp();
         long before=GC.GetAllocatedBytesForCurrentThread();
         for(int i=0;i<512;i++){
           string partial=stop?"不要提交第"+i+"份":i%2==0?"等一下":"暂停一下";
           engine.Transcript(partial,false,stamp);
         }
         allocated=GC.GetAllocatedBytesForCurrentThread()-before;
         elapsed=System.Diagnostics.Stopwatch.GetTimestamp()-frequencyStart;
         if(posts!=1||engine.InputEpoch-epoch!=512||CanCommit(seq)||!SpeechNotice.Waiting())
           throw new Exception("growing control backlog "+stop+" posts="+posts);
         engine.Transcript(stop?"停止":"暂停",true,stamp);
         if(posts!=2)throw new Exception("merged final control");
       }).GetAwaiter().GetResult();
     }finally{hooks.OperationPosted-=count;}
     LayoutPump(80);
     Console.WriteLine("producer burst="+(stop?"veto":"pause")+" count=512 allocated="+allocated+
       " ticks="+elapsed+" frequency="+System.Diagnostics.Stopwatch.Frequency);
     if(engine.OnsetQueued||SpeechNotice.Waiting()||input.Text!="保留"||seen!=2||bar.IsVisible||
        (stop?busy||pending!=null:!busy||!paused))throw new Exception("control burst "+stop+" seen="+seen);
     Stop(false);Mute();
   }
   Console.WriteLine("PASS 512 growing vetoes and 512 pause variants each kept 512 input epochs, one queued partial and separate final");
 }
 static void CheckAbortedPartial(){
   foreach(string word in new[]{"停止","暂停"})
   using(var engine=Offline.PreviewOnlyEngine()){
     Stop(false);input.Text="原稿";busy=true;paused=false;pending=new Reply{action="fill"};
     engine.ReadWindow=w=>null;WireVoice(engine,ticks:()=>100);
     DispatcherOperation latest=null;
     var hooks=bar.Dispatcher.Hooks;
     DispatcherHookEventHandler capture=(s,e)=>{if(e.Operation.Priority==DispatcherPriority.Send)latest=e.Operation;};
     hooks.OperationPosted+=capture;
     try{
       Task.Run(()=>{
         for(int i=0;i<32;i++){
           latest=null;
           engine.Transcript(word,false,engine.Revision);
           if(latest==null||!engine.OnsetQueued||!latest.Abort()||engine.OnsetQueued)
             throw new Exception("aborted slot was reused "+word+" "+i);
         }
         engine.Transcript(word,false,engine.Revision);
         if(CanCommit(seq)||!SpeechNotice.Waiting())throw new Exception("lost interruption after abort");
       }).GetAwaiter().GetResult();
     }finally{hooks.OperationPosted-=capture;}
     LayoutPump(80);
     if(engine.OnsetQueued||SpeechNotice.Waiting()||bar.IsVisible||input.Text!="原稿"||
        (word=="停止"?busy||pending!=null:!busy||!paused))throw new Exception("lost retry "+word);
     Stop(false);Mute();
   }
   Console.WriteLine("PASS fresh stop and pause deliveries after 32 consecutive dispatcher aborts each");
 }
}
