using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

partial class Dive {
 // Physical desktop pixels, exclusive right and bottom edges. Do not
 // substitute work areas: a taskbar is an occlusion, not a display gap.
 [StructLayout(LayoutKind.Sequential)]
 struct DragBounds {
   internal int left,top,right,bottom;
   internal bool Usable{get{return right>left&&bottom>top;}}
   internal bool Same(DragBounds b){
     return left==b.left&&right==b.right&&top==b.top&&bottom==b.bottom;
   }
 }
 [StructLayout(LayoutKind.Sequential)]
 struct DragMonitorInfo {
   internal int size;
   internal DragBounds bounds,work;
   internal uint flags;
 }
 delegate bool DragEnum(IntPtr monitor,IntPtr dc,ref DragBounds rect,IntPtr data);
 [DllImport("user32",EntryPoint="EnumDisplayMonitors",ExactSpelling=true)]
 static extern bool EnumerateDragDisplays(IntPtr dc,IntPtr clip,DragEnum callback,IntPtr data);
 [DllImport("user32",EntryPoint="GetMonitorInfoW",ExactSpelling=true)]
 static extern bool DragDisplayInfo(IntPtr monitor,ref DragMonitorInfo info);

 sealed class DragDisplays {
   struct Monitor {
     internal IntPtr id;
     internal DragBounds box;
   }
   // Clip each segment at the monitor edges in parameter space. Pixel
   // centres are half-integral. Decimal keeps distinct crossings distinct
   // even when both coordinates span the signed 32-bit desktop.
   struct Span {
     internal decimal lo,hi;
     internal bool openLo,openHi;
     internal bool Clip(int start,int end,int min,int max){
       if(start==end)return start>=min&&start<max;
       decimal delta=(decimal)end-start;
       bool reverse=delta<0;
       decimal a=((decimal)(reverse?max:min)-start-.5m)/delta;
       decimal b=((decimal)(reverse?min:max)-start-.5m)/delta;
       if(a>lo){lo=a;openLo=reverse;}
       else if(a==lo)openLo|=reverse;
       if(b<hi){hi=b;openHi=!reverse;}
       else if(b==hi)openHi|=!reverse;
       return lo<hi||lo==hi&&!openLo&&!openHi;
     }
   }
   readonly List<Monitor> monitors=new List<Monitor>();
   readonly List<Span> spans=new List<Span>();
   readonly Func<IntPtr,DragBounds?> lookup;
   readonly POINT from,to;
   internal DragDisplays(POINT start,POINT end,Func<IntPtr,DragBounds?> read){
     from=start;to=end;lookup=read;
   }
   static DragBounds? CurrentBounds(IntPtr monitor){
     var info=new DragMonitorInfo{size=Marshal.SizeOf(typeof(DragMonitorInfo))};
     if(!DragDisplayInfo(monitor,ref info))return null;
     return info.bounds;
   }
   internal bool Add(IntPtr id,DragBounds box){
     if(id==IntPtr.Zero||!box.Usable)return false;
     foreach(var m in monitors)if(m.id==id)return false;
     // Ignore monitors outside the entire motion, including the rounded
     // intermediate positions. An unrelated monitor cannot approve a gap.
     if(box.right<=Math.Min(from.x,to.x)||box.left>Math.Max(from.x,to.x)||
        box.bottom<=Math.Min(from.y,to.y)||box.top>Math.Max(from.y,to.y))return true;
     monitors.Add(new Monitor{id=id,box=box});
     return true;
   }
   internal static DragDisplays Capture(POINT start,POINT end){
     var layout=new DragDisplays(start,end,CurrentBounds);
     if(!EnumerateDragDisplays(IntPtr.Zero,IntPtr.Zero,
       (IntPtr id,IntPtr dc,ref DragBounds box,IntPtr data)=>layout.Add(id,box),IntPtr.Zero)||
        !layout.Covered()||!layout.Current(start,end))return null;
     return layout;
   }
   bool retired;
   internal bool Current(POINT start,POINT end){
     if(retired)return false;
     if(monitors.Count==0||start.x!=from.x||start.y!=from.y||end.x!=to.x||end.y!=to.y){
       retired=true;return false;
     }
     foreach(var monitor in monitors){
       var now=lookup(monitor.id);
       if(!now.HasValue||!monitor.box.Same(now.Value)){retired=true;return false;}
     }
     return true;
   }
   bool Covers(POINT a,POINT b){
     spans.Clear();
     foreach(var monitor in monitors){
       var box=monitor.box;var span=new Span{hi=1};
       if(span.Clip(a.x,b.x,box.left,box.right)&&span.Clip(a.y,b.y,box.top,box.bottom))
         spans.Add(span);
     }
     spans.Sort((x,y)=>x.lo!=y.lo?x.lo.CompareTo(y.lo):x.openLo.CompareTo(y.openLo));
     decimal covered=0;
     bool open=true;
     foreach(var span in spans){
       if(span.lo>covered||span.lo==covered&&open&&span.openLo)return false;
       if(span.hi>covered){covered=span.hi;open=span.openHi;}
       else if(span.hi==covered)open&=span.openHi;
       if(covered==1&&!open)return true;
     }
     return false;
   }
   internal bool Covered(){
     if(!Covers(from,to))return false;
     var a=from;
     for(int i=1;i<=dragSteps;i++){
       var b=Along(from,to,i);
       if(!Covers(a,b))return false;
       a=b;
     }
     return true;
   }
 }
 static DragDisplays previewDisplays;
}
