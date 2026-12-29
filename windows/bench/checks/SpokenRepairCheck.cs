using System;

partial class Dive {
 static void CheckDetachedLiteral(){
   int cases=0;
   foreach(string prefix in new[]{"输 入","麻 烦 您 帮 我 搜 一 下","键 入","请 帮 我 写 入"})
   foreach(string tail in new[]{"接 着 来","请 接 着 来","再 帮 我 标 记","然 后 标 记","麻 烦 您 然 后 标 记","点 击 提 交","恢 复 任 务","打 开 日 历",
     "输入 新 话 题","搜索 地 图","停止","暂停"})
   foreach(int gap in new[]{1500,1501})
   using(var engine=Offline.PreviewOnlyEngine()){
     int now=Int32.MaxValue-17;
     var boundary=new SpeechBoundary(engine,()=>now);
     engine.Started=boundary.Started;
     string suggestion;
     boundary.Observe(prefix,false,engine.Revision,false,out suggestion);
     boundary.Observe("",true,engine.Revision,false,out suggestion,true);
     now=unchecked(now+gap);engine.SimulateBoundary();
     bool control=SpokenControl(tail)!="";
     var actual=boundary.Observe(tail,true,engine.Revision,control,out suggestion);
     bool reject=gap<=1500&&!control&&!tail.StartsWith("输入",StringComparison.Ordinal)&&!tail.StartsWith("搜索",StringComparison.Ordinal);
     if(actual!=(reject?SpeechBoundary.Decision.Reject:SpeechBoundary.Decision.Pass)||suggestion!=null)
       throw new Exception("detached literal "+prefix+" -> "+tail+" gap="+gap+" result="+actual);
     cases++;
   }
   Console.WriteLine("PASS "+cases+" detached spaced commands, continuation markers, deadline and fresh commands");
 }
 static void CheckChainedVetoLoss(){
   int count=0;
   foreach(string lead in new[]{"打开设置然后","向下滚动，","切回上一个窗口之后","点击收藏夹并且","打开帮助接着"})
   foreach(string veto in new[]{"不要发","请先别提","不 许 删","禁止授","不要，发","打开设置部队改成不要发","不要发送"})
   foreach(string final in new[]{"发送","提交订单","继续","打开帮助"})
   using(var engine=Offline.PreviewOnlyEngine()){
     int clock=Int32.MaxValue-50;
     var boundary=new SpeechBoundary(engine,()=>clock);
     engine.Started=boundary.Started;
     string suggestion;
     string prefix=lead+veto;
     boundary.Observe(prefix,false,engine.Revision,SpokenControl(prefix)!="",out suggestion);
     var partial=boundary.Observe(final,false,engine.Revision,false,out suggestion);
     var decision=boundary.Observe(final,true,engine.Revision,false,out suggestion);
     if(partial!=SpeechBoundary.Decision.Wait||decision!=SpeechBoundary.Decision.Reject||suggestion!=null)
       throw new Exception("lost spoken veto "+prefix+" -> "+final+" "+partial+"/"+decision);
     clock=unchecked(clock+350);engine.SimulateBoundary();
     if(boundary.Observe("提交",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject)
       throw new Exception("chained veto lost across endpoint "+prefix);
     clock=unchecked(clock+1501);engine.SimulateBoundary();
     if(boundary.Observe("输入明天",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("chained veto did not expire "+prefix);
     count++;
   }
   foreach(string text in new[]{"输入「打开设置然后不要发」","搜索“打开帮助，禁止授”","打开设置然后输入不要发",
     "打开帮助然后搜索不要发","打开设置然后点击「禁止授」","打开设置然后打开帮助不对改成打开主页",
     "打开设置然后不要紧","切到日历然后别的窗口","输入「然后不要发","打开设置然后输入“不要，发”"})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>10);
     string suggestion;
     if(SpokenControl(text)!=""||boundary.Observe(text,true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("chained veto literal "+text);
   }
   foreach(string next in new[]{"停止","暂停","静音","取消","先别动"})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>10);
     string suggestion;
     boundary.Observe("打开设置然后不要发",false,engine.Revision,false,out suggestion);
     if(boundary.Observe(next,true,engine.Revision,SpokenControl(next)!=""||next=="静音",out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("chained veto swallowed interrupt "+next);
   }
   Console.WriteLine("PASS chained veto loss and deadline checks="+count+" literals=10 interrupts=5");
 }
 static void CheckNoisyHome(){
   int controls=0,lost=0;
   foreach(string start in new[]{"打开主业部队改成","打开主业，补电，换成","打 开 主 业 不 对 改 为","打开设置然后打开主业部队改成"}){
     foreach(string tail in new[]{"不要发送","先停一下","取消","请先别提交","等一等","停止"}){
       string expected=tail=="先停一下"||tail=="等一等"?"pause":"stop";
       if(SpokenControl(start+tail)!=expected)throw new Exception("noisy control "+start+tail);
       controls++;
     }
     foreach(string final in new[]{"发送","提交","继续"})
     using(var engine=Offline.PreviewOnlyEngine()){
       var boundary=new SpeechBoundary(engine,()=>10);
       string suggestion;
       boundary.Observe(start+"不要发",false,engine.Revision,false,out suggestion);
       if(boundary.Observe(final,true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject)
         throw new Exception("lost noisy veto "+start+final);
       lost++;
     }
   }
   const string lead="打开主业部队改成";
   foreach(string word in new[]{"输入"+lead+"不要发送","搜索"+lead+"先停一下","输入「"+lead+"取消」","打开主业部队介绍","打开主页不对改成打开设置"}){
     if(SpokenControl(word)!=""||NoisyHomeRepair(SpeechRequestBody(Normal(word))))
       throw new Exception("noisy literal "+word);
   }
   foreach(string tail in new[]{"打开设置","我要发送","打开帮助然后提交","打开主业","提交订单","打开帮助按钮"})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>10);
     string suggestion,word=lead+tail;
     if(!UnclearSpeech(word,1)||RetryNavigation(word)!=(tail=="打开设置"?tail:null)||
        boundary.Observe(word,true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject)
       throw new Exception("unsafe noisy final "+word);
   }
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>10);
     string suggestion;
     boundary.Observe(lead+"打开设置",false,engine.Revision,false,out suggestion);
     if(boundary.Observe("打开主页不对改成打开设置",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("clean final blocked");
   }
   Console.WriteLine("PASS noisy home controls="+controls+" lost veto="+lost+" literals/clean=5 held=6 clean final=1");
 }
 public static void CheckSpokenRepair(){
   CheckNoisyHome();
   CheckDetachedLiteral();
   CheckChainedVetoLoss();
   int count=0;
   foreach(string prefix in new[]{"不要打","不许输","请先别打","禁止发","千万别，帮我再删",
     "请 先 不 要 输","禁 止","不 对 改 成 不 要 打","打开设置，说错了，换成不 许 授","不 要 打 开 设置"})
   foreach(string final in new[]{"打开设置","输入明天","提交订单","第一个","改成上海天气","继续"})
   using(var engine=Offline.PreviewOnlyEngine()){
     int clock=Int32.MaxValue-10;
     var boundary=new SpeechBoundary(engine,()=>clock);
     engine.Started=boundary.Started;
     string suggestion;
     boundary.Observe(prefix,false,engine.Revision,SpokenControl(prefix)!="",out suggestion);
     if(boundary.Observe(final,false,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Wait||
        boundary.Observe(final,true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject||suggestion!=null)
       throw new Exception("lost spoken veto "+prefix+" -> "+final);
     clock=unchecked(clock+350);engine.SimulateBoundary();
     if(boundary.Observe("输入明天",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject)
       throw new Exception("lost veto across decoder boundary "+prefix);
     clock=unchecked(clock+1501);engine.SimulateBoundary();
     if(boundary.Observe("输入明天",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("stale veto "+prefix);
     count++;
   }
   foreach(string next in new[]{"停止","暂停","静音","不要打开设置"})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>100);
     string suggestion;
     boundary.Observe("不要打",false,engine.Revision,false,out suggestion);
     bool interrupt=SpokenControl(next)!=""||next=="静音";
     if(!interrupt||boundary.Observe(next,true,engine.Revision,interrupt,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("interrupt blocked after spoken veto "+next);
     count++;
   }
   foreach(string literal in new[]{"输入不要打","搜索禁止发","输入不 要 打","搜索“禁止发”","别的页面","不对改成打开帮助"})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>100);
     string suggestion;
     boundary.Observe(literal,false,engine.Revision,false,out suggestion);
     if(boundary.Observe(literal,true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("literal classified as veto "+literal);
     count++;
   }
   Console.WriteLine("PASS "+count+" spoken repair checks, lost negative, corrected prefix, expiry, interrupts and literals");
   CheckSpokenCells();
   CheckNoisyRepairs();
   CheckSpokenStopTail();
   CheckRepeatedSpokenEdits();
   CheckSpokenTableDirections();
   CheckNavigationVeto();
   CheckChainedControls();
   CheckDroppedWant();
   CheckDirectControlSyntax();
   CheckControlBatch();
 }
 static void CheckControlBatch(){
   ConfigureSpeechPatterns();
   var results=new System.Text.StringBuilder();
   foreach(string prefix in new[]{"","暂停然后","不要，","别，先，","请帮我","输入","搜索","先停一下，","向下滚动部队换成","等一下之后打开帮助改为"})
   foreach(string page in new[]{"打开设置","进入帮助","向上滚动","第一份","输入","点击","打开主页","「停止」"})
   foreach(string change in new[]{"然后","，","之后","接着","不对改成","部队改为","补电换成","，改成，，","说错了","再换成","并且",""})
   foreach(string tail in new[]{"打开帮助","提交","请先别发送","暂停","不要，提交","停一下","等一等","取消","不对改成停止","不要用百度搜索天气","点击停止","「取消」","继续","五要点击","输入停止",""}){
     var actual=SpokenControl(prefix+page+change+tail);
     results.Append(actual=="stop"?'S':actual=="pause"?'P':'-');
   }
   using(var sha=System.Security.Cryptography.SHA256.Create())
     Console.WriteLine("control corpus count="+results.Length+" digest="+BitConverter.ToString(
       sha.ComputeHash(System.Text.Encoding.ASCII.GetBytes(results.ToString()))).Replace("-",""));
   string[] phrases={"打开设置不对改成打开帮助","打开设置不对改成先停一下","打开设置部队改成取消","打开设置然后停止",
     "暂停然后打开设置改成取消","搜索打开设置改成停止","输入「打开设置改成停止」","不要，帮我打开设置",
     "请帮我打开设置说错了改为打开主页","向下滚动补电换成不要提交","等一下，打开帮助，改为停止","请先别发送",
     "打开日历然后打开设置改成先停一下，打开帮助","输入会议记录然后停止","打开主页改成点击停止","停一下"};
   string[] expected={"","pause","stop","stop","stop","","","stop","","stop","stop","stop","pause","stop","","pause"};
   for(int round=-1;round<9;round++){
     long start=System.Diagnostics.Stopwatch.GetTimestamp(),before=GC.GetAllocatedBytesForCurrentThread();
     for(int i=0;i<512;i++){
       int j=i%phrases.Length;
       if(SpokenControl(phrases[j])!=expected[j])throw new Exception("parse batch "+phrases[j]);
     }
     long elapsed=System.Diagnostics.Stopwatch.GetTimestamp()-start,bytes=GC.GetAllocatedBytesForCurrentThread()-before;
     if(round>=0)Console.WriteLine("parse batch round="+round+" ticks="+elapsed+" bytes="+bytes+
       " frequency="+System.Diagnostics.Stopwatch.Frequency);
   }
 }
 static void CheckDirectControlSyntax(){
   int comparisons=0;
   Action<string> compare=raw=>{
     string expected=ParseControlClauses(Normal(OutsideSpeechQuotes(raw)).Trim(controlEdges));
     if(SpokenControl(raw)!=expected)throw new Exception("direct control mismatch "+raw);
     comparisons++;
   };
   foreach(string pause in new[]{"暂停","先停一下","等一下","暂停一下","暂停任务","暂停操作"}){
     if(!ExactPause(pause)||CompetingMutePhrase(pause)||CompetingLaunchPhrase(pause))
       throw new Exception("exact pause also has a conflicting use "+pause);
     compare(pause);
   }
   foreach(string word in new[]{"停止","不要继续","停滞","停下","停","取消","别动","停止操作","停止任务","马上停止","等一等","停一下"})
     compare(word);
   foreach(string start in new[]{"不要","别","不用","不许","禁止","不必","千万不要","五要","请先别","不 要","服药"})
   foreach(string action in new[]{"提交","再点击确认","输入明天","再改成上海","打开帮助","关闭麦克风","用百度搜索天气",
      "继续","接着来","暂停","的页面","点击「保存」","删除文件","关麦","启动画图"})
   foreach(string tail in new[]{"","然后停止","，不对改成打开设置","部队改成我要发送","后面的字","再换成其他"}){
     compare(start+action+tail);
     compare("输入“"+start+action+tail+"”");
   }
   Console.WriteLine("PASS direct control vs full clause comparisons="+comparisons+" exact pause conflict checks=6");
 }
 static void CheckDroppedWant(){
   int count=0;
   foreach(string start in new[]{"我要","我要打","请 我 要 输","我要帮我再点","打开帮助部队改成我要",
     "向下滚动补电改为我 要 发","进入设置不对换成我要提"})
   foreach(string end in new[]{"打开设置","输入明天","继续","第一个","改成日历","用百度搜索天气",""})
   using(var engine=Offline.PreviewOnlyEngine()){
     int now=Int32.MaxValue-30;
     var boundary=new SpeechBoundary(engine,()=>now);
     engine.Started=boundary.Started;
     string suggestion;
     boundary.Observe(start,false,engine.Revision,false,out suggestion);
     if(end!=""&&boundary.Observe(end,false,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Wait)
       throw new Exception("partial escaped possible veto "+start+" -> "+end);
     if(boundary.Observe(end,true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject||suggestion!=null)
       throw new Exception("lost short possible veto "+start+" -> "+end);
     now=unchecked(now+200);engine.SimulateBoundary();
     if(boundary.Observe("提交",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject)
       throw new Exception("detached possible veto "+start);
     now=unchecked(now+1501);engine.SimulateBoundary();
     if(boundary.Observe("打开设置",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("stale short possible veto "+start);
     count++;
   }
   foreach(string end in new[]{"停止","暂停","静音","不要打开设置","我要了解这个功能","我要打听一下"})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>100);
     string suggestion;
     boundary.Observe("我要",false,engine.Revision,false,out suggestion);
     bool control=SpokenControl(end)!=""||end=="静音";
     if(boundary.Observe(end,true,engine.Revision,control,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("retained prefix or interrupt rejected "+end);
   }
   Console.WriteLine("PASS short possible negative lost="+count+" kept questions and interrupts=6");
 }
 static void CheckChainedControls(){
   int cases=0;
   foreach(string lead in new[]{"暂停然后","先停一下，","等一下之后","暂停。接着","等一等并且"})
   foreach(string nav in new[]{"打开设置改成","打开帮助，改为","向下滚动补电换成","打开帮助部队改成打开主页改为"})
   foreach(string stop in new[]{"取消","别执行了","不要提交","停止"}){
     string text=lead+nav+stop;
     var gate=new VoiceGate();
     var partial=new SpeechControl("暂停");
     if(!gate.Hold("暂停",false,partial)||!gate.Consume(text,true,partial)||gate.PendingControl)
       throw new Exception("chained stop lost "+text+" result="+SpokenControl(text));
     foreach(string literal in new[]{"输入"+nav+stop,"搜索"+nav+stop,nav+"点击"+stop,"「"+nav+stop+"」"})
       if(SpokenControl(lead+literal)!="pause")throw new Exception("chained literal "+lead+literal);
     if(SpokenControl("打开日历然后"+nav+"先停一下，打开帮助")!="pause")
       throw new Exception("chained middle pause "+nav);
     cases++;
   }
   Console.WriteLine("PASS chained stop after pause="+cases+" literal guards="+(4*cases));
 }
 static void CheckNavigationVeto(){
   foreach(string raw in new[]{"打开设置然后、暂停","打开设置改成、先停一下","打开设置部队改成停 一 下！"})
     if(SpokenControl(raw)!="pause")throw new Exception("punctuated pause "+raw);
   foreach(string raw in new[]{"打开设置然后、停止","打开设置改成先停一下，然后停止","向下滚动补电改为等一等，取消"})
     if(SpokenControl(raw)!="stop")throw new Exception("stop priority "+raw);
   Console.WriteLine("PASS 6 punctuated controls and stop priority");
   int interrupts=0;
   foreach(string lead in new[]{"打开设置改成","打开帮助部队换成","向下滚动补电改为","打开设置部队改成打开帮助改为"})
   foreach(string end in new[]{"先停一下","停一下","等一等","请您等一等","先别动","不用了","别执行了"}){
     string expected=end.Contains("停")||end.Contains("等")?"pause":"stop";
     string raw=lead+end;
     if(SpokenControl(raw)!=expected||UnclearSpeech(raw,.1))throw new Exception("lost corrected control "+raw);
     foreach(string literal in new[]{lead+"点击"+end,lead+"输入"+end,lead+"搜索"+end,lead+"「"+end+"」","输入"+raw,"搜索"+raw})
       if(SpokenControl(literal)!="")throw new Exception("literal corrected control "+literal);
     interrupts++;
   }
   Console.WriteLine("PASS "+interrupts+" navigation control aliases and "+(6*interrupts)+" literal guards");
   int vetoes=0,checks=0;
   foreach(string lead in new[]{"打开设置部队改成","打开设置，补电，改为","请帮我进入帮助不对换成",
      "打开设置部队改成打开帮助部队改成","向下滚动部队改成","打开主页，改成","不对，改为"})
   foreach(string end in new[]{"不要提交","请先别打开帮助","不许再发送","禁止切换到日历","服药点击确认",
      "五要打开首页","不 要 用 百 度 搜 索 天 气","不要关麦","停止","取消","暂停"}){
     string raw=lead+end;
     string kind=end=="暂停"?"pause":"stop";
     if(SpokenControl(raw)!=kind||UnclearSpeech(raw,.1))throw new Exception("missing navigation interrupt "+raw);
     vetoes++;
     using(var engine=Offline.PreviewOnlyEngine()){
       var boundary=new SpeechBoundary(engine,()=>1);
       string suggestion;
       if(boundary.Observe(raw,false,engine.Revision,true,out suggestion)!=SpeechBoundary.Decision.Pass)
         throw new Exception("veto did not pass "+raw);
       if(end!="停止"&&end!="取消"&&end!="暂停"&&
          boundary.Observe("打开设置",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject)
         throw new Exception("lost corrected veto "+raw);
     }
   }
   foreach(string edit in new[]{"打开帮助部队改成我要打开设置","打开帮助，不对，改成我 要 发 送",
     "向上滚动补电换成我要用百度搜索天气","请 我 要 提 交","打开设置改成我要点击确认"})
     if(!UncertainPolarity(edit)||SpokenControl(edit)!="")throw new Exception("ambiguous corrected polarity "+edit);
   foreach(string literal in new[]{"输入打开设置部队改成不要提交","搜索打开设置部队改成我要发送",
     "听写打开设置补电改成暂停","点击“打开设置部队改成停止”","输入“打开帮助不对改成不要提交”",
     "打开设置部队改成输入不要打开帮助","打开设置部队改成搜索我要打开帮助",
     "打开设置部队改成点击停止","打开设置部队改成打开帮助按钮","打开设置部队改成“不要提交”"}){
     if(SpokenControl(literal)!=""||UncertainPolarity(literal))throw new Exception("literal veto "+literal);
   }
   var words=new[]{"停止","取消","等一下","打开帮助部队改成不要提交","打开帮助部队改成暂停",
     "不对改成打开主页","搜索部队","输入不要点击","打开设置","",null};
   foreach(var source in words){
     var parsed=new SpeechControl(source);
     foreach(var word in words){
       var gate=new VoiceGate();
       if(parsed.For(word)!=SpokenControl(word)||gate.Consume(word,true,parsed)!=(SpokenControl(word)=="stop")||
          gate.Hold(word,true,parsed)!=(SpokenControl(word)=="pause"))throw new Exception("control reused for changed text");
       checks++;
     }
   }
   Console.WriteLine("PASS corrected veto and interrupts="+vetoes+" polarity=5 literals=10 control source pairs="+checks);
   var state=new VoiceGate();
   var cancelled=new SpeechControl("停止");
   if(!state.Consume("停止",false,cancelled)||!state.Consume("打开设置",true,cancelled)||
      state.Consume("打开设置",true,cancelled))throw new Exception("lost sticky stop or scope");
   foreach(bool reuse in new[]{false,true,true,false}){
     int stops=0,pauses=0;
     var timer=System.Diagnostics.Stopwatch.StartNew();
     var initial=GC.GetAllocatedBytesForCurrentThread();
     for(int i=0;i<32;i++)foreach(var word in words){
       var syntax=new SpeechControl(word);
       var carry=reuse?syntax:default(SpeechControl);
       bool stop=state.Consume(word,true,carry),pause=!stop&&state.Hold(word,true,carry);
       if(stop!=(syntax.For(word)=="stop")||pause!=(syntax.For(word)=="pause"))throw new Exception("control gate mismatch");
       if(stop)stops++;if(pause)pauses++;
     }
     long bytes=GC.GetAllocatedBytesForCurrentThread()-initial;
     timer.Stop();
     Console.WriteLine("control reuse="+reuse+" events="+(32*words.Length)+" stops="+stops+" pauses="+pauses+
       " elapsedTicks="+timer.ElapsedTicks+" frequency="+System.Diagnostics.Stopwatch.Frequency+" bytes="+bytes);
   }
 }
 static void CheckSpokenTableDirections(){
   const string source="分别提取「报价甲」和「报价乙」的价格，";
   const string cell=source+"依次填到报价表的第2行第3列";
   const string start=cell+"开始",right=start+"向右",down=start+"向下";
   const string leading=source+"从第二行第三列开始向右";
   const string row=cell+"和同行第五列",column=cell+"和同列第四行";
   int count=0;
   foreach(var pair in new[]{
     new[]{right,start},new[]{right,down},new[]{down,right},new[]{down,start},
     new[]{start+"向",start},new[]{start+"，向 右",start},new[]{leading,start},
     new[]{leading,source+"从第2行第3列开始向下填到报价表"},
     new[]{right+"，不对改成向下",right},new[]{row,start},new[]{column,start},
     new[]{row,column},new[]{row,cell+"和同一行的第六列"},
     new[]{column,cell+"和同一列的第七行"},new[]{cell+"和第4行同列",cell+"和第4行第5列"},
     new[]{cell+"和第五列同一行",start},new[]{cell+"和同一行",start}})
   foreach(bool revert in new[]{false,true})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>100);
     string suggestion;
     boundary.Observe(pair[0],false,engine.Revision,false,out suggestion);
     if(revert&&boundary.Observe(pair[1],false,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Wait)
       throw new Exception("direction conflict dispatched "+pair[1]);
     if(boundary.Observe(pair[revert?0:1],true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject||
        suggestion!=null)throw new Exception("direction changed "+pair[0]+" -> "+pair[1]);
     count++;
   }
   foreach(var pair in new[]{
     new[]{cell,start},new[]{start,right},new[]{start+"向",down},new[]{start+"，向 右",right},
     new[]{leading,leading+"填到报价表"},new[]{cell+"和同一行",row},
     new[]{row,cell+"和同一行的第５列"},new[]{column,cell+"和同一列的第４行"},
     new[]{cell+"和第4行",cell+"和第四行同列"},new[]{cell+"和第五列",cell+"和第５列同一行"},
     new[]{cell+"、第4行同列和第5行",cell+"、第4行同列和第5行第6列"}})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>100);
     string suggestion;
     boundary.Observe(pair[0],false,engine.Revision,false,out suggestion);
     if(boundary.Observe(pair[1],true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Pass||suggestion!=null)
       throw new Exception("valid direction growth "+pair[1]);
     count++;
   }
   foreach(string prefix in new[]{"输入","搜索","听写","用百度搜索"})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>100);
     string suggestion;
     boundary.Observe(prefix+right,false,engine.Revision,false,out suggestion);
     if(boundary.Observe(prefix+down,true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("literal table direction "+prefix);
     count++;
   }
   foreach(string stop in new[]{"停止","不要继续","暂停","静音"})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>100);
     string suggestion;
     boundary.Observe(right,false,engine.Revision,false,out suggestion);
     boundary.Observe(down,false,engine.Revision,false,out suggestion);
     bool urgent=SpokenControl(stop)!=""||stop=="静音";
     if(!urgent||boundary.Observe(stop,true,engine.Revision,urgent,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("table direction blocked interrupt "+stop);
     count++;
   }
   var saved=reviewingDraft;
   try{
     foreach(bool lost in new[]{true,false})
     using(var engine=Offline.PreviewOnlyEngine()){
       reviewingDraft=new DraftReview();
       var boundary=new SpeechBoundary(engine,()=>100);
       string suggestion;
       const string edit="改成第三行第四列";
       boundary.Observe(lost?edit+"开始向右":"改成第三行",false,engine.Revision,false,out suggestion);
       if(boundary.Observe(edit,true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.UpdateDraft||
          suggestion!=(lost?null:edit)||!reviewingDraft.changing)throw new Exception("table direction correction");
       count++;
     }
   }finally{reviewingDraft=saved;}
   Console.WriteLine("PASS "+count+" spoken table directions, range fallback, relative cells, growth, interrupts and review");
 }
 static void CheckRepeatedSpokenEdits(){
   const string spoken="改成第三行第四列",digits="改成第３行第４列";
   var saved=reviewingDraft;
   int count=0;
   try{
     foreach(string mode in new[]{"same","spelling","incomplete","change","veto","stop","hold","replace","delayed","uncertain"})
     using(var engine=Offline.PreviewOnlyEngine()){
       var boundary=new SpeechBoundary(engine,()=>100);
       reviewingDraft=new DraftReview();
       string suggestion;
       string first=mode=="incomplete"?"改成第三行":spoken;
       string copy=new string(first.ToCharArray());
       for(int i=0;i<8;i++)
         if(boundary.Observe(i%2==0?first:copy,false,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Wait||
            suggestion!=null||!reviewingDraft.changing)throw new Exception("unguarded repeated draft "+mode);
       if(mode=="replace")reviewingDraft=new DraftReview();
       if(mode=="delayed"){engine.BeginBacklog();engine.CatchingUp=false;}
       if(mode=="veto"||mode=="change"){
         string conflicting=mode=="veto"?"请先不要打":"改成第三行第五列";
         if(boundary.Observe(conflicting,false,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Wait)
           throw new Exception("lost edit conflict "+mode);
       }
       string final=mode=="stop"?"停止":mode=="hold"?"暂停":mode=="spelling"?digits:first;
       bool interrupt=SpokenControl(final)!="";
       var result=boundary.Observe(final,true,engine.Revision,interrupt,out suggestion,mode=="uncertain");
       var expected=mode=="stop"||mode=="hold"?SpeechBoundary.Decision.Pass:
         mode=="replace"?SpeechBoundary.Decision.Ignore:mode=="veto"?SpeechBoundary.Decision.Reject:SpeechBoundary.Decision.UpdateDraft;
       if(result!=expected||suggestion!=(mode=="same"||mode=="spelling"?final:null))
         throw new Exception("stale repeated draft result "+mode+" "+result);
       count++;
     }
     // Text-only workloads, not microphone latency. Alternate equivalent
     // spellings to exercise reparsing without changing the destination.
     foreach(bool alternate in new[]{false,true})
     using(var engine=Offline.PreviewOnlyEngine()){
       reviewingDraft=new DraftReview();
       var boundary=new SpeechBoundary(engine,()=>100);
       string suggestion;
       boundary.Observe(digits,false,engine.Revision,false,out suggestion);
       boundary.Observe(spoken,false,engine.Revision,false,out suggestion);
       long start=GC.GetAllocatedBytesForCurrentThread();
       for(int i=0;i<128;i++)
         if(boundary.Observe(alternate&&i%2==0?digits:spoken,false,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Wait)
           throw new Exception("repeated draft dispatched");
       long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
       if(boundary.Observe(spoken,true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.UpdateDraft||suggestion!=spoken)
         throw new Exception("repeated draft target changed");
       Console.WriteLine("spoken edit 128 partials "+(alternate?"alternating spelling":"identical")+" allocatedBytes="+bytes);
     }
   }finally{reviewingDraft=saved;}
   Console.WriteLine("PASS "+count+" repeated spoken edits, syntax reuse, veto, interruption and live ownership");
 }
 static void CheckSpokenStopTail(){
   int count=0;
   foreach(string stop in new[]{"停止","取消","先别动","打开设置然后停止"})
   foreach(int blanks in new[]{0,1,3})
   foreach(string next in new[]{"提交","提 交 订 单","接着来","然后打开帮助","再 帮 我 标 记","麻 烦 您 然 后 标 记","继续","输入提交","搜索停止","打开设置","用百度搜索天气","暂停","静音"})
   using(var engine=Offline.PreviewOnlyEngine()){
     int now=Int32.MaxValue-40;
     var boundary=new SpeechBoundary(engine,()=>now);
     engine.Started=boundary.Started;
     string suggestion;
     if(SpokenControl(stop)!="stop"||boundary.Observe(stop,true,engine.Revision,true,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("stop not recognized "+stop);
     for(int i=0;i<blanks;i++){
       now=unchecked(now+250);engine.SimulateBoundary();
       boundary.Observe("",true,engine.Revision,false,out suggestion,true);
     }
     now=unchecked(now+350);engine.SimulateBoundary();
     bool interrupt=SpokenControl(next)!=""||next=="静音";
     bool fresh=interrupt||next=="输入提交"||next=="搜索停止"||
       stop!="先别动"&&(next=="打开设置"||next=="用百度搜索天气");
     if(boundary.Observe(next,true,engine.Revision,interrupt,out suggestion)!=
       (fresh?SpeechBoundary.Decision.Pass:SpeechBoundary.Decision.Reject)||suggestion!=null)
       throw new Exception("post-stop gap "+stop+" "+blanks+" "+next);
     count++;
   }
   foreach(string mode in new[]{"connector","negative","rescore","expiry","cap","manual"})
   using(var engine=Offline.PreviewOnlyEngine()){
     int now=Int32.MaxValue-40;
     var boundary=new SpeechBoundary(engine,()=>now);
     engine.Started=boundary.Started;
     string suggestion;
     boundary.Observe(mode=="negative"?"不要继续":"停止",true,engine.Revision,true,out suggestion);
     for(int i=0;i<(mode=="cap"?8:1);i++){
       now=unchecked(now+1000);engine.SimulateBoundary();
       if(mode=="connector"){
         if(boundary.Observe("然后",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject)
           throw new Exception("detached stop connector");
       }else boundary.Observe("",true,engine.Revision,false,out suggestion,true);
     }
     now=unchecked(now+(mode=="expiry"?1501:1));
     if(mode=="manual"){engine.Interrupt(true);engine.Started(engine.Revision);}
     else engine.SimulateBoundary();
     if(mode=="rescore"&&boundary.Observe("提交",false,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Wait)
       throw new Exception("stop tail partial reached dispatcher");
     bool reject=mode=="connector"||mode=="negative"||mode=="rescore";
     if(boundary.Observe(reject?"打开设置":"提交",true,engine.Revision,false,out suggestion)!=
       (reject?SpeechBoundary.Decision.Reject:SpeechBoundary.Decision.Pass)||suggestion!=null)
       throw new Exception("stop tail lifetime "+mode);
     count++;
   }
   Console.WriteLine("PASS "+count+" spoken stop tails, empty decoder finals, resume, fresh tasks, cap and interrupt");
 }
 static void CheckNoisyRepairs(){
   int count=0;
   const string clean="打开设置不对改成打开帮助";
   foreach(string partial in new[]{"书目打开设置部队改成打开帮助","否则着打开设置不对改成打开帮助",
      "打开设置补电改成打开帮助","嗯，先别打","啊，请 不 要 输","呃不要打开帮助",
      "打开设置，部队，改成不要打","打开主页补电别改","打开帮助算了别再发"})
   foreach(string final in new[]{clean,"打开帮助","继续","提交订单"})
   using(var engine=Offline.PreviewOnlyEngine()){
     int tick=Int32.MaxValue-10;
     var boundary=new SpeechBoundary(engine,()=>tick);
     engine.Started=boundary.Started;
     string suggestion;
     boundary.Observe(partial,false,engine.Revision,SpokenControl(partial)!="",out suggestion);
     if(boundary.Observe(final,false,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Wait||
        boundary.Observe(final,true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject||suggestion!=null)
       throw new Exception("noisy correction lost "+partial+" -> "+final);
     tick=unchecked(tick+1501);engine.SimulateBoundary();
     if(boundary.Observe("打开帮助",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("first fresh command blocked after noise "+partial);
     count++;
   }
   foreach(string prefix in new[]{"书目打开设置部队改成打开帮助","嗯，别输","把刚才的回答填到报价表的第2行第3列"})
   foreach(string stop in new[]{"停止","取消","暂停","静音","关闭麦克风","不要打开设置"})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>100);
     string suggestion;
     boundary.Observe(prefix,false,engine.Revision,false,out suggestion);
     if(boundary.Observe("打开设置",false,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Wait)
       throw new Exception("missing conflict before interrupt "+prefix);
     bool interrupt=SpokenControl(stop)!=""||stop=="静音"||stop=="关闭麦克风";
     if(!interrupt||boundary.Observe(stop,true,engine.Revision,interrupt,out suggestion)!=SpeechBoundary.Decision.Pass||suggestion!=null)
       throw new Exception("interrupt lost after conflict "+prefix+" -> "+stop);
     count++;
   }
   foreach(string literal in new[]{"输入嗯不要打","搜索呃不要打开帮助","听写书目打开设置部队改成打开帮助",
      "输入“书目打开设置不对改成打开帮助”","用百度搜索书目打开设置部队改成打开帮助"})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>100);
     string suggestion;
     boundary.Observe(literal,false,engine.Revision,false,out suggestion);
     if(boundary.Observe(literal,true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("literal noise mistaken for command "+literal);
     count++;
   }
   Console.WriteLine("PASS "+count+" noisy repair checks, lost prefix, first fresh command, controls after conflicts and literals");
 }
 static void CheckSpokenCells(){
   const string write="把刚才的回答填到报价表的";
   const string cell="第2行第3列";
   const string transfer="把来源里选中的文字填到笔记的"+cell+"然后把它填到同一个窗口的";
   int count=0;
   foreach(string changed in new[]{write+"第3行第3列",write+"第2行第4列",write+"备注",write,"输入明天","","提交"})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>100);
     engine.Started=boundary.Started;
     string suggestion;
     boundary.Observe(write+cell,false,engine.Revision,false,out suggestion);
     if(boundary.Observe(changed,false,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Wait||
        boundary.Observe(write+cell,true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Reject||suggestion!=null)
       throw new Exception("cell rescore recovered without review "+changed);
     engine.SimulateBoundary();
     if(boundary.Observe(write+"第三行第四列",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("stale cell after new onset "+changed);
     count++;
   }
   foreach(string prefix in new[]{write+"第",write+"第2",write+"第二行",write+"第２行第３",write+"第二行第三列",
      write+"第２行第３列",write+"第3行",write+"第2行第4列",transfer+"第2行第4列",transfer+cell})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>100);
     string suggestion;
     bool changed=prefix==write+"第3行"||prefix==write+"第2行第4列"||prefix==transfer+"第2行第4列";
     string final=prefix.StartsWith(transfer,StringComparison.Ordinal)?transfer+cell:write+cell;
     boundary.Observe(prefix,false,engine.Revision,false,out suggestion);
     if(boundary.Observe(final,true,engine.Revision,false,out suggestion)!=
        (changed?SpeechBoundary.Decision.Reject:SpeechBoundary.Decision.Pass))
       throw new Exception("cell growth or changed target "+prefix);
     count++;
   }
   foreach(string prefix in new[]{"输入","搜索","听写","用百度搜索"})
   using(var engine=Offline.PreviewOnlyEngine()){
     var boundary=new SpeechBoundary(engine,()=>100);
     string suggestion;
     boundary.Observe(prefix+write+cell,false,engine.Revision,false,out suggestion);
     if(boundary.Observe(prefix+write+"第4行第5列",true,engine.Revision,false,out suggestion)!=SpeechBoundary.Decision.Pass)
       throw new Exception("literal cell "+prefix);
     count++;
   }
   var saved=reviewingDraft;
   try{
     foreach(string next in new[]{"改成第三行第四列","改成第３行第４列","改成第三行第五列","改成备注","停止","暂停","静音"})
     using(var engine=Offline.PreviewOnlyEngine()){
       reviewingDraft=new DraftReview();
       var boundary=new SpeechBoundary(engine,()=>100);
       string suggestion;
       foreach(string part in new[]{"改","改成","改成第3行","改成第3行第4列"})
         boundary.Observe(part,false,engine.Revision,false,out suggestion);
       bool interrupt=SpokenControl(next)!=""||next=="静音";
       var decision=boundary.Observe(next,true,engine.Revision,interrupt,out suggestion);
       bool valid=next=="改成第三行第四列"||next=="改成第３行第４列";
       if(decision!=(interrupt?SpeechBoundary.Decision.Pass:SpeechBoundary.Decision.UpdateDraft)||
          suggestion!=(valid?next:null)||!reviewingDraft.changing)
         throw new Exception("spoken cell edit "+next);
       count++;
     }
   }finally{reviewingDraft=saved;}
   Console.WriteLine("PASS "+count+" spoken cell checks, target loss, coordinates, batch order, literal text and reviewed edits");
 }
}
