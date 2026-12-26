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
 static DateTime tipTime;
 static Ellipse ring;
 static ScaleTransform press;
 static Point Tip(){return new Point(agent.Left+42,agent.Top+42);}
 static void ClearCursor(){
   if(agent!=null){
     previousTip=Tip();tipTime=DateTime.UtcNow;
     agent.Close();agent=null;ring=null;press=null;
   }
 }
 static void Glide(Point start,Point end,int count,int flight){
   agent.BeginAnimation(Window.LeftProperty,Ease(start.X-42,end.X-42,count>0?390:flight));
   agent.BeginAnimation(Window.TopProperty,Ease(start.Y-42,end.Y-42,count>0?345:flight*47/53));
 }
 // Pace visible actions only. Recognition, cancellation, timeouts and
 // evidence checks run at the same rate for all three settings.
 static int ActionFlight{get{return opt.speed==0?530:opt.speed==2?165:265;}}
 static void Fly(Rect rect,int count=0,int flight=265){
   AvoidTarget(rect);
   var scale=PresentationSource.FromVisual(bar).CompositionTarget.TransformFromDevice;
   Point end=scale.Transform(new Point(rect.Left+rect.Width/2,rect.Top+rect.Height/2));
   bool visible=agent!=null;
   Point start=visible?Tip():previousTip.HasValue&&(DateTime.UtcNow-tipTime).TotalSeconds<6?previousTip.Value:
     scale.Transform(pill.PointToScreen(new Point(pill.ActualWidth/2,pill.ActualHeight)));
   if(visible&&count==0&&((Grid)agent.Content).Children.Count==2){
     ring.BeginAnimation(UIElement.OpacityProperty,null);
     press.BeginAnimation(ScaleTransform.ScaleXProperty,null);
     press.BeginAnimation(ScaleTransform.ScaleYProperty,null);
     Glide(start,end,count,flight);return;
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
   if(visible){agent.Content=grid;Glide(start,end,count,flight);return;}
   agent=new Window{WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,Content=grid,
     ShowActivated=false,ShowInTaskbar=false,Topmost=true,ResizeMode=ResizeMode.NoResize,Width=84,Height=84,Left=start.X-42,Top=start.Y-42};
   PassThrough(agent);agent.Show();
   Glide(start,end,count,flight);
   agent.BeginAnimation(UIElement.OpacityProperty,Ease(0,1,90));
 }
 static void PulseCursor(){
   if(ring==null)return;
   var bounce=Ease(1,.78,90);bounce.AutoReverse=true;
   press.BeginAnimation(ScaleTransform.ScaleXProperty,bounce);
   press.BeginAnimation(ScaleTransform.ScaleYProperty,bounce);
   ring.BeginAnimation(UIElement.OpacityProperty,Ease(1,0,320));
   ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(.5,3,320));
   ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty,Ease(.5,3,320));
 }
}
