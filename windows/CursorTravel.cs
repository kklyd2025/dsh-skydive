using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

partial class Dive {
 const int cursorRadius=42;
 static POINT CursorPixel(Point p){
   if(!(p.X>=int.MinValue&&p.X<=int.MaxValue&&p.Y>=int.MinValue&&p.Y<=int.MaxValue))
     throw new OperationCanceledException();
   return new POINT{x=(int)Math.Round(p.X),y=(int)Math.Round(p.Y)};
 }
 static POINT CursorTarget(Rect rect){
   return rect.Width==0&&rect.Height==0?CursorPixel(rect.TopLeft):DragPoint(rect);
 }
 static Point DesktopPoint(POINT pixel){return new Point(pixel.x,pixel.y);}
 [DllImport("shcore.dll",EntryPoint="GetDpiForMonitor",ExactSpelling=true)]
 static extern int ReadCursorDpi(IntPtr monitor,int type,out uint x,out uint y);
 // The bar's scale does not identify a target on another screen. Use
 // signed, half-open bounds, never the nearest monitor across a gap.
 struct CursorDisplay {
   internal IntPtr monitor;
   internal DragBounds bounds;
   internal uint dpiX,dpiY;
   internal bool Contains(POINT p){
     return monitor!=IntPtr.Zero&&dpiX!=0&&dpiY!=0&&
       p.x>=bounds.left&&p.x<bounds.right&&p.y>=bounds.top&&p.y<bounds.bottom;
   }
   internal bool Same(CursorDisplay other){
     return monitor==other.monitor&&dpiX==other.dpiX&&dpiY==other.dpiY&&bounds.Same(other.bounds);
   }
 }
 static CursorDisplay DisplayAtCursorGoal(POINT p){
   var screen=new CursorDisplay{monitor=DragMonitorAt(p,0)};
   var info=new DragMonitorInfo{size=Marshal.SizeOf(typeof(DragMonitorInfo))};
   if(screen.monitor==IntPtr.Zero||!DragDisplayInfo(screen.monitor,ref info)||
      ReadCursorDpi(screen.monitor,0,out screen.dpiX,out screen.dpiY)!=0)return default(CursorDisplay);
   screen.bounds=info.bounds;
   return screen;
 }
 static int cursorLayoutRevision;
 static void InvalidateCursorLayout(){
   cursorLayoutRevision=unchecked(cursorLayoutRevision+1);
   previousTip=null;
   if(travel!=null)travel.Cancel();
 }
 static Matrix BarScale(){
   var source=PresentationSource.FromVisual(bar);
   if(source==null||source.CompositionTarget==null)throw new OperationCanceledException();
   return source.CompositionTarget.TransformFromDevice;
 }
 // The overlay may have a different DPI than the bar. Only the 42-DIP
 // hotspot is local to its window. Keep all other coordinates in pixels.
 static POINT CursorOffset(Matrix toDevice){
   if(!toDevice.HasInverse||toDevice.M11<=0||toDevice.M22<=0||
      toDevice.M12!=0||toDevice.M21!=0||toDevice.OffsetX!=0||toDevice.OffsetY!=0)
     throw new OperationCanceledException();
   return CursorPixel(toDevice.Transform(new Point(cursorRadius,cursorRadius)));
 }
 struct CursorSurface {
   internal POINT corner,tip;
   internal POINT CornerFor(POINT goal){
     return CursorPixel(new Point((double)goal.x+corner.x-tip.x,(double)goal.y+corner.y-tip.y));
   }
 }
 static CursorSurface CursorLocation(Window overlay){
   if(overlay==null||overlay!=agent||!overlay.IsVisible)throw new OperationCanceledException();
   var source=PresentationSource.FromVisual(overlay) as HwndSource;
   if(source==null||source.CompositionTarget==null||source.Handle==IntPtr.Zero)throw new OperationCanceledException();
   var tip=CursorOffset(source.CompositionTarget.TransformToDevice);
   Box bounds;
   if(!GetWindowRect(source.Handle,out bounds)||!ClientToScreen(source.Handle,ref tip))
     throw new OperationCanceledException();
   return new CursorSurface{corner=new POINT{x=bounds.left,y=bounds.top},tip=tip};
 }
 sealed class CursorSurfaceMover {
   internal Func<CursorSurface> sample;
   internal Action<POINT> position;
   internal Func<bool> active;
   internal bool At(POINT point){
     return active()&&!Movement(sample().tip,point)&&active();
   }
   void Check(Func<bool> permitted,CancellationToken expired){
     if(!active()||permitted!=null&&!permitted())throw new OperationCanceledException();
     expired.ThrowIfCancellationRequested();
   }
   internal void Place(POINT goal,POINT? previous=null,Func<bool> permitted=null,CancellationToken expired=default(CancellationToken)){
     Check(permitted,expired);
     var surface=sample();
     if(previous.HasValue&&Movement(surface.tip,previous.Value))throw new OperationCanceledException();
     // Crossing a monitor can change the window's own scale synchronously.
     // Re-read the HWND after moving and correct the new hotspot once.
     for(int n=0;n<2&&Movement(surface.tip,goal);n++){
       var requested=surface.CornerFor(goal);
       Check(permitted,expired);
       position(requested);
       Check(permitted,expired);
       surface=sample();
       // A changed hotspot can justify one correction. If the same
       // offset would request the same corner, the move itself failed
       // or another actor repositioned the overlay. Never fight it.
       if(Movement(surface.tip,goal)&&!Movement(surface.CornerFor(goal),requested))
         throw new OperationCanceledException();
     }
     Check(permitted,expired);
     if(Movement(surface.tip,goal))throw new OperationCanceledException();
   }
 }
 static CursorSurfaceMover OverlayMover(Window overlay,Func<bool> current){
   return new CursorSurfaceMover{
     active=()=>overlay!=null&&agent==overlay&&overlay.IsVisible&&current(),
     sample=()=>CursorLocation(overlay),
     position=corner=>{
       var source=PresentationSource.FromVisual(overlay) as HwndSource;
       // NOSIZE | NOZORDER | NOACTIVATE | NOOWNERZORDER. Only this
       // transparent Skydive window is moved. No system pointer calls.
       if(source==null||source.Handle==IntPtr.Zero||
          !SetWindowPos(source.Handle,IntPtr.Zero,corner.x,corner.y,0,0,0x215))
         throw new OperationCanceledException();
     }
   };
 }
 static CursorTravel travel;
 static void RetireFlight(){
   var old=travel;travel=null;
   if(old!=null)old.Cancel();
 }
 sealed class CursorTravel {
   internal readonly POINT start,end;
   internal readonly int duration;
   internal readonly Matrix scale;
   internal readonly Rect? destination;
   internal readonly Window overlay;
   internal CursorSurfaceMover mover;
   readonly Stopwatch elapsed=new Stopwatch();
   readonly Func<bool> withinFlight;
   readonly Func<POINT,CursorDisplay> display;
   readonly CursorDisplay goalDisplay;
   readonly int layout=cursorLayoutRevision;
   DispatcherTimer deadline;
   TaskCompletionSource<bool> arrival;
   CancellationTokenSource handoff;
   Task waitingForArrival;
   bool done,retired,drawing,checkingLanding;
   int landedAt;
   POINT? lastPixel;
   double lastTime;
   internal bool Current{get{return !retired&&travel==this&&layout==cursorLayoutRevision;}}
   internal CursorTravel(Window window,Matrix basis,POINT from,POINT to,int ms,Rect? rect=null,
      Func<POINT,CursorDisplay> monitor=null){
     overlay=window;scale=basis;start=from;end=to;duration=ms;destination=rect;
     if(window!=null)monitor=DisplayAtCursorGoal;
     display=monitor;
     if(display!=null){
       goalDisplay=display(end);
       if(!goalDisplay.Contains(end)||layout!=cursorLayoutRevision)throw new OperationCanceledException();
     }
     withinFlight=()=>!retired&&(!elapsed.IsRunning||elapsed.Elapsed.TotalMilliseconds<duration+400.0);
   }
   bool SameDisplay(){
     return !retired&&layout==cursorLayoutRevision&&(display==null||goalDisplay.Same(display(end)))&&
       !retired&&layout==cursorLayoutRevision;
   }
   internal POINT Frame(double ms){
     if(duration<=0||ms>=duration)return end;
     if(ms<=0)return start;
     double fraction=(1-Math.Cos(Math.PI*ms/duration))*.5;
     return CursorPixel(DesktopPoint(start)+(DesktopPoint(end)-DesktopPoint(start))*fraction);
   }
   internal void Start(){
     elapsed.Start();
     try{
       Advance(0);
       if(done||retired)return;
       deadline=new DispatcherTimer(DispatcherPriority.Background,overlay.Dispatcher);
       deadline.Interval=NextWake(elapsed.Elapsed.TotalMilliseconds);
       deadline.Tick+=Render;
       CompositionTarget.Rendering+=Render;
       deadline.Start();
     }catch{Cancel();throw;}
   }
   // Rendering can be throttled even while the dispatcher is responsive.
   // At most one fallback sample per 34 ms, shortened for the last frame.
   // Use the same wall clock as Rendering, never replay missed samples.
   internal TimeSpan NextWake(double ms){
     return TimeSpan.FromMilliseconds(Math.Max(1,Math.Min(34,Math.Ceiling(duration-ms))));
   }
   internal void RenderAt(double ms,bool fallback){
     if(fallback&&lastPixel.HasValue&&ms<duration&&ms>=lastTime&&ms-lastTime<30)return;
     Advance(ms);
   }
   void Render(object sender,EventArgs args){
     try{
       bool fallback=ReferenceEquals(sender,deadline);
       RenderAt(elapsed.Elapsed.TotalMilliseconds,fallback);
       if(fallback&&deadline!=null)deadline.Interval=NextWake(elapsed.Elapsed.TotalMilliseconds);
     }
     catch(Exception){Cancel();}
   }
   void Detach(){
     if(deadline==null)return;
     CompositionTarget.Rendering-=Render;
     deadline.Stop();deadline.Tick-=Render;deadline=null;
   }
   void Signal(bool landed){
     var waiting=arrival;arrival=null;
     if(waiting!=null)waiting.TrySetResult(landed);
   }
   internal void Cancel(){
     retired=true;Detach();Signal(false);
     var queued=handoff;
     if(queued!=null&&!queued.IsCancellationRequested)queued.Cancel();
   }
   // UI thread only. The rendering callback and its fallback timer both
   // go through Advance. Never invoke the action inside either callback.
   internal Task WaitForArrival(){
     var owner=Dispatcher.CurrentDispatcher;
     return WaitForArrival((check,token)=>owner.InvokeAsync(check,DispatcherPriority.Background,token).Task);
   }
   internal Task WaitForArrival(Func<Func<bool>,CancellationToken,Task<bool>> post){
     // A flight has one arrival. Repeated observers can share a pending
     // check, but a later confirmation must obtain a fresh sample.
     if(waitingForArrival!=null&&!waitingForArrival.IsCompleted)return waitingForArrival;
     var waiting=AwaitLanding(post);
     if(!waiting.IsCompleted)waitingForArrival=waiting;
     return waiting;
   }
   async Task AwaitLanding(Func<Func<bool>,CancellationToken,Task<bool>> post){
     if(!Current)throw new OperationCanceledException();
     // A preview can legitimately wait for confirmation. Bound only the
     // dispatcher handoff after both the landing and this request.
     try{
       int readyAt=Environment.TickCount;
       if(!done){
         if(arrival==null)arrival=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
         if(!await arrival.Task)throw new OperationCanceledException();
         readyAt=landedAt;
       }
       // A busy dispatcher may never service Background priority. Abort
       // the queued operation itself on retirement or deadline expiry.
       int remaining=LandingBudget(readyAt,Environment.TickCount);
       if(!Current||remaining==0)throw new OperationCanceledException();
       using(var expiry=new CancellationTokenSource(remaining)){
         handoff=expiry;
         var token=expiry.Token;
         try{
           bool valid=await post(()=>!token.IsCancellationRequested&&Current&&done&&
             TimelyLanding(readyAt,Environment.TickCount)&&Reached(end,duration)&&Current,token);
           if(!valid||token.IsCancellationRequested||!Current||!TimelyLanding(readyAt,Environment.TickCount))
             throw new OperationCanceledException();
         }finally{handoff=null;}
       }
     }catch{Cancel();throw;}
     finally{waitingForArrival=null;}
   }
   internal static int LandingBudget(int start,int now){
     uint elapsedMs=unchecked((uint)(now-start));
     return elapsedMs<400?400-(int)elapsedMs:0;
   }
   internal static bool TimelyLanding(int start,int now){return LandingBudget(start,now)>0;}
   internal void Advance(double ms){
     if(retired||done||drawing)return;
     drawing=true;
     try{
       if(!(ms>=lastTime&&ms<duration+400.0)||!SameDisplay())throw new OperationCanceledException();
       var next=Frame(ms);
       // The first placement may have to correct the new HWND's DPI.
       // Later frames must start at the preceding verified physical tip.
       mover.Place(next,lastPixel,withinFlight);
       // The last monitor lookup itself can stall. Do not start a new
       // handoff budget if the placement deadline has already expired.
       if(ms>=duration&&(!SameDisplay()||!withinFlight()))throw new OperationCanceledException();
       lastTime=ms;lastPixel=next;
       if(ms>=duration){landedAt=Environment.TickCount;done=true;Detach();Signal(true);}
     }catch{Cancel();throw;}
     finally{drawing=false;}
   }
   internal bool Reached(POINT goal,double now){
     if(retired||Movement(goal,end)||now<duration||drawing)return false;
     // A delayed render tick may be behind the action continuation. Finish
     // the scheduled move once, but never repair a drift after completion.
     if(!done){
       try{Advance(now);}catch(OperationCanceledException){return false;}
     }
     // A preview may wait indefinitely for the user. Once a check starts,
     // both monitor reads and the hotspot sample share one deadline.
     // If a provider pumps a second check, neither can authorize a move.
     if(checkingLanding){Cancel();return false;}
     checkingLanding=true;
     int started=Environment.TickCount;
     try{
       if(done&&SameDisplay()&&TimelyLanding(started,Environment.TickCount)&&
          mover.At(goal)&&!retired&&TimelyLanding(started,Environment.TickCount)&&
          SameDisplay()&&TimelyLanding(started,Environment.TickCount))return true;
     }
     catch(OperationCanceledException){}
     catch{Cancel();throw;}
     finally{checkingLanding=false;}
     Cancel();return false;
   }
   internal bool Arrived(POINT goal){
     return Current&&Reached(goal,elapsed.Elapsed.TotalMilliseconds)&&Current;
   }
 }
 static void RequireArrival(CursorTravel expected,POINT goal){
   if(expected==null||!expected.Arrived(goal))throw new OperationCanceledException();
 }
 // A drag continues the verified approach on the same HWND. Never correct
 // unexpected motion between frames, even when the next pixel is unchanged.
 static Action<POINT,CancellationToken> ContinueCursor(CursorTravel approach,Rect approved,POINT end,bool animate,Func<bool> current){
   var start=CursorTarget(approved);
   if(!current()||!PreviewArrived(approach,approved))throw new OperationCanceledException();
   var previous=start;
   bool drawing=false,failed=false;
   Func<bool> permitted=()=>!failed&&approach.Current&&current();
   return (point,expired)=>{
     if(drawing){failed=true;throw new OperationCanceledException();}
     drawing=true;
     try{
       if(!animate&&Movement(point,end))point=start;
       // Sampling and DPI changes can pump the dispatcher. Recheck the
       // drag and frame token before every move, including corrections.
       approach.mover.Place(point,previous,permitted,expired);
       previous=point;
     }catch{failed=true;throw;}
     finally{drawing=false;}
   };
 }
 // Bind the exact flight, not just its coordinates. A provider lookup can
 // take long enough for another flight to arrive at the same pixel.
 static Func<bool> BindLanding(CursorTravel flight,POINT goal){
   RequireArrival(flight,goal);
   return BindDispatcherCheck(()=>flight.Arrived(goal));
 }
 static Func<bool> BindDispatcherCheck(Func<bool> check){
   var dispatcher=Dispatcher.CurrentDispatcher;
   return ()=>dispatcher.CheckAccess()?check():CheckCursor(dispatcher,check).GetAwaiter().GetResult();
 }
 static System.Threading.Tasks.Task<bool> CheckDragTip(Dispatcher dispatcher,CursorSurfaceMover cursor,POINT goal,System.Threading.CancellationToken stop=default(System.Threading.CancellationToken)){
   return CheckCursor(dispatcher,()=>cursor.At(goal),stop);
 }
 static async System.Threading.Tasks.Task<bool> CheckCursor(Dispatcher dispatcher,Func<bool> check,System.Threading.CancellationToken stop=default(System.Threading.CancellationToken)){
   stop.ThrowIfCancellationRequested();
   var elapsed=System.Diagnostics.Stopwatch.StartNew();
   using(var expire=stop.CanBeCanceled?System.Threading.CancellationTokenSource.CreateLinkedTokenSource(stop):new System.Threading.CancellationTokenSource()){
     bool result=false;
     var read=PostDragFrame(dispatcher,()=>{result=check();},expire.Token,300);
     if(!read.IsCompleted&&await System.Threading.Tasks.Task.WhenAny(read,
        System.Threading.Tasks.Task.Delay(300,expire.Token)).ConfigureAwait(false)!=read){
       expire.Cancel();ObserveLateProvider(read);return false;
     }
     expire.Cancel();
     try{await read.ConfigureAwait(false);}
     catch(TimeoutException){return false;}
     return !stop.IsCancellationRequested&&result&&elapsed.ElapsedMilliseconds<300;
   }
 }
}
