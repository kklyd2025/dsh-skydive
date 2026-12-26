using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Automation;

partial class Dive {
 sealed class SelectionPlan {
   public Shared from,to;
   public Item source,field;
   public int[] sourceId,fieldId;
   public string text,old,label,output;
   public bool append,newLine,started;
   public IntPtr confirmedFront;
   public volatile bool dispatched;
   public ValuePattern writer;
   public ClassicNote sourceNote,targetNote;
   public string CurrentValue(){return targetNote==null?writer.Current.Value:targetNote.Read(9000);}
 }
 static SelectionPlan selection;
 const string SelectionNoun=@"(?:(?:我)?(?:选中|选择|选取|选定|选的)(?:的)?(?:这段|这些)?(?:文字|文本|内容|话)|(?:这段|这些)(?:文字|文本|内容|话)|这句话|这段(?=复制到|粘贴到|填到|填入|追加到|写入|放到))";
 static bool SelectionRequest(string text){
   return Regex.IsMatch(Normal(text),SelectionNoun+@".*(?:追加|填|复制|粘贴|贴到|拖|放到|写入)");
 }
 static Shared CurrentSource(){
   if(!Eligible(target))throw new Exception("请先选中文字并唤出浮条，或说出来源窗口名");
   var name=new StringBuilder(512);
   GetWindowText(target,name,name.Capacity);
   var w=new Shared{handle=target,process=pid,name=name.ToString()};
   if(!ValidWindow(w))throw new Exception("来源窗口已改变");
   return w;
 }
 static bool PlainField(Item item,int process){
   var c=item.element.Current;
   return c.ProcessId==process&&!c.IsPassword&&c.IsEnabled&&!c.IsOffscreen&&
     !Regex.IsMatch(item.name,@"密码|口令|验证码|密钥|password|passcode|secret|token|private key",RegexOptions.IgnoreCase);
 }
 static SelectionPlan ReadSelection(Shared from,Shared to,string label){
   if(!ValidWindow(from)||!ValidWindow(to)||from.handle==to.handle)
     throw new Exception("请确认来源和目标是两个可见的不同窗口");
   var plan=new SelectionPlan{from=from,to=to,label=label};
   plan.sourceNote=ClassicNote.Open(from);
   if(plan.sourceNote!=null){
     plan.source=plan.sourceNote.Field;plan.sourceId=plan.sourceNote.Id;
     plan.text=plan.sourceNote.SelectedText();
   }else foreach(var x in Scan(from.handle,from.process,true)){
     if((x.kind!="Edit"&&x.kind!="Document")||!PlainField(x,from.process))continue;
     object pattern;
     if(!x.element.TryGetCurrentPattern(TextPattern.Pattern,out pattern))continue;
     var ranges=((TextPattern)pattern).GetSelection();
     foreach(var range in ranges){
       var text=range.GetText(4097);
       if(String.IsNullOrWhiteSpace(text))continue;
       if(text.Length>4096)throw new Exception("选中文字超过 4096 字，请缩小选区");
       if(plan.source!=null)throw new Exception("有多个选区，请只保留一处");
       plan.source=x;plan.sourceId=x.element.GetRuntimeId();plan.text=text;
     }
   }
   if(plan.source==null)throw new Exception("没有可读取的选中文字，请检查来源应用是否支持辅助功能");
   plan.targetNote=ClassicNote.Open(to);
   if(plan.targetNote!=null){
     if(label!=""&&label!="正文"&&label!="编辑区")throw new Exception("请指定记事本正文");
     plan.field=plan.targetNote.Field;plan.fieldId=plan.targetNote.Id;
     plan.old=plan.targetNote.Read(4096);
     return plan;
   }
   var fields=Scan(to.handle,to.process).Where(x=>x.kind=="Edit"&&PlainField(x,to.process)&&
     (label==""||Normal(x.name)==label)).Take(2).ToArray();
   if(fields.Length!=1)throw new Exception(fields.Length==0?"没有找到可用的目标输入框":"有多个匹配项，请指定唯一输入框名称");
   plan.field=fields[0];plan.fieldId=plan.field.element.GetRuntimeId();
   object value;
   if(!plan.field.element.TryGetCurrentPattern(ValuePattern.Pattern,out value)||(plan.writer=(ValuePattern)value).Current.IsReadOnly)
     throw new Exception("目标输入框不支持独立填写");
   plan.old=plan.writer.Current.Value;
   if(plan.old.Length>4096)throw new Exception("目标已有大量内容，请先检查输入框");
   return plan;
 }
 static void VerifyTransferSource(SelectionPlan plan,SelectionPlan fresh){
   if(fresh.sourceNote!=null){
     if(fresh.sourceNote.SelectedText()!=plan.text)throw new Exception("记事本选区已变化");
     return;
   }
   var source=fresh.source;
   if(!PlainField(source,plan.from.process)||!source.element.GetRuntimeId().SequenceEqual(plan.sourceId))
     throw new Exception("来源控件已变化，未写入");
   var pattern=(TextPattern)source.element.GetCurrentPattern(TextPattern.Pattern);
   var texts=pattern.GetSelection().Select(r=>r.GetText(4097)).Where(t=>!String.IsNullOrWhiteSpace(t)).Take(2).ToArray();
   if(texts.Length!=1||texts[0]!=plan.text)throw new Exception("来源选区已变化，未写入");
 }
 static void CommitTransferField(SelectionPlan plan,SelectionPlan fresh,Func<bool> valid){
   if(plan.dispatched||!valid())throw new OperationCanceledException();
   VerifyTransferSource(plan,fresh);
   if(!PlainField(fresh.field,plan.to.process)||!fresh.field.element.GetRuntimeId().SequenceEqual(plan.fieldId)||
      fresh.writer.Current.IsReadOnly||fresh.writer.Current.Value!=plan.old)
     throw new Exception("输入框已变化，未写入");
   if(!valid())throw new OperationCanceledException();
   plan.dispatched=true;
   fresh.writer.SetValue(plan.output);
 }
 static async Task SendSelection(SelectionPlan plan,int token){
   if(plan==null||batch==null||plan.started||!confirmingWrite)throw new Exception("请先确认选中文字");
   var inputStamp=baseline;
   var focus=GetForegroundWindow();
   int owner;
   if(focus==IntPtr.Zero||GetWindowThreadProcessId(focus,out owner)==0){
     Pause("前台窗口不稳定，未填写");return;
   }
   plan.confirmedFront=focus;
   bool wantsTarget=batch.next+1==batch.plans.Count&&batch.destination!=null&&batch.destination.handle==plan.to.handle;
   bool focusTaken=false;
   int flight=ActionFlight;
   Fly(plan.source.rect,flight:flight);await Task.Delay(flight+20);
   if(seq!=token)return;
   PulseCursor();await Task.Delay(100);
   if(seq!=token)return;
   Fly(plan.field.rect,flight:flight);await Task.Delay(flight+25);
   if(seq!=token)return;
   if(GetForegroundWindow()!=focus){Pause("前台窗口已切换，未填写");return;}
   var check=Task.Run(()=>ReadSelection(plan.from,plan.to,plan.label));
   if(await Task.WhenAny(check,Task.Delay(8000))!=check)throw new Exception("检查选区超时，未写入");
   var fresh=await check;
   if(seq!=token)return;
   if(plan.text!=fresh.text||plan.old!=fresh.old||!plan.sourceId.SequenceEqual(fresh.sourceId)||
      !plan.fieldId.SequenceEqual(fresh.fieldId)||plan.field.rect!=fresh.field.rect||plan.source.rect!=fresh.source.rect)
     throw new Exception("选区或目标已变化，未写入");
   plan.started=true;
   uint afterSet=inputStamp,afterRead=inputStamp;
   POINT before;GetCursorPos(out before);
   var write=Task.Run(()=>{
     try{
       if(seq!=token||LastInput()!=inputStamp||MousePressed()||GetForegroundWindow()!=focus||!ValidWindow(plan.from)||!ValidWindow(plan.to))
         throw new OperationCanceledException();
       if(fresh.targetNote!=null){
         VerifyTransferSource(plan,fresh);
         fresh.targetNote.Write(plan,()=>seq==token&&LastInput()==inputStamp&&!MousePressed()&&GetForegroundWindow()==focus&&ValidWindow(plan.from));
       }else{
         CommitTransferField(plan,fresh,()=>seq==token&&LastInput()==inputStamp&&!MousePressed()&&
           GetForegroundWindow()==focus&&ValidWindow(plan.from)&&ValidWindow(plan.to));
         afterSet=LastInput();
         focusTaken=focus!=plan.to.handle&&GetForegroundWindow()==plan.to.handle;
       }
     }catch(Exception){
       // An editor can return an error after committing. Only read back, never replay.
       if(!plan.dispatched)throw;
     }
     bool matches=fresh.CurrentValue()==plan.output;
     afterRead=LastInput();
     return matches;
   });
   bool ok=false;
   try{
     if(await Task.WhenAny(write,Task.Delay(11000))!=write){
       if(selection==plan)End("未能及时核对写入，已停止，请检查目标");
       return;
     }
     ok=await write;
   }catch(Exception){
     if(selection!=plan)return;
     if(!plan.dispatched){
       plan.started=false;
       if(!paused)throw;
       status.Text="已暂停 · 本次未写入，继续后重新确认";Panel("controls",true);return;
     }
   }
   // A pause invalidates further actions but the same pending write may still
   // complete. Stop or a new command clears the plan and discards its result.
   if(selection!=plan||batch==null||!busy||(seq!=token&&!paused))return;
   if(!ok){End("已发出填写请求，无法核对，请检查目标");return;}
   // Some accessibility providers activate their own window in SetValue.
   // Return only that handoff, never a subsequent switch to another app.
   int currentOwner;
   if(focusTaken&&!wantsTarget&&afterSet==inputStamp&&!paused&&token==seq&&
      (focus==hwnd?bar.IsVisible:Eligible(focus))&&GetWindowThreadProcessId(focus,out currentOwner)!=0&&
      currentOwner==owner&&ValidWindow(plan.to)&&GetForegroundWindow()==plan.to.handle&&
      LastInput()==inputStamp&&!MousePressed()){
     bool accepted=SetForegroundWindow(focus);
     // Foreground can be temporarily null as Windows delivers activation
     // across two UI threads. Observe the single request, never send it again.
     for(int i=0;i<10&&accepted&&LastInput()==inputStamp&&token==seq;i++){
       var front=GetForegroundWindow();
       if(front!=IntPtr.Zero&&front!=plan.to.handle)break;
       await Task.Delay(30);
     }
     if(selection!=plan||batch==null||!busy||(seq!=token&&!paused))return;
     if(tracingTransfer)Record("transfer return focus accepted="+accepted+" verified="+(GetForegroundWindow()==focus));
   }
   if(tracingTransfer){
     POINT pos;GetCursorPos(out pos);
     Record("transfer readback step="+(batch.next+1)+" changedAtSet="+(afterSet!=inputStamp)+
       " changedAtRead="+(afterRead!=inputStamp)+" changedAtReturn="+(LastInput()!=inputStamp)+
       " focusChanged="+(focus!=GetForegroundWindow())+" moved="+Movement(before,pos)+
       " motion="+SamePixelMotion(pos,LastInput())+" pressed="+MousePressed()+" paused="+paused);
   }
   if(fresh.targetNote!=null&&batch.destination!=null&&batch.destination.handle==plan.to.handle)
     fresh.targetNote.RefreshTitle(batch.destination);
   if(!paused&&LastInput()!=inputStamp)Pause("已检测到其他输入");
   if(!paused&&GetForegroundWindow()!=focus&&(!wantsTarget||GetForegroundWindow()!=plan.to.handle)&&
      (batch.next+1<batch.plans.Count||batch.destination!=null))Pause("前台已改变，后续步骤暂停");
   AdvanceTransfer();
 }
}
