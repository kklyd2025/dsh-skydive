using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Interop;
using Screen=System.Windows.Forms.Screen;

partial class Dive {
 static bool moved;
 static int side;
 static double freeBias;
 static double freeTop;
 static bool bubblesAbove;
 static void SetBubbleSide(bool above){
   if(bubblesAbove==above)return;
   bubblesAbove=above;
   var names=new[]{"strip","activity","live","detail"};
   for(int i=0;i<names.Length;i++){
     var element=(FrameworkElement)bar.FindName(names[i]);
     System.Windows.Controls.Grid.SetRow(element,above?3-i:i);
     if(i==0)continue;
     double gap=i==3?6:7;
     element.Margin=new Thickness(0,above?0:gap,0,above?gap:0);
   }
 }
 static double PlaceFeedback(Rect work,double anchor,double height){
   // The anchor refers to the collapsed bar, independent of the feedback rows.
   double collapsed=26+pill.Height;
   double extra=Math.Max(0,height-collapsed);
   bool above=anchor+height>work.Bottom&&anchor-extra>=work.Top;
   SetBubbleSide(above);
   return Math.Max(work.Top,Math.Min(work.Bottom-height,anchor-(above?extra:0)));
 }
 static double DragAnchor(){
   return bar.Top+(bubblesAbove?Math.Max(0,bar.ActualHeight-26-pill.Height):0);
 }
 static void AlignStrip(){
   double room=Math.Max(0,(bar.Width-28-strip.ActualWidth)/2);
   ((TranslateTransform)strip.RenderTransform).X=moved?freeBias*room:0;
   AlignBubbles();
 }
 static Rect DockWork(IntPtr window){
   var a=Screen.FromHandle(window).WorkingArea;
   var t=HwndSource.FromHwnd(hwnd).CompositionTarget.TransformFromDevice;
   return Rect.Transform(new Rect(a.Left,a.Top,a.Width,a.Height),t);
 }
 static void AlignBubbles(){
   if(strip==null)return;
   double inner=bar.Width-28;
   foreach(string name in new[]{"activity","live"}){
     var view=(FrameworkElement)bar.FindName(name);
     if(view==null)continue;
     var shift=(moved?freeBias:side)*Math.Max(0,(inner-Math.Max(strip.ActualWidth,view.ActualWidth))/2);
     var translation=view.RenderTransform as TranslateTransform;
     if(translation==null||translation.IsFrozen)view.RenderTransform=new TranslateTransform(shift,0);
     else translation.X=shift;
   }
 }
 static void ApplyDock(Rect work,int position){
   SetBubbleSide(false);
   side=Math.Sign(position);
   strip.HorizontalAlignment=side<0?HorizontalAlignment.Left:side>0?HorizontalAlignment.Right:HorizontalAlignment.Center;
   double inset=Math.Min(6,Math.Max(0,(work.Width-bar.Width)/2));
   bar.Left=side==0||work.Width<bar.Width?work.Left+(work.Width-bar.Width)/2:
      side<0?work.Left+inset:work.Right-bar.Width-inset;
   bar.Top=work.Top+6;
   homeTop=null;moved=false;freeBias=0;
   AlignStrip();
 }
 static void PlaceBar(){
   if(bar.IsVisible)return;
   var work=DockWork(GetForegroundWindow());
   if(moved&&work.Contains(new Rect(bar.Left,freeTop,bar.Width,26+pill.Height))){
     bar.Top=PlaceFeedback(work,freeTop,bar.ActualHeight);return;
   }
   ApplyDock(work,opt.dock);
 }
 static void RememberDock(int position){
   Combo("dock").SelectedIndex=position+1;
   if(opt.dock==position)return;
   opt.dock=position;
   try{
     Directory.CreateDirectory(Path.GetDirectoryName(pref));
     File.WriteAllText(pref,json.Serialize(opt));
   }catch(IOException){status.Text="本次位置已调整，无法保存";}
   catch(UnauthorizedAccessException){status.Text="本次位置已调整，无法保存";}
 }
 static void ChooseDock(int position){
   var work=DockWork(bar.IsVisible?hwnd:GetForegroundWindow());
   RememberDock(position);
   if(!bar.IsVisible||dismissing)Show();
   ApplyDock(work,position);
 }
 static void FinishBarDrag(Rect work,double center,double top,bool save){
   if(top<=work.Top+86){
     int position=center<work.Left+work.Width/3?-1:center>work.Right-work.Width/3?1:0;
     ApplyDock(work,position);
     if(save)RememberDock(position);
     return;
   }
   homeTop=null;side=0;moved=true;
   strip.HorizontalAlignment=HorizontalAlignment.Center;
   bar.Left=Math.Max(work.Left,Math.Min(work.Right-bar.Width,center-bar.Width/2));
   var room=(bar.Width-28-strip.ActualWidth)/2;
   freeBias=room<=0?0:Math.Max(-1,Math.Min(1,(center-bar.Left-bar.Width/2)/room));
   AlignStrip();
   freeTop=Math.Max(work.Top,Math.Min(work.Bottom-26-pill.Height,top));
   bar.Top=PlaceFeedback(work,freeTop,bar.ActualHeight);
 }
 static void BindGrip(){
   var grip=(Thumb)bar.FindName("grip");
   Point start=new Point();
   bool tracking=false,dragged=false;
   Action<bool> reveal=over=>{
     var face=grip.Template.FindName("handle",grip) as FrameworkElement;
     if(face!=null)face.BeginAnimation(UIElement.OpacityProperty,Ease(face.Opacity,over?1:0,over?90:180));
   };
   strip.MouseEnter+=delegate{reveal(true);};
   strip.MouseLeave+=delegate{if(!tracking)reveal(false);};
   grip.DragStarted+=delegate{
     start=new Point(bar.Left,bar.Top);tracking=bar.IsVisible&&!dismissing;dragged=false;
     if(tracking)reveal(true);
   };
   grip.DragDelta+=(s,e)=>{
     if(!tracking||dismissing||!bar.IsVisible)return;
     if(!dragged&&Math.Abs(e.HorizontalChange)+Math.Abs(e.VerticalChange)<3)return;
     dragged=true;
     bar.Left+=e.HorizontalChange;bar.Top+=e.VerticalChange;
   };
   grip.DragCompleted+=(s,e)=>{
     bool commit=tracking&&dragged&&!e.Canceled&&!dismissing&&bar.IsVisible;
     tracking=false;reveal(strip.IsMouseOver);
     if(!commit){if(dragged){bar.Left=start.X;bar.Top=start.Y;}return;}
     var middle=strip.TranslatePoint(new Point(strip.ActualWidth/2,0),bar);
     FinishBarDrag(DockWork(hwnd),bar.Left+middle.X,DragAnchor(),true);
   };
   bar.PreviewKeyDown+=(s,e)=>{
     if(e.Key==Key.Escape&&grip.IsDragging){grip.CancelDrag();e.Handled=true;}
   };
 }
 static void DragBar(object sender,MouseButtonEventArgs e){
   if(e.LeftButton!=MouseButtonState.Pressed||dismissing)return;
   var start=new Point(bar.Left,bar.Top);
   e.Handled=true;
   bar.DragMove();
   if(!bar.IsVisible||dismissing||Math.Abs(bar.Left-start.X)+Math.Abs(bar.Top-start.Y)<3)return;
   var middle=strip.TranslatePoint(new Point(strip.ActualWidth/2,0),bar);
   FinishBarDrag(DockWork(hwnd),bar.Left+middle.X,DragAnchor(),true);
 }
}
