using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using F=System.Windows.Forms;
partial class Dive {
 [DllImport("shell32.dll")] static extern void DragAcceptFiles(IntPtr handle,bool accept);
 [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern uint DragQueryFile(IntPtr h,uint i,StringBuilder file,uint size);
 [DllImport("shell32.dll")] static extern void DragFinish(IntPtr h);
 static string SamplePath(string nonce,int index){
   return Path.Combine(SpeechAssets.Output,nonce+(index==0?" 验收.txt":" 发送到这里.txt"));
 }
 sealed class DropReceiver:F.Form {
   string nonce;
   sealed class Area:F.Panel {
     protected override void WndProc(ref F.Message msg){
       if(msg.Msg!=FileDropMessage){base.WndProc(ref msg);return;}
       ((DropReceiver)FindForm()).Receipt(msg.WParam,2);
     }
   }
   public static void Run(string id){
     using(var w=new DropReceiver{Text=id,nonce=id,Width=350,Height=195}){
       if(id.StartsWith("OLE")){
         w.StartPosition=F.FormStartPosition.Manual;w.Left=F.Screen.PrimaryScreen.WorkingArea.Right-450;w.Top=300;w.TopMost=true;
         var panel=new F.Panel{Dock=F.DockStyle.Fill,AllowDrop=true,BackColor=System.Drawing.Color.LightBlue};
         w.Controls.Add(panel);
         int enters=0;
         panel.DragEnter+=(s,e)=>{
           enters++;
           e.Effect=e.Data.GetDataPresent(F.DataFormats.FileDrop)&&e.AllowedEffect==F.DragDropEffects.Copy?F.DragDropEffects.Copy:F.DragDropEffects.None;
         };
         panel.DragOver+=(s,e)=>{e.Effect=F.DragDropEffects.Copy;};
         panel.DragDrop+=(s,e)=>{
           var files=e.Data.GetData(F.DataFormats.FileDrop) as string[];
           bool ok=enters>0&&files!=null&&files.Length==2&&e.AllowedEffect==F.DragDropEffects.Copy&&
              Math.Abs(e.X-w.Left-w.Width/2)<=1&&Math.Abs(e.Y-w.Top-w.Height/2)<=1;
           for(int j=0;j<2&&ok;j++)ok=files[j]==SamplePath(id,j)&&File.ReadAllText(files[j])==id+j;
           e.Effect=ok?F.DragDropEffects.Copy:F.DragDropEffects.None;
           w.Text=ok?"OK "+id:"ERROR";
         };
       }else if(id.StartsWith("批量")){
         var panel=new Area{Dock=F.DockStyle.Fill};
         w.Controls.Add(panel);DragAcceptFiles(panel.Handle,true);
       }else DragAcceptFiles(w.Handle,true);
       var timer=new F.Timer{Interval=45000};
       timer.Tick+=delegate{w.Close();};timer.Start();F.Application.Run(w);
     }
   }
   void Receipt(IntPtr data,int count){
     try{
       if(DragQueryFile(data,uint.MaxValue,null,0)!=count)throw new Exception("count");
       for(int i=0;i<count;i++){
         var path=new StringBuilder(2048);
         DragQueryFile(data,(uint)i,path,2048);
         var expected=SamplePath(nonce,i);
         if(path.ToString()!=expected||File.ReadAllText(expected)!=nonce+i)throw new Exception("content");
       }
       Text="OK "+nonce;
     }catch{Text="ERROR";}finally{DragFinish(data);}
   }
   protected override void WndProc(ref F.Message msg){
     if(msg.Msg!=FileDropMessage){base.WndProc(ref msg);return;}
     Receipt(msg.WParam,1);
   }
 }
 static async Task DropCheck(){
   await DropCase(false);
   await DropCase(true);
 }
 static async Task DropCase(bool batch,bool ole=false){
   var id=ole?"OLE"+Guid.NewGuid().ToString("N"):(batch?"批量":"投放")+"验收"+Guid.NewGuid().ToString("N");
   string[] paths=new string[batch?2:1];
   try{
     for(int i=0;i<paths.Length;i++){
       var path=SamplePath(id,i);
       using(var output=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write))){
         paths[i]=path;output.Write(id+i);
       }
     }
     using(var p=Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,"--sample-drop "+id){UseShellExecute=false})){
       try{
         var w=await WaitSample(p,id);
         Show();await Task.Delay(400);
         if(batch&&!StageFiles(paths))throw new Exception("cannot stage");
         var command=batch?input.Text+id:"拖放文件 "+paths[0]+" 到 "+id;
         Func<Task> preview=async ()=>{
           if(ole){
             var at=DragPoint(Bounds(w.handle));var h=WindowFromPoint(at);
             int owner;GetWindowThreadProcessId(h,out owner);Record("hit pid "+owner+" own="+ownPid+" coord="+at.x+","+at.y);
             Record("OLE area "+Bounds(w.handle)+" hit="+h+" root="+GetAncestor(h,2)+" expect="+w.handle+" enabled="+IsWindowEnabled(h)+" visible="+IsWindowVisible(h));
           }
           input.Text=command;Submit();
           for(int n=0;n<60&&busy&&pending==null;n++)await Task.Delay(40);
           if(transfer==null||transfer.window.process!=p.Id||transfer.files.Length!=paths.Length||
             batch!=(transfer.receiver!=w.handle)||!Shown("controls")||!status.Text.Contains(paths[paths.Length-1]))
               throw new Exception("preview failed "+status.Text);
         };
         if(ole){
           await preview();
           if(!transfer.ole||!Shown("systemDrag")||Check("systemDrag"))throw new Exception("OLE preview");
           Confirm(true);await Task.Delay(700);
           if(busy||!ValidWindow(w)||!status.Text.Contains("未授权"))throw new Exception("OLE consent");
           Record("OLE unapproved blocked");
           var showPreview=preview;
           preview=async ()=>{
             await showPreview();
             if(!transfer.ole||Check("systemDrag"))throw new Exception("OLE reused consent");
             ((System.Windows.Controls.CheckBox)bar.FindName("systemDrag")).IsChecked=true;
           };
         }
         await preview();Confirm(true);await Task.Delay(90);Stop();await Task.Delay(600);
         if(!ValidWindow(w))throw new Exception("cancel failed");
         Record("cancel verified");
         if(batch){
           await preview();File.AppendAllText(paths[1],"修改");Confirm(true);await Task.Delay(800);
           if(!ValidWindow(w)||!status.Text.Contains("文件已变化"))throw new Exception("mutation check failed "+status.Text);
           File.WriteAllText(paths[1],id+"1");
           Record("mutation blocked");
         }
         if(batch&&!ole){
           var previousAuto=Check("auto");
           try{
             ((System.Windows.Controls.CheckBox)bar.FindName("auto")).IsChecked=true;
             input.Text="切换到"+id+"然后"+command;
             Submit();
             for(int i=0;i<50&&busy&&transfer==null;i++)await Task.Delay(100);
             if(!busy||transfer==null||transfer.window.handle!=w.handle||transfer.files.Length!=2||
                transfer.files[1].FullName!=paths[1]||!Shown("controls")||!ValidWindow(w))
               throw new Exception("route preview "+status.Text);
             Stop();Record("local route preview verified");
           }finally{((System.Windows.Controls.CheckBox)bar.FindName("auto")).IsChecked=previousAuto;}
         }
         POINT a,b;if(!GetCursorPos(out a))throw new Exception("cursor unavailable");
         await preview();Confirm(true);
         for(int i=0;i<65;i++){await Task.Delay(100);p.Refresh();if(p.MainWindowTitle=="OK "+id)break;}
         if(!GetCursorPos(out b)||p.MainWindowTitle!="OK "+id)throw new Exception("no receipt "+status.Text);
         Record((ole?"OLE copy ":batch?"child batch ":"")+"content verified mouse unchanged="+(a.x==b.x&&a.y==b.y));
       }finally{if(!p.HasExited)p.CloseMainWindow();}
     }
   }finally{foreach(var path in paths)if(path!=null)File.Delete(path);}
 }
}
