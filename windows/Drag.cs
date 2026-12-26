using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using A=System.Windows.Automation.AutomationElement;

partial class Dive {
 [DllImport("user32")]static extern bool ScreenToClient(IntPtr h,ref POINT point);
 [DllImport("user32",SetLastError=true)]static extern IntPtr SendMessageTimeout(IntPtr h,uint msg,IntPtr wp,IntPtr lp,uint flags,uint timeout,out UIntPtr result);
 static POINT DragPoint(Rect r){return new POINT{x=(int)(r.Left+r.Width/2),y=(int)(r.Top+r.Height/2)};}
 static POINT DragEnd(Reply a,Rect area){
   if(a.end==null||a.end.Length!=2||a.end.Any(v=>v<0||v>1000))throw new Exception("拖动终点无效");
   return new POINT{x=(int)(area.X+Math.Min(area.Width-1,area.Width*a.end[0]/1000)),
                    y=(int)(area.Y+Math.Min(area.Height-1,area.Height*a.end[1]/1000))};
 }
 static POINT Along(POINT a,POINT b,int i){
   double t=i/22.0;t=t*t*(3-2*t);
   return new POINT{x=a.x+(int)Math.Round(t*(b.x-a.x)),y=a.y+(int)Math.Round(t*(b.y-a.y))};
 }
 static Window dragPreview;
 static IntPtr previewStart,previewEnd;
 static void PreviewDrag(Reply reply,Item item){
   ClearMarkers();
   var start=DragPoint(item.rect);var end=DragEnd(reply,view.area);
   if(!view.area.Contains(start.x,start.y)||!BeyondJitter(start,end))throw new Exception("请指定窗口内不同的拖动起点和终点");
   var path=new Rect(new Point(start.x,start.y),new Point(end.x,end.y));path.Inflate(20,20);
   AvoidTarget(path);
   previewStart=WindowFromPoint(start);previewEnd=WindowFromPoint(end);
   if(!SameClient(previewStart,target,pid)||!SameClient(previewEnd,target,pid))
     throw new Exception("请先让拖动的起点和终点完整可见");
   var matrix=PresentationSource.FromVisual(bar).CompositionTarget.TransformFromDevice;
   var box=Rect.Transform(path,matrix);
   var p=matrix.Transform(new Point(start.x,start.y))-box.TopLeft;
   var q=matrix.Transform(new Point(end.x,end.y))-box.TopLeft;
   var canvas=new Canvas();var blue=new SolidColorBrush(Color.FromRgb(82,160,248));
   canvas.Children.Add(new Line{X1=p.X,Y1=p.Y,X2=q.X,Y2=q.Y,Stroke=blue,StrokeThickness=2.4,StrokeDashArray=new DoubleCollection{3,2}});
   foreach(var v in new[]{p,q}){
     var dot=new Ellipse{Width=18,Height=18,StrokeThickness=3,Stroke=blue,Fill=v==p?Brushes.White:blue};
     Canvas.SetLeft(dot,v.X-9);Canvas.SetTop(dot,v.Y-9);canvas.Children.Add(dot);
   }
   var w=dragPreview=new Window{WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,
     Content=canvas,ShowActivated=false,ShowInTaskbar=false,Topmost=true,ResizeMode=ResizeMode.NoResize,
     Left=box.Left,Top=box.Top,Width=box.Width,Height=box.Height};
   PassThrough(w);w.Show();w.BeginAnimation(UIElement.OpacityProperty,Ease(0,1,130));
   ((CheckBox)bar.FindName("systemDrag")).IsChecked=false;Panel("systemDrag",true);
 }
 static bool SameClient(IntPtr h,IntPtr root,int process){
   int p;
   return h!=IntPtr.Zero&&GetAncestor(h,2)==root&&GetWindowThreadProcessId(h,out p)!=0&&p==process&&IsWindowVisible(h)&&IsWindowEnabled(h);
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
 static bool DragEligible(POINT point,int process){
   var element=A.FromPoint(new Point(point.x,point.y));var info=element.Current;
   return info.ProcessId==process&&!info.IsPassword&&info.IsEnabled;
 }
 static async Task Drag(Reply reply,Item item,int token,bool system,IntPtr origin,IntPtr destination){
   if(!confirmingWrite)throw new Exception("拖动需要确认");
   var focus=GetForegroundWindow();
   var root=target;var process=pid;var area=view.area;
   Func<POINT,bool> visible=p=>system?Inside(p):focus!=IntPtr.Zero&&GetForegroundWindow()==focus&&WindowFromPoint(p)==origin&&SameClient(origin,root,process);
   var start=DragPoint(item.rect);var end=DragEnd(reply,area);
   var client=WindowFromPoint(start);
   if(client!=origin||WindowFromPoint(end)!=destination||!SameClient(destination,root,process)||!SameClient(client,root,process)||!BeyondJitter(start,end))throw new Exception("起点已变化或被遮挡");
   if(item.element!=null&&(!PlainField(item,process)||item.element.Current.BoundingRectangle!=item.rect))
     throw new Exception("起点控件已变化");
   if(!DragEligible(start,process)||!DragEligible(end,process))throw new Exception("无法确认起点或终点安全");
   for(int i=0;i<=22;i++){
     var pt=Along(start,end,i);
     if(!visible(pt))throw new Exception("拖动路径被遮挡或超出窗口");

   }
   if(!system&&item.element!=null){
     object pattern;
     if(item.element.TryGetCurrentPattern(TransformPattern.Pattern,out pattern)&&((TransformPattern)pattern).Current.CanMove&&
        item.element.Current.ControlType!=ControlType.Window){
       var mover=(TransformPattern)pattern;
       Fly(new Rect(end.x,end.y,1,1));await Task.Delay(275);
       if(token!=seq||!busy||paused||!visible(end)||WindowFromPoint(end)!=destination||LastInput()!=baseline||Bounds(root)!=area||item.element.Current.BoundingRectangle!=item.rect)
         throw new OperationCanceledException();
       mover.Move(item.rect.X+end.x-start.x,item.rect.Y+end.y-start.y);
       return;
     }
   }
   if(!system)for(int i=0;i<=22;i++){
     var point=Along(start,end,i);
     if(WindowFromPoint(point)!=client)throw new Exception("独立拖动仅支持同一控件内的路径，可重新发起并选择系统鼠标");
     ClientPoint(client,point);
   }
   if(LastInput()!=baseline||MousePressed())throw new OperationCanceledException();
   Fly(item.rect);PulseCursor();
   var stamp=baseline;bool down=false,complete=false;
   IntPtr last=IntPtr.Zero;
   var scale=PresentationSource.FromVisual(bar).CompositionTarget.TransformFromDevice;
   try{
     for(int i=0;i<=22;i++){
       var q=Along(start,end,i);
       if(seq!=token||!busy||paused||MousePressed()&&!system||GetAsyncKeyState(27)<0||
          new[]{16,17,18,91,92}.Any(k=>GetAsyncKeyState(k)<0)||!visible(q)||Bounds(root)!=area||
          !SameClient(client,root,process)||WindowFromPoint(end)!=destination||(!system&&(LastInput()!=stamp||WindowFromPoint(q)!=client)))throw new OperationCanceledException();
       if(system){
         POINT pos;
         if(i>0&&(!GetCursorPos(out pos)||BeyondJitter(pos,Along(start,end,i-1))))throw new OperationCanceledException();
         if(!SetCursorPos(q.x,q.y)||!Inside(q))throw new Exception("无法定位系统指针");
         if(i==0){mouse_event(2,0,0,0,UIntPtr.Zero);down=true;}
         baseline=LastInput();
       }else{
         var point=ClientPoint(client,q);
         var message=i==0?0x201u:0x200u;
         await Task.Run(()=>{
           if(token!=seq||LastInput()!=stamp||MousePressed()||!SameClient(client,root,process)||
              !visible(q)||WindowFromPoint(end)!=destination||Bounds(root)!=area)
             throw new OperationCanceledException();
           last=point;down=true;
           if(!PointerMessage(client,message,1,point))throw new Exception("控件没有响应，请核对应用 ("+Marshal.GetLastWin32Error()+")");
         });
       }
       if(seq!=token||agent==null)throw new OperationCanceledException();
       var tip=scale.Transform(new Point(q.x,q.y));
       agent.BeginAnimation(Window.LeftProperty,null);agent.BeginAnimation(Window.TopProperty,null);
       agent.Left=tip.X-42;agent.Top=tip.Y-42;
       if(i<22)await Task.Delay(14);
     }
     complete=true;
   }finally{
     if(down&&system)mouse_event(4,0,0,0,UIntPtr.Zero);
     else if(down&&SameClient(client,root,process)){
       if(!complete)PointerMessage(client,0x1F,0,IntPtr.Zero);
       if(!PointerMessage(client,0x202,0,last)&&complete)throw new Exception("未确认松开，请检查应用");
     }
   }
 }
}
