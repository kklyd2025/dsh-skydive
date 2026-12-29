using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
partial class Dive {
 static async Task VerifyGrip(Rect work){
   ApplyDock(work,0);bar.UpdateLayout();
   var grip=(Thumb)bar.FindName("grip");
   var pt=grip.TranslatePoint(new Point(18,18),bar);
   var hit=bar.InputHitTest(pt) as DependencyObject;
   if(hit==null||hit!=grip&&!grip.IsAncestorOf(hit)||grip.ActualWidth!=36)throw new Exception("drag handle not reachable");
   var saved=new Point(bar.Left,bar.Top);
   Action begin=()=>grip.RaiseEvent(new DragStartedEventArgs(18,18){RoutedEvent=Thumb.DragStartedEvent});
   Action<double,double> move=(x,y)=>grip.RaiseEvent(new DragDeltaEventArgs(x,y){RoutedEvent=Thumb.DragDeltaEvent});
   Action<bool> finish=cancel=>grip.RaiseEvent(new DragCompletedEventArgs(0,0,cancel){RoutedEvent=Thumb.DragCompletedEvent});
   begin();move(1,1);
   if(bar.Left!=saved.X||bar.Top!=saved.Y)throw new Exception("click displaced grip");
   move(30,130);await Task.Delay(140);
   var face=grip.Template.FindName("handle",grip) as FrameworkElement;
   if(face==null||face.Opacity<.94||Math.Abs(bar.Top-saved.Y-130)>2)throw new Exception("grip feedback");
   RenderBar("grip.png");
   finish(true);bar.UpdateLayout();
   if(Math.Abs(bar.Top-saved.Y)>2||Math.Abs(bar.Left-saved.X)>2)throw new Exception("grip cancel moved");
   foreach(int direction in new[]{-1,1}){
     ApplyDock(work,0);bar.UpdateLayout();
     double wanted=direction<0?work.Left+192:work.Right-192;
     begin();move(wanted-work.Left-work.Width/2,140);bar.UpdateLayout();
     finish(false);bar.UpdateLayout();
     var center=bar.Left+pill.TranslatePoint(new Point(pill.ActualWidth/2,0),bar).X;
     if(!moved||Math.Abs(center-wanted)>2)throw new Exception("free drop jumped "+center+" expected "+wanted);
     input.Text=new string('宽',30);await Task.Delay(295);
     var button=Btn("close");
     if(bar.Left+grip.TranslatePoint(new Point(),bar).X<work.Left||
        bar.Left+button.TranslatePoint(new Point(button.ActualWidth,0),bar).X>work.Right)throw new Exception("grip clipped");
     input.Clear();await Task.Delay(270);
     center=bar.Left+pill.TranslatePoint(new Point(pill.ActualWidth/2,0),bar).X;
     if(Math.Abs(center-wanted)>2)throw new Exception("free anchor lost");
   }
   ApplyDock(work,0);bar.UpdateLayout();
 }
 static void CheckCursorMotion(){
   int saved=opt.animations;
   try{
     opt.animations=1;
     foreach(double scale in new[]{1.0,1.25,1.5,2.0}){
       var basis=System.Windows.Media.Matrix.Identity;basis.Scale(1/scale,1/scale);
       var path=new CursorTravel(null,basis,new POINT{x=-1920,y=1080},new POINT{x=640,y=-720},265);
       double last=-1;
       for(int i=0;i<=53;i++){
         var p=path.scale.Transform(DesktopPoint(path.Frame(i*5)));
         double px=(p.X*scale+1920)/2560;
         double py=(1080-p.Y*scale)/1800;
         if(Math.Abs(px-py)>.5/2560+.5/1800||px<last||px>1.0001)throw new Exception("cursor drift");
         last=px;
       }
       if(Math.Abs(last-1)>.0001)throw new Exception("cursor endpoint");
     }
     opt.animations=2;
     if(AnimateBar)throw new Exception("reduced motion");
     Console.WriteLine("PASS cursor axes 100/125/150/200%, negative coordinates, reduced motion");
   }finally{opt.animations=saved;}
 }
 static async Task VerifyRetarget(){
   int mode=opt.animations;
   POINT mouse,after;
   if(!GetCursorPos(out mouse))throw new Exception("cursor unavailable");
   try{
     opt.animations=1;
     var work=DockWork(hwnd);
     var device=PresentationSource.FromVisual(bar).CompositionTarget.TransformToDevice;
     Point origin=new Point(work.Left+work.Width*.25,work.Top+work.Height*.55);
     Point end=new Point(work.Left+work.Width*.75,origin.Y);
     Func<Point,Rect> box=p=>{var q=device.Transform(p);return new Rect(q.X-2,q.Y-2,4,4);};
     previousTip=device.Transform(origin);tipTime=Environment.TickCount;
     Fly(box(end),flight:1400);
     var handle=new System.Windows.Interop.WindowInteropHelper(agent).Handle;
     await Task.Delay(180);
     var mid=Tip();
     if(mid.X<=origin.X+2||mid.X>=end.X-3)throw new Exception("pointer intermediate missing");
     PulseCursor();Fly(box(origin),flight:800);
     if(new System.Windows.Interop.WindowInteropHelper(agent).Handle!=handle||(Tip()-mid).Length>2)
       throw new Exception("retarget jump");
     await Task.Delay(130);
     var interrupted=Tip();
     if(interrupted.X>=mid.X||interrupted.X<=origin.X+2)throw new Exception("return missing");
     ClearCursor();Fly(box(end),3);
     if((Tip()-interrupted).Length>2)throw new Exception("cancel restart jump");
     await Task.Delay(550);
     if((Tip()-end).Length>2)throw new Exception("file badge destination");
     var badge=agent;
     opt.animations=2;Fly(box(origin));
     await Task.Delay(100);
     if(agent!=badge||((System.Windows.Controls.Grid)agent.Content).Children.Count!=2||(Tip()-origin).Length>2)
       throw new Exception("reduced pointer");
     if(!GetCursorPos(out after)||Movement(mouse,after))throw new Exception("system pointer changed");
   }finally{ClearCursor();previousTip=null;opt.animations=mode;}
 }
 static async Task VerifyGripHost(){
   Reset();Show();await Task.Delay(360);
   await VerifyDock();
   Record("grip hit feedback cancel edge restore dock mouse unchanged");
   await VerifyRetarget();
   Record("pointer retarget cancel restart badge reduced mouse unchanged");
 }
 static async Task VerifyDock(){
   var work=DockWork(hwnd);int saved=opt.dock;
   POINT before,after;
   if(!GetCursorPos(out before))throw new Exception("no desktop cursor");
   try{
     await VerifyGrip(work);
     foreach(int corner in new[]{-1,1,0}){
       double x=work.Left+work.Width*(.5+.4*corner);
       FinishBarDrag(work,x,work.Top+25,false);
       bar.UpdateLayout();
       if(side!=corner||Math.Abs(bar.Top-work.Top-6)>2)throw new Exception("dock side");
       double anchor=bar.Left+pill.TranslatePoint(new Point(corner==1?pill.ActualWidth:corner==0?pill.ActualWidth/2:0,0),bar).X;
       if(corner<0&&anchor>work.Left+70||corner>0&&anchor<work.Right-70||corner==0&&Math.Abs(anchor-work.Left-work.Width/2)>2)
         throw new Exception("dock edge "+corner+" "+anchor);
       input.Text=new string('测',36);await Task.Delay(275);
       var expanded=bar.Left+pill.TranslatePoint(new Point(corner==1?pill.ActualWidth:corner==0?pill.ActualWidth/2:0,0),bar).X;
       var close=Btn("close");
       if(Math.Abs(expanded-anchor)>2||bar.Left+close.TranslatePoint(new Point(close.ActualWidth,0),bar).X>work.Right||
          pill.ActualWidth<391)throw new Exception("dock expansion "+corner);
       input.Clear();await Task.Delay(250);
       if(corner==1){
         opt.dock=1;HideBar();Show();await Task.Delay(300);
         if(side!=1||Math.Abs(bar.Left+bar.Width-work.Right+6)>2)throw new Exception("dock reopen");
         var start=bar.Top;
         var screen=pill.PointToScreen(new Point(10,10));
         AvoidTarget(new Rect(screen,new Size(16,16)));
         if(bar.Top==start)throw new Exception("dock obstruction");
         RestoreBar();
         if(Math.Abs(bar.Top-start)>1||side!=1)throw new Exception("dock restore");
       }
     }
     FinishBarDrag(work,work.Right+100,work.Top+160,false);
     if(!moved||bar.Left+bar.Width>work.Right+1)throw new Exception("free placement");
     if(!GetCursorPos(out after)||Movement(before,after))throw new Exception("cursor moved during dock");
   }finally{
     input.Clear();opt.dock=saved;ApplyDock(work,saved);
   }
 }
 static async void MotionCheck(){
   try{
     opt.animations=1;
     Show();await Task.Delay(350);
     await VerifyDock();
     await VerifyRetarget();
     input.Text=new string('i',24);await Task.Delay(350);
     if(Math.Abs(pill.ActualWidth-240)>1)throw new Exception("short Latin text expanded");
     input.Text=new string('图',16);await Task.Delay(350);
     double intermediate=pill.ActualWidth;
     if(intermediate<=240||intermediate>=392)throw new Exception("CJK text clipped "+intermediate);
     RenderBar("wide.png");
     input.Text="打开设置，然后查看当前页面上的版本编号";await Task.Delay(320);
     RenderBar("draft.png");
     input.Clear();busy=true;status.Text="正在查看窗口";SyncDisplay();
     await Task.Delay(350);RenderBar("working.png");
     if(!Shown("activity")||Shown("detail")||!Shown("stop")||Math.Abs(pill.ActualWidth-240)>1)throw new Exception("working layout");
     await Task.Delay(305);RenderBar("pulse.png");
     Pause();SyncDisplay();await Task.Delay(300);RenderBar("paused.png");
     if(!detail.IsVisible||!Btn("approve").IsVisible)throw new Exception("resume hidden");
     input.Text="先改成打开帮助";await Task.Delay(280);
     int stamp=seq;Confirm();
     if(!busy||!paused||seq!=stamp||!send.IsVisible||detail.IsVisible||!Btn("stop").IsVisible)throw new Exception("draft resumed stale task");
     RenderBar("revising.png");
     input.Clear();await Task.Delay(280);
     if(!detail.IsVisible||!Btn("approve").IsVisible||send.IsVisible)throw new Exception("pause did not restore");
     Stop();busy=true;paused=false;SyncDisplay();input.Text="粘贴的新指令";await Task.Delay(180);
     if(!paused||!send.IsVisible||detail.IsVisible)throw new Exception("paste did not interrupt");
     input.Clear();Stop();voiceLevel=.87f;Caption("切换到蓝色画板，然后打开设置");SyncDisplay();
     await Task.Delay(420);RenderBar("voice.png");
     Caption(new string('测',100)+"最后一句，请告诉我当前的版本号");
     await Task.Delay(320);RenderBar("tail.png");
     var tail=(ScrollViewer)bar.FindName("speechTail");
     if(tail.ScrollableHeight<=0||tail.ScrollableHeight-tail.VerticalOffset>1||detail.IsVisible)throw new Exception("tail offset "+tail.VerticalOffset+"/"+tail.ScrollableHeight);
     double offset=tail.VerticalOffset;
     Stop();busy=true;paused=false;SyncDisplay();
     int previous=seq;
     Toggle();
     if(!dismissing||busy||seq==previous||listener!=null||pending!=null)throw new Exception("dismiss did not stop immediately");
     Toggle();
     await Task.Delay(330);
     if(!bar.IsVisible||dismissing||!strip.IsHitTestVisible||strip.Opacity<.99)throw new Exception("late dismissal");
     if(visibleTimers.Count!=2||visibleTimers.Exists(t=>!t.IsEnabled))throw new Exception("visible timers stopped");
     previousTip=new Point(42,42);
     Toggle();await Task.Delay(300);
     if(bar.IsVisible||dismissing)throw new Exception("dismiss incomplete");
     if(previousTip.HasValue||visibleTimers.Exists(t=>t.IsEnabled))throw new Exception("hidden state retained");
     opt.animations=2;Show();
     if(visibleTimers.Exists(t=>!t.IsEnabled))throw new Exception("timers did not resume");
     Toggle();
     if(dismissing||bar.IsVisible)throw new Exception("reduced motion still delayed");
     Say(new{motion=true,retarget=true,grip=true,offset,intermediate,draftSafe=true,reopen=true,immediateStop=true,reduced=true,systemAnimation=SystemParameters.ClientAreaAnimation});
   }catch(Exception e){Say(new{motion=false,error=e.ToString()});Environment.ExitCode=1;}
   finally{bar.Close();}
 }
}
