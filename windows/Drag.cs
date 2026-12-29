using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using A=System.Windows.Automation.AutomationElement;

partial class Dive {
 [DllImport("user32")]static extern bool ScreenToClient(IntPtr h,ref POINT point);
 [DllImport("user32",EntryPoint="MonitorFromPoint",ExactSpelling=true)]static extern IntPtr DragMonitorAt(POINT point,uint flags);
 [DllImport("user32",SetLastError=true)]static extern IntPtr SendMessageTimeout(IntPtr h,uint msg,IntPtr wp,IntPtr lp,uint flags,uint timeout,out UIntPtr result);
 // Use half-open pixel bounds. Casting a negative desktop coordinate
 // toward zero otherwise shifts the point on monitors left of the origin.
 static int DragPixel(double origin,double extent,int fraction){
   double first=Math.Ceiling(origin),last=Math.Ceiling(origin+extent)-1;
   if(!(first<=last&&first>=int.MinValue&&last<=int.MaxValue))
     throw new Exception("没有可用的拖动坐标");
   return (int)Math.Max(first,Math.Min(last,Math.Floor(origin+extent*fraction/1000)));
 }
 static POINT DragPoint(Rect r){return new POINT{x=DragPixel(r.Left,r.Width,500),y=DragPixel(r.Top,r.Height,500)};}
 sealed class NamedDrag {
   internal string from,to,side;
   internal static NamedDrag Parse(string text){
     if(String.IsNullOrEmpty(text)||!text.Contains("拖")||DropRequest(text)||SliderRequest(text).Success)return null;
     const string head=@"\A(?:请)?(?:帮我)?(?:把|将)?\s*";
     if(!Regex.IsMatch(text,head+@"(?:控件|[「『“‘""]).*拖(?:动)?(?:到|至|入)"))return null;
     const string name=@"(?:控件\s*)?("+TransferName+@")";
     var match=Regex.Match(text,head+name+@"\s*拖(?:动)?(?:到|至|入)\s*"+name+@"\s*(?:的(?<side>[上下左右])半部(?:分)?)?\s*[。！]?\z");
     if(!match.Success||text.Length>220||Regex.IsMatch(text,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|不对|不要|停止|取消|暂停|然后|接着|并且|删除|发送|提交|支付|上传|回车")||
        ClauseBreaks(text.TrimEnd('。'),true).Any()||SensitiveField(text))
       throw new FormatException("请单独指定两个非敏感控件，例如把「任务甲」拖到「已完成」");
     var names=new[]{match.Groups[1].Value,match.Groups[2].Value}.Select(s=>TransferLabel(s.Trim())).ToArray();
     if(names.Any(s=>String.IsNullOrWhiteSpace(s)||s.Length>90)||names[0]==names[1])
       throw new FormatException("请指定两个不同的控件名称");
     return new NamedDrag{from=names[0],to=names[1],side=match.Groups["side"].Value};
   }
   internal Item[] Pair(System.Collections.Generic.List<Item> controls){
     if(controls==null)return null;
     var pair=new Item[2];int i=0;
     foreach(var label in new[]{from,to}){
       var hits=controls.Where(x=>(x.originalName??x.name)==label).Take(2).ToArray();
       if(hits.Length!=1||hits[0].name!=label||hits[0].rect.IsEmpty||hits[0].kind=="Window")return null;
       pair[i++]=hits[0];
     }
     return pair;
   }
   internal Reply ResolvePair(View page){
     POINT point;
     return ResolvePair(page,out point);
   }
   POINT Landing(Rect bounds){
     // Split the actual rectangle first. Rounding into a neighbouring
     // half is not an acceptable fallback on narrow or fractional controls.
     switch(side){
       case "上":bounds.Height/=2;break;
       case "下":bounds.Height/=2;bounds.Y+=bounds.Height;break;
       case "左":bounds.Width/=2;break;
       case "右":bounds.Width/=2;bounds.X+=bounds.Width;break;
     }
     return DragPoint(bounds);
   }
   Reply ResolvePair(View page,out POINT point){
     var pair=Pair(page.controls);
     if(pair==null)throw new InvalidOperationException("未找到唯一的拖动起点和终点，请核对控件全名");
     var area=page.area;var start=DragPoint(pair[0].rect);point=Landing(pair[1].rect);
     if(!area.Contains(pair[0].rect)||!area.Contains(pair[1].rect)||!BeyondJitter(start,point))
       throw new InvalidOperationException("拖动起止控件过近或未完整显示");
     return new Reply{action="drag",id=pair[0].id,text=to,message=(String.IsNullOrEmpty(side)?"":"落点在目标的"+side+"半部。")+"仅拖动一次，松开后请核对目标区域",
       end=new[]{(int)Math.Round((point.x-area.X)*1000/area.Width),(int)Math.Round((point.y-area.Y)*1000/area.Height)}};
   }
   // The shared reply format has only thousandths of a window. Validate
   // the round trip, but derive the desktop pixel from local controls.
   internal POINT Endpoint(View page,Reply reply){
     POINT point;
     var local=ResolvePair(page,out point);
     if(reply.fromModel||reply.action!=local.action||reply.id!=local.id||reply.text!=local.text||
        reply.message!=local.message||reply.end==null||!local.end.SequenceEqual(reply.end))
       throw new InvalidOperationException("拖动指令或目标已改变");
     return point;
   }
   internal bool Matches(Item[] pair,DragContact[] contacts,Func<Item,int[]> runtime){
     return pair!=null&&contacts!=null&&contacts.Length==2&&contacts[0].name==from&&contacts[1].name==to&&
       !SameTransferId(contacts[0].runtime,contacts[1].runtime)&&
       Enumerable.Range(0,2).All(i=>contacts[i].Valid()&&contacts[i].bounds==pair[i].rect&&
         SameTransferId(contacts[i].runtime,runtime(pair[i])));
   }
 }
 static POINT DragEnd(Reply a,Rect area){
   if(a.end==null||a.end.Length!=2||a.end.Any(v=>v<0||v>1000))throw new Exception("拖动终点无效");
   return new POINT{x=DragPixel(area.X,area.Width,a.end[0]),y=DragPixel(area.Y,area.Height,a.end[1])};
 }
 const int dragSteps=22;
 static POINT Along(POINT a,POINT b,int i){
   double t=(double)i/dragSteps;t=t*t*(3-2*t);
   return new POINT{x=(int)(a.x+Math.Round(t*((double)b.x-a.x))),y=(int)(a.y+Math.Round(t*((double)b.y-a.y)))};
 }
 // A window may span an unlit gap between staggered monitors. Check the
 // exact signed device pixels we deliver, never the nearest monitor.
 static bool DragPixelVisible(POINT p){return DragMonitorAt(p,0)!=IntPtr.Zero;}
 static bool DragPathVisible(POINT start,POINT end,Func<POINT,bool> visible){
   for(int i=0;i<=dragSteps;i++)if(!visible(Along(start,end,i)))return false;
   return true;
 }
 static int DragDelay(int step,int duration){
   return (step+1)*duration/dragSteps-step*duration/dragSteps;
 }
 // Only coalesce intermediate overlay paints. Every pointer coordinate is
 // still delivered and checked, including the one not drawn. Keep both
 // ends and their neighbours, and never omit two consecutive paints.
 sealed class DragPaintSchedule {
   long due;
   bool omitted;
   internal bool Draw(int step,int duration,long elapsed){
     int slot=DragDelay(step,duration);
     omitted=!omitted&&step>=2&&step<dragSteps-1&&slot>0&&elapsed-due>=slot&&elapsed-due<=3L*slot;
     return !omitted;
   }
   internal int Delay(int step,int duration,long elapsed,long started){
     int slot=DragDelay(step,duration);
     due+=slot;
     // A skipped paint must not turn into two back-to-back messages.
     // Discard the debt after a long stall rather than chasing old frames.
     long earliest=started+(slot+1)/2;
     // The spacing floor applies to this send only. Advancing the paint
     // timeline to that floor on every frame would hide sustained lag.
     if(omitted||elapsed-due>2L*slot)due=Math.Max(due,Math.Max(earliest,elapsed));
     return (int)Math.Max(0,Math.Max(due,earliest)-elapsed);
   }
 }
 static Point DragTip(POINT p,Matrix approved,Matrix current){
   if(!current.HasInverse||current!=approved)throw new OperationCanceledException();
   return current.Transform(new Point(p.x,p.y));
 }
 static Task PostDragFrame(System.Windows.Threading.Dispatcher dispatcher,Action draw,System.Threading.CancellationToken expired,int limit=400){
   int posted=Environment.TickCount;
   return dispatcher.InvokeAsync(()=>{
     expired.ThrowIfCancellationRequested();
     if(unchecked((uint)(Environment.TickCount-posted))>=limit)throw new TimeoutException("光标刷新超时，已停止");
     draw();
   },System.Windows.Threading.DispatcherPriority.Normal,expired).Task;
 }
 static Window dragPreview;
 static bool PreviewEndpoints(POINT start,POINT end,Point shownStart,Point shownEnd){
   return !Movement(start,CursorPixel(shownStart))&&!Movement(end,CursorPixel(shownEnd));
 }
 static bool PreviewGeometry(POINT from,POINT to,Point lineStart,Point lineEnd,Point white,Point blue){
   return PreviewEndpoints(from,to,lineStart,lineEnd)&&PreviewEndpoints(from,to,white,blue);
 }
 static bool DragPreviewCurrent(bool preparing=false){
   try{
     if(dragPreview==null||!dragPreview.IsVisible||!preparing&&dragPreview.Opacity<=0||
        previewContacts==null||previewContacts.Length!=2)return false;
     var canvas=dragPreview.Content as Canvas;
     if(canvas==null||canvas.Children.Count!=3)return false;
     var line=canvas.Children[0] as Line;
     var white=canvas.Children[1] as Ellipse;var blue=canvas.Children[2] as Ellipse;
     if(line==null||!line.IsVisible||line.Opacity<=0||white==null||blue==null||
        !white.IsVisible||!blue.IsVisible||white.Opacity<=0||blue.Opacity<=0||
        white.Fill!=Brushes.White||blue.Fill!=line.Stroke||blue.Fill==null||
        white.RenderSize!=new Size(18,18)||blue.RenderSize!=white.RenderSize)return false;
     var a=new Point(line.X1,line.Y1);var b=new Point(line.X2,line.Y2);
     var area=new Rect(canvas.RenderSize);
     var center=new Point(9,9);
     return MarkerFits(area,a)&&MarkerFits(area,b)&&PreviewGeometry(previewContacts[0].point,previewContacts[1].point,
       line.PointToScreen(a),line.PointToScreen(b),white.PointToScreen(center),blue.PointToScreen(center));
   }catch(InvalidOperationException){return false;}
    catch(OperationCanceledException){return false;}
 }
 static bool MarkerFits(Rect canvas,Point center){
   return canvas.Contains(new Rect(center.X-9,center.Y-9,18,18));
 }
 static IntPtr previewStart,previewEnd;
 // A window handle alone does not identify a control inside a WPF window.
 // Keep only the two approved contacts, never their UI Automation objects.
 sealed class DragContact {
   public POINT point;
   public int[] runtime;
   public int process,kind;
   public Rect bounds;
   public string name;
   public bool Valid(){
     return runtime!=null&&runtime.Length>0&&!SensitiveField(name)&&
       point.x>=bounds.Left&&point.x<bounds.Right&&point.y>=bounds.Top&&point.y<bounds.Bottom;
   }
   public bool Matches(DragContact other){
     return other!=null&&Valid()&&other.Valid()&&
       runtime.SequenceEqual(other.runtime)&&process==other.process&&kind==other.kind&&
       bounds==other.bounds&&name==other.name&&!Movement(point,other.point);
   }
 }
 static DragContact[] previewContacts;
 static DragContact ReadContact(POINT point,int process,Func<bool> live){
   if(!live())return null;
   var element=A.FromPoint(new Point(point.x,point.y));
   if(!live())return null;
   var info=element.Current;
   if(info.ProcessId!=process||!live()||info.IsPassword||!live()||!info.IsEnabled||!live()||info.IsOffscreen||!live())return null;
   var name=info.Name??"";
   if(!live())return null;
   var bounds=info.BoundingRectangle;
   if(!live())return null;
   var id=element.GetRuntimeId();
   if(!live())return null;
   var contact=new DragContact{point=point,runtime=id,process=process,kind=info.ControlType.Id,bounds=bounds,name=name};
   return live()&&contact.Valid()?contact:null;
 }
 static bool MatchingContacts(DragContact[] approved,DragContact[] current){
   return approved!=null&&current!=null&&approved.Length==2&&current.Length==2&&
     approved[0]!=null&&approved[1]!=null&&approved[0].Matches(current[0])&&approved[1].Matches(current[1]);
 }
 // A dispatcher round trip may outlive a hovered control without changing
 // its HWND. Re-read the exact approved pixels after the cursor check.
 // Once the receiver holds the button the source is allowed to move.
 static bool RecheckDragContacts(DragContact[] approved,bool dropping,Func<bool> live,Func<POINT,DragContact> read){
   if(approved==null||approved.Length!=2)return false;
   for(int i=dropping?1:0;i<2;i++){
     var expected=approved[i];
     if(expected==null||!expected.Valid()||!live())return false;
     var contact=read(expected.point);
     if(!live()||!expected.Matches(contact))return false;
   }
   return true;
 }
 static async Task<bool> RecheckAfterTip(DragContact[] approved,bool dropping,Func<Task<bool>> tip,
     Func<bool> current,Func<POINT,Func<bool>,DragContact> read,CancellationToken stop){
   if(stop.IsCancellationRequested||!current()||!await tip().ConfigureAwait(false)||
      stop.IsCancellationRequested||!current())return false;
   var confirmed=await ReadDragProvider<object>(live=>{
     Func<bool> valid=()=>live()&&current()&&live();
     return RecheckDragContacts(approved,dropping,valid,p=>read(p,live))?new object():null;
   },300,stop).ConfigureAwait(false);
   return confirmed!=null&&!stop.IsCancellationRequested&&current();
 }
 static readonly System.Threading.SemaphoreSlim dragRead=new System.Threading.SemaphoreSlim(1,1);
 sealed class DragInspection {
   public DragContact[] contacts;
   public TransformPattern mover;
   public int[] moverId;
 }
 static Task<DragInspection> InspectDrag(POINT start,POINT end,int process,Item item=null,bool movable=false,CancellationToken stop=default(CancellationToken),NamedDrag named=null,IntPtr root=default(IntPtr)){
   return ReadDragProvider(live=>{
     var inspection=new DragInspection();
     if(item!=null&&item.element!=null){
       if(!PlainField(item,process)||!live())return null;
       object pattern;
       if(movable&&item.kind!="Window"&&item.element.TryGetCurrentPattern(TransformPattern.Pattern,out pattern)&&
          live()&&((TransformPattern)pattern).Current.CanMove){
         if(!live())return null;
         inspection.mover=(TransformPattern)pattern;
         inspection.moverId=item.element.GetRuntimeId();
         if(inspection.moverId==null||inspection.moverId.Length==0)return null;
       }
     }
     var found=ReadEndpoints(inspection,start,end,live,p=>ReadContact(p,process,live));
     if(found!=null&&named!=null){
       if(!live())return null;
       var pair=named.Pair(Scan(root,process,requireComplete:true));
       if(!live()||!named.Matches(pair,found.contacts,x=>live()?x.element.GetRuntimeId():null)||!live())return null;
     }
     return found;
   },stop:stop);
 }
 static DragInspection ReadEndpoints(DragInspection inspection,POINT start,POINT end,Func<bool> live,Func<POINT,DragContact> read){
   if(!live())return null;
   var from=read(start);
   if(from==null||!live())return null;
   var to=read(end);
   if(to==null||!live())return null;
   inspection.contacts=new[]{from,to};
   return inspection;
 }
 static Task<T> ReadDragProvider<T>(Func<T> inspect,int timeoutMs=1800,CancellationToken stop=default(CancellationToken)) where T:class{
   return ReadDragProvider<T>(live=>inspect(),timeoutMs,stop);
 }
 static async Task<T> ReadDragProvider<T>(Func<Func<bool>,T> inspect,int timeoutMs=1800,CancellationToken stop=default(CancellationToken)) where T:class{
   // Do not block stop/pause on a slow provider, or pile up retries.
   stop.ThrowIfCancellationRequested();
   if(timeoutMs<=0||!dragRead.Wait(0))return null;
   var elapsed=System.Diagnostics.Stopwatch.StartNew();
   // The caller's timeout cannot interrupt a native call. Recheck the
   // same deadline before starting each subsequent provider query.
   int expired=0;
   Func<bool> live=()=>Volatile.Read(ref expired)==0&&!stop.IsCancellationRequested&&elapsed.ElapsedMilliseconds<timeoutMs;
   var read=Task.Run(()=>{
     try{return live()?inspect(live):null;}
     catch(Exception){return null;}
     finally{dragRead.Release();}
   });
   using(var timeout=stop.CanBeCanceled?CancellationTokenSource.CreateLinkedTokenSource(stop):new CancellationTokenSource()){
     var first=await Task.WhenAny(read,Task.Delay(timeoutMs,timeout.Token)).ConfigureAwait(false);
     if(first!=read)Volatile.Write(ref expired,1);
     timeout.Cancel();
     stop.ThrowIfCancellationRequested();
     if(first!=read)return null;
     var result=await read.ConfigureAwait(false);
     return live()?result:null;
   }
 }
 static Func<bool> BindDragApproval(Reply reply,Item item,PageRead scope,string prompt){
   var check=BindControlApproval(reply,prompt);
   var overlay=dragPreview;var contacts=previewContacts;var layout=previewDisplays;
   var from=previewStart;var to=previewEnd;
   var area=view.area;var rect=item.rect;
   var end=reply.end.ToArray();var box=reply.box==null?null:reply.box.ToArray();
   string command=task,message=reply.message;
   return ()=>check()&&scope.Valid()&&task==command&&reply.message==message&&
     overlay==dragPreview&&contacts==previewContacts&&layout==previewDisplays&&from==previewStart&&to==previewEnd&&
     view.area==area&&item.rect==rect&&reply.end!=null&&end.SequenceEqual(reply.end)&&
     (box==null?reply.box==null:reply.box!=null&&box.SequenceEqual(reply.box))&&
     (reply.id<0||reply.id<view.controls.Count&&view.controls[reply.id]==item)&&
     Shown("systemDrag")&&Object.Equals(Btn("approve").Content,"确认执行");
 }
 static async Task<bool> PreviewDrag(Reply reply,Item item,int token){
   ClearMarkers();
   var scope=new PageRead();var original=view;var prompt=status.Text;
   var named=NamedDrag.Parse(CurrentTask());
   var start=DragPoint(item.rect);var end=named==null?DragEnd(reply,view.area):named.Endpoint(view,reply);
   if(!view.area.Contains(start.x,start.y)||!BeyondJitter(start,end))throw new Exception("请指定窗口内不同的拖动起点和终点");
   var layout=DragDisplays.Capture(start,end);
   if(layout==null||!DragPathVisible(start,end,DragPixelVisible))throw new Exception("拖动路径经过屏幕外的区域，请调整窗口位置");
   // The preview is sized in device pixels but its dots are 18 DIPs.
   // Leave room on a higher-DPI screen than the controller's own screen.
   var path=new Rect(new Point(start.x,start.y),new Point(end.x,end.y));path.Inflate(48,48);
   AvoidTarget(path);
   var source=WindowFromPoint(start);var destination=WindowFromPoint(end);
   var root=target;int process=pid;
   if(!SameClient(source,root,process)||!SameClient(destination,root,process))
     throw new Exception("请先让拖动的起点和终点完整可见");
   DragInspection inspection;
   try{inspection=await ReadMotion(token,stop=>InspectDrag(start,end,process,item,stop:stop,named:named,root:root));}
   catch(OperationCanceledException){
     if(seq==token&&busy&&!paused)Pause("拖动预览已暂停，请重新核对目标");
     return false;
   }
   if(seq!=token||!busy||paused)return false;
   if(inspection==null||!scope.Valid()||view!=original||status.Text!=prompt||
      target!=root||pid!=process||Bounds(root)!=view.area||
      WindowFromPoint(start)!=source||WindowFromPoint(end)!=destination)
     throw new Exception("无法核对拖动起点或终点，请重新指定");
   if(!layout.Current(start,end))throw new Exception("显示器布局已变化，请重新指定拖动目标");
   previewStart=source;previewEnd=destination;previewContacts=inspection.contacts;previewDisplays=layout;
   var matrix=PresentationSource.FromVisual(bar).CompositionTarget.TransformFromDevice;
   var box=Rect.Transform(path,matrix);
   var canvas=new Canvas();var blue=new SolidColorBrush(Color.FromRgb(82,160,248));
   var w=dragPreview=new Window{WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,
     Content=canvas,ShowActivated=false,ShowInTaskbar=false,Topmost=true,ResizeMode=ResizeMode.NoResize,Opacity=0,
     Left=box.Left,Top=box.Top,Width=box.Width,Height=box.Height};
   PassThrough(w);w.Show();
   // The overlay can be on a different monitor from the bar. Resolve
   // both markers in the actual canvas after its native window exists.
   var handle=new System.Windows.Interop.WindowInteropHelper(w).Handle;
   if(!SetWindowPos(handle,IntPtr.Zero,(int)path.Left,(int)path.Top,(int)path.Width,(int)path.Height,0x214))
     throw new Exception("无法对齐拖动预览");
   w.UpdateLayout();
   var p=canvas.PointFromScreen(DesktopPoint(start));
   var q=canvas.PointFromScreen(DesktopPoint(end));
   canvas.Children.Add(new Line{X1=p.X,Y1=p.Y,X2=q.X,Y2=q.Y,Stroke=blue,StrokeThickness=2.4,StrokeDashArray=new DoubleCollection{3,2}});
   foreach(var v in new[]{p,q}){
     var dot=new Ellipse{Width=18,Height=18,StrokeThickness=3,Stroke=blue,Fill=v==p?Brushes.White:blue};
     Canvas.SetLeft(dot,v.X-9);Canvas.SetTop(dot,v.Y-9);canvas.Children.Add(dot);
   }
   w.UpdateLayout();
   if(token!=seq||!busy||paused)return false;
   if(dragPreview!=w||!scope.Valid()||view!=original||status.Text!=prompt||!DragPreviewCurrent(true))
     throw new Exception("无法核对拖动预览位置，请重新指定");
   w.BeginAnimation(UIElement.OpacityProperty,Ease(0,1,130));
   ((CheckBox)bar.FindName("systemDrag")).IsChecked=false;Panel("systemDrag",true);
   reply.validControl=BindDragApproval(reply,item,scope,prompt);
   return true;
 }
 static bool SameClientOwner(IntPtr h,IntPtr root,int process){
   int p;
   return h!=IntPtr.Zero&&GetAncestor(h,2)==root&&GetWindowThreadProcessId(h,out p)!=0&&p==process;
 }
 static bool SameClient(IntPtr h,IntPtr root,int process){
   return SameClientOwner(h,root,process)&&IsWindowVisible(h)&&IsWindowEnabled(h);
 }
 static IntPtr ClientPoint(IntPtr h,POINT point){
   Box b;
   if(!ScreenToClient(h,ref point)||!GetClientRect(h,out b)||point.x<0||point.y<0||
      point.x>=b.right||point.y>=b.bottom||point.x>32767||point.y>32767)
     throw new Exception("拖动超出控件范围");
   return new IntPtr(unchecked((int)((uint)point.x|((uint)point.y<<16))));
 }
 static bool PointerMessage(IntPtr h,uint msg,int pressed,IntPtr coord){
   UIntPtr result;
   return SendMessageTimeout(h,msg,new IntPtr(pressed),coord,0x23,600,out result)!=IntPtr.Zero;
 }
 // All potentially blocking messages, including cancel and button-up, run
 // on a worker. Only the independent cursor animation goes to the UI thread.
 static async Task RefreshDrag(POINT p,Func<POINT,CancellationToken,Task> display,DragClock wait){
     // A stalled dispatcher must not keep the button down indefinitely.
     wait.Check();
     var elapsed=System.Diagnostics.Stopwatch.StartNew();
     // Revoke a queued or in-progress frame at stop, even when display
     // has not returned its task yet and the worker cannot observe it.
     using(var timeout=wait.Deadline()){
       try{
         wait.Check();
         var frame=display(p,timeout.Token);
         if(!frame.IsCompleted){
           int remaining=400-(int)Math.Min(400L,elapsed.ElapsedMilliseconds);
           if(remaining==0||await wait.Race(frame,Task.Delay(remaining,timeout.Token)).ConfigureAwait(false)!=frame){
             ObserveLateProvider(frame);
             wait.Check();
             throw new TimeoutException("光标刷新超时，已取消拖动，请核对应用");
           }
         }
         await frame.ConfigureAwait(false);
         wait.Check();
         if(elapsed.ElapsedMilliseconds>=400)
           throw new TimeoutException("光标刷新超时，已取消拖动，请核对应用");
       }finally{timeout.Cancel();}
     }
 }
 sealed class ClientDrag {
   public Func<bool> owns;
   public Func<POINT,bool> ready;
   public Func<bool,CancellationToken,Task<bool>> verify;
   public Func<POINT,IntPtr> coordinate;
   public Func<uint,int,IntPtr,bool> send;
   public Func<POINT,System.Threading.CancellationToken,Task> display;
   bool AtClientPoint(POINT p,IntPtr expected,DragClock wait){
     wait.Check();
     if(coordinate(p)!=expected)return false;
     wait.Check();
     if(!ready(p))return false;
     // A child can scroll or move while the root and HWND checks pass.
     // Validate the packed client coordinate again before dispatch.
     wait.Check();
     return coordinate(p)==expected;
   }
   public Task Run(POINT start,POINT end,int duration,CancellationToken stop=default(CancellationToken)){
     return Task.Run(async ()=>{
      using(var wait=new DragClock(duration,stop)){
       var path=new IntPtr[dragSteps+1];
       var clock=System.Diagnostics.Stopwatch.StartNew();
       for(int i=0;i<=dragSteps;i++){
         wait.Check();
         if(clock.ElapsedMilliseconds>=2400)throw new TimeoutException("拖动路径核对超时，未按下");
         var p=Along(start,end,i);
         if(!ready(p))throw new OperationCanceledException();
         wait.Check();
         path[i]=coordinate(p);
       }
       if(!await wait.Contact(verify,false,2400-(int)Math.Min(2400L,clock.ElapsedMilliseconds)).ConfigureAwait(false))
         throw new OperationCanceledException();
       if(clock.ElapsedMilliseconds>=2400)throw new TimeoutException("拖动起点核对超时，未按下");
       bool down=false,complete=false;
       IntPtr last=IntPtr.Zero;
       clock.Restart();
       var paint=new DragPaintSchedule();
       try{
         for(int i=0;i<=dragSteps;i++){
           var p=Along(start,end,i);
           if(!AtClientPoint(p,path[i],wait))throw new OperationCanceledException();
           wait.Check();
           CheckDuration(clock.ElapsedMilliseconds,duration);
           long started=clock.ElapsedMilliseconds;
           last=path[i];down=true;
           if(!send(i==0?0x201u:0x200u,1,last))
             throw new Exception("控件没有响应，请核对应用 ("+Marshal.GetLastWin32Error()+")");
           wait.Check();
           CheckDuration(clock.ElapsedMilliseconds,duration);
           if(!ready(p))throw new OperationCanceledException();
           // Stop may arrive inside the receiver lookup. Go directly to
           // cancellation and release without another coordinate query.
           wait.Check();
           if(coordinate(p)!=last)throw new OperationCanceledException();
           CheckDuration(clock.ElapsedMilliseconds,duration);
           wait.Check();
           if(paint.Draw(i,duration,clock.ElapsedMilliseconds))
             await RefreshDrag(p,display,wait).ConfigureAwait(false);
           if(i<dragSteps){
             int delay=paint.Delay(i,duration,clock.ElapsedMilliseconds,started);
             wait.Wait(delay);
           }
         }
         // The last move can block while the app repositions its child
         // control, disables it, or the user stops the operation.
         if(!AtClientPoint(end,last,wait))throw new OperationCanceledException();
         CheckDuration(clock.ElapsedMilliseconds,duration);
         if(!await wait.Contact(verify,true,duration+1200-(int)clock.ElapsedMilliseconds).ConfigureAwait(false)||
            !owns()||!AtClientPoint(end,last,wait))throw new OperationCanceledException();
         CheckDuration(clock.ElapsedMilliseconds,duration);
         wait.Check();complete=true;
       }finally{
         if(down){
           if(!owns()){
             if(complete)throw new OperationCanceledException();
           }else if(!complete){
             CancelHeld(last);
           }else{
             // Ownership lookup can yield to a window move or takeover.
             // Even an exception during this last check must release once.
             bool commit=false;
             try{
               commit=!stop.IsCancellationRequested&&AtClientPoint(end,last,wait)&&
                 !stop.IsCancellationRequested&&clock.ElapsedMilliseconds<=duration+1200L;
             }finally{
               if(!commit&&owns())CancelHeld(last);
             }
             if(!commit){
               wait.Check();
               CheckDuration(clock.ElapsedMilliseconds,duration);
               throw new OperationCanceledException();
             }
             if(!send(0x202,0,last))throw new Exception("未确认松开，请检查应用");
             wait.Check();
             CheckDuration(clock.ElapsedMilliseconds,duration);
             if(!owns()||!AtClientPoint(end,last,wait))throw new OperationCanceledException();
             wait.Check();
             CheckDuration(clock.ElapsedMilliseconds,duration);
           }
         }
       }
      }
     });
   }
   void CancelHeld(IntPtr last){
     bool cancelled=false,released=true;
     Exception failure=null;
     try{cancelled=send(0x1F,0,IntPtr.Zero);}
     catch(Exception error){failure=error;}
     finally{
       // A failed cancel still needs one release attempt on the same
       // receiver. Never retry an ambiguous send or hide a failed up.
       try{if(owns())released=send(0x202,0,last);}
       catch(Exception error){
         released=false;
         failure=failure==null?error:new AggregateException(failure,error);
       }
     }
     if(!cancelled&&!released)throw new InvalidOperationException("未确认取消拖动，也未确认松开，请核对应用中的落点",failure);
     if(!cancelled)throw new InvalidOperationException("未确认取消拖动，请核对应用中的落点",failure);
     if(!released)throw new InvalidOperationException("未确认松开，请核对应用中的落点",failure);
   }
   internal static void CheckDuration(long elapsed,int duration){
     if(elapsed>duration+1200L)throw new TimeoutException("拖动响应超时，已取消，请核对应用");
   }
 }
 // Keep the release path off the dispatcher. Once down, a failed check
 // still needs button-up, but must never report success or replay a move.
 sealed class SystemDrag {
   public Func<POINT,bool> ready;
   public Func<bool,bool> current;
   public Func<bool,CancellationToken,Task<bool>> verify;
   public Action<POINT> move;
   public Action press,release,sent,restore;
   public Func<POINT,System.Threading.CancellationToken,Task> display;
   public Task Run(POINT start,POINT end,int duration,CancellationToken stop=default(CancellationToken)){
     return Task.Run(async ()=>{
      using(var wait=new DragClock(duration,stop)){
       bool down=false,retained=true,complete=false;
       var paint=new DragPaintSchedule();
       var clock=System.Diagnostics.Stopwatch.StartNew();
       Action<POINT> check=p=>{
         wait.Check();
         if(!ready(p))throw new OperationCanceledException();
         wait.Check();
         ClientDrag.CheckDuration(clock.ElapsedMilliseconds,duration);
         if(!current(down)){retained=false;throw new OperationCanceledException();}
         ClientDrag.CheckDuration(clock.ElapsedMilliseconds,duration);
         wait.Check();
       };
       try{
         for(int i=0;i<=dragSteps;i++){
           long started=clock.ElapsedMilliseconds;
           var q=Along(start,end,i);
           check(q);move(q);check(q);
           if(i==0){
             // Hover can replace a control inside the same HWND.
             if(!await wait.Contact(verify,false,duration+1200-(int)clock.ElapsedMilliseconds).ConfigureAwait(false))
               throw new OperationCanceledException();
             check(start);
             press();down=true;sent();
             clock.Restart();started=0;
           }
           if(paint.Draw(i,duration,clock.ElapsedMilliseconds))
             await RefreshDrag(q,display,wait).ConfigureAwait(false);
           check(q);
           if(i<dragSteps){
             int delay=paint.Delay(i,duration,clock.ElapsedMilliseconds,started);
             wait.Wait(delay);
           }
         }
         if(!await wait.Contact(verify,true,duration+1200-(int)clock.ElapsedMilliseconds).ConfigureAwait(false))throw new OperationCanceledException();
         check(end);complete=true;
       }finally{
         // Do not reclaim the pointer if a user took over even briefly.
         // A failed ownership query must not strand our button either.
         try{retained=retained&&!stop.IsCancellationRequested&&current(down);}
         finally{if(down)release();}
         if(retained&&!stop.IsCancellationRequested){
           if(down)sent();
           retained=!stop.IsCancellationRequested&&current(false);
           if(retained&&complete)
             retained=!stop.IsCancellationRequested&&ready(end)&&!stop.IsCancellationRequested&&current(false);
           if(retained&&!stop.IsCancellationRequested){
             // Release is mandatory. Restoring an old pointer position
             // after a stalled release or ownership check is not.
             ClientDrag.CheckDuration(clock.ElapsedMilliseconds,duration);
             restore();
           }
           if(complete&&retained&&!stop.IsCancellationRequested)retained=current(false);
         }
       }
       if(!retained||stop.IsCancellationRequested)throw new OperationCanceledException();
       ClientDrag.CheckDuration(clock.ElapsedMilliseconds,duration);
      }
     });
   }
 }
 static readonly System.Threading.SemaphoreSlim dragGate=new System.Threading.SemaphoreSlim(1,1);
 // Only the exclusive owner publishes a provider call. On timeout the
 // caller can finish, but the same gate stays closed until that call exits.
 static Task unfinishedDragWrite;
 static async Task ReleaseAfterWrite(Task work){
   try{await work.ConfigureAwait(false);}
   catch(Exception){}
   finally{dragGate.Release();}
 }
 static async Task<bool> Drag(Reply reply,Item item,int token,bool system,IntPtr origin,IntPtr destination,DragContact[] approved,CursorTravel approach,PageRead scope,DragDisplays layout){
   if(!confirmingWrite)throw new Exception("拖动需要确认");
   bool located=false;
   try{
     await ExclusiveDrag(async ()=>{located=await PerformDrag(reply,item,token,system,origin,destination,approved,approach,scope,layout);});
   }finally{if(travel==approach)RetireFlight();}
   return located;
 }
 static void FinishDragResult(int token,bool located){
   if(token!=seq||!busy||paused)return;
   RetireMotion(token);
   string result=located?"已核对控件新位置":"已发送拖动操作，请核对应用中的落点";
   if(!located&&leg+1<route.Length){End(result+"，已停止后续步骤",verifyResult:true);return;}
   if(leg<route.Length){FinishLeg(result,verifyResult:!located);return;}
   End(result,verifyResult:!located);
 }
 static async Task ExclusiveDrag(Func<Task> run){
   if(!dragGate.Wait(0))throw new Exception("上次拖动仍在结束，请稍后重试");
   try{await run().ConfigureAwait(false);}
   finally{
     var work=unfinishedDragWrite;unfinishedDragWrite=null;
     if(work==null)dragGate.Release();
     else ObserveLateProvider(ReleaseAfterWrite(work));
   }
 }
 static Task MoveDragTarget(Func<bool> valid,Action move){
   // A provider may block in Move. Keep the drag gate held until it returns,
   // even if the user has already stopped the task. Never replay the call.
   return Task.Run(()=>{
     if(!valid())throw new OperationCanceledException();
     move();
   });
 }
 static async Task BoundedDragWrite(Func<bool> current,Action<Func<bool>> write,CancellationToken stop,int timeoutMs=1800){
   stop.ThrowIfCancellationRequested();
   var elapsed=System.Diagnostics.Stopwatch.StartNew();
   int expired=0;
   Func<bool> live=()=>Volatile.Read(ref expired)==0&&!stop.IsCancellationRequested&&elapsed.ElapsedMilliseconds<timeoutMs;
   Func<bool> valid=()=>live()&&current()&&live();
   using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop)){
     var timer=Task.Delay(timeoutMs,deadline.Token);
     var work=MoveDragTarget(valid,()=>write(valid));
     try{
       if(await Task.WhenAny(work,timer).ConfigureAwait(false)!=work){
         Volatile.Write(ref expired,1);
         unfinishedDragWrite=work;
         stop.ThrowIfCancellationRequested();
         throw new TimeoutException("应用响应超时，操作可能已发出，请核对结果。未重复执行。");
       }
       try{await work.ConfigureAwait(false);}
       catch(OperationCanceledException){
         if(!stop.IsCancellationRequested&&!live())throw new TimeoutException("控件核对超时，已停止操作");
         throw;
       }
       stop.ThrowIfCancellationRequested();
       if(!live())throw new TimeoutException("应用响应超时，请核对结果。未重复执行。");
     }finally{deadline.Cancel();}
   }
 }
 static Rect MoveBounds(Rect initial,POINT start,POINT end,Rect area){
   var moved=new Rect(initial.Left+((double)end.x-start.x),initial.Top+((double)end.y-start.y),initial.Width,initial.Height);
   if(!area.Contains(moved))throw new Exception("移动后控件超出窗口，请重新指定落点");
   return moved;
 }
 static bool MoveMatches(Rect expected,Rect actual){
   return !expected.IsEmpty&&!actual.IsEmpty&&Math.Abs(expected.Left-actual.Left)<=1&&
     Math.Abs(expected.Top-actual.Top)<=1&&Math.Abs(expected.Right-actual.Right)<=1&&Math.Abs(expected.Bottom-actual.Bottom)<=1;
 }
 enum MoveRead {Unexpected,Original,Arrived}
 static MoveRead MovePosition(Rect initial,Rect expected,Rect actual){
   if(MoveMatches(expected,actual))return MoveRead.Arrived;
   return actual==initial?MoveRead.Original:MoveRead.Unexpected;
 }
 static Task VerifyMove(Func<bool> current,Func<bool> ready,Action move,Func<Func<bool>,MoveRead> readback,CancellationToken stop){
   return VerifyMove(current,live=>ready(),move,readback,stop);
 }
 static async Task VerifyMove(Func<bool> current,Func<Func<bool>,bool> ready,Action move,Func<Func<bool>,MoveRead> readback,CancellationToken stop){
   await BoundedDragWrite(current,valid=>{
     if(!ready(valid)||!valid())throw new OperationCanceledException();
     // A provider can move the element before throwing. Only read back.
     try{move();}catch(Exception){}
   },stop);
   stop.ThrowIfCancellationRequested();
   // Some providers expose the original rectangle until their next
   // layout pass. Poll only that exact rectangle under one read deadline.
   // A different position or identity ends the operation immediately.
   var verified=await ReadDragProvider<object>(live=>{
     for(int delay=40;live()&&current()&&live();delay*=2){
       var result=readback(live);
       if(!live()||!current()||!live())return null;
       if(result==MoveRead.Arrived)return new object();
       if(result!=MoveRead.Original||delay>160||stop.WaitHandle.WaitOne(delay))return null;
     }
     return null;
   },1800,stop);
   stop.ThrowIfCancellationRequested();
   if(verified==null)throw new Exception("移动请求已发出，无法核对控件新位置，请检查应用");
 }
 static async Task<bool> PerformDrag(Reply reply,Item item,int token,bool system,IntPtr origin,IntPtr destination,DragContact[] approved,CursorTravel approach,PageRead scope,DragDisplays layout){
   var focus=GetForegroundWindow();
   var root=target;var process=pid;var area=view.area;
   Func<POINT,bool> visible=p=>DragPixelVisible(p)&&(system?Inside(p):
     focus!=IntPtr.Zero&&GetForegroundWindow()==focus&&WindowFromPoint(p)==origin&&SameClient(origin,root,process));
   var named=NamedDrag.Parse(CurrentTask());
   var start=DragPoint(item.rect);var end=named==null?DragEnd(reply,area):named.Endpoint(view,reply);
   if(layout==null||!layout.Current(start,end)||approved==null||approved.Length!=2||approved[0]==null||approved[1]==null||
      Movement(start,approved[0].point)||Movement(end,approved[1].point))throw new OperationCanceledException();
   var client=WindowFromPoint(start);
   if(client!=origin||WindowFromPoint(end)!=destination||!SameClient(destination,root,process)||!SameClient(client,root,process)||!BeyondJitter(start,end))throw new Exception("起点已变化或被遮挡");
   var stamp=baseline;
   var current=await ReadMotion(token,stop=>InspectDrag(start,end,process,item,!system&&named==null,stop,named,root));
   if(!scope.Valid()||!CanCommit(token)||!busy||paused||root!=target||pid!=process||LastInput()!=stamp||MousePressed()||
      GetForegroundWindow()!=focus||Bounds(root)!=area||!PreviewArrived(approach,item.rect))throw new OperationCanceledException();
   if(current==null||!MatchingContacts(approved,current.contacts)||WindowFromPoint(start)!=origin||WindowFromPoint(end)!=destination)
     throw new Exception("拖动控件已改变或无法核对，请重新确认");
   if(!layout.Current(start,end)||!DragPathVisible(start,end,visible))throw new Exception("拖动路径被遮挡、显示器变化或超出窗口");
   if(current.mover!=null){
     int flight=ActionFlight;
     var expected=MoveBounds(item.rect,start,end,area);
     var identity=current.moverId;
     var point=new Rect(end.x,end.y,0,0);
     Fly(point,flight:flight);
     var movingCursor=travel;
     await movingCursor.WaitForArrival();
     if(token!=seq||!busy||paused)throw new OperationCanceledException();
     RequireArrival(movingCursor,end);
     current=await ReadMotion(token,stop=>InspectDrag(start,end,process,item,true,stop));
     if(token!=seq||!busy||paused||current==null||current.mover==null||!identity.SequenceEqual(current.moverId)||
        !MatchingContacts(approved,current.contacts))
       throw new OperationCanceledException();
     var landed=BindLanding(movingCursor,end);
     Func<bool> validMove=()=>scope.Current()&&token==seq&&busy&&!paused&&root==target&&pid==process&&
       GetForegroundWindow()==focus&&Bounds(root)==area&&!MousePressed()&&LastInput()==stamp&&layout.Current(start,end)&&CanCommit(token);
     if(!scope.Valid()||!visible(start)||!visible(end)||WindowFromPoint(end)!=destination)throw new OperationCanceledException();
     await CommitMotion(token,stop=>VerifyMove(validMove,
       live=>InWindow(item.element,root)&&live()&&PlainField(item,process)&&live()&&identity.SequenceEqual(item.element.GetRuntimeId())&&
         live()&&landed()&&RecheckDragContacts(approved,false,live,p=>ReadContact(p,process,live))&&
         movingCursor.Current&&visible(start)&&visible(end)&&WindowFromPoint(end)==destination,
       ()=>current.mover.Move(expected.Left,expected.Top),live=>{
       var info=item.element.Current;
       if(!live()||info.ProcessId!=process||!live()||info.IsPassword||!live()||info.IsOffscreen||!live()||!info.IsEnabled||
          !live()||(info.Name??"")!=(item.originalName??item.name)||!live()||info.ControlType.ProgrammaticName!="ControlType."+item.kind||
          !live()||!InWindow(item.element,root)||!live()||!identity.SequenceEqual(item.element.GetRuntimeId())||!live())
         return MoveRead.Unexpected;
       return MovePosition(item.rect,expected,info.BoundingRectangle);
     },stop));
     if(!scope.Valid()||!movingCursor.Arrived(end)||!validMove())throw new OperationCanceledException();
     return true;
   }
   if(LastInput()!=stamp||MousePressed())throw new OperationCanceledException();
   var cursor=approach.mover;
   var show=ContinueCursor(approach,item.rect,end,AnimateBar,()=>seq==token&&busy&&!paused&&CanCommit(token));
   PulseCursor();
   var keys=new[]{16,17,18,27,91,92};
   Func<POINT,bool> valid=q=>scope.Current()&&seq==token&&busy&&!paused&&target==root&&pid==process&&
     !keys.Any(k=>GetAsyncKeyState(k)<0)&&visible(q)&&Bounds(root)==area&&
     layout.Current(start,end)&&DragPixelVisible(start)&&DragPixelVisible(end)&&
     SameClient(client,root,process)&&SameClient(destination,root,process)&&
     WindowFromPoint(start)==origin&&WindowFromPoint(end)==destination&&CanCommit(token);
   var dispatcher=bar.Dispatcher;
   // The receiving HWND can stay the same while a provider replaces a control.
   // Once held, only the destination must stay put. The source may move.
   Func<bool,CancellationToken,Task<bool>> verify=async (dropping,stop)=>{
     if(dropping){
       var contact=await ReadDragProvider(live=>ReadContact(end,process,live),300,stop);
       if(!approved[1].Matches(contact))return false;
     }else{
       var pair=await InspectDrag(start,end,process,stop:stop);
       if(pair==null||!MatchingContacts(approved,pair.contacts))return false;
     }
     // While UI Automation was checking the receiver, the overlay may have
     // been retired or remapped. Bound the wait even with the button down.
     var at=dropping?end:start;
     return await RecheckAfterTip(approved,dropping,()=>CheckDragTip(dispatcher,cursor,at,stop),
       ()=>approach.Current&&valid(at),(p,live)=>ReadContact(p,process,live),stop).ConfigureAwait(false);
   };
   if(!system){
     var drag=new ClientDrag{
       verify=verify,
       owns=()=>SameClientOwner(client,root,process),
       ready=q=>valid(q)&&!MousePressed()&&LastInput()==stamp,
       coordinate=q=>ClientPoint(client,q),
       send=(message,pressed,point)=>PointerMessage(client,message,pressed,point),
       display=(q,expired)=>PostDragFrame(dispatcher,()=>show(q,expired),expired)
     };
     int duration=ActionFlight;
     try{await CommitMotion(token,stop=>drag.Run(start,end,duration,stop));}
     catch(OperationCanceledException){
       throw new Exception("独立拖动已中断，请核对落点后重新确认");
     }
     return false;
   }
   var trip=PointerTrip.Start(stamp);
   var path=new SystemDrag{
     ready=valid,
     current=pressed=>trip.Current()&&(GetAsyncKeyState(1)<0)==pressed&&
       GetAsyncKeyState(2)>=0&&GetAsyncKeyState(4)>=0&&GetAsyncKeyState(5)>=0&&GetAsyncKeyState(6)>=0,
     verify=verify,
     move=q=>trip.Move(q),
     press=()=>mouse_event(2,0,0,0,UIntPtr.Zero),
     release=()=>mouse_event(4,0,0,0,UIntPtr.Zero),
     sent=()=>trip.Sent(),restore=()=>{if(!trip.Restore())throw new OperationCanceledException();},
     display=(q,expired)=>PostDragFrame(dispatcher,()=>show(q,expired),expired)
   };
   try{
     int duration=ActionFlight;
     await CommitMotion(token,stop=>path.Run(start,end,duration,stop));
     if(!scope.Valid()||!CanCommit(token))throw new OperationCanceledException();
     trip.Publish(token,stamp);
     return false;
   }catch(OperationCanceledException){
     throw new Exception("系统拖动已中断，请核对落点后重新确认");
   }
 }
}
