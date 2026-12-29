using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

// Compiled only by mark-flow.ps1. No application startup or speech engine.
partial class Dive {
 static HiddenPeer flowTarget;
 static int previews,flights,pulses,selects;
 static void FlowArm(int ms){baseline=FlowInput();}
 static uint FlowInput(){return 1;}
 static Task<bool> FlowReady(int token){return Task.FromResult(seq==token&&busy&&!paused);}
 static void FlowMark(Rect rect,Reply a){
   if(a.action!="preview"||bar.IsVisible)throw new Exception("unexpected presentation");
   previews++;
 }
 static void FlowFlight(){flights++;}
 static void FlowPulse(){pulses++;}
 static bool FlowAlive(){
   return flowTarget.Alive()&&flowTarget.window.handle==target&&flowTarget.window.process==pid;
 }
 static View FlowObserve(IntPtr window,int process,int mode){
   if(!FlowAlive()||window!=target||process!=pid||mode!=0)throw new Exception("unexpected capture");
   return new View{area=Bounds(window),controls=Scan(window,process)};
 }
 static void FlowCheck(Reply a){
   if(!FlowAlive()||a.action!="click"||a.validVoiceMark==null||!a.validVoiceMark()||Resolve(a).kind!="TabItem")
     throw new Exception("only approved hidden tab permitted");
 }
 static void FlowSelect(Item x,Func<bool> valid){
   if(!FlowAlive()||x.element.Current.ProcessId!=pid)throw new Exception("wrong peer");
   selects++;
   SelectTab(x,()=>FlowAlive()&&valid());
 }
 static void WaitForFlow(Func<bool> done,string phase){
   var watch=Stopwatch.StartNew();
   do{
     LayoutPump(20);
     if(bar.IsVisible||marker!=null||agent!=null)throw new Exception("unexpected window");
     if(done())return;
   }while(watch.ElapsedMilliseconds<9000);
   throw new Exception("timeout "+phase+" status="+status.Text+" busy="+busy+" task="+task);
 }
 static void FlowGroup(int chosen){
   target=flowTarget.window.handle;pid=flowTarget.window.process;
   view=Task.Run(()=>FlowObserve(target,pid,0)).GetAwaiter().GetResult();
   var group=new MarkGroup{role="TabItem",label="",area=view.area,chosen=chosen};
   var tabs=Candidates(view.controls,group);
   if(tabs.Length!=3||tabs[1].name!="设置"||tabs[2].name!="帮助")throw new Exception("unexpected sample");
   group.frames=tabs.Select(x=>x.rect).ToArray();
   group.ids=tabs.Select(x=>x.element.GetRuntimeId()).ToArray();
   group.names=tabs.Select(x=>x.name).ToArray();
   group.kinds=tabs.Select(x=>x.kind).ToArray();
   indicated=new Reference{handle=target,process=pid,group=group,expires=DateTime.UtcNow.AddSeconds(40)};
 }
 static void FlowRun(){
   SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
   bar=(Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText("Bar.xaml"));
   input=(TextBox)bar.FindName("input");status=(TextBlock)bar.FindName("status");
   opt.read=false;pinned=true;
   ((CheckBox)bar.FindName("auto")).IsChecked=true;
   var words=File.ReadAllLines("samples.txt");
   using(var source=new HiddenPeer())
   using(var destination=new HiddenPeer())
   using(var engine=new Offline()){
     source.Connect();destination.Connect();flowTarget=destination;
     var original=source.State();
     WireVoice(engine);
     Action<string> say=word=>engine.Transcript(word,true,engine.Revision);
     Action<int,int> offer=(index,choice)=>{
       FlowGroup(choice);
       string before=destination.State();
       int count=previews;
       say(words[index]);
       WaitForFlow(()=>pending!=null,"offer "+index);
       if(pending.validVoiceMark==null||!pending.validVoiceMark()||!Shown("controls")||!status.Text.Contains("确认点击")||
          Resolve(pending).name!=(choice==2?"设置":"帮助")||previews!=count+1||destination.State()!=before)
         throw new Exception("incorrect preview "+index+" "+status.Text);
       var waiting=pending;Confirm();
       if(pending!=waiting||!busy)throw new Exception("auto approval bypassed");
       Console.WriteLine("preview "+index+" "+words[index]+" "+status.Text);
     };
     offer(0,2);
     Confirm(true);Confirm(true);
     WaitForFlow(()=>!busy,"first commit");
     string first=destination.State();
     if(!first.StartsWith("1 ")||!first.EndsWith("进入次数 1")||selects!=1)
       throw new Exception("first commit "+first+" "+status.Text);
     offer(1,3);
     say("停止");WaitForFlow(()=>!busy,"stop");Confirm(true);
     if(destination.State()!=first||pending!=null||selects!=1)throw new Exception("stop failed");
     offer(2,3);
     target=source.window.handle;pid=source.window.process;
     Confirm(true);
     if(busy||pending!=null||selects!=1||destination.State()!=first||source.State()!=original)
       throw new Exception("cross process approval");
     offer(3,3);
     Confirm(true);say("停止");
     WaitForFlow(()=>!busy,"stop during delay");LayoutPump(400);
     if(destination.State()!=first||selects!=1)throw new Exception("late click after stop");
     offer(3,3);
     Confirm(true);WaitForFlow(()=>!busy,"recovery");
     string last=destination.State();
     if(last!="2 帮助次数 1 设置次数 1"||source.State()!=original||selects!=2||
        !source.Alive()||!destination.Alive()||previews!=5||flights!=3||pulses!=2)
       throw new Exception("wrong result "+last+" "+status.Text+" counts="+previews+"/"+flights+"/"+pulses+"/"+selects);
     Console.WriteLine("PASS state "+last);
     foreach(var phase in new[]{"queued","during speech","same choice, replacement mark","absent at onset"}){
       FlowGroup(2);
       status.Text="waiting";
       if(phase=="queued"){
         say(words[0]);indicated.group.chosen=3;
       }else if(phase=="during speech"){
         engine.Started(engine.Revision);
         indicated.group.chosen=3;
         say("点下一个");
       }else if(phase=="same choice, replacement mark"){
         say("再点它");FlowGroup(2);
       }else{
         indicated=null;
         engine.Started(engine.Revision);
         FlowGroup(2);say(words[1]);
       }
       WaitForFlow(()=>status.Text.Contains("标记已变化")||pending!=null,phase);
       if(busy||pending!=null||previews!=5||destination.State()!=last)
         throw new Exception("stale reference escaped "+phase+" "+status.Text);
       Console.WriteLine("PASS stale reference blocked "+phase);
     }
     FlowGroup(2);say("停止");indicated.group.chosen=3;
     WaitForFlow(()=>status.Text=="已停止","priority stop");
     if(indicated!=null)throw new Exception("stop lost to stale mark guard");
     FlowGroup(2);input.Text="草稿";say("在点他");indicated.group.chosen=3;
     WaitForFlow(()=>input.Text=="草稿在点他","dictation");
     input.Clear();
     offer(0,2);say("取消");WaitForFlow(()=>!busy,"cancel after recovery");
     if(source.State()!=original||destination.State()!=last||previews!=6||selects!=2)
       throw new Exception("changed state after stale rejection");
     Console.WriteLine("PASS hidden voice flow previews=6 commits=2 source unchanged, duplicate approval, stale target, stop before and during commit blocked");
   }
 }
 [STAThread] static int Main(string[] args){
   Console.SetIn(new StreamReader(Console.OpenStandardInput(),Encoding.UTF8));
   Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true});
   Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
   try{
     if(args.Length==1&&args[0]=="--hidden-tabs"){HiddenTabs();return 0;}
     if(args.Length!=1||args[0]!="--flow")return 2;
     FlowRun();return 0;
   }catch(Exception error){Console.WriteLine(error);return 1;}
 }
}
