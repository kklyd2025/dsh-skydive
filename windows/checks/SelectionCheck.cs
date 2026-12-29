using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

partial class Dive {
 [DllImport("user32")]static extern uint GetClipboardSequenceNumber();
 static void SelectionSample(string title){
   bool source=title.StartsWith("蓝纸");
   var box=new TextBox{Text=source?"开头 星河"+title.Substring(2)+" 结尾":"旧内容",Margin=new Thickness(16),Height=46};
   if(title.StartsWith("白纸")){
     box.TextChanged+=delegate{
       if(!box.Text.StartsWith("慢速星河"))return;
       System.Threading.EventWaitHandle signal;
       if(System.Threading.EventWaitHandle.TryOpenExisting("SkydiveWrite"+title,out signal)){
         using(signal){signal.Set();System.Threading.Thread.Sleep(500);}
       }
     };
   }
   AutomationProperties.SetName(box,source?"正文":"备注");
   var w=new Window{Title=title,Content=box,Width=350,Height=148,Left=source?75:530,Top=235};
   if(title.StartsWith("黄纸")){
     var tabs=new TabControl{Height=75};
     tabs.Items.Add(new TabItem{Header="首页"});
     var settings=new TabItem{Header="设置"};tabs.Items.Add(settings);
     int hits=0;
     tabs.SelectionChanged+=delegate{
       if(tabs.SelectedIndex==1)settings.Content=new TextBlock{Text="设置进入次数 "+(++hits)};
     };
     w.Content=null;var root=new StackPanel();root.Children.Add(box);root.Children.Add(tabs);
     w.Left=920;w.Height=230;w.Content=root;
   }
   if(source)w.ContentRendered+=delegate{box.Focus();box.Select(3,title.Length);};
   var timeout=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(85)};
   timeout.Tick+=delegate{w.Close();};timeout.Start();new Application().Run(w);
 }
 static bool tracingTransfer;
 static async Task VerifySelection(){
   tracingTransfer=true;
   try{await VerifySelectionCore();}finally{tracingTransfer=false;}
 }
 static async Task VerifySelectionCore(){
   var exe=Process.GetCurrentProcess().MainModule.FileName;
   string code=Guid.NewGuid().ToString("N").Substring(0,7),src="蓝纸"+code,dst="白纸"+code;
   Process a=null,b=null;
   try{
     a=Process.Start(new ProcessStartInfo(exe,"--selection-sample "+src){UseShellExecute=false});
     b=Process.Start(new ProcessStartInfo(exe,"--selection-sample "+dst){UseShellExecute=false});
     var from=await WaitSample(a,src);var to=await WaitSample(b,dst);
     Reset();Show();await Task.Delay(450);
     if(FindWindow(src).process!=a.Id||FindWindow(dst).process!=b.Id)throw new Exception("test target changed");
     string command="把"+src+"里选中的文字填到"+dst+"的备注";
     if(!SelectionRequest(command))throw new Exception("local route missing");
     Func<Task> preview=async ()=>{
       input.Text=command;Submit();
       for(int j=0;j<100&&busy&&pending==null;j++)await Task.Delay(100);
       if(selection==null||selection.from.process!=from.process||selection.to.process!=to.process||
          selection.text!="星河"+code||pending==null||pending.action!="selection"||!Shown("controls"))
         throw new Exception("preview failed "+status.Text.Split('\n')[0]);
     };
     await preview();
     var writer=selection.writer;
     if(await Task.Run(()=>writer.Current.Value)!="旧内容")throw new Exception("premature write");
     Confirm(true);await Task.Delay(95);Stop();await Task.Delay(850);
     if(await Task.Run(()=>writer.Current.Value)!="旧内容")throw new Exception("cancel failed");
     Record("selection cancel verified");
     await preview();
     await Task.Run(()=>writer.SetValue("已修改"));
     Confirm(true);for(int j=0;j<80&&busy;j++)await Task.Delay(100);
     if(await Task.Run(()=>writer.Current.Value)!="已修改"||!status.Text.Contains("已变化"))throw new Exception("mutation guard "+status.Text.Split('\n')[0]);
     Record("selection mutation blocked");
     await preview();
     var source=selection.source.element;
     var saved=await Task.Run(()=>{
       var pattern=(TextPattern)source.GetCurrentPattern(TextPattern.Pattern);
       var range=pattern.GetSelection()[0].Clone();
       pattern.DocumentRange.Select();
       return range;
     });
     Confirm(true);for(int j=0;j<80&&busy;j++)await Task.Delay(100);
     if(await Task.Run(()=>writer.Current.Value)!="已修改"||!status.Text.Contains("已变化"))throw new Exception("source guard "+status.Text.Split('\n')[0]);
     Record("selection source changed blocked");
     await Task.Run(()=>saved.Select());
     await preview();
     POINT start,end;
     if(!GetCursorPos(out start))throw new Exception("no cursor");
     uint clip=GetClipboardSequenceNumber();
     Confirm(true);for(int j=0;j<90&&busy;j++)await Task.Delay(100);
     if(!GetCursorPos(out end)||await Task.Run(()=>writer.Current.Value)!="星河"+code||!status.Text.StartsWith("已填写并核对"))
       throw new Exception("readback failed "+status.Text.Split('\n')[0]);
     Record("selection verified mouse="+(start.x==end.x&&start.y==end.y)+" clipboard="+(clip==GetClipboardSequenceNumber()));
     await VerifyBatch(exe,code,command,writer);
   }finally{
     foreach(var p in new[]{a,b})if(p!=null){if(!p.HasExited)p.CloseMainWindow();p.Dispose();}
     Reset();HideBar();
   }
 }
 static async Task WaitBatch(int order){
   for(int i=0;i<160&&busy&&(selection==null||pending==null||batch==null||batch.next!=order);i++)await Task.Delay(70);
   if(!busy||selection==null||pending==null||pending.action!="selection"||batch==null||batch.next!=order||
      !Shown("controls"))throw new Exception("missing batch preview "+order+" "+status.Text.Split('\n')[0]);
 }
 static async Task VerifyBatch(string exe,string code,string command,ValuePattern one){
   bool auto=Check("auto");var id="黄纸"+code;
   using(var third=Process.Start(new ProcessStartInfo(exe,"--selection-sample "+id){UseShellExecute=false})){
     try{
       var w=await WaitSample(third,id);
       ((CheckBox)bar.FindName("auto")).IsChecked=true;
       var editor=await Task.Run(()=>Scan(w.handle,third.Id).Single(x=>x.kind=="Edit").element);
       var two=await Task.Run(()=>(ValuePattern)editor.GetCurrentPattern(ValuePattern.Pattern));
       await Task.Run(()=>one.SetValue("保留"));
       var text=command.Replace("填到","追加到")+"，然后另起一行追加到"+id+"的备注";
       input.Text=command+"然后追加到白纸"+code+"的备注";Submit();
       for(int i=0;i<100&&busy&&pending==null;i++)await Task.Delay(90);
       if(busy||pending!=null||!status.Text.Contains("重复")||await Task.Run(()=>one.Current.Value)!="保留")
         throw new Exception("duplicate target");
       Record("batch duplicate rejected");
       input.Text=text;Submit();await WaitBatch(0);
       var other=GetForegroundWindow()==w.handle?selection.to.handle:w.handle;
       var otherField=other==w.handle?editor:selection.field.element;
       Confirm(true);await Task.Delay(120);
       await Task.Run(()=>otherField.SetFocus());
       for(int i=0;i<12&&GetForegroundWindow()!=other;i++)await Task.Delay(20);
       if(GetForegroundWindow()!=other){Stop();throw new Exception("sample could not acquire foreground");}
       Record("batch handoff foreground observed");
       for(int i=0;i<40&&busy&&!paused&&pending==null;i++)await Task.Delay(50);
       await Task.Delay(750);
       if(!paused||GetForegroundWindow()!=other||selection==null||selection.dispatched||
          await Task.Run(()=>one.Current.Value)!="保留"||await Task.Run(()=>two.Current.Value)!="旧内容")
         throw new Exception("foreground handoff did not interrupt "+status.Text.Split('\n')[0]);
       Stop();
       Record("batch focus handoff no write");
       using(var signal=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.ManualReset,"SkydiveWrite白纸"+code)){
         await Task.Run(()=>one.SetValue("慢速"));
         input.Text=text;Submit();await WaitBatch(0);var slow=selection;
         Confirm(true);
         if(!await Task.Run(()=>signal.WaitOne(9500)))throw new Exception("missing editor event");
         if(!busy||selection!=slow||!slow.dispatched)throw new Exception("missed slow write");
         Pause();Confirm();
         if(!paused||pending!=null||Shown("controls"))throw new Exception("resume during unverified write");
         for(int i=0;i<120&&busy&&selection==slow;i++)await Task.Delay(80);
         if(!paused||!busy||batch==null||batch.next!=1||pending!=null||!Shown("controls")||
            await Task.Run(()=>two.Current.Value)!="旧内容")throw new Exception("pause advanced to next write");
         Confirm(true);await WaitBatch(1);
         if(await Task.Run(()=>one.Current.Value)!="慢速星河"+code||await Task.Run(()=>two.Current.Value)!="旧内容")
           throw new Exception("replayed interrupted write");
         Stop();
         Record("batch paused during write once next untouched");
         await Task.Run(()=>one.SetValue("保留"));
       }
       input.Text=text;Submit();await WaitBatch(0);
       if(batch.plans.Count!=2||batch.plans[1].to.handle!=w.handle)throw new Exception("unexpected window");
       Confirm(true);await WaitBatch(1);
       if(await Task.Run(()=>one.Current.Value)!="保留星河"+code)throw new Exception("first append");
       Pause();Confirm();await WaitBatch(1);
       if(await Task.Run(()=>one.Current.Value)!="保留星河"+code)throw new Exception("replayed first append");
       Confirm(true);await Task.Delay(100);Stop();await Task.Delay(760);
       if(await Task.Run(()=>two.Current.Value)!="旧内容"||busy||batch!=null||!status.Text.Contains("已核对 1 / 2"))throw new Exception("second cancel");
       Record("batch resume and cancel verified");
       await Task.Run(()=>one.SetValue("首项"));
       input.Text=text;Submit();await WaitBatch(0);
       await Task.Run(()=>two.SetValue("手动保留"));
       if(await Task.Run(()=>two.Current.Value)!="手动保留")throw new Exception("mutation not applied");
       if(paused||!busy||pending==null)throw new Exception("interrupted before batch confirmation");
       Record("batch mutation read back");
       if(GetForegroundWindow()!=w.handle)SetForegroundWindow(w.handle);
       await Task.Delay(90);
       if(GetForegroundWindow()!=w.handle)throw new Exception("missing initial foreground");
       Confirm(true);await WaitBatch(1);
       if(GetForegroundWindow()!=w.handle||await Task.Run(()=>two.Current.Value)!="手动保留")
         throw new Exception("background append lost focus");
       Record("batch original foreground verified");
       Confirm(true);for(int i=0;i<110&&busy;i++)await Task.Delay(80);
       if(busy||!status.Text.Contains("已变化")||!status.Text.Contains("已核对 1 / 2")||
          await Task.Run(()=>two.Current.Value)!="手动保留"||await Task.Run(()=>one.Current.Value)!="首项星河"+code)
         throw new Exception("batch later mutation");
       Record("batch later mutation blocked");
       await Task.Run(()=>{one.SetValue("首项");two.SetValue("旧内容");});
       input.Text=text+"然后切换到"+id+"然后打开设置";Submit();await WaitBatch(0);
       Confirm(true);await WaitBatch(1);
       if(!status.Text.Contains("另起一行")||!status.Text.Contains("切换到"))throw new Exception("incomplete preview");
       Confirm(true);
       for(int i=0;i<250&&busy;i++)await Task.Delay(80);
       var page=await Task.Run(()=>Scan(w.handle,third.Id));
       if(busy||target!=w.handle||!page.Any(x=>x.name=="设置进入次数 1")||await Task.Run(()=>two.Current.Value)!="旧内容"+Environment.NewLine+"星河"+code||
          await Task.Run(()=>one.Current.Value)!="首项星河"+code||last.Contains("星河"+code))
         throw new Exception("multi window "+status.Text.Split('\n')[0]+" tab="+page.Any(x=>x.name=="设置进入次数 1"));
       Record("batch three windows two writes one tab verified");
     }finally{
       ((CheckBox)bar.FindName("auto")).IsChecked=auto;
       if(!third.HasExited)third.CloseMainWindow();
     }
   }
 }
 static async void SelectionCheck(){
   Record("BEGIN "+ownPid);
   try{await VerifySelection();}
   catch(Exception e){Record("selection error "+e.GetBaseException().Message);}
   finally{Record("END");bar.Close();}
 }
}
