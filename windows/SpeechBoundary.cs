using System;
using System.Text.RegularExpressions;

partial class Dive {
 // Decoder boundaries can occur in the middle of a request. Keep only
 // the type of the preceding request and an explicit provider, never its
 // query, dictation or audio. This object belongs to one WireVoice call.
 sealed class SpeechBoundary {
   readonly Offline engine;
   readonly Func<int> ticks;
   readonly object sync=new object();
   const uint onsetMs=1500;
   const uint maxReviewMs=8000;
   sealed class Part {
     internal int stamp,generation,request,epoch,choices,endedAt,firstEnd,changes;
     internal object preview;
     internal AppRequest application;
     internal LaunchWait launch;
     internal DraftReview draft;
     internal string draftEdit;
     internal string cells;
     internal bool cellConflict;
     internal bool writeMarker;
     internal int writeInput;
     internal string questionEdit;
     internal bool changing;
     internal bool ended,protectedWords,incomplete,negative,ambiguous,fragment,uncertain;
     internal bool vetoPrefix,shortPrefix,blockedTail,ownVeto,unclearRepair,possibleWant;
     internal bool stopTail,stopConflict;
     internal int vetoEnd;
     internal SpeechWindow origin;
     internal string provider;
     internal int appChanges;
     internal string appTarget;
     internal bool appConflict;
     internal SearchProgress searchProgress;
   }
   Part current,prior;
   internal SpeechBoundary(Offline engine,Func<int> ticks){this.engine=engine;this.ticks=ticks;}
   // Queued natural finals leave the decoder stream intact. A reset
   // changes its generation, but a manual interruption must sever it.
   internal bool FlushUncertain(int stamp){
     lock(sync){
       bool retained;
       if(!engine.CloseUncertain(stamp,out retained))return false;
       if(!retained&&current!=null&&current.stamp==stamp)current.generation=unchecked(current.generation+1);
       return true;
     }
   }
   bool Begin(int stamp,int now){
     int generation;int? captured;
     if(!engine.CurrentTranscript(stamp)||!engine.TrySegmentOwner(stamp,out generation,out captured))return false;
     if(current!=null&&current.stamp==stamp&&current.generation==generation)return true;
     prior=current!=null&&current.ended&&current.protectedWords&&current.generation==generation&&
       unchecked((uint)(now-current.endedAt))<=onsetMs?current:null;
     var approval=reviewingSearch;
     current=new Part{stamp=stamp,generation=generation,request=captured??requestGeneration,choices=ChoiceRevision,
       preview=approval==null?null:approval.key,
       application=reviewingApp,launch=waitingLaunch,draft=ActiveWriteReview,writeInput=engine.InputAt(stamp),
       epoch=engine.BacklogEpoch,origin=engine.OnsetWindow??engine.LatestWindow};
     if(prior!=null&&prior.stopTail&&(prior.request!=current.request||
        unchecked((uint)(now-prior.firstEnd))>maxReviewMs))prior=null;
     // A decoder can emit several short finals between a standalone
     // negative and its object. Carry no words across this gap. Anchor
     // the cap to the first veto, even when a later final is empty.
     if(prior!=null&&prior.blockedTail&&prior.request==current.request&&
        unchecked((uint)(now-prior.vetoEnd))<=maxReviewMs){
       current.blockedTail=current.protectedWords=true;
       current.vetoEnd=prior.vetoEnd;
     }
     return true;
   }
   internal void Started(int stamp){lock(sync)Begin(stamp,ticks());}
   // A conflicting stop endpoint produces no final transcript. Close the
   // segment on the decoder thread so a queued trailing action cannot
   // become an independent command before the UI sees the rejection.
   internal void RejectedStop(int stamp){
     lock(sync){
       int now=ticks();
       if(!Begin(stamp,now)||current.request!=requestGeneration)return;
       if(!current.ended){
         current.firstEnd=current.endedAt=now;
         current.ended=true;
       }
       current.stopTail=current.protectedWords=current.ambiguous=true;
     }
   }
   // A second onset need not mean a new decoder segment. Keep the request
   // that owned the first onset (or first partial if onset was missed).
   internal bool Replaced(int stamp,int request){
     lock(sync){
       if(current!=null&&current.stamp==stamp)return current.request!=request;
       // Delay and conflict callbacks can precede the first transcript.
       int generation;int? captured;
       return engine.TrySegmentOwner(stamp,out generation,out captured)&&captured.HasValue&&captured.Value!=request;
     }
   }

