using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

partial class Dive {
 static DateTime sidebarUntil;
 public class Reply {
   public string barState{get;set;}
   public bool show{get;set;} public bool stop{get;set;} public string[] models{get;set;}
   public int seq{get;set;} public string action{get;set;} public int id{get;set;}
   public int[] box{get;set;} public int[] end{get;set;} public int window{get;set;}
   public string message{get;set;} public string text{get;set;}
 }
 static Reply pending;
 sealed class Reference {
   public int[] runtime;
   public MarkGroup group;
   public Rect frame;
   public IntPtr handle;
   public int process;
   public string name,kind;
   public DateTime expires;
 }
 static Reference indicated;
 static bool RefersToMark(string command){
   if(SwitchGoal(command).HasValue)return true;
   return Ordinal(command)!=0||Neighbour(command)!=0||new[]{"再点它","再点一次","再点一下它","再点一下这个","点刚才那个","点它","点击它","点这个","点一下它","点击这个","帮我点它","帮我点一下这个","打开它"}.Contains(Normal(command));
 }
 static void RememberMark(Item item){
   indicated=null;
   if(item.element==null||String.IsNullOrWhiteSpace(item.name))return;
   try{
     var runtime=item.element.GetRuntimeId();
     if(runtime!=null&&runtime.Length>0)indicated=new Reference{handle=target,process=pid,runtime=runtime,
       name=item.name,kind=item.kind,frame=item.rect,expires=DateTime.UtcNow.AddSeconds(90)};
   }catch(System.Windows.Automation.ElementNotAvailableException){}
 }
 static Reply FollowMark(Reference previous,View found,int ordinal){
   if(previous==null||previous.handle!=target||previous.process!=pid||previous.expires<DateTime.UtcNow)return null;
   if(previous.group!=null){
     var selected=MatchOrdinal(previous,found.controls,ordinal);
     if(selected==null)return null;
     return new Reply{action="click",id=selected.id,message="刚才标出的第 "+(ordinal<0?previous.group.ids.Length:ordinal)+" 项"};
   }
   if(ordinal!=0)return null;
   var matches=found.controls.Where(x=>x.element!=null&&x.rect==previous.frame&&x.kind==previous.kind&&x.name==previous.name&&
     previous.runtime.SequenceEqual(x.element.GetRuntimeId())).Take(2).ToArray();
   if(matches.Length!=1)return null;
   return new Reply{action="click",id=matches[0].id,message="刚才标出的位置 · "+previous.name};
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
   if(pinned&&RefersToMark(task)&&a.action=="click"&&x.kind=="TabItem"&&
      indicated!=null&&indicated.handle==target&&indicated.process==pid&&
      indicated.expires>DateTime.UtcNow&&(indicated.group!=null||x.name==indicated.name)&&x.element!=null)return true;
   return background!=null&&background.handle==target&&background.process==pid&&
      leg<route.Length&&a.action=="click"&&SafeNavigation(a,x)&&ValidWindow(background);
 }
 static bool paused;
 static bool answerOnly;
 static bool ReadingQuestion(string command){
   return System.Text.RegularExpressions.Regex.IsMatch(Normal(command),@"^(?:请)?(?:帮我)?(?:告诉我|读一下|看看|看一下|检查一下|总结一下|当前页面有什么|这里有哪些)");
 }
 static int Delay{get{return new[]{1450,700,280}[opt.speed];}}
 const string ResumeHint="继续时会重新查看窗口，也可以直接改口";
 static void Pause(string reason=ResumeHint){
   if(!busy||paused)return;
   if(tracingTransfer)Record("transfer pause reason "+reason);
   seq++;ClearMarkers();paused=true;pending=null;Say(new{cancel=true});
   if(selection!=null&&selection.started){
     status.Text="已暂停 · 正在核对本次填写，不会重复写入";
     Panel("controls",false);return;
   }
   status.Text="已暂停 · "+reason;
   Btn("approve").Content="继续";Panel("controls",true);
 }
 static async void Next(){
   if(steps.Count>=24){End("已完成 24 步，请核对后继续。");return;}
   var token=++seq;var handle=target;var process=pid;
   answerOnly=false;confirmingWrite=false;busy=true;paused=false;pending=null;Panel("stop",true);Panel("controls",false);
   status.Text="正在查看窗口…";Arm(250);
   try{
     if(scrollTest!=IntPtr.Zero&&(handle!=scrollTest||!Clauses(task).All(x=>x=="打开设置"||x=="打开帮助"||IsScroll(x)))){End("滚动测试未识别");return;}
     if(spokenMarkTest!=IntPtr.Zero&&(handle!=spokenMarkTest||!ExpectedSpokenMark(task))){End("语音编号测试指令不匹配");return;}
     if(revisionWindow!=IntPtr.Zero&&(handle!=revisionWindow||task!="打开帮助")){End("非预期改口指令");return;}
     if(chainCheck&&handle!=chainTarget){End("测试目标不匹配");return;}
     if(checkingFollow&&(handle!=followSample.handle||process!=followSample.process||!ValidWindow(followSample))){End("验收窗口已改变");return;}
     if(afterTransfer&&(batch==null||!ValidWindow(batch.destination)||leg>0&&
        (handle!=batch.destination.handle||process!=batch.destination.process))){
       End("填写后目标窗口已改变，停止导航");return;
     }
     if(leg>0&&leg==route.Length-1&&LocalTail(CurrentTask())){
       task=CurrentTask();route=new string[0];leg=0;
     }
     if(DropRequest(task)){PrepareDrop();return;}
     bool localLater=leg+1<route.Length&&LocalTail(route[route.Length-1]);
     if(!localLater&&HasLocalFiles(task)&&task.Contains("拖")){End("请单独指定要投放的文件和目标窗口");return;}
     if(!localLater&&SelectionRequest(task)){await PreviewSelection(token);return;}
     if(!localLater&&LayoutRequest(task)){PrepareLayout();return;}
     if(RouteWindow())return;
     string command=CurrentTask();
     int mode=!afterTransfer&&background==null&&!RefersToMark(command)?Combo("vision").SelectedIndex:0;
     if(background!=null&&!ValidWindow(background)){End("后台窗口已改变");return;}
     var work=handle==IntPtr.Zero?Task.FromResult(new View{area=new Rect(0,0,1,1),controls=new List<Item>()}):Task.Run(()=>Observe(handle,process,mode));
     if(await Task.WhenAny(work,Task.Delay(9000))!=work){if(token==seq)End("窗口没有响应，请稍后再试");return;}
     var found=await work;
     if(token!=seq)return;
     if(background!=null&&!ValidWindow(background)){End("后台窗口已改变");return;}
     view=found;
     int completed=leg<route.Length?0:steps.Count;
     if(afterTransfer){
       var local=Navigation(command,found.controls);
       if(IsScroll(command)){
         var area=await Task.Run(()=>Scroller(found));
         if(token!=seq)return;
         if(area!=null&&GetForegroundWindow()==handle)local=new Reply{action="scroll",id=area.id,text=command.Contains("上")?"up":"down"};
       }
       if(local==null){End("已填写，没有找到唯一标签或可滚动的前台区域");return;}
       local.seq=seq;Receive(json.Serialize(local));return;
     }
     if(completed==0&&RefersToMark(command)){
       var reference=indicated;
       int requested=MarkIndex(reference,command);
       var follow=await Task.Run(()=>FollowMark(reference,found,requested));
       if(token!=seq)return;
       if(follow==null){
         if(reference!=null&&reference.group!=null&&(requested==0||requested>reference.group.ids.Length)){
           var valid=await Task.Run(()=>MatchOrdinal(reference,found.controls,1)!=null);
           if(token!=seq)return;
           if(valid&&reference==indicated){End("请指定标记范围内的编号");ShowNumbers(reference.group);return;}
         }
         indicated=null;End("没有找到刚才标记的控件，请重新指出位置。");return;
       }
       follow.seq=seq;Receive(json.Serialize(follow));return;
     }
     if(completed==0&&NumberTargets(command,found))return;
     var fast=completed==0?SliderCommand(command,view.controls)??Direct(command,view.controls,completed):null;
     if(completed==0&&fast==null)fast=Navigation(command,view.controls);
     if(completed==0&&IsScroll(command)){
       var scroller=await Task.Run(()=>Scroller(found));
       if(token!=seq)return;
       if(scroller!=null)fast=new Reply{action="scroll",id=scroller.id,text=command.Contains("上")?"up":"down"};
     }
     answerOnly=ReadingQuestion(command);
     if(fast==null&&background!=null&&!(answerOnly&&ValidWindow(background)&&background.handle==handle)){
       if(!pinned&&!afterTransfer&&leg>0&&leg<route.Length){AwaitFocus(background,String.Join("然后",route.Skip(leg)));return;}
       End("未找到可在后台操作的导航控件");return;
     }
     if(fast==null&&leg<route.Length&&WindowLabel(command).Length>0){End("没有找到匹配的可见窗口或标签，请核对名称。");return;}
     if(fast==null&&localLater){End("无法确认前一步操作，请单独执行本地任务");return;}
     if(fast==null&&leg<route.Length){
       if(leg>0)task=String.Join("然后",route.Skip(leg));
       route=new string[0];leg=0;
     }
     if(revisionWindow!=IntPtr.Zero&&(fast==null||fast.action!="click"||view.controls[fast.id].kind!="TabItem")){End("改口验收目标不匹配");return;}
     if(fast!=null){fast.seq=seq;Receive(json.Serialize(fast));return;}
     status.Text=found.warning==""?(handle==IntPtr.Zero?"正在思考…":"正在分析 · "+view.controls.Count+" 个控件"):found.warning;
     if(checkingFollow||scrollTest!=IntPtr.Zero){End("未识别本地测试指令");return;}
     if(chainCheck){
       if(target!=chainTarget||mode!=0||!answerOnly||shared.Any(w=>w.handle!=chainTarget&&!pinned)){End("测试窗口或问题不匹配");return;}
       chainCalls++;Record("chain model request "+chainCalls+" remaining="+task+" steps="+String.Join(",",steps));
     }
     var payload=new{seq,task,last,steps,answerOnly,instructions=chainCheck?"":opt.custom,model=opt.model,
       windows=shared.Select((w,i)=>new{id=i,title=w.name,active=w.handle==target}),
       controls=view.controls.Select(x=>new{x.id,x.kind,x.name,box=Region(x.rect,view.area)}),image=view.image};
     string line=json.Serialize(payload);view.image=null;
     await Console.Out.WriteLineAsync(line);
     await Task.Delay(50000);
     if(seq==token)End("模型响应超时，任务已停止");
   }catch(Exception e){if(token==seq)End(e.GetBaseException().Message);}
 }
 static bool confirmSpokenReference;
 static void Submit(Shared readWindow=null,bool voice=false,bool corrected=false){
   var text=input.Text.Trim();
   if(text.Length==0)return;
   if(IsStop(text)){Stop();input.Clear();return;}
   if(AnswerWindowNumber(text))return;
   if(busy&&IsPause(text)){input.Clear();Pause();return;}
   if(busy&&paused&&IsResume(text)){input.Clear();Confirm();return;}
   if(text=="清除标注"||text=="清除标记"){Stop();input.Clear();status.Text="已清除";return;}
   if(readWindow!=null){
     if(!ReadingQuestion(text)||target!=readWindow.handle||pid!=readWindow.process||!ValidWindow(readWindow)){End("目标窗口已改变");return;}
   }else if(!voice)FollowApp();
   if(!RefersToMark(text))indicated=null;
   if(((FrameworkElement)bar.FindName("options")).IsVisible)Save();
   if(busy){if(!HasLocalFiles(task)&&!SelectionRequest(task))last=Clip(last+"\n先前任务："+task+" 已执行："+String.Join(",",steps));Stop(!voice&&readWindow==null,RefersToMark(text));}
   resultVisible=false;CancelSpeech();Silence();ClearMarkers();task=text;background=readWindow;confirmSpokenReference=voice&&corrected&&RefersToMark(text);BeginRoute(text);input.Clear();steps.Clear();Next();
 }
 static Reply Direct(string text,List<Item> options,int completed){
   if(completed!=0)return null;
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
 static async void Receive(string line){
   try{
     var a=json.Deserialize<Reply>(line);
     if(a.models!=null){
       var combo=Combo("models");combo.ItemsSource=a.models;
       combo.SelectedIndex=Math.Max(0,Array.IndexOf(a.models,opt.model));
       opt.model=(string)combo.SelectedItem;return;
     }
     if(diagnostic!=null&&a.seq==-770){diagnostic.TrySetResult(a);return;}
     if(a.barState=="show"||a.barState=="hide"){
       if(DateTime.UtcNow<sidebarUntil)Record("SIDEBAR REQUEST "+a.barState);
       if(a.barState=="show"){
         if(!bar.IsVisible||dismissing)Show();else Say(new{visible=true});
       }else if(!bar.IsVisible)Say(new{visible=false});
       else if(!dismissing)DismissBar();
       return;
     }
     if(a.show){Toggle();return;}
     if(a.stop){Stop();return;}
     if(!busy||a.seq!=seq||paused)return;
     if(answerOnly&&a.action!="answer"){End("本次只查看页面，未执行额外操作。");return;}
     seq++;
     if(a.action=="answer"||a.action=="clear"||IsMark(a.action)){
       last=Clip(last+"\n"+task+" → "+a.message);
       End(a.message);
       if(IsMark(a.action)){
         var item=Resolve(a);SetForegroundWindow(target);Mark(item.rect,a);RememberMark(item);
       }
       Speak(a.message);return;
     }
     if(a.action=="switch"){
       pending=a;
       status.Text="切换窗口 · "+shared[a.window].name;
       if(Check("auto")&&shared[a.window].handle!=target&&task.Contains(shared[a.window].name)){AfterDelay(seq);return;}
     }else{
       var item=Resolve(a);
       var goal=SwitchGoal(task);
       if(goal.HasValue&&(Normal(task)!="打开它"||item.kind=="CheckBox")){
         if(item.kind!="CheckBox"||a.action!="click"||indicated==null)throw new Exception("请先标出可读取状态的复选框");
         int stamp=seq;
         bool current;
         try{current=await Task.Run(()=>ReadSwitch(item));}
         catch{if(stamp==seq)End("无法核对开关状态，已停止");return;}
         if(stamp!=seq||!busy)return;
         if(current==goal.Value){End("已是目标状态 · "+item.name+" · "+(current?"已开启":"已关闭"));return;}
         a.text=goal.Value?"开启":"关闭";
       }
       pending=a;
       var names=new Dictionary<string,string>{{"click","点击"},{"double","双击"},{"right","右键"},{"fill","替换输入"},{"key","按键"},{"range","调节滑块"},{"drag","拖动 · 白点到蓝点"},{"scroll","滚动"}};
       status.Text=names[a.action]+" · "+item.name+(String.IsNullOrEmpty(a.text)?"":" → "+a.text)+"\n"+a.message;
       if(a.action!="drag"&&!BackgroundAllowed(a,item))SetForegroundWindow(target);
       if(a.action=="drag")PreviewDrag(a,item);else Mark(item.rect,new Reply{action="preview"});
       if(confirmSpokenReference&&RefersToMark(task))status.Text="请确认改选目标 · "+a.message;
       else if(Check("auto")&&SafeNavigation(a,item)){AfterDelay(seq);return;}
     }
     Btn("approve").Content="确认执行";Panel("controls",true);
   }catch(Exception e){End(e.Message);}
 }
 static async void AfterDelay(int token){
   await Task.Delay(Delay);
   if(await ReadyForAction(token))Confirm();
 }
 static bool SafeNavigation(Reply a,Item item,string spokenClause=null){
   if(a.action=="scroll")return item.element!=null;
   if(a.action=="click"&&item.kind=="Button"&&item.element!=null){
     var allowed=new[]{"设置","帮助","主页","首页","下一页","上一页","展开","收起","Settings","Help","Home","Next page","Previous page"};
     return allowed.Contains(item.name)&&(spokenClause??task).IndexOf(item.name,StringComparison.OrdinalIgnoreCase)>=0;
   }
   if(a.action!="click"||item.element==null)return false;
   // Only tabs use SelectTab. A tree node may implement Invoke or Toggle.
   return item.kind=="TabItem"&&item.name.Length>0;
 }
 static async void Confirm(){
   if(!busy)return;
   if(windowNumbers!=null){windowNumbers.Present();return;}
   if(paused&&waitingFocus!=null&&afterTransfer){
     if(input.Text.Length==0)ResumeWrittenNavigation(waitingFocus);
     return;
   }
   if(paused&&waitingFocus!=null){ResumeFocus();return;}
   if(paused){if(input.Text.Length!=0||selection!=null&&selection.started)return;ClearMarkers();Next();return;}
   if(pending==null)return;
   confirmingWrite=Shown("controls");
   if(confirmingWrite)Arm(0);
   var a=pending;pending=null;
   var origin=previewStart;var dropTarget=previewEnd;
   bool systemDrag=(a.action=="drag"||a.action=="drop")&&Shown("systemDrag")&&Check("systemDrag");
   var token=++seq;
   Panel("controls",false);ClearMarkers();
   try{
     if(a.action=="layout"){await Arrange(layout,token);return;}
     if(a.action=="selection"){await SendSelection(selection,token);return;}
     if(a.action=="drop"){
       if(!confirmingWrite)throw new Exception("文件投放必须确认");
       if(transfer!=null&&transfer.ole&&!systemDrag)throw new Exception("未授权使用系统鼠标，已取消投放");
       await SendDrop(transfer,token);return;
     }
     if(a.action=="switch"){
       var destination=shared[a.window];
       if(!ValidWindow(destination))throw new Exception("窗口已变化，请重新指定");
       var before=GetForegroundWindow();
       var inputStamp=LastInput();
       bool accepted=before==destination.handle||SetForegroundWindow(destination.handle);
       if(!accepted&&afterTransfer&&batch!=null&&batch.destination!=null&&
          batch.destination.handle==destination.handle&&batch.destination.process==destination.process){
         // Ask the exact application's accessibility provider for focus once.
         // Never synthesize a key or repeat the preceding write.
         await Task.Delay(130);
         if(token!=seq||!busy||paused)return;
         if(before!=IntPtr.Zero&&GetForegroundWindow()==before&&LastInput()==inputStamp&&!MousePressed()){
           var watch=System.Diagnostics.Stopwatch.StartNew();
           var request=Task.Run(()=>FocusNamedWindow(destination,before,inputStamp,
             ()=>token==seq&&watch.ElapsedMilliseconds<1800));
           if(await Task.WhenAny(request,Task.Delay(1800))!=request){
             if(token==seq)WaitForWrittenWindow(destination);
             return;
           }
           accepted=await request;
         }
       }
       for(int attempt=0;attempt<12;attempt++){
         await Task.Delay(attempt==0?130:90);
         if(token!=seq)return;
         var active=GetForegroundWindow();
         if(active==destination.handle)break;
         if(LastInput()!=inputStamp||active!=IntPtr.Zero&&active!=before){
           Pause("焦点已改变，请核对目标后继续");return;
         }
       }
       if(afterTransfer&&Environment.GetCommandLineArgs().Any(x=>x=="--note-first"||x=="--note-focus"))
         Record("switch accepted="+accepted+" active="+(GetForegroundWindow()==destination.handle));
       if(token!=seq)return;
       if(!ValidWindow(destination))throw new Exception("目标已关闭");
       background=GetForegroundWindow()==destination.handle?null:destination;
       if(background!=null&&WrittenNavigationNeedsFocus()){
         AwaitFocus(destination,"");
         if(waitingFocus==destination)status.Text="已填写并核对，请在 60 秒内切到「"+destination.name+"」并继续。下一步 · "+route[1];
         return;
       }
       if(background!=null&&afterTransfer&&leg+1==route.Length){WaitForWrittenWindow(destination);return;}
       if(background!=null&&!pinned&&!afterTransfer&&leg<route.Length&&WindowLabel(CurrentTask()).Length>0&&(leg+1>=route.Length||!Check("auto"))){
         AwaitFocus(destination,Remainder(task,leg+1));return;
       }
       if(background!=null&&(leg+1>=route.Length||!Check("auto")))throw new Exception("未能切换窗口，已停止");
       Select(destination);steps.Add("切换到 "+destination.name);
     }else{
       var x=Resolve(a);
       if(a.action=="range"){
         if(!confirmingWrite)throw new Exception("需要确认滑块操作");
         await AdjustSlider(x,int.Parse(a.text.TrimEnd('%')),token);
         if(token!=seq)return;
         steps.Add("调节 "+x.name+" "+a.text);
         confirmingWrite=false;
         if(leg<route.Length)FinishLeg("已调整 "+x.name+" 至 "+a.text);
         else End("已调整 "+x.name+" 至 "+a.text);
         return;
       }
       bool independentDrag=a.action=="drag"&&!systemDrag&&confirmingWrite;
       var initialFocus=GetForegroundWindow();
       bool nativeOnly=independentDrag||BackgroundAllowed(a,x);
       if(!nativeOnly&&!SetForegroundWindow(target)&&GetForegroundWindow()!=target)throw new Exception("无法激活目标窗口");
       int flight=ActionFlight;
       Arm(0);Fly(x.rect,flight:flight);
       await Task.Delay(flight+30);
       if(token!=seq||!busy)return;
       if(!await ReadyForAction(token))return;
       if((independentDrag?initialFocus==IntPtr.Zero||GetForegroundWindow()!=initialFocus:GetForegroundWindow()!=target&&!BackgroundAllowed(a,x))||Bounds(target)!=view.area){Pause("窗口位置或焦点已改变");return;}
       if(RefersToMark(task)){
         var saved=indicated;int number=MarkIndex(saved,task);
         if(saved==null)throw new Exception("标记已失效，请重新定位");
         var fresh=await Task.Run(()=>FollowMark(saved,new View{controls=Scan(saved.handle,saved.process)},number));
         if(token!=seq||!busy)return;
         if(fresh==null||saved!=indicated||LastInput()!=baseline||x.element==null||
            (saved.group==null&&!saved.runtime.SequenceEqual(x.element.GetRuntimeId()))||
            (saved.group!=null&&!saved.group.ids[number<0?saved.group.ids.Length-1:number-1].SequenceEqual(x.element.GetRuntimeId()))){
           indicated=null;throw new Exception("标记目标已变化，请重新定位");
         }
       }
       if(a.action=="drag"){
         ClearCursor();
         await Drag(a,x,token,systemDrag,origin,dropTarget);
         if(token!=seq)return;
         if(leg<route.Length){FinishLeg("已发送拖动操作");return;}
         End("已发送拖动操作，请核对应用中的落点");return;
       }
       PulseCursor();
       var desired=SwitchGoal(task);
       if(desired.HasValue&&x.kind=="CheckBox"&&a.action=="click"){
         await SetMarkedSwitch(x,desired.Value,token);return;
       }
       if(a.action=="scroll"&&await Task.Run(()=>ScrollNative(x,a.text,()=>token==seq&&LastInput()==baseline&&(GetForegroundWindow()==target||BackgroundAllowed(a,x))))){
         if(token!=seq)return;
       }else if(token!=seq||LastInput()!=baseline){if(token==seq)Pause();return;}
       else if(a.action=="scroll"&&x.element!=null){
         End("未找到支持独立滚动的控件。");return;
       }else if(a.action=="click"&&x.kind=="TabItem"){
         await Task.Run(()=>SelectTab(x,()=>token==seq&&LastInput()==baseline));await Task.Delay(120);
         if(token!=seq||!busy)return;
         if(!await Task.Run(()=>Selected(x)))throw new Exception("未能确认标签切换，已停止");
         if(token!=seq||!busy)return;
         var groupRef=indicated;
         if(RefersToMark(task)&&groupRef!=null&&groupRef.group!=null){
           var frames=await Task.Run(()=>TabFrames(groupRef,x));
           if(token!=seq||!busy)return;
           if(groupRef!=indicated||frames==null){
             indicated=null;End("已选择标签，原标记已变化，请重新定位");return;
           }
           groupRef.group.frames=frames;
         }else if(RefersToMark(task)&&groupRef!=null){
           var area=view.area;
           var frame=await Task.Run(()=>SingleTabFrame(groupRef,x,area));
           if(token!=seq||!busy)return;
           if(groupRef!=indicated||!frame.HasValue){
             indicated=null;End("已选择标签，原标记已变化，请重新定位");return;
           }
           groupRef.frame=frame.Value;
         }
       }else if(a.action=="fill"||a.action=="click"){
         if(!await Task.Run(()=>NativeAction(a,x,()=>token==seq&&LastInput()==baseline&&(GetForegroundWindow()==target||BackgroundAllowed(a,x))))&&token==seq){
           if(LastInput()!=baseline){Pause();return;}
           if(RefersToMark(task)||Check("auto")&&SafeNavigation(a,x))throw new Exception("该控件不支持独立点击，已停止");
           Perform(a,x);
         }
       }else Perform(a,x);
       if(token!=seq)return;
       steps.Add(a.action+" "+x.name+" "+a.text);
     }
     confirmingWrite=false;
     if(RefersToMark(task)){
       if(indicated!=null&&indicated.group!=null){
         int choice=MarkIndex(indicated,task);
         indicated.group.chosen=choice<0?indicated.group.ids.Length:choice;
         End("已选择第 "+indicated.group.chosen+" 项 · 可接着说“点上一个”或“点下一个”");
       }else End("已点击刚才标记的控件");
       return;
     }
     if(leg<route.Length){FinishLeg("已完成 · "+CurrentTask());return;}
     if(a.action=="click"&&steps.Count==1&&Navigation(Normal(task),view.controls)!=null&&Resolve(a).kind=="TabItem"){
       last=Clip(last+"\n"+task+" → 已选中 "+Resolve(a).name);End("已选中 "+Resolve(a).name);return;
     }
     status.Text="正在核对操作结果…";Arm(0);
     await Task.Delay(Delay);
     if(busy&&token==seq)Next();
   }catch(OperationCanceledException){if(token==seq)Pause("操作前检测到输入或窗口变化");}
   catch(Exception e){if(token==seq)End(e.Message);}
 }
}
