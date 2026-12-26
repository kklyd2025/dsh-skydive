using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

partial class Dive {
 // Opt-in presentation of the actual WPF controls, with fixed test text.
 // Render only the plugin visual tree. No desktop capture or microphone.
 static bool filming;
 static async void FilmCheck(){
   Record("BEGIN "+ownPid);
   var original=opt.animations;
   bool drop=bar.AllowDrop,readOnly=input.IsReadOnly;
   var root=(FrameworkElement)bar.Content;
   string dir=Path.Combine(SpeechAssets.Root,".scratch","film-"+ownPid);
   var frames=new List<string>();
   var watch=new Stopwatch();
   try{
     await Task.Delay(3200);
     if(bar.IsVisible||busy||input.Text.Length>0||listener!=null||Directory.Exists(dir))
       throw new Exception("presentation not idle");
     Directory.CreateDirectory(dir);
     filming=true;bar.AllowDrop=false;input.IsReadOnly=true;bar.IsHitTestVisible=false;
     opt.animations=1;
     const string draft="打开设置，然后告诉我当前页面的编号";
     const string revision="改成打开帮助";
     int stage=0;
     Func<int,Task> hold=async milliseconds=>{
       long until=watch.ElapsedMilliseconds+milliseconds;
       do{
         long at=watch.ElapsedMilliseconds;
         if(!filming||Shown("options")||listener!=null||pending!=null||(!bar.IsVisible&&stage!=6)||
           !(draft.StartsWith(input.Text,StringComparison.Ordinal)||revision.StartsWith(input.Text,StringComparison.Ordinal)))
           throw new OperationCanceledException();
         if(frames.Count>=400||at>25000)throw new TimeoutException();
         var bmp=new RenderTargetBitmap(992,376,192,192,PixelFormats.Pbgra32);
         if(bar.IsVisible){root.UpdateLayout();bmp.Render(root);}
         bmp.Freeze();
         var name=frames.Count.ToString("D4")+".png";
         await Task.Run(()=>{
           var encoder=new PngBitmapEncoder();
           encoder.Frames.Add(BitmapFrame.Create(bmp));
           using(var f=File.Create(Path.Combine(dir,name)))encoder.Save(f);
         });
         frames.Add(at+" "+stage+" "+name);
         await Task.Delay((int)Math.Max(4,40-(watch.ElapsedMilliseconds-at)));
       }while(watch.ElapsedMilliseconds<until);
     };
     Show();watch.Start();await hold(850);
     stage=1;
     for(int i=1;i<=draft.Length;i++){input.Text=draft.Substring(0,i);await hold(65);}
     await hold(750);
     stage=2;input.Clear();busy=true;paused=false;status.Text="正在查看窗口";SyncDisplay();
     await hold(1750);
     if(!Shown("activity")||!Shown("stop"))throw new Exception("working state");
     stage=3;Pause();SyncDisplay();await hold(1800);
     if(!detail.IsVisible||!Btn("approve").IsVisible)throw new Exception("pause state");
     stage=4;
     for(int i=1;i<=revision.Length;i++){input.Text=revision.Substring(0,i);await hold(95);}
     await hold(920);
     if(!paused||!send.IsVisible||detail.IsVisible)throw new Exception("revision state");
     stage=5;input.Clear();Stop();voiceLevel=.75f;Caption("切换到蓝色画板");SyncDisplay();
     await hold(660);voiceLevel=.26f;Caption("切换到蓝色画板，然后打开设置");await hold(980);
     stage=6;Toggle();if(!dismissing||busy)throw new Exception("dismiss state");
     await hold(480);
     if(bar.IsVisible||dismissing)throw new Exception("dismiss not complete");
     Toggle();Toggle();Toggle();await Task.Delay(310);
     if(!bar.IsVisible||dismissing)throw new Exception("late dismissal");
     Record("film reopen verified");
     File.WriteAllLines(Path.Combine(dir,"frames.txt"),frames);
     Record("film frames="+frames.Count+" elapsed="+watch.ElapsedMilliseconds);
   }catch(Exception e){Record("film error "+e.GetBaseException().Message);}
   finally{
     if(filming){
       filming=false;opt.animations=original;voiceLevel=0;bar.IsHitTestVisible=true;
       input.IsReadOnly=readOnly;bar.AllowDrop=drop;input.Clear();Reset();HideBar();
     }
     Record("END");
   }
 }
}
