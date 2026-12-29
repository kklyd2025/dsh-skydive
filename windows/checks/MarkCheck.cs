using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Diagnostics;
using System.Threading.Tasks;

partial class Dive {
 static async Task ReferenceAudio(){
   using(var engine=new Offline()){
     engine.Load();
     engine.Transcript=(text,final,stamp)=>Console.WriteLine((final?"final ":"partial ")+text);
     engine.Failed=e=>{Console.WriteLine(e.Message);Environment.ExitCode=1;};
     foreach(var phrase in new[]{"点第二个","点第二个，不对，第三个","点第二个不对第三个","不对，改选第三项","请帮我点一下它","切换到上一个","再点它"}){
       Console.WriteLine("audio "+phrase);
       await FeedSpeech(engine,await Synthesize(phrase),false);
       await engine.ReviewsDone();
     }
   }
 }
 static IntPtr spokenMarkTest;
 static bool audioNumbers;
 static bool testingPrevious;
 static bool testingSwitch;
 static bool ExpectedSpokenMark(string text){return audioNumbers?RefersToMark(text):testingSwitch?SwitchGoal(text).HasValue:testingPrevious?Neighbour(text)==-1:Ordinal(text)==-1;}
 static async Task SpeakSwitch(Offline engine,string command){
   await FeedSpeech(engine,await Synthesize(command),true);
   await engine.ReviewsDone();await Task.Delay(320);
   for(int i=0;i<100&&busy&&!paused&&pending==null;i++)await Task.Delay(50);
 }
 const int MoveSampleTab=0x8046;
 static void MarkSample(string title){
   var tabs=new TabControl();
   int clicks=0;
   var report=new TextBlock{Margin=new Thickness(12)};
   var root=new StackPanel();root.Children.Add(tabs);root.Children.Add(report);
   var box=new CheckBox{Content="深色模式"};
   var count=new TextBlock{Text="变更 0"};int changes=0;
   box.Checked+=delegate{count.Text="变更 "+(++changes);};
   box.Unchecked+=delegate{count.Text="变更 "+(++changes);};
   root.Children.Add(box);root.Children.Add(count);
   tabs.Items.Add(new TabItem{Header="首页",Width=74});
   foreach(var tag in new[]{"A","B","C"})tabs.Items.Add(new TabItem{Header="详情",Tag=tag,Width=74});
   tabs.SelectedIndex=0;report.Text="选择次数 0";
   tabs.SelectionChanged+=delegate{
     var item=tabs.SelectedItem as TabItem;
     if(item!=null&&item.Tag!=null)report.Text="选择次数 "+(++clicks)+" 目标 "+item.Tag;
   };
   var win=new Window{Title=title,Content=root,Width=420,Height=230,Left=130,Top=320};
   win.SourceInitialized+=delegate{
     HwndSource.FromHwnd(new WindowInteropHelper(win).Handle).AddHook(
       delegate(IntPtr handle,int message,IntPtr wp,IntPtr lp,ref bool done){
         if(message==MoveSampleTab+1){box.IsChecked=false;done=true;}
         if(message==MoveSampleTab){
           var first=tabs.Items[1];tabs.Items.RemoveAt(1);tabs.Items.Insert(2,first);
           win.UpdateLayout();done=true;
         }
         return IntPtr.Zero;
       });
   };
   var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(95)};
   timer.Tick+=delegate{win.Close();};timer.Start();
   new Application().Run(win);
 }
 static async Task MarkCommand(string command){
   input.Text=command;Submit();
   for(int i=0;i<180&&busy&&pending==null;i++)await Task.Delay(50);
   if(busy&&pending==null)throw new Exception("mark command timeout "+status.Text);
 }
 static async Task ReferencePreview(VoiceGate gate,string phrase,int index){
   SpeechEvent(gate,phrase,true);
   for(int i=0;i<160&&busy&&pending==null;i++)await Task.Delay(50);
   if(pending==null||pending.action!="click"||!Shown("controls")||!status.Text.Contains("第 "+index+" 项"))
     throw new Exception("reference preview "+index+" "+status.Text);
 }
 static async Task NumberAudioPreview(Offline engine,string phrase,int index,bool mustConfirm){
   int previous=seq;
   if(FrontApp()!=followSample.handle)await FocusSample(followSample);
   Record("audio number start "+phrase);
   await SpeakSwitch(engine,phrase);
   if(mustConfirm)await Task.Delay(Delay+320);
   if(seq==previous||!busy||paused||pending==null||pending.action!="click"||!Shown("controls")||
      !status.Text.Contains("第 "+index+" 项")||mustConfirm&&(!Check("auto")||!confirmSpokenReference))
     throw new Exception("spoken number mismatch "+index+" "+status.Text);
   Record("audio number preview "+index+" automatic="+Check("auto")+" held="+confirmSpokenReference);
 }
 static async Task VerifyReferenceChange(){
   string exe=Process.GetCurrentProcess().MainModule.FileName;
   string tag=Guid.NewGuid().ToString("N").Substring(0,8);
   bool auto=Check("auto");int mode=Combo("vision").SelectedIndex;
   Process first=null,other=null;
   bool audio=Environment.GetCommandLineArgs().Contains("--number-audio");
   Offline engine=null;
   try{
     if(audio){engine=new Offline();await Task.Run(()=>engine.Load());}
     Reset();Show();checkingFollow=true;
     ((CheckBox)bar.FindName("auto")).IsChecked=false;
     Combo("vision").SelectedIndex=0;
     first=Process.Start(new ProcessStartInfo(exe,"--mark-sample 甲"+tag){UseShellExecute=false});
     var from=await WaitSample(first,"甲"+tag);
     followSample=from;
     await FocusSample(from);
     await MarkCommand("点击详情");
     if(pinned||indicated==null||indicated.group==null||indicated.group.ids.Length!=3)throw new Exception("initial numbered list "+status.Text);
     var gate=new VoiceGate();
     if(audio){
       audioNumbers=true;spokenMarkTest=from.handle;
       WireVoice(engine,(text,final)=>{Record("audio number "+(final?"recognized ":"partial ")+text);});
       await NumberAudioPreview(engine,"点第二个",2,false);
       ((CheckBox)bar.FindName("auto")).IsChecked=true;
       await NumberAudioPreview(engine,"点第二个不对第三个",3,true);
     }else{
       await ReferencePreview(gate,"点第二个",2);
       int old=seq;
       SpeechEvent(gate,"点第二个，不对",false);
       if(pending!=null||busy||seq==old||indicated==null)throw new Exception("old approval retained");
       await ReferencePreview(gate,"点第二个，不对，第三个",3);
     }
     var before=await Task.Run(()=>Scan(from.handle,from.process));
     if(!before.Any(x=>x.name=="选择次数 0"))throw new Exception("clicked before approval");
     Record("ordinal old preview cancelled new preview third zero clicks");
     Confirm(true);
     for(int i=0;i<150&&busy;i++)await Task.Delay(50);
     var after=await Task.Run(()=>Scan(from.handle,from.process));
     if(busy||!after.Any(x=>x.name=="选择次数 1 目标 C")||indicated==null||indicated.group.chosen!=3)
       throw new Exception("ordinal replacement not verified "+status.Text);
     Record("ordinal confirmed third once");
     if(audio){
       ((CheckBox)bar.FindName("auto")).IsChecked=false;
       await NumberAudioPreview(engine,"再点它",3,false);
       await NumberAudioPreview(engine,"切换到上一个",2,false);
       Mute();spokenMarkTest=IntPtr.Zero;audioNumbers=false;
     }else{
       await ReferencePreview(gate,"请帮我点一下她",3);
       await ReferencePreview(gate,"切换到上一个",2);
     }
     Record("pronoun and relative previews verified");
     Stop(false,true);
     other=Process.Start(new ProcessStartInfo(exe,"--mark-sample 乙"+tag){UseShellExecute=false});
     var to=await WaitSample(other,"乙"+tag);
     followSample=to;
     await FocusSample(to);
     SpeechEvent(gate,"再点他",true);
     for(int i=0;i<160&&busy&&pending==null;i++)await Task.Delay(50);
     if(pinned||target!=to.handle||busy||pending!=null||indicated!=null||!status.Text.Contains("重新指出"))
       throw new Exception("reference crossed windows "+status.Text);
     var second=await Task.Run(()=>Scan(to.handle,to.process));
     after=await Task.Run(()=>Scan(from.handle,from.process));
     if(!second.Any(x=>x.name=="选择次数 0")||!after.Any(x=>x.name=="选择次数 1 目标 C"))
       throw new Exception("reference changed selection");
     Record("identical second window rejected stale pronoun both counts unchanged");
   }finally{
     if(engine!=null){Mute();engine.Dispose();}
     audioNumbers=false;spokenMarkTest=IntPtr.Zero;
     checkingFollow=false;followSample=null;
     foreach(var child in new[]{first,other})if(child!=null){if(!child.HasExited)child.CloseMainWindow();child.Dispose();}
     ((CheckBox)bar.FindName("auto")).IsChecked=auto;Combo("vision").SelectedIndex=mode;
   }
 }
 static async Task VerifyMarks(){
   var id="编号验收"+Guid.NewGuid().ToString("N").Substring(0,7);
   var auto=Check("auto");int mode=Combo("vision").SelectedIndex;
   using(var sample=Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,"--mark-sample "+id){UseShellExecute=false})){
     try{
       var w=await WaitSample(sample,id);Reset();Show();pinned=true;shared.Add(w);Select(w);
       ((CheckBox)bar.FindName("auto")).IsChecked=false;Combo("vision").SelectedIndex=0;
       await Task.Delay(340);
       POINT before,after;if(!GetCursorPos(out before))throw new Exception("mouse unavailable");
       await VerifyDock();
       Record("dock edges expansion reopen avoidance mouse unchanged");
       await MarkCommand("预演：点击详情");
       if(indicated==null||indicated.group==null||indicated.group.ids.Length!=3||marker==null||
          !(marker.Content is Canvas)||((Canvas)marker.Content).Children.Count!=6||!marker.IsVisible)
         throw new Exception("missing marks "+status.Text);
       Record("three labels rendered");
       await MarkCommand("点第四个");
       if(busy||pending!=null||marker==null||!marker.IsVisible||!status.Text.Contains("范围"))throw new Exception("out of range");
       Record("invalid ordinal blocked");
       await MarkCommand("点第二个");
       if(!Shown("controls")||pending==null||pending.action!="click")throw new Exception("missing preview "+status.Text);
       if(!PointerMessage(w.handle,MoveSampleTab,0,IntPtr.Zero))throw new Exception("reorder failed");
       await Task.Delay(200);Confirm(true);
       for(int i=0;i<120&&busy;i++)await Task.Delay(50);
       var scan=await Task.Run(()=>Scan(w.handle,w.process));
       if(!scan.Any(x=>x.name=="选择次数 0")||!status.Text.Contains("变化"))throw new Exception("reorder "+status.Text);
       Record("reordered tab blocked");
       await MarkCommand("点击详情");
       if(indicated==null||indicated.group==null||marker==null)throw new Exception("ambiguous click "+status.Text);
       await MarkCommand("2号");
       if(pending==null||!Shown("controls"))throw new Exception("missing second preview "+status.Text);
       Confirm(true);
       for(int i=0;i<120&&busy;i++)await Task.Delay(50);
       scan=await Task.Run(()=>Scan(w.handle,w.process));
       Record("tab readback "+String.Join("/",scan.Where(x=>x.name.StartsWith("选择次数 ")).Select(x=>x.name))+" status "+status.Text);
       if(!scan.Any(x=>x.name=="选择次数 1 目标 A")||busy||indicated==null||indicated.group.chosen!=2||marker!=null)throw new Exception("wrong tab "+status.Text);
       if(!GetCursorPos(out after)||Movement(before,after))throw new Exception("mouse moved");
       var shown=indicated.group;
       var options=Candidates(scan,shown);
       for(int pos=0;pos<options.Length;pos++)
         Record("tab box "+shown.frames[pos]+" -> "+options[pos].rect+" same="+shown.ids[pos].SequenceEqual(options[pos].element.GetRuntimeId()));
       Record("second tab once mouse unchanged");
       await MarkCommand("再点它");
       if(pending==null||!Shown("controls")||!status.Text.Contains("第 2 项"))throw new Exception("repeat missing "+status.Text);
       Confirm(true);
       for(int i=0;i<150&&busy;i++)await Task.Delay(50);
       scan=await Task.Run(()=>Scan(w.handle,w.process));
       if(busy||!scan.Any(x=>x.name=="选择次数 1 目标 A"))throw new Exception("repeat chose wrong tab "+status.Text);
       Record("same target repeated without switching");
       await MarkCommand("标出所有标签页");
       if(indicated==null||indicated.group==null||indicated.group.ids.Length!=4)throw new Exception("role list "+status.Text);
       using(var engine=new Offline()){
         try{
           spokenMarkTest=w.handle;
           await Task.Run(()=>engine.Load());
           WireVoice(engine,(text,final)=>{if(final)Record("ordinal recognized "+text);});
           await FeedSpeech(engine,await Synthesize("点最后一个"),true);
           await engine.ReviewsDone();await Task.Delay(300);
           for(int i=0;i<110&&busy&&pending==null;i++)await Task.Delay(60);
           if(pending==null||!Shown("controls")||pending.action!="click"||Ordinal(task)!=-1)
             throw new Exception("voice mark missing "+status.Text);
           Confirm(true);
           for(int i=0;i<120&&busy;i++)await Task.Delay(50);
           scan=await Task.Run(()=>Scan(w.handle,w.process));
           if(busy||!scan.Any(x=>x.name=="选择次数 2 目标 C"))throw new Exception("voice target "+status.Text);
           Record("spoken last tab verified");
           spokenMarkTest=IntPtr.Zero;
           await MarkCommand("点下一个");
           if(busy||pending!=null||marker==null||!status.Text.Contains("范围"))throw new Exception("wrapped past last");
           Record("next beyond last blocked");
           spokenMarkTest=w.handle;testingPrevious=true;
           await FeedSpeech(engine,await Synthesize("点上一个"),true);
           await engine.ReviewsDone();await Task.Delay(300);
           for(int i=0;i<150&&busy&&pending==null;i++)await Task.Delay(60);
           if(pending==null||!Shown("controls")||Neighbour(task)!=-1||!status.Text.Contains("第 3 项"))
             throw new Exception("spoken previous missing "+status.Text);
           Confirm(true);
           for(int i=0;i<150&&busy;i++)await Task.Delay(50);
           scan=await Task.Run(()=>Scan(w.handle,w.process));
           if(busy||!scan.Any(x=>x.name=="选择次数 3 目标 A")||!GetCursorPos(out after)||Movement(before,after))
             throw new Exception("spoken previous target "+status.Text);
           Record("spoken previous verified mouse unchanged");
         }finally{testingPrevious=false;spokenMarkTest=IntPtr.Zero;Mute();}
       }
       if(!PointerMessage(w.handle,MoveSampleTab,0,IntPtr.Zero))throw new Exception("follow reorder failed");
       await Task.Delay(200);await MarkCommand("再点它");
       if(busy||pending!=null||indicated!=null||!status.Text.Contains("重新"))throw new Exception("stale repeat");
       Record("stale repeat blocked");
       await MarkCommand("标出所有标签页");
       indicated.expires=DateTime.UtcNow.AddSeconds(-1);
       await MarkCommand("点最后一个");
       if(busy||pending!=null||indicated!=null)throw new Exception("expired reference");
       Record("expired group blocked");
       ((CheckBox)bar.FindName("auto")).IsChecked=true;
       Record("switch roles "+String.Join(",",scan.Where(x=>x.name=="深色模式").Select(x=>x.kind)));
       await MarkCommand("标出深色模式");
       if(indicated==null||indicated.kind!="CheckBox")throw new Exception("switch missing "+status.Text);
       await MarkCommand("帮我打开它");
       if(!Shown("controls")||pending==null||pending.text!="开启")throw new Exception("switch approval "+status.Text);
       Confirm(true);for(int i=0;i<120&&busy;i++)await Task.Delay(50);
       if(busy||!status.Text.Contains("已核对"))throw new Exception("switch on "+status.Text);
       await MarkCommand("打开它");
       if(busy||!status.Text.Contains("已是目标状态"))throw new Exception("repeat on "+status.Text);
       Record("switch on confirmed repeat ignored");
       await MarkCommand("关掉它");
       if(pending==null||!PointerMessage(w.handle,MoveSampleTab+1,0,IntPtr.Zero))throw new Exception("change during preview");
       await Task.Delay(150);Confirm(true);for(int i=0;i<120&&busy;i++)await Task.Delay(50);
       if(busy||!status.Text.Contains("已是目标状态"))throw new Exception("reverse "+status.Text);
       Record("switch changed during preview no reversal");
       foreach(var cmd in new[]{"把它打开","取消勾选它"}){
         await MarkCommand(cmd);
         if(pending==null||!Shown("controls"))throw new Exception("missing confirmation "+cmd);
         Confirm(true);for(int i=0;i<120&&busy;i++)await Task.Delay(50);
         if(busy||!status.Text.Contains("已核对"))throw new Exception(cmd+status.Text);
       }
       scan=await Task.Run(()=>Scan(w.handle,w.process));
       if(!scan.Any(x=>x.name=="变更 4")||!GetCursorPos(out after)||Movement(before,after))throw new Exception("switch count or mouse");
       Record("switch off verified four changes mouse unchanged");
       var voiceInput=LastInput();
       using(var engine=new Offline()){
         try{
           testingSwitch=true;spokenMarkTest=w.handle;
           await Task.Run(()=>engine.Load());
           WireVoice(engine,(text,final)=>{if(final)Record("switch recognized "+text);});
           await SpeakSwitch(engine,"帮我打开它");
           if(pending==null||pending.text!="开启"||!Shown("controls"))throw new Exception("voice switch preview "+status.Text);
           Record("spoken switch waiting for approval");
           await SpeakSwitch(engine,"不对，改成关掉它");
           if(busy||pending!=null||!status.Text.Contains("已是目标状态")||indicated==null)throw new Exception("voice correction "+status.Text);
           Record("spoken correction kept switch without write");
           await SpeakSwitch(engine,"帮我打开它");
           if(pending==null||pending.text!="开启")throw new Exception("voice second preview "+status.Text);
           POINT stopOrigin;
           bool stopOriginRead=GetCursorPos(out stopOrigin);
           var stopInput=LastInput();
           await SpeakSwitch(engine,"停止");
           bool clearedBeforeConfirm=!busy&&pending==null&&indicated==null;
           Confirm(true);await Task.Delay(450);
           scan=await Task.Run(()=>Scan(w.handle,w.process));
           bool unchanged=scan.Any(x=>x.name=="变更 4");
           bool cursorRead=GetCursorPos(out after);
           bool cursorChanged=cursorRead&&Movement(before,after);
           Record("switch stop check clearedBeforeConfirm="+clearedBeforeConfirm+
             " busy="+busy+" pending="+(pending!=null)+" reference="+(indicated!=null)+
             " fourChanges="+unchanged+" cursorRead="+cursorRead+" cursorChanged="+cursorChanged+
             " stopOriginRead="+stopOriginRead+" movedBeforeStop="+(stopOriginRead&&Movement(before,stopOrigin))+
             " movedDuringStop="+(stopOriginRead&&cursorRead&&Movement(stopOrigin,after))+
             " inputBeforeStop="+(voiceInput!=stopInput)+" inputDuringStop="+(stopInput!=LastInput()));
           if(!clearedBeforeConfirm||busy||pending!=null||indicated!=null||!unchanged||!cursorRead||cursorChanged)
             throw new Exception("voice switch stop "+status.Text);
           Record("spoken stop cleared switch no write mouse unchanged");
         }finally{testingSwitch=false;spokenMarkTest=IntPtr.Zero;Mute();}
       }
       var previousSpeed=opt.speed;
       try{
         opt.speed=0;
         await MarkCommand("标出深色模式");await MarkCommand("打开它");
         if(pending==null||pending.text!="开启")throw new Exception("missing slow preview");
         Confirm(true);await Task.Delay(125);
         if(!busy||agent==null)throw new Exception("slow flight not visible");
         Stop();await Task.Delay(620);
         scan=await Task.Run(()=>Scan(w.handle,w.process));
         if(busy||agent!=null||!scan.Any(x=>x.name=="变更 4"))throw new Exception("late toggle after stop");
         Record("deliberate flight interrupted no write");
         await MarkCommand("标出深色模式");
         long[] times=new long[3];
         foreach(int pace in new[]{0,1,2}){
           opt.speed=pace;
           await MarkCommand(pace==1?"关掉它":"打开它");
           if(pending==null||!Shown("controls"))throw new Exception("speed trial preview");
           var timer=Stopwatch.StartNew();
           Confirm(true);for(int i=0;i<300&&busy;i++)await Task.Delay(15);
           times[pace]=timer.ElapsedMilliseconds;
           if(busy||!status.Text.Contains("已核对"))throw new Exception("speed trial "+status.Text);
         }
         Record("switch confirmation through readback ms="+String.Join("/",times));
         scan=await Task.Run(()=>Scan(w.handle,w.process));
         if(times[0]<times[2]+200||!scan.Any(x=>x.name=="变更 7")||!GetCursorPos(out after)||Movement(before,after))
           throw new Exception("action speed or switch count");
         Record("three speeds verified mouse unchanged");
       }finally{opt.speed=previousSpeed;}
     }finally{
       if(!sample.HasExited)sample.CloseMainWindow();
       Reset();HideBar();((CheckBox)bar.FindName("auto")).IsChecked=auto;Combo("vision").SelectedIndex=mode;
     }
   }
 }
 static async void MarkCheck(){
   Record("BEGIN "+ownPid);
   bool host=Environment.GetCommandLineArgs().Contains("--marks-host");
   try{
     if(host){
       await Task.Delay(3500);
       if(bar.IsVisible)throw new Exception("浮条已打开，取消自动测试");
       await RunCase("marks",VerifyMarks);
     }else await VerifyMarks();
   }
   catch(Exception e){Record("marks error "+e.GetBaseException().Message);}
   finally{Record("END");if(!host)bar.Close();}
 }
}
