using System;
using System.Linq;
using System.Windows.Automation;

partial class Dive {
 static void HiddenStop(){
   foreach(string literal in new[]{"点击停止","填写“然后停止”","填入「取消」","输入\"然后暂停\"",
     "填写“记录，然后停止","停“内容”止","输入『日期「取消」然后停止』","输入‘然后停一下’"})
     if(SpokenControl(literal)!="")throw new Exception("literal interrupted "+literal);
   if(SpokenControl("填入“会议记录”，然后停止")!="stop"||
      SpokenControl("输入「日期『停止』」，等一下")!="pause"||
      SpokenControl("输入\"内容\"，取消")!="stop")throw new Exception("control after quote");
   Console.WriteLine("PASS quoted values, nested and incomplete quotes, stop, cancel and pause");
   using(var engine=new Offline()){
     engine.Load();
     var wave=LocalSpeech.Synthesize("停止");
     using(var peer=new HiddenPeer(switches:true)){
       peer.Connect();
       target=peer.window.handle;pid=peer.window.process;pinned=true;
       opt.read=false;input.Text="验收草稿";
       var item=Scan(target,pid).Single(x=>x.kind=="CheckBox"&&x.name=="深色模式");
       var probe=new Item{element=item.element,name="设置",kind="Button"};
       var click=new Reply{action="click"};
       if(!SafeNavigation(click,probe,"打开设置"))throw new Exception("navigation lost");
       foreach(var kind in new[]{"Button","CheckBox","TreeItem","MenuItem","Hyperlink","Edit"}){
         probe.name="提交";probe.kind=kind;
         foreach(var action in new[]{"click","double","right","key","fill","drag","range"})
           if(SafeNavigation(new Reply{action=action},probe,"提交"))throw new Exception("automatic "+kind+" "+action);
       }
       Console.WriteLine("PASS navigation retained, 42 confirmation checks");
       var toggle=(TogglePattern)item.element.GetCurrentPattern(TogglePattern.Pattern);
       toggle.Toggle();LayoutPump(100);
       if(peer.State("switch")!="1 True")throw new Exception("missing positive control");
       toggle.Toggle();LayoutPump(100);
       if(peer.State("switch")!="2 False")throw new Exception("missing negative control");
       WireVoice(engine,(text,final)=>Console.WriteLine("heard "+text+" final="+final));
       foreach(string phrase in new[]{"","停止","填入“会议记录”，然后停止"}){
         bool audio=phrase.Length==0;
         engine.Interrupt();
         RememberMark(item);
         if(indicated==null)throw new Exception("missing reference");
         busy=true;paused=false;task="帮我打开它";
         pending=new Reply{action="click",id=item.id,text="开启"};Panel("controls",true);
         status.Text="等待确认";
         if(audio){
           var feed=FeedSpeech(engine,wave,false);
           while(!feed.IsCompleted)LayoutPump(20);
           feed.GetAwaiter().GetResult();
           var reviews=engine.ReviewsDone();
           while(!reviews.IsCompleted)LayoutPump(20);
           reviews.GetAwaiter().GetResult();
         }else{
           int stamp=engine.Revision;
           engine.Transcript(phrase,false,stamp);
           engine.Transcript("帮我打开它",true,stamp);
         }
         LayoutPump(300);
         Console.WriteLine("audio="+audio+" status="+status.Text+" busy="+busy+" pending="+(pending!=null)+" reference="+(indicated!=null));
         if(busy||pending!=null||indicated!=null||status.Text!="已停止")throw new Exception("stop incomplete");
         Confirm();LayoutPump(450);
         string result=peer.State("switch");
         Console.WriteLine("after confirm "+result+" UIA="+toggle.Current.ToggleState);
         if(!peer.Alive()||bar.IsVisible||result!="2 False"||toggle.Current.ToggleState!=ToggleState.Off||
           busy||pending!=null||indicated!=null||input.Text!="验收草稿")throw new Exception("unexpected replay");
       }
       Mute();
       if(peer.State("rename")!="renamed"||item.element.Current.Name!="深色模式并提交"||
          item.element.Current.BoundingRectangle!=item.rect)throw new Exception("rename fixture");
       try{NativeAction(click,item,peer.Alive);throw new Exception("stale click accepted");}
       catch(Exception e){if(e.Message!="控件已变化，已停止")throw;}
       if(peer.State("switch")!="2 False")throw new Exception("stale write");
       Console.WriteLine("PASS same rectangle, changed label with old prefix, zero writes");
       Console.WriteLine("PASS hidden switch stop, stale final and late confirmation");
     }
   }
 }
}
