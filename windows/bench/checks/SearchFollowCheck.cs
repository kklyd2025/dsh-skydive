using System;

partial class Dive {
 public static void CheckSearchFollow(){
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
