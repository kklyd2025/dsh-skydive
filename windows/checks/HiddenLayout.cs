using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Linq;
using System.Collections.Generic;

partial class Dive {
 static void VerifyFeedback(Grid stack){
   var work=new Rect(0,0,1440,900);
   double anchor=work.Bottom-26-pill.Height;
   strip.HorizontalAlignment=HorizontalAlignment.Center;
   detail=(Border)bar.FindName("detail");
   System.Windows.Documents.TextElement.SetFontFamily(stack,bar.FontFamily);
   opt.animations=2;route=new string[0];busy=true;paused=false;
   status.Text="正在查看窗口";
   foreach(var state in new[]{"working","paused","bottom","collapsed","reopen"}){
     if(state=="paused")Pause();
     if(state=="collapsed"){
       Stop(false);
       if(paused||busy||pending!=null)throw new Exception("stale pause after stop");
     }
     if(state=="reopen"){busy=true;paused=false;Pause();}
     UpdateBarContent();LayoutPump(90);stack.UpdateLayout();
     bool bottom=state=="bottom"||state=="collapsed";
     var desired=bottom?anchor:6;
     var height=stack.ActualHeight+26;
     var top=PlaceFeedback(work,desired,height);
     LayoutPump(85);stack.UpdateLayout();
     var center=pill.TranslatePoint(new Point(pill.ActualWidth/2,0),stack);
     if(Math.Abs(top+center.Y-desired)>0.5||Math.Abs(center.X-234)>0.5||
        Math.Abs(pill.ActualWidth-240)>0.5||Math.Abs(pill.ActualHeight-36)>0.5||
        Math.Abs(stack.ActualHeight+26-height)>0.5||top<work.Top||top+height>work.Bottom+.5)
       throw new Exception("anchor mismatch "+state+" "+center+" "+top+" "+height);
     if((state=="bottom")!=bubblesAbove)throw new Exception("feedback side "+state);
     if(paused){
       double offset=detail.TranslatePoint(new Point(),stack).Y-center.Y;
       double gap=bubblesAbove?-offset-detail.ActualHeight:offset-pill.ActualHeight;
       if(Math.Abs(gap-6)>.5||!Btn("approve").IsVisible||!Btn("reject").IsVisible)
         throw new Exception("pause card "+gap);
     }
     if(busy&&(!Btn("stop").IsVisible||Btn("stop").ActualWidth!=24))throw new Exception("stop button");
     Console.WriteLine(state+" top="+top+" input="+(top+center.Y)+" height="+height);
     var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(496,(int)Math.Ceiling(height),96,96,System.Windows.Media.PixelFormats.Pbgra32);
     bitmap.Render(stack);
     var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
     png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
     using(var stream=System.IO.File.Create(System.IO.Path.Combine(SpeechAssets.Output,"layout-"+state+".png")))png.Save(stream);
   }
 }
 static void VerifyWindowNumbers(){
   var one=new Shared{handle=new IntPtr(11),process=101,name="文档甲 - 编辑器"};
   var two=new Shared{handle=new IntPtr(12),process=102,name="文档乙 - 编辑器"};
   var items=new List<Shared>{one,two};
   task="切换到编辑器然后打开设置然后告诉我编号";
   BeginRoute(task);busy=true;paused=false;
   AskWindowNumber("编辑器",items);
   var list=windowNumbers;
   if(!paused||list==null||status.Inlines.OfType<System.Windows.Documents.Hyperlink>().Count()!=2||
      route.Length!=3||leg!=0||route[1]!="打开设置")throw new Exception("missing choices or lost task");
   var gate=new VoiceGate();
   SpeechEvent(gate,"第二",false);SpeechEvent(gate,"继续",true);
   if(windowNumbers!=list||pending!=null||!paused)throw new Exception("premature selection");
   using(var engine=new Offline()){
     WireVoice(engine);
     int stamp=engine.Revision;
     engine.Transcript("第一个窗口",false,stamp);
     engine.Transcript("的一个窗口部队",false,stamp);
     engine.Transcript("第一个窗口然后打开设置",true,stamp);
     LayoutPump(160);
     if(windowNumbers!=list||pending!=null||!paused||!status.Text.Contains("改口")||
        status.Inlines.OfType<System.Windows.Documents.Hyperlink>().Count()!=2)
       throw new Exception("rescored final escaped dispatcher");
     engine.Transcript("第二个窗口然后删除",true,stamp);
     LayoutPump(120);
     if(windowNumbers!=list||!paused||pending!=null||route.Length!=3)
       throw new Exception("unsafe window continuation");
     engine.CatchingUp=true;
     engine.Transcript("第二个窗口",true,stamp);
     engine.CatchingUp=false;
     LayoutPump(160);
     if(busy||windowNumbers!=null||pending!=null||!status.Text.Contains("识别延迟")||engine.Revision==stamp)
       throw new Exception("backlogged window command escaped");
     busy=true;paused=false;
     AskWindowNumber("编辑器",items);
     engine.CatchingUp=true;
     engine.Transcript("停止",false,engine.Revision);
     LayoutPump(120);
     if(busy||windowNumbers!=null||pending!=null||status.Text!="已停止")
       throw new Exception("stop suppressed during backlog");
     engine.CatchingUp=false;
     engine.Interrupt();
     input.Text="验收草稿";
     engine.Transcript("打开设置",true,engine.Revision);
     engine.BeginBacklog();engine.CatchingUp=false;
     LayoutPump(160);
     if(input.Text!="验收草稿"||!status.Text.Contains("识别延迟"))
       throw new Exception("dispatcher replayed old result");
     speechActing=true;
     SpeechEvent(new VoiceGate(),"打开帮助",true);
     if(queuedFinal!="打开帮助")throw new Exception("no deferred command");
     engine.BeginBacklog();engine.CatchingUp=false;
     CompleteSpeechAction();LayoutPump(150);
     if(input.Text!="验收草稿"||queuedFinal!=null||speechActing||busy)
       throw new Exception("deferred command replayed");
     engine.Transcript("打开设置",true,engine.Revision);
     LayoutPump(160);
     if(input.Text!="验收草稿打开设置")throw new Exception("new result lost");
     input.Clear();
     Console.WriteLine("PASS backlog across dispatcher and deferred action, fresh draft once");
     Mute();
     Console.WriteLine("PASS dispatcher rescoring, unsafe tail, delayed final and urgent stop");
   }
   busy=true;paused=false;
   AskWindowNumber("编辑器",items);
   list=windowNumbers;
   var reversed=new List<Shared>{two,one};
   foreach(string answer in new[]{"2","第二个","最后一个窗口","选第二个","切换到第二个窗口"}){
     if(list.Resolve(WindowNumber(answer),reversed)!=two)throw new Exception("choice "+answer);
   }
   foreach(string answer in new[]{"0","十","第三个","第二个然后删除","不要点第二个"}){
     if(list.Resolve(WindowNumber(answer),reversed)!=null)throw new Exception("bad choice "+answer);
   }
   Action<List<Shared>> reject=changed=>{
     try{list.Resolve(1,changed);}catch(InvalidOperationException){return;}
     throw new Exception("stale list accepted");
   };
   reject(new List<Shared>{one});
   reject(new List<Shared>{one,new Shared{handle=two.handle,process=two.process,name="已改变"}});
   reject(new List<Shared>{one,new Shared{handle=two.handle,process=505,name=two.name}});
   reject(new List<Shared>{one,new Shared{handle=new IntPtr(110),process=two.process,name=two.name}});
   list.until=DateTime.UtcNow.AddSeconds(-1);reject(items);
   list.until=DateTime.UtcNow.AddSeconds(60);
   SpeechEvent(gate,"停止",true);reject(items);
   if(windowNumbers!=null||busy||paused||pending!=null)throw new Exception("choice not cleared");
   Console.WriteLine("PASS numbered windows: links, route, partial hold, order, stale list, stop");
 }
 static void VerifyWrittenNavigation(){
   var destination=new Shared{handle=new IntPtr(55),process=101,name="目标编辑器"};
   var oldTarget=target;int oldPid=pid;
   var oldChoice=choose.Content;var oldTip=choose.ToolTip;
   var auto=(CheckBox)bar.FindName("auto");var saved=auto.IsChecked;
   try{
     auto.IsChecked=true;
     afterTransfer=true;busy=true;paused=true;
     route=new[]{"切换到目标编辑器","打开设置","向下滚动"};leg=0;
     batch=new SelectionBatch{destination=destination,next=2,navigation=route.ToArray()};
     waitingFocus=destination;
     if(!WrittenNavigationNeedsFocus()||ContinueWrittenNavigation(null)||
       ContinueWrittenNavigation(new Shared{handle=destination.handle,process=102,name=destination.name})||
       ContinueWrittenNavigation(new Shared{handle=destination.handle,process=101,name="改名"})||
       ContinueWrittenNavigation(new Shared{handle=new IntPtr(56),process=101,name=destination.name}))
       throw new Exception("stale written destination");
     batch.plans.Add(new SelectionPlan());
     if(ContinueWrittenNavigation(destination))throw new Exception("outstanding write");
     batch.plans.Clear();
     if(!ContinueWrittenNavigation(destination)||CurrentTask()!="打开设置"||waitingFocus!=null||
        !afterTransfer||batch.next!=2||selection!=null||pending!=null||target!=destination.handle||
        ContinueWrittenNavigation(destination))throw new Exception("written route replay");
     leg=0;route=new[]{"切换到目标编辑器","打开设置"};batch.navigation=route.ToArray();
     if(WrittenNavigationNeedsFocus())throw new Exception("background tab blocked");
     auto.IsChecked=false;
     if(!WrittenNavigationNeedsFocus())throw new Exception("manual navigation skipped");
     waitingFocus=destination;focusUntil=DateTime.UtcNow.AddSeconds(-1);
     Confirm();
     if(busy||batch!=null||waitingFocus!=null||!status.Text.Contains("超时"))throw new Exception("expired handoff");
     Console.WriteLine("PASS written handoff: stale targets, pending writes, resume once, background tab, manual and expiry");
   }finally{
     Stop(false);steps.Clear();route=new string[0];leg=0;target=oldTarget;pid=oldPid;
     choose.Content=oldChoice;choose.ToolTip=oldTip;auto.IsChecked=saved;
   }
 }
 static void LayoutPump(int ms){
   var frame=new DispatcherFrame();
   var until=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(ms)};
   until.Tick+=delegate{until.Stop();frame.Continue=false;};
   until.Start();Dispatcher.PushFrame(frame);
 }
 // No Window.Show, tray, input polling, hotkeys, focus requests or screen capture.
 static void HiddenLayout(){
   CheckCursorMotion();
   VerifyWindowNumbers();
   VerifyWrittenNavigation();
   var stack=(Grid)bar.Content;
   pill=(Border)bar.FindName("pill");strip=(Grid)bar.FindName("strip");
   var close=Btn("close");
   bar.Content=null;
   stack.Resources=bar.Resources;
   var p=new HwndSourceParameters("Skydive layout check",496,360){
     WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000080
   };
   using(var host=new HwndSource(p)){
     if(IsWindowVisible(host.Handle))throw new Exception("unexpected visibility");
     var duplicate=new HwndSourceParameters("Skydive layout check",360,180){
       WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000080
     };
     using(var other=new HwndSource(duplicate)){
       if(IsWindowVisible(other.Handle))throw new Exception("duplicate host appeared");
       busy=true;paused=false;
       AskWindowNumber("编辑器",new List<Shared>{
         new Shared{handle=host.Handle,name="编辑器"},new Shared{handle=other.Handle,name="编辑器"}
       });
       if(windowNumbers.captions.Distinct().Count()!=2)throw new Exception("identical captions");
       Stop(false);
       Console.WriteLine("PASS same title, distinct native bounds");
     }
     host.RootVisual=stack;
     int ticks=0;
     var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
     timer.Tick+=delegate{ticks++;};
     WhileVisible(timer,stack);
     LayoutPump(200);
     if(!timer.IsEnabled||ticks==0)throw new Exception("timer did not start");
     stack.Visibility=Visibility.Collapsed;
     int first=ticks;LayoutPump(180);
     if(timer.IsEnabled||ticks!=first)throw new Exception("timer leaked");
     stack.Visibility=Visibility.Visible;LayoutPump(180);
     if(!timer.IsEnabled||ticks==first)throw new Exception("timer did not resume");
     Console.WriteLine("PASS visible / collapsed / visible");
     opt.animations=2;
     foreach(int edge in new[]{-1,0,1}){
       strip.HorizontalAlignment=edge<0?HorizontalAlignment.Left:edge>0?HorizontalAlignment.Right:HorizontalAlignment.Center;
       stack.UpdateLayout();
       Func<double> anchor=()=>pill.TranslatePoint(new Point((edge+1)*pill.ActualWidth/2,0),stack).X;
       double initial=anchor(),drift=0;
       foreach(int width in new[]{392,312,241,389,240}){
         ResizePill(width);LayoutPump(70);stack.UpdateLayout();
         if(Math.Abs(pill.ActualWidth-width)>0.1)throw new Exception("width "+pill.ActualWidth);
         drift=Math.Max(drift,Math.Abs(anchor()-initial));
         if(close.TranslatePoint(new Point(close.ActualWidth,0),stack).X>stack.ActualWidth+0.01)
           throw new Exception("close clipped");
       }
       Console.WriteLine("edge="+edge+" maximum drift="+drift);
       if(drift>0.1)throw new Exception("anchor drift");
       opt.animations=1;
       int samples=0;
       double peak=0;
       SizeChangedEventHandler track=(s,e)=>{
         if(pill.ActualWidth>240.1&&pill.ActualWidth<391.9)samples++;
         peak=Math.Max(peak,Math.Abs(anchor()-initial));
       };
       strip.SizeChanged+=track;
       ResizePill(392);LayoutPump(85);
       ResizePill(240);LayoutPump(65);
       ResizePill(392);LayoutPump(350);
       if(Math.Abs(pill.ActualWidth-392)>0.1)throw new Exception("interrupted expansion");
       ResizePill(240);LayoutPump(350);
       strip.SizeChanged-=track;
       Console.WriteLine("animated edge="+edge+" samples="+samples+" drift="+peak);
       if(samples<2||peak>0.1||Math.Abs(pill.ActualWidth-240)>0.1)throw new Exception("animated drift");
       opt.animations=2;
     }
     timer.Stop();
     VerifyFeedback(stack);
     if(IsWindowVisible(host.Handle))throw new Exception("layout host appeared");
     Console.WriteLine("PASS hidden layout");
   }
 }
}
