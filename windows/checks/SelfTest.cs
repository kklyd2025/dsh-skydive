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
 static void ActivityChecks(){
   foreach(int packet in new[]{80,160,400,800}){
     double floor=90;
     for(int n=0;n<16000;n+=packet)floor=Offline.UpdateIdleFloor(floor,170,packet);
     Assert(Math.Abs(floor-(170-80*Math.Pow(.9,20)))<1e-8,"idle floor after 1s packet samples "+packet);
     var a=new Offline.Activity();
     for(int n=packet;n<=3200;n+=packet){
       if(a.Update(1200,packet)!=(n==1600))throw new Exception("onset timing");
     }
     for(int n=packet;n<=4800;n+=packet){
       if(a.Update(0,packet)||a.Talking!=(n<4800))throw new Exception("release timing");
     }
     Assert(!a.Update(1200,1599)&&!a.Update(0,0)&&a.Update(1200,1),"activity samples per packet "+packet);
     a.Reset();
     Assert(!a.Talking&&!a.Update(1200,800)&&!a.Update(0,80)&&!a.Update(1200,800),"activity reset and split burst "+packet);
   }
 }
 static void SpeechGuardChecks(){
   var negative=new VoiceGate();
   Assert(negative.Consume("请你不要关闭麦克风",false)&&negative.Consume("关闭麦克风",true)&&
     !negative.Consume("关闭麦克风",true)&&SpokenControl("别静音")=="stop"&&
     SpokenControl("点击不要关闭")==""&&SpokenControl("输入“不要关闭麦克风”")=="",
     "negative mute veto survives rescoring without consuming next command");
   foreach(var phrase in new[]{"不要给我关闭麦克风","服药关闭麦克风","五给我关闭麦克风","先别给我点击提交","请不要给我发送文件"}){
     Assert(negative.Consume(phrase,false)&&negative.Consume("关闭麦克风",true)&&
       !negative.Consume("打开帮助",true)&&SpokenControl(phrase)=="stop","negative command veto "+phrase);
   }
   Assert(new[]{"服药提醒","搜索服药关闭麦克风","输入不要给我关闭麦克风","点击“别给我关麦”","五个文件"}.All(x=>SpokenControl(x)=="")&&
     UnclearSpeech("完毕麦克风设置",1)&&!UnclearSpeech("关闭麦克风设置",1)&&
     new[]{"查看麦克风","调高麦克风","选麦克风","切到麦克风"}.All(x=>!UnclearSpeech(x,1)),"preserve labels, requests and literal text");
   const string mute="关闭麦克风",fragment="我麦克风";
   Assert(Offline.ReviewMute(mute,fragment)&&!Offline.ReviewMute("关闭",fragment)&&
     !Offline.ReviewMute("不要关闭麦克风",fragment)&&!Offline.ReviewMute(mute,"打开麦克风")&&
     !Offline.ReviewMute(mute,"关闭麦克风设置")&&!Offline.ReviewMute(mute,"输入我麦克风"),
     "mute review requires exact partial and incomplete final");
   const string possessive="我的麦克风";
   const string clipped="的麦克风";
   Assert(Offline.ReviewMute(mute,clipped)&&Offline.ResolveMute(clipped,mute,.95)==mute&&
     !Offline.ReviewMute("忘记麦克风",clipped)&&!Offline.ReviewMute("不要关闭麦克风",clipped)&&
     !Offline.ReviewMute("",clipped)&&!Offline.ReviewMute(mute,"打开新的麦克风")&&
     Offline.ResolveMute(clipped,mute,.949)==clipped&&Offline.ResolveMute(clipped,possessive,1)==clipped,
     "clipped mute requires a complete prior command and independent acoustic confirmation");
   Assert(Offline.ReviewMute(mute,possessive)&&!Offline.ReviewMute("忘记麦克风",possessive)&&
     !Offline.ReviewMute("不要关闭麦克风",possessive)&&!Offline.ReviewMute(mute,"输入我的麦克风")&&
     !Offline.ReviewMute(mute,"我的麦克风设置")&&UnclearSpeech(possessive,1)&&
     Offline.ResolveMute(possessive,mute,.95)==mute&&Offline.ResolveMute(possessive,mute,.949)==possessive&&
     Offline.ResolveMute(possessive,mute,1.01)==possessive&&Offline.ResolveMute(possessive,possessive,1)==possessive,
     "possessive fragment cannot mute without exact preceding hypothesis and acoustic match");
   const string corrupted="我安定麦克风";
   Assert(UnclearSpeech(corrupted,.99)&&UnclearSpeech("请"+corrupted,.99)&&
     !UnclearSpeech("输入"+corrupted,.99)&&!Offline.ReviewMute("我安定门",corrupted)&&
     !Offline.ReviewMute(mute,"我打开麦克风")&&!Offline.ReviewMute(mute,"我想用麦克风")&&
     Offline.ReviewMute(mute,corrupted)&&Offline.ResolveMute(corrupted,"打开麦克风",1)==corrupted&&
     Offline.ResolveMute(corrupted,"关闭麦克风",.94)==corrupted,"corrupted mute phrase is never a new task");
   Assert(Offline.ResolveMute(fragment,mute,.95)==mute&&Offline.ResolveMute(fragment,mute,.949)==fragment&&
     new[]{"停止","取消","静音","打开麦克风","不要关闭麦克风","我的麦克风",""}.All(x=>Offline.ResolveMute(fragment,x,1)==fragment),
     "mute review cannot promote competing controls or uncertain scores");
   Assert(new[]{"麦克风","的麦克风","我麦克风","我的麦克风","这个麦克风"}.All(x=>UnclearSpeech(x,.99))&&
     new[]{"关闭麦克风","打开麦克风设置","输入我的麦克风","检查麦克风","切换到新的麦克风"}.All(x=>!UnclearSpeech(x,.95)),
     "microphone fragments held without rewriting commands");
   Assert(new[]{"玩具麦克风","忘记麦克风","请您玩具麦克风","我安定麦克风","无线麦克风","我的麦克风"}.All(x=>
     MicrophoneFragment(x)&&UnclearSpeech(x,1))&&
     new[]{"用麦克风","输入麦克风","我打开麦克风","请您检查麦克风","搜索麦克风","切换麦克风","连接麦克风","关闭麦克风"}.All(x=>
     !MicrophoneFragment(x)&&!UnclearSpeech(x,1))&&
     !Offline.ReviewMute("玩具卖","玩具麦克风")&&!Offline.ReviewMute("关闭麦克风","玩具麦克风"),
     "short microphone noun held, explicit task retained, no noun-only mute");
   Assert(new[]{"你明天","您明天","请您明天","你天气","您照片","请问","纽约"}.All(x=>UnclearSpeech(x,.99)),
     "addressed fragments held");
   Assert(new[]{"请你点它","请帮我再点一下确认","您删除记录","你发送文件","请您提交订单","请你拖动图标"}.All(x=>UnclearSpeech(x,.45)),
     "uncertain addressed actions held");
   Assert(new[]{"请保存","请继续","请点它","点第二个","你打开设置","输入你明天"}.All(x=>!UnclearSpeech(x,.95)),
     "addressed commands and dictation preserved");
   Assert(SpokenControl("请你停止")=="stop"&&SpokenControl("请您暂停")=="pause"&&
     SpokenControl("向下滚动然后你不要提交")=="stop"&&SpokenControl("点击请停止")==""&&
     SpokenControl("输入“请你停止”")==""&&NormalizeVoiceCommand("请静音")=="静音"&&
     NormalizeVoiceCommand("点击请静音")=="点击请静音","bounded addressed controls");
 }
 static void TransferGuardChecks(){
   var parts=TransferParts("把「来源，接着编辑」里选中的文字填到“我的，然后追加到其他窗口”的「标题,备注」，然后再追加到笔记的正文,切换到笔记");
   Assert(parts.Length==3&&parts[1]=="追加到笔记的正文"&&parts[2]=="切换到笔记","quoted transfer boundaries");
   var source=TransferSource(parts[0]);
   var dest=TransferTarget(source.Groups["tail"].Value);
   Assert(source.Success&&TransferLabel(source.Groups["from"].Value)=="来源，接着编辑"&&
     dest.Success&&TransferLabel(dest.Groups["to"].Value)=="我的，然后追加到其他窗口"&&
     TransferField(dest.Groups["field"].Value)=="标题,备注","quoted transfer names");
   Assert(TransferField("“输入框”")=="输入框"&&TransferField("输入框")==""&&
     !TransferTarget("填到“”").Success&&TransferSource("把这段复制到记事本").Success&&
     TransferTarget("另起一行追加到笔记的正文").Groups["field"].Value=="正文","transfer wildcard and plain syntax");
   foreach(var malformed in new[]{"填到「笔记然后追加到文档","填到“笔记」","填到笔记”然后切换到文档"}){
     try{TransferParts(malformed);throw new Exception("unbalanced transfer quotes accepted");}
     catch(FormatException){}
   }
   var prefix=new string('A',90);
   Assert(new[]{"密码","短信验证码","私钥","助记词","API_KEY","Private-Key","one time code","OTP",prefix+"Secret"}.All(SensitiveField)&&
     !SensitiveField("备注")&&!SensitiveField("地址"),"sensitive full field labels");
   var first=new Item{kind="Edit",name=prefix,originalName=prefix+"1",rect=new Rect(1,2,30,40)};
   var second=new Item{kind="Edit",name=prefix,originalName=prefix+"2",rect=first.rect};
   Assert(!SameTransferItem(first,second),"changed label beyond preview rejected");
   second.originalName=first.originalName;
   Assert(SameTransferItem(first,second),"same field accepted");
   second.kind="Document";
   Assert(!SameTransferItem(first,second),"changed role rejected");
   second.kind=first.kind;second.rect=new Rect(2,2,30,40);
   Assert(!SameTransferItem(first,second),"moved field rejected");
 }
 static void DragGeometryChecks(){
   foreach(int width in new[]{101,126,151,202}){
     var area=new Rect(-1920,-1080,width,width);
     var start=DragPoint(area);
     if(start.x!=-1920+width/2||start.y!=-1080+width/2)throw new Exception("negative drag center");
     for(int n=0;n<=1000;n++){
       var end=DragEnd(new Reply{end=new[]{n,1000-n}},area);
       if(end.x!=-1920+Math.Min(width-1,width*n/1000)||
          end.y!=-1080+Math.Min(width-1,width*(1000-n)/1000))throw new Exception("drag translation mismatch");
       var last=start;
       for(int i=0;i<=22;i++){
         var p=Along(start,end,i);
         if(Math.Abs(end.x-p.x)>Math.Abs(end.x-last.x)||Math.Abs(end.y-p.y)>Math.Abs(end.y-last.y)||
           p.x<area.Left||p.y<area.Top||p.x>=area.Right||p.y>=area.Bottom)throw new Exception("drag drift");
         last=p;
       }
       if(last.x!=end.x||last.y!=end.y)throw new Exception("drag missed endpoint");
     }
   }
   Assert(DragPixel(-10.5,3.25,0)==-10&&DragPixel(-10.5,3.25,1000)==-8,"drag subpixel bounds and 4004 paths");
   Func<int,DragContact> make=i=>new DragContact{
     point=new POINT{x=-110+i*50,y=-20},runtime=new[]{7,i},process=45,kind=4,
     bounds=new Rect(-120+i*50,-30,40,40),name=new string('图',100)+"区"
   };
   var approved=new[]{make(0),make(1)};
   Assert(MatchingContacts(approved,new[]{make(0),make(1)})&&!MatchingContacts(approved,null)&&
     !MatchingContacts(null,approved)&&!MatchingContacts(approved,new[]{make(1),make(0)}),
     "drag contacts match only in approved order");
   var changes=new Action<DragContact>[]{
     c=>c.runtime[1]++,c=>c.runtime=null,c=>c.runtime=new int[0],c=>c.process++,c=>c.kind++,
     c=>c.name+="新",c=>c.bounds.Offset(1,0),c=>c.point.x++,c=>c.point.y++
   };
   for(int i=0;i<2;i++){
     foreach(var change in changes){
       var current=new[]{make(0),make(1)};change(current[i]);
       if(MatchingContacts(approved,current))throw new Exception("changed drag contact accepted");
     }
     var unsafePair=new[]{make(0),make(1)};unsafePair[i].name+=" API_KEY";
     if(MatchingContacts(unsafePair,unsafePair))throw new Exception("sensitive drag contact accepted");
     var edge=make(i);edge.point.x=(int)edge.bounds.Right;
     if(edge.Valid())throw new Exception("drag contact outside half-open bounds");
   }
   Assert(true,"drag guards both contacts against replacement, movement, sensitive or missing identity");
 }
 static void SelfTest(){
   DragGeometryChecks();
   TransferGuardChecks();
   SpeechGuardChecks();
   ActivityChecks();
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
   var singleMark=new Reference{handle=new IntPtr(27),process=123,runtime=new[]{7},expires=DateTime.UtcNow.AddSeconds(10)};
   Assert(CurrentVoiceMark(singleMark,new IntPtr(27),123)&&!CurrentVoiceMark(singleMark,new IntPtr(27),456)&&
     !CurrentVoiceMark(null,new IntPtr(27),123)&&NumberHint("在点他")=="再点它"&&NumberHint("带点他")=="再点它",
     "repeat hint requires current mark");
   singleMark.expires=DateTime.UtcNow.AddSeconds(-1);
   Assert(!CurrentVoiceMark(singleMark,new IntPtr(27),123),"expired repeat hint blocked");
   Assert(UnclearSpeech("纽约",.95)&&UnclearSpeech("点击瓶子",.53)&&
     !UnclearSpeech("取消",.12)&&!UnclearSpeech("静音",.23)&&!UnclearSpeech("第二个",.85)&&
     !UnclearSpeech("继续",.8)&&!UnclearSpeech("点它",.91),"uncertain short command guard");
   Assert(gate.Consume("五要点第二个",false)&&gate.Consume("点第二个",true)&&!gate.Consume("点第二个",true)&&
     SpokenControl("不要点击发送")=="stop"&&SpokenControl("打开设置然后别提交")=="stop"&&
     SpokenControl("输入“不要点第二个”")==""&&SpokenControl("点击不要提交")==""&&
     NormalizeVoiceCommand("五要点第二个")=="不要点第二个","negation veto survives rescoring");
   const string quoted="打开“日程，然后「会议。记录」”";
   Assert(Clauses(quoted+"然后向下滚动").Length==2&&
     Remainder("打开设置，然后"+quoted+"，向上滚动",1)==quoted+"，向上滚动"&&
     StreamingClauses("打开“帮助然后向下滚动").Length==1&&
     RawClauses("填写\"A，然后B\"接着打开帮助")[0]=="填写\"A，然后B\"","quoted chain boundaries");
   Assert(CursorDuration(9,265)<CursorDuration(625,265)&&CursorDuration(4000,165)==165&&
     CursorDuration(0,0)==0,"bounded cursor flight");
   Assert(RetryVoice(System.Net.WebExceptionStatus.Timeout,0)&&RetryVoice(System.Net.WebExceptionStatus.ProtocolError,503)&&
     !RetryVoice(System.Net.WebExceptionStatus.TrustFailure,0)&&!RetryVoice(System.Net.WebExceptionStatus.ProtocolError,404),"transient voice retries only");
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
   Assert(EndpointSamples("停止")==4800&&EndpointSamples("打开设置")==12800&&
     new[]{"打开设置不对","第一个窗口","填写停止","打开设置然后","“停止”","删除文件"}.All(s=>EndpointSamples(s)==int.MaxValue),"bounded fast endpoint");
   Assert(NormalizeVoiceCommand("第一个窗口部队第二个窗口")=="第一个窗口不对第二个窗口"&&
     NormalizeVoiceCommand("输入第一个窗口部队第二个窗口")=="输入第一个窗口部队第二个窗口"&&
     RevisionTail("打开设置部队打开帮助")=="打开帮助"&&RevisionTail("打开设置部队")==""&&
     NormalizeVoiceCommand("打开设置部队删除文件")=="打开设置部队删除文件","command-only homophones");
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
   string heardChange="打开设置部队打开帮助",rollback="打开设置不对打开设置";
   Assert(revisionGate.Correct(ref heardChange,false)&&revisionGate.Correct(ref rollback,true)&&
     !revisionGate.Correct(ref heardChange,true)&&heardChange=="打开帮助","correction target rollback and reset");
   Assert(SpokenControl("第一个窗口部队取消")=="stop"&&SpokenControl("打开设置部队暂停")=="pause"&&
     SpokenControl("输入部队停止")=="","bounded homophone stop");
   Assert(NormalizeVoiceCommand("完毕麦克风")=="关闭麦克风"&&
     NormalizeVoiceCommand("请输入完毕麦克风")=="请输入完毕麦克风","mute alias is standalone");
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
