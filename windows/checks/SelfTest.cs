using System;
using System.Linq;
using System.Windows;
using System.Speech.Recognition;
using D=System.Drawing;

partial class Dive {
 static void Assert(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("OK "+name);}
 static void Fixture(){
   task="合成测试";busy=true;seq=44;
   Say(new{task,seq,controls=new[]{new{id=0,name="保存"}}});
   string line;
   while((line=Console.ReadLine())!=null){
     var r=json.Deserialize<Reply>(line);
     if(r.action!="answer"&&r.models==null&& !r.stop)throw new Exception("fixture only accepts answers");
     Receive(line);
     if(!busy){Console.Error.WriteLine(status.Text);return;}
   }
 }
 static void SelfTest(){
   using(var icon=CreateIcon())Assert(icon.Width>0,"tray icon");
   Assert("stop choose close mic send approve reject reset clear settings save quit".Split(' ').All(n=>Btn(n)!=null),"XAML");
   if(Environment.GetEnvironmentVariable("DSH_SKYDIVE_RENDER")=="1"){
     var root=(FrameworkElement)bar.Content;
     root.Measure(new Size(496,Double.PositiveInfinity));
     root.Arrange(new Rect(0,0,496,root.DesiredSize.Height));root.UpdateLayout();
     var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap(496,(int)Math.Ceiling(root.DesiredSize.Height),96,96,System.Windows.Media.PixelFormats.Pbgra32);
     bmp.Render(root);
     var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
     using(var f=System.IO.File.Create("preview.png"))png.Save(f);
   }
   var example=new System.Collections.Generic.List<Item>{new Item{id=0,name="设置"}};
   Assert(Direct("圈出设置",example,0).action=="circle","direct guidance");
   example.Add(new Item{id=1,name="设置"});
   Assert(Direct("点击设置",example,0)==null,"ambiguous target");
   var rect=new Rect(-100,100,1200,800);
   var area=new Rect(-40,140,120,240);
   Assert(PixelRegion(Region(area,rect),rect)==area,"coordinate roundtrip");
   bool rejected=false;
   try{PixelRegion(new[]{0,0,1200,140},rect);}catch{rejected=true;}
   Assert(rejected,"bounds");
   Assert(json.Deserialize<Reply>("{\"action\":\"note\",\"text\":\"中文便笺\"}").text=="中文便笺","UTF8");
   busy=true;seq=8;Pause();
   Receive("{\"seq\":8,\"action\":\"answer\",\"message\":\"stale\"}");
   Assert(paused&&status.Text!="stale","stale result");
   Receive("{\"stop\":true}");Assert(!busy,"stop");
   Receive("{\"models\":[\"provider/model\"]}");Assert(opt.model=="provider/model","model list");
   var gate=new VoiceGate();
   BeginRoute("切换到记事本然后帮我看看这里有哪些选项");
   Assert(route.Length==2&&WindowLabel(route[0])=="记事本","mixed window navigation");
   BeginRoute("打开设置然后帮我看看这里的 API Key 选项");
   Assert(route.Length==2&&route[1].Contains("API Key"),"mixed task preserves remaining text");
   const string fileCommand="拖放文件 \"D:\\a b\\图，然后。txt\" 到 蓝色画板";
   BeginRoute("切换到记事本，然后"+fileCommand);
   Assert(route.Length==2&&route[1]==fileCommand&&HasLocalFiles(route[1]),"local file tail preserves punctuation");
   Assert(Remainder("先向下滚动，然后打开设置。接着"+fileCommand,2)==fileCommand,"speech suffix unchanged");
   BeginRoute("切换到画板然后把选中的文字填到笔记");
   Assert(route.Length==2&&SelectionRequest(route[1]),"local selection after switch");
   Assert(SelectionRequest("把这段复制到记事本")&&SelectionRequest("把我选的这段话追加到白纸")&&!SelectionRequest("把这段录音复制到记事本"),"spoken selection references");
   BeginRoute("切换到画板然后把当前窗口移到屏幕右边");
   Assert(route.Length==2&&LayoutRequest(route[1]),"local layout after switch");
   route=new string[0];leg=0;
   var sliders=new System.Collections.Generic.List<Item>{new Item{id=1,name="缩放",kind="Slider"}};
   Assert(SliderCommand("把缩放滑块拖到75%",sliders).action=="range","local slider");
   Assert(SliderCommand("把缩放滑块拖到175%",sliders).action=="answer","slider out of bounds");
   sliders.Add(new Item{id=2,name="缩放",kind="Slider"});
   Assert(SliderCommand("缩放滑块调至75%",sliders).action=="answer","ambiguous slider");
   Assert(SpokenControl("点击停止")==""&&SpokenControl("把文字填入“然后停止”")==""&&SpokenControl("暂停播放")=="","literal controls ignored");
   Assert(SpokenControl("打开设置，然后停止。")=="stop"&&SpokenControl("向下滚动，等一下")=="pause","spoken control clauses");
   Assert(RevisionTail("请打开设置，不对，改成打开帮助")=="打开帮助"&&RevisionTail("把部队改成打开帮助")==null&&RevisionTail("请打开设置部队改成删除文件")==null,"bounded corrections");
   Assert(RevisionTail("点第二个，不对，第三个")=="第三个"&&RevisionTail("点下一个不对改选第二项")=="改选第二项"&&
     Ordinal("改选第二项")==2&&Neighbour("换到下一个")==1&&Ordinal("不要换成第二个")==0&&
     SpokenReference("请帮我点一下她")=="点它"&&SpokenReference("不要点他")=="不要点他"&&
     RevisionTail("填入第二个不对第三个")==null,"numbered revision and spoken pronouns");
   Assert(WindowLabel("切换到上一个")==""&&WindowLabel("切换到第二项")==""&&Ordinal("切换到第二项")==2&&
     WindowLabel("切换到蓝色画板")=="蓝色画板","references ahead of window names");
   Assert(NumberHint("点第二个部队第三个")=="第三个"&&NumberHint("点第二个部队")==""&&
      NumberHint("在点他",false)==null&&NumberHint("点第二个部队",false)==""&&NumberHint("带点他")=="再点它"&&NumberHint("在点它")=="再点它"&&NumberHint("点第二个部队删除文件")==""&&
      NumberHint("把部队移到第三个")==null&&NumberHint("第二个部队第三个")==null&&
      NumberHint("“点第二个部队第三个”")==null,"bounded ordinal homophones");
   var revisionGate=new VoiceGate();
   Assert(RevisionTail("打开它，不对，关掉它")=="关掉它"&&RevisionTail("不对，帮我关掉他")=="帮我关掉他"&&
     RevisionTail("填入不对关掉它")==null&&SpokenReference("请帮我打开他。")=="请帮我打开它"&&
     SpokenReference("告诉他打开它")=="告诉他打开它","spoken correction scoped to switches");
   Assert(RevisionTail("打开设置，不对")==""&&RevisionTail("打开设置不对打开帮助")=="打开帮助"&&
      RevisionTail("打开设置然后向下滚动算了")==""&&RevisionTail("不对删除文件")==""&&
      RevisionTail("我算了一下")==null&&RevisionTail("填写“打开设置不对”")==null,"early revision bounded");
   string draftRevision="打开设置不对改成",lateRevision="打开设置";
   busy=true;paused=false;
   Assert(revisionGate.Correct(ref draftRevision,false)&&!busy&&revisionGate.Correct(ref lateRevision,true)&&!busy,"late original discarded after correction");
   Assert(IsPause("暂停")&&!IsStop("暂停")&&IsResume("继续"),"pause and resume");
   var relative=new Reference{group=new MarkGroup{chosen=2}};
   Assert(MarkIndex(relative,"再点它")==2&&MarkIndex(relative,"请帮我点上一个")==1&&MarkIndex(relative,"点下一个")==3&&
     !RefersToMark("不要点下一个")&&!RefersToMark("再点一下保存"),"relative reference direction");
   relative.group.chosen=1;
   Assert(MarkIndex(relative,"点上一个")>9&&MarkIndex(null,"点下一个")>9,"relative reference boundary");
   Assert(Ordinal("请帮我点第二个")==2&&Ordinal("3号")==3&&Ordinal("打开最后一个")==-1&&Ordinal("点第十个")>9&&Ordinal("不要点第二个")==0,"ordinal references");
   Assert(RefersToMark("点它")&&!RefersToMark("不要点它"),"explicit follow-up only");
   speechActing=true;
   SpeechEvent(gate,"向下滚动",true);
   Assert(queuedFinal=="向下滚动"&&!busy,"wait for in-flight scroll");
   spoken.Add("向下滚动");CompleteSpeechAction();
   Assert(!busy&&queuedFinal==null&&status.Text=="已执行 · 向下滚动","no duplicate scroll");
   speechActing=true;SpeechEvent(gate,"向上滚动",true);
   spoken.Add("向下滚动");CompleteSpeechAction();
   Assert(!busy&&status.Text.Contains("听到改口"),"correction stops conflicting action");
   speechActing=true;SpeechEvent(gate,"打开设置",true);
   SpeechEvent(gate,"停止",true);
   Assert(!speechActing&&queuedFinal==null&&!busy,"stop discards deferred transcript");
   Assert(gate.Consume("停止",false)&&gate.Consume("偏置",true)&&!gate.Consume("下一句",true),"stop consumes late transcript only");
   int commands=0;
   using(var offline=new Offline()){
     offline.Load();
     int matches=0;
     foreach(var phrase in new[]{"请打开文件","停止","你好世界","请打开设置","打开浏览器","关闭麦克风"}){
     var wav=System.Threading.Tasks.Task.Run(()=>Synthesize(phrase)).GetAwaiter().GetResult();
     var rate=BitConverter.ToInt32(wav,24);
     
     int start=System.Text.Encoding.ASCII.GetString(wav).IndexOf("data")+8;
     var audio=new byte[(int)((wav.Length-start)*16000L/rate)/2*2];
     for(int i=0;i<audio.Length/2;i++)Array.Copy(wav,start+(int)(i*(long)rate/16000)*2,audio,i*2,2);
     var heard=offline.Test(audio);
     Console.WriteLine(phrase+" => "+heard);if(heard==phrase)matches++;
     if(heard==phrase||(phrase=="停止"&&IsStop(heard)))commands++;
     }
     Console.WriteLine("Exact matches "+matches+"/6 · commands "+commands+"/6");

   }
   using(var bitmap=new D.Bitmap(640,160)){
     using(var g=D.Graphics.FromImage(bitmap)){
       g.Clear(D.Color.White);
       using(var font=new D.Font("Microsoft YaHei",42))g.DrawString("保存文件 2026",font,D.Brushes.Black,10,10);
     }
     var v=new View{area=new Rect(0,0,640,160),controls=new System.Collections.Generic.List<Item>()};
     var bytes=Encode(bitmap);
     System.Threading.Tasks.Task.Run(()=>ReadText(v,bytes)).GetAwaiter().GetResult();
     Console.WriteLine("OCR "+v.warning+String.Join(" ",v.controls.Select(x=>x.name)));
     Assert(v.controls.Any(x=>x.name.Contains("2026")),"local OCR");
   }
   Assert(commands>=5&&IsStop("停止")&&IsStop("停滞"),"speech commands");
 }
}
