using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

partial class Dive {
 static TaskCompletionSource<Reply> diagnostic;
 static void Record(string line){
   File.AppendAllText(Path.Combine(SpeechAssets.Output,"diagnostic.log"),DateTime.Now.ToString("HH:mm:ss.fff")+" "+line+"\r\n");
 }
 static void RenderBar(string file){
   var root=(FrameworkElement)bar.Content;
   root.UpdateLayout();
   var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap(496,(int)Math.Ceiling(root.ActualHeight+26),96,96,System.Windows.Media.PixelFormats.Pbgra32);
   bmp.Render(root);
   var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
   using(var f=File.Create(Path.Combine(SpeechAssets.Output,file)))png.Save(f);
 }
 static async void LiveCheck(){
   // All UIA targets for this check belong to the temporary form in this process.
   Slider level=null;Window sample=null;TextBox field=null;TabControl tabs=null;int hits=0;
   var ready=new TaskCompletionSource<IntPtr>();
   var oldAuto=Check("auto");
   bool endpoint=false;bool during=false;
   bool speechOnly=Environment.GetCommandLineArgs().Contains("--speech-only");
   try{
     Record("BEGIN "+System.Diagnostics.Process.GetCurrentProcess().Id);
     if(Environment.GetCommandLineArgs().Contains("--ole-only")){await DropCase(true,true);return;}
     if(Environment.GetCommandLineArgs().Contains("--drop-only")){await DropCheck();return;}
     await Task.Delay(2500);
     ((CheckBox)bar.FindName("auto")).IsChecked=true;
     if(!speechOnly&&!Environment.GetCommandLineArgs().Contains("--guidance-only"))
       try{await DesktopCheck();}catch(Exception ex){Record("desktop error "+ex.Message);Reset();}
     if(Environment.GetCommandLineArgs().Contains("--desktop-only"))return;
     var thread=new Thread(()=>{
       try{
         sample=new Window{Title="DSH · 本地验收",Width=400,Height=288,WindowStartupLocation=WindowStartupLocation.CenterScreen};
         var root=new StackPanel{Margin=new Thickness(14)};
         tabs=new TabControl{Height=65};
         tabs.Items.Add(new TabItem{Header="首页",Content="主页"});
         tabs.Items.Add(new TabItem{Header="设置",Content="设置已打开"});
         tabs.SelectionChanged+=delegate{if(tabs.SelectedIndex==1){during=!endpoint;Record("tab selected before final="+during);}};
         field=new TextBox{Height=32,Margin=new Thickness(0,6,0,6)};
         AutomationProperties.SetName(field,"备注");
         var button=new Button{Content="预览结果",Height=36};
         button.Click+=delegate{hits++;button.Content="预览成功";};
         root.Children.Add(tabs);root.Children.Add(field);root.Children.Add(button);level=new Slider{Minimum=10,Maximum=110,Value=30,Height=32};
         AutomationProperties.SetName(level,"缩放");root.Children.Add(level);sample.Content=root;
         sample.Closed+=delegate{Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);};
         sample.Show();ready.SetResult(new WindowInteropHelper(sample).Handle);Dispatcher.Run();
       }catch(Exception e){ready.TrySetException(e);}
     });
     thread.IsBackground=true;thread.SetApartmentState(ApartmentState.STA);thread.Start();
     var handle=await ready.Task;
     var process=System.Diagnostics.Process.GetCurrentProcess().Id;
     diagnosticTarget=handle;
     if(Environment.GetCommandLineArgs().Contains("--guidance-only")){
       Show();target=handle;pid=process;
       await Task.Delay(300);
       view=await Task.Run(()=>Observe(handle,process,0));
       await VerifyGuidance(view.controls,tabs);
       pinned=true;
       var item=view.controls.First(x=>x.kind=="TabItem"&&x.name=="设置");
       var transform=System.Windows.PresentationSource.FromVisual(bar).CompositionTarget.TransformFromDevice;
       var corner=transform.Transform(item.rect.TopLeft);
       bar.Left=corner.X-bar.ActualWidth/2;bar.Top=corner.Y-15;
       var originalTop=bar.Top;
       busy=true;paused=false;task="设置在哪里";Arm(0);
       Receive(json.Serialize(new Reply{seq=seq,action="point",id=item.id,message="在这里"}));
       if(!homeTop.HasValue||bar.Top==originalTop||indicated==null)throw new Exception("bar failed to move");
       input.Text="点它";Submit();
       for(int i=0;i<160&&busy&&!paused;i++)await Task.Delay(50);
       Record("follow-up "+status.Text+" selected="+tabs.Dispatcher.Invoke(()=>tabs.SelectedIndex==1)+" restored="+(bar.Top==originalTop));
       POINT oldPos,newPos;GetCursorPos(out oldPos);
       input.Text="把缩放滑块拖到75%";Submit();
       for(int i=0;i<100&&pending==null&&busy;i++)await Task.Delay(40);
       if(pending==null||pending.action!="range"||!Shown("controls")||sample.Dispatcher.Invoke(()=>level.Value)!=30)throw new Exception("missing slider preview");
       Btn("approve").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
       for(int i=0;i<100&&busy&&!paused;i++)await Task.Delay(40);
       GetCursorPos(out newPos);
       Record("slider="+sample.Dispatcher.Invoke(()=>level.Value)+" mouse unchanged="+(oldPos.x==newPos.x&&oldPos.y==newPos.y)+" "+status.Text);
       return;
     }
     sample.Dispatcher.Invoke(()=>{sample.Topmost=true;sample.Activate();});
     await Task.Delay(220);
     Record("has foreground="+(GetForegroundWindow()!=IntPtr.Zero)+" foreground eligible="+Eligible(GetForegroundWindow())+" foreground before show="+(GetForegroundWindow()==handle)+" eligible="+Eligible(handle));
     var original=FrontApp();
     Show();await Task.Delay(450);
     Record("remembered="+(recent==handle)+" bar focused="+(GetForegroundWindow()==hwnd));
     input.Text="测试一下";await Task.Delay(250);
     FollowApp();
     Record("matches active="+(target==original&&original!=IntPtr.Zero)+" auto target="+(target==handle)+" pinned="+pinned+" input detail="+Shown("detail")+" width="+pill.ActualWidth);
     if(Shown("detail")||pinned)throw new Exception("unexpected window picker");
     RenderBar("typing.png");
     input.Clear();
     Arm(250);busy=true;paused=false;status.Text="正在查看窗口…";SyncDisplay();await Task.Delay(210);
     Record("working stop="+Shown("stop")+" activity="+Shown("activity")+" detail="+Shown("detail"));
     RenderBar("working.png");busy=false;SyncDisplay();
     if(Environment.GetCommandLineArgs().Contains("--focus-only"))return;
     if(target!=handle||pid!=process){Record("isolated test window selected for remaining checks");target=handle;pid=process;}
     shared.Clear();shared.Add(new Shared{handle=handle,process=process,name="DSH · 本地验收"});pinned=true;
     ((CheckBox)bar.FindName("auto")).IsChecked=true;
     status.Text="验收中 · 仅使用本地测试窗口";
     view=await Task.Run(()=>Observe(handle,process,0));
     Record("controls "+String.Join(",",view.controls.Select(x=>x.kind+" "+x.name)));
     var items=view.controls;
     var inputItem=items.First(x=>x.kind=="Edit");
     var buttonItem=items.First(x=>x.kind=="Button"&&x.name=="预览结果");
     var box=items.First(x=>x.kind=="TabItem"&&x.name=="设置");
     if(!speechOnly)await VerifyGuidance(items,tabs);
     Mark(box.rect,new Reply{action="point"});await Task.Delay(400);ClearMarkers();
     Record("pointer rendered");
     if(target!=handle||pid!=process)throw new Exception("target changed");
     var preview=await Task.Run(()=>ReadFill(inputItem,handle,process,Bounds(handle),"星河 2468"));
     bool filled=await Task.Run(()=>CommitFill(inputItem,preview,"星河 2468",()=>target==handle));
     bool invoked=await Task.Run(()=>NativeAction(new Reply{action="click"},buttonItem,()=>target==handle));
     await Task.Delay(300);
     Record("edit "+(filled&&sample.Dispatcher.Invoke(()=>field.Text=="星河 2468"))+" click "+(invoked&&hits==1));
     var gate=new VoiceGate();
     bool complete=false;bool early=false;
     using(var voice=new Offline()){
       await Task.Run(()=>voice.Load());
       voice.Volume=v=>voiceLevel=v;
       var started=System.Diagnostics.Stopwatch.StartNew();
       voice.Onset=()=>bar.Dispatcher.BeginInvoke(new Action(()=>{
          if(!busy)return;
          Pause();Record("voice pause="+paused+" at ms="+started.ElapsedMilliseconds);Stop();
       }));
       voice.Result=(text,final)=>{if(final)endpoint=true;bar.Dispatcher.BeginInvoke(new Action(()=>{
         if(target!=handle||pid!=process)return;
         Record((final?"final ":"partial ")+text);
         if(final){complete=true;CancelSpeech();return;}
         SpeechEvent(gate,text,false);
       }));};
       byte[] wav=await Synthesize("打开设置，然后请帮我看看这里都有哪些选项");
       int offset=System.Text.Encoding.ASCII.GetString(wav).IndexOf("data")+8;
       if(BitConverter.ToInt32(wav,24)!=16000)throw new Exception("unexpected sample rate");
       busy=true;Arm(0);started.Restart();
       await Task.Run(()=>{
         for(int i=offset;i<wav.Length+64000;i+=1600){
           var buf=new byte[1600];
           if(i<wav.Length)Buffer.BlockCopy(wav,i,buf,0,Math.Min(1600,wav.Length-i));
           voice.Feed(buf);
           Thread.Sleep(50);
         }
       });
       early=sample.Dispatcher.Invoke(()=>tabs.SelectedIndex==1);
       Record("stream tab changed="+early+" endpoint="+complete+" before final="+during);
     }
     CancelSpeech();
     if(speechOnly)return;
     if(target!=handle||pid!=process)throw new Exception("target changed");
     if(!early){await Task.Run(()=>SelectTab(box,()=>target==handle));await Task.Delay(140);Record("selection fallback="+await Task.Run(()=>Selected(box)));}
     var latest=await Task.Run(()=>Observe(handle,process,0));
     var targetItem=latest.controls.First(x=>x.kind=="TabItem"&&x.name=="首页");
     status.Text="正在等待 DSH 模型定位首页标签…";
     var query=diagnostic=new TaskCompletionSource<Reply>();
     Say(new{seq=-770,task="请点击“首页”标签回到主页。请返回一次 click 并指定该 TabItem 的控件 id。",controls=latest.controls.Select(x=>new{x.id,x.name,x.kind}),windows=new[]{new{id=0,title="DSH 验收",active=true}}});
     Record("sent local form controls to DSH model");
     if(await Task.WhenAny(query.Task,Task.Delay(49000))!=query.Task)throw new Exception("model timeout");
     var reply=await query.Task;
     bool exact=reply.action=="click"&&reply.id==targetItem.id;
     Record("model="+opt.model+" reply="+reply.action+" exact="+exact+" "+(exact?"":reply.message));
     if(exact&&target==handle&&pid==process&&bar.IsVisible){
       view=latest;Mark(targetItem.rect,reply);await Task.Delay(450);ClearMarkers();
       var serial=seq;
       if(target!=handle||!bar.IsVisible)return;
       await Task.Run(()=>SelectTab(targetItem,()=>target==handle&&seq==serial));
       await Task.Delay(180);
       bool back=sample.Dispatcher.Invoke(()=>tabs.SelectedIndex==0);
       bool selected=await Task.Run(()=>Selected(targetItem));
       Record("model action verified application="+back+" UIA="+selected);
     }
   }catch(Exception e){Record("error "+e.GetBaseException().ToString());}
   finally{
     diagnostic=null;diagnosticTarget=IntPtr.Zero;
     if(sample!=null)sample.Dispatcher.Invoke(new Action(()=>sample.Close()));
     ((CheckBox)bar.FindName("auto")).IsChecked=oldAuto;
     Reset();HideBar();Record("END");
     if(speechOnly||Environment.GetCommandLineArgs().Contains("--ole-only")||Environment.GetCommandLineArgs().Contains("--drop-only")||Environment.GetCommandLineArgs().Contains("--guidance-only")||Environment.GetCommandLineArgs().Contains("--desktop-only"))bar.Close();
   }
 }
 static async Task VerifyGuidance(System.Collections.Generic.List<Item> items,TabControl tabs){
   var box=items.First(x=>x.kind=="TabItem"&&x.name=="设置");
   foreach(var phrase in new[]{"设置在哪里？","预演：点击设置"}){
     var check=diagnostic=new TaskCompletionSource<Reply>();
     Say(new{seq=-770,task=phrase,controls=items.Select(x=>new{x.id,x.name,x.kind,box=Region(x.rect,view.area)})});
     if(await Task.WhenAny(check.Task,Task.Delay(4500))!=check.Task)throw new Exception("guidance timeout");
     var mark=await check.Task;
     if(mark.action!="point"||mark.id!=box.id)throw new Exception("unexpected guidance "+mark.message);
     Mark(box.rect,mark);await Task.Delay(350);ClearMarkers();
     if(tabs.Dispatcher.Invoke(()=>tabs.SelectedIndex!=0))throw new Exception("unexpected tab change");
     Record(phrase+" point verified, tab unchanged");
   }
 }
}
