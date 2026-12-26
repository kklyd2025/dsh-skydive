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
 static async Task AdjustSlider(Item item,int percent,int token){
   if(percent<0||percent>100||item.kind!="Slider"||item.element==null)throw new Exception("无效的滑块");
   var handle=target;var process=pid;var bounds=view.area;var stamp=LastInput();
   Func<bool> current=()=>token==seq&&target==handle&&pid==process&&LastInput()==stamp&&Bounds(handle)==bounds;
   var range=await Task.Run(()=>{
     object obj;
     if(!item.element.TryGetCurrentPattern(RangeValuePattern.Pattern,out obj))throw new Exception("应用未提供独立滑块控制");
     var pattern=(RangeValuePattern)obj;
     var info=pattern.Current;
     if(info.IsReadOnly||!(info.Maximum>info.Minimum))throw new Exception("滑块不可调节");
     return new{pattern,min=info.Minimum,max=info.Maximum,from=info.Value};
   });
   if(!current())throw new OperationCanceledException();
   var r=item.rect;
   Func<double,Point> at=t=>r.Width>=r.Height?new Point(r.Left+r.Width*t,r.Top+r.Height/2):new Point(r.Left+r.Width/2,r.Bottom-r.Height*t);
   double width=range.max-range.min;
   var start=at((range.from-range.min)/width);
   var end=at(percent/100.0);
   Fly(new Rect(start,new Size(1,1)));
   await Task.Delay(275);
   if(!current()||agent==null)throw new OperationCanceledException();
   var tip=PresentationSource.FromVisual(bar).CompositionTarget.TransformFromDevice.Transform(end);
   agent.BeginAnimation(Window.LeftProperty,Ease(agent.Left,tip.X-42,340));
   agent.BeginAnimation(Window.TopProperty,Ease(agent.Top,tip.Y-42,340));
   await Task.Delay(350);
   if(!current())throw new OperationCanceledException();
   await Task.Run(()=>{
     var c=item.element.Current;
     var now=range.pattern.Current;
     if(c.ProcessId!=process||!c.IsEnabled||c.IsOffscreen||c.IsPassword||c.Name!=item.name||c.BoundingRectangle!=r||
       now.Value!=range.from||now.Minimum!=range.min||now.Maximum!=range.max||now.IsReadOnly)
       throw new Exception("滑块已变化，请重新指定");
     var parent=item.element;
     for(int i=0;i<60&&parent!=null&&parent.Current.NativeWindowHandle!=handle.ToInt32();i++)
       parent=TreeWalker.RawViewWalker.GetParent(parent);
     if(parent==null||parent.Current.NativeWindowHandle!=handle.ToInt32()||!current())throw new OperationCanceledException();
     double goal=range.min+width*percent/100.0;
     range.pattern.SetValue(goal);
     if(Math.Abs(range.pattern.Current.Value-goal)>width*.005)throw new Exception("实际值与目标不一致，请核对滑块");
   });
   if(token==seq)PulseCursor();
 }
}
