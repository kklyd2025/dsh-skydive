using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using A=System.Windows.Automation.AutomationElement;

partial class Dive {
 [DllImport("user32")]static extern IntPtr GetForegroundWindow();
 [DllImport("user32")]static extern bool SetCursorPos(int x,int y);
 [DllImport("user32")]static extern void mouse_event(uint flags,uint dx,uint dy,int data,UIntPtr extra);
 [DllImport("user32")]static extern bool GetLastInputInfo(ref InputInfo info);
 [DllImport("user32")]static extern short GetAsyncKeyState(int key);
 struct InputInfo {public uint size,time;}
 static volatile uint baseline;
 static POINT anchor,previous;
 static DateTime stillAt;
 static bool confirmingWrite;
 static bool Movement(POINT from,POINT to){return from.x!=to.x||from.y!=to.y;}
 static bool BeyondJitter(POINT from,POINT to){
   long dx=(long)from.x-to.x,dy=(long)from.y-to.y;
   return dx*dx+dy*dy>36;
 }
 [StructLayout(LayoutKind.Sequential)]
 struct MouseHistory {public int x,y;public uint time;public UIntPtr extra;}
 [DllImport("user32")] static extern int GetMouseMovePointsEx(int size,ref MouseHistory current,[Out] MouseHistory[] history,int count,uint resolution);
 static bool SamePixelMotion(POINT p,uint stamp){
   var request=new MouseHistory{x=p.x&65535,y=p.y&65535};
   var history=new MouseHistory[1];
   return GetMouseMovePointsEx(Marshal.SizeOf(typeof(MouseHistory)),ref request,history,1,1)==1&&history[0].time==stamp;
 }
 static bool MousePressed(){
   return GetAsyncKeyState(1)<0||GetAsyncKeyState(2)<0||GetAsyncKeyState(4)<0||GetAsyncKeyState(5)<0||GetAsyncKeyState(6)<0;
 }
 static void SampleInput(){
   uint stamp=LastInput();
   if(stamp==baseline)return;
   POINT pos;
   if(!GetCursorPos(out pos)||MousePressed()){Pause("检测到鼠标操作");return;}
   if(Movement(previous,pos)||SamePixelMotion(pos,stamp)){
     if(BeyondJitter(anchor,pos)){anchor=pos;stillAt=DateTime.UtcNow.AddMilliseconds(450);}
     previous=pos;
   }else if(DateTime.UtcNow>=grace){
     if(confirmingWrite){Pause("执行前检测到其他输入");return;}
     if(GetForegroundWindow()!=hwnd&&GetForegroundWindow()!=target&&background==null&&target!=IntPtr.Zero){Pause("当前应用已改变");return;}
     stillAt=DateTime.UtcNow.AddMilliseconds(700);
   }
   baseline=stamp;
 }
 static async System.Threading.Tasks.Task<bool> ReadyForAction(int token){
   while(token==seq&&busy&&!paused){
     SampleInput();
     if(token!=seq||paused)return false;
     if(DateTime.UtcNow>=stillAt&&!MousePressed())return true;
     await System.Threading.Tasks.Task.Delay(40);
   }
   return false;
 }
 static DateTime grace;
 static void Arm(int milliseconds){
   GetCursorPos(out anchor);previous=anchor;
   baseline=LastInput();grace=DateTime.UtcNow.AddMilliseconds(milliseconds);
 }
 static uint LastInput(){var info=new InputInfo{size=8};GetLastInputInfo(ref info);return info.time;}
 static bool escDown;
 static DateTime lastEscape;
 static void MonitorInput(){
   if(!bar.IsVisible)return;
   bool down=GetAsyncKeyState(27)<0;
   if(down&&!escDown){
     if((DateTime.UtcNow-lastEscape).TotalMilliseconds<1000)Stop();
     lastEscape=DateTime.UtcNow;
   }
   escDown=down;
   if(busy&&!paused&&(pending==null||!Shown("controls"))){
     SampleInput();
     if(!paused&&selection!=null&&!selection.started&&pending==null&&
        selection.confirmedFront!=IntPtr.Zero&&GetForegroundWindow()!=selection.confirmedFront)
       Pause("前台窗口已切换，未填写");
   }
   if(marker!=null){
     try{if(Bounds(target)!=markedArea||indicated!=null&&indicated.expires<=DateTime.UtcNow){indicated=null;ClearMarkers();if(busy)Pause("目标窗口已移动");}}catch{ClearMarkers();}
   }
 }
 static bool IsMark(string s){return s=="point"||s=="circle"||s=="arrow"||s=="note";}
 static Window marker;
 static Rect markedArea;
 static void ClearMarkers(){Panel("systemDrag",false);if(dragPreview!=null){dragPreview.Close();dragPreview=null;}ClearOutlines();ClearCursor();RestoreBar();if(marker!=null){marker.Close();marker=null;}}
 static void Mark(Rect r,Reply a){
   ClearMarkers();
   if(Bounds(target)!=view.area)throw new Exception("窗口已移动，请重试");
   markedArea=view.area;
   AvoidTarget(r);
   var scale=PresentationSource.FromVisual(bar).CompositionTarget.TransformFromDevice;
   var pos=scale.Transform(r.TopLeft);
   var blue=new SolidColorBrush(Color.FromRgb(69,152,255));
   var w=marker=new Window{WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,
     ShowActivated=false,ShowInTaskbar=false,Topmost=true,ResizeMode=ResizeMode.NoResize,Left=pos.X-5,Top=pos.Y-5,
     Width=Math.Max(20,r.Width*scale.M11+10),Height=Math.Max(20,r.Height*scale.M22+10)};
   var border=new Border{CornerRadius=new CornerRadius(9),BorderBrush=blue,BorderThickness=new Thickness(3)};
   w.Content=border;
   if(a.action=="circle")w.Content=new System.Windows.Shapes.Ellipse{Stroke=blue,StrokeThickness=3};
   if(a.action=="note"){
     w.Width=245;w.Height=Double.NaN;w.SizeToContent=SizeToContent.Height;
     border.Background=Brushes.LemonChiffon;border.BorderThickness=new Thickness(0);
     border.Child=new TextBlock{Text=String.IsNullOrWhiteSpace(a.text)?a.message:a.text,Margin=new Thickness(12),TextWrapping=TextWrapping.Wrap,MaxHeight=280,FontSize=15};
   }
   if(a.action=="arrow"||a.action=="point"){
     w.Left=pos.X+r.Width*scale.M11/2;w.Top=pos.Y+r.Height*scale.M22/2;
     w.Width=53;w.Height=53;
     w.Content=new System.Windows.Shapes.Path{Data=Geometry.Parse(a.action=="arrow"?"M 1,1 L 32,8 23,16 49,42 42,49 16,23 8,32 Z":"M 1,1 L 37,15 23,21 18,37 Z"),Fill=blue,Stroke=Brushes.White,StrokeThickness=2};
   }
   if(a.action=="point"){
     w.Left-=50;w.Top-=50;w.Width=106;w.Height=106;
     var glow=new RadialGradientBrush(Color.FromArgb(140,54,146,230),Color.FromArgb(0,54,146,230));
     var cursor=new System.Windows.Shapes.Path{Data=Geometry.Parse("M1 3 Q0 0 3 1 L17 6 Q20 8 17 10 L11 12 L9 18 Q7 21 5 17 Z"),Fill=Brushes.Black,Stroke=Brushes.White,StrokeThickness=1.4,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(50,50,0,0)};
     var surface=new Grid{Background=glow};surface.Children.Add(cursor);
     surface.RenderTransform=new TranslateTransform();
     surface.RenderTransform.BeginAnimation(TranslateTransform.XProperty,Ease(-20,0,210));
     w.Content=surface;
   }
   if(a.action!="preview"){
     var layer=new Grid();var shape=(UIElement)w.Content;w.Content=null;layer.Children.Add(shape);
     var close=new Button{Content="×",Width=19,Height=19,Background=Brushes.White,Foreground=Brushes.Black,VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Left,Opacity=0};
     close.Click+=delegate{indicated=null;ClearMarkers();};layer.Children.Add(close);w.Content=layer;
     layer.MouseEnter+=delegate{close.Opacity=1;};layer.MouseLeave+=delegate{close.Opacity=0;};
   }
   if(a.action=="preview")PassThrough(w);
   w.Show();w.BeginAnimation(UIElement.OpacityProperty,Ease(0,1,150));
 }
 static bool Inside(POINT p){return GetAncestor(WindowFromPoint(p),2)==target&&GetForegroundWindow()==target;}
 static bool NativeAction(Reply a,Item x,Func<bool> valid){
   if(!valid())throw new OperationCanceledException();
   if(x.element==null)return false;
   var c=x.element.Current;
   if(c.IsPassword||!c.IsEnabled||c.IsOffscreen||c.BoundingRectangle!=x.rect||
      (c.Name??"")!=(x.originalName??x.name)||c.ControlType.ProgrammaticName!="ControlType."+x.kind)
     throw new Exception("控件已变化，已停止");
   object pattern;
   if(a.action=="fill"&&c.ControlType==ControlType.Edit&&x.element.TryGetCurrentPattern(ValuePattern.Pattern,out pattern)){
     var field=(ValuePattern)pattern;
     if(field.Current.IsReadOnly)throw new Exception("目标只读");
     if(!valid())throw new OperationCanceledException();
     field.SetValue(a.text);
     if(field.Current.Value!=a.text)throw new Exception("未能确认填写结果");
     return true;
   }
   if(a.action!="click")return false;
   if(x.element.TryGetCurrentPattern(InvokePattern.Pattern,out pattern)){if(!valid())throw new OperationCanceledException();((InvokePattern)pattern).Invoke();return true;}
   if(x.element.TryGetCurrentPattern(TogglePattern.Pattern,out pattern)){if(!valid())throw new OperationCanceledException();((TogglePattern)pattern).Toggle();return true;}
   if(x.element.TryGetCurrentPattern(SelectionItemPattern.Pattern,out pattern)){if(!valid())throw new OperationCanceledException();((SelectionItemPattern)pattern).Select();return true;}
   return false;
 }
 static void Perform(Reply a,Item x){
   if(Bounds(target)!=view.area||A.FromHandle(target).Current.ProcessId!=pid)throw new Exception("窗口已变化，已停止");
   var r=x.rect;
   var p=new POINT{x=(int)(r.Left+r.Width/2),y=(int)(r.Top+r.Height/2)};
   if(!Inside(p))throw new Exception("目标被遮挡或焦点变化，已停止");
   if(new[]{16,17,18,91,92}.Any(k=>GetAsyncKeyState(k)<0))throw new Exception("请释放修饰键后重新发送");
   object pattern;
   if(x.element!=null&&(a.action=="click"||a.action=="fill")&&x.element.Current.BoundingRectangle!=r)throw new Exception("目标已移动");
   if(A.FromPoint(new Point(p.x,p.y)).Current.IsPassword)throw new Exception("不会操作密码框");
   if(a.action=="key"){
     if(x.element==null)throw new Exception("请选中可聚焦控件后使用按键");
     byte code=new System.Collections.Generic.Dictionary<string,byte>{{"enter",13},{"escape",27},{"tab",9},{"left",37},{"up",38},{"right",39},{"down",40},{"backspace",8}}[a.text];
     if(x.element!=null)x.element.SetFocus();
     if(!Inside(p)||A.FocusedElement.Current.ProcessId!=pid||A.FocusedElement.Current.IsPassword)throw new Exception("输入焦点已变更");
     keybd_event(code,0,0,UIntPtr.Zero);keybd_event(code,0,2,UIntPtr.Zero);return;
   }
   if(a.action=="fill"){
     var edit=x.element??A.FromPoint(new Point(p.x,p.y));
     if(edit.Current.ControlType!=ControlType.Edit||edit.Current.IsPassword||!edit.TryGetCurrentPattern(ValuePattern.Pattern,out pattern))throw new Exception("此位置不支持安全填写");
     ((ValuePattern)pattern).SetValue(a.text);return;
   }
   if(a.action=="drag")throw new Exception("请确认拖动方式");
   if(!SetCursorPos(p.x,p.y)||!Inside(p))throw new Exception("无法定位指针");
   if(a.action=="scroll"){mouse_event(2048,0,0,a.text=="up"?360:-360,UIntPtr.Zero);return;}
   if(a.action!="right"&&a.action!="click"&&a.action!="double")throw new Exception("未知操作");
   for(int i=0;i<(a.action=="double"?2:1);i++){
     if(!Inside(p))throw new Exception("窗口焦点变化");
     mouse_event(a.action=="right"?8u:2u,0,0,0,UIntPtr.Zero);
     mouse_event(a.action=="right"?16u:4u,0,0,0,UIntPtr.Zero);
   }
 }
}
