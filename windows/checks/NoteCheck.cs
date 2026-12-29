using System;
using System.Diagnostics;
using System.Text;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Automation;
partial class Dive {
 static async Task VerifyNote(bool focus=false,bool handoff=false){
   var code=Guid.NewGuid().ToString("N").Substring(0,9);
   var title="手稿"+code+".txt";
   var path=Path.Combine(SpeechAssets.Output,title);
   var exe=Process.GetCurrentProcess().MainModule.FileName;
   var blue="蓝纸"+code;var white="白纸"+code;
   var original="开头 星河"+code+" 结尾";
   var expected=original+"\r\n星河"+code;
   Process note=null,a=null,b=null;
   ClassicNote edit=null;
   var auto=Check("auto");
   if(Environment.OSVersion.Platform!=PlatformID.Win32NT)throw new Exception("requires classic Notepad");
   using(var file=File.Open(path,FileMode.CreateNew,FileAccess.Write))
   using(var writer=new StreamWriter(file,Encoding.Unicode))writer.Write(original);
   try{
     note=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"notepad.exe"),"\""+path+"\""){UseShellExecute=false});
     a=Process.Start(new ProcessStartInfo(exe,"--selection-sample "+blue){UseShellExecute=false});
     b=Process.Start(new ProcessStartInfo(exe,"--selection-sample "+white){UseShellExecute=false});
     var from=await WaitSample(a,blue);var to=await WaitSample(b,white);
     Shared w=null;
     for(int i=0;i<65;i++){
       note.Refresh();
       if(note.HasExited)throw new Exception("classic Notepad unavailable");
       if(note.MainWindowHandle!=IntPtr.Zero&&note.MainWindowTitle.StartsWith(title+" - ")){
         w=new Shared{handle=note.MainWindowHandle,name=note.MainWindowTitle,process=note.Id};break;
       }
       await Task.Delay(100);
     }
     if(w==null||!ValidWindow(w))throw new Exception("missing sample note");
     // The title can appear before the Edit is enabled. Retry discovery only.
     for(int attempt=0;attempt<35;attempt++){
       if(!ValidWindow(w)||note.HasExited)throw new Exception("sample note changed");
       try{
         var candidate=ClassicNote.Open(w);
         if(candidate!=null&&candidate.Read(4096)==original){edit=candidate;break;}
       }catch(Exception){if(attempt==34)throw;}
       await Task.Delay(120);
     }
     if(edit==null)throw new Exception("test document mismatch");
     Record("classic Notepad ready "+note.Id);
     Reset();Show();await Task.Delay(420);
     ((System.Windows.Controls.CheckBox)bar.FindName("auto")).IsChecked=true;
     if(FindWindow(title).handle!=w.handle||FindWindow(white).handle!=to.handle||FindWindow(blue).handle!=from.handle)
       throw new Exception("ambiguous sample");
     POINT start,end;if(!GetCursorPos(out start))throw new Exception("no cursor");
     var clip=GetClipboardSequenceNumber();
     var alias=Path.GetFileNameWithoutExtension(title);
     string read="把"+alias+"里我选的这段话填到"+white+"的备注";
     edit.Signal(0xb1,3,5+code.Length);
     input.Text=read;Submit();await WaitBatch(0);
     var field=selection.writer;
     if(selection.sourceNote==null||selection.from.handle!=w.handle||selection.to.handle!=to.handle||
        selection.text!="星河"+code||field.Current.Value!="旧内容")throw new Exception("note preview");
     edit.Signal(0xb1,0,2);Confirm(true);
     for(int i=0;i<120&&busy;i++)await Task.Delay(85);
     if(busy||field.Current.Value!="旧内容"||!status.Text.Contains("变化"))throw new Exception("selection drift "+status.Text);
     Record("note changed selection blocked");
     edit.Signal(0xb1,3,5+code.Length);
     input.Text=read;Submit();await WaitBatch(0);
     if(selection.from.handle!=w.handle||selection.to.handle!=to.handle||selection.text!="星河"+code)throw new Exception("source changed");
     var reviewed=selection;
     uint inputBefore=LastInput();
     Confirm(true);
     for(int i=0;i<150&&busy&&(!paused||selection==reviewed&&reviewed.started);i++)await Task.Delay(85);
     Record("note dispatched="+reviewed.dispatched+" destination exact="+(field.Current.Value=="星河"+code));
     Record("note input changed during transfer="+(inputBefore!=LastInput()));
     if(busy||field.Current.Value!="星河"+code||!status.Text.StartsWith("已填写并核对"))throw new Exception("note source "+status.Text);
     Record("note source exact");
     string append="把"+blue+"里选中文字另起一行追加到"+alias+"的正文"+(focus?"然后切换到"+alias:"");
     input.Text=append;Submit();await WaitBatch(0);
     if(selection.targetNote==null||selection.output!=expected||selection.to.handle!=w.handle||selection.from.handle!=from.handle)throw new Exception("append preview");
     Confirm(true);await Task.Delay(110);Stop();await Task.Delay(900);
     if(edit.Read(4096)!=original)throw new Exception("cancel wrote text");
     Record("note cancel verified");
     input.Text=append;Submit();await WaitBatch(0);
     if(selection.targetNote==null||selection.targetNote.edit!=edit.edit||selection.output!=expected||selection.from.handle!=from.handle||selection.old!=original)throw new Exception("preview changed");
     Confirm(true);
     if(handoff){
       for(int j=0;j<150&&busy&&!paused&&!afterTransfer;j++)await Task.Delay(30);
       if(!busy||paused||!afterTransfer||batch==null||batch.plans.Count!=0||selection!=null||
          pending==null||pending.action!="switch"||edit.Read(4096)!=expected)
         throw new Exception("missing switch checkpoint "+status.Text);
       // Enter the same recovery state without relying on an OS denial. A
       // real foreground change and a single undo are required below.
       var destination=batch.destination;
       WaitForWrittenWindow(destination);
       if(!paused||pending!=null||!Shown("controls")||GetForegroundWindow()==w.handle)
         throw new Exception("missing manual handoff");
       await Task.Delay(550);
       if(!paused||!busy||edit.Read(4096)!=expected||!ValidWindow(destination))
         throw new Exception("handoff advanced without target");
       if(!GetCursorPos(out end)||Movement(start,end)||clip!=GetClipboardSequenceNumber()||File.ReadAllText(path)!=original)
         throw new Exception("external change before handoff");
       Record("note handoff paused after one write");
       bool manual=Array.IndexOf(Environment.GetCommandLineArgs(),"--manual-focus")>=0;
       if(!manual&&!SetForegroundWindow(destination.handle)&&GetForegroundWindow()!=destination.handle)
         throw new Exception("test could not activate sample note");
       for(int j=0;j<(manual?1500:50)&&busy;j++)await Task.Delay(70);
       if(busy||paused||!status.Text.StartsWith("已填写并核对，已切换到"))throw new Exception("handoff not observed "+status.Text);
       Record("note handoff observed real foreground");
       if(manual)await Task.Delay(1800);
     }
     for(int i=0;i<120&&busy;i++)await Task.Delay(85);
     if(paused)throw new Exception("append paused verified="+(edit.Read(4096)==expected)+" "+status.Text);
     if(busy||edit.Read(4096)!=expected||FindWindow(alias).handle!=w.handle)throw new Exception("note output or alias changed");
     if(focus){
       if(GetForegroundWindow()!=w.handle||target!=w.handle||!status.Text.Contains(alias))throw new Exception("append failed "+status.Text);
       Record("note unsaved foreground verified");
     }else if(!status.Text.StartsWith("已填写并核对"))throw new Exception("note append failed "+status.Text);
     Record("note unsaved alias verified");
     bool mouseSame=GetCursorPos(out end)&&!Movement(start,end);
     bool clipboardSame=clip==GetClipboardSequenceNumber();
     bool diskSame=File.ReadAllText(path)==original;
     Record("note external mouseSame="+mouseSame+" clipboardSame="+clipboardSame+" diskSame="+diskSame);
     if(!diskSame||edit.Read(4096)!=expected)throw new Exception("sample changed before undo");
     if(mouseSame&&clipboardSame)Record("note append verified mouse clipboard disk unchanged");
     if(edit.Signal(0xc7)==0||edit.Read(4096)!=original)throw new Exception("undo failed");
     Record("note undo restored");
     if(!mouseSame||!clipboardSame)throw new Exception("external change");
   }finally{
     Reset();HideBar();((System.Windows.Controls.CheckBox)bar.FindName("auto")).IsChecked=auto;
     foreach(var p in new[]{a,b})if(p!=null){if(!p.HasExited)p.CloseMainWindow();p.Dispose();}
     if(note!=null){
       if(!note.HasExited&&edit!=null){
         note.Refresh();
         if(note.MainWindowHandle==edit.window.handle&&note.MainWindowTitle.TrimStart('*')==edit.window.name&&
            File.ReadAllText(path)==original){
           if(edit.Read(4096)==expected)edit.Signal(0xc7);
           if(edit.Read(4096)==original){
             if(edit.Signal(0xb8)!=0)edit.Signal(0xb9,0);
             if(edit.Read(4096)==original)note.CloseMainWindow();
             note.WaitForExit(1500);
           }
         }
       }
       if(note.HasExited&&File.ReadAllText(path)==original)File.Delete(path);
       note.Dispose();
     }
   }
 }
 static async void NoteCheck(){
   Record("BEGIN "+ownPid);
   bool host=Array.IndexOf(Environment.GetCommandLineArgs(),"--note-host")>=0;
   try{
     if(host){
       // Keep the application's own launch/focus activity outside this test.
       // Input after any confirmation still aborts the attempted write.
       var stamp=LastInput();int quiet=0;
       for(int i=0;i<100&&(i<48||quiet<16);i++){
         await Task.Delay(250);
         if(bar.IsVisible)throw new Exception("浮条已打开，取消自动测试");
         var current=LastInput();
         if(current==stamp)quiet++;else{
           quiet=0;stamp=current;
           Record("note startup input timestamp changed");
         }
       }
       if(quiet<16)throw new Exception("桌面仍有输入，取消自动测试");
       Record("note startup quiet ms="+(quiet*250));
       if(Array.IndexOf(Environment.GetCommandLineArgs(),"--note-handoff")>=0)
         await RunCase("handoff",()=>VerifyNote(true,true));
       else await RunCase("note",()=>VerifyNote());
     }else await VerifyNote(Array.IndexOf(Environment.GetCommandLineArgs(),"--note-focus")>=0,
                            Array.IndexOf(Environment.GetCommandLineArgs(),"--note-handoff")>=0);
   }
   catch(Exception e){Record("note error "+e.GetBaseException().Message);}
   finally{Record("END");if(!host)bar.Close();}
 }
}
