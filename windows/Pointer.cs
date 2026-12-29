using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

partial class Dive {
 [DllImport("user32")]static extern int GetWindowLong(IntPtr h,int index);
 [DllImport("user32")]static extern int SetWindowLong(IntPtr h,int index,int value);
 [DllImport("user32")]static extern bool GetCursorPos(out POINT pt);
 static void PassThrough(Window w){
   w.SourceInitialized+=delegate{
     var h=new WindowInteropHelper(w).Handle;
     SetWindowLong(h,-20,GetWindowLong(h,-20)|0x20|0x8000000|0x80);
   };
 }
 static Window agent;
 static double? homeTop;
 static double parkedTop;
 static void RestoreBar(){
   if(!homeTop.HasValue)return;
   if(Math.Abs(bar.Top-parkedTop)<1)bar.Top=homeTop.Value;
   homeTop=null;
 }
 static void AvoidTarget(Rect rect){
   if(!bar.IsVisible||bar.ActualHeight<1)return;
   var transform=PresentationSource.FromVisual(bar).CompositionTarget.TransformFromDevice;
   var hit=Rect.Transform(rect,transform);
   hit.Inflate(15,15);
   var area=new Rect(bar.Left,bar.Top,bar.ActualWidth,bar.ActualHeight);
   if(!area.IntersectsWith(hit))return;
   var screen=System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
   var work=Rect.Transform(new Rect(screen.X,screen.Y,screen.Width,screen.Height),transform);
   double height=Math.Max(135,area.Height);
   foreach(var top in new[]{work.Bottom-height-12,work.Top+6}){
     if(top<work.Top||new Rect(area.X,top,area.Width,height).IntersectsWith(hit))continue;
     homeTop=homeTop??area.Top;parkedTop=top;bar.Top=top;return;
   }
 }
 static Point? previousTip;
 static int tipTime;
 static Ellipse ring;
 static ScaleTransform press;
 static Point Tip(){return BarScale().Transform(DesktopPoint(CursorLocation(agent).tip));}
 static void ClearCursor(){
   RetireFlight();
   if(agent!=null){
     try{previousTip=DesktopPoint(CursorLocation(agent).tip);tipTime=Environment.TickCount;}
     catch(InvalidOperationException){previousTip=null;}
     catch(OperationCanceledException){previousTip=null;}
     agent.Close();agent=null;ring=null;press=null;
   }
 }
 static int CursorDuration(double distance,int limit){
   return (int)Math.Min(limit,Math.Round(70+10*Math.Sqrt(distance)));
 }
 static int FlightTime(double distance,int count,int flight){
   // End both axes together. Keep deliberately slow preview flights intact.
   int limit=count>0?(opt.speed==1?390:ActionFlight):flight;
   return limit>530?limit:CursorDuration(distance,limit);
 }
 static int Glide(POINT start,POINT end,int count,int flight,Rect? rect=null){
   RetireFlight();
   var scale=BarScale();
   double distance=scale.Transform(DesktopPoint(end)-DesktopPoint(start)).Length;
   int ms=AnimateBar?FlightTime(distance,count,flight):0;
   var trip=travel=new CursorTravel(agent,scale,start,end,ms,rect);
   trip.mover=OverlayMover(agent,()=>trip.Current&&BarScale()==trip.scale);
   trip.Start();
   if(!trip.Current)throw new OperationCanceledException();
   return ms;
 }
 // Pace visible actions only. Recognition, cancellation, timeouts and
 // evidence checks run at the same rate for all three settings.
 static int ActionFlight{get{return opt.speed==0?530:opt.speed==2?165:265;}}
 // On an already-authorized navigation path the visual flight can share
 // the preview interval. No native action or system pointer is involved.
 static bool PreviewFlight(int speed,string action,bool reference){
   return (speed==1||speed==2)&&!reference&&(action=="click"||action=="scroll");
 }
 static bool PreviewArrived(CursorTravel preview,Rect rect){
   // markedArea describes the whole window, not the approved control.
   return preview!=null&&preview.destination==rect&&preview.Arrived(CursorTarget(rect));
 }
 static int Fly(Rect rect,int count=0,int flight=265){
   AvoidTarget(rect);
   var scale=BarScale();
   var end=CursorTarget(rect);
   bool visible=agent!=null;
   var start=visible?CursorLocation(agent).tip:CursorPixel(previousTip.HasValue&&
     unchecked((uint)(Environment.TickCount-tipTime))<6000?previousTip.Value:
     pill.PointToScreen(new Point(pill.ActualWidth/2,pill.ActualHeight)));
   if(visible&&count==0&&((Grid)agent.Content).Children.Count==2){
     ring.BeginAnimation(UIElement.OpacityProperty,null);
     press.BeginAnimation(ScaleTransform.ScaleXProperty,null);
     press.BeginAnimation(ScaleTransform.ScaleYProperty,null);
     return Glide(start,end,count,flight,rect);
   }
   var grid=new Grid{Background=new RadialGradientBrush(Color.FromArgb(130,103,183,249),Color.FromArgb(0,100,175,245))};
   ring=new Ellipse{Stroke=Brushes.White,StrokeThickness=1.5,Width=14,Height=14,Opacity=0,RenderTransformOrigin=new Point(.5,.5),RenderTransform=new ScaleTransform()};
   grid.Children.Add(ring);
   var hand=new Path{Data=Geometry.Parse("M1 3 Q0 0 3 1 L19 7 Q22 9 19 11 L12 13 L10 20 Q8 23 6 19 Z"),
     Fill=new SolidColorBrush(Color.FromRgb(26,37,52)),Stroke=Brushes.White,StrokeThickness=1.55,Margin=new Thickness(42,42,0,0),
     VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Left};
   press=new ScaleTransform(1,1);
   hand.RenderTransform=press;
   grid.Children.Add(hand);
   if(count>0)grid.Children.Add(new Border{
     Background=new SolidColorBrush(Color.FromRgb(49,89,165)),CornerRadius=new CornerRadius(10),
     Padding=new Thickness(5,1,5,1),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,
     Margin=new Thickness(0,27,3,0),Child=new TextBlock{Text=count.ToString(),FontSize=12,Foreground=Brushes.White}
   });
   if(visible){agent.Content=grid;return Glide(start,end,count,flight,rect);}
   var initial=scale.Transform(DesktopPoint(start));
   agent=new Window{WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,Content=grid,
     ShowActivated=false,ShowInTaskbar=false,Topmost=true,ResizeMode=ResizeMode.NoResize,Opacity=0,
     Width=84,Height=84,Left=initial.X-cursorRadius,Top=initial.Y-cursorRadius};
   PassThrough(agent);agent.Show();
   int duration=Glide(start,end,count,flight,rect);
   if(duration==0)agent.Opacity=1;
   else agent.BeginAnimation(UIElement.OpacityProperty,Ease(0,1,Math.Min(90,duration)));
   return duration;
 }
 static void PulseCursor(){
   if(ring==null||!AnimateBar)return;
   var bounce=Ease(1,.78,90);bounce.AutoReverse=true;
   press.BeginAnimation(ScaleTransform.ScaleXProperty,bounce);
   press.BeginAnimation(ScaleTransform.ScaleYProperty,bounce);
   ring.BeginAnimation(UIElement.OpacityProperty,Ease(1,0,320));
   ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(.5,3,320));
   ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty,Ease(.5,3,320));
 }
}
