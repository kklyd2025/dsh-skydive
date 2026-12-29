using System;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

partial class Dive {
 // Only test-owned, non-activating HwndSources. The harness supplies the
 // confirmation state and handles, never enumerates user windows.
 static void VerifyHiddenTransfer(){
   using(var source=new HiddenPeer(true))
   using(var first=new HiddenPeer(true))
   using(var second=new HiddenPeer(true)){
     var peers=new[]{source,first,second};
     foreach(var p in peers)p.Connect();
     Func<bool> alive=()=>peers.All(p=>p.Alive());
     if(!alive()||peers.Select(p=>p.process.Id).Distinct().Count()!=3)throw new Exception("invalid peers");
     Func<HiddenPeer,Item> field=p=>Scan(p.window.handle,p.window.process,true).Single(x=>x.kind=="Edit");
     var origin=field(source);
     if(source.State("field")!="0 前缀星河后缀 星河")throw new Exception("missing initial selection");
     Func<HiddenPeer,string,SelectionPlan> prepare=(p,suffix)=>{
       var edit=field(p);
       var writer=(ValuePattern)edit.element.GetCurrentPattern(ValuePattern.Pattern);
       return new SelectionPlan{from=source.window,to=p.window,source=origin,field=edit,
         sourceId=origin.element.GetRuntimeId(),fieldId=edit.element.GetRuntimeId(),
         text="星河",writer=writer,old=writer.Current.Value,output=suffix+"星河",started=true};
     };
     var a=prepare(first,"首项");
     var b=prepare(second,"第二项");
     if(first.State("sensitive")!="field renamed"||PlainField(field(first),first.window.process))
       throw new Exception("sensitive name beyond display limit accepted");
     try{CommitTransferField(a,a,alive);throw new Exception("renamed destination accepted");}
     catch(Exception e){if(!e.Message.Contains("输入框已变化"))throw;}
     if(a.dispatched||!first.State("field").StartsWith("0 ")||first.State("plain")!="field renamed")
       throw new Exception("unexpected write after destination rename");
     Console.WriteLine("PASS sensitive suffix and stale field rejected, zero writes");
     source.State("shift");
     try{CommitTransferField(a,a,alive);throw new Exception("changed source accepted");}
     catch(Exception e){if(!e.Message.Contains("来源选区已变化"))throw;}
     source.State("restore");
     int checks=0;
     try{CommitTransferField(a,a,()=>alive()&&++checks==1);throw new Exception("late cancellation ignored");}
     catch(OperationCanceledException){}
     if(a.dispatched||checks!=2||!first.State("field").StartsWith("0 "))throw new Exception("unexpected first write");
     Console.WriteLine("PASS changed source and late cancellation blocked before write");
     using(var sent=new ManualResetEventSlim())
     using(var read=new ManualResetEventSlim()){
       var active=WriteField(a.to.handle,seq,true,current=>{
         CommitTransferField(a,a,()=>alive()&&current());
         sent.Set();
         if(!read.Wait(5000))throw new TimeoutException("readback barrier");
         return a.CurrentValue()==a.output;
       });
       try{
         if(!sent.Wait(6000))throw new Exception("first guarded write missing");
         seq++;
         try{
           WriteField(a.to.handle,seq,true,current=>{throw new Exception("overlap accepted");}).GetAwaiter().GetResult();
           throw new Exception("second write accepted");
         }catch(InvalidOperationException e){if(!e.Message.Contains("尚未返回"))throw;}
       }finally{read.Set();}
       if(!active.GetAwaiter().GetResult())throw new Exception("first guarded readback failed");
       Console.WriteLine("PASS same destination blocked after cancellation while readback pending");
     }
     try{CommitTransferField(a,a,alive);throw new Exception("first write replayed");}
     catch(OperationCanceledException){}
     if(!first.State("field").StartsWith("1 首项星河 ")||!second.State("field").StartsWith("0 "))throw new Exception("first readback");
     var preview=ReadFill(b.field,b.to.handle,b.to.process,Bounds(b.to.handle),"手动保留");
     if(!WriteField(b.to.handle,seq,true,current=>CommitFill(b.field,preview,"手动保留",
       ()=>alive()&&current())).GetAwaiter().GetResult())throw new Exception("ordinary fill failed");
     try{CommitTransferField(b,b,alive);throw new Exception("changed destination accepted");}
     catch(Exception e){if(!e.Message.Contains("输入框已变化"))throw;}
     if(b.dispatched||!second.State("field").StartsWith("1 手动保留 "))throw new Exception("second changed");
     Console.WriteLine("PASS first written once, stale second preserved");
     b=prepare(second,"手动保留");
     if(!WriteField(b.to.handle,seq,true,current=>{
       CommitTransferField(b,b,()=>alive()&&current());
       return b.CurrentValue()==b.output;
     }).GetAwaiter().GetResult())throw new Exception("second guarded write failed");
     if(!alive()||b.CurrentValue()!="手动保留星河"||!second.State("field").StartsWith("2 手动保留星河 ")||
        !first.State("field").StartsWith("1 首项星河 ")||source.State("field")!="0 前缀星河后缀 星河")
       throw new Exception("unexpected transfer state");
     target=second.window.handle;pid=second.window.process;
     view=new View{area=Bounds(target),controls=Scan(target,pid,false,true)};
     var action=Navigation("打开设置",view.controls);
     if(action==null)throw new Exception("tab missing");
     if(RecheckNavigation(view.controls[action.id],target,pid,view.area,alive)==null)
       throw new Exception("written navigation no longer unique");
     SelectTab(view.controls[action.id],alive);
     var result=second.State();
     if(!result.StartsWith("1 当前页面编号 ")||!result.EndsWith("进入次数 1")||
        !source.State().StartsWith("0 ")||!first.State().StartsWith("0 ")||!alive())
       throw new Exception("wrong navigation");
     Console.WriteLine("PASS three hidden processes, two verified writes, one tab "+result);
   }
 }
}
