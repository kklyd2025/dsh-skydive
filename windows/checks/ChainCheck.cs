using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Text;

partial class Dive {
 static bool chainCheck;
 static IntPtr chainTarget;
 static int chainCalls;

 static TabControl SampleTabs(){
   var tabs=new TabControl();
   tabs.Items.Add(new TabItem{Header="首页",Content="尚未显示编号"});
   var settings=new TabItem{Header="设置"};
   tabs.Items.Add(settings);
   int helpCount=0;
   var help=new TabItem{Header="帮助"};
   tabs.Items.Add(help);
   int count=0;
   tabs.SelectionChanged+=delegate{
     if(tabs.SelectedIndex==2){
       helpCount++;help.Content=new TextBlock{Text="帮助次数 "+helpCount+" 设置次数 "+count};
     }
     if(tabs.SelectedIndex!=1)return;
     count++;
     var code=new Random().Next(100000,999999).ToString();
     settings.Content=new TextBlock{Text="当前页面编号 "+code+"   进入次数 "+count};
   };
   return tabs;
 }
 static void ChainSample(string name){
   var window=new Window{Title=name,Width=420,Height=230,Content=SampleTabs(),Left=105,Top=240};
   var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(150)};
   timer.Tick+=delegate{window.Close();};timer.Start();
   new Application().Run(window);
 }
 static async Task<Shared> WaitSample(Process app,string name){
   for(int i=0;i<240;i++){
     await Task.Delay(125);
     app.Refresh();
     if(app.HasExited)throw new Exception("sample exited "+app.ExitCode);
     var handle=app.MainWindowHandle;
     if(handle==IntPtr.Zero||!app.Responding)continue;
     var w=new Shared{handle=handle,process=app.Id,name=name};
     if(ValidWindow(w)){Record("sample ready "+app.Id);return w;}
   }
   throw new Exception("sample startup timed out");
 }
 static async Task RunCase(string name,Func<Task> run){
   Record("case start "+name);
   try{await run();Record("case finished "+name);}
   catch(Exception e){Record("case error "+name+" "+e.GetBaseException().Message);}
   finally{Reset();HideBar();}
 }
 static async void ChainCheck(){
   string nonce=Guid.NewGuid().ToString("N").Substring(0,8);
   var sourceName="起始窗口 - "+nonce;
   var destName="蓝色画板 - "+nonce;
   var exe=Process.GetCurrentProcess().MainModule.FileName;
   bool auto=Check("auto"),read=opt.read;
   int mode=Combo("vision").SelectedIndex;
   Process a=null,b=null;
   try{
     Record("BEGIN "+Process.GetCurrentProcess().Id);
     await Task.Delay(6000);
     if(Environment.GetCommandLineArgs().Contains("--focus-first"))await RunCase("focus",VerifyFocusResume);
     if(Environment.GetCommandLineArgs().Contains("--grip-first"))await RunCase("grip",VerifyGripHost);
     if(Environment.GetCommandLineArgs().Contains("--reference-first"))await RunCase("reference",VerifyReferenceChange);
     if(Environment.GetCommandLineArgs().Contains("--revision-first")){
       await RunCase("revision",()=>VerifySlowSpeech(true));
       await RunCase("interrupt",VerifyInterrupt);
     }
     if(Environment.GetCommandLineArgs().Contains("--verify-keys"))await RunCase("keys",VerifyShortcuts);
     if(Environment.GetCommandLineArgs().Contains("--verify-release")){
       await RunCase("interrupt",VerifyInterrupt);
       await RunCase("midstop",VerifyMidStop);
       await RunCase("scroll",VerifyScroll);
       await RunCase("slow",VerifySlowSpeech);
       await RunCase("selection",VerifySelection);
       await RunCase("marks",VerifyMarks);
       await RunCase("drag",VerifyDrag);
       await RunCase("layout",VerifyLayout);
       await RunCase("drop",DropCheck);
       if(Environment.GetCommandLineArgs().Contains("--note-first"))await RunCase("notefocus",()=>VerifyNote(true));
     }
     if(Environment.GetCommandLineArgs().Contains("--selection-first"))await VerifySelection();
     if(Environment.GetCommandLineArgs().Contains("--interrupt-first"))await VerifyInterrupt();
     if(Environment.GetCommandLineArgs().Contains("--drop-first")){
       Reset();await DropCheck();Reset();HideBar();
     }
     a=Process.Start(new ProcessStartInfo(exe,"--sample-form \""+sourceName+"\""){UseShellExecute=false});
     b=Process.Start(new ProcessStartInfo(exe,"--chain-target \""+destName+"\""){UseShellExecute=false});
     var from=await WaitSample(a,sourceName);var to=await WaitSample(b,destName);
     Reset();Show();
     bool open=Environment.GetCommandLineArgs().Contains("--unfixed");
     if(!open){pinned=true;shared.Add(from);shared.Add(to);Select(from);}
     Record("chain started pinned="+pinned+" shared="+shared.Count);
     chainCheck=true;chainTarget=to.handle;chainCalls=0;
     Combo("vision").SelectedIndex=0;opt.read=false;
     ((CheckBox)bar.FindName("auto")).IsChecked=true;
     var initial=await Task.Run(()=>Scan(to.handle,to.process));
     if(initial.Any(x=>x.name.Contains("当前页面编号")))throw new Exception("answer visible too soon");
     bool ended=false;
     using(var engine=new Offline()){
       await Task.Run(()=>engine.Load());
       WireVoice(engine,(text,final)=>{
         if(!chainCheck||(!open&&!pinned)||!bar.IsVisible)return;
         Record((final?"chain final ":"chain partial ")+text);
         if(final){ended=true;Record("chain completed before final="+String.Join(" / ",spoken));}
       });
       var wave=await Synthesize("切换到蓝色画板，然后打开设置，然后告诉我当前页面的编号是多少");
       uint stamp=LastInput();var focus=GetForegroundWindow();int quiet=0;
       for(int i=0;i<150&&quiet<14;i++){
         await Task.Delay(100);
         if(stamp!=LastInput()||focus!=GetForegroundWindow()||MousePressed()){
           quiet=0;stamp=LastInput();focus=GetForegroundWindow();
         }else quiet++;
       }
       if(quiet<14)throw new Exception("desktop still in use");
       try{await FeedSpeech(engine,wave,true);}
       finally{Record("chain peak audio queue ms="+engine.PeakFrames*50);}
       await engine.ReviewsDone();
       for(int i=0;i<550&&(!ended||busy||speechActing)&&listener==engine;i++){
         if(!ended&&!busy&&!speechActing&&resultVisible&&status.Text.Contains("已停止"))break;
         await Task.Delay(100);
       }
       Mute();
     }
     if(!ended||busy||!chainCheck||target!=to.handle||!ValidWindow(to))throw new Exception("chain stopped "+status.Text);
     if(open&&(pinned||shared.Count!=1||shared[0].process!=b.Id))throw new Exception("unexpected scope");
     var after=await Task.Run(()=>Scan(to.handle,to.process));
     var row=after.FirstOrDefault(x=>x.name.StartsWith("当前页面编号 "));
     var code=row==null?"":row.name.Split(' ')[1];
     bool ok=spoken.Count==0&&code.Length==6&&status.Text.Contains(code)&&row.name.EndsWith("次数 1")&&chainCalls==1;
     Record("chain verified="+ok+" requests="+chainCalls+" row="+(row==null?"missing":row.name)+" answer="+status.Text);
   }catch(Exception e){Record("chain error "+e.GetBaseException().Message);}
   finally{
     chainCheck=false;chainTarget=IntPtr.Zero;
     foreach(var child in new[]{a,b})if(child!=null){if(!child.HasExited)child.CloseMainWindow();child.Dispose();}
     Reset();HideBar();Combo("vision").SelectedIndex=mode;opt.read=read;((CheckBox)bar.FindName("auto")).IsChecked=auto;
     Record("END");
     if(Environment.GetCommandLineArgs().Contains("--exit-after-check"))bar.Close();
   }
 }
}
