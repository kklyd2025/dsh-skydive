using System;
using System.Linq;
using System.Text.RegularExpressions;

partial class Dive {
 // The destination comes only from a complete user clause. Neither an
 // answer nor text read from a window goes back through this parser.
 sealed class DraftQuery {
   internal enum Recall {Latest,Older,Both}
   internal Recall recall;
   internal string Caption{get{return recall==Recall.Both?"最近两条回答（按时间顺序）":recall==Recall.Older?"倒数第二条回答":"上次回答";}}
   internal string question,window,field;
   internal string letterWindow;
   internal bool letter;
   internal TableQuery table;
   internal TableQuery[] cells;
   internal string[] sources;
   internal DraftQuery ForCell(int index){
     if(cells==null||sources==null||sources.Length!=cells.Length||index<0||index>=cells.Length||cells[index]==null)
       throw new ArgumentOutOfRangeException("index");
     var next=(DraftQuery)MemberwiseClone();
     next.table=cells[index];next.field=next.table.Label;
     return next;
   }
   internal TextEdit edit;
   internal bool previous,append,newLine;
   internal ReturnTo relative;
   internal static bool NeedsTrail(string text){
     if(String.IsNullOrEmpty(text)||text.Length>2000||
        !Regex.IsMatch(text.Replace(" ",""),put+returnLabel))return false;
     var parsed=Parse(text);
     return parsed!=null&&parsed.relative!=ReturnTo.None;
   }
   const string put=@"(?:另起一行追加到|追加到|写入|写到|写进|填入|填到|填写到|放到|复制到|粘贴到|贴到)";
   const string result=@"(?:摘要|总结|结果|翻译结果|提取结果|译文|要点|整理结果|它|这份总结|这份摘要|这个结果)";
   const string reply=@"你?(?:(?<older>上上条|上上一条|倒数第[二2]条|倒数第[二2]份)|(?<both>(?:刚才|最近|前面)(?:的)?[两二2](?:条|份|个))|刚才|刚刚|上次|上一个|上一条|前面)(?:你)?的?(?:回答|回复|答案|总结|结果|摘要|译文)";
   const string request=@"^(?:请(?:你)?|麻烦你?)?(?:帮我)?(?:先)?";
   static string WithoutPlace(string text){
     return Regex.Replace(text??"",@"\A这(?:一)?处[ ，,]*","");
   }
   // Speech often inserts spaces between verbs. Preserve literal spaces in
   // named windows and fields, including during a correction or answer recall.
   static string CompactCommand(string text){
     if(text.IndexOf(' ')<0)return text;
     return Regex.Replace(text,@"“[^”]*”|「[^」]*」|『[^』]*』|‘[^’]*’|""[^""]*""| +",
       m=>m.Value[0]==' '?"":m.Value);
   }
   internal static bool ChangeIntent(string text){
     return SpeechBoundary.EditIntent(WithoutPlace(text));
   }
   internal static bool TypingChange(string text){
     return text=="这"||text=="这一"||StartingChange(text);
   }
   internal static bool StartingChange(string text){
     if(String.IsNullOrEmpty(text)||text.Length>256)return false;
     var body=WithoutPlace(text);
     return body==""||SpeechBoundary.EditIntent(body)||Regex.IsMatch(body,@"\A(?:改|换|不|说|说错|再|再改|再换)\z");
   }
   // A correction can select another saved answer or change the write.
   // Never interpret generated text, or infer a destination from bare nouns.
   internal DraftQuery Revise(string text){
     if(letter||!StartingChange(text)||!ChangeIntent(text)||
        Regex.IsMatch(text,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|://"))return null;
     if(edit!=null){
       var replacement=edit.Revise(WithoutPlace(text));
       return replacement==null?null:new DraftQuery{edit=replacement,field=field};
     }
     var compact=CompactCommand(WithoutPlace(text));
     var prefix=Regex.Match(compact,@"\A(?:既|嗯|啊)?(?:(?:不对|说错了)[，,。]*(?:再?"+WebSearch.changeVerb+@")?|再?"+WebSearch.changeVerb+@")[，,。]*");
     if(!prefix.Success)return null;
     string rest=compact.Substring(prefix.Length).TrimEnd('。','！','!');
     var parts=Regex.Split(rest,@"[，,。]*"+WebSearch.revision);
     if(parts.Length>4||parts.Length>1&&rest.IndexOfAny(windowQuotes)>=0)return null;
     // Resolve only the final proposal. No intermediate window lookup or write.
     var proposal=this;
     foreach(var part in parts){
       proposal=proposal.RevisePart(part);
       if(proposal==null)return null;
     }
     if(proposal.table!=null&&TableQuery.SplitNumber(text))return null;
     return proposal;
   }
   DraftQuery RevisePart(string rest){
     if(rest.Length==0||Regex.IsMatch(rest,@"不要|别再|取消|停止|暂停|不对|改为|改成|换成|说错|执行|点击|回车|发送|提交|支付|保存|删除|上传|下载|打开|关闭|切换|运行|然后|接着|并且|之后"))return null;
     var next=(DraftQuery)MemberwiseClone();
     // A correction never reassigns the remaining sources or their window.
     if(cells!=null){
       var address=TableQuery.Parse(rest);
       if(address==null||cells.Any(c=>c!=table&&c.Label==address.Label))return null;
       next.table=address;next.field=address.Label;
       return next;
     }
     var which=Regex.Match(rest,@"\A(?:把|将)?"+reply);
     if(which.Success){
       if(!previous)return null;
       next.recall=which.Groups["older"].Success?Recall.Older:which.Groups["both"].Success?Recall.Both:Recall.Latest;
       if(table!=null&&next.recall==Recall.Both)return null;
       rest=rest.Substring(which.Length).TrimStart('，',',');
       if(rest.Length==0)return next;
     }
     if(rest=="追加"||rest=="另起一行追加"||rest=="替换"){
       if(table!=null&&rest!="替换")return null;
       next.append=rest!="替换";next.newLine=rest=="另起一行追加";
       return next;
     }
     if(table!=null&&rest.StartsWith("第",StringComparison.Ordinal)){
       next.table=TableQuery.Parse(rest);
       if(next.table==null)return null;
       next.field=next.table.Label;
       return next;
     }
     if(!Regex.IsMatch(rest,"^"+put))return null;
     // A relative destination needs a trail already bound to this preview.
     // Keep recalled answers and ordinary named drafts out of that grammar.
     bool routed=relative!=ReturnTo.None;
     var target=Parse((routed?"总结页面然后":"把刚才的回答")+rest);
     if(target==null||target.previous==routed||target.edit!=null||target.sources!=null||
        !routed&&target.relative!=ReturnTo.None||
        table!=null&&target.table==null||target.table!=null&&(next.recall==Recall.Both||sources!=null)||
        SensitiveField(target.window)||HasLocalFiles(rest))return null;
     next.window=target.window;next.field=target.field;next.relative=target.relative;next.table=target.table;
     next.append=target.append;next.newLine=target.newLine;
     return next;
   }
   const string read=@"(?:(?:把|将)?(?:当前|这个|本|这)?(?:页面|窗口|网页|屏幕|页|里)(?:里|中|上|的|内容)*|(?:把|将))?(?:总结|概括|归纳|提炼|提取|整理|翻译|列出|分析|读出|找出|生成摘要)";
   static bool Reading(string s){
     return Regex.IsMatch(s,request+read)&&!Regex.IsMatch(s,@"不要|不用|不必|别再|别把|不要再|停止|暂停|取消|改成|改为|不对|密码|验证码|密钥|助记词|选中|选取|选定|选的|剪贴板|剪切板")&&
       !SensitiveField(s)&&!HasLocalFiles(s);
   }
   internal static bool Intent(string text){
     if(String.IsNullOrWhiteSpace(text))return false;
     if(Multiple(text))return true;
     if(TextEdit.Intent(text))return true;
     var s=text.Replace(" ","");
     return Regex.IsMatch(s,put)&&Regex.IsMatch(s,request+@"(?:"+read+@"|(?:把|将)?"+reply+@")");
   }
   internal static bool Multiple(string text){
     return Regex.IsMatch(text.Replace(" ",""),request+@"分别(?:总结|概括|提取|翻译|整理|归纳)")&&
       Regex.IsMatch(text,@"合并|汇总|依次|向下|向右|从\s*第[^，,。]{1,32}列开始|"+put);
   }
   static DraftQuery ParseMultiple(string text){
     if(text.Length>700)return null;
     int at=text.IndexOf("然后",StringComparison.Ordinal);
     if(at<0)return ParseSources(text);
     // The only continuation of a multi-source draft is a separately
     // approved quote letter. Keep its destination out of every question.
     if(Regex.IsMatch(text,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]"))return null;
     var suffix=Regex.Match(text.Substring(at).TrimEnd().TrimEnd('。','！','!'),
       @"\A然后\s*(?:根据报价\s*)?拟一封邮件\s*[，,]?\s*写入\s*"+
       @"(?<dest>「[^「」]{2,120}」|“[^“”]{2,120}”|""[^""]{2,120}"")\s*的正文\z");
     if(!suffix.Success)return null;
     var title=TransferLabel(suffix.Groups["dest"].Value);
     var key=Normal(title);
     if(title!=title.Trim()||title.IndexOfAny(windowQuotes)>=0||key.Length<2||
        SensitiveField(key)||HasLocalFiles(key)||HasDestination(key)||TableQuery.Reserved(key)||
        Regex.IsMatch(key,@"\A(?:"+returnLabel+@"|当前窗口|当前应用|这个窗口|那个窗口|这里|那里|输入框|剪贴板|剪切板)\z")||
        Regex.IsMatch(key,@"://|然后|接着|并且|之后|追加|发送|提交|回车|支付|点击|删除|打开|关闭|切换|保存|上传|下载|执行|运行|取消|停止|暂停|不要|改成|改为"))return null;
     string head=text.Substring(0,at).TrimEnd();
     if(head.EndsWith("，",StringComparison.Ordinal)||head.EndsWith(",",StringComparison.Ordinal))
       head=head.Substring(0,head.Length-1);
     var plan=ParseSources(head,true);
     if(plan==null||
        Normal(plan.window).Equals(key,StringComparison.OrdinalIgnoreCase)||
        plan.sources.Any(s=>Normal(s).Equals(key,StringComparison.OrdinalIgnoreCase)))return null;
     plan.letterWindow=title;
     return plan;
   }
   static DraftQuery ParseSources(string text,bool forLetter=false){
     // Resolve only explicit source names. A quoted title may contain 和.
     const string name=@"(?<name>「[^「」]{2,120}」|“[^“”]{2,120}”|""[^""]{2,120}""|[^和与及的、，,。；;「」“”""\s]{2,48})";
     if(Regex.IsMatch(text,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|://|取消|不用|不要|不对|别再|停止|暂停|改成|改为|然后|接着|提交|回车|并发|发送|删除|支付|点击|保存|运行|打开|关闭|切换")||
        SensitiveField(text)||HasLocalFiles(text))return null;
     var m=Regex.Match(text.Trim().TrimEnd('。','！','!'),request+
       @"分别(?<verb>总结|概括|提取|翻译|整理|归纳)\s*"+name+@"(?:\s*[、和与及]\s*"+name+@"){1,2}"+
       @"(?:的(?<topic>[\p{L}\p{N} _-]{1,40}?))?\s*[，,]?\s*"+
       @"(?:(?:合并|汇总)(?:后|起来)?\s*(?<tail>"+put+@".+)|(?<sequence>(?:依次|从).+))\z");
     if(!m.Success)return null;
     var sources=m.Groups["name"].Captures.Cast<Capture>().Select(c=>TransferLabel(c.Value)).ToArray();
     if(sources.Any(s=>String.IsNullOrWhiteSpace(s)||s!=s.Trim()||s.IndexOfAny(windowQuotes)>=0)||
        sources.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=sources.Length)return null;
     DraftQuery q;
     if(m.Groups["sequence"].Success){
       var sequence=m.Groups["sequence"].Value;
       if(m.Groups["verb"].Value!="提取"||Regex.IsMatch(m.Groups["topic"].Value,@"合并|汇总|追加|依次|向下|向右")||
          Regex.IsMatch(sequence,@"追加|并且|之后|再填|再写"))return null;
       string dest;
       var addresses=TableQuery.Sequence(sequence,sources.Length,out dest);
       if(addresses==null)return null;
       var title=TransferLabel(dest);
       if(title!=title.Trim()||title.IndexOfAny(windowQuotes)>=0||HasDestination(title)||
          title==dest&&Regex.IsMatch(title,@"和|与|及|依次|向下|向右|开始|合并后|汇总后")||
          sources.Contains(title,StringComparer.OrdinalIgnoreCase))return null;
       q=Parse("把刚才的回答填到"+dest+"的"+addresses[0].Label);
       if(q==null||!q.previous||q.table==null||q.window!=title||q.relative!=ReturnTo.None)return null;
       q.window=title;q.cells=addresses;q.table=addresses[0];q.field=q.table.Label;
     }else{
       string tail=m.Groups["tail"].Value;
       if(Regex.IsMatch(OutsideSpeechQuotes(text),@"依次|向下|向右")||Regex.IsMatch(tail,@"[，,。；;、]|再|并且|之后|合并|汇总")||ClauseBreaks(tail,true).Any())return null;
       q=Parse("把刚才的回答"+tail);
       if(q==null||!q.previous||q.relative!=ReturnTo.None||q.table!=null||SensitiveField(q.window))return null;
     }
     string topic=m.Groups["topic"].Value.Trim();
     if(forLetter&&(q.cells==null||topic!="价格"&&topic!="报价"))return null;
     if(m.Groups["verb"].Value=="提取"&&topic.Length==0)return null;
     q.question=m.Groups["verb"].Value+"当前窗口"+(topic.Length==0?"":"的"+topic);
     if(!ReadOnly(q.question)||HasDestination(q.question))return null;
     q.sources=sources;
     q.previous=false;
     return q;
   }
   internal static bool ReadOnly(string text){
     string s=Normal(text);
     return Reading(s)&&!Regex.IsMatch(s,put+@"|然后|接着|之后|并且|点击|切换|保存|输入|打开|关闭|发送|拖动|提交|付款|删除");
   }
   internal static bool HasDestination(string text){
     return Regex.IsMatch(OutsideSpeechQuotes(text).Replace(" ",""),put);
   }
   // Launch continuations can only read one source and prepare text for
   // one named destination. No prior answer, selection or in-place edit.
   internal static DraftQuery AfterLaunch(string text){
     if(String.IsNullOrWhiteSpace(text)||text.Length>440||!Intent(text)||TextEdit.Intent(text)||
        Regex.IsMatch(text,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|://")||SensitiveField(text)||HasLocalFiles(text))return null;
     var plan=Parse(text);
     if(plan==null||plan.previous||plan.sources!=null||plan.relative!=ReturnTo.None||plan.edit!=null||plan.question.Length>220||
        !ReadOnly(plan.question)||ClauseBreaks(plan.question,true).Any()||SpokenControl(text)!=""||
        Regex.IsMatch(plan.window+plan.field,@"(?:并|再)(?:保存|点|打开|关闭|执行|分享|发布|切换)"))return null;
     return plan;
   }
   internal static DraftQuery Parse(string text){
     if(!String.IsNullOrWhiteSpace(text)&&Multiple(text))return ParseMultiple(text);
     if(TextEdit.Intent(text)){
       var edit=TextEdit.Parse(text);
       return edit==null?null:new DraftQuery{edit=edit,field=edit.label};
     }
     if(!Intent(text)||text.Length>2000||text.IndexOfAny(new[]{'\r','\n','?','？','\0'})>=0)return null;
     string clean=text.Trim().TrimEnd('。','！','!');
     // Only replace the answer reference, before any destination or verb.
     // Never drop a write, a negation or a second command as a correction.
     var reference=request+@"(?:把|将)?"+reply;
     var compact=CompactCommand(clean);
     var correction=Regex.Match(compact,reference+@"[，,]?(?:不对[，,]?(?:改成|换成)?|改成|换成)(?:把|将)?(?<replacement>"+reply+@")(?=[，,]?"+put+@")");
     if(correction.Success)clean="把"+correction.Groups["replacement"].Value+compact.Substring(correction.Length);
     else{
       var merge=Regex.Match(compact,reference+@"(?:合并后|合起来|合并)(?="+put+@")");
       if(merge.Success&&merge.Groups["both"].Success)
         clean="把最近两条回答"+compact.Substring(merge.Length);
     }
     string first=clean,tail="";
     // Split outside balanced quotes. Preserve the original source request
     // including Latin word breaks and literal quoted punctuation.
     int used=0;bool divided=false;
     foreach(var cut in ClauseBreaks(clean,true)){
       var part=clean.Substring(used,cut.Item1-used).Trim();
       used=cut.Item1+cut.Item2;
       if(part.Length==0)continue;
       if(divided)return null;
       first=part;divided=true;
     }
     if(divided){tail=clean.Substring(used).Trim();if(tail.Length==0)return null;}
     var match=Regex.Match(clean.Replace(" ",""),reference+put);
     bool prior=match.Success;
     // A pause after the complete object is common in dictation. Do not
     // discard an intervening action or infer a referent from a bare 它.
     bool splitReply=divided&&Regex.IsMatch(first.Replace(" ",""),reference+@"\z");
     if(splitReply){
       if(!Regex.IsMatch(tail.Replace(" ",""),"^"+put))return null;
       match=Regex.Match(first.Replace(" ",""),reference+@"\z");
       prior=true;first="";
     }
     if(prior){
       if(!splitReply){
         if(tail.Length!=0)return null;
         tail=Regex.Replace(CompactCommand(clean),reference,"");
       }
       first="";
     }else{
       if(tail.Length==0){
         var joint=Regex.Match(first,@"(?:完后|以后|后|并|再)(?=(?:把|将)?(?:"+result+@")?"+put+@")");
         if(!joint.Success||first.Substring(0,joint.Index).IndexOfAny(windowQuotes)>=0)return null;
         tail=first.Substring(joint.Index+joint.Length);first=first.Substring(0,joint.Index).Trim();
       }
       if(!Reading(first.Replace(" ",""))||Regex.IsMatch(first,put)||SelectionRequest(clean))return null;
     }
     tail=Regex.Replace(CompactCommand(tail),@"^(?:再|并)?(?:(?:把|将)?"+result+@")?","");
     if(!Regex.IsMatch(tail,"^"+put))return null;
     tail=Regex.Replace(tail,@"^写[到进]","写入");
     // Match the complete reference before splitting on 的. Quoted names
     // always use normal title lookup, even when they contain a reference.
     var m=Regex.Match(tail,@"\A(?<verb>"+PutVerb+@")(?<to>"+returnLabel+@")(?:的(?<field>"+TransferName+@"))?\z");
     var relative=ReturnTo.None;
     if(m.Success){
       if(prior)return null;
       relative=ReturnKind(m);
     }else m=TransferTarget(tail);
     if(!m.Success)return null;
     var dest=TransferLabel(m.Groups["to"].Value);
     var field=TransferField(m.Groups["field"].Value);
     var verb=m.Groups["verb"].Value;
     var cell=TableQuery.Parse(field);
     var titleKey=dest.Replace(" ","");var fieldKey=field.Replace(" ","");
     if(dest!=dest.Trim()||field!=field.Trim()||TableQuery.Reserved(titleKey)||cell==null&&TableQuery.Reserved(fieldKey))return null;
     if(cell!=null){
       if(verb.EndsWith("追加到",StringComparison.Ordinal)||match.Groups["both"].Success||
          SensitiveField(titleKey)||HasLocalFiles(titleKey)||TableQuery.SplitNumber(text)||Regex.IsMatch(text,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|://"))return null;
       field=cell.Label;
     }
     if(titleKey.Length<2||dest.Length>150||field.Length>90||SensitiveField(fieldKey)||
        Regex.IsMatch(titleKey+fieldKey,@"[\p{Cc}\p{Cf}]|然后|接着|之后|并且|不要|不对|取消|再点|并发|并提|再发|并按|回车|提交|发送|付款|支付|删除|粘贴到|写入|填入|追加到")||
        Regex.IsMatch(titleKey,@"^(?:这里|那里|当前窗口|这个窗口|那个窗口|输入框|剪贴板|剪切板)$"))return null;
     return new DraftQuery{question=first,window=dest,field=field,table=cell,previous=prior,relative=relative,
       recall=match.Groups["older"].Success?Recall.Older:match.Groups["both"].Success?Recall.Both:Recall.Latest,
       append=verb.EndsWith("追加到"),newLine=verb.StartsWith("另起一行")};
   }
 }
}
