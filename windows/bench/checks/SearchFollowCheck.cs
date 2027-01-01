using System;

partial class Dive {
 [System.Runtime.InteropServices.DllImport("shell32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
 static extern IntPtr CommandLineToArgvW(string command,out int count);
 [System.Runtime.InteropServices.DllImport("kernel32.dll")]static extern IntPtr LocalFree(IntPtr data);
 public static void CheckLookupBoundary(){
   string cmd;
   foreach(var goal in new[]{"请联网查询东方红一号卫星的发射日期，打开原文核实，简短回答日期和来源。","请联网核实东方红一号卫星的发射日期，给出原文出处","查艺术节的时间，列出依据","查博物馆开放安排，给出来源"}){
     var key=goal.Contains("卫星")?"东方红一号卫星 发射日期":goal.Contains("博物馆")?"博物馆 开放安排":"艺术节 时间";
     var p=WebSearch.Lookup(goal,goal,out cmd,false,key);
     if(p==null||cmd!="用浏览器搜索"+key||p.objective!=goal||p.transfer!=null||p.continueTask)throw new Exception("rejected bounded lookup "+goal);
   }
   foreach(var extra in new[]{"打开记事本","发送报告","然后提交","输入密码","写到文档","点击广告","关闭窗口","不要联网","改成别的","删除文件","打开原文并付款"}){
     var goal="查艺术节，"+extra;
     if(WebSearch.Lookup(goal,goal,out cmd,false,"艺术节")!=null)throw new Exception("accepted "+extra);
   }
   foreach(var path in new[]{"资料/开放公告","archiv/Überblick","docs/東京"}){
     var raw="https://public.example/"+path;
     string url=SourceLink.PublicLink(raw);
     if(url==null||SourceLink.PublicLink(url)!=url||!new SourceLink{url=url}.Automatic())throw new Exception("document path "+path);
   }
   foreach(var path in new[]{"%2e%2e/a","%C0%AF","a%2Fb","%252F","a?private=1","登录","%E7%99%BB%E5%BD%95","a#b","a/../b","a%EF%BC%8Fb","%E2%80%AE"})
     if(SourceLink.PublicLink("https://public.example/"+path)!=null)throw new Exception("unsafe path "+path);
   Console.WriteLine("PASS lookup boundary and multilingual document identity");
 }
 public static void CheckSearchFollow(){
   CheckLookupBoundary();
   if(!ReviewMouseMessage(0x02010001)||ReviewMouseMessage(0x02040001)||ReviewMouseMessage(0x02010002)||ReviewMouseMessage(0))
     throw new Exception("review mouse activation");
   foreach(string sampleTerm in new[]{"上海 地铁","A+B & C","😀","杭州 \"--flag\""}){
     var args=AddressSearch.Arguments(sampleTerm);
     int count;
     var argv=CommandLineToArgvW("browser.exe "+args,out count);
     try{
       if(argv==IntPtr.Zero||count!=2||System.Runtime.InteropServices.Marshal.PtrToStringUni(
           System.Runtime.InteropServices.Marshal.ReadIntPtr(argv,IntPtr.Size))!="? "+sampleTerm)
         throw new Exception("Windows argument boundary");
     }finally{if(argv!=IntPtr.Zero)LocalFree(argv);}
     if(args!="\"? "+sampleTerm.Replace("\"","\\\"")+"\"")throw new Exception("quoted query");
     var seen=new Shared{handle=new IntPtr(43),process=74,name="about:blank"};
     if(AddressSearch.Matches(seen,sampleTerm))throw new Exception("blank result");
     seen.name=sampleTerm+" - Google 搜索 - Google Chrome";
     if(!AddressSearch.Matches(seen,sampleTerm))throw new Exception("unrecognized result");
   }
   foreach(var sampleTerm in new[]{"","x\ny","\\"," a"}){
     try{AddressSearch.Arguments(sampleTerm);throw new Exception("unsafe argument");}catch(ArgumentException){}
   }
   Console.WriteLine("PASS Windows argv roundtrip and blank page rejection");
   var before=new AddressSearch.TabReceipt{pid=7,active="a"};before.ids.UnionWith(new[]{"a","b"});
   var after=new AddressSearch.TabReceipt{pid=7,active="c"};after.ids.UnionWith(new[]{"a","b","c"});
   if(!before.Added(after)||before.Added(before))throw new Exception("tab receipt");
   after.active="a";if(before.Added(after))throw new Exception("old tab");
   after.active="c";after.pid=8;if(before.Added(after))throw new Exception("replaced process");
   after.pid=7;after.ids.Remove("a");if(before.Added(after))throw new Exception("replaced tab");
   Console.WriteLine("PASS new selected tab, old tab, replaced process and replaced tab");
   string[] loading={"Text loading"},ready={"Hyperlink report","Text summary"};
   if(ResultReady(loading,loading)||ResultReady(loading,ready)||!ResultReady(ready,ready)||
      ResultReady(new string[0],new string[0]))throw new Exception("result readiness");
   Console.WriteLine("PASS wait for stable result content before planning");
   var oldWindow=new IntPtr(41);var nextWindow=new IntPtr(42);var second=new IntPtr(43);

   var targets=new WindowCandidates(new System.Collections.Generic.HashSet<IntPtr>{oldWindow},id=>id!=101,w=>AddressSearch.Matches(w,"展览"));
   int pidNow=100;string titleNow="about:blank";int inspected=0;
   Func<IntPtr[],Shared> observe=list=>targets.Observe(list,h=>pidNow,h=>{
     inspected++;return new Shared{handle=h,process=pidNow,name=titleNow};
   });
   var one=new[]{oldWindow,nextWindow};
   if(observe(one)!=null||inspected!=1)throw new Exception("old window inspected");
   titleNow="展览 - 搜索";pidNow=101;
   if(observe(one)!=null||inspected!=1)throw new Exception("other app inspected");
   pidNow=100;
   if(observe(one)!=null||observe(new[]{nextWindow,second})!=null||observe(one)!=null)throw new Exception("ambiguous window");
   pidNow=105;
   if(observe(one)!=null||observe(one)==null)throw new Exception("new owner must stabilize");
   Console.WriteLine("PASS new window discovery, isolation, duplicate rejection and stable owner");
   var wait=new LaunchClick();
   var source=new Shared{handle=new IntPtr(27),process=15,name="result"};
   foreach(string mode in new[]{"valid","expired","keyboard","changed","prior","missing"}){
     wait.BeforeClick(source,100);
     var found=CopyWindow(source);if(mode=="changed")found.process++;
     var prior=mode=="prior"?new IntPtr(32):IntPtr.Zero;
     var got=wait.OnActivation(prior,mode=="expired"?351:120,h=>mode=="missing"?null:found,mode!="keyboard");
     if(got!=(mode=="valid"?source.handle:prior)||wait.OnActivation(IntPtr.Zero,130,h=>source,true)!=IntPtr.Zero)
       throw new Exception("unsafe activation fallback "+mode);
   }
   foreach(var mode in new[]{"held","released","unrelated","expired","changed"}){
     wait.BeforeClick(source,100,mode!="unrelated");
     var found=CopyWindow(source);if(mode=="changed")found.name="different page";
     var got=wait.OnActivation(IntPtr.Zero,mode=="expired"?351:121,h=>found,false,mode!="released");
     if(got!=(mode=="held"?source.handle:IntPtr.Zero)||wait.OnActivation(IntPtr.Zero,125,h=>source,false,true)!=IntPtr.Zero)
       throw new Exception("programmatic focus during review "+mode);
   }
   string edited;
   foreach(var bad in new[]{"https://bad","a@b","a\nb","12345678","天气然后提交",""})
     if(WebSearch.Lookup("天气","今天天气",out edited,false,bad)!=null)throw new Exception("untrusted query");
   var changedQuery=WebSearch.Lookup("天气","今天天气",out edited,false,"weather").Change("北京天气",out edited);
   if(changedQuery==null||changedQuery.query!="北京天气"||changedQuery.objective!="今天北京天气")throw new Exception("query edit");
   Console.WriteLine("PASS single-use foreground identity, rejected unsafe queries and corrected goal");
   const string term="用百度搜索天气";
   foreach(var separator in new[]{"然后","接着","之后","并且","再帮我","并","再","，",",","。"}){
     string start=term+separator;
     var web=new WebSpeech();
     if(!web.Accept(start+"总结",false,1)||!web.Accept(start+"总结前",false,1)||
        !web.Accept(start+"总结前三条",true,1))
       throw new Exception("search follow-up growth blocked "+separator);
     if(!web.Accept(start+"总结前三条",false,2)||web.Accept(term,true,2)||
        web.Accept(start+"翻译前三条",true,2)||!web.Accept(start+"翻译前三条",true,3))
       throw new Exception("search follow-up lost or replaced "+separator);
   }
   const string taskHeading=term+"然后总结并填到「Task A」的日期";
   foreach(var changed in new[]{taskHeading.Replace("Task A","TaskA"),taskHeading.Replace("日期","内容"),
                                taskHeading.Replace("天气","地铁"),taskHeading.Replace("并填到","") }){
     var guard=new WebSpeech();
     if(!guard.Accept(taskHeading,false,4)||guard.Accept(changed,true,4))
       throw new Exception("search destination or term replaced during rescore");
   }
   var heard=new WebSpeech();
   if(!heard.Accept(term+"，先不要总结",false,6)||heard.Accept(term+"，总结",true,6)||
      !heard.Accept(term+"，别发送",false,7)||heard.Accept(term,true,7))
     throw new Exception("search follow-up lost a negation");
   bool more;
   if(!heard.Accept("用碧莹搜索青岛然后总结",false,5)||!heard.Accept("用必应搜索青岛然后总结天气",true,5)||
      WebSearch.Provider("打开浏览器然后搜索“天气，付款”",out more)==null||more||
      WebSearch.Provider(term+"，不对，改成北京",out more)==null||more)
     throw new Exception("provider repair, quotation or revision mistaken for follow-up");
   Console.WriteLine("PASS search follow-up growth, replacement, destination and segment isolation");
   const string transfer="总结前三条结果，然后把摘要追加到「会议笔记」的「记录」";
   var initial=WebSearch.Parse("用百度搜索资料库，然后"+transfer);
   string command;
   if(initial==null||initial.transfer!=transfer)throw new Exception("missing search transfer");
   var revised=initial.Change("北京地铁",out command);
   var latest=revised==null?null:revised.Change("上海地铁",out command);
   if(latest==null||latest.query!="上海地铁"||latest.transfer!=transfer||latest.question!=initial.question||
      latest.providerName!="百度"||latest.Change("天气然后写到其他窗口",out command)!=null)
     throw new Exception("search revision changed draft routing");
   var blank=new Shared{handle=new IntPtr(12),process=21,name="新标签页 - Google Chrome"};
   var result=CopyWindow(blank);result.name=latest.query+"_百度搜索 - Google Chrome";
   var old=CopyWindow(blank);old.name=revised.query+"_百度搜索 - Google Chrome";
   var partial=CopyWindow(blank);partial.name=latest.query+"线路_百度搜索";
   var branded=CopyWindow(result);
   branded.name=latest.query+" - 搜索 - 个人 - Microsoft\u200B Edge";
   if(SearchPageTitle(blank,branded,latest.query,"必应")!=SearchPageState.ReviewAgain||
      SearchPageTitle(null,branded,latest.query+"站","必应")!=SearchPageState.Reject)
     throw new Exception("browser brand/profile");
   foreach(var bad in new[]{"上\u200B海地铁 - 搜索","上海地铁 - 搜索 - 个\u202E人","上海地铁_百度搜索 - 个人","上海地铁站 - 搜索 - 个人"}){
     branded.name=bad+" - Microsoft\u200B Edge";
     if(SearchPageTitle(null,branded,latest.query,"必应")!=SearchPageState.Reject)throw new Exception("unsafe search title");
   }
   if(CombineAccess(false,true,false)!=BrowserAccess.Elevated||CombineAccess(false,false,true)!=BrowserAccess.Unknown||
      CombineAccess(false,false,false)!=BrowserAccess.Available)throw new Exception("browser privilege");
   var other=CopyWindow(result);other.handle=new IntPtr(17);
   var reused=CopyWindow(result);reused.process++;
   if(SearchPageTitle(null,blank,latest.query)!=SearchPageState.Waiting||
      SearchPageTitle(blank,blank,latest.query)!=SearchPageState.Waiting||
      SearchPageTitle(blank,result,latest.query)!=SearchPageState.ReviewAgain||
      SearchPageTitle(result,result,latest.query)!=SearchPageState.Normal||
      SearchPageTitle(blank,other,latest.query)!=SearchPageState.Reject||
      SearchPageTitle(blank,reused,latest.query)!=SearchPageState.Reject||
      SearchPageTitle(null,old,latest.query)!=SearchPageState.Reject||
      SearchPageTitle(null,partial,latest.query)!=SearchPageState.Reject||
      SearchPageTitle(old,result,latest.query)!=SearchPageState.Reject||
      SearchPageTitle(result,blank,latest.query)!=SearchPageState.Reject)
     throw new Exception("stale result or changed browser source accepted");
   Console.WriteLine("PASS two search edits preserve draft target, placeholder waits for exact result and renewed review");
   var bing=CopyWindow(result);
   bing.name=latest.query+" - Search - Microsoft Bing - Microsoft Edge";
   if(SearchPageTitle(null,bing,latest.query,"百度")!=SearchPageState.Reject||
      SearchPageTitle(blank,bing,latest.query,"百度")!=SearchPageState.Reject||
      SearchPageTitle(null,result,latest.query,"必应")!=SearchPageState.Reject||
      SearchPageTitle(null,bing,latest.query,"必应")!=SearchPageState.Normal||
      SearchPageTitle(null,result,latest.query,"百度")!=SearchPageState.Normal)
     throw new Exception("same term on a different search engine");
   foreach(string subject in new[]{"这些搜索结果","搜索结果","这些结果","搜到的内容","刚才搜出来的结果","前两条结果"}){
     var phrase=term+"再把"+subject+"总结一下";
     var query=WebSearch.Parse(phrase);
     var segment=new WebSpeech();
     if(query==null||query.query!="天气"||query.question!="总结当前页面的"+subject||query.transfer!=null||
        !segment.Accept(phrase,false,11)||segment.Accept(term,true,11))
       throw new Exception("lost explicit results reference "+subject);
   }
   const string destination="后把摘要追加到「会议笔记」的「记录」";
   var summary=WebSearch.Parse(term+"再把前三条结果概括"+destination);
   if(summary==null||summary.question!="概括当前页面的前三条结果"||summary.transfer!=summary.question+destination||
      summary.Change("上海天气",out command)==null)
     throw new Exception("result reference changed draft destination");
   foreach(string unsupported in new[]{"再把搜索结果发出去","再把搜索结果不要总结","然后把这些结果总结后删除",
       "然后把搜索结果概括后切换窗口","再把前三条结果总结后写入密码","然后把搜索结果总结并提交"})
     if(WebSearch.Parse(term+unsupported)!=null)throw new Exception("unsafe result reference "+unsupported);
   var literal=WebSearch.Parse("用百度搜索“天气再把搜索结果总结一下”");
   if(literal==null||literal.question!=""||literal.query!="“天气再把搜索结果总结一下”")
     throw new Exception("quoted results reference became a command");
   Console.WriteLine("PASS bound search result references, draft target and same-term provider mismatch");
   var plan=DraftQuery.AfterLaunch(transfer);
   const string updated="列出前三条搜索结果";
   if(plan==null||!ReviseSearchDraft(plan,initial.question,SpeechBoundary.ChangeQuestion("改成"+updated))||
      plan.question!=updated||plan.window!="会议笔记"||plan.field!="记录"||!plan.append||
      ReviseSearchDraft(plan,initial.question,"翻译第一条"))
     throw new Exception("question revision lost original binding or accepted a stale edit");
   foreach(var unsafeQuestion in new[]{"列出内容然后提交","翻译后追加到其他窗口","重新搜索天气","总结并转账",
                                      "概括后支付","总结后切换窗口","点击第一条","停止","列出验证码"})
     if(ReviseSearchDraft(plan,updated,unsafeQuestion)||plan.question!=updated)
       throw new Exception("unsafe search draft question "+unsafeQuestion);
   Console.WriteLine("PASS search draft edits reject stale questions, new destinations and extra actions");
 }
}
