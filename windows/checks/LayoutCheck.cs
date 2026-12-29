using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
partial class Dive {
 static async Task VerifyLayout(){
   string exe=Process.GetCurrentProcess().MainModule.FileName;
   var id=Guid.NewGuid().ToString("N").Substring(0,7);
   var left="橙纸"+id;var right="绿纸"+id;
   Process a=null,b=null;
   try{
     a=Process.Start(new ProcessStartInfo(exe,"--chain-target "+left){UseShellExecute=false});
     b=Process.Start(new ProcessStartInfo(exe,"--sample-form "+right){UseShellExecute=false});
     var x=await WaitSample(a,left);var y=await WaitSample(b,right);
     Reset();Show();await Task.Delay(400);
     var first=Bounds(x.handle);var second=Bounds(y.handle);
     var work=WorkArea(x);var cmd="把"+left+"和"+right+"左右并排";
     Action<string> preview=text=>{
       if(!LayoutRequest(text))throw new Exception("route missing");
       input.Text=text;Submit();
       if(layout==null||layout.Length!=2||layout[0].window.process!=a.Id||layout[1].window.process!=b.Id||
          pending==null||pending.action!="layout"||!Shown("controls"))throw new Exception("layout preview "+status.Text);
     };
     preview(cmd);Confirm(true);
     for(int j=0;j<60&&outlines.Count==0;j++)await Task.Delay(20);
     if(outlines.Count!=1||!outlines[0].IsVisible)throw new Exception("missing preview");
     Stop();await Task.Delay(750);
     if(outlines.Count!=0)throw new Exception("preview not cleared");
     if(Bounds(x.handle)!=first||Bounds(y.handle)!=second)throw new Exception("cancel moved windows");
     Record("layout cancel verified");
     preview(cmd);
     if(!SetWindowPos(y.handle,IntPtr.Zero,(int)second.Left+26,(int)second.Top+17,(int)second.Width,(int)second.Height,0x214))
       throw new Exception("test move failed");
     var moved=Bounds(y.handle);
     if(moved==second)throw new Exception("test move ignored");
     Confirm(true);for(int j=0;j<70&&busy;j++)await Task.Delay(80);
     if(busy||!status.Text.Contains("已移动")||Bounds(x.handle)!=first||Bounds(y.handle)!=moved)
       throw new Exception("stale layout applied "+status.Text);
     Record("layout stale blocked");
     second=moved;
     POINT before,after;
     if(!GetCursorPos(out before))throw new Exception("cursor unavailable");
     preview(cmd);Confirm(true);for(int j=0;j<70&&busy;j++)await Task.Delay(80);await Task.Delay(160);
     var l=Bounds(x.handle);var r=Bounds(y.handle);
     if(l.Left!=work.Left||l.Right!=r.Left||r.Right!=work.Right||l.Top!=work.Top||r.Top!=work.Top||
        l.Bottom!=work.Bottom||r.Bottom!=work.Bottom||busy||undoLayout==null)
       throw new Exception("layout mismatch "+l+" "+r+" "+work+" "+status.Text);
     Record("layout halves verified "+l+" "+r);
     preview("恢复窗口布局");Confirm(true);for(int j=0;j<70&&busy;j++)await Task.Delay(80);await Task.Delay(160);
     if(Bounds(x.handle)!=first||Bounds(y.handle)!=second||busy)throw new Exception("restore failed "+status.Text);
     if(!GetCursorPos(out after))throw new Exception("cursor unavailable");
     Record("layout restored mouse="+(!Movement(before,after)));
   }finally{
     foreach(var p in new[]{a,b})if(p!=null){if(!p.HasExited)p.CloseMainWindow();p.Dispose();}
     Reset();HideBar();
   }
 }
 static async void LayoutCheck(){
   Record("BEGIN "+ownPid);
   try{await VerifyLayout();}
   catch(Exception e){Record("layout error "+e.GetBaseException().Message);}
   finally{Record("END");bar.Close();}
 }
}
