using System;
using System.Diagnostics;
using System.Text;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

partial class Dive {
 static Task FeedSpeech(Offline engine,byte[] wav,bool realtime){
   int offset=Encoding.ASCII.GetString(wav).IndexOf("data")+8;
   if(offset<8||BitConverter.ToInt32(wav,24)!=16000)throw new Exception("bad speech audio");
   return Task.Run(()=>{
     using(var capture=realtime?new Offline.CaptureQueue(engine):null)
     for(int i=offset;i<wav.Length+48000;i+=1600){
       var frame=new byte[1600];
       if(i<wav.Length)Buffer.BlockCopy(wav,i,frame,0,Math.Min(1600,wav.Length-i));
       if(capture!=null)capture.Accept(frame);else engine.Feed(frame);
       if(realtime)Thread.Sleep(50);
     }
   });
 }
 static IntPtr revisionWindow;
 static async Task VerifyRevision(Offline engine){
   var name="改口验收"+Guid.NewGuid().ToString("N").Substring(0,7);
   bool auto=Check("auto");int mode=Combo("vision").SelectedIndex;
   using(var sample=Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,"--chain-target "+name){UseShellExecute=false})){
     try{
       var w=await WaitSample(sample,name);
       input.Clear();shared.Clear();shared.Add(w);Select(w);revisionWindow=w.handle;
       ((CheckBox)bar.FindName("auto")).IsChecked=true;Combo("vision").SelectedIndex=0;
       var phrase=await Synthesize("请打开设置不对改成打开帮助");
       var focus=GetForegroundWindow();
       await FeedSpeech(engine,phrase,true);await engine.ReviewsDone();
       await Task.Delay(350);
       for(int i=0;i<125&&busy;i++)await Task.Delay(80);
       var controls=await Task.Run(()=>Scan(w.handle,w.process));
       var row=controls.FirstOrDefault(x=>x.name.StartsWith("帮助次数 "));
       if(row==null||row.name!="帮助次数 1 设置次数 0"||busy||task!="打开帮助")
         throw new Exception("revision mismatch "+(row==null?"missing":row.name)+" "+status.Text);
       Record("revision tab once=True original zero=True focus unchanged="+(GetForegroundWindow()==focus));
     }finally{
       revisionWindow=IntPtr.Zero;
       if(!sample.HasExited)sample.CloseMainWindow();
       ((CheckBox)bar.FindName("auto")).IsChecked=auto;Combo("vision").SelectedIndex=mode;
     }
   }
 }
 static async Task VerifyCapturePause(Offline engine,byte[] clip,string draft){
   var entered=new TaskCompletionSource<bool>();
   using(var release=new ManualResetEventSlim())
   using(var queue=new Offline.CaptureQueue(engine,()=>{entered.TrySetResult(true);release.Wait(6000);})){
     try{
       busy=true;paused=false;Arm(0);SyncDisplay();
       var click=new byte[1600];click[41]=115;
       queue.Accept(click);
       if(await Task.WhenAny(entered.Task,Task.Delay(2500))!=entered.Task)throw new Exception("decoder worker missing");
       queue.Accept(new byte[1600]);await Task.Delay(120);
       if(paused)throw new Exception("single transient interrupted task");
       int offset=Encoding.ASCII.GetString(clip).IndexOf("data")+8;
       if(offset<8||BitConverter.ToInt32(clip,24)!=16000)throw new Exception("bad pause audio");
       var watch=Stopwatch.StartNew();
       for(int i=offset;i+1600<=clip.Length&&!paused&&watch.ElapsedMilliseconds<1150;i+=1600){
         var frame=new byte[1600];Buffer.BlockCopy(clip,i,frame,0,1600);
         queue.Accept(frame);await Task.Delay(50);
       }
       if(!paused||!busy||release.IsSet||watch.ElapsedMilliseconds>=1150)throw new Exception("no capture pause");
       Record("capture pause ms="+watch.ElapsedMilliseconds+" decoder held single transient ignored");
       Stop();
     }finally{release.Set();}
   }
   await Task.Delay(120);
   if(busy||input.Text!=draft||status.Text!="已停止")throw new Exception("queued capture leaked");
   Record("cancel dropped queued capture");
 }
 static async Task VerifyInterrupt(){
   Reset();Show();pinned=true;
   const string draft="验收草稿";
   input.Text=draft;
   var command=await Synthesize("请打开设置");
   var halt=await Synthesize("停止");
   using(var engine=new Offline()){
     await Task.Run(()=>engine.Load());
     try{
       int finals=0;
       WireVoice(engine,(text,final)=>{
         if(final)finals++;
         Record("interrupt "+(final?"final ":"partial ")+text);
       });
       await VerifyCapturePause(engine,halt,draft);
       // Submit in one dispatcher turn, forcing old text to queue behind a
       // stop. A late callback must not append even after the final stop.
       busy=true;paused=false;Arm(0);SyncDisplay();
       int countBefore=finals;
       engine.Transcript("打开设置",false,engine.Revision);
       engine.Transcript("打开设置",true,engine.Revision);
       engine.Transcript("停止",true,engine.Revision);
       await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
       if(busy||status.Text!="已停止"||input.Text!=draft||finals!=countBefore+1)throw new Exception("stop lost to queued text");
       Record("queued text preempted by stop");
       engine.Transcript("打开设置",true,engine.Revision);
       engine.Transcript("打开设置，不对",false,engine.Revision);
       await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
       if(busy||input.Text!=draft||!status.Text.Contains("等待改口"))throw new Exception("old final beat early revision");
       engine.Transcript("打开设置不对打开帮助",true,engine.Revision);
       await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
       if(input.Text!=draft+"打开帮助")throw new Exception("direct correction missed");
       input.Text=draft;
       Record("early revision preempted old final replacement once");
       foreach(bool spokenStop in new[]{false,true}){
         var ready=new TaskCompletionSource<bool>();
         using(var release=new ManualResetEventSlim()){
           engine.ReviewReady=()=>{ready.TrySetResult(true);release.Wait(14000);};
           try{
             await FeedSpeech(engine,command,false);
             if(await Task.WhenAny(ready.Task,Task.Delay(13000))!=ready.Task)throw new Exception("missing delayed review");
             busy=true;paused=false;Arm(0);SyncDisplay();
             var actual=Stopwatch.StartNew();
             if(spokenStop){
               var feeding=FeedSpeech(engine,halt,true);
               while(!feeding.IsCompleted&&busy&&!paused)await Task.Delay(15);
               Record("concurrent pause="+paused+" ms="+actual.ElapsedMilliseconds);
               await feeding;await Task.Delay(150);
               if(busy||status.Text!="已停止")throw new Exception("spoken stop missing");
             }else Btn("stop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
           }finally{
             release.Set();engine.ReviewReady=null;
           }
           await engine.ReviewsDone();
           await Task.Delay(160);
           if(busy||input.Text!=draft||listener!=engine||pending!=null||speechActing||queuedFinal!=null)
             throw new Exception("late result escaped");
           Record((spokenStop?"voice":"button")+" stale ignored");
         }
       }
       foreach(var sentence in new[]{"请打开设置然后停止","请打开设置然后暂停","请打开设置不对改成打开帮助"}){
         busy=true;paused=false;Arm(0);SyncDisplay();
         var clip=await Synthesize(sentence);
         await FeedSpeech(engine,clip,false);await engine.ReviewsDone();await Task.Delay(230);
         Record("inline "+sentence+" busy="+busy+" paused="+paused+" draft="+input.Text);
         if(sentence.EndsWith("停止")&&(busy||input.Text!=draft||status.Text!="已停止"))throw new Exception("inline stop");
         if(sentence.EndsWith("暂停")&&(!busy||!paused||input.Text!=draft))throw new Exception("inline pause");
         if(sentence.EndsWith("帮助")&&(busy||input.Text!=draft+"打开帮助"))throw new Exception("inline correction");
         Stop(false);input.Text=draft;
       }
       Record("inline controls verified");
       int before=finals;
       await FeedSpeech(engine,command,false);await engine.ReviewsDone();await Task.Delay(250);
       if(finals!=before+1||input.Text!=draft+"请打开设置")throw new Exception("next phrase lost "+input.Text);
       Record("next phrase once=True");
       await VerifyRevision(engine);
     }finally{Mute();Reset();HideBar();}
   }
 }
 static async void InterruptCheck(){
   Record("BEGIN "+ownPid);
   try{await VerifyInterrupt();}
   catch(Exception e){Record("interrupt error "+e.GetBaseException().Message);}
   finally{Record("END");bar.Close();}
 }
}
