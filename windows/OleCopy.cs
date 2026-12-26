using System;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;
using F=System.Windows.Forms;
partial class Dive {
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern IntPtr GetCapture();
 [System.Runtime.InteropServices.DllImport("kernel32.dll")]static extern uint GetCurrentThreadId();
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool PostThreadMessage(uint id,uint message,IntPtr w,IntPtr l);
 static void CheckFiles(Transfer job){
   foreach(var before in job.files){
     var now=LocalFile(before.FullName);
     if(now.Length!=before.Length||now.LastWriteTimeUtc!=before.LastWriteTimeUtc)
       throw new Exception("文件已变化，请重新确认");
   }
 }
 static bool OleReady(Transfer job,int token,POINT at){
   var w=job.window;
   return busy&&!paused&&seq==token&&confirmingWrite&&GetForegroundWindow()==w.handle&&
     ValidWindow(w)&&Bounds(w.handle)==job.area&&WindowFromPoint(at)==job.hit&&SameClient(job.hit,w.handle,w.process)&&
     !MousePressed()&&!new[]{16,17,18,27,91,92}.Any(k=>GetAsyncKeyState(k)<0);
 }
 static async Task OleCopy(Transfer job,int token){
   ClearCursor();
   var pt=DragPoint(job.area);
   if(GetCapture()!=IntPtr.Zero)throw new Exception("请先结束其他拖动");
   if(GetForegroundWindow()!=job.window.handle)SetForegroundWindow(job.window.handle);
   await Task.Delay(160);
   if(seq!=token||paused||!busy)return;
   POINT saved,current;
   bool testing=Environment.GetCommandLineArgs().Contains("--ole-only");
   if(testing)Record("OLE preflight foreground="+(GetForegroundWindow()==job.window.handle)+" ready="+OleReady(job,token,pt)+" input="+(LastInput()==baseline));
   if(!OleReady(job,token,pt)||Receiver(job.window)!=IntPtr.Zero||
      LastInput()!=baseline||!GetCursorPos(out saved))throw new Exception("投放位置或输入已变化");
   var data=new F.DataObject();
   data.SetData(F.DataFormats.FileDrop,false,job.files.Select(x=>x.FullName).ToArray());
   var desired=pt;
   bool cancel=false,accepted=false;
   var elapsed=Stopwatch.StartNew();
   using(var control=new F.Control()){
     Func<bool> ready=()=>{
       POINT pos;
       try{return elapsed.ElapsedMilliseconds<1600&&LastInput()==baseline&&OleReady(job,token,desired)&&GetCursorPos(out pos)&&!Movement(pos,desired);}
       catch{return false;}
     };
     control.QueryContinueDrag+=(s,e)=>{
       if(testing&&elapsed.ElapsedMilliseconds>=160&&elapsed.ElapsedMilliseconds<250)Record("OLE queried accepted="+accepted);
       e.Action=F.DragAction.Cancel;
       if(cancel||e.EscapePressed||e.KeyState!=0||!ready()){cancel=true;return;}
       if(!accepted||elapsed.ElapsedMilliseconds<160){
         e.Action=F.DragAction.Continue;return;
       }
       try{CheckFiles(job);if(ready())e.Action=F.DragAction.Drop;}
       catch{cancel=true;}
     };
     control.GiveFeedback+=(s,e)=>{
       e.UseDefaultCursors=true;
       accepted=(e.Effect&F.DragDropEffects.Copy)!=0;
     };
     // DoDragDrop has a nested message pump. Only wake this source thread,
     // never send a click to the destination or inject global button input.
     uint source=GetCurrentThreadId();
     var packed=new IntPtr((pt.y<<16)|(pt.x&65535));
     CheckFiles(job);
     if(!SetCursorPos(desired.x,desired.y))throw new Exception("无法定位鼠标");
     baseline=LastInput();
     try{
       if(!ready())throw new Exception("投放目标已变化");
       if(testing)Record("OLE starting");
       F.DragDropEffects effect;
       using(var wake=new System.Threading.Timer(_=>{
         PostThreadMessage(source,0x200,IntPtr.Zero,packed);
         if(elapsed.ElapsedMilliseconds>=160)PostThreadMessage(source,0x202,IntPtr.Zero,packed);
       },null,50,70)){
         effect=control.DoDragDrop(data,F.DragDropEffects.Copy);
       }
       if(testing)Record("OLE finished "+effect);
       if(token!=seq||paused||!busy)return;
       End(effect==F.DragDropEffects.Copy?"目标已接受复制，请核对导入结果":"目标未接受复制或操作被打断");
     }finally{
       if(GetCursorPos(out current)&&!Movement(current,desired)&&!MousePressed()&&LastInput()==baseline)
         SetCursorPos(saved.x,saved.y);
     }
   }
 }
}
