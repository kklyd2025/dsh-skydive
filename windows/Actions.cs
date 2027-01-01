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
 // These are elapsed input intervals, independent of wall clock changes.
 static readonly System.Diagnostics.Stopwatch inputClock=System.Diagnostics.Stopwatch.StartNew();
 struct InputInterval {
   long until;
   internal void Start(long now,int milliseconds){until=now+milliseconds;}
   internal bool Active(long now){return now<until;}
 }
 static InputInterval still,grace,escapePair;
 static bool confirmingWrite;
 static int pointerExcursions,nonMotionInputs;
 static bool Movement(POINT from,POINT to){return from.x!=to.x||from.y!=to.y;}
 static bool BeyondJitter(POINT from,POINT to){
   long dx=(long)from.x-to.x,dy=(long)from.y-to.y;
   return Math.Abs(dx)>6||Math.Abs(dy)>6||dx*dx+dy*dy>36;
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
 // Once public documents have been dispatched, unrelated desktop input
 // can revoke all follow-up actions without discarding the pending answer.
 static bool KeepFrozenAnswer(){
   var read=modelRead;
   // The post-navigation permit has no selectable links. Its only
   // input is the original text already dispatched to the reader.
   bool original=read!=null&&read.boundOriginal&&read.evidenceOnly&&read.confirmedLinks==null;
   if(read==null||(!original&&(read.confirmedLinks==null||read.confirmedLinks.Length==0))||!read.DocumentOnly()||
      !read.Current()||!read.Valid(false)||!busy||paused||HostStopPending||pinned||
      pending!=null||requestedWindows==null||modelView==null||steps.Count!=0||confirmingWrite||
      activeLookup.continueTask||modelRead!=read)return false;
   if(!read.displayOnly)HandoffTrace.Mark("source-display-only");
   read.displayOnly=true;
   return true;
 }
 static void SampleInput(){
   uint stamp=LastInput();
   if(stamp==baseline)return;
   POINT pos;
   if(!GetCursorPos(out pos)||MousePressed()){
     nonMotionInputs++;
     if(KeepFrozenAnswer()||RecordLaunchTakeover("pointer")){baseline=stamp;return;}
     Pause("检测到鼠标操作");return;
   }
   bool motion=SamePixelMotion(pos,stamp);
   if(!motion)nonMotionInputs++;
   if(Movement(previous,pos)||motion){
     if(BeyondJitter(anchor,pos)){pointerExcursions++;anchor=pos;still.Start(inputClock.ElapsedMilliseconds,450);}
     previous=pos;
   }else if(!grace.Active(inputClock.ElapsedMilliseconds)){
     if(KeepFrozenAnswer()||RecordLaunchTakeover("input")){baseline=stamp;return;}
     if(confirmingWrite){Pause("执行前检测到其他输入");return;}
     if(GetForegroundWindow()!=hwnd&&GetForegroundWindow()!=target&&background==null&&target!=IntPtr.Zero){Pause("当前应用已改变");return;}
     still.Start(inputClock.ElapsedMilliseconds,700);
   }
   baseline=stamp;
 }
 static async System.Threading.Tasks.Task<bool> ReadyForAction(int token){
   while(token==seq&&busy&&!paused){
     if(YieldToSpeech()||PossibleOnset()&&!await WaitForOnset(token))return false;
     SampleInput();
     if(token!=seq||paused)return false;
     if(!still.Active(inputClock.ElapsedMilliseconds)&&!MousePressed())return true;
     await System.Threading.Tasks.Task.Delay(40);
   }
   return false;
 }
 static void Arm(int milliseconds){
   GetCursorPos(out anchor);previous=anchor;
   baseline=LastInput();grace.Start(inputClock.ElapsedMilliseconds,milliseconds);
 }
 static uint LastInput(){var info=new InputInfo{size=8};GetLastInputInfo(ref info);return info.time;}
 static bool escDown;
 static void MonitorInput(){
   if(!bar.IsVisible)return;
   bool down=GetAsyncKeyState(27)<0;
   if(down&&!escDown){
     long now=inputClock.ElapsedMilliseconds;
     bool repeated=escapePair.Active(now);
     escapePair.Start(now,1000);
     if(repeated)Stop();
   }
   escDown=down;
   if(liveObservation!=null)liveObservation.Tick(Environment.TickCount);
   if(busy&&!paused&&(pending==null||!Shown("controls"))){
     SampleInput();
     if(!paused&&selection!=null&&!selection.started&&pending==null&&
        selection.confirmedFront!=IntPtr.Zero&&GetForegroundWindow()!=selection.confirmedFront)
       Pause("前台窗口已切换，未填写");
   }
   if(marker!=null){
     try{if(Bounds(target)!=markedArea||indicated!=null&&!indicated.Active()){indicated=null;ClearMarkers();if(busy)Pause("标记已过期或目标窗口已移动");}}catch{ClearMarkers();}
   }
 }
 static bool IsMark(string s){return s=="point"||s=="circle"||s=="arrow"||s=="note";}
 static Window marker;
 static Rect markedArea;
 static void ClearMarkers(bool keepCursor=false){
   previewContacts=null;previewDisplays=null;previewStart=previewEnd=IntPtr.Zero;
   Panel("systemDrag",false);if(dragPreview!=null){dragPreview.Close();dragPreview=null;}
   ClearOutlines();
   if(!keepCursor){ClearCursor();RestoreBar();}
   if(marker!=null){marker.Close();marker=null;}
 }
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
 static bool NativeAction(Reply a,Item x,Func<bool> valid,Action dispatch=null){
   if(!valid())throw new OperationCanceledException();
   if(x.element==null)return false;
   var c=x.element.Current;
   if(c.IsPassword||!c.IsEnabled||c.IsOffscreen||c.BoundingRectangle!=x.rect||
      (c.Name??"")!=(x.originalName??x.name)||c.ControlType.ProgrammaticName!="ControlType."+x.kind)
     throw new Exception("控件已变化，已停止");
   object pattern;
   if(a.action!="click")return false;
   if(x.element.TryGetCurrentPattern(InvokePattern.Pattern,out pattern)){
     if(!valid())throw new OperationCanceledException();
     if(dispatch!=null)dispatch();
     ((InvokePattern)pattern).Invoke();return true;
   }
   if(x.element.TryGetCurrentPattern(TogglePattern.Pattern,out pattern)){
     if(!valid())throw new OperationCanceledException();
     if(dispatch!=null)dispatch();
     ((TogglePattern)pattern).Toggle();return true;
   }
   if(x.element.TryGetCurrentPattern(SelectionItemPattern.Pattern,out pattern)){
     if(!valid())throw new OperationCanceledException();
     if(dispatch!=null)dispatch();
     ((SelectionItemPattern)pattern).Select();return true;
   }
   return false;
 }
 static bool NeedsSystemPointer(string action,bool hasElement){
   return action=="right"||action=="double"||!hasElement&&(action=="click"||action=="scroll");
 }
 static bool OffersSystemPointer(string action,Item item,bool reference){
   return NeedsSystemPointer(action,item.element!=null)||action=="click"&&!reference&&item.kind!="TabItem";
 }
 static bool PointerConsent(bool manual,bool visible,bool offered,bool selected){
   return manual&&visible&&offered&&selected;
 }
 // A change of position, even by one pixel, cancels ownership. A later
 // button release cannot reclaim ownership after an intervening user input.
 struct PointerTrip {
   internal POINT home,last;
   internal uint stamp;
   internal bool moved;
   internal bool Owns(POINT current,uint input){
     return stamp==input&&!Movement(current,last);
   }
   internal bool CanRestore(POINT current,uint input,bool pressed){
     return moved&&!pressed&&Owns(current,input)&&Movement(home,last);
   }
   internal static PointerTrip Start(uint expected){
     POINT pos;
     if(!GetCursorPos(out pos)||MousePressed()||LastInput()!=expected)throw new OperationCanceledException();
     return new PointerTrip{home=pos,last=pos,stamp=expected};
   }
   internal bool Current(){
     POINT pos;
     return GetCursorPos(out pos)&&Owns(pos,LastInput());
   }
   internal void Sent(){stamp=LastInput();}
   // Publish on the dispatcher only. A cancelled worker can finish
   // releasing its button after a different request has already started.
   internal void Publish(int token,uint expected){
     if(token!=seq||baseline!=expected)throw new OperationCanceledException();
     baseline=stamp;
   }
   internal void Move(POINT p){
     if(!Current())throw new OperationCanceledException();
     if(!SetCursorPos(p.x,p.y))throw new Exception("无法定位系统指针");
     moved=true;last=p;Sent();
     if(!Current()||!Inside(p))throw new OperationCanceledException();
   }
   internal bool Restore(){
     POINT pos;
     if(!moved)return true;
     if(!Movement(home,last))return Current()&&!MousePressed();
     if(!GetCursorPos(out pos)||!CanRestore(pos,LastInput(),MousePressed())||!SetCursorPos(home.x,home.y))return false;
     last=home;Sent();
     return Current()&&!MousePressed();
   }
 }
 // Keep each button-down/up pair indivisible when cancellation arrives.
 // The final transport is injectable so the same mapping can be checked
 // against an in-memory target without calling user32.
 static void EmitPointerInput(Reply a,Func<bool> current,Action<uint,int> sendEvent,Action sent){
   if(a.action!="right"&&a.action!="click"&&a.action!="double"&&a.action!="scroll")throw new Exception("未知操作");
   for(int i=0;i<(a.action=="double"?2:1);i++){
     if(!current())throw new OperationCanceledException();
     if(a.action=="scroll"){sendEvent(2048,a.text=="up"?360:-360);sent();return;}
     sendEvent(a.action=="right"?8u:2u,0);
     sendEvent(a.action=="right"?16u:4u,0);
     sent();
   }
 }
 static async System.Threading.Tasks.Task Perform(Reply a,Item x,bool allowMouse,int token,NavigationCall call){
   string action=a.action,plan=a.text;
   bool key=action=="key";
   if(!key){
     if(!allowMouse)throw new Exception("此操作需使用系统鼠标，请重新预览并勾选本次授权");
     if(action!="right"&&action!="click"&&action!="double"&&action!="scroll")throw new Exception("未知操作");
   }else if(x.element==null||!confirmingWrite||a.goal==null||a.goal.runtime==null)
     throw new Exception("请选中可聚焦控件并确认按键");
   var runtime=key?(int[])a.goal.runtime.Clone():null;
   var p=DragPoint(x.rect);
   var inputStamp=baseline;var handle=target;int process=pid;var area=view.area;
   Func<bool> current=()=>{
     int actual;
     return token==seq&&busy&&!paused&&a.action==action&&a.text==plan&&target==handle&&pid==process&&
       GetWindowThreadProcessId(handle,out actual)!=0&&actual==process&&Bounds(handle)==area&&Inside(p)&&
       (key?confirmingWrite&&KeysReleased(plan):new[]{16,17,18,91,92}.All(k=>GetAsyncKeyState(k)>=0))&&
       !MousePressed()&&dragGate.CurrentCount!=0&&LastInput()==inputStamp&&call.Current();
   };
   uint sentStamp=inputStamp;
   await call.Run(()=>{
     if(!current())throw new OperationCanceledException();
     if(A.FromHandle(handle).Current.ProcessId!=process)throw new Exception("窗口已变化，已停止");
     if(x.element!=null&&(!PlainField(x,process)||!InWindow(x.element,handle)))throw new Exception("控件已变化，已停止");
     if(A.FromPoint(new Point(p.x,p.y)).Current.IsPassword)throw new Exception("不会操作密码框");
     if(key){
       if(!runtime.SequenceEqual(x.element.GetRuntimeId()))throw new Exception("按键目标已变化，请重新确认");
       FocusAndSend(call,plan,current,x.element.SetFocus,()=>{
         var focused=A.FocusedElement;
         return IntPtr.Size==8&&focused!=null&&Automation.Compare(focused,x.element)&&
           focused.Current.ProcessId==process&&!focused.Current.IsPassword&&runtime.SequenceEqual(focused.GetRuntimeId())&&
           PlainField(x,process)&&InWindow(x.element,handle)&&x.element.Current.HasKeyboardFocus;
       },batch=>SendInput((uint)batch.Length,batch,Marshal.SizeOf(typeof(KeyStroke))));
       sentStamp=LastInput();
     }
     return true;
   });
   if(key){
     if(token!=seq||LastInput()!=sentStamp)throw new OperationCanceledException();
     baseline=sentStamp;
     return;
   }
   // Keep pointer ownership and restoration on the dispatcher. No provider
   // calls are needed while the system pointer is away from its origin.
   if(!current())throw new OperationCanceledException();
   var trip=PointerTrip.Start(inputStamp);
   call.Dispatch();
   bool restored;
   try{
     trip.Move(p);
     EmitPointerInput(a,()=>token==seq&&Inside(p)&&!MousePressed()&&trip.Current()&&call.Current(),
       (flags,data)=>mouse_event(flags,0,0,data,UIntPtr.Zero),()=>trip.Sent());
   }finally{restored=trip.Restore();}
   if(!restored||!trip.Current())throw new OperationCanceledException();
   trip.Publish(token,inputStamp);
 }
}
