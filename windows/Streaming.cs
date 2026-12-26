using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

partial class Dive {
 static Shared spokenWindow;
 static IntPtr switchOrigin;
 static bool followingSpeech;
 static volatile int speechEpoch;
 static string clauseInFlight;
 static readonly List<string> spoken=new List<string>();
 static string latestPartial="";
 // Keep the final transcript behind the native action until its outcome is known.
 static bool speechActing;
 static string queuedFinal;
 static int queuedBacklogEpoch;
 static Task<View> speechScan;
 static bool scanningScroll;
 static string Normal(string s){return (s??"").Replace(" ","").Trim('。','，','？','！','、','“','”');}
 static string FirstClause(string s){
   var part=Normal(s).Split(new[]{"然后","接着","之后","再帮我","并且","，","。"},StringSplitOptions.None)[0];
   foreach(var prefix in new[]{"请帮我","麻烦你","帮我","请","先"})if(part.StartsWith(prefix))part=part.Substring(prefix.Length);
   return part;
 }
 static void CancelSpeech(){
   spokenWindow=null;followingSpeech=false;speechEpoch++;speechActing=false;queuedFinal=null;clauseInFlight=null;speechScan=null;spoken.Clear();latestPartial="";ClearMarkers();
   if(bar!=null)Panel("live",false);
 }
 static bool Selected(Item x){
   object p;
   return x.element!=null&&x.element.TryGetCurrentPattern(SelectionItemPattern.Pattern,out p)&&((SelectionItemPattern)p).Current.IsSelected;
 }
 static Reply Navigation(string clause,List<Item> options){
   foreach(string prefix in new[]{"切换到","打开","选择","点击","切到","进入"}){
     if(!clause.StartsWith(prefix))continue;
     var label=clause.Substring(prefix.Length);
     if(label.Length<2)return null;
     var matches=options.Where(x=>x.kind=="TabItem"&&Normal(x.name)==label).ToArray();
     if(matches.Length==1)return new Reply{action="click",id=matches[0].id,message="切换到 "+label};
   }
   return null;
 }
 const int speechLimitMs=3200;
 static async Task<bool> AwaitSpeechAction(Task<bool> work){
   if(await Task.WhenAny(work,Task.Delay(speechLimitMs))!=work){
     ObserveLateSpeech(work);
     throw new TimeoutException();
   }
   return await work;
 }
 static async void ObserveLateSpeech(Task<bool> work){
   // UI Automation calls cannot be forcibly unwound. Never commit a late result.
   try{await work;}catch(Exception){}
 }
 static string[] StreamingClauses(string text){
   // Recover the Vosk boundary on every partial, including clauses already
   // committed. Leave the final transcript untouched for the prefix check.
   var parts=Clauses(text);
   if(!text.Contains("了后")||text.IndexOfAny(new[]{'“','”','「','」','"'})>=0)return parts;
   var result=new List<string>();
   foreach(var part in parts){
     int cut=part.IndexOf("了后",StringComparison.Ordinal);
     if(cut>=4&&(part.StartsWith("打开")||part.StartsWith("选择")||part.StartsWith("进入"))){
       var next=part.Substring(cut+2);
       if(IsScroll(next)||new[]{"请","帮我","看看","再","告诉我","读一下"}.Any(w=>next.StartsWith(w))){
         result.Add(part.Substring(0,cut));
         // A prefix like 请 is evidence of a boundary, not a second action.
         result.Add(IsScroll(next)?next:"");
         continue;
       }
     }
     result.Add(part);
   }
   return result.ToArray();
 }
 static async void Partial(string text){
   if(!bar.IsVisible||input.Text.Length>0||listener!=null&&listener.CatchingUp)return;
   Caption(text);
   latestPartial=text;
   SyncDisplay();
   if(speechActing)return;
   var parts=StreamingClauses(text);
   if(parts.Length<=spoken.Count||parts[spoken.Count].Length==0||!parts.Take(spoken.Count).SequenceEqual(spoken)){speechEpoch++;clauseInFlight=null;return;}
   string clause=parts[spoken.Count];
   var label=WindowLabel(clause);
   if(label.Length>0){
     // A spoken title can still grow. Only act once the next clause has begun.
     if(!Check("auto")||parts.Length==spoken.Count+1){
       if(clauseInFlight!=null){speechEpoch++;clauseInFlight=null;}
       return;
     }
     if(clauseInFlight==clause)return;
     if(chainCheck)Record("chain scheduling switch");
     clauseInFlight=clause;
     var switchEpoch=++speechEpoch;var switchSeq=seq;var before=LastInput();
     try{
       await Task.Delay(Math.Max(220,ActionFlight+15));
       if(switchEpoch!=speechEpoch||switchSeq!=seq||!bar.IsVisible||input.Text.Length!=0||!Check("auto"))return;
       if(before!=LastInput()||MousePressed()){
         if(chainCheck)Record("chain switch interrupted by input");
         status.Text="检测到输入，等待完整指令";return;
       }
       if(!SpeechTargetMatches()){if(chainCheck)Record("chain switch lost focus");return;}
       var w=FindWindow(label);
       if(w==null||!ValidWindow(w)||chainCheck&&w.handle!=chainTarget){
         if(chainCheck)Record("chain destination unavailable");
         return;
       }
       switchOrigin=GetForegroundWindow();
       if(switchOrigin!=w.handle){
         bool requested=SetForegroundWindow(w.handle);
         // Check actual foreground even when Windows reports the request was declined.
         for(int i=0;i<8&&GetForegroundWindow()!=w.handle;i++){
           var active=GetForegroundWindow();
           if(active!=IntPtr.Zero&&active!=switchOrigin)break;
           await Task.Delay(40);
           if(switchEpoch!=speechEpoch||switchSeq!=seq||!bar.IsVisible||input.Text.Length!=0||!Check("auto"))return;
           if(before!=LastInput()||MousePressed()){status.Text="检测到输入，等待完整指令";return;}
         }
         var origin=switchOrigin;
         if(!requested&&!pinned&&origin!=IntPtr.Zero&&GetForegroundWindow()==origin&&ValidWindow(w)){
           var watch=System.Diagnostics.Stopwatch.StartNew();
           var request=Task.Run(()=>FocusNamedWindow(w,origin,before,
             ()=>switchEpoch==speechEpoch&&switchSeq==seq&&watch.ElapsedMilliseconds<650));
           var ready=await Task.WhenAny(request,Task.Delay(650))==request;
           if(switchEpoch!=speechEpoch||switchSeq!=seq||!bar.IsVisible||input.Text.Length!=0||!Check("auto"))return;
           if(before!=LastInput()||MousePressed()){status.Text="检测到输入，等待完整指令";return;}
           if(chainCheck)Record("chain accessibility focus ready="+ready+" foreground="+(GetForegroundWindow()==w.handle));
         }
       }
       if(!ValidWindow(w))return;
       bool inFront=GetForegroundWindow()==w.handle;
       if(!inFront&&!pinned&&GetForegroundWindow()!=switchOrigin){
         if(chainCheck)Record("chain focus changed while activating");
         return;
       }
       spokenWindow=w;
       if(!pinned)shared.Clear();
       if(!shared.Any(i=>i.handle==w.handle&&i.process==w.process))shared.Add(w);
       ClearMarkers();indicated=null;view=null;speechScan=null;
       target=w.handle;pid=w.process;
       if(inFront)RememberHandle(target);
       if(!pinned)last="";
       spoken.Add(clause);clauseInFlight=null;
       if(chainCheck)Record("chain switch done "+clause+" foreground="+inFront+" pinned="+pinned);
       status.Text=(inFront?"已切换到 ":"后台定位到 ")+label+" · 正在听";
       Partial(latestPartial);
     }catch(Exception ex){
       if(chainCheck)Record("chain switch failed "+ex.Message);
       if(switchEpoch==speechEpoch)status.Text="等待完整窗口名称";
     }
     return;
   }
   if(target==IntPtr.Zero||chainCheck&&target!=chainTarget)return;
   var boundary=parts.Length>spoken.Count+1;
   var key=clause+(boundary?"。":"");
   if(clauseInFlight==key)return;
   clauseInFlight=key;
   var epoch=++speechEpoch;int token=seq;
   var handle=target;int process=pid;
   var stamp=LastInput();
   bool scrolling=IsScroll(clause);
   // A directional prefix only prefetches providers. Never send a scroll
   // until a complete command and the following clause have been heard.
   bool warmScroll=!boundary&&new[]{"向","往","向上","向下","往上","往下","往下滚动","往上滚动"}.Contains(clause);
   bool findScroll=scrolling||warmScroll;
   if(speechScan==null||speechScan.IsFaulted||scanningScroll!=findScroll){
     scanningScroll=findScroll;
     if(scrollTest!=IntPtr.Zero)Record("scroll scan start "+clause);
     speechScan=findScroll?Task.Run(()=>ScrollView(handle,process)):Task.Run(()=>new View{area=Bounds(handle),controls=Scan(handle,process,false,true)});
   }
   if(warmScroll)return;
   var work=speechScan;
   try{
     // Once the next clause is known the cursor flight also provides the
     // stabilization interval. Avoid creating a second, one-frame overlay.
     if(!boundary)await Task.Delay(180);
     if(epoch!=speechEpoch||token!=seq)return;
     if(await Task.WhenAny(work,Task.Delay(2800))!=work){
       if(epoch==speechEpoch&&token==seq)clauseInFlight=null;
       return;
     }
     var snapshot=await work;
     if(epoch!=speechEpoch||token!=seq||target!=handle||Bounds(handle)!=snapshot.area||!bar.IsVisible)return;
     var nav=Navigation(clause,snapshot.controls);
     var step=nav??Direct(clause,snapshot.controls,0);
     if(scrollTest!=IntPtr.Zero)Record("scroll scan complete "+clause+" candidates="+snapshot.controls.Count);
     if(scrolling){
       var scroll=snapshot.controls.Count==1?snapshot.controls[0]:null;
       if(epoch!=speechEpoch||token!=seq||scroll==null)return;
       step=new Reply{action="scroll",id=scroll.id,text=clause.Contains("上")?"up":"down"};
     }
     if(step==null)return;
     var x=snapshot.controls[step.id];
     view=snapshot;
     status.Text="正在听 · "+x.name;
     bool button=boundary&&x.kind=="Button"&&SafeNavigation(step,x,clause);
     // Show the candidate immediately, but don't commit an unfinished title.
     if(boundary&&stamp!=LastInput()){status.Text="检测到输入，等待完整指令";return;}
     if(!boundary||(nav==null&&!scrolling&&!button)||!Check("auto")){
       Mark(x.rect,new Reply{action=IsMark(step.action)?step.action:"point"});
       return;
     }
     int flight=ActionFlight;
     ClearMarkers();Fly(x.rect,flight:flight);
     await Task.Delay(Math.Max(220,flight+5));
     if(epoch!=speechEpoch||token!=seq||target!=handle||!bar.IsVisible||input.Text.Length>0||!Check("auto"))return;
     if(stamp!=LastInput()||MousePressed()){
       status.Text="检测到输入，等待完整指令";return;
     }
     PulseCursor();
     var fixedTab=nav==null&&!(scrolling&&pinned)?null:pinned?shared.FirstOrDefault(w=>w.handle==handle&&w.process==process):spokenWindow;
     var elapsed=System.Diagnostics.Stopwatch.StartNew();
     var speechEngine=listener;
     int backlogEpoch=speechEngine==null?0:speechEngine.BacklogEpoch;
     Func<bool> current=()=>epoch==speechEpoch&&token==seq&&elapsed.ElapsedMilliseconds<speechLimitMs&&
       (speechEngine==null||!speechEngine.CatchingUp&&speechEngine.BacklogEpoch==backlogEpoch);
     Func<bool> valid=()=>current()&&target==handle&&stamp==LastInput()&&
       (GetForegroundWindow()==handle||GetForegroundWindow()==hwnd||(fixedTab!=null&&(pinned||GetForegroundWindow()==switchOrigin)&&ValidWindow(fixedTab)))&&current()&&stamp==LastInput();
     if(!valid()||!SpeechTargetMatches())return;
     if(!pinned&&spokenWindow!=null&&GetForegroundWindow()!=handle&&nav==null)return;
     if(scrollTest!=IntPtr.Zero)Record("scroll activating "+clause);
     speechActing=true;
     try{
       var action=Task.Run(()=>{
         if(button)return NativeAction(step,x,valid);
         if(scrolling)return ScrollNative(x,step.text,valid);
         SelectTab(x,valid);
         for(int n=0;n<10;n++){
           if(!valid())throw new OperationCanceledException();
           if(Selected(x))return true;
           System.Threading.Thread.Sleep(40);
         }
         throw new Exception("无法核对标签");
       });
       if(!await AwaitSpeechAction(action))return;
       if(epoch!=speechEpoch||token!=seq)return;
       if(elapsed.ElapsedMilliseconds>=speechLimitMs)throw new TimeoutException();
       if(scrollTest!=IntPtr.Zero)Record("scroll verified "+clause);
       if(chainCheck)Record("chain action done "+clause);
       spoken.Add(clause);speechScan=null;clauseInFlight=null;
       status.Text="已执行 "+clause+" · 正在听";
     }catch(Exception ex){
       if(epoch==speechEpoch){
         if(scrollTest!=IntPtr.Zero||chainCheck)Record("speech action stopped "+ex.GetType().Name+" ms="+elapsed.ElapsedMilliseconds);
         if(listener!=null)listener.Interrupt(true);
         CancelSpeech();
         End(elapsed.ElapsedMilliseconds>=speechLimitMs||ex is TimeoutException?
           "等待应用响应超时，已停止后续操作，请核对刚才的结果。":"无法确认刚才的操作，已停止以防重复执行。");
       }
       return;
     }finally{
       if(epoch==speechEpoch)CompleteSpeechAction();
     }
   }catch(Exception){if(epoch==speechEpoch)status.Text="正在听 · 等待完整指令";}
 }
 static void CompleteSpeechAction(){
   speechActing=false;
   var final=queuedFinal;queuedFinal=null;
   if(final!=null&&listener!=null&&(listener.CatchingUp||queuedBacklogEpoch!=listener.BacklogEpoch)){
     listener.Interrupt(true);Stop(false);status.Text="语音识别延迟，请重新说一遍";return;
   }
   if(final!=null){FinishSpeech(final);return;}
   if(StreamingClauses(latestPartial).Length>spoken.Count)Partial(latestPartial);
 }
 static void SelectTab(Item x,Func<bool> valid){
   if(!valid())throw new OperationCanceledException();
   object pattern;
   if(x.kind!="TabItem"||x.element==null||!x.element.TryGetCurrentPattern(SelectionItemPattern.Pattern,out pattern))
     throw new Exception("此标签不支持自动切换");
   var c=x.element.Current;
   if(Bounds(target)!=view.area||c.IsPassword||!c.IsEnabled||c.IsOffscreen||c.BoundingRectangle!=x.rect||c.Name!=x.name||
      AutomationElement.FromHandle(target).Current.ProcessId!=pid)throw new Exception("标签已变化，已停止");
   var parent=x.element;
   for(int i=0;i<60&&parent!=null;i++){
     if(parent.Current.NativeWindowHandle==target.ToInt32()){
       if(!valid())throw new OperationCanceledException();
       var tab=(SelectionItemPattern)pattern;
       bool selected=tab.Current.IsSelected;
       if(!valid())throw new OperationCanceledException();
       if(!selected)tab.Select();
       return;
     }
     parent=TreeWalker.RawViewWalker.GetParent(parent);
   }
   throw new Exception("标签不属于所选窗口");
 }
 static void SpeechEvent(VoiceGate gate,string text,bool final){
   if(busy&&!paused)Pause("听到新的语音指令");
   if(gate.Consume(text,final)){gate.changed=false;Stop(false);return;}
   if(gate.Hold(text,final)){CancelSpeech();if(busy)status.Text="已暂停 · "+ResumeHint;return;}
   if(gate.changed){
     gate.changed=!final;
     if(final){CancelSpeech();End("当前应用已改变，已停止，请重新说一遍");}
     return;
   }
   bool numbered=indicated!=null&&indicated.group!=null&&input.Text.Length==0;
   var hint=numbered?NumberHint(text,final):null;
   if(hint!=null)text="不对改成"+hint;
   bool corrected=numbered&&final&&RevisionTail(text)!=null;
   if(windowNumbers!=null){
     var answer=gate.WindowAnswer(text,final);
     if(answer==null)return;
     if(text=="静音"||text=="关闭麦克风"){Mute();return;}
     if(IsPause(text)||IsResume(text)){windowNumbers.Present();return;}
     if(answer.Length==0){windowNumbers.Present("听到改口，请重新说窗口编号");return;}
     text=answer;
     if(input.Text.Length==0&&AnswerWindowNumber(text))return;
     Stop(false);
   }
   if(gate.Correct(ref text,final))return;
   if(final&&IsResume(text)&&busy&&paused&&input.Text.Length==0){CancelSpeech();Confirm();return;}
   if(waitingFocus!=null){
     if(!final)return;
     if(IsPause(text))return;
     if(text!="静音"&&text!="关闭麦克风")Stop(false);
   }
   if((listener!=null||checkingFollow)&&!pinned&&input.Text.Length==0&&text!="静音"&&text!="关闭麦克风"){
     if(!followingSpeech){
       if(!busy)FollowApp();
       followingSpeech=true;
     }
     if(!SpeechTargetMatches()){
       if(audioNumbers)Record("audio number focus lost target="+(GetForegroundWindow()==target)+" bar="+(GetForegroundWindow()==hwnd)+" final="+final);
       if(chainCheck)Record("chain first focus mismatch switch="+(spokenWindow!=null));
       gate.changed=!final;
       CancelSpeech();End("当前应用已改变，已停止，请重新说一遍");return;
     }
   }
   if(!final){Partial(text);return;}
   if(speechActing&&text!="静音"&&text!="关闭麦克风"){
     queuedBacklogEpoch=listener==null?0:listener.BacklogEpoch;
     queuedFinal=text;return;
   }
   FinishSpeech(text,corrected);
 }
 static void FinishSpeech(string text,bool corrected=false){
   if(!SpeechTargetMatches()&&text!="静音"&&text!="关闭麦克风"){
     CancelSpeech();End("当前应用已改变，已停止，请重新说一遍");return;
   }
   var destination=spokenWindow;
   var done=spoken.ToArray();
   CancelSpeech();
   if(text=="静音"||text=="关闭麦克风"){Mute();status.Text="麦克风已关闭";return;}
   if(input.Text.Length>0){input.Text+=text;status.Text="请确认文字，回车发送";return;}
   if(done.Length>0){
     last=Clip(last+"\n说话期间已执行："+String.Join("，",done));
     var parts=Clauses(text);
     if(!parts.Take(done.Length).SequenceEqual(done)){End("听到改口，已停止。此前已执行："+String.Join("，",done));return;}
     if(parts.Length==done.Length&&destination!=null&&!pinned&&GetForegroundWindow()!=destination.handle){
       AwaitFocus(destination,"");return;
     }
     if(parts.Length==done.Length){End("已执行 · "+String.Join("，",done));return;}
     text=Remainder(text,done.Length);
   }
   if(destination!=null&&!pinned&&GetForegroundWindow()!=destination.handle){
     if(!ValidWindow(destination)||!ReadingQuestion(text)){
       AwaitFocus(destination,text);return;
     }
     input.Text=text;Submit(destination);return;
   }
   var resolved=SpokenReference(text);
   input.Text=indicated!=null||resolved=="点它"?resolved:text;Submit(null,true,corrected);
 }
}
