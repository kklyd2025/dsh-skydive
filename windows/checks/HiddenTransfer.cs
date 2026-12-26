using System;
using System.Linq;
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
     source.State("shift");
     try{CommitTransferField(a,a,alive);throw new Exception("changed source accepted");}
     catch(Exception e){if(!e.Message.Contains("来源选区已变化"))throw;}
     source.State("restore");
     int checks=0;
     try{CommitTransferField(a,a,()=>alive()&&++checks==1);throw new Exception("late cancellation ignored");}
     catch(OperationCanceledException){}
     if(a.dispatched||checks!=2||!first.State("field").StartsWith("0 "))throw new Exception("unexpected first write");
     Console.WriteLine("PASS changed source and late cancellation blocked before write");
     CommitTransferField(a,a,alive);
     try{CommitTransferField(a,a,alive);throw new Exception("first write replayed");}
     catch(OperationCanceledException){}
     if(!first.State("field").StartsWith("1 首项星河 ")||!second.State("field").StartsWith("0 "))throw new Exception("first readback");
     b.writer.SetValue("手动保留");
     try{CommitTransferField(b,b,alive);throw new Exception("changed destination accepted");}
     catch(Exception e){if(!e.Message.Contains("输入框已变化"))throw;}
     if(b.dispatched||!second.State("field").StartsWith("1 手动保留 "))throw new Exception("second changed");
     Console.WriteLine("PASS first written once, stale second preserved");
     b=prepare(second,"手动保留");
     CommitTransferField(b,b,alive);
     if(!alive()||b.CurrentValue()!="手动保留星河"||!second.State("field").StartsWith("2 手动保留星河 ")||
        !first.State("field").StartsWith("1 首项星河 ")||source.State("field")!="0 前缀星河后缀 星河")
       throw new Exception("unexpected transfer state");
     target=second.window.handle;pid=second.window.process;
     view=new View{area=Bounds(target),controls=Scan(target,pid,false,true)};
     var action=Navigation("打开设置",view.controls);
     if(action==null)throw new Exception("tab missing");
     SelectTab(view.controls[action.id],alive);
     var result=second.State();
     if(!result.StartsWith("1 当前页面编号 ")||!result.EndsWith("进入次数 1")||
        !source.State().StartsWith("0 ")||!first.State().StartsWith("0 ")||!alive())
       throw new Exception("wrong navigation");
     Console.WriteLine("PASS three hidden processes, two verified writes, one tab "+result);
   }
 }
}