   const string veto=@"^(?:"+negativePrefix+@"|服药|五给我|我要|我想要)";
   static bool HasVeto(string body){
     return body.Length!=0&&"不别禁五千服我".IndexOf(body[0])>=0&&Regex.IsMatch(body,veto);
   }
   const string vetoHead=@"(?:"+negativePrefix+@"|服药|五给我)(?:[ ，,。]*(?:再|帮我|给我|为我))*";
   internal static bool StandaloneVeto(string body){
     return body.Length!=0&&"不别禁五千服".IndexOf(body[0])>=0&&
       Regex.IsMatch(body,@"\A"+vetoHead+@"[ ，,。！!]*\z");
   }
   // A decoder may emit 不要打… and jump straight to 打开设置, without
   // ever emitting 不要 alone. Recognize only a command head or a local
   // navigation correction. Never look inside dictation, queries or quotes.
   static bool VetoFragment(string body){
     if(body.Length==0||"不别禁五千服说算打进选向嗯啊呃".IndexOf(body[0])<0||body.IndexOfAny(controlLetters)<0)return false;
     // A hesitation can be joined to the first negative after noise.
     // Strip only known fillers for this veto check, never for execution.
     if("嗯啊呃".IndexOf(body[0])>=0){
       body=SpeechRequestBody(Regex.Replace(body,@"\A(?:[嗯啊呃][，,。]*){1,2}",""));
       if(Regex.IsMatch(body,negativeAction))return true;
     }
     var tail=NavigationControlTail(body);
     if(tail!=null){
       if(Regex.IsMatch(tail,negativeAction+"|"+uncertainVeto)||WebSearch.Veto(tail))return true;
       body=tail;
     }
     return Regex.IsMatch(body,@"\A"+
       vetoHead+@"(?:[，,。]*(?:[打启开进选聚勾取按切转返回滚向往上下左右翻展折收点单双右删发提拖复粘撤保确执输键填写听录追搜查改换关静操继接付支购分清注退重运安允授同]"+
       @"|取消勾?|恢复任?|接着|[向往][上下左右]|[上下]一|搜一))?[，,。！!]*\z");
   }
   // The decoder can rescore an entire chain as just its final action.
   // Remember only the veto flag, never promote a suffix to a command.
   static readonly char[] vetoLetters="不别禁五服".ToCharArray();
   static readonly char[] clauseStarts="然接之并，,。！？!?".ToCharArray();
   static bool ChainedVeto(string body){
     if(body.Length<3||body.IndexOfAny(vetoLetters)<0||body.IndexOfAny(clauseStarts)<0)return false;
     var outside=OutsideSpeechQuotes(body);
     if(outside.Length==0||outside.IndexOfAny(vetoLetters)<0)return false;
     var parts=Regex.Split(outside,navigationBreaks);
     for(int i=1;i<parts.Length;i++){
       if(parts[i].IndexOfAny(vetoLetters)<0)continue;
       string head=SpeechRequestBody(parts[i]);
       if(VetoFragment(head)||Regex.IsMatch(head,negativeAction+"|"+uncertainVeto)||WebSearch.Veto(head))
         return true;
     }
     return false;
   }
   const string lead=@"^(?:(?:你|嗯|啊|既|那|我|就|请|先|再|帮我)[，,。 ]*){0,3}(?:然后|之后|接着(?!来)|并且|再帮我|不对|算了|说错了|改成|换成|改为|部队(?:改成|换成|改为))";
   static bool HasConnector(ref SpeechInput parsed){
     // 再帮我 can itself be the link. 麻烦您 can precede a different
     // link. Check both before and after stripping forms of address.
     string compact=parsed.Compact;
     return Regex.IsMatch(compact,lead)||compact.Length!=parsed.GuardBody.Length&&Regex.IsMatch(parsed.GuardBody,lead);
   }
   const string effect=@"^(?:"+actionVerbs+@"|付款|支付|转账|购买|下单|发布|分享|清空|清除|注销|退出|关机|重启|运行|安装|上传|下载|允许|授权|同意|关闭|继续|恢复任务)";
   // Validate each spoken replacement, even if it is discarded by a
   // subsequent correction. Only a plain query can reach the next preview.
   const string editPrefix=@"\A(?:既|嗯|啊)?";
   internal static bool UnsafeChange(string term){
     var body=SpeechRequestBody(term.Replace(" ",""));
     return Regex.IsMatch(body,effect+"|"+veto+"|"+lead+"|^("+navigationVerbs+"|"+writingVerbs+"|"+searchVerbs+
       @"|执行|切换|退出|其他|其它|这个|那个|别的|另一个|取消|暂停|静音|关麦|停止)")||
       SensitiveField(term)||HasLocalFiles(term)||WebSearch.Intent(term)||WebSearch.Possible(term)||
       EndpointInterrupt(body)||IsResume(body)||SpokenControl(term)!="";
   }
   internal static bool EditIntent(string text){
     return !String.IsNullOrEmpty(text)&&Regex.IsMatch(text,editPrefix+@"(?:不对|说错了|(?:再[ ，,。]*)?"+WebSearch.changeVerb+")");
   }
   internal static string ChangeQuestion(string text){
     if(!EditIntent(text)||text.Length>256||text.IndexOfAny(windowQuotes)>=0)return null;
     var prefix=Regex.Match(text,editPrefix+@"(?:(?:不对|说错了)[ ，,。]*(?:(?:再[ ，,。]*)?"+WebSearch.changeVerb+@")?|(?:再[ ，,。]*)?"+WebSearch.changeVerb+@")[ ，,。]*");
     if(!prefix.Success)return null;
     var parts=Regex.Split(text.Substring(prefix.Length),@"[ ，,。]*"+WebSearch.revision);
     if(parts.Length>4)return null;
     string question=null;
     foreach(string part in parts){
       question=part.Trim().TrimEnd('。','！','!');
       if(!AppQuery.Question(question))return null;
     }
     return question;
   }
   internal static string ChangeTerm(string text,bool explicitPreview){
     if(String.IsNullOrEmpty(text)||text.Length>192||!EditIntent(text))return null;
     var marker=Regex.Match(text,editPrefix+"(?:"+WebSearch.revision+(explicitPreview?"|"+WebSearch.changeVerb+@"[ ，,。]*":"")+")");
     if(!marker.Success)return null;
     var terms=Regex.Split(text.Substring(marker.Length),@"[，,。 ]*"+WebSearch.revision);
     string last=null;
     foreach(var raw in terms){
       string term=raw.Trim().TrimEnd('。','！').TrimEnd();
       if(!Regex.IsMatch(term,@"\A[\u4e00-\u9fffA-Za-z0-9][\u4e00-\u9fffA-Za-z0-9 +#]{1,47}\z"))return null;
       if(UnsafeChange(term))return null;
       var plan=WebSearch.Parse("用浏览器搜索"+term);
       if(plan==null||plan.corrected||plan.question.Length!=0||plan.query!=term)return null;
       last=term;
     }
     return last;
   }
   internal bool MatchesPreview(int stamp,SearchApproval approval){
     lock(sync)return approval!=null&&current!=null&&current.stamp==stamp&&current.preview==approval.key;
   }
   internal bool MatchesApplication(int stamp,AppRequest approval){
     lock(sync)return approval!=null&&current!=null&&current.stamp==stamp&&current.application==approval;
   }
   internal bool MatchesLaunch(int stamp,LaunchWait wait){
     lock(sync)return wait!=null&&current!=null&&current.stamp==stamp&&current.launch==wait;
   }
   internal bool MatchesDraft(int stamp,DraftReview review){
     lock(sync)return review!=null&&current!=null&&current.stamp==stamp&&current.draft==review;
   }
   internal enum Decision {Pass,Wait,Reject,Ignore,UpdatePreview,UpdateApplication,UpdateQuestion,UpdateDraft}
   // Store only completed coordinates in spoken order. A row is fixed
   // at 行, a column at 列. Until then e.g. 2 may still grow into 23.
   // The canonical spelling is for comparison only, never for dispatch.
   const string spokenNumber=@"[0-9０-９一二三四五六七八九十两]{1,7}";
   const string spokenRow=@"第 *"+spokenNumber+@" *行";
   const string spokenColumn=@"第 *"+spokenNumber+@" *列";
   const string spokenCell=@"(?<address>"+spokenRow+@"(?<column> *"+spokenColumn+@")?)"+
     @"(?<start>(?<=列)[ ，,。]*(?:开 *始(?:[ ，,。]*[向往](?: *[上下左右])?)?|[向往] *[上下左右]))?"+
     @"|(?<same>同 *(?:一 *)?[行列])(?: *的)?|(?<columnOnly>"+spokenColumn+@")";
   static string CellSequence(string text,out string spelling){
     spelling=text;
     if(String.IsNullOrEmpty(text)||text.Length>2000||text.IndexOf('第')<0||text.IndexOf('行')<0)return "";
     var compact=text.Replace(" ","");
     var body=SpeechRequestBody(compact);
     if(SpeechLiteral(body)!=LiteralMode.None||WebSearch.Intent(compact)||
        !body.StartsWith("第",StringComparison.Ordinal)&&!DraftQuery.ChangeIntent(compact)&&
        !Regex.IsMatch(OutsideSpeechQuotes(compact),PutVerb+"|写到|写进|从第"+spokenNumber+"行"))return "";
     return ParseCellSequence(text,out spelling);
   }
   // Keep the capturing replacement delegate out of every ordinary
   // non-table transcript, including long streams of short partials.
   static string ParseCellSequence(string text,out string spelling){
     var key=new System.Text.StringBuilder();
     bool sameColumn=false,range=false;
     spelling=Regex.Replace(text,spokenCell,m=>{
       // Relative cells are meaningful only after the first address.
       // Preserve the spoken axis, not a guess about a focused cell.
       if(m.Groups["same"].Success){
         if(key.Length==0)return m.Value;
         int before=m.Index-1;
         while(before>=0&&text[before]==' ')before--;
         if(before<0||"和与及、行列".IndexOf(text[before])<0)return m.Value;
         var axis=m.Groups["same"].Value.Replace(" ","").Replace("一","");
         sameColumn=axis=="同列"&&"和与及、".IndexOf(text[before])>=0;
         key.Append(axis).Append(';');
         return axis;
       }
       if(m.Groups["columnOnly"].Success){
         if(key.Length==0)return m.Value;
         var column=TableQuery.Parse("第1行"+m.Value.Replace(" ",""));
         if(column==null)return m.Value;
         var name=column.Label.Substring(column.Label.IndexOf('行')+1);
         key.Append(name);
         sameColumn=false;
         return name;
       }
       bool complete=m.Groups["column"].Success;
       var cell=TableQuery.Parse(m.Groups["address"].Value.Replace(" ","")+(complete?"":"第1列"));
       if(cell==null)return m.Value;
       string label=complete?cell.Label:cell.Label.Substring(0,cell.Label.IndexOf('行')+1);
       key.Append(label);
       // 同列第4行 is complete, whereas 第4行 can still grow a column.
       if(!complete&&sameColumn)key.Append(';');
       sameColumn=false;
       // Bare 开始 may grow a direction. Once heard, never let 向右
       // silently revert to the parser's implicit downward range.
       string start=m.Groups["start"].Value.Replace(" ","").Replace("，","").Replace(",","").Replace("。","");
       range|=start.Length!=0;
       key.Append(start);
       return label+start;
     });
     // A rescored range must not revive an abandoned direction. Never
     // extract an executable replacement from a correction suffix.
     if(range&&Regex.IsMatch(OutsideSpeechQuotes(text).Replace(" ",""),
        @"列[，,。]*(?:开始[，,。]*)?[向往][上下左右][，,。]*(?:不对|说错了|算了|再?"+WebSearch.changeVerb+")"))
       key.Append('!');
     return key.ToString();
   }
   static bool GrowingEdit(string previous,string text,string spelling){
     if(previous==null||text.StartsWith(previous,StringComparison.OrdinalIgnoreCase))return true;
     string priorSpelling;
     return CellSequence(previous,out priorSpelling).Length!=0&&
       spelling.StartsWith(priorSpelling,StringComparison.OrdinalIgnoreCase);
   }
   internal Decision Observe(string text,bool final,int stamp,bool interrupt,out string suggestion,bool uncertain=false){
     var parsed=new SpeechInput(text);
     return ObserveInput(ref parsed,final,stamp,interrupt,out suggestion,uncertain);
   }
   internal Decision ObserveInput(ref SpeechInput parsed,bool final,int stamp,bool interrupt,out string suggestion,
      bool uncertain=false,SpeechControl controlSyntax=default(SpeechControl)){
     string text=parsed.text;
     suggestion=null;
     lock(sync){
       int now=ticks();
       if(!Begin(stamp,now))return Decision.Ignore;
       // Ignore late text before it can seed a continuation on the new
       // request. A live stop or pause must still reach the control gate.
       if(!interrupt&&current.request!=requestGeneration)return Decision.Ignore;
       if(final){
         if(!current.ended)current.firstEnd=now;
         current.ended=true;current.endedAt=now;current.uncertain|=uncertain;
       }
       string body=parsed.Body;
       // Compact spaces for classification only. Keep the original text
       // for literal handling, captions and any subsequent review.
       string vetoBody=parsed.GuardBody;
       // Noise can change 不要 to 我要, then erase the entire prefix
       // before a complete verb arrives. Guard the disappearing prefix,
       // not a retained first-person question or an embedded literal.
       if(current.possibleWant||!final&&vetoBody.Contains("我要")){
         string head=NavigationControlTail(vetoBody)??vetoBody;
         bool retained=head.StartsWith("我要",StringComparison.Ordinal);
         if(current.possibleWant&&!retained&&vetoBody.Length>0)current.vetoPrefix=true;
         if(!final&&retained&&!current.possibleWant&&head.Length<=16&&
            VetoFragment("不要"+head.Substring(2))){
           current.possibleWant=true;
           current.shortPrefix=true;
         }
       }
       if(!current.vetoPrefix)current.vetoPrefix=VetoFragment(vetoBody)||ChainedVeto(vetoBody);
       // A partial 不 can still become 不对. Only guard a detached
       // fragment or an empty final, never a completed correction.
       bool shortWord=body.Length>0&&(body[0]=='不'||body[0]=='我')&&
         Regex.IsMatch(body,@"\A(?:不|我要)[ ，,。！!]*\z");
       current.shortPrefix|=shortWord;
       // Only a new veto can replace the inherited deadline.
       // An empty rescore can also erase part of the verb ("不要打…").
       // Preserve the negative classification, never the discarded words.
       if(final&&!current.ownVeto&&(shortWord||(current.shortPrefix||current.negative)&&body.Length==0||
          current.vetoPrefix&&(!interrupt||!HasVeto(vetoBody)))){
         current.ownVeto=true;
         current.blockedTail=current.protectedWords=true;
         current.vetoEnd=now;
       }
       if(interrupt){
         // A prompt stop endpoint may leave a trailing connector or
         // effect in the next segment. It must not revive the old task.
         if(!current.stopTail&&(ExactStop(text)||controlSyntax.For(text)=="stop"))
           current.stopTail=current.protectedWords=true;
         if(HasVeto(vetoBody))
           current.vetoPrefix=current.negative=current.protectedWords=true;
         current.ambiguous=true;
         return Decision.Pass;
       }
       var approval=reviewingSearch;
       if(current.preview!=null&&(approval==null||current.preview!=approval.key))return Decision.Ignore;
       if(current.draft!=null&&current.draft!=ActiveWriteReview)return Decision.Ignore;
       // An empty decoder final between “停止” and “提交” must not
       // separate the trailing action from its stop. Keep only the stop
       // classification and its original deadline, never the utterance.
       if(prior!=null&&prior.stopTail){
         current.stopConflict|=HasConnector(ref parsed)||Regex.IsMatch(vetoBody,effect)||IsResume(vetoBody);
         if(final&&(current.stopConflict||String.IsNullOrWhiteSpace(text))){
           current.stopTail=current.protectedWords=current.ambiguous=true;
           current.firstEnd=prior.firstEnd;
           current.negative|=prior.negative;
           current.incomplete=prior.incomplete||Regex.IsMatch(vetoBody,@"(?:然后|接着|之后|并且|再帮我|不对|改成|改为|换成)[，,。]*$");
         }
       }
       // An unknown opening might be lost dictation or a veto. The first
       // partial must still reach the correction gate to stop the old task.
       // A later clean rescore cannot turn that same utterance into consent.
       bool lostRepair=current.unclearRepair||final&&!uncertain&&NoisyHomeRepair(vetoBody);
       if(!String.IsNullOrEmpty(text)&&(text.IndexOf('改')>=0||text.IndexOf('换')>=0)&&(AmbiguousRepairPrefix(text)||
          text.Contains("补电")&&RetryNavigation(text)!=null)){
         if(!final)current.unclearRepair=true;
         if(uncertain)lostRepair=false; // Preserve the existing repeat-only prompt.
       }
       // A detached "输入", search, ordinal or preview edit cannot give
       // permission after "不要". Real interrupts above always win.
       if(current.blockedTail||current.vetoPrefix||lostRepair||current.stopConflict){
         if(approval!=null&&current.preview==approval.key)approval.changing=true;
         if(current.application!=null&&current.application==reviewingApp)current.application.changing=true;
         if(current.launch!=null&&current.launch==waitingLaunch)current.launch.changing=true;
         if(current.draft!=null)current.draft.changing=true;
         return final?Decision.Reject:Decision.Wait;
       }
       // Only a standalone correction verb can bridge one natural decoder
       // boundary. Never retain a partial destination, answer or field name.
       bool tail=current.draft!=null&&current.draft.awaitingTail;
       if(tail){
         current.protectedWords=true;
         if(prior==null||!prior.writeMarker||prior.draft!=current.draft||prior.request!=current.request||
            prior.origin!=current.origin||prior.epoch!=current.epoch||prior.choices!=current.choices||
            prior.writeInput!=current.writeInput||current.writeInput!=inputChanges||
            unchecked((uint)(now-prior.firstEnd))>maxReviewMs||current.draft.TailExpired(Environment.TickCount)||
            engine.CatchingUp||current.origin!=engine.LatestWindow||text==null||text.Length>254)
           current.ambiguous=true;
         if(!String.IsNullOrEmpty(text))text="改成"+text;
       }
       // The edit already owns this exact partial. Reuse only its syntax,
       // not a decision: a final, timeout, stop, stale input, window change
       // or different approval must still be evaluated on every delivery.
       bool repeatedEdit=!String.IsNullOrEmpty(current.draftEdit)&&current.draftEdit==text;
       string spelling=text;
       if(!repeatedEdit){
         string cells=CellSequence(text,out spelling);
         if(current.cells!=null&&!cells.StartsWith(current.cells,StringComparison.Ordinal))
           current.cellConflict=true;
         if(cells.Length!=0){
           current.cells=cells;
           if(TableQuery.SplitNumber(text))current.cellConflict=true;
         }
       }
       if(final&&current.cells!=null&&"行向往!".IndexOf(current.cells[current.cells.Length-1])>=0)current.cellConflict=true;
       bool startsEdit=current.draft!=null&&(repeatedEdit||DraftQuery.StartingChange(text));
       if(current.draft!=null&&(tail||current.draftEdit!=null||startsEdit)){
         current.draft.changing=true;
         current.protectedWords=true;
         if(current.cellConflict||!startsEdit||!repeatedEdit&&!GrowingEdit(current.draftEdit,text,spelling))
           current.ambiguous=true;
         current.draftEdit=text!=null&&text.Length<=256?text:"";
         if(!final)return Decision.Wait;
         if(!current.uncertain&&!current.ambiguous&&!engine.CatchingUp&&current.origin==engine.LatestWindow&&
            current.writeInput==inputChanges&&current.choices==ChoiceRevision&&current.epoch==engine.BacklogEpoch&&DraftQuery.ChangeIntent(text)){
           if(!tail&&prior==null&&Regex.IsMatch(text,@"\A(?:这一?处[ ，,]*)?(?:(?:不对|说错了)[ ，,]*)?再?"+WebSearch.changeVerb+@"[ ，,。]*\z")){
             current.writeMarker=true;
             current.draftEdit=null;
             current.draft.markerAt=Environment.TickCount;
             current.draft.awaitingTail=true;
             return Decision.Wait;
           }
           suggestion=text;
         }
         return Decision.UpdateDraft;
       }
       if(current.cellConflict)return final?Decision.Reject:Decision.Wait;
       if(current.preview!=null||prior!=null&&prior.provider!=null){
         bool edit=EditIntent(text)||!final&&(text=="改"||text=="换"||text=="说错"||text=="再改"||text=="再换");
         if(edit||current.searchProgress!=null){
           if(approval!=null&&current.preview==approval.key)approval.changing=true;
           if(current.searchProgress==null)current.searchProgress=new SearchProgress();
           current.changing=current.protectedWords=true;
           if(!current.searchProgress.Observe(text,!final&&current.preview==null)||final&&!edit){
             current.ambiguous=current.fragment=true;
             if(final)return Decision.Reject;
           }
         }
       }
       if(current.application!=null&&current.application!=reviewingApp)return Decision.Ignore;
       if(current.launch!=null){
         if(current.launch!=waitingLaunch)return Decision.Ignore;
         bool startingEdit=!final&&(text=="改"||text=="换"||text=="不对"||text=="说错");
         if(startingEdit||EditIntent(text)||current.questionEdit!=null){
           current.launch.changing=true;
           current.protectedWords=true;
           if(!startingEdit&&!EditIntent(text)||text.Length>256||current.questionEdit!=null&&
              !text.StartsWith(current.questionEdit,StringComparison.OrdinalIgnoreCase))
             current.ambiguous=true;
           current.questionEdit=text!=null&&text.Length<=256?text:"";
           if(!final)return Decision.Wait;
           if(uncertain||current.ambiguous||engine.CatchingUp||engine.LatestWindow!=current.origin||
              current.choices!=ChoiceRevision||current.epoch!=engine.BacklogEpoch)return Decision.Reject;
           suggestion=ChangeQuestion(text);
           return suggestion==null?Decision.Reject:Decision.UpdateQuestion;
         }
       }
       if(String.IsNullOrEmpty(text))return Decision.Pass;
       // Check this on the producer, before a final can overtake a partial
       // on the dispatcher. A longer name may grow, but a different app
       // needs another explicit correction in the same utterance.
       int changesHeard;
       bool editApp=current.application!=null&&EditIntent(text);
       // A quiet correction can produce a partial without a capture onset.
       // Revoke the old button before posting any dispatcher callback.
       if(editApp)current.application.changing=true;
       string app=editApp?current.application.query.Edit(text,out changesHeard):parsed.Application(out changesHeard);
       if(changesHeard>current.appChanges){
         current.appTarget=null;current.appChanges=changesHeard;
       }
       if(current.appChanges!=0){
         var heard=AppQuery.Progress(text);
         if(changesHeard<current.appChanges||current.appTarget!=null&&
            !heard.StartsWith(current.appTarget,StringComparison.OrdinalIgnoreCase))
           current.appConflict=true;
         if(heard.Length!=0)current.appTarget=heard;
         if(final&&(current.appConflict||String.IsNullOrEmpty(app))){
           current.protectedWords=current.incomplete=true;
           return Decision.Reject;
         }
       }
       bool literal=parsed.Literal!=LiteralMode.None;
       bool more;
       var provider=parsed.Provider(out more);
       // WebSpeech checks the provider and correction count together for
       // full searches. Here we also have to cover detached edits.
       if(provider==null&&(current.preview!=null||prior!=null&&prior.provider!=null)){
         int changes=parsed.Revisions;
         if(Regex.IsMatch(text,editPrefix+WebSearch.changeVerb))changes++;
         if(final&&current.changes>changes){
           current.ambiguous=current.protectedWords=true;
           return Decision.Reject;
         }
         current.changes=Math.Max(current.changes,changes);
       }
       bool negative=HasVeto(vetoBody);
       current.negative|=negative;
       current.protectedWords|=literal||negative||provider!=null;
       // The launch veto conservatively matches even a single 不. While
       // checking a correction for manual editing, allow it to grow into
       // 不对. A prior 不要, 不许 or other veto remains sticky.
       bool correctionPrefix=(prior!=null||current.preview!=null||current.application!=null||current.launch!=null)&&(body=="不"||body.StartsWith("不对",StringComparison.Ordinal));
       current.ambiguous|=literal||negative||more||!correctionPrefix&&parsed.LaunchConflict||
         parsed.Possible||provider!=null&&parsed.Revisions>0||
         engine.CatchingUp||engine.LatestWindow!=current.origin;
       if(provider!=null&&provider.Length>0){
         if(current.provider!=null&&current.provider!=provider)current.ambiguous=true;
         current.provider=provider;
       }
       if(final){
         current.incomplete=Regex.IsMatch(parsed.Compact,@"(?:然后|接着|再帮我|并且|不对|改成|改为|换成|搜索|搜一下|输入|填写|听写|追加|不要|不许|禁止|别)$")||
           literal&&Regex.IsMatch(vetoBody,"^(?:"+writingVerbs+"|"+searchVerbs+")$");
         current.protectedWords|=current.incomplete;
         if(current.provider!=null&&provider!=current.provider)current.ambiguous=true;
       }
       if(current.application!=null){
         current.changing|=editApp;
         if(!final)return Decision.Wait;
         if(current.changing){
           current.protectedWords=true;
           if(!editApp||String.IsNullOrEmpty(app)||uncertain||current.ambiguous||current.choices!=ChoiceRevision||
              current.epoch!=engine.BacklogEpoch)return Decision.Reject;
           suggestion=app;
           return Decision.UpdateApplication;
         }
       }
       if(current.preview!=null){
         current.changing|=EditIntent(text);
         if(!current.changing&&Regex.IsMatch(text,lead))current.fragment=true;
         if(!final)return Decision.Wait;
         if(current.fragment)return Decision.Reject;
         if(current.changing){
           current.protectedWords=true;
           if(!uncertain&&!current.ambiguous&&current.choices==ChoiceRevision&&current.epoch==engine.BacklogEpoch){
             suggestion=ChangeTerm(text,true);
             if(suggestion!=null)return Decision.UpdatePreview;
           }
           return Decision.Reject;
         }
         // Resuming a paused preview may display it again. It must not
         // be confused with permission to send the query.
         if(IsResume(text)&&!uncertain&&!current.ambiguous)return Decision.Pass;
       }
       if(prior==null)return Decision.Pass;
       // Never classify a quoted mention or an explicitly new dictation
       // as a link. Remember a connector even when it vanishes on rescore.
       bool fresh=literal||provider!=null;
       // Check connectors before removing polite prefixes (再帮我 is
       // itself a connector). A detached 接着来 can also resume a task.
       if(prior.negative&&provider!=null||!fresh&&(HasConnector(ref parsed)||Regex.IsMatch(vetoBody,effect)||
           final&&prior.incomplete||(prior.negative||prior.uncertain&&!prior.stopTail)&&
           (IsResume(vetoBody)||Regex.IsMatch(vetoBody,"^"+navigationVerbs))))
         current.fragment=true;
       if(!final)return Decision.Wait;
       if(!current.fragment)return Decision.Pass;
       current.protectedWords=true;
       current.firstEnd=prior.firstEnd;
       if(current.provider==null&&!current.ambiguous&&!prior.negative&&!prior.ambiguous&&prior.provider!=null&&prior.origin==current.origin&&
          prior.request==requestGeneration&&prior.choices==ChoiceRevision&&prior.epoch==engine.BacklogEpoch&&
          unchecked((uint)(now-prior.firstEnd))<=maxReviewMs){
         var term=ChangeTerm(text,false);
         if(term!=null){
           current.provider=prior.provider;
           suggestion="用"+prior.provider+"搜索"+term;
         }
       }
       if(suggestion==null){current.ambiguous=true;current.provider=null;}
       return Decision.Reject;
     }
   }
 }
}
