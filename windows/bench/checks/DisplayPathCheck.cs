using System;
using System.Collections.Generic;

partial class Dive {
 // Only integer rectangles and identities supplied by this fixture.
 public static void CheckDisplayPath(){
   Func<int,int,POINT> pixel=(x,y)=>new POINT{x=x,y=y};
   Func<int,int,int,int,DragBounds> box=(x,y,r,bottom)=>new DragBounds{left=x,top=y,right=r,bottom=bottom};
   var screens=new Dictionary<IntPtr,DragBounds>();
   Func<POINT,POINT,DragDisplays> bind=(start,end)=>{
     var path=new DragDisplays(start,end,id=>screens.ContainsKey(id)?screens[id]:(DragBounds?)null);
     foreach(var pair in screens)if(!path.Add(pair.Key,pair.Value))throw new Exception("synthetic screen rejected");
     return path;
   };
   int checks=0;
   Action<POINT,POINT,bool> expect=(start,end,allowed)=>{
     if(bind(start,end).Covered()!=allowed||bind(end,start).Covered()!=allowed)
       throw new Exception("screen coverage "+start.x+","+start.y+" -> "+end.x+","+end.y+" expected "+allowed);
     checks+=2;
   };
   var left=new IntPtr(7);var right=new IntPtr(18);var middle=new IntPtr(12);
   var a=pixel(-1920,-50);var b=pixel(1919,49);
   screens[right]=box(1,-100,1920,900);screens[left]=box(-1920,-200,0,100);
   var first=pixel(-1900,2);var last=pixel(1500,2);
   if(!DragPathVisible(first,last,p=>p.x!=0))throw new Exception("gap fixture hit an original sample");
   expect(first,last,false);
   expect(a,b,false);
   screens[middle]=box(0,-100,1,100);
   expect(a,b,true);expect(first,last,true);
   var route=bind(first,last);
   if(!route.Covered()||!route.Current(first,last))throw new Exception("three-screen approval");
   screens[middle]=box(0,3,1,100);
   if(route.Current(first,last))throw new Exception("moved interior screen");
   screens[middle]=box(0,-100,1,100);
   if(route.Current(first,last))throw new Exception("stale approval revived");
   route=bind(first,last);
   screens.Remove(middle);
   if(route.Current(first,last))throw new Exception("missing interior screen");
   screens[right]=box(0,-100,1920,900);
   expect(a,b,true);expect(first,last,true);
   expect(pixel(-1921,0),last,false);
   expect(first,pixel(1920,0),false);
   expect(pixel(-1920,99),pixel(1919,99),true);
   expect(pixel(-1920,100),pixel(1919,100),false);
   screens[right]=box(0,0,1920,900);screens[left]=box(-1920,-900,0,0);
   expect(pixel(-400,-400),pixel(399,399),true);
   screens[left]=box(-1920,0,0,900);screens[right]=box(0,-900,1920,0);
   expect(pixel(-400,399),pixel(399,-400),false);
   // A one-row gap invisible to every old motion sample.
   screens[left]=box(-2000,-2000,2000,0);screens[right]=box(-2000,1,2000,2000);
   expect(pixel(10,-1900),pixel(10,1500),false);
   screens[left]=box(Int32.MinValue,-100,0,100);screens[right]=box(0,-100,Int32.MaxValue,100);
   expect(pixel(Int32.MinValue,0),pixel(Int32.MaxValue-1,0),true);
   screens[right]=box(1,-100,Int32.MaxValue,100);
   expect(pixel(Int32.MinValue,0),pixel(Int32.MaxValue-1,0),false);
   // Every internal split in both directions, independent of packet spacing.
   for(int x=-64;x<=64;x++){
     screens[left]=box(-512,-100,x,100);screens[right]=box(x,-100,512,100);
     expect(pixel(-511,10),pixel(511,-10),true);
     screens[right]=box(x+1,-100,512,100);
     expect(pixel(-511,10),pixel(511,-10),false);
   }
   Console.WriteLine("PASS continuous display path checks="+checks+" one-pixel gaps, signed seams, corner ownership, missing and moved middle display");
 }
}
