using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;

partial class Dive {
 const string PutVerb=@"(?:复制到|粘贴到|填到|填入|填写到|放到|贴到|拖到|拖入|写入|追加到|另起一行追加到)";
 sealed class SelectionBatch {
   public List<SelectionPlan> plans=new List<SelectionPlan>();
   public int next;
   public string[] navigation=new string[0];
   public Shared destination;
 }
 static SelectionBatch batch;
 static bool afterTransfer;
 // A denied switch must never re-submit the original transfer or let a
 // navigation-only continuation fall back to a model-generated action.
 static bool WrittenNavigationNeedsFocus(){
   return afterTransfer&&batch!=null&&batch.destination!=null&&selection==null&&
     batch.plans.Count==0&&leg==0&&route.Length>1&&WindowLabel(route[0]).Length>0&&
     (!Check("auto")||route.Skip(1).Any(IsScroll));
 }
 static bool ContinueWrittenNavigation(Shared exact){
   if(!afterTransfer||batch==null||batch.destination==null||batch.plans.Count!=0||
      selection!=null||leg!=0||route.Length<2||WindowLabel(route[0]).Length==0||
      exact==null||exact.handle!=batch.destination.handle||exact.process!=batch.destination.process||
      exact.name!=batch.destination.name||!route.SequenceEqual(batch.navigation))return false;
   waitingFocus=null;focusTail=null;background=null;
   Select(exact);leg=1;steps.Add("切换到 "+exact.name);
   return true;
 }
 static void ResumeWrittenNavigation(Shared destination){
   if(DateTime.UtcNow>=focusUntil||!ValidWindow(destination)){
     End("已填写，等待已超时或目标窗口已改变");return;
   }
   try{
     var exact=FindWindow(WindowLabel(CurrentTask()));
     if(FrontApp()!=destination.handle){
       status.Text="已填写，请先切到「"+destination.name+"」再继续";return;
     }
     if(!ContinueWrittenNavigation(exact)){End("已填写，无法确认原目标，已停止导航");return;}
     Next();
   }catch(Exception){End("已填写，无法核对目标，已停止导航");}
 }
 // A refused last switch leaves no writes or navigation to replay. Observe
 // only the requested destination, and only while this exact pause is live.
 static async void WaitForWrittenWindow(Shared destination){
   if(!afterTransfer||batch==null||batch.plans.Count!=0||selection!=null||
      leg+1!=route.Length||WindowLabel(CurrentTask()).Length==0||
      destination.handle!=batch.destination.handle||destination.process!=batch.destination.process){
     Pause("窗口未切换，请核对目标");return;
   }
   background=null;
   Pause("已填写并核对。60 秒内切到「"+destination.name+"」即可完成，也可重试切换");
   var until=DateTime.UtcNow.AddSeconds(60);
   Btn("approve").Content="重试切换";
   var token=seq;
   int stable=0;
   while(true){
     await Task.Delay(140);
     if(token!=seq||!paused||!busy||!bar.IsVisible||!afterTransfer)return;
     if(DateTime.UtcNow>=until){End("已填写，等待切换超时");return;}
     try{
       if(!ValidWindow(destination)){End("已填写，目标窗口已改变，停止切换");return;}
       if(GetForegroundWindow()!=destination.handle||input.Text.Length!=0||MousePressed()){
         stable=0;continue;
       }
       if(++stable<2)continue;
       var exact=FindWindow(WindowLabel(CurrentTask()));
       if(exact==null||exact.handle!=destination.handle||exact.process!=destination.process||
          GetForegroundWindow()!=destination.handle||!ValidWindow(batch.destination)){
         End("已填写，无法确认目标窗口");return;
       }
       paused=false;Select(destination);FinishLeg("已填写并核对，已切换到 "+destination.name);return;
     }catch(Exception){End("已填写，无法核对当前窗口");return;}
   }
 }
 static string[] TransferParts(string text){
   return Regex.Split(Normal(text),@"[，,。]*(?:然后|接着|之后|再帮我|并且|[，,。])(?:再)?")
     .Where(s=>s.Length>0).ToArray();
 }
 static void PresentTransfer(){
   var plan=batch.plans[batch.next];
   if(plan.started)throw new Exception("已尝试上次写入，为避免重复请先检查目标");
   selection=plan;pending=new Reply{action="selection"};confirmingWrite=false;
   var count=batch.plans.Count;
   var progress=count==1?"":(batch.next+1)+" / "+count+"  ·  ";
   var verb=plan.append?(plan.newLine?"另起一行追加":"追加"):plan.old.Length>0?"替换原有 "+plan.old.Length+" 字":"填入";
   status.Text=progress+"从「"+plan.from.name+"」"+verb+" → 「"+plan.to.name+"」"+plan.field.name+
     (batch.navigation.Length>0?"\n填写后还将"+String.Join("，",batch.navigation):"")+
     "\n不按回车。请核对以下 "+plan.text.Length+" 字\n"+plan.text;
   Btn("approve").Content=plan.append?"确认追加":plan.old.Length>0?"确认替换":"确认填写";
   Panel("controls",true);
 }
 static async Task PreviewSelection(int token){
   if(batch!=null){PresentTransfer();return;}
   var parts=TransferParts(task);
   if(parts.Length==0||parts.Length>24)throw new Exception("请指定 1 至 24 步操作");
   var first=Regex.Match(parts[0],@"^(?:请)?(?:帮我)?(?:把|将)?(?:(?<from>.+?)(?:里|中|上|的))??(?:当前)?"+SelectionNoun+@"(?<tail>"+PutVerb+@".+)$");
   if(!first.Success)throw new Exception("请说“把选中的文字填到目标窗口的备注”");
   var name=first.Groups["from"].Value;
   var from=name==""||name=="这"||name=="这里"||name=="当前窗口"||name=="当前应用"?CurrentSource():FindWindow(name);
   if(from==null)throw new Exception("未找到来源窗口");
   parts[0]=first.Groups["tail"].Value;
   var prepared=new SelectionBatch();
   foreach(var part in parts){
     int index=prepared.plans.Count;
     if(index>0&&WindowLabel(part)!=""){
       var dest=FindWindow(WindowLabel(part));
       if(dest==null||!prepared.plans.Any(p=>p.to.handle==dest.handle&&p.to.process==dest.process))
         throw new Exception("填写后请切换到本次填写的窗口");
       prepared.destination=dest;
       prepared.navigation=parts.Skip(index).ToArray();
       if(prepared.navigation.Skip(1).Any(s=>!Regex.IsMatch(s,@"^(?:选择|打开|进入|点击).+$")&&!IsScroll(s)))
         throw new Exception("填写后仅支持切换到目标窗口并选择标签或滚动");
       break;
     }
     var match=Regex.Match(part,@"^(?:再|并)?(?<verb>"+PutVerb+@")(?<to>.+?)(?:的(?<field>.+))?$");
     if(!match.Success)throw new Exception("请用“然后追加到窗口名的备注”指定下一个目标");
     var to=FindWindow(match.Groups["to"].Value);
     if(to==null)throw new Exception("未找到第 "+(index+1)+" 个目标窗口");
     var label=match.Groups["field"].Value;
     if(label=="输入框"||label=="文本框")label="";
     var work=Task.Run(()=>ReadSelection(from,to,label));
     if(await Task.WhenAny(work,Task.Delay(8000))!=work)throw new Exception("读取选区超时");
     var plan=await work;
     if(token!=seq)return;
     if(index>0&&!SameSource(prepared.plans[0],plan))throw new Exception("来源选区发生变化，请重新指定");
     if(prepared.plans.Any(x=>x.to.handle==to.handle&&x.fieldId.SequenceEqual(plan.fieldId)))
       throw new Exception("同一输入框重复出现，请核对目标");
     plan.append=match.Groups["verb"].Value.EndsWith("追加到");
     plan.newLine=match.Groups["verb"].Value.StartsWith("另起一行");
     plan.output=plan.append?plan.old+(plan.newLine&&plan.old.Length>0?Environment.NewLine:"")+plan.text:plan.text;
     if(plan.targetNote!=null){
       // Preserve existing file text and normalize only newly inserted line breaks.
       var prefix=plan.append?plan.old:"";
       plan.output=prefix+Regex.Replace(plan.output.Substring(prefix.Length),@"\r\n|\r|\n",Environment.NewLine);
     }
     prepared.plans.Add(plan);
   }
   if(token!=seq)return;
   batch=prepared;PresentTransfer();
 }
 static bool SameSource(SelectionPlan a,SelectionPlan b){
   return a.sourceId.SequenceEqual(b.sourceId)&&a.text==b.text&&a.source.rect==b.source.rect;
 }
 static void PausedTransfer(){
   status.Text="已暂停 · 已核对 "+batch.next+" 处，继续时只处理剩余步骤";
   Btn("approve").Content="继续";Panel("controls",true);
 }
 static void AdvanceTransfer(){
   selection=null;ClearMarkers();
   if(++batch.next<batch.plans.Count){if(paused)PausedTransfer();else PresentTransfer();return;}
   var completed=batch.next;
   if(batch.destination==null){
     End("已填写并核对"+(completed>1?" "+completed+" 处":"")+"，未按回车");return;
   }
   if(!ValidWindow(batch.destination)){End("已填写，目标窗口已变化，停止后续导航");return;}
   batch.plans.Clear();
   route=batch.navigation.ToArray();leg=0;task=String.Join("然后",route);
   afterTransfer=true;steps.Clear();confirmingWrite=false;if(paused)PausedTransfer();else Next();
 }
}
