using System;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;

partial class Dive {
 static IntPtr scrollTest;
 static void ScrollSample(string name){
   using(var moved=System.Threading.EventWaitHandle.OpenExisting(name)){
     var tabs=new TabControl();
     var rows=new StackPanel();
     for(int i=1;i<=42;i++)rows.Children.Add(new TextBlock{Text="记录 "+i,Height=26});
     var page=new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Visible,CanContentScroll=false};
     AutomationProperties.SetName(page,"详情区域");
     var help=new TextBlock();
     tabs.Items.Add(new TabItem{Header="首页"});
     tabs.Items.Add(new TabItem{Header="设置",Content=page});
     tabs.Items.Add(new TabItem{Header="帮助",Content=help});
     int settings=0,moves=0,visits=0;
     page.ScrollChanged+=(s,e)=>{if(e.VerticalChange>0){moves++;moved.Set();}};
     tabs.SelectionChanged+=delegate{
       if(tabs.SelectedIndex==1){
         settings++;
         if(name.StartsWith("慢响应验收")){
           using(var entered=System.Threading.EventWaitHandle.OpenExisting(name+"entered"))entered.Set();
           System.Threading.Thread.Sleep(5800);
         }
         ((TextBlock)rows.Children[0]).Text="进入设置 "+settings+" 访问帮助 "+visits;
       }
       if(tabs.SelectedIndex==2)help.Text="设置 "+settings+" 滚动 "+moves+" 帮助 "+(++visits)+" 偏移 "+page.VerticalOffset;
     };
     var win=new Window{Title=name,Content=tabs,Width=430,Height=320,Left=120,Top=260};
     var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(70)};
     timer.Tick+=delegate{win.Close();};timer.Start();new Application().Run(win);
   }
 }
 static Task VerifyScroll(){return VerifyScroll(false);}
 static Task VerifyMidStop(){return VerifyScroll(true,true);}
 static async Task VerifyScroll(bool repeated,bool halt=false){
   var id="滚动验收"+Guid.NewGuid().ToString("N").Substring(0,8);
   var auto=Check("auto");int mode=Combo("vision").SelectedIndex;
   using(var moved=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.ManualReset,id))
   using(var sample=Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,"--scroll-sample "+id){UseShellExecute=false})){
     try{
       var w=await WaitSample(sample,id);
       Reset();Show();pinned=true;shared.Add(w);Select(w);scrollTest=w.handle;
       ((CheckBox)bar.FindName("auto")).IsChecked=true;Combo("vision").SelectedIndex=0;
       using(var engine=new Offline()){
         await Task.Run(()=>engine.Load());
         bool final=false,early=false;string prefix="";
         WireVoice(engine,(text,end)=>{
           Record("scroll "+(end?"final ":"partial ")+text);
           if(end){early=moved.WaitOne(0);Record("scroll sample moved before final="+early);final=true;prefix=String.Join("/",spoken);Record("scroll early "+prefix);}
         });
         var wave=await Synthesize(repeated?"打开设置，然后向下滚动，然后向下滚动，然后打开帮助":"打开设置，然后向下滚动，然后打开帮助");
         POINT before,after;if(!GetCursorPos(out before))throw new Exception("cursor unavailable");
         var initialInput=LastInput();
         uint stopInput=initialInput;
         POINT stopOrigin=before;bool stopOriginRead=false;
         var feeding=FeedSpeech(engine,wave,true);
         if(halt){
           while(!feeding.IsCompleted&&!final&&spoken.Count==0)await Task.Delay(12);
           var button=Btn("stop");
           if(final||busy||spoken.Count!=1||spoken[0]!="打开设置"||!button.IsVisible||!button.IsEnabled||
              !button.IsHitTestVisible||button.ActualWidth<20||!Btn("mic").IsVisible||!Btn("mic").IsHitTestVisible)
             throw new Exception("stop unavailable between clauses");
           Record("speech stop visible after tab");
           // Screenshot rendering is synchronous. Keep it out of the timed
           // button path unless explicitly producing a UI reference.
           if(Environment.GetCommandLineArgs().Contains("--capture-stop"))RenderBar("speech-stop.png");
           var peer=new ButtonAutomationPeer(button);
           stopOriginRead=GetCursorPos(out stopOrigin);stopInput=LastInput();
           ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
           await Task.Delay(120);
           if(CanStopSpeech()||busy||agent!=null||status.Text!="已停止"||!Btn("mic").IsVisible)
             throw new Exception("stop did not clear preview");
         }
         await feeding;await engine.ReviewsDone();
         await Task.Delay(300);
         if(halt){
           var items=await Task.Run(()=>Scan(w.handle,w.process));
           bool tab=items.Any(x=>x.name=="进入设置 1 访问帮助 0");
           bool scrolled=moved.WaitOne(0),live=CanStopSpeech(),cursorRead=GetCursorPos(out after);
           bool cursorChanged=cursorRead&&Movement(before,after);
           Record("speech stop check tab="+tab+" moved="+scrolled+" final="+final+" busy="+busy+
             " queued="+(queuedFinal!=null)+" live="+live+" sameListener="+(listener==engine)+
             " cursorRead="+cursorRead+" cursorChanged="+cursorChanged+" stopOriginRead="+stopOriginRead+
             " movedBeforeStop="+(stopOriginRead&&Movement(before,stopOrigin))+
             " movedDuringStop="+(stopOriginRead&&cursorRead&&Movement(stopOrigin,after))+
             " inputBeforeStop="+(initialInput!=stopInput)+" inputDuringStop="+(stopInput!=LastInput()));
           if(!tab||scrolled||final||listener!=engine||live||busy||queuedFinal!=null||!cursorRead||cursorChanged)
             throw new Exception("speech stop check failed");
           Record("speech stop one tab zero scroll zero help mouse unchanged");
           return;
         }
         for(int i=0;i<240&&(!final||busy||speechActing);i++)await Task.Delay(80);
         Mute();
         var list=await Task.Run(()=>Scan(w.handle,w.process));
         var report=list.FirstOrDefault(x=>x.name.StartsWith("设置 "));
         Record("scroll readback "+(report==null?"none":report.name)+" status "+status.Text);
         if(!final||busy||report==null||
           !report.name.StartsWith("设置 1 滚动 "+(repeated?"2":"1")+" 帮助 1 偏移 ")||report.name.EndsWith("偏移 0")||
           !GetCursorPos(out after)||Movement(before,after))throw new Exception("incorrect scroll chain");
         Record("scroll exact counts mouse unchanged");
         if(!early||!(prefix=="打开设置/向下滚动"||repeated&&prefix=="打开设置/向下滚动/向下滚动"))
           throw new Exception("second action not verified before final");
         Record("scroll two early once mouse unchanged");
       }
     }finally{
       scrollTest=IntPtr.Zero;Mute();Reset();HideBar();
       ((CheckBox)bar.FindName("auto")).IsChecked=auto;Combo("vision").SelectedIndex=mode;
       if(!sample.HasExited)sample.CloseMainWindow();
     }
   }
 }
 static Task VerifySlowSpeech(){return VerifySlowSpeech(false);}
 static async Task VerifySlowSpeech(bool revise){
   var id="慢响应验收"+Guid.NewGuid().ToString("N");
   var auto=Check("auto");
   using(var moved=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.ManualReset,id))
   using(var entered=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.ManualReset,id+"entered"))
   using(var sample=Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,"--scroll-sample "+id){UseShellExecute=false})){
     try{
       var w=await WaitSample(sample,id);
       Reset();Show();pinned=true;shared.Add(w);Select(w);scrollTest=w.handle;
       ((CheckBox)bar.FindName("auto")).IsChecked=true;
       await Task.Delay(500);
       var gate=new VoiceGate();
       const string phrase="打开设置然后向下滚动然后打开帮助";
       SpeechEvent(gate,phrase,false);
       if(!await Task.Run(()=>entered.WaitOne(6000))||!speechActing)throw new Exception("slow tab not entered "+status.Text);
       var timer=Stopwatch.StartNew();
       SpeechEvent(gate,phrase,true);
       if(queuedFinal!=phrase)throw new Exception("final not queued");
       Record("slow final queued during tab");
       if(revise){
         SpeechEvent(gate,phrase+"不对",false);
         if(speechActing||busy||queuedFinal!=null||!status.Text.Contains("等待改口"))throw new Exception("old action survived correction");
         Record("revision discarded queue while tab blocked");
         SpeechEvent(gate,phrase,true);
         if(!status.Text.Contains("重新说一遍"))throw new Exception("stale final after revision");
       }else{
       while(speechActing&&timer.ElapsedMilliseconds<4900)await Task.Delay(30);
       if(!status.Text.Contains("响应超时")||speechActing||busy||queuedFinal!=null||timer.ElapsedMilliseconds>=4900)
         throw new Exception("slow action not bounded "+status.Text);
       Record("slow action stopped ms="+timer.ElapsedMilliseconds);
       }
       var result=status.Text;
       await Task.Delay(6400-(int)timer.ElapsedMilliseconds);
       var items=await Task.Run(()=>Scan(w.handle,w.process));
       if(result!=status.Text||busy||spoken.Count!=0||moved.WaitOne(0)||!items.Any(x=>x.name=="进入设置 1 访问帮助 0"))
         throw new Exception("slow action replayed "+status.Text);
       Record("late result ignored one tab zero scroll zero help");
     }finally{
       scrollTest=IntPtr.Zero;Reset();HideBar();
       ((CheckBox)bar.FindName("auto")).IsChecked=auto;
       if(!sample.HasExited)sample.CloseMainWindow();
     }
   }
 }
 static async void ScrollCheck(){
   Record("BEGIN "+ownPid);
   try{if(Environment.GetCommandLineArgs().Contains("--slow-scroll"))await VerifySlowSpeech();else if(Environment.GetCommandLineArgs().Contains("--stop-scroll"))await VerifyMidStop();else await VerifyScroll(Environment.GetCommandLineArgs().Contains("--repeat-scroll"));}
   catch(Exception e){Record("scroll error "+e.GetBaseException().Message);}
   finally{Record("END");bar.Close();}
 }
}
