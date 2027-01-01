using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

partial class Dive {
 static void HiddenTabs(bool field=false,bool switches=false){
   System.Windows.Media.RenderOptions.ProcessRenderMode=RenderMode.SoftwareOnly;
   var p=new HwndSourceParameters("Skydive test tabs",420,230){
     WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000080
   };
   using(var host=new HwndSource(p)){
     var tabs=SampleTabs();
     var grid=new Grid();grid.Children.Add(tabs);
     var box=new TextBox{Text="前缀星河后缀",Height=36,VerticalAlignment=VerticalAlignment.Bottom};
     int changes=0;
     var check=new CheckBox{Content="深色模式",VerticalAlignment=VerticalAlignment.Top};
     if(switches){
       tabs.Margin=new Thickness(0,40,0,0);
       grid.Children.Add(check);
       check.Checked+=delegate{changes++;};
       check.Unchecked+=delegate{changes++;};
     }
     if(field){
       tabs.Margin=new Thickness(0,0,0,42);
       grid.Children.Add(box);box.Select(2,2);
       box.TextChanged+=delegate{changes++;};
     }
     host.RootVisual=grid;
     grid.UpdateLayout();
     var dispatcher=Dispatcher.CurrentDispatcher;
     if(IsWindowVisible(host.Handle))throw new Exception("unexpected visibility");
     Console.WriteLine(host.Handle.ToInt64());
     Task.Run(async ()=>{
       while(true){
         var line=Console.ReadLine();
         if(line!="state"&&!(switches&&(line=="switch"||line=="rename"))&&(!field||line!="field"&&line!="shift"&&line!="restore"&&line!="sensitive"&&line!="plain"))break;
         await dispatcher.InvokeAsync(()=>{
           if(line=="sensitive"||line=="plain"){
             System.Windows.Automation.AutomationProperties.SetName(box,line=="plain"?"":new string('A',90)+"API_KEY");
             Console.WriteLine("field renamed");return;
           }
           if(line=="rename"){
             System.Windows.Automation.AutomationProperties.SetName(check,"深色模式并提交");
             Console.WriteLine("renamed");return;
           }
           if(line=="switch"){Console.WriteLine(changes+" "+check.IsChecked);return;}
           if(line!="state"){
             if(line!="field")box.Select(line=="shift"?0:2,2);
             Console.WriteLine(changes+" "+box.Text+" "+box.SelectedText);return;
           }
           var label=((TabItem)tabs.SelectedItem).Content as TextBlock;
           Console.WriteLine(tabs.SelectedIndex+" "+(label==null?"":label.Text));
         });
       }
       dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
     });
     var timeout=new DispatcherTimer{Interval=TimeSpan.FromSeconds(60)};
     timeout.Tick+=delegate{dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);};
     timeout.Start();Dispatcher.Run();
   }
 }
 sealed class HiddenPeer:IDisposable {
   readonly Stopwatch elapsed=Stopwatch.StartNew();
   readonly System.Collections.Concurrent.BlockingCollection<string> replies=new System.Collections.Concurrent.BlockingCollection<string>();
   public Process process;
   public Shared window;
   public HiddenPeer(bool field=false,bool switches=false){
     process=Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,switches?"--hidden-switch":field?"--hidden-field":"--hidden-tabs"){
       UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardInput=true,
       StandardOutputEncoding=System.Text.Encoding.UTF8
     });
     process.OutputDataReceived+=(sender,e)=>{
       if(e.Data==null)replies.CompleteAdding();
       else replies.Add(e.Data);
     };
     process.BeginOutputReadLine();
     Console.WriteLine("spawned "+process.Id+" ms="+elapsed.ElapsedMilliseconds);
   }
   string Read(){
     string row;
     if(!replies.TryTake(out row,window==null?32000:6000))
       throw new Exception("peer "+process.Id+(replies.IsCompleted?" closed":" timeout")+" ms="+elapsed.ElapsedMilliseconds);
     return row;
   }
   public void Connect(){
     window=new Shared{handle=new IntPtr(long.Parse(Read())),process=process.Id,name="Skydive test tabs"};
     if(!Alive())throw new Exception("unexpected peer");
     Console.WriteLine("ready "+process.Id+" ms="+elapsed.ElapsedMilliseconds);
   }
   public bool Alive(){
     int id;
     return !process.HasExited&&!IsWindowVisible(window.handle)&&
       GetWindowThreadProcessId(window.handle,out id)!=0&&id==process.Id;
   }
   public string State(string request="state"){
     process.StandardInput.WriteLine(request);process.StandardInput.Flush();return Read();
   }
   public void Dispose(){
     try{
       process.StandardInput.Close();
       if(!process.WaitForExit(3000)&&!process.HasExited)process.Kill();
       process.WaitForExit();
     }finally{process.Dispose();replies.Dispose();}
   }
 }
 static async Task<string> PairCommand(Offline engine,string phrase,VoiceGate windowGate=null){
   if(engine==null)return windowGate==null?phrase:windowGate.WindowAnswer(phrase,true);
   var results=new System.Collections.Concurrent.ConcurrentQueue<string>();
   var partials=new System.Collections.Concurrent.ConcurrentQueue<string>();
   engine.Transcript=(text,final,stamp)=>{
     if(final)results.Enqueue(text);
     else if(windowGate!=null)partials.Enqueue(text);
   };
   engine.Failed=e=>results.Enqueue("error "+e.Message);
   await FeedSpeech(engine,LocalSpeech.Synthesize(phrase),false);
   await engine.ReviewsDone();
   Console.WriteLine("heard "+phrase+" => "+String.Join("|",results));
   string raw=results.Single();
   if(windowGate!=null){
     Console.WriteLine("window partials "+String.Join("|",partials));
     foreach(var part in partials){
       if(windowGate.Consume(part,false)||windowGate.Hold(part,false)||windowGate.WindowAnswer(part,false)!=null)
         throw new Exception("unexpected partial action");
     }
     if(windowGate.Consume(raw,true)||windowGate.Hold(raw,true))throw new Exception("unexpected control");
     if(phrase.Contains("不对")&&WindowNumber(WindowRevision(raw))!=2)throw new Exception("missing correction");
     if(partials.Any(WindowCorrectionHeard)){
       var replay=new VoiceGate();
       foreach(var part in partials)replay.WindowAnswer(part,false);
       if(replay.WindowAnswer("第一个窗口",true)!="")throw new Exception("stale first window");
       Console.WriteLine("PASS recorded partials blocked simulated stale final");
     }
     return windowGate.WindowAnswer(raw,true);
   }
   return SpokenReference(NumberHint(raw)??raw);
 }
 static void CheckWindowRevision(){
   const string repeated="打开设置了后向下滚动然后向下滚动然后打开帮助";
   if(!StreamingClauses(repeated).SequenceEqual(new[]{"打开设置","向下滚动","向下滚动","打开帮助"})||
      !StreamingClauses("打开设置了后向下滚动").SequenceEqual(new[]{"打开设置","向下滚动"})||
      StreamingClauses("打开设置了后向下").Length!=1||
      StreamingClauses("点击设置了后向下滚动").Length!=1||
      StreamingClauses("填写打开设置了后向下滚动").Length!=1||
      StreamingClauses("打开“设置了后向下滚动”").Length!=1||
      Clauses(repeated).Length!=3)
     throw new Exception("partial scroll boundary");
   Console.WriteLine("PASS partial scroll boundary, repeated scroll, incomplete, click, write and quotes");
   var gate=new VoiceGate();
   const string first="第一个窗口", second="第二个窗口", change="第一个窗口，不对，";
   if(gate.WindowAnswer(change+second,true)!=second||
      gate.WindowAnswer(change,true)!=""||
      gate.WindowAnswer(change+"改成第",true)!=""||
      gate.WindowAnswer(change,false)!=null||gate.WindowAnswer(first,true)!=""||
      gate.WindowAnswer("的一个窗口部队",false)!=null||gate.WindowAnswer(first,true)!=""||
      gate.WindowAnswer(change+second,false)!=null||gate.WindowAnswer(first,true)!=""||
      gate.WindowAnswer(change+second,false)!=null||gate.WindowAnswer(change+first,true)!=""||
      gate.WindowAnswer(change,false)!=null||gate.WindowAnswer(change+second,true)!=second||
      gate.WindowAnswer(first,true)!=first||WindowRevision("填入第一个窗口不对第二个窗口")!=null)
     throw new Exception("window revision");
   foreach(var word in new[]{"停止","取消"}){
     gate.WindowAnswer(change,false);
     if(!gate.Consume(change+word,false)||!gate.Consume(first,true)||gate.Consume(second,true))
       throw new Exception("window stop "+word);
   }
   Console.WriteLine("PASS window correction, incomplete, rescoring, reset, stop and cancel");
   string choice,tail;
   foreach(var literal in new[]{"“第二个”","「第二个窗口」然后打开设置","第二个然后打开“设置”","第一个不对『第二个』","第一个窗口然后打开设置”"}){
     if(gate.WindowAnswer(literal,true)!=""||SplitWindowAnswer(literal,out choice,out tail)||WindowNumber(literal)!=0)
       throw new Exception("quoted window answer accepted");
   }
   if(gate.WindowAnswer("“第二个",false)!=null||gate.WindowAnswer(second,true)!=""||
      gate.WindowAnswer(second,true)!=second||gate.WindowAnswer("输入“第二个窗口然后打开设置”",true)!="输入“第二个窗口然后打开设置”")
     throw new Exception("window answer changed dictation");
   Console.WriteLine("PASS quoted window answers blocked, literal dictation preserved");
   if(gate.WindowAnswer(change+second+"，然后打开设置",true)!=second+"然后打开设置"||
      gate.WindowAnswer(second+"然后删除",true)!=""||
      gate.WindowAnswer(second+"然后打开设置然后",true)!=""||
      gate.WindowAnswer(second+"然后打开设置不对",true)!=""||
      gate.WindowAnswer("输入 A B",true)!="输入 A B"||
      !SplitWindowAnswer(second+"然后打开设置，接着向下滚动",out choice,out tail)||choice!=second)
     throw new Exception("window follow-up");
   BeginRoute("打开首页然后切换到编辑器然后打开帮助");leg=1;
   ContinueWindowRoute("");
   if(route.Length!=3||route[2]!="打开帮助")throw new Exception("lost pending task");
   ContinueWindowRoute(tail);
   if(leg!=1||task!="打开首页然后切换到编辑器然后打开设置然后向下滚动"||route.Length!=4)
     throw new Exception("duplicate or stale task");
   Console.WriteLine("PASS window continuation, preserved prefix, replaced tail, rejected unsafe and incomplete requests");
 }
 static async Task VerifyHiddenPair(bool audio){
   Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
   CheckWindowRevision();
   using(var engine=audio?new Offline():null){
   if(audio)engine.Load();
   using(var a=new HiddenPeer())
   using(var b=new HiddenPeer()){
     a.Connect();
     b.Connect();
     // WPF places both invisible popup fixtures at the origin on some
     // desktops. Give only our own second peer a distinct, verifiable slot.
     if(Bounds(a.window.handle)==Bounds(b.window.handle)){
       if(!a.Alive()||!b.Alive()||!SetWindowPos(b.window.handle,IntPtr.Zero,480,40,0,0,0x215)||
          !b.Alive()||Bounds(a.window.handle)==Bounds(b.window.handle))
         throw new Exception("hidden peer placement");
     }
     var list=new WindowNumbers{ticket=seq,until=DateTime.UtcNow.AddMinutes(1)};
     list.Describe(new[]{a.window,b.window}.ToList(),Bounds);
     var gate=new VoiceGate();
     var current=new[]{b.window,a.window}.ToList();
     var destination=list.Resolve(WindowNumber(await PairCommand(engine,"第二个窗口",gate)),current);
     if(destination!=b.window||a.process.Id==b.process.Id)throw new Exception("wrong process");
     var correction=await PairCommand(engine,"第一个窗口，不对，第二个窗口",gate);
     if(list.Resolve(WindowNumber(correction),current)!=b.window)
       throw new Exception("wrong corrected process");
     string choice,tail;
     var combined=await PairCommand(engine,"第二个窗口然后打开设置",gate);
     if(!SplitWindowAnswer(combined,out choice,out tail)||tail!="打开设置")
       throw new Exception("missing spoken continuation "+combined);
     destination=list.Resolve(WindowNumber(choice),current);
     if(destination!=b.window)throw new Exception("wrong combined destination");
     BeginRoute("切换到编辑器");
     ContinueWindowRoute(tail);
     if(route.Length!=2||route[0]!="切换到编辑器")throw new Exception("wrong combined route");
     leg++;
     Console.WriteLine("combined route "+task);
     Console.WriteLine("source="+a.process.Id+" destination="+b.process.Id);
     await Task.Run(async ()=>{
       target=destination.handle;pid=destination.process;
       view=new View{area=Bounds(target),controls=Scan(target,pid,false,true)};
       if(FirstClause(await PairCommand(engine,"打开设置"))!=CurrentTask())throw new Exception("navigation mismatch");
       var action=Navigation(CurrentTask(),view.controls);
       if(action==null)throw new Exception("missing tab, visible controls="+view.controls.Count);
       var item=view.controls[action.id];
       var group=new MarkGroup{role="TabItem",label="",area=view.area};
       var tabs=Candidates(view.controls,group);
       if(tabs.Length!=3||tabs[1]!=item)throw new Exception("unexpected tab order");
       group.frames=tabs.Select(x=>x.rect).ToArray();
       group.ids=tabs.Select(x=>x.element.GetRuntimeId()).ToArray();
       group.names=tabs.Select(x=>x.name).ToArray();
       group.kinds=tabs.Select(x=>x.kind).ToArray();
       var numbered=new Reference{handle=target,process=pid,group=group,expires=DateTime.UtcNow.AddSeconds(60)};
       if(!audio){
         BeginRoute("点第二个然后再点它然后点下一个");
         if(route.Length!=3||MarkIndex(numbered,CurrentTask())!=2)throw new Exception("lost reference chain");
         var first=FollowMark(numbered,view,MarkIndex(numbered,CurrentTask()));
         if(first==null||first.id!=item.id)throw new Exception("wrong initial numbered tab");
         target=a.window.handle;pid=a.window.process;
         if(FollowMark(numbered,view,2)!=null)throw new Exception("reference crossed to source");
         target=b.window.handle;pid=b.window.process;
       }
       RememberMark(item);
       var saved=indicated;
       if(saved==null)throw new Exception("missing reference");
       try{SelectTab(item,()=>false);throw new Exception("cancel ignored");}
       catch(OperationCanceledException){}
       if(!b.State().StartsWith("0 "))throw new Exception("cancel changed tab");
       Console.WriteLine("before rect="+item.rect+" live="+item.element.Current.BoundingRectangle+" offscreen="+item.element.Current.IsOffscreen);
       SelectTab(item,b.Alive);
       Console.WriteLine("first "+b.State()+" rect="+item.element.Current.BoundingRectangle);
       var frame=SingleTabFrame(saved,item,view.area);
       if(!frame.HasValue)throw new Exception("selection highlight lost");
       var shifted=frame.Value;shifted.Offset(1,0);
       if(TabHighlight(saved.frame,shifted,view.area))throw new Exception("moved tab accepted");
       saved.frame=frame.Value;
       var frames=TabFrames(numbered,item);
       if(frames==null)throw new Exception("numbered tabs changed unexpectedly");
       group.frames=frames;group.chosen=2;
       view=new View{area=Bounds(target),controls=Scan(target,pid,false,true)};
       var repeat=await PairCommand(engine,"再点它");
       if(!RefersToMark(repeat)||SpokenReference(repeat)!="点它")throw new Exception("repeat not recognized");
       action=FollowMark(saved,view,0);
       if(action==null)throw new Exception("repeat reference lost");
       if(!audio){
         leg++;
         var repeated=FollowMark(numbered,view,MarkIndex(numbered,CurrentTask()));
         if(repeated==null||repeated.id!=action.id)throw new Exception("repeat resolved to another tab");
       }
       Console.WriteLine("PASS repeat reference retained, horizontal translation rejected");
       item=view.controls[action.id];
       SelectTab(item,b.Alive);
       if(!Selected(item))throw new Exception("provider verification failed");
       var row=b.State();
       Console.WriteLine("destination "+row);
       if(!row.StartsWith("1 ")||!row.EndsWith("进入次数 1"))throw new Exception("repeat changed state");
       var next=await PairCommand(engine,"下一个");
       var neighbour=MatchOrdinal(numbered,view.controls,MarkIndex(numbered,next));
       if(neighbour==null||neighbour.name!="帮助")throw new Exception("relative reference changed");
       if(!audio){
         leg++;
         var relative=FollowMark(numbered,view,MarkIndex(numbered,CurrentTask()));
         if(relative==null||relative.id!=neighbour.id)throw new Exception("chain lost relative tab");
         Console.WriteLine("PASS numbered route second, repeat, next and cross-process rejection");
       }
       Console.WriteLine("PASS next tab resolved after selection");
       SelectTab(neighbour,b.Alive);
       if(!Selected(neighbour))throw new Exception("next not selected");
       group.frames=TabFrames(numbered,neighbour);
       group.chosen=3;
       if(group.frames==null)throw new Exception("next lost group");
       var updated=Scan(target,pid,false,true);
       if(MatchOrdinal(numbered,updated,MarkIndex(numbered,"下一个"))!=null||
          MatchOrdinal(numbered,updated,MarkIndex(numbered,"上一个")).name!="设置")
         throw new Exception("relative boundary");
     });
     var final=b.State();
     Console.WriteLine("next "+final);
     if(final!="2 帮助次数 1 设置次数 1"||!a.State().StartsWith("0 ")||
        !a.Alive()||!b.Alive())throw new Exception("unexpected state");
     Console.WriteLine("PASS hidden pair, source unchanged, cancel held, target once");
   }
   }
 }
}
