using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

partial class Dive {
 // Isolated WPF process. No tray, shortcuts, saved settings or desktop provider.
 static async void HiddenIntent(Application app,bool visible){
   int code=1;
   try{
     opt.read=false;pinned=true;
     var approval=System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(Btn("approve"));
     var confirmation=(System.Windows.Automation.Provider.IValueProvider)approval.GetPattern(System.Windows.Automation.Peers.PatternInterface.Value);
     if(!confirmation.IsReadOnly||confirmation.Value!=""){code=7;return;}
     try{confirmation.SetValue("stale");code=8;return;}catch(InvalidOperationException){}
     var source=new Shared{handle=new IntPtr(701),process=71,name="private-fixture"};
     shared.Clear();shared.Add(source);target=source.handle;pid=source.process;
     uint stamp=1;
     browserHost=new BrowserHost{inputStamp=()=>stamp,front=()=>CopyWindow(source)};
     appHost=new AppHost{identity=h=>CopyWindow(source),arm=ms=>{},
       inspect=(h,p,m)=>{throw new InvalidOperationException();}};
     var channel=hostChannel=new HostChannel(bar.Dispatcher,Console.Out,()=>{});
     input.TextChanged+=delegate{RecordInputChange();};
     const string sample="请直接计算十七加二十五的结果，只回答阿拉伯数字";
     if(visible){
       // Isolated foreground self-check. No global input, external window
       // capture, hotkeys, speech, stored profile or executable reply.
       bar.Title="Skydive · 提交测试";
       bar.ShowActivated=false;
       input.IsReadOnly=true;
       bar.SourceInitialized+=delegate{Motion();};
       Btn("close").Click+=delegate{bar.Close();};
       Btn("stop").Click+=delegate{bar.Close();};
       Btn("mic").IsEnabled=false;
       bar.Show();
       input.Text=sample;
       var stale=SubmitPrepared(sample);
       input.Clear();input.Text=sample;
       if(await stale||busy){code=6;return;}
       SendDraft();
       await bar.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
       if(input.Text.Length!=0||!busy){code=3;return;}
       if(await SubmitPrepared(sample)){code=4;return;}
     }else{input.Text=sample;SubmitInput();}
     stamp++;
     if(!busy||requestedWindows==null||!requestedWindows.planning)return;
     var line=Task.Run(()=>Console.ReadLine());
     if(await Task.WhenAny(line,Task.Delay(42000))!=line)return;
     var reply=json.Deserialize<Reply>(await line);
     if(reply==null||reply.seq!=seq||reply.action!="answer"||reply.message!="42")return;
     if(!channel.Post(json.Serialize(new{seq,action="answer",message=reply.message})))return;
     for(int i=0;i<100&&busy;i++)await Task.Delay(20);
     if(!busy&&status.Text=="42"&&bar.IsVisible==visible){
       if(visible){
         SyncDisplay();
         await bar.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);
         if(!status.IsVisible){code=5;return;}
         await Task.Delay(900);
       }
       code=0;
     }
   }catch(Exception){code=2;}
   finally{app.Shutdown(code);}
 }
}
