using System;
using System.Windows;
using System.Windows.Media;

partial class Dive {
 // Virtual monitor records and an in-memory overlay only. No HWND,
 // dispatcher animation, display enumeration or input device.
 public static void CheckCursorGuard(){
   var saved=travel;
   var savedTip=previousTip;
   int revision=cursorLayoutRevision;
   travel=null;
   try{
     var left=new CursorDisplay{monitor=new IntPtr(41),dpiX=120,dpiY=120,
       bounds=new DragBounds{left=-1920,right=0,top=-1080,bottom=0}};
     var goal=new POINT{x=-1920,y=-1080};
     if(!left.Contains(goal)||!left.Contains(new POINT{x=-1,y=-1}))throw new Exception("signed monitor edges");
     foreach(var gap in new[]{new POINT{x=0,y=-100},new POINT{x=-1,y=0},
         new POINT{x=-1921,y=-100},new POINT{x=-1800,y=-1081}}){
       try{
         new CursorTravel(null,Matrix.Identity,goal,gap,165,monitor:p=>left);
         throw new Exception("unlit target accepted");
       }catch(OperationCanceledException){}
     }
     foreach(string mode in new[]{"missing","replacement","bounds","dpiX","dpiY","sample","notice","during","lost tip"}){
       var screen=left;
       bool final=false;
       int writes=0;
       var flight=travel=new CursorTravel(null,Matrix.Identity,goal,goal,0,monitor:p=>{
         if(final&&mode=="during")InvalidateCursorLayout();
         return screen;
       });
       flight.mover=new CursorSurfaceMover{
         active=()=>true,
         position=p=>writes++,
         sample=()=>{
           if(final&&mode=="sample")screen.dpiX=144;
           if(final&&mode=="lost tip")throw new OperationCanceledException();
           return new CursorSurface{tip=goal,corner=goal};
         }
       };
       flight.Advance(0);
       previousTip=DesktopPoint(goal);final=true;
       if(mode=="missing")screen=default(CursorDisplay);
       if(mode=="replacement")screen.monitor=new IntPtr(42);
       if(mode=="bounds")screen.bounds.right=10;
       if(mode=="dpiX")screen.dpiX=144;
       if(mode=="dpiY")screen.dpiY=144;
       if(mode=="notice")InvalidateCursorLayout();
       if(flight.Arrived(goal)||flight.Current)throw new Exception("stale landing accepted: "+mode);
       if((mode=="notice"||mode=="during")&&previousTip.HasValue)throw new Exception("old tip retained");
       screen=left;final=false;
       if(flight.Arrived(goal)||writes!=0)throw new Exception("layout restoration revived old action: "+mode);
     }
     foreach(bool duringMove in new[]{false,true}){
       var screen=left;
       var tip=new POINT{x=-1300,y=-100};
       int writes=0;
       var flight=travel=new CursorTravel(null,Matrix.Identity,tip,goal,165,monitor:p=>screen);
       flight.mover=new CursorSurfaceMover{
         active=()=>true,sample=()=>new CursorSurface{tip=tip,corner=tip},
         position=p=>{writes++;tip=p;screen.dpiY=192;}
       };
       flight.Advance(0);
       if(!duringMove)screen.monitor=IntPtr.Zero;
       if(flight.Reached(goal,165)||flight.Current||writes!=(duringMove?1:0))
         throw new Exception("layout change during final placement accepted");
     }
     var from=new POINT{x=-2000000000,y=1600000000};
     var to=new POINT{x=2000000000,y=-1600000000};
     var right=new CursorDisplay{monitor=new IntPtr(72),dpiX=168,dpiY=168,
       bounds=new DragBounds{left=0,right=int.MaxValue,top=int.MinValue,bottom=0}};
     foreach(int ms in new[]{0,165,265,530}){
       var corner=from;
       double scale=1.25;
       Func<CursorSurface> sample=()=>{
         var offset=CursorOffset(new Matrix(scale,0,0,scale,0,0));
         return new CursorSurface{corner=corner,tip=new POINT{x=corner.x+offset.x,y=corner.y+offset.y}};
       };
       var flight=travel=new CursorTravel(null,Matrix.Identity,from,to,ms,monitor:p=>right);
       flight.mover=new CursorSurfaceMover{active=()=>true,sample=sample,
         position=p=>{corner=p;if(p.x>0)scale=1.75;}};
       var prior=from;
       for(int i=0;i<=64;i++){
         double t=ms*i/64.0;
         flight.Advance(t);
         var tip=sample().tip;
         if(tip.x<prior.x||tip.y>prior.y||tip.x>to.x||tip.y<to.y||Movement(tip,flight.Frame(t)))
           throw new Exception("large signed cursor path escaped its bounds");
         prior=tip;
       }
       if(scale!=1.75||Movement(prior,to)||!flight.Reached(to,ms))throw new Exception("mixed DPI landing");
     }
     Console.WriteLine("PASS cursor target monitor, signed edges, layout and DPI invalidation, 4 large-span mixed-scale paths");
   }finally{
     travel=saved;previousTip=savedTip;cursorLayoutRevision=revision;
   }
 }
}
