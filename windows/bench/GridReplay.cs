using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;

// No capture, model, real pointer or user32 input. Only the game checks
// hidden hazards. The test planner receives a copy of the public cells.
partial class Dive {
 const int coveredCell=-1,flaggedCell=-2;
 static IEnumerable<int> AroundCell(int i){
   for(int row=Math.Max(0,i/9-1);row<=Math.Min(8,i/9+1);row++)
     for(int col=Math.Max(0,i%9-1);col<=Math.Min(8,i%9+1);col++)
       if(9*row+col!=i)yield return 9*row+col;
 }
 static string CellLabel(int i){return "第"+(1+i/9)+"行第"+(1+i%9)+"列";}
 static int ChooseCell(int[] publicCells,out bool flag){
   flag=false;
   if(publicCells.All(x=>x==coveredCell))return 0; // designated safe entrance
   for(int i=0;i<81;i++){
     if(publicCells[i]<0)continue;
     var neighbors=AroundCell(i);
     var left=neighbors.Where(j=>publicCells[j]==coveredCell).ToArray();
     int remaining=publicCells[i]-neighbors.Count(j=>publicCells[j]==flaggedCell);
     if(remaining<0||remaining>left.Length)throw new Exception("inconsistent public counts");
     if(left.Length>0&&(remaining==0||remaining==left.Length)){
       flag=remaining>0;
       return left[0];
     }
   }
   throw new Exception("no provable move, refusing to guess");
 }
 sealed class GridTarget {
   readonly HashSet<int> hazards=new HashSet<int>{7,14,19,40,43,44,46,66,78,80};
   readonly int[] cells=Enumerable.Repeat(coveredCell,81).ToArray();
   int held,at;
   internal int Opens,Flags;
   internal int[] Read(){return (int[])cells.Clone();}
   internal bool Complete{get{return held==0&&cells.All(x=>x!=coveredCell)&&
     cells.Count(x=>x>=0)==71&&Flags==10&&hazards.All(i=>cells[i]==flaggedCell);}}
   void Open(int i){
     if(cells[i]!=coveredCell)return;
     if(hazards.Contains(i))throw new Exception("hazard opened "+i);
     cells[i]=AroundCell(i).Count(hazards.Contains);
     if(cells[i]==0)foreach(int j in AroundCell(i))Open(j);
   }
   internal void Input(uint code,int cell){
     if(code==2||code==8){
       if(held!=0||cells[cell]!=coveredCell)throw new Exception("duplicate input");
       held=(int)code;at=cell;return;
     }
     if(held==0||code!=held*2||at!=cell)throw new Exception("unpaired button");
     held=0;
     if(code==16){cells[cell]=flaggedCell;Flags++;}
     else{Open(cell);Opens++;}
   }
 }
 static void RunGrid(int scale,int x,int y,bool image){
   int pitch=23*scale/100;
   int left=x+31,top=y+67;
   var area=new Rect(x,y,pitch*9+75,pitch*9+101);
   var board=new GridTarget();
   var cells=new List<Item>();
   for(int i=0;i<81;i++)cells.Add(new Item{id=i,kind="Button",name=CellLabel(i),
     rect=new Rect(left+i%9*pitch+1,top+i/9*pitch+1,pitch-2,pitch-2)});
   view=new View{area=area,controls=cells};
   var times=new List<double>();
   int moves=0,cancelled=0,checkpoints=0,stepsInRequest=0;
   string mode=image?"box":"id";
   for(;!board.Complete&&moves<81;moves++){
     if(image&&ReachedStepLimit(stepsInRequest)){
       // Only the offline fixture starts another batch. Never auto-resume
       // an actual controller when it reaches its per-request action cap.
       checkpoints++;stepsInRequest=0;
     }
     bool flag;
     int wanted=ChooseCell(board.Read(),out flag);
     string command=(flag?"右键点击":"点击")+CellLabel(wanted);
     long start=Stopwatch.GetTimestamp();
     // A local text command or a synthetic screenshot reply. The latter
     // deliberately crosses the same JSON and 0..1000 coordinate boundary.
     var a=image?json.Deserialize<Reply>(json.Serialize(new{action=flag?"right":"click",id=-1,
       box=Region(cells[wanted].rect,area)})):Direct(command,cells,0);
     if(a==null||a.action!=(flag?"right":"click"))throw new Exception("wrong verb "+command);
     var item=Resolve(a);
     a.requiresPointer=NeedsSystemPointer(a.action,item.element!=null);
     bool offered=OffersSystemPointer(a.action,item,false);
     bool consent=PointerConsent(true,true,offered,true);
     if(!a.requiresPointer||SafeNavigation(a,item,command)||CanApprovePreview(a,false,a,false,true,true)||
        CanApprovePreview(a,true,null,true,true,PointerConsent(true,true,offered,false))||
        CanApprovePreview(a,true,null,true,true,PointerConsent(false,true,offered,true))||
        !CanApprovePreview(a,true,null,true,false,consent))throw new Exception("single-step consent");
     var p=DragPoint(item.rect);
     // Independently hit-test the resulting integer pixel, including gutters.
     int dx=p.x-left,dy=p.y-top;
     if(dx<0||dy<0||dx>=9*pitch||dy>=9*pitch||dx%pitch==0||dy%pitch==0||
        dx%pitch==pitch-1||dy%pitch==pitch-1)throw new Exception("outside tile");
     int hit=9*(dy/pitch)+dx/pitch;
     if(hit!=wanted)throw new Exception("wrong tile "+hit+" wanted "+wanted);
     int events=0,pairs=0;
     Action<uint,int> emit=(code,data)=>{
       if(data!=0||code!=(flag?(events==0?8u:16u):(events==0?2u:4u)))throw new Exception("wrong button");
       events++;board.Input(code,hit);
     };
     if(moves==7){
       try{EmitPointerInput(a,()=>false,emit,()=>pairs++);throw new Exception("ignored stop");}
       catch(OperationCanceledException){cancelled++;}
       if(events!=0||pairs!=0)throw new Exception("cancelled input leaked");
       continue;
     }
     EmitPointerInput(a,()=>true,emit,()=>pairs++);
     stepsInRequest++;
     if(events!=2||pairs!=1)throw new Exception("extra or missing event");
     double ms=(Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency;
     times.Add(ms);
     if(image&&scale==125)Console.WriteLine("step={0} action={1} target={2} hit={3} pixel={4},{5} logicMs={6:F4}",
       times.Count,a.action,CellLabel(wanted),CellLabel(hit),p.x,p.y,ms);
   }
   if(!board.Complete||cancelled!=1||board.Opens!=38||board.Opens+board.Flags!=times.Count||bar.IsVisible||
      checkpoints!=(image?1:0)||!ReachedStepLimit(24)||ReachedStepLimit(23))
     throw new Exception("unfinished board or visible window");
   times.Sort();
   Console.WriteLine("PASS grid path={0} scale={1} origin={2},{3} opened=71 flags={4} left={5} right={4} cancelled={6} wrong=0 logicMsP50={7:F4} logicMsMax={8:F4} simulatedRequests={9}",
     mode,scale,x,y,board.Flags,board.Opens,cancelled,times[(times.Count-1)/2],times.Last(),image?1+checkpoints:times.Count);
 }
 public static void CheckGrid(string xaml){
   bar=(Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   Combo("vision").SelectedIndex=2;
   foreach(bool image in new[]{false,true}){
     RunGrid(100,21,37,image);
     RunGrid(125,-1351,43,image);
     RunGrid(150,-211,-751,image);
     RunGrid(200,1951,-73,image);
   }
   var events=new List<uint>();
   try{
     EmitPointerInput(new Reply{action="double"},()=>events.Count==0,(code,data)=>events.Add(code),()=>{});
     throw new Exception("double click ignored cancellation");
   }catch(OperationCanceledException){}
   if(!events.SequenceEqual(new uint[]{2,4}))throw new Exception("missing release or extra click");
   foreach(var direction in new[]{"up","down"}){
     int sent=0,amount=0;
     EmitPointerInput(new Reply{action="scroll",text=direction},()=>true,
       (code,data)=>{if(code!=2048)throw new Exception("scroll button");amount+=data;},()=>sent++);
     if(sent!=1||amount!=(direction=="up"?360:-360))throw new Exception("scroll mapping");
   }
   Console.WriteLine("PASS paired release, cancellation before second click, both scroll directions. In-memory transport only.");
 }
}
