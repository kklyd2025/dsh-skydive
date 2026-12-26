using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;
using F=System.Windows.Forms;

partial class Dive {
 static void SampleWindow(string name,bool forms){
   if(forms){
     using(var win=new F.Form{Text=name,Width=320,Height=200,StartPosition=F.FormStartPosition.Manual,Left=405,Top=260}){
       var btn=new F.Button{Text="帮助",Dock=F.DockStyle.Top,Height=50};
       btn.Click+=delegate{btn.Text="帮助已打开";};
       win.Controls.Add(btn);
       var timer=new F.Timer{Interval=60000};timer.Tick+=delegate{win.Close();};timer.Start();
       F.Application.Run(win);
     }
     return;
   }
   var tabs=new TabControl();
   tabs.Items.Add(new TabItem{Header="首页",Content="首页内容"});
   tabs.Items.Add(new TabItem{Header="设置",Content="设置内容"});
   var w=new Window{Title=name,Content=tabs,Width=320,Height=200,Left=65,Top=260};
   var timeout=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(60)};
   timeout.Tick+=delegate{w.Close();};timeout.Start();new Application().Run(w);
 }
 static async Task DesktopCheck(){
   var nonce=Guid.NewGuid().ToString("N").Substring(0,7);
   var one="验收甲"+nonce;var two="验收乙"+nonce;
   string exe=Process.GetCurrentProcess().MainModule.FileName;
   var oldSpeed=opt.speed;opt.speed=2;
   Record("starting windows");
   var p=Process.Start(new ProcessStartInfo(exe,"--sample-tabs "+one){UseShellExecute=false});Record("started A "+p.Id);
   var q=Process.Start(new ProcessStartInfo(exe,"--sample-form "+two){UseShellExecute=false});Record("started B "+q.Id);
   try{
     Shared a=null,b=null;
     for(int i=0;i<60;i++){
       await Task.Delay(150);a=FindWindow(one);b=FindWindow(two);
       if(a!=null&&b!=null)break;
     }
     if(a==null||b==null||a.process!=p.Id||b.process!=q.Id)throw new Exception("test processes unavailable");
     Record("desktop processes "+p.Id+" "+q.Id);
     Show();await Task.Delay(500);
     for(int t=0;t<22;t++){uint stamp=LastInput();await Task.Delay(450);if(LastInput()==stamp)break;}
     POINT before,after;GetCursorPos(out before);
     input.Text="切换到"+one+"然后打开设置然后切换到"+two+"然后点击帮助";
     Submit();
     bool seen=false,resumed=false;int lastStep=-1;
     bool checkResume=Environment.GetCommandLineArgs().Contains("--resume-check");
     for(int i=0;i<600&&busy&&!paused;i++){
       if(checkResume&&!resumed&&leg==2){
         var beforePause=steps.ToArray();
         var commands=new VoiceGate();
         SpeechEvent(commands,"暂停",false);SpeechEvent(commands,"暂停",true);await Task.Delay(350);
         if(!paused||!busy||leg!=2||!beforePause.SequenceEqual(steps))throw new Exception("pause lost position");
         SpeechEvent(commands,"继续",true);
         if(paused||leg!=2)throw new Exception("resume lost position");
         resumed=true;Record("resumed at leg "+leg);
       }
       if(lastStep!=steps.Count){lastStep=steps.Count;Record("step "+lastStep+" "+status.Text);}
       seen|=agent!=null&&agent.IsVisible;
       await Task.Delay(40);
     }
     GetCursorPos(out after);
     Record("desktop end="+status.Text+" steps="+steps.Count+" paused="+paused+" cursor="+seen+" mouse unchanged="+(before.x==after.x&&before.y==after.y));
     bool completed=!busy&&!paused&&leg==4&&steps.Count(x=>x=="click 设置 ")==1&&steps.Count(x=>x=="click 帮助 ")==1;
     Stop();
     var tab=await Task.Run(()=>Scan(a.handle,a.process).First(x=>x.kind=="TabItem"&&x.name=="设置"));
     bool active=await Task.Run(()=>Selected(tab));
     bool clicked=await Task.Run(()=>Scan(b.handle,b.process).Any(x=>x.name=="帮助已打开"));
     Record("desktop verified tab="+active+" button="+clicked);
     if(checkResume)Record("resume verified="+(resumed&&completed&&active&&clicked&&seen));
   }finally{
     if(!p.HasExited)p.CloseMainWindow();if(!q.HasExited)q.CloseMainWindow();
     opt.speed=oldSpeed;p.Dispose();q.Dispose();Reset();
   }
 }
}
