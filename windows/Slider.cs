using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;

partial class Dive {
 static Match SliderRequest(string command){
   return Regex.Match(Normal(command),@"^(?:请)?(?:帮我)?(?:把|将)?(.+?)滑块(?:设置为|调到|调至|拉到|拖到|拖至|设为)(?:百分之)?([0-9]{1,3})[%％]?$");
 }
 static Reply SliderCommand(string command,List<Item> controls){
   var match=SliderRequest(command);
   if(!match.Success)return null;
   int percent=int.Parse(match.Groups[2].Value);
   if(percent>100)return new Reply{action="answer",message="滑块位置应在 0% 到 100% 之间。"};
   var name=match.Groups[1].Value;
   var options=controls.Where(x=>x.kind=="Slider"&&(Normal(x.name)==name||Normal(x.name)==name+"滑块")).ToArray();
   if(options.Length!=1)return new Reply{action="answer",message="未找到唯一的「"+name+"」滑块。"};
   return new Reply{action="range",id=options[0].id,text=percent+"%",message="只调整该滑块，不移动系统鼠标。"};
 }
 internal sealed class SliderRange {
   public IntPtr window;
   public int process;
   public int[] runtime;
   public Rect bounds;
   public string label;
   public double min,max,value;
   internal SliderRange Snapshot(){
     var copy=(SliderRange)MemberwiseClone();
     copy.runtime=runtime==null?null:(int[])runtime.Clone();
     return copy;
   }
   public bool Valid(){
     return runtime!=null&&runtime.Length>0&&max>min&&!double.IsInfinity(max-min)&&value>=min&&value<=max;
   }
   public bool SameControl(SliderRange other){
     return other!=null&&Valid()&&other.Valid()&&window==other.window&&process==other.process&&
       bounds==other.bounds&&label==other.label&&runtime.SequenceEqual(other.runtime)&&min==other.min&&max==other.max;
   }
   public bool Matches(SliderRange other){return SameControl(other)&&value==other.value;}
   public double Goal(int percent){
     if(!Valid()||percent<0||percent>100)throw new Exception("无效的滑块范围");
     return percent==0?min:percent==100?max:min+(max-min)*(percent/100.0);
   }
 }
 static void CheckSliderRead(Func<bool> live){
   if(live!=null&&!live())throw new OperationCanceledException();
 }
 static SliderRange ReadSlider(Item item,IntPtr handle,int process,Action<RangeValuePattern> capture=null,Func<bool> live=null){
   CheckSliderRead(live);
   if(item.kind!="Slider"||item.element==null||!PlainField(item,process))return null;
   var parent=item.element;
   for(int i=0;parent!=null;i++){
     CheckSliderRead(live);
     if(parent.Current.NativeWindowHandle==handle.ToInt32())break;
     if(i==60)return null;
     CheckSliderRead(live);
     parent=TreeWalker.RawViewWalker.GetParent(parent);
   }
   CheckSliderRead(live);
   object obj;
   if(parent==null||!item.element.TryGetCurrentPattern(RangeValuePattern.Pattern,out obj))return null;
   CheckSliderRead(live);
   var pattern=(RangeValuePattern)obj;
   var info=pattern.Current;
   if(info.IsReadOnly)return null;
   CheckSliderRead(live);
   var range=new SliderRange{window=handle,process=process,bounds=item.rect,label=item.originalName??item.name,
     runtime=item.element.GetRuntimeId()};
   CheckSliderRead(live);
   range.min=info.Minimum;
   CheckSliderRead(live);
   range.max=info.Maximum;
   CheckSliderRead(live);
   range.value=info.Value;
   CheckSliderRead(live);
   if(!range.Valid())return null;
   if(capture!=null)capture(pattern);
   return range;
 }
 static Task<SliderRange> InspectSlider(int token,Item item,IntPtr handle,int process){
   return ReadMotion(token,stop=>ReadDragProvider(live=>ReadSlider(item,handle,process,live:live),stop:stop));
 }
 static POINT SliderPoint(Rect area,double fraction){
   if(!(fraction>=0&&fraction<=1))throw new Exception("滑块位置超出范围");
   int offset=(int)Math.Round(fraction*1000);
   bool horizontal=area.Width>=area.Height;
   return new POINT{x=DragPixel(area.Left,area.Width,horizontal?offset:500),
     y=DragPixel(area.Top,area.Height,horizontal?500:1000-offset)};
 }
 static void CommitSlider(Item item,SliderRange approved,int percent,Func<bool> current,Func<bool> landing=null){
   if(approved==null||!current())throw new OperationCanceledException();
   if(landing!=null&&(!landing()||!current()))throw new OperationCanceledException();
   RangeValuePattern writer=null;
   var fresh=ReadSlider(item,approved.window,approved.process,p=>writer=p,current);
   if(!approved.Matches(fresh))throw new Exception("滑块已变化，请重新指定");
   double goal=approved.Goal(percent);
   // Landing checks can dispatch a rename, layout change or replacement
   // even when the old provider continues to report the approved value.
   if(landing!=null&&(!landing()||!approved.Matches(ReadSlider(item,approved.window,approved.process,p=>writer=p,current))))
     throw new OperationCanceledException();
   if(!current())throw new OperationCanceledException();
   if(goal!=approved.value){
     try{writer.SetValue(goal);}catch(Exception){/* A provider may throw after committing. Verify once. */}
   }
   if(!current())throw new OperationCanceledException();
   var actual=ReadSlider(item,approved.window,approved.process,live:current);
   if(!approved.SameControl(actual)||goal!=approved.value&&actual.value==approved.value||
      Math.Abs(actual.value-goal)>(approved.max-approved.min)*.005)
     throw new Exception("实际值与目标不一致，请核对滑块");
   if(landing!=null&&(!landing()||!actual.Matches(ReadSlider(item,approved.window,approved.process,live:current))))
     throw new OperationCanceledException();
   if(!current())throw new OperationCanceledException();
 }
 static async Task AdjustSlider(Item item,int percent,int token,SliderRange approved,PageRead scope){
   if(approved==null||!confirmingWrite)throw new Exception("请重新确认滑块");
   var handle=target;var process=pid;var bounds=view.area;var stamp=baseline;var focus=GetForegroundWindow();
   Func<bool> current=()=>scope.Current()&&token==seq&&busy&&!paused&&target==handle&&pid==process&&
     focus!=IntPtr.Zero&&GetForegroundWindow()==focus&&LastInput()==stamp&&!MousePressed()&&Bounds(handle)==bounds&&CanCommit(token);
   if(!current())throw new OperationCanceledException();
   var range=await InspectSlider(token,item,handle,process);
   if(!current())throw new OperationCanceledException();
   if(!approved.Matches(range))throw new Exception("确认期间滑块已改变，请重新指定");
   var start=SliderPoint(item.rect,(range.value-range.min)/(range.max-range.min));
   var end=SliderPoint(item.rect,percent/100.0);
   int flight=ActionFlight;
   Fly(new Rect(start.x,start.y,0,0),flight:flight);
   var pickup=travel;
   await pickup.WaitForArrival();
   if(!current())throw new OperationCanceledException();
   RequireArrival(pickup,start);
   Glide(start,end,0,flight);
   var drop=travel;
   await drop.WaitForArrival();
   if(!current())throw new OperationCanceledException();
   var landed=BindLanding(drop,end);
   if(!scope.Valid())throw new Exception("滑块确认后输入或共享条件已变化，请重新指定");
   await CommitMotion(token,stop=>BoundedDragWrite(current,valid=>CommitSlider(item,approved,percent,valid,landed),stop));
   if(!scope.Valid()||!drop.Arrived(end)||!current())throw new Exception("滑块操作已发出，请核对应用中的结果");
   if(token==seq)PulseCursor();
 }
}
