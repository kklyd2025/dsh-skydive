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
   const string verb=@"(?:搜索|搜一下|搜一搜|搜)";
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
   internal WebSearch Change(string term,out string command){
     string follow=transfer??question;
     command="用"+providerName+"搜索"+term+(follow.Length==0?"":"然后"+follow);
     // Round-trip the whole request. A replacement must leave the provider,
     // read-only follow-up and destination exactly as previously reviewed.
     var check=Parse(command);
     if(check==null||check.corrected||check.query!=term||check.providerName!=providerName||
        check.question!=question||check.transfer!=transfer)return null;
     return new WebSearch(term,question,providerName=="百度",true,transfer);
   }
   WebSearch(string term,string follow,bool baidu,bool revised,string output){
     corrected=revised;transfer=output;
     query=term;question=follow;providerName=baidu?"百度":"必应";
     url=(baidu?"https://www.baidu.com/s?wd=":"https://www.bing.com/search?q=")+Uri.EscapeDataString(term);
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
     try{return new WebSearch(rest,follow,match.Groups["provider"].Value=="百度",revised,output);}
     catch(UriFormatException){return null;}
     catch(ArgumentException){return null;}
   }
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
 static SearchPageState SearchPageTitle(Shared prior,Shared window,string term,string provider=null){
   const string browser=@"(?: - (?:Google Chrome|Microsoft Edge|Mozilla Firefox|Brave|Opera|Vivaldi))?\z";
   const string loading=@"\A(?:新标签页|新建标签页|空白页|正在加载|加载中|New Tab|Loading|about:blank)(?:…|\.\.\.)?"+browser;
   const string results=@"(?:(?<baidu>_百度搜索)| - (?<engine>(?:必应搜索|搜索|Search)(?: - (?:Microsoft )?Bing)?|(?:Microsoft )?Bing))"+browser;
   const RegexOptions flags=RegexOptions.CultureInvariant|RegexOptions.IgnoreCase;
   if(window==null||String.IsNullOrWhiteSpace(window.name)||String.IsNullOrWhiteSpace(term)||
      window.handle==IntPtr.Zero||window.process<=0||
      prior!=null&&(prior.handle!=window.handle||prior.process!=window.process))
     return SearchPageState.Reject;
   var suffix=Regex.Match(window.name,results,flags);
   // A stale tab can contain the exact same term on another engine.
   // Generic “Search” captions alone do not identify a provider.
   if(provider=="必应"&&suffix.Groups["baidu"].Success||
      provider=="百度"&&Regex.IsMatch(suffix.Groups["engine"].Value,@"必应|Bing",flags))
     return SearchPageState.Reject;
   bool exact=suffix.Success&&String.Equals(window.name.Substring(0,suffix.Index),term,StringComparison.OrdinalIgnoreCase);
   if(prior!=null&&!SameWindow(prior,window)){
     // Retire the placeholder only for the requested result on the same
     // window. Any change to an actual reviewed page remains terminal.
     return exact&&Regex.IsMatch(prior.name??"",loading,flags)?SearchPageState.ReviewAgain:SearchPageState.Reject;
   }
   if(Regex.IsMatch(window.name,loading,flags))return SearchPageState.Waiting;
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
   internal readonly DraftDelivery delivery;
   internal readonly string prompt;
   internal DateTime until=DateTime.UtcNow.AddSeconds(60);
   internal readonly int shown=Environment.TickCount;
   internal SearchApproval(WebSearch plan,SearchApproval previous=null){
     search=plan;
     settings=previous==null?new ReadSettings():previous.settings;
     if(previous!=null){
       until=previous.until;shown=previous.shown;delivery=previous.delivery;origin=previous.origin;
     }else{
       origin=listener==null?null:listener.LatestWindow;
       if(plan.transfer!=null)delivery=new DraftDelivery(plan.transfer);
     }
     prompt=(plan.corrected?"已更新搜索词，请核对。\n":"")+"默认浏览器将把以下搜索词发给"+plan.providerName+"，可能留下浏览记录。请勿发送隐私信息。"+
       (plan.question.Length>0?"\n搜索后另行确认查看页面 · "+plan.question:"")+
       (delivery==null?"":"\n"+delivery.Description)+"\n搜索词「"+plan.query+"」";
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
 static void PreviewSearch(int token,WebSearch query,SearchApproval previous=null){
   SearchApproval approval;
   try{approval=new SearchApproval(query,previous);}
   catch(Exception){End("请先打开唯一的草稿目标窗口，并核对窗口名。未发送搜索词");return;}
   reviewingSearch=approval;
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
     if(launchPage==null||launchQuestion!=task||appHost==null||steps.Count!=0||draft!=null||
        input.Text.Length!=0||!DraftQuery.ReadOnly(task)){
       End("查看请求已改变，未继续");return;
     }
     if(!LaunchPageCurrent())return;
     var snapshot=prior??new Observation();
     if(!SameWindow(launchPage,snapshot.Source())){End("页面已改变，请核对后重新指定");return;}
     var read=new PageRead(browserHost.inputStamp());
     answerOnly=true;pausedView=snapshot;status.Text="正在查看已确认的页面…";
     appHost.arm(0);
     var work=appHost.inspect(target,pid,launchMode);
     if(!await ProviderReady(work,9000)){
       if(seq==token)End("应用没有响应，请稍后再试");
       return;
     }
     var page=await work;
     if(seq!=token||!busy||paused)return;
     if(!read.Valid()||!snapshot.Current()||launchQuestion!=task){
       End("页面或输入已改变，未发送页面");return;
     }
     pausedView=null;view=page;
     await SendObservation(token,snapshot,read);
   }catch(Exception){if(token==seq)End("无法读取内容，请核对当前页面");}
 }
}
