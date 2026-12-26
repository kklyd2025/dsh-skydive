using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Automation;

partial class Dive {
 delegate bool Visit(IntPtr h,IntPtr data);
 [DllImport("user32")] static extern bool EnumWindows(Visit callback,IntPtr data);
 static readonly string[] separators={"然后","接着","之后","再帮我","并且","，","。"};
 static string[] Clauses(string s){
   return RawClauses(s).Select(FirstClause).ToArray();
 }
 static string[] RawClauses(string s){
   return s.Split(separators,StringSplitOptions.RemoveEmptyEntries).Where(x=>FirstClause(x).Length>0).ToArray();
 }
 // Keep spaces, punctuation and command words inside quoted file names intact.
 static string Remainder(string text,int count){
   if(count<=0)return text;
   int start=0;
   foreach(Match delimiter in Regex.Matches(text,String.Join("|",separators.Select(Regex.Escape)))){
     if(FirstClause(text.Substring(start,delimiter.Index-start)).Length>0)count--;
     start=delimiter.Index+delimiter.Length;
     if(count==0){
       while(start<text.Length){
         var next=separators.FirstOrDefault(x=>text.IndexOf(x,start,StringComparison.Ordinal)==start);
         if(next==null)break;
         start+=next.Length;
       }
       return text.Substring(start).TrimStart();
     }
   }
   return "";
 }
 static bool HasLocalFiles(string text){
   return DropRequest(text)||Regex.IsMatch(text,@"(?:拖放文件|拖入文件|[A-Za-z]:\\|(?:选中|选择|选好)(?:的)?(?:这些)?文件.*(?:拖到|拖入|投放到|放到))");
 }
 static bool LocalTail(string text){
   return DropRequest(text)||SelectionRequest(text)||LayoutRequest(text);
 }
 static string WindowLabel(string s){
   if(Neighbour(s)!=0||Ordinal(s)!=0)return "";
   var m=Regex.Match(s,@"^(?:切换到|切到|切换至|转到|切换窗口到)[「“""]?(.+?)[」”""]?$");
   return m.Success?m.Groups[1].Value:"";
 }
 static bool MatchesWindow(string name,string label){
   return name.Split(new[]{" - "," — "," – "," | "},StringSplitOptions.None)
     .Concat(new[]{name}).Any(x=>Normal(x).Equals(label,StringComparison.OrdinalIgnoreCase));
 }
 static List<Shared> MatchingWindows(string label){
   label=Normal(label);
   var hits=new List<Shared>();
   if(label.Length<2)return hits;
   EnumWindows((h,unused)=>{
     if(!Eligible(h))return true;
     int process;GetWindowThreadProcessId(h,out process);
     if(pinned&&!shared.Any(w=>w.handle==h&&w.process==process))return true;
     var title=new StringBuilder(512);
     if(GetWindowText(h,title,title.Capacity)>0&&(MatchesWindow(title.ToString(),label)||ClassicNote.MatchesFile(h,title.ToString(),label)))
       hits.Add(new Shared{handle=h,process=process,name=title.ToString()});
     return true;
   },IntPtr.Zero);
   return hits;
 }
 static Shared FindWindow(string label){
   var hits=MatchingWindows(label);
   if(hits.Count>1)throw new Exception("有多个同名窗口，请给出完整标题。");
   return hits.SingleOrDefault();
 }
 static bool ValidWindow(Shared w){
   int process;GetWindowThreadProcessId(w.handle,out process);
   var title=new StringBuilder(512);
   return process==w.process&&Eligible(w.handle)&&GetWindowText(w.handle,title,title.Capacity)>0&&title.ToString()==w.name;
 }
 static bool IsScroll(string s){
   return new[]{"向下滚动","向上滚动","往下滚动","往上滚动","往下滚","往上滚","向上滚","向下滚","下滚","上滚"}.Contains(s);
 }
 // Ask UI Automation for scroll providers directly. Walking every row of
 // a document can take longer than the next spoken clause.
 static View ScrollView(IntPtr handle,int process){
   var area=Bounds(handle);
   var root=AutomationElement.FromHandle(handle);
   if(root.Current.ProcessId!=process)throw new OperationCanceledException();
   var found=new View{area=area,controls=new List<Item>()};
   var providers=root.FindAll(TreeScope.Subtree,new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty,true));
   foreach(AutomationElement a in providers){
     var c=a.Current;
     if(c.ProcessId!=process||c.IsOffscreen||c.IsPassword||!c.IsEnabled)continue;
     object obj;
     if(!a.TryGetCurrentPattern(ScrollPattern.Pattern,out obj)||!((ScrollPattern)obj).Current.VerticallyScrollable)continue;
     var box=c.BoundingRectangle;
     if(box.IsEmpty||box.Width<2||box.Height<2||!area.IntersectsWith(box))continue;
     var parent=a;
     for(int depth=0;depth<45&&parent!=null&&!Automation.Compare(parent,root);depth++){
       if(parent.Current.IsPassword||parent.Current.ProcessId!=process){parent=null;break;}
       parent=TreeWalker.RawViewWalker.GetParent(parent);
     }
     if(parent==null||!Automation.Compare(parent,root))continue;
     found.controls.Add(new Item{element=a,id=found.controls.Count,name="滚动区域",kind="Pane",rect=box});
     if(found.controls.Count>1)break;
   }
   return found;
 }
 static Item Scroller(View v){
   Item hit=null;
   foreach(var x in v.controls){
     object obj;
     if(x.element!=null&&x.element.TryGetCurrentPattern(ScrollPattern.Pattern,out obj)&&((ScrollPattern)obj).Current.VerticallyScrollable){
       if(hit!=null)throw new Exception("有多个可滚动区域，请先明确位置");
       hit=x;
     }
   }
   return hit;
 }
 static bool ScrollNative(Item x,string direction,Func<bool> valid){
   if(x.element==null)return false;
   var parent=x.element;
   for(int i=0;i<25&&parent!=null;i++){
     var c=parent.Current;
     if(c.ProcessId!=pid||c.IsPassword||!c.IsEnabled||c.IsOffscreen)return false;
     object obj;
     if(parent.TryGetCurrentPattern(ScrollPattern.Pattern,out obj)&&((ScrollPattern)obj).Current.VerticallyScrollable){
       if(!valid()||Bounds(target)!=view.area)throw new OperationCanceledException();
       var control=(ScrollPattern)obj;
       double before=control.Current.VerticalScrollPercent;
       if(before<0||!valid())throw new OperationCanceledException();
       if(direction=="up"?before<=0:before>=100)throw new Exception("已到滚动边界");
       control.Scroll(ScrollAmount.NoAmount,direction=="up"?ScrollAmount.LargeDecrement:ScrollAmount.LargeIncrement);
       for(int retry=0;retry<12;retry++){
         if(!valid())throw new OperationCanceledException();
         double after=control.Current.VerticalScrollPercent;
         if(after>=0&&(direction=="up"?after<before:after>before))return true;
         System.Threading.Thread.Sleep(40);
       }
       throw new Exception("无法核对滚动位置，已停止以免重复滚动");
     }
     if(c.NativeWindowHandle==target.ToInt32())break;
     parent=TreeWalker.ControlViewWalker.GetParent(parent);
   }
   return false;
 }
 static string[] route=new string[0];
 static int leg;
 static string CurrentTask(){return leg<route.Length?route[leg]:task;}
 static void BeginRoute(string text){
   var parts=Clauses(text);
   route=new string[0];
   if(parts.Length>0){
     int prefix=Array.FindIndex(parts,s=>WindowLabel(s).Length==0&&!IsScroll(s)&&!SliderRequest(s).Success&&
       !Regex.IsMatch(s,"^(打开|选择|点击|进入|指出|指向|圈出|标出).+"));
     if(prefix<0)route=parts;
     else if(prefix>0)
       route=parts.Take(prefix).Concat(new[]{String.Join("然后",RawClauses(text).Skip(prefix))}).ToArray();
   }
   if(!DropRequest(text)){
     for(int i=1;i<route.Length;i++){
       var tail=Remainder(text,i);
       if(!DropRequest(tail)&&!SelectionRequest(FirstClause(tail))&&!LayoutRequest(FirstClause(tail)))continue;
       route=route.Take(i).Concat(new[]{tail}).ToArray();
       break;
     }
   }
   leg=0;
 }
 static async void FinishLeg(string message){
   if(++leg>=route.Length){last=Clip(last+"\n"+task+" → "+message);End(message);return;}
   status.Text="下一步 · "+CurrentTask();
   int token=seq;Arm(0);
   await Task.Delay(240);
   if(await ReadyForAction(token))Next();
 }
 static bool RouteWindow(){
   if(leg>=route.Length)return false;
   var label=WindowLabel(CurrentTask());
   if(label.Length==0)return false;
   var hits=MatchingWindows(label);
   if(hits.Count>1){
     if(afterTransfer||hits.Count>9)throw new Exception("有多个同名窗口，请给出完整标题。");
     AskWindowNumber(label,hits);
     return true;
   }
   var w=hits.SingleOrDefault();
   if(afterTransfer&&(w==null||batch==null||batch.destination.handle!=w.handle||batch.destination.process!=w.process||!ValidWindow(batch.destination)))
     throw new Exception("填写目标已改变，停止后续导航");
   if(w==null)return false;
   return OfferSwitch(w,label);
 }
 static bool OfferSwitch(Shared w,string label){
   if(target==w.handle&&pid==w.process&&GetForegroundWindow()==target){FinishLeg("已在 "+label);return true;}
   int index=shared.FindIndex(i=>i.handle==w.handle&&i.process==w.process);
   if(index<0){index=shared.Count;shared.Add(w);}else shared[index]=w;
   pending=new Reply{action="switch",window=index};
   status.Text="切换到 "+label;
   if(Check("auto"))AfterDelay(seq);
   else{Btn("approve").Content="确认切换";Panel("controls",true);}
   return true;
 }
}
