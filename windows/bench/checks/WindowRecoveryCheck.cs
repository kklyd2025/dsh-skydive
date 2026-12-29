using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

partial class Dive {
 static void CheckManualMarkReturn(){
   var a=new Shared{handle=new IntPtr(803),process=81,name="资料"};
   var b=new Shared{handle=new IntPtr(804),process=82,name="编辑器"};
   Func<IntPtr,Shared> lookup=h=>h==a.handle?CopyWindow(a):h==b.handle?CopyWindow(b):null;
   foreach(var change in new[]{"stable","earlier edit","erased","retired","expired mark","route","scope","history","timeout",
       "changed focus","reuse","late reuse","late focus","new wait","new transfer","speech",
       "before replacement","before runtime","before lifetime","after replacement","after runtime","after lifetime"}){
     string phase=change.Split(' ')[0];
     shared.Clear();shared.Add(CopyWindow(a));shared.Add(CopyWindow(b));
     busy=paused=pinned=true;afterTransfer=false;target=a.handle;pid=a.process;
     route=new[]{"指出收藏夹","切换到编辑器","切回上一个窗口","点它"};
     task=String.Join("然后",route);leg=0;steps.Clear();
     var trail=windowTrail=new WindowTrail(lookup);
     var mark=indicated=new Reference{handle=a.handle,process=a.process,name="收藏夹",kind="TabItem",
       frame=new Rect(20,30,80,25),runtime=new[]{1,2},expires=DateTime.UtcNow.AddSeconds(80)};
     var deadline=mark.expires;
     trail.SaveMark();leg++;
     trail.Arrive(b,b.handle);
     target=b.handle;pid=b.process;steps.Add("切换到 "+b.name);leg++;
     var proposal=new Reply{action="switch",window=0,seq=seq};
     new SwitchTargets().Bind(proposal,trail.Guard(a,null));
     if(change=="earlier edit"){input.Text="别的指令";input.Clear();}
     waitingFocus=CopyWindow(a);focusTail="";focusUntil=DateTime.UtcNow.AddSeconds(60);
     var wait=focusWait=new FocusWait(Environment.TickCount);
     var owner=routeFocus=new RouteFocus(a,proposal);
     if(change=="erased"||change=="retired"){input.Text="别的指令";input.Clear();}
     if(change=="retired")wait=focusWait=new FocusWait(Environment.TickCount);
     if(change=="expired mark")mark.expires=DateTime.UtcNow.AddSeconds(-1);
     input.Text="继";input.Text="继续";wait.edits.ClearResume();
     if(change=="earlier edit"||change=="erased"||change=="retired"||change=="expired mark"){
       if(owner.ResumeInputAccepted(wait))throw new Exception("old mark revived: "+change);
       continue;
     }
     if(!owner.ResumeInputAccepted(wait)||owner.Take(a,b.handle)||leg!=2||steps.Count!=1)
       throw new Exception("wrong foreground advanced the route");
     input.Text="继续";wait.edits.ClearResume();
     var attempt=new FocusAttempt();
     if(!owner.ResumeInputAccepted(wait)||!owner.Take(a,a.handle))throw new Exception("clean typed resume refused");
     Action invalidate=()=>{
       if(change.EndsWith(" replacement")){indicated=mark;indicated=null;}
       if(change.EndsWith(" runtime"))mark.runtime[0]++;
       if(change.EndsWith(" lifetime"))mark.expires=deadline.AddSeconds(1);
     };
     if(phase=="before"){
       if(owner.ReadyToResume(wait,lookup,()=>{invalidate();return a.handle;},attempt))
         throw new Exception("manual return authorized stale mark: "+change);
       continue;
     }
     trail.Arrive(a,a.handle,()=>owner.ReadyToResume(wait,lookup,()=>a.handle,attempt));
     // Simulate the local Select side effects without touching the desktop.
     target=a.handle;pid=a.process;speechEpoch++;steps.Add("切换到 "+a.name);
     int samples=0,fronts=0;
     bool advanced=owner.AdvanceOnce(wait,attempt,h=>{
       var current=lookup(h);
       if(change=="reuse"||change=="late reuse"&&++samples==2)current.process++;
       return current;
     },()=>{
       if(change=="route")route[3]="打开设置";
       if(change=="scope")shared.Reverse();
       if(change=="history")steps[0]="已改动";
       if(change=="timeout")focusUntil=DateTime.UtcNow.AddSeconds(-1);
       if(change=="new wait")focusWait=new FocusWait(Environment.TickCount);
       if(phase=="after")invalidate();
       if(change=="new transfer")afterTransfer=true;
       if(change=="speech")speechEpoch++;
       return change=="changed focus"||change=="late focus"&&++fronts==2?b.handle:a.handle;
     });
     if(advanced!=(change=="stable")||leg!=2||steps.Count!=2)
       throw new Exception("manual route advanced unexpectedly: "+change);
     if(advanced){
       if(owner.AdvanceOnce(wait,attempt,lookup,()=>a.handle))throw new Exception("replayed manual continuation");
       leg++;trail.ResumeMark();
       if(indicated!=mark||!confirmSpokenReference||mark.expires!=deadline)
         throw new Exception("return changed approval or refreshed the mark");
     }
   }
   steps.Clear();indicated=null;confirmSpokenReference=false;
   afterTransfer=busy=paused=pinned=false;routeFocus=null;focusWait=null;waitingFocus=null;focusTail=null;windowTrail=null;
   Console.WriteLine("PASS manual marked return accepts exact typed continue, preserves lifetime, rejects 6 late mark changes and advances the original tail once");
 }
 static void CheckNumberedReturn(Shared a,Shared b){
   foreach(string word in new[]{"切换回起始窗口","回到一开始的那个应用","切回本次任务开始时的窗口","返回到任务开始时的那个应用"})
     if(WindowReturn(word)!=ReturnTo.Origin||WindowLabel(word)!=""||!UnclearSpeech(word,.45))
       throw new Exception("unrecognized origin: "+word);
   foreach(string word in new[]{"切换回到刚才切换前的窗口","回到上一次切换前的那个应用","切回上次切换前的窗口"})
     if(WindowReturn(word)!=ReturnTo.Previous||WindowLabel(word)!="")throw new Exception("previous window: "+word);
   if(WindowReturn("切回上上次切换前的窗口")!=ReturnTo.TwoBack||
      WindowLabel("切换到“起始窗口”")!="起始窗口"||
      RevisedWindow("切到编辑器然后切回上次切换前的窗口不对改成起始窗口")!="切到编辑器然后切回起始窗口")
     throw new Exception("named, corrected or two-back destination");
   foreach(string word in new[]{"不要切换回起始窗口","输入回到任务开始时的窗口","切换回“起始窗口”",
       "切换回起始窗口并发送","切换回那个窗口","返回上次","回到切换前的窗口"})
     if(WindowReturn(word)!=ReturnTo.None)throw new Exception("ambiguous return accepted: "+word);
   string number,tail;
   if(!SplitWindowAnswer("第二个再切换回起始窗口",out number,out tail)||WindowNumber(number)!=2||
      WindowReturn(tail)!=ReturnTo.Origin||SplitWindowAnswer("第二个再切换回起始窗口然后发送",out number,out tail))
     throw new Exception("numbered return admitted a non-navigation action");
   foreach(string change in new[]{"stable","source","process","route","task","sharing","history","row","caption","ticket"}){
     task="切到草稿然后切换回起始窗口";leg=0;route=new[]{"切到草稿","切换回起始窗口"};
     target=a.handle;pid=a.process;windowTrail=null;
     shared.Clear();shared.Add(CopyWindow(a));shared.Add(CopyWindow(b));
     var hits=new System.Collections.Generic.List<Shared>{CopyWindow(a),CopyWindow(b)};
     var list=new WindowNumbers{label="草稿",ticket=seq,until=DateTime.UtcNow.AddSeconds(60)};
     bool resolving=false;
     list.Describe(hits,h=>{
       if(resolving&&h==b.handle){
         if(change=="source")target=b.handle;
         if(change=="process")pid++;
         if(change=="route")route[1]="切回上一个窗口";
         if(change=="task")task="切换到其他应用";
         if(change=="sharing")shared.Reverse();
         if(change=="history")windowTrail=new WindowTrail(k=>k==a.handle?a:b);
         if(change=="row")list.items[0].process++;
         if(change=="caption")list.captions[0]="另一份草稿";
         if(change=="ticket")list.ticket++;
       }
       return new Rect(h==a.handle?0:500,0,400,300);
     });
     hits.Reverse();resolving=true;
     try{
       var selected=list.Resolve(1,hits);
       if(change!="stable"||!SameWindow(selected,a))throw new Exception("stale window choice: "+change);
     }catch(InvalidOperationException){if(change=="stable")throw;}
   }
   windowTrail=null;
   Console.WriteLine("PASS numbered switch final row, route, scope and explicit navigation return phrases");
 }
 // Unshown controller. Both foreground and identity reads are synthetic.
 public static void CheckWindowRecovery(string xaml){
   bar=(Window)XamlReader.Parse(File.ReadAllText(xaml));
   input=(TextBox)bar.FindName("input");
   input.TextChanged+=delegate{RecordInputChange();};
   Combo("vision").SelectedIndex=0;
   var a=new Shared{handle=new IntPtr(701),process=71,name="草稿"};
   var b=new Shared{handle=new IntPtr(702),process=72,name="草稿"};
   Func<IntPtr,Shared> lookup=h=>h==b.handle?CopyWindow(b):null;
   Func<FocusWait> begin=()=>{
     busy=paused=true;pinned=false;routeFocus=null;windowTrail=null;
     target=a.handle;pid=a.process;
     shared.Clear();shared.Add(CopyWindow(a));shared.Add(CopyWindow(b));
     task="切到草稿然后向下滚动";leg=0;route=new[]{"切到草稿","向下滚动"};
     waitingFocus=CopyWindow(b);focusTail=route[1];
     focusUntil=DateTime.UtcNow.AddSeconds(60);
     return focusWait=new FocusWait(Environment.TickCount);
   };
   foreach(string change in new[]{"closed","process","title","takeover","speech","input","stable"}){
     var sample=begin();
     var live=CopyWindow(b);
     int fronts=0;
     var result=sample.CheckFocus(h=>live,()=>{
       fronts++;
       if(fronts==1){
         if(change=="closed")live=null;
         if(change=="process")live.process++;
         if(change=="title")live.name="其他草稿";
       }else{
         if(change=="speech")speechEpoch++;
         if(change=="input")input.Text="用户草稿";
         if(change=="takeover")return a.handle;
       }
       return b.handle;
     });
     if((result==FocusResult.Arrived)!=(change=="stable"))throw new Exception("focus handoff "+change+" "+result);
     input.Clear();
   }
   Console.WriteLine("PASS 7 focus handoff samples, late close, reuse, rename, takeover, speech, edits and stable");
   var wait=begin();
   if(wait.CheckFocus(lookup,()=>a.handle)!=FocusResult.Waiting||
      wait.CheckFocus(lookup,()=>b.handle)!=FocusResult.Arrived)
     throw new Exception("manual switch must wait for the exact same-title window");
   foreach(string change in new[]{"handle","process","rename","shared order","unshare","shared title",
       "source","source process","task","step","future","expired","replacement","stopped"}){
     wait=begin();
     var result=wait.CheckFocus(h=>{
       var actual=lookup(h);
       if(change=="handle")actual.handle=a.handle;
       if(change=="process")actual.process++;
       if(change=="rename")actual.name="新草稿";
       if(change=="replacement")focusWait=new FocusWait(Environment.TickCount);
       return actual;
     },()=>{
       if(change=="shared order")shared.Reverse();
       if(change=="unshare")shared.RemoveAt(0);
       if(change=="shared title")shared[0].name="改名";
       if(change=="source")target=b.handle;
       if(change=="source process")pid++;
       if(change=="task")task="打开设置";
       if(change=="step")leg++;
       if(change=="future")route[1]="向上滚动";
       if(change=="expired")focusUntil=DateTime.UtcNow.AddSeconds(-1);
       if(change=="stopped")busy=false;
       return b.handle;
     });
     if(result!=FocusResult.Interrupted)throw new Exception("stale manual focus accepted: "+change);
     if(change=="replacement"&&!focusWait.Valid())throw new Exception("replacement wait lost");
   }
   wait=begin();
   if(wait.CheckFocus(lookup,()=>{
     input.Text="继续";wait.edits.ClearResume();return b.handle;
   })!=FocusResult.Interrupted||!wait.Valid())
     throw new Exception("a second typed resume re-authorized an earlier lookup");
   if(wait.CheckFocus(lookup,()=>{speechEpoch++;return b.handle;})!=FocusResult.Interrupted||
      wait.CheckFocus(lookup,()=>b.handle)!=FocusResult.Arrived)
     throw new Exception("speech interruption must revoke just the old foreground lookup");
   target=b.handle;pid=b.process;
   var owner=routeFocus=new RouteFocus(b,null);
   wait=focusWait=new FocusWait(Environment.TickCount);
   if(!owner.Take(CopyWindow(b),b.handle)||!owner.ReadyToResume(wait,lookup,()=>b.handle))
     throw new Exception("stable manual route refused");
   var prior=new FocusAttempt();
   speechEpoch++;
   if(owner.ReadyToResume(wait,lookup,()=>b.handle,prior)||!prior.Current(true))
     throw new Exception("route rebound to a newer utterance before final lookup");
   if(owner.ReadyToResume(wait,lookup,()=>{shared.Reverse();return b.handle;}))
     throw new Exception("manual route accepted changed sharing during final lookup");
   routeFocus=null;focusWait=null;waitingFocus=null;focusTail=null;busy=paused=false;
   foreach(string change in new[]{"closed","reuse","rename","scope","target","focus","edit","speech","stable"}){
     var staged=new FocusAttempt();
     seq++;speechEpoch++;target=b.handle;pid=b.process;pinned=false;
     shared.Clear();shared.Add(CopyWindow(b));
     input.Text="向下滚动";
     int reads=0;
     bool accepted=staged.StagedFor(b,"向下滚动",h=>{
       var live=lookup(h);
       if(++reads==2){
         if(change=="closed")return null;
         if(change=="reuse")live.process++;
         if(change=="rename")live.name="另一份草稿";
         if(change=="scope")shared.Add(a);
         if(change=="target")target=a.handle;
         if(change=="edit")input.Text="保留输入";
         if(change=="speech")speechEpoch++;
       }
       return live;
     },()=>change=="focus"&&reads==2?a.handle:b.handle);
     if(accepted!=(change=="stable")||input.Text!=(change=="edit"?"保留输入":"向下滚动"))
       throw new Exception("staged handoff "+change);
     input.Clear();
   }
   Console.WriteLine("PASS 9 staged handoff samples, preserved input and exact destination required");
   var resumed=new FocusAttempt();
   seq++;speechEpoch++;
   if(!resumed.Released())throw new Exception("stable remainder handoff refused");
   input.Text="向下滚动";
   if(!resumed.Released("向下滚动"))throw new Exception("stable staged remainder refused");
   input.Text="用户草稿";
   if(resumed.Released("向下滚动"))throw new Exception("edited draft accepted as remainder");
   input.Text="向下滚动";
   if(resumed.Released("向下滚动"))throw new Exception("edit undo restored remainder authorization");
   input.Clear();
   CheckNumberedReturn(a,b);
   CheckManualMarkReturn();
   Console.WriteLine("PASS focus resume rejects reentrant typing, new speech and edited remainder");
   Console.WriteLine("PASS manual focus recovery, exact identity, frozen scope, route and wait replacement");
 }
}
