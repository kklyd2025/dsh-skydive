using System;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using F=System.Windows.Forms;
using D=System.Drawing;
partial class Dive {
 // WinForms MouseMove.Button reads global GetKeyState. Inspect the actual
 // WM_MOUSEMOVE MK_LBUTTON flag as an independent native canvas would.
 sealed class CanvasPanel:F.Panel {
   public bool leftInMessage;
   protected override void WndProc(ref F.Message m){
     if(m.Msg==0x8011){BeginInvoke(new Action(()=>{RecreateHandle();FindForm().Text="replaced";}));return;}
     if(m.Msg==0x200)leftInMessage=(m.WParam.ToInt64()&1)!=0;
     base.WndProc(ref m);
   }
 }
 static void DragSample(string id){
   using(var form=new F.Form{Text=id,ClientSize=new D.Size(440,220),StartPosition=F.FormStartPosition.Manual,Left=140,Top=290,TopMost=true}){
     var panel=new CanvasPanel{AccessibleName="绘图区域",AccessibleRole=F.AccessibleRole.Pane,Dock=F.DockStyle.Fill,BackColor=D.Color.WhiteSmoke};
     form.Controls.Add(panel);
     bool held=false;int moved=0;var dot=new D.Point(220,110);
     panel.Paint+=(s,e)=>{e.Graphics.FillEllipse(D.Brushes.SteelBlue,dot.X-12,dot.Y-12,24,24);};
     panel.MouseDown+=(s,e)=>{
       if(e.Button!=F.MouseButtons.Left||Math.Abs(e.X-220)>4||Math.Abs(e.Y-110)>4)return;
       held=true;moved=0;form.Text="down";
     };
     panel.MouseMove+=(s,e)=>{
       if(!held||!panel.leftInMessage)return;
       moved++;dot=e.Location;panel.Invalidate();
       if(moved==4)form.Text="moving";
     };
     panel.MouseUp+=(s,e)=>{
       if(!held)return;
       held=false;
       bool reached=Math.Abs(e.X-350)<3&&Math.Abs(e.Y-160)<3&&Math.Abs(dot.X-350)<3&&Math.Abs(dot.Y-160)<3;
       form.Text=reached&&moved>=18?"arrived":moved>=4&&!reached?"released":"mismatch "+moved+" "+e.X+" "+e.Y;
       if(!reached)dot=new D.Point(220,110);
       panel.Invalidate();
     };
     var timer=new F.Timer{Interval=70000};timer.Tick+=delegate{form.Close();};timer.Start();
     F.Application.Run(form);
   }
 }
 static string TestTitle(IntPtr h){
   var title=new StringBuilder(120);GetWindowText(h,title,title.Capacity);return title.ToString();
 }
 static async Task VerifyDrag(){
   var id="拖动测试"+Guid.NewGuid().ToString("N").Substring(0,7);
   var exe=Process.GetCurrentProcess().MainModule.FileName;
   using(var app=Process.Start(new ProcessStartInfo(exe,"--drag-sample "+id){UseShellExecute=false})){
     try{
       var w=await WaitSample(app,id);
       Reset();Show();pinned=true;shared.Add(w);Select(w);
       await Task.Delay(300);
       view=await Task.Run(()=>Observe(w.handle,app.Id,0));
       var canvas=view.controls.FirstOrDefault(x=>x.name=="绘图区域");
       if(canvas==null)throw new Exception("no drawing panel");
       var area=view.area;
       int[] dest={(int)Math.Round((canvas.rect.X+350-area.X)*1000/area.Width),(int)Math.Round((canvas.rect.Y+160-area.Y)*1000/area.Height)};
       foreach(var pass in new[]{"replace","cancel","complete"}){
         bool cancel=pass=="cancel";
         busy=true;paused=false;answerOnly=false;task="拖动蓝点";Arm(0);
         var fromPoint=DragPoint(canvas.rect);
         var toPoint=DragEnd(new Reply{end=dest},area);
         for(int tick=0;tick<20&&(!SameClient(WindowFromPoint(fromPoint),w.handle,app.Id)||!SameClient(WindowFromPoint(toPoint),w.handle,app.Id));tick++)await Task.Delay(100);
         Record("drag visible start="+SameClient(WindowFromPoint(fromPoint),w.handle,app.Id)+" end="+SameClient(WindowFromPoint(toPoint),w.handle,app.Id));
         Receive(json.Serialize(new Reply{action="drag",id=canvas.id,end=dest,seq=seq,message="移到目标点"}));
         await Task.Delay(400);
         if(!Shown("controls")||!Shown("systemDrag")||Check("systemDrag")||dragPreview==null||!dragPreview.IsVisible)
           throw new Exception("preview missing "+status.Text);
         if(pass=="replace"){
           if(!PointerMessage(previewStart,0x8011,0,IntPtr.Zero))throw new Exception("panel replace");
           await Task.Delay(300);
           if(TestTitle(w.handle)!="replaced")throw new Exception("replacement not ready");
           Confirm(true);await Task.Delay(900);
           if(TestTitle(w.handle)!="replaced"||busy||dragPreview!=null)throw new Exception("stale drag "+status.Text);
           Record("drag stale blocked");
           view=await Task.Run(()=>Observe(w.handle,app.Id,0));
           canvas=view.controls.First(x=>x.name=="绘图区域");
           continue;
         }
         POINT before,at;
         if(!GetCursorPos(out before))throw new Exception("cursor unavailable");
         int samples=0;bool changed=false;
         Confirm(true);
         for(int i=0;i<450&&busy&&!paused;i++){
           await Task.Delay(12);
           if(!GetCursorPos(out at)||Movement(before,at))changed=true;
           samples++;
           if(cancel&&TestTitle(w.handle)=="moving"){Stop();break;}
         }
         await Task.Delay(300);
         var result=TestTitle(w.handle);
         if(result!=(cancel?"released":"arrived")||dragPreview!=null||busy)
           throw new Exception("drag result "+result+" status="+status.Text);
         Record("drag "+result+" mouse unchanged="+(!changed)+" samples="+samples);
       }
     }finally{if(!app.HasExited)app.CloseMainWindow();Reset();HideBar();}
   }
 }
 static async void DragCheck(){
   Record("BEGIN "+ownPid);
   try{await VerifyDrag();}
   catch(Exception e){Record("drag error "+e.GetBaseException().Message);}
   finally{Record("END");bar.Close();}
 }
}
