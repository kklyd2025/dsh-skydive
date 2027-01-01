using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

partial class Dive {
 // This parser receives the original user command, never page or model text.
 // Only an encoded search term may be appended to either constant prefix.
 internal sealed class WebSearch {
   const string address=@"(?:请[你您]?|麻烦[你您]?)?(?:帮我|给我|为我)?(?:先)?";
   const string inBrowser=address+@"(?:(?:用|使用|在)(?:系统)?(?:默认的?)?浏览器(?:里|中)?|上网|在网上)";
   const string verb=@"(?:搜索(?:一下(?!子))?|搜一下|搜一搜|搜)";
   const string provider=@"(?:用|使用|在)?(?<provider>必应|百度|Bing)(?:上)?";
   const string launch=browserPhrase+@"[，,。]?(?:然后|接着|之后|再帮我|并且|再)?";
   const string prefix=@"\A(?:(?:"+launch+"|"+inBrowser+@")(?:帮我|给我)?(?:"+provider+")?|"+address+provider+")"+verb;
   internal const string changeVerb=@"(?:改成|改为|换成)";
   internal const string revision=@"(?:(?:不对|说错了)[ ，,。]*(?:再[ ，,。]*)?|再[ ，,。]*)"+changeVerb+@"[ ，,。]*";
   const string resultObject=@"(?:把|将)(?<subject>搜索结果|这些(?:搜索)?结果|(?:刚才)?搜(?:到|出来)的(?:结果|内容)|前(?:[一二两三四五六七八九十1-9]|10)条(?:搜索)?结果)";
   const string resultVerb=@"(?:总结|概括|归纳|提炼|整理|翻译|列出|分析|读出)";
   const string joinStep=@"(?:再|并)(?= *(?:帮我)?(?:"+resultObject+"|"+resultVerb+@"|提取|找出|点击|打开|输入|删除|提交|发送))";
   // Bind an explicit result reference only after splitting off this
   // search. Keep any destination verbatim for the normal draft checks.
   static string ResolveResults(string follow){
     var subject=Regex.Match(follow,@"\A"+address+resultObject);
     if(!subject.Success)return follow;
     var action=Regex.Match(follow.Substring(subject.Length),@"\A(?:帮我)?(?<verb>"+resultVerb+@")(?:一下)?");
     if(!action.Success)return null;
     string question=action.Groups["verb"].Value+"当前页面的"+subject.Groups["subject"].Value;
     string rest=follow.Substring(subject.Length+action.Length).TrimStart();
     if(rest.Length==0)return question;
     if(!Regex.IsMatch(rest,@"\A(?:[，,。]|然后|接着|之后|再帮我|并且|并|再|完后|后|以后)")||
        !DraftQuery.Intent(question+rest))return null;
     return question+rest;
   }
   const RegexOptions options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
   static Match Prefix(string text){
     return String.IsNullOrEmpty(text)||text.IndexOf('搜')<0?Match.Empty:Regex.Match(text.Replace(" ",""),prefix,options);
   }
   internal static bool Intent(string text){
     return Prefix(text).Success;
   }
   // Ignore spaces in the request prefix only. Keep the exact query,
   // quoted names and field labels for the preview and rescore checks.
   static string Body(string raw,Match match){
     int start=0;
     for(int n=0;n<match.Length;start++)if(raw[start]!=' ')n++;
     return raw.Substring(start).Trim().TrimEnd('。','！').TrimEnd();
   }
   internal static string FollowBody(string raw){
     var text=HeardForm(raw);
     var match=Prefix(text);
     return match.Success?Body(text,match):null;
   }
   internal static string Provider(string text,out bool continuation){
     continuation=false;
     var m=Prefix(text);
     if(!m.Success)return null;
     // “打开浏览器然后搜索” is the prefix, not evidence of a second
     // task after the search. Only compare the unquoted suffix.
     var rest=OutsideSpeechQuotes(text.Replace(" ","").Substring(m.Length));
     // Parse also accepts a punctuation break before a second step. Do
     // not classify a comma before a correction or a quoted word as one.
     continuation=Regex.IsMatch(rest,@"然后|之后|接着|再帮我|并且|"+joinStep+
       @"|[，,。]"+address+resultObject+
       @"|[，,。]"+address+@"(?:暂时)?"+negativePrefix+
       @"|[，,。]"+address+@"(?:(?:把|将)?(?:当前|这个|本|这)?(?:页面|窗口|网页|屏幕|页|里)(?:里|中|上|的|内容)*|(?:把|将))?"+
       @"(?:总结|概括|归纳|提炼|提取|整理|翻译|列出|分析|读出|找出|生成摘要|点击|打开|输入|删除|提交|发送|付款|支付|转账)");
     string name=m.Groups["provider"].Value;
     return name.Length==0?"":name=="百度"?"百度":"必应";
   }
   internal static bool Veto(string text){
     if(String.IsNullOrEmpty(text)||text.IndexOf('搜')<0)return false;
     string command=Normal(text);
     var negative=Regex.Match(command,"^"+address+@"(?:暂时)?(?:"+negativePrefix+@"|服药|五给我)(?:再)?");
     if(!negative.Success)return false;
     var tail=command.Substring(negative.Length);
     // “不用” can consume the 用 in “不用碧莹搜索”. A likely engine
     // name may cancel a search but must never grant permission to run it.
     return Intent(tail)||Possible(tail)||Regex.IsMatch(tail,@"\A"+address+@"(?:碧莹上?)?搜");
   }
   internal static int RevisionCount(string text){
     if(String.IsNullOrEmpty(text)||!(text.Contains("不对")||text.Contains("说错了")||text.Contains("算了")||
        text.Contains("部队")||text.Contains("再")))return 0;
     // An unfinished correction is still a veto if the final loses it.
     return Regex.Matches(OutsideSpeechQuotes(text),revision+"|不对|说错了|算了|部队"+changeVerb).Count;
   }
   internal static bool Revising(string text){return RevisionCount(text)>0;}
   // Use a possible provider only to veto a lost prefix or offer a manual
   // edit. Never rewrite a typed request, quoted text or the search term.
   internal static string HeardForm(string raw){
     if(String.IsNullOrEmpty(raw))return raw;
     string text=raw.StartsWith("包我",StringComparison.Ordinal)?"帮我"+raw.Substring(2):raw;
     if(text.Contains("碧莹")&&text.IndexOf('搜')>=0)
       text=Regex.Replace(text,@"\A("+address+@"(?:用|使用|在)) *碧莹 *(?=(?:上 *)?搜)","${1}必应");
     return text;
   }
   internal static bool Possible(string raw){
     if(String.IsNullOrEmpty(raw)||raw.IndexOf('搜')<0)return false;
     string text=HeardForm(raw);
     return text!=raw&&Intent(text);
   }
   // A hypothetical correction is only for the edit button.
   internal static string Suggest(string raw){
     if(String.IsNullOrEmpty(raw)||raw.Length>256||raw.IndexOf('搜')<0||raw.IndexOfAny(windowQuotes)>=0)return null;
     string text=HeardForm(raw);
     if(text==raw&&!raw.Contains("部队"))return null;
     if(!Intent(text))return null;
     text=Regex.Replace(text,"部队(?=改成|改为|换成)","不对");
     return text!=raw&&Parse(text)!=null?text:null;
   }
   internal readonly string query,question,providerName,url,transfer;
   internal readonly bool corrected;
   internal bool continueTask,requiresOriginal;
   // Keep history local to this objective. Never send page excerpts or a
   // discarded user correction to the next public query planner.
   string[] previousRows,observedRows;
   internal bool RepeatedEvidence(string[] rows){
     observedRows=rows;
     return previousRows!=null&&rows.Length>0&&previousRows.SequenceEqual(rows);
   }
   string[] attempted=new string[0];
   internal string[] methods=new string[0],gaps=new string[0];
   internal bool refined {get{return attempted.Length!=0;}}
   internal bool isolatedRewrite;
   internal string evidenceField,verifiedBrowser;
   internal string observedUrl,publicExcerpt;
   internal EnvironmentFact environment;
   internal bool EquivalentDiscovery(WebSearch prior){
     if(prior==null||prior.refined||prior.environment!=null&&prior.environment.value!=null||
        !EnvironmentTools.PublicField(prior.evidenceField)||
        !refined||methods.Length!=1||methods[0]!="alternative"||gaps[0]!="missing"||
        objective!=prior.objective||originalTerm!=prior.originalTerm||
        !PublicLookup(prior,true)||!PublicLookup(this,true))return false;
     return new[]{prior.query,query}.All(t=>t.Length>=2&&t.Length<=48&&
       Regex.IsMatch(t,@"\A[\p{L}\p{M}]+(?: [\p{L}\p{M}]+){0,4}\z"));
   }
   internal bool SamePublicTopic(WebSearch prior){
     if(!refined||prior==null||prior.objective!=objective||prior.originalTerm!=originalTerm||
        !PublicLookup(prior,true)||!PublicLookup(this,true))return false;
     // The isolated planner only receives the user goal, never the page.
     // Retain a full user-supplied topic word and reject new identifiers.
     var words=query.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);
     var original=prior.query.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);
     if(!words.Any(w=>w.Length>=2&&Regex.IsMatch(w,@"\p{L}")&&original.Contains(w)&&objective.Contains(w)))return false;
     // The trusted clock may lead a phrase in scripts without spaces.
     // Do not accept an embedded clock, another number or an identifier.
     var today=DateTime.Today;
     var clockTerms=new[]{today.ToString("yyyy年M月d日",System.Globalization.CultureInfo.InvariantCulture),
       today.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)};
     foreach(var word in words){
       if(prior.calendarDate!=null){if(word==prior.calendarDate)continue;}
       else if(clockTerms.Any(t=>word==t||word.StartsWith(t,StringComparison.Ordinal)&&
          Regex.IsMatch(word.Substring(t.Length),@"\A[\p{Lo}\p{M}]+\z")))continue;
       foreach(Match number in Regex.Matches(word,@"\p{Nd}+"))if(!objective.Contains(number.Value))return false;
     }
     return true;
   }
   internal bool CanRefine {get{return lookup&&!continueTask&&attempted.Length<3;}}
   static string QueryKey(string text){
     return Regex.Replace(text.Normalize(System.Text.NormalizationForm.FormKC),@"[\s\p{P}]","").ToUpperInvariant();
   }
   internal bool After(WebSearch prior,string method,string gap=null){
     if(prior==null||!prior.CanRefine||!lookup||objective!=prior.objective||originalTerm!=prior.originalTerm||
        refined||continueTask||String.IsNullOrWhiteSpace(query))return false;
     method=method??"alternative";
     if(!new[]{"primary","time","scope","independent","alternative"}.Contains(method)||
        prior.methods.Contains(method))return false;
     var key=QueryKey(query);
     if(key.Length==0||prior.attempted.Contains(key)||QueryKey(prior.query)==key)return false;
     previousRows=prior.observedRows;requiresOriginal=prior.requiresOriginal;
     evidenceField=prior.evidenceField;environment=prior.environment;calendarDate=prior.calendarDate;
     attempted=prior.attempted.Concat(new[]{QueryKey(prior.query)}).ToArray();
     methods=prior.methods.Concat(new[]{method}).ToArray();
     gaps=prior.gaps.Concat(new[]{new[]{"missing","stale","conflict","mismatch"}.Contains(gap)?gap:"missing"}).ToArray();
     return true;
   }
   internal string Approach(){
     switch(methods.LastOrDefault()){
       case "primary":return "查找原始记录";
       case "time":return "核实指定时间";
       case "scope":return "缩小查找范围";
       case "independent":return "寻找独立来源";
       default:return "换一种表述";
     }
   }
   internal bool useAddress {get{return providerName=="浏览器默认搜索引擎";}}
   // Keep the information need separate from the literal external query.
   // Only query enters the browser URL. The read-only goal is shown before
   // consent, then survives handoff, waiting and a manual page refresh.
   internal string calendarDate;
   internal readonly string objective,originalTerm;
   internal bool lookup {get{return objective!=null;}}
   internal static WebSearch Lookup(string term,string goal,out string command,bool revised=false,string proposed=null,bool continuing=false){
     command="用浏览器搜索"+term;
     if(String.IsNullOrWhiteSpace(goal)||goal.Length>256||!goal.Contains(term)||
        goal.IndexOfAny(windowQuotes)>=0||Regex.IsMatch(goal,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]"))return null;
     // Only the outbound words are a command. A task may also describe
     // evidence and output requirements. Never parse those as new steps.
     bool separate=proposed!=null&&!continuing&&!revised&&term==goal;
     if(!separate){
       var parsed=Parse(command);
       if(parsed==null||parsed.query!=term||parsed.question.Length!=0||parsed.transfer!=null||parsed.corrected)return null;
     }else if(Revising(goal)||SpokenControl(goal)!=""||EndpointInterrupt(goal)||IsResume(goal)||
       Regex.IsMatch(goal,@"://|再帮我|别搜|别查|禁止|取消|暂停|改为|换成|转账|支付|发布|下单|执行|下载|安装|运行|拖放"))return null;
     // The read permission covers only the public topic. The task is
     // carried separately, and resuming it requires a second approval.
     string question="总结搜索结果，回答「"+(continuing?term:goal)+"」";
     // A reference to reading a public source does not grant an app
     // launch. Only the read-only question may pass through this channel.
     if(separate)question=Regex.Replace(question,@"打开(?=(?:原文|原始来源|来源页面|来源链接|原始链接)(?:[，。、,；; ！!？?」]|核实|核对|查证|查看|阅读))","查阅");
     if(!DraftQuery.ReadOnly(question))return null;
     string keyword=proposed??term;
     if(proposed!=null){
       if(revised||keyword.Length>96||keyword.Trim()!=keyword||
          !Regex.IsMatch(keyword,@"\A[\p{L}\p{M}\p{Nd}][\p{L}\p{M}\p{Nd} +\-]*\z")||
          Regex.IsMatch(keyword,@"\d{7,}")||SensitiveField(keyword))return null;
       var check=Parse("用浏览器搜索"+keyword);
       if(check==null||check.query!=keyword||check.question.Length!=0||check.transfer!=null||check.corrected)return null;
     }
     command="用浏览器搜索"+keyword;
     return new WebSearch(keyword,question,false,revised,null,goal,term){continueTask=continuing};
   }
   internal WebSearch Change(string term,out string command){
     if(lookup){
       int at=objective.IndexOf(originalTerm,StringComparison.Ordinal);
       if(at<0||at!=objective.LastIndexOf(originalTerm,StringComparison.Ordinal)){command=null;return null;}
       var correctedGoal=objective.Substring(0,at)+term+objective.Substring(at+originalTerm.Length);
       var changed=Lookup(term,correctedGoal,out command,true,null,continueTask);
       if(changed!=null){
         if(attempted.Contains(QueryKey(changed.query)))return null;
         changed.requiresOriginal=requiresOriginal;changed.attempted=attempted;changed.methods=methods;
       }
       return changed;
     }
     string follow=transfer??question;
     command=(useAddress?"用浏览器搜索":"用"+providerName+"搜索")+term+(follow.Length==0?"":"然后"+follow);
     // Round-trip the whole request. A replacement must leave the provider,
     // read-only follow-up and destination exactly as previously reviewed.
     var check=Parse(command);
     if(check==null||check.corrected||check.query!=term||check.providerName!=providerName||
        check.question!=question||check.transfer!=transfer)return null;
     return new WebSearch(term,question,providerName=="百度",true,transfer,viaAddress:useAddress);
   }
   WebSearch(string term,string follow,bool baidu,bool revised,string output,string suggested=null,string sourceTerm=null,bool viaAddress=false){
     objective=suggested;originalTerm=sourceTerm;
     corrected=revised;transfer=output;
     query=term;question=follow;providerName=suggested!=null||viaAddress?"浏览器默认搜索引擎":baidu?"百度":"必应";
     url=useAddress?null:(baidu?"https://www.baidu.com/s?wd=":"https://www.bing.com/search?q=")+Uri.EscapeDataString(term);
   }
   internal static WebSearch Parse(string text){
     if(String.IsNullOrEmpty(text)||text.Length>600||text.IndexOf('搜')<0||
        Regex.IsMatch(text,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]"))return null;
     string raw=text.Trim();
     var match=Prefix(raw);
     if(!match.Success)return null;
     string rest=Body(raw,match);
     bool revised=Revising(rest);
     if(revised){
       // A corrected term stays inside this search. Never resubmit it as
       // an independent command, even if it resembles a button or an app.
       if(rest.IndexOfAny(windowQuotes)>=0||SpokenControl(raw)!="")return null;
       var changes=Regex.Matches(rest,revision);
       if(changes.Count==0)return null;
       int previous=0;
       foreach(Match change in changes){
         var discarded=rest.Substring(previous,change.Index-previous).Trim(' ','，',',','。');
         if(discarded.Length==0||ClauseBreaks(discarded).Any()||Revising(discarded)||
            SpeechBoundary.UnsafeChange(discarded))return null;
         previous=change.Index+change.Length;
       }
       rest=rest.Substring(previous).Trim();
     }
     string follow="",output=null;
     try{
       var first=ClauseBreaks(rest,true).ToArray().FirstOrDefault();
       int quote=rest.IndexOfAny(windowQuotes);
       var join=Regex.Match(quote<0?rest:rest.Substring(0,quote),joinStep);
       if(join.Success&&(first==null||join.Index<first.Item1))first=Tuple.Create(join.Index,join.Length);
       if(first!=null){
         follow=rest.Substring(first.Item1+first.Item2).Trim();
         rest=rest.Substring(0,first.Item1).Trim();
         follow=Regex.Replace(follow,@"\A(?:然后|接着|之后|再帮我|再|并且|并) *","");
         follow=ResolveResults(follow);
         if(follow==null)return null;
         if(DraftQuery.Intent(follow)){
           var plan=DraftQuery.AfterLaunch(follow);
           if(plan==null)return null;
           output=follow;follow=plan.question;
         }else if(follow.Length==0||follow.Length>220||!DraftQuery.ReadOnly(follow)||
            SpokenControl(follow)!=""||ClauseBreaks(follow,true).Any())return null;
       }
     }catch(FormatException){return null;}
     if(rest.Length==0||rest.Length>256||revised&&SpeechBoundary.UnsafeChange(rest)||
        SensitiveField(rest)||HasLocalFiles(rest)||DraftQuery.HasDestination(rest)||
        Regex.IsMatch(rest,@"\A[“”「」『』‘’"" ]+\z")||
        Regex.IsMatch(rest,@"(?:\A[-/\\]|://|[a-z]:\\)")||
        Regex.IsMatch(OutsideSpeechQuotes(rest).Replace(" ",""),joinStep)||
        Regex.IsMatch(OutsideSpeechQuotes(rest),@"不对|说错了|算了|别搜|不要搜|改成|改为|换成|然后|接着|之后|再帮我|并且")||
        SpokenControl(rest)!=""||EndpointInterrupt(rest)||IsResume(rest))return null;
     try{return new WebSearch(rest,follow,match.Groups["provider"].Value=="百度",revised,output,viaAddress:!match.Groups["provider"].Success);}
     catch(UriFormatException){return null;}
     catch(ArgumentException){return null;}
   }
 }
 // Bind the topic to the request. A separate task-only query needs manual review.
 // No provider, URL, page text, downstream action or consent comes from it.
 static bool CanSuggestLookup(){
   return leg==0&&route.Length<=1&&steps.Count==0&&!pinned&&background==null&&!afterTransfer&&
     browserPage==null&&launchPage==null&&launchQuestion==null&&draft==null&&batch==null&&
     requestedAnswer==null&&pending==null&&input.Text.Length==0&&!String.IsNullOrWhiteSpace(task)&&
     task.Length<=256&&task.IndexOfAny(windowQuotes)<0&&!HasLocalFiles(task)&&!SensitiveField(task)&&
     !WebSearch.Intent(task)&&!WebSearch.Veto(task)&&!DraftQuery.HasDestination(task)&&
     !Regex.IsMatch(Normal(task),@"不要|不用|别搜|别查|禁止|取消|停止|暂停|改成|换成|仅限|当前页|本页|页面里|当前窗口|截图|屏幕|选中|剪贴板|回车|提交|发送|支付|删除|密码|验证码|://");
 }
 // A recent public search scope is not a claim about the user's position.
 // Only a direct reply to a location question may seed it, never page text.
 sealed class RecentArea {
   readonly ReadSettings settings=new ReadSettings();
   readonly int created=Environment.TickCount;
   internal readonly string value;
   internal RecentArea(string reply){value=reply;}
   internal bool Live(int now){
     return unchecked((uint)(now-created))<900000&&settings.Current();
   }
   internal static bool Eligible(string reply){
     return !String.IsNullOrWhiteSpace(reply)&&reply.Length<=20&&reply.Trim()==reply&&
       Regex.IsMatch(reply,@"\A[\p{L}\p{M}]+(?:[ -][\p{L}\p{M}]+){0,2}\z")&&!PrivateText(reply);
   }
 }
 static RecentArea recentArea;
 static bool OfferLookup(string term,string proposed=null,bool continueTask=false,string evidenceField=null,string areaReply=null,bool allowEnvironment=false,string datePhrase=null,int? dayOffset=null,bool requiresOriginal=false){
   if(!CanSuggestLookup()||String.IsNullOrWhiteSpace(term)||term.Length>(term==task&&proposed!=null?256:128)||
      term!=term.Trim()||!task.Contains(term))return false;
   string command;
   if(Regex.IsMatch(Normal(task),@"然后|之后|接着|并且")&&
      (!continueTask||term==task||String.IsNullOrEmpty(proposed)))return false;
   // Do not let the planner append the device clock to a user-bounded
   // query. Strip only redundant, standalone, locally verifiable tokens.
   if(proposed!=null&&!continueTask){
     var today=DateTime.Today;
     var clock=new[]{today.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),
       today.ToString("yyyy年M月d日",System.Globalization.CultureInfo.InvariantCulture)};
     var grounded=String.Join(" ",proposed.Split(' ').Where(w=>!clock.Contains(w)||task.Contains(w)));
     if(grounded!=proposed&&grounded.Trim().Length>0){
       proposed=grounded;HandoffTrace.Mark("query-clock-omitted");
     }
   }
   var plan=WebSearch.Lookup(term,task,out command,false,proposed,continueTask);
   if(plan==null){HandoffTrace.Mark("lookup-invalid-contract");return false;}

   if(recentArea!=null&&!recentArea.Live(Environment.TickCount))recentArea=null;
   if(!continueTask&&areaReply!=null){
     recentArea=RecentArea.Eligible(areaReply)&&plan.query.Contains(areaReply)&&task.Contains(areaReply)&&PublicLookup(plan)
       ?new RecentArea(areaReply):null;
   }else if(!continueTask&&evidenceField=="location"&&recentArea!=null&&PublicLookup(plan)&&
            !task.Contains(recentArea.value)&&!plan.query.Contains(recentArea.value)){
     string scopedCommand;
     var scoped=WebSearch.Lookup(term,task+" "+recentArea.value,out scopedCommand,false,plan.query+" "+recentArea.value);
     if(scoped!=null&&PublicLookup(scoped)){
       plan=scoped;command=scopedCommand;evidenceField=null;
       plan.environment=new EnvironmentFact("location",recentArea.value,"recent");
       if(agentTask!=null)agentTask.BindDetail("location",recentArea.value);
       HandoffTrace.Mark("context-recent-area");
     }
   }
   requestGeneration++;task=command;BeginRoute(command);answerOnly=false;
   if(!continueTask&&EnvironmentTools.PublicField(evidenceField)){
     plan.evidenceField=evidenceField;HandoffTrace.Mark("observe-before-clarify");
   }
   plan.requiresOriginal=requiresOriginal;
   StartLookup(seq,plan,allowEnvironment,datePhrase,dayOffset);return true;
 }
 // A post-search correction can change only the read-only question.
 // Do not rebuild a destination from text or look up a replacement.
 static bool ReviseSearchDraft(DraftQuery plan,string expected,string replacement){
   if(plan==null||plan.question!=expected||plan.previous||plan.sources!=null||
      plan.relative!=ReturnTo.None||plan.edit!=null||!AppQuery.Question(expected)||
      !AppQuery.Question(replacement)||DraftQuery.HasDestination(replacement)||
      Regex.IsMatch(Normal(replacement),@"并|再|以后|随后|接下来|完后|转账|支付|发布|下单|关麦|静音|拖放|执行|搜索(?!结果|页)|搜一下|回车"))
     return false;
   plan.question=replacement;
   return true;
 }
 // A browser can still show its blank tab or a previous search while
 // opening the new URL. Never confirm either as the source of a draft.
 // A title match only permits review. It never proves page identity.
 enum SearchPageState { Normal, Waiting, ReviewAgain, Reject }
 // Keep original titles for SameWindow. Only recognize formatting in
 // the final browser brand, never in the query, engine or profile.
 static string SearchTitleForReview(string title){
   if(String.IsNullOrEmpty(title))return title;
   int split=title.LastIndexOf(" - ",StringComparison.Ordinal);
   if(split<0)return title;
   var brand=title.Substring(split+3).Replace("\u200B","");
   if(!Regex.IsMatch(brand,@"\A(?:Google Chrome|Microsoft Edge|Mozilla Firefox|Brave|Opera|Vivaldi)\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return title;
   return title.Substring(0,split);
 }
 static SearchPageState SearchPageTitle(Shared prior,Shared window,string term,string provider=null){
   // Match the page caption after removing the browser brand.
   const string loading=@"\A(?:新标签页|新建标签页|空白页|正在加载|加载中|New Tab|Loading|about:blank)(?:…|\.\.\.)?\z";
   const string results=@"(?:(?<baidu>_百度搜索)| - (?<engine>(?:必应搜索|搜索|Search)(?: - (?:Microsoft )?Bing)?|(?:Microsoft )?Bing))\z";
   const RegexOptions flags=RegexOptions.CultureInvariant|RegexOptions.IgnoreCase;
   if(window==null||String.IsNullOrWhiteSpace(window.name)||String.IsNullOrWhiteSpace(term)||
      window.handle==IntPtr.Zero||window.process<=0||
      prior!=null&&(prior.handle!=window.handle||prior.process!=window.process))
     return SearchPageState.Reject;
   var title=SearchTitleForReview(window.name);
   if(Regex.IsMatch(title,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]"))return SearchPageState.Reject;
   var suffix=Regex.Match(title,results,flags);
   if(!suffix.Success&&title!=window.name){
     int split=title.LastIndexOf(" - ",StringComparison.Ordinal);
     if(split>0&&Regex.IsMatch(title.Substring(split+3),@"\A[\p{L}\p{N} _.-]{1,48}\z")){
       var page=title.Substring(0,split);
       suffix=Regex.Match(page,results,flags);
       if(suffix.Success||Regex.IsMatch(page,loading,flags))title=page;
     }
   }
   // A stale tab can contain the exact same term on another engine.
   // Generic “Search” captions alone do not identify a provider.
   if(provider=="必应"&&suffix.Groups["baidu"].Success||
      provider=="百度"&&Regex.IsMatch(suffix.Groups["engine"].Value,@"必应|Bing",flags))
     return SearchPageState.Reject;
   bool exact=suffix.Success&&String.Equals(window.name.Substring(0,suffix.Index),term,StringComparison.OrdinalIgnoreCase);
   if(prior!=null&&!SameWindow(prior,window)){
     // Retire the placeholder only for the requested result on the same
     // window. Any change to an actual reviewed page remains terminal.
     return exact&&SearchPageTitle(null,prior,term,provider)==SearchPageState.Waiting?SearchPageState.ReviewAgain:SearchPageState.Reject;
   }
   if(Regex.IsMatch(title,loading,flags))return SearchPageState.Waiting;
   if(suffix.Success&&!exact)return SearchPageState.Reject;
   return SearchPageState.Normal;
 }
 // A rescore can replace the whole destination without changing the number
 // of corrections. Allow growth (including a further explicit correction),
 // but never silently switch to a different prefix. Retain no query text.
 sealed class SearchProgress {
   byte[] prefix,stable;
   int length,stableLength;
   bool conflict;
   static byte[] Digest(string value,int count){
     using(var hash=System.Security.Cryptography.SHA256.Create())
       return hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(value.Substring(0,count)));
   }
   internal bool Observe(string text,bool draftPartial=false,bool exact=false){
     if(conflict||String.IsNullOrEmpty(text)||text.Length>(exact?600:512)){conflict=true;return false;}
     string value=exact?text:Regex.Replace(text,@"[ ，,。！!]","").ToUpperInvariant();
     bool grows=value.Length>=length&&(prefix==null||prefix.SequenceEqual(Digest(value,length)));
     // An inert cross-segment draft can have a speculative suffix. Only
     // another partial can revise it, never a conflicting final. Preserve
     // the first two term characters and every subsequently repeated prefix.
     if(!grows&&(!draftPartial||stable==null||value.Length<stableLength||
        !stable.SequenceEqual(Digest(value,stableLength)))){
       conflict=true;return false;
     }
     if(draftPartial&&grows){
       if(stable!=null&&length>stableLength){stable=prefix;stableLength=length;}
       if(stable==null){
         var marker=Regex.Match(value,WebSearch.revision);
         if(marker.Success&&value.Length>=marker.Index+marker.Length+2){
           stableLength=marker.Index+marker.Length+2;stable=Digest(value,stableLength);
         }
       }
     }
     if(!grows||value.Length>length){
       length=value.Length;prefix=Digest(value,length);
     }
     return true;
   }
 }
 // A final that loses a web prefix must not
 // become an independent click, app launch or a prompt to the model.
 sealed class WebSpeech {
   readonly object sync=new object();
   long web=long.MinValue,baidu=long.MinValue,bing=long.MinValue,continuation=long.MinValue;
   int maxChanges;
   SearchProgress progress,follow;
   internal bool Accept(string text,bool final,int stamp){
     return AcceptInput(new SpeechInput(text),final,stamp);
   }
   internal bool AcceptInput(SpeechInput parsed,bool final,int stamp){
     string text=parsed.text;
     bool more;
     var provider=parsed.Provider(out more);
     int changes=provider==null?0:parsed.Revisions;
     lock(sync){
       if(provider==null)return web!=stamp;
       if(web!=stamp){progress=null;follow=null;}
       // Once the second step has started, losing or changing part of it
       // can change what is sent to the model or which field is filled.
       // Remember only a digest, and bind it to this decoder segment.
       if(more&&(!final||follow!=null)){
         if(follow==null)follow=new SearchProgress();
         if(!follow.Observe(WebSearch.FollowBody(text),exact:true))return false;
       }
       if(changes>0||progress!=null){
         var marker=Regex.Match(text,WebSearch.revision);
         if(marker.Success||progress!=null){
           if(progress==null)progress=new SearchProgress();
           if(!progress.Observe(marker.Success?text.Substring(marker.Index):null))return false;
         }
       }
       if(!final){
         maxChanges=web==stamp?Math.Max(maxChanges,changes):changes;
         web=stamp;
         if(provider=="百度")baidu=stamp;
         if(provider=="必应")bing=stamp;
         if(more)continuation=stamp;
       }
       return (baidu!=stamp||provider=="百度")&&(bing!=stamp||provider=="必应")&&
         (continuation!=stamp||more)&&(web!=stamp||changes>=maxChanges);
     }
   }
 }
 // Only the UI thread reads or changes the request. The speech producer
 // compares the identity token to bind an edit to the preview at onset.
 static volatile SearchApproval reviewingSearch;
 internal sealed class SearchApproval {
   readonly ReadSettings settings;
   internal readonly object key=new object();
   internal volatile bool changing;
   readonly int edits=inputChanges;
   readonly BrowserHost host=browserHost;
   readonly int request=requestGeneration,process=pid;
   readonly IntPtr source=target;
   readonly string command=task;
   readonly SpeechWindow origin;
   int? suspended;
   string pauseMessage;
   internal readonly WebSearch search;
   internal readonly bool includePublicRead;
   internal readonly string receipt;
   internal bool redeemed;
   internal readonly DraftDelivery delivery;
   internal readonly string prompt;
   internal DateTime until=DateTime.UtcNow.AddSeconds(60);
   internal readonly int shown=Environment.TickCount;
   internal SearchApproval(WebSearch plan,SearchApproval previous=null,bool retry=false,string blocked=null){
     search=plan;includePublicRead=PublicLookup(plan,true);
     settings=previous==null?new ReadSettings():previous.settings;
     if(previous!=null){
       until=previous.until;shown=previous.shown;delivery=previous.delivery;origin=previous.origin;
     }else{
       origin=listener==null?null:listener.LatestWindow;
       if(plan.transfer!=null)delivery=new DraftDelivery(plan.transfer);
     }
     prompt=(blocked==null?"":blocked+"\n未提交搜索。处理后可在原期限内重新确认。\n")+(plan.refined?"证据不足，拟"+plan.Approach()+"（第 "+plan.methods.Length+" 次换词）。请重新确认。\n":"")+(retry?"检测到新输入，尚未发送。请再次确认。\n":plan.corrected?"已更新搜索词，请核对。\n":"")+(plan.useAddress?"将用默认浏览器搜索，搜索词将发送给":"默认浏览器将把以下搜索词发给")+plan.providerName+"，可能留下浏览记录。请勿发送隐私信息。"+
       (plan.continueTask?"\n查看后继续原任务，操作逐次确认 · "+plan.objective:includePublicRead?"\n仅向当前模型分享匹配结果的公开正文，必要时核对最多三个公开来源 · "+plan.question:plan.question.Length>0?"\n搜索后另行确认查看页面 · "+plan.question:"")+
       (delivery==null?"":"\n"+delivery.Description)+"\n搜索词「"+plan.query+"」";
     receipt=Guid.NewGuid().ToString("N")+" "+prompt;
   }
   internal bool Expired(int now){return !SelectionPlan.ReviewLive(shown,now,until,DateTime.UtcNow);}
   internal bool Live(bool explicitEdit=false,bool replacing=false){
     return (!changing||replacing)&&(explicitEdit||edits==inputChanges)&&request==requestGeneration&&host==browserHost&&!Expired(Environment.TickCount);
   }
   internal bool Current(bool explicitEdit=false,bool replacing=false){
     return task==command&&Live(explicitEdit,replacing)&&
       !pinned&&source==target&&process==pid&&input.Text.Length==0&&
       (search.question.Length==0||settings.Current())&&(delivery==null||delivery.Current());
   }
   internal bool LabelMatches(){
     return status.Text==prompt&&Object.Equals(Btn("approve").Content,"确认搜索")&&Shown("controls");
   }
   internal bool Displayed(){return Current()&&LabelMatches();}
   internal void Suspended(){
     suspended=seq;pauseMessage=status.Text;
   }
   internal bool Available(bool voice,bool explicitEdit=false){
     if(!busy||reviewingSearch!=this||!Current(explicitEdit,voice||explicitEdit)||!BrowserTask()||Shown("options")||!Shown("controls"))return false;
     if(voice&&origin!=null){
       var owner=listener;
       if(owner==null||owner.LatestWindow!=origin||owner.ReadWindow(origin)!=origin||listener!=owner||
          owner.LatestWindow!=origin||!busy||reviewingSearch!=this||!Current(explicitEdit,true)||
          !BrowserTask()||Shown("options")||!Shown("controls"))return false;
     }
     if(paused)return suspended==seq&&pending==null&&status.Text==pauseMessage&&Object.Equals(Btn("approve").Content,"继续");
     return pending!=null&&pending.seq==seq&&pending.search==this&&LabelMatches();
   }
 }
 // The automatically granted scope is one new, matched result document.
 // Never authorize a model-supplied URL, arbitrary new keywords or an action.
 static WebSearch publicRead;
 static bool PrivateText(string value){
   return SensitiveField(value)||Regex.IsMatch(value??"", @"@|(?:\d[ -]?){7,}|身份证|手机号|邮箱|住址|银行卡|病历|账户|账号|订单号|快递单|我的位置|当前位置|通讯录|登录凭据|验证码|bearer\s|[A-Za-z0-9_-]{32,}",RegexOptions.IgnoreCase);
 }
 static bool PublicLookup(WebSearch plan,bool approvedTerms=false){
   if(plan==null||!plan.lookup||!plan.useAddress||plan.continueTask||plan.transfer!=null||
      plan.corrected||!Check("auto")||pinned||Combo("vision").SelectedIndex!=0||
      PrivateText(plan.objective)||PrivateText(plan.calendarDate==null?plan.query:String.Join(" ",plan.query.Split(' ').Where(w=>w!=plan.calendarDate)))||HasLocalFiles(plan.objective)||
      !Regex.IsMatch(plan.query,@"\A[\p{L}\p{M}\p{Nd} +\-]{1,96}\z"))return false;
   if(approvedTerms||plan.isolatedRewrite&&plan.refined)return true;
   // A clarification may append the subject after the question. Permit
   // reordering of user-supplied words, never new terms from the page.
   var words=plan.query.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);
   if(words.Length==0)return false;
   string remaining=plan.objective,calendar=plan.calendarDate;
   foreach(var word in words.OrderByDescending(w=>w.Length)){
     if(word==calendar){calendar=null;continue;}
     int index=remaining.IndexOf(word,StringComparison.OrdinalIgnoreCase);
     if(index>=0){remaining=remaining.Remove(index,word.Length).Insert(index,"\0");continue;}
     // The model's method label is not evidence of query provenance.
     // A single phrase may omit particles from the spoken question.
     int at=0;
     foreach(char c in word){
       at=remaining.IndexOf(c,at);
       if(at<0)return false;
       remaining=remaining.Remove(at,1).Insert(at,"\0");at++;
     }
   }
   return true;
 }
 static WebSearch WithEnvironment(WebSearch plan,EnvironmentFact fact,out string command){
   command=null;
   if(fact==null||fact.source!="device"||fact.field!="location"||plan.evidenceField!=fact.field||
      plan.refined||!PublicLookup(plan)||!RecentArea.Eligible(fact.value)||
      plan.objective.Contains(fact.value)||plan.query.Contains(fact.value))return null;
   var scoped=WebSearch.Lookup(plan.originalTerm,plan.objective+" "+fact.value,out command,false,plan.query+" "+fact.value);
   if(scoped==null||!PublicLookup(scoped))return null;
   scoped.requiresOriginal=plan.requiresOriginal;scoped.environment=fact;
   return scoped;
 }
 static WebSearch WithCalendar(WebSearch plan,string phrase,int? offset,DateTime today,out string command){
   command=null;
   if(!offset.HasValue||offset.Value < -3660||offset.Value>3660||String.IsNullOrWhiteSpace(phrase)||
      phrase.Length>32||!Regex.IsMatch(phrase,@"\p{L}")||!PublicLookup(plan)||plan.refined||plan.calendarDate!=null||
      !plan.originalTerm.Contains(phrase)||!plan.query.Contains(phrase)||
      plan.query.IndexOf(phrase,StringComparison.Ordinal)!=plan.query.LastIndexOf(phrase,StringComparison.Ordinal)||
      !Regex.IsMatch(plan.query.Replace(phrase,""),@"\p{L}"))return null;
   var date=today.Date.AddDays(offset.Value).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
   var query=Regex.Replace(plan.query.Replace(phrase," "+date+" ").Trim()," +"," ");
   var next=WebSearch.Lookup(plan.originalTerm,plan.objective,out command,false,query);
   if(next==null)return null;
   next.requiresOriginal=plan.requiresOriginal;next.calendarDate=date;next.environment=plan.environment;
   next.evidenceField=plan.evidenceField=="date"?null:plan.evidenceField;
   return PublicLookup(next)?next:null;
 }
 static async void StartLookup(int token,WebSearch plan,bool allowEnvironment=false,string datePhrase=null,int? dayOffset=null){
   if(!PublicLookup(plan)){PreviewSearch(token,plan);return;}
   try{
     if(allowEnvironment&&EnvironmentTools.Available(plan.evidenceField)&&plan.environment==null&&!plan.refined&&agentTask!=null&&
        !agentTask.Details(plan.objective).ContainsKey(plan.evidenceField)){
       var scope=new PageRead();
       var owner=agentTask;
       Func<bool> current=()=>token==seq&&owner==agentTask&&!HostStopPending&&scope.Valid()&&
         scope.command==task&&PublicLookup(plan)&&pending==null&&CanCommit(token);
       if(!current()){if(token==seq&&busy&&!paused)End("任务或授权已改变，未提交查询。");return;}
       ExecutionTrail.Record("核对可用环境");
       var fact=await EnvironmentTools.Resolve(plan.evidenceField,current);
       if(!current()){
         if(token==seq&&busy&&!paused)End("任务或授权已改变，未提交查询。");
         return;
       }
       HandoffTrace.Mark("context-"+(fact==null?"skipped":fact.source));
       string nextCommand;
       var enriched=WithEnvironment(plan,fact,out nextCommand);
       if(enriched!=null){
         plan=enriched;task=nextCommand;BeginRoute(task);
         owner.BindDetail(fact.field,fact.value);
       }else if(fact!=null&&fact.value==null)plan.environment=fact;
     }
     if(dayOffset.HasValue){
       string datedCommand;
       var dated=WithCalendar(plan,datePhrase,dayOffset,DateTime.Today,out datedCommand);
       if(dated!=null){plan=dated;task=datedCommand;BeginRoute(task);HandoffTrace.Mark("context-calendar");}
       else HandoffTrace.Mark("calendar-unbound");
     }
     var grant=new SearchApproval(plan);
     ExecutionTrail.Record("查询公开资料");HandoffTrace.Mark("public-lookup");
     await OpenDefaultBrowser(token,false,grant);
   }catch(Exception){if(token==seq)End("无法核对查询范围，未继续");}
 }
 static void PreviewSearch(int token,WebSearch query,SearchApproval previous=null,bool retry=false,string blocked=null){
   SearchApproval approval;
   try{approval=new SearchApproval(query,previous,retry,blocked);}
   catch(Exception){End("请先打开唯一的草稿目标窗口，并核对窗口名。未发送搜索词");return;}
   HandoffTrace.Mark(retry?"query-preview-input":blocked!=null?"query-preview-blocked":"query-preview-scope");
   reviewingSearch=approval;
   ExecutionTrail.Record(query.refined?"等待确认换词":"等待确认搜索");
   pending=new Reply{seq=token,action="browser",localBrowser=true,search=approval};
   status.Text=approval.prompt;
   Btn("approve").Content="确认搜索";Panel("controls",true);
 }
 static void RefreshSearch(SearchApproval approval,string term,bool voice){
   if(!approval.Available(voice,!voice&&term!=null)){End("搜索确认已失效，请重新指定");return;}
   var query=approval.search;
   if(term!=null){
     string command;
     query=query.Change(term,out command);
     if(query==null){End("改口内容未确认，未发送搜索词");return;}
     requestGeneration++;task=command;BeginRoute(task);
   }
   CancelSpeech();paused=false;pausedView=null;cancelledOnPause=null;
   PreviewSearch(++seq,query,approval);
 }
 // A follow-up question never passes through local click, switch, file or
 // editing routes. Both the model host and Receive enforce answerOnly.
 // Both application questions and search summaries bypass action routing.
 static async Task ReadLaunchPage(int token,Observation prior){
   try{
     var read=new PageRead(browserHost.inputStamp());
     answerOnly=true;
     appHost.arm(0);
     await Reobserve(token,prior??new Observation(),read,ObservationCause.handoff);
   }catch(Exception){if(token==seq)End("无法读取内容，请核对当前页面");}
 }
}
