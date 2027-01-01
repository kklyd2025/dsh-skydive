using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using Screen=System.Windows.Forms.Screen;
partial class Dive {
 [StructLayout(LayoutKind.Sequential)] struct Placement {
   public int size,flags,show;
   public POINT min,max;
   public Box normal;
 }
 [DllImport("user32")]static extern bool GetWindowPlacement(IntPtr h,ref Placement p);
 [DllImport("user32")]static extern bool SetWindowPlacement(IntPtr h,ref Placement p);
 [DllImport("user32")]static extern bool IsHungAppWindow(IntPtr h);
 [DllImport("user32")]static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int width,int height,uint flags);
 sealed class Tile {
   public Shared window;
   public Rect before,goal;
   public Placement initial,expected;
   public Rect work;
   public string side;
   public bool undo;
 }
 static Tile[] layout,undoLayout;
 static Placement Snapshot(Shared w){
   var p=new Placement{size=Marshal.SizeOf(typeof(Placement))};
   if(w==null||!ValidWindow(w)||!IsWindowEnabled(w.handle)||IsHungAppWindow(w.handle)||
      (pinned&&!shared.Any(x=>x.handle==w.handle&&x.process==w.process))||
      !GetWindowPlacement(w.handle,ref p))throw new Exception("窗口不可用或已变化，请重新指定");
   return p;
 }
 static Shared LayoutTarget(string name){
   if(name=="当前窗口"||name=="这个窗口"||name=="当前应用")return CurrentSource();
   var w=FindWindow(name);
   if(w==null)throw new Exception("没找到「"+name+"」，请给出完整的可见窗口名");
   return w;
 }
 static Rect WorkArea(Shared w){
   var a=Screen.FromHandle(w.handle).WorkingArea;
   return new Rect(a.Left,a.Top,a.Width,a.Height);
 }
 // Preserve a normal window's size where possible, including on displays
 // with negative coordinates. Ignore the invisible resize border.
 static Rect FitLaunch(Rect box,Rect area){
   if(box.Width<=0||box.Height<=0||area.Width<=0||area.Height<=0)return box;
   if(box.Left>=area.Left-8&&box.Top>=area.Top&&box.Right<=area.Right+8&&box.Bottom<=area.Bottom+8)return box;
   double width=Math.Min(box.Width,area.Width),height=Math.Min(box.Height,area.Height);
   return new Rect(Math.Max(area.Left,Math.Min(box.Left,area.Right-width)),
     Math.Max(area.Top,Math.Min(box.Top,area.Bottom-height)),width,height);
 }
 static void FitNewForeground(LaunchWait wait,Shared w){
   if(wait.priorWindows==null||wait.priorWindows.Contains(w.handle)||GetForegroundWindow()!=w.handle||
      launchTakeover||MousePressed()||!Eligible(w.handle)||!IsWindowEnabled(w.handle))return;
   var state=new Placement{size=Marshal.SizeOf(typeof(Placement))};
   Box b;
   if(!GetWindowPlacement(w.handle,ref state)||state.show!=1||!GetWindowRect(w.handle,out b))return;
   var box=new Rect(b.left,b.top,b.right-b.left,b.bottom-b.top);
   var goal=FitLaunch(box,WorkArea(w));
   if(goal==box||!SameWindow(w,WindowIdentity(w.handle))||GetForegroundWindow()!=w.handle||MousePressed())return;
   // No activation, no Z order changes and no synchronous cross-process wait.
   HandoffTrace.Mark(SetWindowPos(w.handle,IntPtr.Zero,(int)goal.X,(int)goal.Y,(int)goal.Width,(int)goal.Height,0x4214)
     ?"launch-fit-request":"launch-fit-denied");
 }
 static Tile TileFor(Shared w,Rect work,string side){
   var placement=Snapshot(w);var r=Bounds(w.handle);
   var goal=work;
   if(side=="左"||side=="右"){
     double mid=Math.Floor(work.Width/2);
     goal.Width=side=="左"?mid:work.Width-mid;
     if(side=="右")goal.X+=mid;
   }else if(side=="上"||side=="下"){
     double mid=Math.Floor(work.Height/2);
     goal.Height=side=="上"?mid:work.Height-mid;
     if(side=="下")goal.Y+=mid;
   }else{
     goal.Width=Math.Min(r.Width,Math.Floor(work.Width*.85));goal.Height=Math.Min(r.Height,Math.Floor(work.Height*.85));
     goal.X+=Math.Floor((work.Width-goal.Width)/2);goal.Y+=Math.Floor((work.Height-goal.Height)/2);
   }
   if((GetWindowLong(w.handle,-16)&0x40000)==0&&goal.Size!=r.Size)
     throw new Exception("「"+w.name+"」不支持调整大小");
   return new Tile{window=CopyWindow(w),before=r,goal=goal,initial=placement,expected=placement,work=WorkArea(w),side=side};
 }
 static bool LayoutRequest(string text){
   var cmd=Normal(text);
   return Regex.IsMatch(cmd,@"(?:并排|分屏|平铺|窗口布局|窗口位置)$|(?:拖到|移到|放到|拖至|移至|靠)(?:屏幕)?(?:[左右上下](?:侧|边|半屏)?|中央|中间)$");
 }
 static void PrepareLayout(){
   var cmd=Regex.Replace(Normal(task),@"^(?:请)?(?:帮我)?(?:把|将)?","");
   if(Regex.IsMatch(cmd,@"^(?:撤销|还原|恢复)(?:上次|刚才的|原来[的]?)?窗口(?:布局|位置)$")){
     if(undoLayout==null)throw new Exception("本次没有可恢复的窗口布局");
     layout=undoLayout;
   }else{
     var pair=Regex.Match(cmd,@"^(.+?)(?:和|与|、|跟)(.+?)(?:两个窗口)?(左右|上下)?(?:并排|分屏|平铺)$");
     var single=Regex.Match(cmd,@"^(.+?)(?:拖到|移到|放到|拖至|移至|靠)(?:屏幕)?([左右上下]|中央|中间)(?:侧|边|半屏)?$");
     var both=Regex.Match(cmd,@"^(?:这)?两个窗口(左右|上下)?(?:并排|分屏|平铺)$");
     if(pair.Success||both.Success){
       if(!pair.Success&&(!pinned||shared.Count!=2))throw new Exception("请直接说两个窗口名，例如“把画板和笔记左右并排”");
       var a=pair.Success?LayoutTarget(pair.Groups[1].Value):shared[0];
       var b=pair.Success?LayoutTarget(pair.Groups[2].Value):shared[1];
       if(a.handle==b.handle)throw new Exception("请指定两个不同的窗口");
       bool vertical=(pair.Success?pair.Groups[3].Value:both.Groups[1].Value)=="上下";
       var work=WorkArea(a);
       layout=new[]{TileFor(a,work,vertical?"上":"左"),TileFor(b,work,vertical?"下":"右")};
     }else if(single.Success){
       var w=LayoutTarget(single.Groups[1].Value);
       layout=new[]{TileFor(w,WorkArea(w),single.Groups[2].Value)};
     }else throw new Exception("请说“把画板和笔记左右并排”或“把当前窗口移到屏幕右边”");
   }
   foreach(var t in layout)CheckTile(t);
   PreviewLayout();
 }
 static void PreviewLayout(){
   pending=new Reply{action="layout"};
   status.Text=String.Join("\n",layout.Select(t=>"「"+t.window.name+"」 → "+t.side+"   "+t.goal.Width+" × "+t.goal.Height));
   Btn("approve").Content=layout[0].undo?"确认恢复":"确认排列";Panel("controls",true);
   var plan=layout;var review=BindControlApproval(pending,status.Text);var button=Btn("approve").Content;
   var scope=new PageRead();
   pending.validControl=()=>layout==plan&&review()&&scope.Valid()&&Shown("controls")&&
     Object.Equals(Btn("approve").Content,button);
 }
 static bool SamePlacement(Placement a,Placement b){
   return a.show==b.show&&a.normal.Equals(b.normal);
 }
 static void CheckTile(Tile t){
   var current=Snapshot(t.window);
   if(Bounds(t.window.handle)!=t.before||!SamePlacement(current,t.expected)||WorkArea(t.window)!=t.work)
     throw new Exception("窗口已移动、显示状态或工作区已改变，已停止排列");
 }
 static void ApplyTile(Tile t){
   var h=t.window.handle;
   if(t.undo||t.initial.show==3){
     var p=t.initial;
     if(!t.undo){
       var screen=Screen.FromRectangle(new System.Drawing.Rectangle((int)t.goal.X,(int)t.goal.Y,(int)t.goal.Width,(int)t.goal.Height));
       int dx=screen.WorkingArea.Left-screen.Bounds.Left,dy=screen.WorkingArea.Top-screen.Bounds.Top;
       p.show=4;p.flags=0;
       p.normal=new Box{left=(int)t.goal.Left-dx,right=(int)t.goal.Right-dx,top=(int)t.goal.Top-dy,bottom=(int)t.goal.Bottom-dy};
     }
     if(!SetWindowPlacement(h,ref p))throw new Exception("窗口拒绝调整");
   }else if(!SetWindowPos(h,IntPtr.Zero,(int)t.goal.Left,(int)t.goal.Top,(int)t.goal.Width,(int)t.goal.Height,0x214))
     throw new Exception("窗口拒绝调整");
 }
 static readonly System.Collections.Generic.List<Window> outlines=new System.Collections.Generic.List<Window>();
 static void ClearOutlines(){
   foreach(var w in outlines)w.Close();
   outlines.Clear();
 }
 static void TraceTile(Tile tile){
   var scale=PresentationSource.FromVisual(bar).CompositionTarget.TransformFromDevice;
   var a=Rect.Transform(tile.before,scale);var b=Rect.Transform(tile.goal,scale);
   var outline=new System.Windows.Controls.Border{
     Margin=new Thickness(4),CornerRadius=new CornerRadius(12),BorderThickness=new Thickness(2),
     BorderBrush=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(196,127,186,250)),
     Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(22,107,166,240))
   };
   var ghost=new Window{WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=System.Windows.Media.Brushes.Transparent,
     Content=outline,ShowActivated=false,ShowInTaskbar=false,Topmost=true,ResizeMode=ResizeMode.NoResize,
     Left=a.Left,Top=a.Top,Width=a.Width,Height=a.Height};
   outlines.Add(ghost);PassThrough(ghost);ghost.Show();
   ghost.BeginAnimation(Window.LeftProperty,Ease(a.Left,b.Left,265));
   ghost.BeginAnimation(Window.TopProperty,Ease(a.Top,b.Top,265));
   ghost.BeginAnimation(Window.WidthProperty,Ease(a.Width,b.Width,265));
   ghost.BeginAnimation(Window.HeightProperty,Ease(a.Height,b.Height,265));
   ghost.BeginAnimation(UIElement.OpacityProperty,Ease(0,1,110));
 }
 static POINT TileAnchor(Rect bounds){
   return new POINT{x=DragPixel(bounds.Left,bounds.Width,400),
     y=DragPixel(bounds.Top,Math.Min(13,bounds.Height),1000)};
 }
 static async Task Arrange(Tile[] plan,int token){
   if(!confirmingWrite||plan==null||plan.Length==0)throw new Exception("请先确认窗口布局");
   var stamp=baseline;
   var scope=new PageRead();
   CursorTravel landing=null;
   Func<bool> valid=()=>scope.Valid()&&layout==plan&&confirmingWrite&&LastInput()==stamp&&!MousePressed()&&CanCommit(token);
   foreach(var t in plan){
     if(!valid())throw new OperationCanceledException();
     CheckTile(t);
     var from=TileAnchor(t.before);var to=TileAnchor(t.goal);
     Fly(new Rect(from.x,from.y,0,0),flight:ActionFlight);
     var pickup=travel;
     await pickup.WaitForArrival();
     if(!valid())throw new OperationCanceledException();
     RequireArrival(pickup,from);
     if(AnimateBar){PulseCursor();await Task.Delay(90);}
     if(!valid())throw new OperationCanceledException();
     RequireArrival(pickup,from);
     TraceTile(t);
     int flight=Fly(new Rect(to.x,to.y,0,0),flight:ActionFlight);
     landing=travel;
     if(AnimateBar&&flight<265)await Task.Delay(265);
     await landing.WaitForArrival();
     if(!valid())throw new OperationCanceledException();
     RequireArrival(landing,to);
   }
   ClearOutlines();
   foreach(var t in plan)CheckTile(t);
   if(!valid())throw new OperationCanceledException();
   var finalPoint=TileAnchor(plan[plan.Length-1].goal);
   CommitTiles(plan,valid,t=>{CheckTile(t);RequireArrival(landing,finalPoint);},ApplyTile,
     t=>Snapshot(t.window),t=>Bounds(t.window.handle),t=>WorkArea(t.window));
   End(plan[0].undo?"已恢复窗口位置":"已排列并核对窗口，可说“恢复窗口布局”");
 }
 // Record each verified move before another window can reject its resize or the user stops.
 static void CommitTiles(Tile[] plan,Func<bool> valid,Action<Tile> check,Action<Tile> apply,
                         Func<Tile,Placement> snapshot,Func<Tile,Rect> bounds,Func<Tile,Rect> area){
   bool restoring=plan[0].undo;
   if(restoring&&undoLayout!=plan)throw new OperationCanceledException();
   var rollback=new System.Collections.Generic.List<Tile>();
   for(int i=0;i<plan.Length;i++){
     var t=plan[i];
     if(!valid())throw new OperationCanceledException();
     check(t);
     if(!valid())throw new OperationCanceledException();
     apply(t);
     var actual=bounds(t);
     var work=area(t);
     var state=snapshot(t);
     bool done=actual==t.goal&&(!restoring||SamePlacement(state,t.initial));
     var retry=new Tile{window=CopyWindow(t.window),before=actual,expected=state,work=work,
       goal=restoring?t.goal:t.before,initial=t.initial,undo=true,side="原位"};
     if(restoring){
       var left=plan.Skip(i+1);
       if(!done)left=new[]{retry}.Concat(left);
       undoLayout=done&&i+1==plan.Length?null:left.ToArray();
     }else if(actual!=t.before||!SamePlacement(state,t.initial)){
       rollback.Add(retry);
       undoLayout=rollback.ToArray();
     }
     if(!done)throw new Exception("应用限制了窗口尺寸或状态，请核对布局"+(restoring||rollback.Count>0?"，可重新确认恢复窗口布局":""));
     if(!valid())throw new OperationCanceledException();
   }
 }
}
