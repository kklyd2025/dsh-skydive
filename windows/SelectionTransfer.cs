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
   public TextEdit edit;
   public int offset,length,matches;
   public bool append,newLine,started;
   internal bool reviewAgain;
   public IntPtr confirmedFront;
   public volatile bool dispatched;
   public ValuePattern writer;
   internal NativeEditEcho written;
   public ClassicNote sourceNote,targetNote;
   internal WordCopy rich;
   internal Func<bool> bound;
   internal bool Bound(){
     // A second matching window can make resolution ambiguous while a
     // confirmation is displayed. Treat that as revoked consent.
     try{return bound==null||bound();}
     catch(Exception){return false;}
   }
   static Item Snapshot(Item item){
     return new Item{kind=item.kind,name=item.name,originalName=item.originalName,rect=item.rect};
   }
   internal Func<bool> FreezeDraft(){
     var saved=(SelectionPlan)MemberwiseClone();
     saved.from=CopyWindow(from);saved.to=CopyWindow(to);
     saved.field=Snapshot(field);saved.fieldId=fieldId.ToArray();
     var element=field.element;
     return ()=>SameWindow(saved.from,from)&&SameWindow(saved.to,to)&&
       field!=null&&Object.ReferenceEquals(element,field.element)&&SameTransferItem(saved.field,field)&&
       saved.field.name==field.name&&saved.field.originalName==field.originalName&&SameTransferId(saved.fieldId,fieldId)&&
       saved.label==label&&saved.append==append&&saved.newLine==newLine&&saved.edit==edit&&
       saved.offset==offset&&saved.length==length&&saved.matches==matches&&
       saved.text==text&&saved.old==old&&saved.output==output&&saved.targetNote==targetNote&&saved.writer==writer;
   }
   internal Func<bool> Freeze(){
     var original=(SelectionPlan)MemberwiseClone();
     original.from=CopyWindow(from);original.to=CopyWindow(to);
     original.source=Snapshot(source);original.field=Snapshot(field);
     original.sourceId=sourceId.ToArray();original.fieldId=fieldId.ToArray();
     return ()=>source!=null&&field!=null&&original.label==label&&original.output==output&&
       original.append==append&&original.newLine==newLine&&original.bound==bound&&original.reviewAgain==reviewAgain&&
       original.targetNote==targetNote&&original.sourceNote==sourceNote&&original.rich==rich&&SameTransfer(original,this);
   }
   public bool AlreadyMatches{get{return output!=null&&old==output;}}
   int reviewed;
   DateTime until;
   public bool BeginReview(){
     if(until!=default(DateTime)){
       if(!InReview())throw new InvalidOperationException("确认已过期，请重新指定");
       return false;
     }
     reviewed=Environment.TickCount;until=DateTime.UtcNow.AddSeconds(60);
     return true;
   }
   public void InheritReview(SelectionPlan previous){
     reviewed=previous.reviewed;until=previous.until;reviewAgain=previous.reviewAgain;
   }
   public bool InReview(){
     return ReviewLive(reviewed,Environment.TickCount,until,DateTime.UtcNow);
   }
   public static bool ReviewLive(int start,int now,DateTime deadline,DateTime utc){
     return utc<deadline&&unchecked((uint)(now-start))<60000;
   }
   public string CurrentValue(){
     if(!SameDestination())throw new Exception("无法核对原输入框");
     var value=targetNote!=null?targetNote.Read(9000):writer.Current.Value;
     if(!SameDestination())throw new Exception("读取期间输入框已改变，请核对目标");
     return value;
   }
   bool SameDestination(){
     if(targetNote!=null)return SameTransferId(fieldId,targetNote.Id)&&targetNote.Field.rect==field.rect;
     return PlainField(field,to.process,written)&&SameTransferId(fieldId,field.element.GetRuntimeId())&&
       InWindow(field.element,to.handle);
   }
 }
 static SelectionPlan selection;
 // The writer has already been consumed. Only poll an unchanged old value
 // on the original worker, while its reservation and input guard are live.
 static bool VerifyWrittenValue(string before,string expected,Func<string> read,Func<bool> current){
   if(expected==null)return false;
   var observed=read();
   if(observed==expected)return true;
   if(before==expected||before==null)return false;
   for(int delay=40;delay<=160;delay*=2){
     if(observed!=before||!current())return false;
     System.Threading.Thread.Sleep(delay);
     if(!current())return false;
     observed=read();
     if(!current())return false;
     if(observed==expected)return true;
   }
   return false;
 }
 // Call only for a completed preflight read, never a write, a pending
 // provider task or a failed readback.
 static bool TemporaryReadFailure(Exception error){
   var cause=error.GetBaseException();
   var com=cause as System.Runtime.InteropServices.COMException;
   return cause is TimeoutException||com!=null&&
     (com.ErrorCode==unchecked((int)0x80010001)||com.ErrorCode==unchecked((int)0x8001010A));
 }
 static bool ReviewBusySelection(Exception error,SelectionBatch owner,SelectionPlan plan,int token,Func<bool> current){
   if(!TemporaryReadFailure(error))return false;
   if(token!=seq||batch!=owner||selection!=plan||!busy||paused||pending!=null||
      !owner.AtStep(owner.next,owner.plans.Count,plan)||plan.reviewAgain||
      plan.started||plan.dispatched||!plan.InReview()||!owner.Current(plan)||!current()||
      token!=seq||batch!=owner||selection!=plan)return false;
   plan.reviewAgain=true;plan.confirmedFront=IntPtr.Zero;
   ClearMarkers();PresentTransfer();
   return true;
 }
 // A timed-out SetValue can still be executing when a new command tries
 // to click Submit. Reserve by window across both kinds of provider calls.
 static readonly System.Collections.Generic.HashSet<IntPtr> activeWindowActions=new System.Collections.Generic.HashSet<IntPtr>();
 static Task<bool> RunWindowAction(IntPtr window,Func<bool> operation){
   lock(activeWindowActions){
     if(activeWindowActions.Count>=4||!activeWindowActions.Add(window))
       throw new InvalidOperationException("之前的窗口操作尚未返回，请先核对窗口");
   }
   try{
     return Task.Run(()=>{
       try{return operation();}
       finally{lock(activeWindowActions)activeWindowActions.Remove(window);}
     });
   }catch{lock(activeWindowActions)activeWindowActions.Remove(window);throw;}
 }
 static async Task<bool> WriteField(IntPtr window,int token,bool approved,Func<Func<bool>,bool> work,int limitMs=11000,Func<long> clock=null){
   if(!approved||window==IntPtr.Zero)throw new InvalidOperationException("请先核对目标并确认填写");
   if(token!=seq)throw new OperationCanceledException();
   var elapsed=System.Diagnostics.Stopwatch.StartNew();
   if(clock==null)clock=()=>elapsed.ElapsedMilliseconds;
   int expired=0;
   Func<bool> current=()=>CanCommit(token)&&clock()<limitMs&&System.Threading.Volatile.Read(ref expired)==0;
   const string timeout="未能及时核对填写，已停止后续操作，请检查目标";
   var worker=RunWindowAction(window,()=>{
     if(!current())throw new OperationCanceledException();
     return work(current);
   });
   using(var timer=new System.Threading.CancellationTokenSource()){
     if(await Task.WhenAny(worker,Task.Delay(limitMs,timer.Token)).ConfigureAwait(false)!=worker){
       System.Threading.Interlocked.Exchange(ref expired,1);
       ObserveLateProvider(worker);
       throw new TimeoutException(timeout);
     }
     timer.Cancel();
     var result=await worker.ConfigureAwait(false);
     if(clock()>=limitMs)throw new TimeoutException(timeout);
     return result;
   }
 }
 const string SelectionNoun=@"(?:(?:我)?(?:选中|选择|选取|选定|选的)(?:的)?(?:这段|这些)?(?:文字|文本|内容|话)|(?:这段|这些)(?:文字|文本|内容|话)|这句话|这段(?=复制到|粘贴到|填到|填入|追加到|写入|放到))";
 static bool SelectionRequest(string text){
   if(WordCopy.Intent(text))return true;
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
 static bool SensitiveField(string name){
   return Regex.IsMatch(name??"", @"密码|口令|验证码|密钥|私钥|助记词|恢复码|安全码|password|passcode|secret|token|private[\s_-]*key|api[\s_-]*key|one[\s_-]*time[\s_-]*(?:code|pin)|\botp\b",
     RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
 }
 static bool SameTransferId(int[] before,int[] after){
   return before!=null&&before.Length!=0&&after!=null&&before.SequenceEqual(after);
 }
 static bool SameTransferItem(Item before,Item after){
   return before.rect==after.rect&&before.kind==after.kind&&
     (before.originalName??before.name)==(after.originalName??after.name);
 }
 // An unlabelled Win32 EDIT can expose its entire value as UIA Name.
 // Bind that behavior before dispatch. Only a post-write read may see
 // the exact expected value in place of the exact original name.
 sealed class NativeEditEcho {
   readonly IntPtr window,child;
   internal readonly string before;
   readonly string after;
   NativeEditEcho(IntPtr root,IntPtr edit,string old,string output){
     window=root;child=edit;before=old;after=output;
   }
   internal static NativeEditEcho Capture(Item field,IntPtr window,int process,string before,string after){
     if(field.kind!="Edit"||before==null||after==null||before==after||(field.originalName??field.name)!=before)return null;
     var info=field.element.Current;
     var child=new IntPtr(info.NativeWindowHandle);
     if(child==IntPtr.Zero||child==window||info.Name!=before||!SameClient(child,window,process))return null;
     var cls=new StringBuilder(32);
     if(GetClassName(child,cls,cls.Capacity)==0||!String.Equals(cls.ToString(),"Edit",StringComparison.OrdinalIgnoreCase)||
        info.FrameworkId!="Win32"||info.LabeledBy!=null)return null;
     return new NativeEditEcho(window,child,before,after);
   }
   internal bool Matches(Item item,int process,string name){
     if(name!=after||(item.originalName??item.name)!=before)return false;
     var info=item.element.Current;
     return info.NativeWindowHandle==child.ToInt32()&&info.FrameworkId=="Win32"&&info.LabeledBy==null&&
       SameClient(child,window,process);
   }
 }
 static bool PlainField(Item item,int process,NativeEditEcho echo=null){
   var c=item.element.Current;
   if(c.ProcessId!=process||c.IsPassword||!c.IsEnabled||c.IsOffscreen)return false;
   var name=c.Name??"";
   return (name==(item.originalName??item.name)||echo!=null&&echo.Matches(item,process,name))&&!SensitiveField(name)&&
     c.ControlType.ProgrammaticName=="ControlType."+item.kind&&c.BoundingRectangle==item.rect;
 }
 static SelectionPlan ReadSelection(Shared from,Shared to,string label){
   if(!ValidWindow(from)||!ValidWindow(to)||from.handle==to.handle)
     throw new Exception("请确认来源和目标是两个可见的不同窗口");
   var plan=new SelectionPlan{from=from,to=to,label=label};
   plan.sourceNote=ClassicNote.Open(from);
   if(plan.sourceNote!=null){
     plan.source=plan.sourceNote.Field;plan.sourceId=plan.sourceNote.Id;
     plan.text=plan.sourceNote.SelectedText();
   }else ReadSourceFields(plan,Scan(from.handle,from.process,true,false,true));
   if(plan.source==null)throw new Exception("没有可读取的选中文字，请检查来源应用是否支持辅助功能");
   if(!ReviewableSelection(plan.text))throw new Exception("选中文字含无法安全预览的字符，请重新选择");
   var cell=SelectionCell(label,false);
   return cell==null?ReadDestination(plan):ReadTableCell(plan,cell.row,cell.column);
 }
 static bool ReviewableSelection(string value){
   return !String.IsNullOrWhiteSpace(value)&&value.Length<=4096&&
     !value.Any(c=>Char.IsControl(c)&&c!='\r'&&c!='\n'&&c!='\t'||c>='\u202a'&&c<='\u202e'||c>='\u2066'&&c<='\u2069');
 }
 static void ReadSourceFields(SelectionPlan plan,System.Collections.Generic.IEnumerable<Item> fields){
   if(fields==null)throw new Exception("未能完整核对来源选区，请缩小范围后再试");
   var from=plan.from;
   foreach(var x in fields){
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
       if(plan.sourceId==null||plan.sourceId.Length==0||!InWindow(x.element,from.handle))
         throw new Exception("无法核对来源控件身份");
     }
   }
 }
 static SelectionPlan ReadDestination(SelectionPlan plan){
   var to=plan.to;var label=plan.label;
   if(!ValidWindow(to))throw new Exception("目标窗口已变化，请重新指定");
   plan.targetNote=ClassicNote.Open(to);
   if(plan.targetNote!=null){
     if(!ClassicNote.BodyLabel(label))throw new Exception("请指定记事本正文");
     plan.field=plan.targetNote.Field;plan.fieldId=plan.targetNote.Id;
     plan.old=plan.targetNote.Read(4096);
     return plan;
   }
   return ReadDestinationField(plan);
 }
 static bool MatchesFieldLabel(string actual,string label){
   if(label.IndexOf(' ')>=0||Regex.IsMatch(label,"[a-zA-Z]"))return actual==label;
   return Normal(actual)==label;
 }
 static SelectionPlan ReadDestinationField(SelectionPlan plan){
   var to=plan.to;var label=plan.label;
   var candidates=Scan(to.handle,to.process,false,false,true);
   if(candidates==null)throw new Exception("未能完整核对输入框，请缩小范围后再试");
   var fields=candidates.Where(x=>x.kind=="Edit"&&PlainField(x,to.process)&&InWindow(x.element,to.handle)&&
     (label==""||MatchesFieldLabel(x.originalName??x.name,label))).Take(2).ToArray();
   if(fields.Length!=1)throw new Exception(fields.Length==0?"没有找到可用的目标输入框":"有多个匹配项，请指定唯一输入框名称");
   plan.field=fields[0];plan.fieldId=plan.field.element.GetRuntimeId();
   if(plan.fieldId==null||plan.fieldId.Length==0)throw new Exception("无法核对目标输入框身份");
   object value;
   if(!plan.field.element.TryGetCurrentPattern(ValuePattern.Pattern,out value)||(plan.writer=(ValuePattern)value).Current.IsReadOnly)
     throw new Exception("目标输入框不支持独立填写");
   plan.old=plan.writer.Current.Value;
   if(plan.old==null||plan.old.Length>4096)throw new Exception("无法读取原值或内容过长，请先检查输入框");
   return plan;
 }
 static void VerifyTransferSource(SelectionPlan plan,SelectionPlan fresh){
   if(fresh.sourceNote!=null){
     if(fresh.sourceNote.SelectedText()!=plan.text)throw new Exception("记事本选区已变化");
     return;
   }
   var source=fresh.source;
   if(!PlainField(source,plan.from.process)||!SameTransferId(plan.sourceId,source.element.GetRuntimeId())||
      !InWindow(source.element,plan.from.handle))
     throw new Exception("来源控件已变化，未写入");
   var pattern=(TextPattern)source.element.GetCurrentPattern(TextPattern.Pattern);
   var texts=pattern.GetSelection().Select(r=>r.GetText(4097)).Where(t=>!String.IsNullOrWhiteSpace(t)).Take(2).ToArray();
   if(texts.Length!=1||texts[0]!=plan.text)throw new Exception("来源选区已变化，未写入");
 }
 static string ReviewFieldName(string name,string old){
   return !String.IsNullOrEmpty(old)&&name==old?"未命名输入框":name??"";
 }
 static bool WritableOriginal(Item field,IntPtr window,int process,int[] id,ValuePattern writer,string old){
   return PlainField(field,process)&&SameTransferId(id,field.element.GetRuntimeId())&&
     InWindow(field.element,window)&&!writer.Current.IsReadOnly&&writer.Current.Value==old;
 }
 static void CommitTransferField(SelectionPlan plan,SelectionPlan fresh,Func<bool> valid,Func<bool> live=null){
   if(plan.dispatched||!valid())throw new OperationCanceledException();
   VerifyTransferSource(plan,fresh);
   CommitPreparedField(plan,fresh,valid,live);
 }
 static void CommitPreparedField(SelectionPlan plan,SelectionPlan fresh,Func<bool> valid,Func<bool> live=null){
   if(plan.dispatched||!valid())throw new OperationCanceledException();
   var echo=NativeEditEcho.Capture(fresh.field,plan.to.handle,plan.to.process,plan.old,plan.output);
   if(!WritableOriginal(fresh.field,plan.to.handle,plan.to.process,plan.fieldId,fresh.writer,plan.old))
     throw new Exception("输入框已变化，未写入");
   if(plan.edit!=null&&plan.edit.Selection)VerifySelectedRange(plan,fresh.field);
   if(!valid())throw new OperationCanceledException();
   // The dispatcher may have waited for the editor. Re-read the actual
   // provider after it returns, then check cancellation before SetValue.
   if(plan.edit!=null&&plan.edit.Selection)VerifySelectedRange(plan,fresh.field);
   if(!WritableOriginal(fresh.field,plan.to.handle,plan.to.process,plan.fieldId,fresh.writer,plan.old))
     throw new Exception("输入框已变化，未写入");
   if(!(live??valid)()||plan.dispatched)throw new OperationCanceledException();
   plan.dispatched=true;
   fresh.written=echo;
   fresh.writer.SetValue(plan.output);
 }
 static bool SameTransfer(SelectionPlan plan,SelectionPlan fresh){
   return SameSource(plan,fresh)&&SameWindow(plan.to,fresh.to)&&plan.old==fresh.old&&
     (plan.rich==null?fresh.rich==null:plan.rich.Same(fresh.rich))&&
     (plan.targetNote==null)==(fresh.targetNote==null)&&SameTransferId(plan.fieldId,fresh.fieldId)&&
     SameTransferItem(plan.field,fresh.field);
 }
 static void UnverifiedSelection(SelectionPlan plan,bool timeout){
   string message=timeout?"未能及时核对填写，已停止后续操作，请检查目标":
     plan.rich==null?"已发出填写请求，无法核对，请检查目标":"已发出追加请求，无法核对正文或格式，请检查 Word，勿重复追加";
   End(message,verifyResult:true);
 }
 static async Task SendSelection(SelectionPlan plan,int token){
   if(plan==null||batch==null||plan.started||!confirmingWrite)throw new Exception("请先确认选中文字");
   var ownerBatch=batch;
   int index=batch.next,count=batch.plans.Count;
   Func<bool> atStep=()=>batch==ownerBatch&&selection==plan&&ownerBatch.AtStep(index,count,plan);
   if(!atStep())throw new OperationCanceledException();
   var samePlan=plan.Freeze();
   var source=listener;int audio=source==null?0:source.InputEpoch;
   Func<bool> unchanged=()=>ownerBatch.Unedited()&&source==listener&&
     (source==null||audio==source.InputEpoch&&!source.Stopped&&!source.CatchingUp);
   Func<bool> authorized=()=>unchanged()&&plan.InReview()&&CanCommit(token)&&samePlan();
   if(!authorized()||!ownerBatch.Current(plan))throw new Exception("确认已失效，未填写");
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
   Fly(plan.source.rect,flight:flight);var pickup=travel;
   await pickup.WaitForArrival();
   if(seq!=token)return;
   if(!authorized()||LastInput()!=inputStamp||MousePressed()||GetForegroundWindow()!=focus)throw new OperationCanceledException();
   RequireArrival(pickup,CursorTarget(plan.source.rect));
   if(AnimateBar){PulseCursor();await Task.Delay(100);}
   if(seq!=token)return;
   if(!authorized()||LastInput()!=inputStamp||MousePressed()||GetForegroundWindow()!=focus)throw new OperationCanceledException();
   RequireArrival(pickup,CursorTarget(plan.source.rect));
   Fly(plan.field.rect,flight:flight);var drop=travel;
   await drop.WaitForArrival();
   if(seq!=token)return;
   RequireArrival(drop,CursorTarget(plan.field.rect));
   if(!authorized()||LastInput()!=inputStamp||MousePressed())throw new OperationCanceledException();
   if(GetForegroundWindow()!=focus){Pause("前台窗口已切换，未填写");return;}
   var check=WindowRead(plan.from.handle,()=>plan.rich==null?ReadSelection(plan.from,plan.to,plan.label):
     WordCopy.Read(plan.from,plan.to,plan.label));
   if(!await ProviderReady(check,8000)){throw new Exception("检查选区超时，未写入");}
   SelectionPlan fresh;
   try{fresh=await check;}
   catch(Exception e){
     if(ReviewBusySelection(e,ownerBatch,plan,token,authorized))return;
     throw;
   }
   if(seq!=token)return;
   var visible=BindDispatcherCheck(()=>token==seq&&atStep()&&
     ownerBatch.Current(plan)&&PreviewArrived(drop,plan.field.rect));
   if(!authorized()||!visible()||!SameTransfer(plan,fresh))
     throw new Exception("选区或目标已变化，未写入");
   bool grid=SelectionCell(plan.label,plan.append||plan.newLine)!=null;
   plan.started=true;
   uint afterSet=inputStamp,afterRead=inputStamp;
   POINT before;GetCursorPos(out before);
   var write=WriteField(plan.to.handle,token,confirmingWrite,current=>{
     Func<bool> valid=()=>current()&&authorized()&&visible()&&ValidWindow(plan.from)&&ValidWindow(plan.to)&&
       LastInput()==inputStamp&&!MousePressed()&&GetForegroundWindow()==focus&&authorized()&&current();
     if(plan.rich!=null)return plan.rich.Commit(plan,valid);
     Func<string> readValue=()=>grid?ReadTableValue(fresh):fresh.CurrentValue();
     try{
       if(!authorized()||LastInput()!=inputStamp||MousePressed()||GetForegroundWindow()!=focus||!ValidWindow(plan.from)||!ValidWindow(plan.to))
         throw new OperationCanceledException();
       if(plan.AlreadyMatches){
         VerifyTransferSource(plan,fresh);
         if(readValue()!=plan.output||!valid())
           throw new OperationCanceledException();
         return true;
       }
       if(fresh.targetNote!=null){
         VerifyTransferSource(plan,fresh);
         fresh.targetNote.Write(plan,valid);
       }else{
         if(grid){
           VerifyTransferSource(plan,fresh);
           CommitTableCell(plan,fresh,valid);
         }else CommitTransferField(plan,fresh,valid,()=>current()&&authorized()&&LastInput()==inputStamp&&
           !MousePressed()&&GetForegroundWindow()==focus&&current());
         afterSet=LastInput();
         focusTaken=focus!=plan.to.handle&&GetForegroundWindow()==plan.to.handle;
       }
     }catch(Exception){
       // An editor can return an error after committing. Only read back, never replay.
       if(!plan.dispatched)throw;
     }
     bool matches=VerifyWrittenValue(plan.old,plan.output,readValue,valid);
     afterRead=LastInput();
     return matches;
   });
   bool ok=false;
   try{
     ok=await write;
   }catch(TimeoutException){
     if(atStep())UnverifiedSelection(plan,true);
     return;
   }catch(Exception){
     if(!atStep())return;
     if(!plan.dispatched){
       plan.started=false;
       if(!paused)throw;
       status.Text="已暂停 · 本次未写入，继续后重新确认";Panel("controls",true);return;
     }
   }
   // A pause invalidates further actions but the same pending write may still
   // complete. Stop or a new command clears the plan and discards its result.
   if(!atStep()||!busy||(seq!=token&&!paused))return;
   if(!ok){UnverifiedSelection(plan,false);return;}
   // Some accessibility providers activate their own window in SetValue.
   // Return only that handoff, never a subsequent switch to another app.
   int currentOwner;
   if(focusTaken&&!wantsTarget&&afterSet==inputStamp&&!paused&&authorized()&&
      (focus==hwnd?bar.IsVisible:Eligible(focus))&&GetWindowThreadProcessId(focus,out currentOwner)!=0&&
      currentOwner==owner&&ValidWindow(plan.to)&&GetForegroundWindow()==plan.to.handle&&
      LastInput()==inputStamp&&!MousePressed()&&authorized()){
     bool accepted=SetForegroundWindow(focus);
     // Foreground can be temporarily null as Windows delivers activation
     // across two UI threads. Observe the single request, never send it again.
     for(int i=0;i<10&&accepted&&LastInput()==inputStamp&&token==seq;i++){
       var front=GetForegroundWindow();
       if(front!=IntPtr.Zero&&front!=plan.to.handle)break;
       await Task.Delay(30);
     }
     if(!atStep()||!busy||(seq!=token&&!paused))return;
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
   if(!paused&&(!unchanged()||!CanCommit(token)||LastInput()!=inputStamp))Pause("已检测到其他输入");
   if(!paused&&GetForegroundWindow()!=focus&&(!wantsTarget||GetForegroundWindow()!=plan.to.handle)&&
      (batch.next+1<batch.plans.Count||batch.destination!=null))Pause("前台已改变，后续步骤暂停");
   AdvanceTransfer();
 }
}
