using System;
using System.Linq;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Windows.Controls;
using System.Windows.Media;

partial class Dive {
 static volatile Offline listener;
 const string preparingVoice="正在准备语音…";
 const string muteWarning="关麦未确认，仍在收音。";
 static bool voiceStarting;
 static bool draftingVoice;
 static string VoiceCaption{get{return voiceStarting?preparingVoice:draftingVoice?"只写草稿 · 正在听…":"正在听…";}}
 static System.Media.SoundPlayer speaker;
 static int speechToken;
 static bool speaking;
 static void Mute(){
   CancelSpeech();
   var old=listener;listener=null;voiceMeter=new VoiceMeter();voiceStarting=draftingVoice=false;
   if(old!=null){old.Stop();SpeechNotice.Retire(old);}
   Btn("mic").Background=Brushes.Transparent;
   ((TextBlock)bar.FindName("brand")).Text="Skydive";
   Btn("mic").ToolTip="连续语音 · Ctrl + D";
 }
 // Explicitly closing the mic also retires the hidden target. Internal
 // listener replacement must leave the current request's reference intact.
 static void CloseMicrophone(){
   indicated=null;
   Mute();
   var review=ActiveWriteReview;
   if(busy&&review!=null&&review.changing){
     End("麦克风已关闭，改口已取消，未填写当前目标");return;
   }
   if(windowNumbers!=null||pending!=null||Shown("controls")||NeedsResultCheck())return;
   if(!busy)status.Text="麦克风已关闭";
   else if(paused)status.Text="麦克风已关闭 · 已暂停，"+ResumeHint;
 }
 static void ReleaseSpeaker(){
   if(speaker==null)return;
   var stream=speaker.Stream;
   speaker.Stop();speaker.Dispose();speaker=null;
   if(stream!=null)stream.Dispose();
 }
 static void Silence(){speechToken++;LocalSpeech.Playback.Cancel();ReleaseSpeaker();speaking=false;}
 static System.Threading.Tasks.Task<byte[]> Synthesize(string text,System.Threading.CancellationToken token=default(System.Threading.CancellationToken)){
   return LocalSpeech.Prepare(token,
     ()=>System.Threading.Tasks.Task.Run(()=>LocalSpeech.Synthesize(text,token),token),
     ()=>NativeSpeech(text),
     ()=>System.Threading.Tasks.Task.Run(()=>FallbackVoice.Wav(text),token));
 }
 static async System.Threading.Tasks.Task<byte[]> NativeSpeech(string text){
   using(var engine=new Windows.Media.SpeechSynthesis.SpeechSynthesizer()){
     var cn=Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices.FirstOrDefault(v=>v.Language.StartsWith("zh-CN"));
     if(cn!=null)engine.Voice=cn;
     using(var audio=await engine.SynthesizeTextToStreamAsync(text))
     using(var reader=new Windows.Storage.Streams.DataReader(audio.GetInputStreamAt(0))){
       var bytes=new byte[(int)audio.Size];await reader.LoadAsync((uint)bytes.Length);
       reader.ReadBytes(bytes);return bytes;
     }
   }
 }
 static async void Speak(string msg){
   if(!opt.read||listener!=null||String.IsNullOrWhiteSpace(msg))return;
   int token=++speechToken;
   var request=LocalSpeech.Playback.Begin();
   try{
     speaking=true;var bytes=await Synthesize(msg,request.Token);
     if(token!=speechToken||request.IsCancellationRequested)return;
     ReleaseSpeaker();
     speaker=new System.Media.SoundPlayer(new System.IO.MemoryStream(bytes));speaker.Play();
   }catch{if(token==speechToken&&!request.IsCancellationRequested)status.Text+=" · 本机朗读不可用";}
   finally{LocalSpeech.Playback.Finish(request);if(token==speechToken)speaking=false;}
 }
 static bool IsStop(string text){return ExactStop(Normal(text));}
 internal static bool ExactStop(string text){
   switch(text){
     case "停止":case "不要继续":case "停滞":case "停下":case "停":
     case "取消":case "别动":case "停止操作":case "停止任务":case "马上停止":return true;
     default:return false;
   }
 }
 // Only closed, standalone controls without a negative prefix can
 // bypass competing mute/launch checks. Keep vetoes like 不要继续
 // on the full path even though they also stop the current action.
 static bool PlainInterrupt(string text){
   return SpokenPauseClause(text)||
     (ExactStop(text)&&text!="不要继续"&&text!="别动");
 }
 static bool IsPause(string text){return ExactPause(Normal(text));}
 static bool ExactPause(string text){
   switch(text){
     case "暂停":case "先停一下":case "等一下":case "暂停一下":case "暂停任务":case "暂停操作":return true;
     default:return false;
   }
 }
 // Only voice accepts a control clause mid-sentence. Never interpret a
 // button label such as “点击停止” or a quoted field value as an interrupt.
 static string OutsideSpeechQuotes(string text){
   const string open="“「『‘\"";
   const string close="”」』’\"";
   if(String.IsNullOrEmpty(text)||text.IndexOfAny(windowQuotes)<0)return text;
   var outside=new System.Text.StringBuilder();
   var ends=new System.Collections.Generic.Stack<char>();
   foreach(char ch in text){
     if(ends.Count>0&&ch==ends.Peek()){ends.Pop();continue;}
     int index=open.IndexOf(ch);
     if(index>=0){
       // Keep a placeholder so a quoted value cannot join two word fragments.
       if(ends.Count==0)outside.Append('□');
       ends.Push(close[index]);
     }else if(close.IndexOf(ch)>=0)return "";
     else if(ends.Count==0)outside.Append(ch);
   }
   return outside.ToString();
 }
 // Keep the resume phrase 接着来 intact, including inside a negated clause.
 const string voiceBreaks=@"(?:然后|接着(?!来)|之后|并且|再"+WebSearch.changeVerb+@"|(?:不对|算了|说错了)(?:改成|改为|换成)?|[，。！？,!?])";
 const string actionVerbs=@"(?:点|单击|双击|右键|删除|发送|提交|拖动|拖到|复制|粘贴|回车|撤销|保存|确认|执行|选第)";
 const string navigationVerbs=@"(?:打开|启动|开启|进入|选择|选中|聚焦|勾选|取消勾选|按下|切换到|切到|转到|切换至|切换窗口到|切回|返回到?|回到|滚动|滚到|[向往]?[上下左右]滚|[上下]滑|翻页|展开|折叠|收起|下一页|上一页)";
 const string negativePrefix=@"(?:千万)?(?:不要|五要|别|不用|不必|不许|禁止)";
 const string vetoTarget=@"(?:再)?(?:帮我|给我|为我)?(?:再)?(?:"+actionVerbs+"|"+navigationVerbs+"|"+writingVerbs+"|"+searchVerbs+@"|改成|改为|换成|关闭|关麦|静音|切换|操作|继续|恢复任务|接着来|付款|支付|转账|购买|下单|发布|分享|清空|注销|退出|关机|重启|运行|安装|上传|下载|允许|授权|同意)";
 const string negativeAction=@"^(?:请)?(?:暂时|先)?"+negativePrefix+vetoTarget;
 const string correctionPage=@"(?:打开|进入|选择)(?:设置|帮助|主页|首页|下一页|上一页)";
 const string writingVerbs=@"(?:输入|键入|填写|填入|写入|听写|录入|追加)";
 const string searchVerbs=@"(?:搜索|搜一下|查找)";
 const string literalRequest=@"^(?:你|您)?(?:"+writingVerbs+"|"+searchVerbs+")";
 // Classification only. Keep the original words when delivering a command.
 static string SpeechRequestBody(string text){
   if(String.IsNullOrEmpty(text))return "";
   if(text.StartsWith("麻烦",StringComparison.Ordinal))text=text.Substring(2);
   var body=WithoutAddress(text);
   if(body.Length==0||"先再帮给为暂".IndexOf(body[0])<0)return body;
   return System.Text.RegularExpressions.Regex.Replace(body,@"^(?:先|再|暂时|帮我|给我|为我)+","");
 }
 enum LiteralMode {None,Write,Search,Edit}
 static LiteralMode SpeechLiteral(string body){
   if(TextEdit.Intent(body))return LiteralMode.Edit;
   if(body.Length==0||"输键填写听录追搜查".IndexOf(body[0])<0)return LiteralMode.None;
   if(System.Text.RegularExpressions.Regex.IsMatch(body,"^"+writingVerbs))return LiteralMode.Write;
   return System.Text.RegularExpressions.Regex.IsMatch(body,"^"+searchVerbs)?LiteralMode.Search:LiteralMode.None;
 }
 // A noisy "不要" can be rescored as "服药" or shortened to "五".
 // Only veto in command position. Never turn these words into permission.
 const string uncertainVeto=@"^(?:暂时|先)?(?:服药(?:给我|帮我)?|五给我)(?:再)?(?:"+actionVerbs+@"|选择|打开|启动|开启|关闭|关麦|静音|切换|继续)";
 // Every stop, pause and negative prefix below contains at least one
 // of these characters, even before quotes or spaces are removed.
 static readonly char[] controlLetters="停取别不禁五服等".ToCharArray();
 static readonly char[] controlEdges="。！？，,.!?".ToCharArray();
 static string SpokenControl(string text){
   return String.IsNullOrEmpty(text)||text.IndexOfAny(controlLetters)<0?"":ParseSpokenControl(text);
 }
 // Carry syntax only for the delivery that produced it. Gate state must
 // still be updated separately on every partial and final, even a repeat.
 struct SpeechControl {
   readonly string source,result;
   internal SpeechControl(string text){source=text;result=SpokenControl(text);}
   internal string For(string text){return result!=null&&source==text?result:SpokenControl(text);}
 }
 // Restrict noisy connectors to a closed navigation clause. The suffix
 // can veto or interrupt a request, never supply a replacement action.
 static string NavigationControlTail(string body){
   if(String.IsNullOrEmpty(body)||body.Length<5||body.Length>256||
      "打进选向不说算".IndexOf(body[0])<0)return null;
   const string page=@"(?:"+correctionPage+@"|向[上下]滚动|打开主业(?=[，,。]*(?:部队|补电|不对)))";
   const string change=@"(?:改成|改为|换成)";
   const string marker=@"(?:部队|补电|不对|说错了|算了)";
   const string step=@"\A(?:"+page+@"[，,。]*(?:"+marker+@"[，,。]*(?:"+change+@"[，,。]*)?|"+change+@"[，,。]*)|(?:不对|说错了|算了)[，,。]*(?:"+change+@"[，,。]*)?)";
   string tail=null;
   for(int i=0;i<4;i++){
     var match=System.Text.RegularExpressions.Regex.Match(body,step);
     if(!match.Success)break;
     tail=body=SpeechRequestBody(body.Substring(match.Length));
     if(body.Length<5||"打进选向不说算".IndexOf(body[0])<0)break;
   }
   return tail;
 }
 static string ParseSpokenControl(string text){
   // The capture worker must be able to publish a standalone interrupt
   // without initializing the clause parser on its first callback.
   if(ExactStop(text))return "stop";
   if(SpokenPauseClause(text))return "pause";
   if(text=="静音"||text=="关闭麦克风"||String.IsNullOrEmpty(text))return "";
   var clean=Normal(OutsideSpeechQuotes(text)).Trim(controlEdges);
   // Quoted words can be the only apparent controls in a transcript.
   if(clean.Length!=text.Length&&clean.IndexOfAny(controlLetters)<0)return "";
   // A direct, single-clause veto does not need the clause array or a
   // navigation correction parse. Keep multi-clause and quoted cases on
   // the full path, including corrections that contain another command.
   if(clean.Length>0&&"不别五禁千".IndexOf(clean[0])>=0&&clean.IndexOf('□')<0&&
      System.Text.RegularExpressions.Regex.IsMatch(clean,negativeAction)&&
      !System.Text.RegularExpressions.Regex.IsMatch(clean,voiceBreaks))return "stop";
   return ParseControlClauses(clean);
 }
 // Request cleanup can turn 先停一下 into 停一下. Use the same complete
 // voice clauses after corrections, without widening typed commands.
 static bool SpokenPauseClause(string part){
   return ExactPause(part)||part=="等一等"||part=="停一下";
 }
 static bool SpokenStopClause(string part){
   return ExactStop(part)||part=="先别动"||part=="别执行了"||part=="不用了";
 }
 // Keep punctuation within "打开设置，改成，暂停" together. Scan each
 // navigation correction independently, even after an earlier pause.
 const string navigationBreaks=@"(?:然后|接着(?!来)|之后|并且|[！？!?]|(?=[，,。])(?<![，,。]|改成|改为|换成|部队|补电|不对|说错了|算了)(?>[，,。]+)(?!改成|改为|换成|部队|补电|不对|说错了|算了))";
 static string ParseControlClauses(string clean){
   bool pause=false,detachedVeto=false;
   if(clean.Contains("部队")||clean.Contains("补电")||clean.Contains("改")||clean.Contains("换")){
     foreach(var segment in System.Text.RegularExpressions.Regex.Split(clean,navigationBreaks)){
       // A segment can supply only a veto, stop or pause. In particular
       // skip unrelated navigation before a control later in the chain.
       if(segment.IndexOfAny(controlLetters)<0)continue;
       var tail=NavigationControlTail(SpeechRequestBody(segment));
       if(String.IsNullOrEmpty(tail))continue;
       if(SpokenStopClause(tail)||System.Text.RegularExpressions.Regex.IsMatch(tail,negativeAction+"|"+uncertainVeto)||
          WebSearch.Veto(tail))return "stop";
       if(SpokenPauseClause(Normal(tail)))pause=true;
     }
   }
   if(clean.Contains("部队")&&System.Text.RegularExpressions.Regex.IsMatch(clean,@"^(?:第[一二两三四五六七八九十0-9]+个窗口|打开设置|打开帮助)部队(?:停止|取消|暂停)$"))
     clean=clean.Replace("部队","不对");

   foreach(var clause in System.Text.RegularExpressions.Regex.Split(clean,voiceBreaks)){
     // A detached negative still governs a following affirmative command
     // such as "不要，提交", even if that clause has no control letters.
     if(!detachedVeto&&clause.IndexOfAny(controlLetters)<0)continue;
     var part=WithoutAddress(clause);
     var normalized=Normal(part);
     if(SpokenStopClause(normalized))return "stop";
     // A pause cannot settle the utterance. Continue looking for a
     // stronger veto, without running action patterns on the pause itself.
     if(!detachedVeto&&SpokenPauseClause(normalized)){pause=true;continue;}
     // Do not let a lost negative become permission to click an ordinal.
     // Only command clauses match, never a label or quoted dictation.
     var command=SpeechRequestBody(ClauseCommand(part));
     // Streaming punctuation can detach a veto from its object. Only
     // carry it over empty clauses and polite filler, never quoted text.
     if(detachedVeto&&System.Text.RegularExpressions.Regex.IsMatch(command,"^"+vetoTarget))return "stop";
     if(command.Length!=0)detachedVeto=SpeechBoundary.StandaloneVeto(command);
     // The decoder can miss the correction boundary in "打开设置，部队，
     // 不要打开帮助". Treat a veto after a known navigation as a stop.
     // Never extract an affirmative command from the same suffix.
     if(command.Length>4&&(command.Contains("不")||command.Contains("别")||command.Contains("五要"))){
       var page=System.Text.RegularExpressions.Regex.Match(command,"^"+correctionPage+"(?:部队|补电)?");
       if(page.Success&&System.Text.RegularExpressions.Regex.IsMatch(command.Substring(page.Length),negativeAction))return "stop";
     }
     if(WebSearch.Veto(command)||System.Text.RegularExpressions.Regex.IsMatch(command,negativeAction)||
        System.Text.RegularExpressions.Regex.IsMatch(command,uncertainVeto))return "stop";
     pause|=SpokenPauseClause(normalized);
   }
   return pause?"pause":"";
 }
 // A polite address is not part of the requested action. Strip only for
 // classification, never rewrite the submitted transcript or dictated text.
 static string WithoutAddress(string text){
   if(text.Length==0)return text;
   int start=text[0]=='请'?1:0;
   if(start<text.Length&&(text[start]=='你'||text[start]=='您'))start++;
   return text.Substring(start);
 }
 static string SpokenReference(string text){
   if(String.IsNullOrEmpty(text)||text.IndexOfAny(windowQuotes)>=0)return text;
   var normalized=Normal(text).Replace('他','它').Replace('她','它');
   if(System.Text.RegularExpressions.Regex.IsMatch(normalized,@"^(?:请)?(?:帮我)?(?:再)?(?:点一下|点击|点)它$"))return "点它";
   return SwitchGoal(normalized).HasValue?normalized:text;
 }
 static bool CurrentVoiceMark(Reference mark,IntPtr handle,int process){
   if(mark==null||handle==IntPtr.Zero||process<=0||mark.handle!=handle||mark.process!=process||!mark.Active())return false;
   return mark.group==null?mark.runtime!=null&&mark.runtime.Length>0:DistinctMarkIds(mark.group.ids);
 }
 static bool UsableVoiceHint(string hint,Reference mark,IntPtr handle,int process){
   if(!CurrentVoiceMark(mark,handle,process))return false;
   if(hint!="再点它")return mark.group!=null;
   return mark.group==null||mark.group.chosen>0&&mark.group.chosen<=mark.group.ids.Length;
 }
 internal static bool RepeatSoundHint(string word){
   return word!=null&&word.Length==3&&(word[0]=='在'||word[0]=='带')&&word[1]=='点'&&
     (word[2]=='它'||word[2]=='他'||word[2]=='她');
 }
 // Return null for normal recognition. Empty means the correction is incomplete.
 static string NumberHint(string text,bool final=true){
   if(String.IsNullOrEmpty(text)||text.IndexOfAny(new[]{'“','”','「','」','"'})>=0)return null;
   string word=Normal(text);
   if(RepeatSoundHint(word))return final?"再点它":null;
   int cut=word.IndexOf("部队",StringComparison.Ordinal);
   if(cut<=0)return null;
   string before=word.Substring(0,cut).TrimEnd('，',',');
   if(Ordinal(before)==0||!System.Text.RegularExpressions.Regex.IsMatch(before,@"^(?:请)?(?:帮我)?(?:点|选)"))return null;
   string after=word.Substring(cut+2).TrimStart('，',',');
   return Ordinal(after)!=0?after:"";
 }
 // Exact command grammars only. Leave dictation, quoted labels, incomplete
 // corrections and unqualified ordinals to the decoder's own endpoint.
 internal const int controlSamples=4800,navigationSamples=12800,quietNavigationSamples=13600;
 internal static bool EndpointStop(string word){
   // A lone 停 can grow into a different word. Keep the immediate veto
   // but do not force an endpoint on a prefix or a homophone.
   return word!="停"&&word!="停滞"&&ExactStop(word);
 }
 internal static bool EndpointControl(string word){
   return EndpointStop(word)||word=="暂停"||word=="静音"||word=="关闭麦克风";
 }
 internal static int EndpointSamples(string word){
   if(EndpointControl(word))return controlSamples;
   if(System.Text.RegularExpressions.Regex.IsMatch(word,@"^(?:请)?(?:帮我)?(?:(?:打开|进入|选择)(?:设置|帮助|主页|首页|下一页|上一页)|向[上下]滚动)$"))return navigationSamples;
   return int.MaxValue;
 }
 internal static bool EndpointInterrupt(string word){
   return ExactStop(word)||IsPause(word)||word=="静音"||word=="关闭麦克风";
 }
 internal static string NormalizeVoiceCommand(string word){
   if(String.IsNullOrEmpty(word))return "";
   // Only a stand-alone mute request. Never replace words inside a prompt.
   if(word=="完毕麦克风")return "关闭麦克风";
   var request=WithoutAddress(word);
   if(request=="静音"||request=="关闭麦克风")return request;
   if(word.StartsWith("五要",StringComparison.Ordinal)&&System.Text.RegularExpressions.Regex.IsMatch(word,@"^五要(?:点击?|选择|打开)第[一二两三四五六七八九十0-9]+[个项]$"))
     return "不"+word.Substring(1);
   if(!word.Contains("部队"))return word;
   const string window=@"第[一二两三四五六七八九十0-9]+个窗口";
   const string nav=@"(?:请)?(?:帮我)?(?:打开|进入|选择)(?:设置|帮助|主页|首页|下一页|上一页)";
   const string change=@"部队(?:改成|改为|换成)?";
   if(System.Text.RegularExpressions.Regex.IsMatch(word,"^(?:"+window+change+window+"|"+nav+change+nav+")$"))
     return word.Replace("部队","不对");
   return word;
 }
 // The short form is only a candidate until a natural final confirms
 // the whole utterance. Do not shorten the endpoint for a button label.
 internal static bool ShortMute(string text){
   return text=="关麦"||text=="请关麦"||text=="请你关麦"||text=="请您关麦";
 }
 internal static bool ConfirmShortMute(string prior,string text,int words,double score){
   return ShortMute(text)&&prior==text&&words>0&&words<=text.Length&&score>=.95&&score<=1;
 }
 static bool WeakAction(string text){
   if(FileQuery.ContainsRequest(text))return true;
   var outside=Normal(OutsideSpeechQuotes(text));
   foreach(var clause in System.Text.RegularExpressions.Regex.Split(outside,voiceBreaks)){
     var command=WithoutAddress(System.Text.RegularExpressions.Regex.Replace(clause,@"^(?:改成|改为|换成)",""));
     if(command.Length==0)continue;
     if(IsResume(command)||WindowNumber(command)!=0||RefersToMark(command)||NumberHint(command)!=null)return true;
     // Automatic navigation is still an action. Apply the same confidence
     // threshold to each destination and direction, including corrected tails.
     var navigation=ClauseCommand(command);
     // A weak "我要" may be "不要" with the first sound lost. A
     // garbled leading verb must not hide a low-scoring corrected action.
     if(System.Text.RegularExpressions.Regex.IsMatch(navigation,@"^(?:我想要|我要|要)(?:"+navigationVerbs+"|"+actionVerbs+")"))return true;
     if((navigation.Contains("部队")||navigation.Contains("补电"))&&
        !System.Text.RegularExpressions.Regex.IsMatch(navigation,literalRequest)&&
        System.Text.RegularExpressions.Regex.IsMatch(navigation,correctionPage+@"(?:部队|补电)(?:改成|改为|换成)"))return true;
     if(WindowReturn(navigation)!=ReturnTo.None||IsScroll(navigation)||NavigationButtonLabel(navigation)||System.Text.RegularExpressions.Regex.IsMatch(navigation,
        @"^(?:再)?(?:"+navigationVerbs+"|"+actionVerbs+")"))return true;
   }
   return false;
 }
 // A lost 不 can turn 不要关闭麦克风 into 我要关闭麦克风.
 static bool UncertainMutePrefix(string text){
   return System.Text.RegularExpressions.Regex.IsMatch(text,@"^我?要(?:(?:帮|给)我)?(?:关闭麦克风|关麦|静音)$");
 }
 // Short noun phrases such as "玩具麦克风" may be a badly decoded mute.
 // This is a hold only. It never grants permission to close the microphone.
 internal static bool MicrophoneFragment(string text){
   if(String.IsNullOrEmpty(text))return false;
   if(ShortMute(text))return true;
   bool mic=text.EndsWith("麦克风",StringComparison.Ordinal);
   if(!mic&&!text.EndsWith("静音",StringComparison.Ordinal)&&!text.EndsWith("关麦",StringComparison.Ordinal))return false;
   var command=WithoutAddress(text);
   if(UncertainMutePrefix(command))return true;
   if(!mic||command.Length>6)return false;
   return !System.Text.RegularExpressions.Regex.IsMatch(command,
     @"^(?:我|先|再)?(?:打开|关闭|检查|查看|检测|测试|调试|设置|调节|调高|调低|切换|切到|选择|连接|断开|启用|禁用|开启|更换|使用|输入|写入|搜索|查找|显示|重置|静音|点|选|找|开|关|用|换)");
 }
 // A final may lose the verb that introduced a quoted value or button.
 // Only veto mute for this utterance. Never infer a task from the partial.
 static bool CompetingMutePhrase(string text){
   var parsed=new SpeechInput(text);
   return MuteConflict(ref parsed);
 }
 static bool MuteConflict(ref SpeechInput parsed){
   var text=parsed.text;
   if(String.IsNullOrEmpty(text))return false;
   // The decoder can remove the entire prefix in one revision. A bare
   // negative or dictation verb is evidence against muting this turn,
   // never a reason to stop listening or to issue another command.
   var command=parsed.GuardBody;
   if(parsed.Literal!=LiteralMode.None||WebSearch.Intent(command)||WebSearch.Possible(command))return true;
   const string mention=@"^(?:点击|点选|点一下|单击|双击|右键|选择|按下|点|选|打开|检查|查看|设置|测试)";
   if(System.Text.RegularExpressions.Regex.IsMatch(command,negativeAction+"|"+uncertainVeto))return true;
   if(command.Length<=12&&System.Text.RegularExpressions.Regex.IsMatch(command,
     @"^(?:不|不要|别|不许|不用|禁止|五要|服药|五给我)(?:再)?(?:给我|帮我|为我)?(?:再)?(?:关|关闭|静)?$|"+mention+@"(?:关|关注|静|麦|麦克)?$"))
     return true;
   if(!(command.Contains("关闭")||command.Contains("关麦")||command.Contains("静音")||command.Contains("麦克风")))return false;
   return UncertainMutePrefix(command)||System.Text.RegularExpressions.Regex.IsMatch(command,
     mention+@"|^(?:再|帮我|给我)*(?:关闭麦克风|关麦|静音)(?:按钮|设置|选项|图标|功能)");
 }
 internal static bool ShortStopCandidate(string text){
   return UnclearSpeech(text,1)&&!System.Text.RegularExpressions.Regex.IsMatch(text,
     @"^(?:"+actionVerbs+@"|开|关|打开|进入|选择|输入|搜索|设置|切换|不要|别|不|请|再|先|给我|帮我|我|你|您)");
 }
 // A rescore can leave a low-scoring connector between two clear commands.
 // A noisy abandoned page can signal an interrupt, never a new target.
 // The decoder rewrites independently verified corrections before delivery.
 static bool NoisyHomeRepair(string body){
   return body.StartsWith("打开主业",StringComparison.Ordinal)&&
     System.Text.RegularExpressions.Regex.IsMatch(body,@"\A打开主业[，,。]*(?:部队|补电|不对)[，,。]*(?:改成|改为|换成)");
 }
 // The suffix is a prompt to repeat, never a replacement transcript or action.
 static string RetryNavigation(string text){
   if(String.IsNullOrEmpty(text)||text.Length>32||
      !(text.Contains("改成")||text.Contains("改为")||text.Contains("换成")))return null;
   const string step=@"(?:请)?(?:帮我)?(?:(?:打开|进入|选择)(?:设置|帮助|主页|首页|下一页|上一页)|向[上下]滚动)";
   var m=System.Text.RegularExpressions.Regex.Match(text,@"\A(?:"+step+@"|打开主业)(?:不对|部队|补电|说错了|算了)(?:改成|改为|换成)("+step+@")\z");
   return m.Success?m.Groups[1].Value:null;
 }
 // Even a high word score does not establish whether an unknown opening
 // was a lost dictation, search or veto. Never execute just the repair.
 static bool AmbiguousRepairPrefix(string text){
   if(String.IsNullOrEmpty(text)||text.IndexOfAny(windowQuotes)>=0||
      !text.Contains("改成")&&!text.Contains("改为")&&!text.Contains("换成"))return false;
   var body=SpeechRequestBody(Normal(text));
   if(SpeechLiteral(body)!=LiteralMode.None||WebSearch.Intent(text))return false;
   var repair=System.Text.RegularExpressions.Regex.Match(body,
     @"(?:"+correctionPage+@"|向[上下]滚动)[，,。]*(?:部队|补电|不对|说错了|算了)[，,。]*(?:改成|改为|换成)");
   if(!repair.Success||repair.Index==0)return false;
   var before=body.Substring(0,repair.Index);
   return !System.Text.RegularExpressions.Regex.IsMatch(before,@"(?:然后|接着|之后|并且|再帮我|不对|改成|改为|换成|[，,。])$");
 }
 internal static bool UnclearSpeech(string text,double confidence){
   if(SpokenControl(text)!=""||text=="静音"||text=="关闭麦克风")return false;
   if(String.IsNullOrWhiteSpace(text))return true;
   if(AmbiguousRepairPrefix(text)||text.Contains("业")&&NoisyHomeRepair(SpeechRequestBody(Normal(text))))return true;
   int appChanges;
   if(AppQuery.Revision(text,out appChanges)!=null)return !(confidence>=.70&&confidence<=1);
   if(TextEdit.Intent(text)||BrowserIntent(text)||BrowserFragment(text)||AppQuery.First(text)!=null)return !(confidence>=.70&&confidence<=1);
   // A short stray noun is not a task. Avoid submitting it to the model,
   // even when the recognizer is confident about the wrong word.
   var command=WithoutAddress(text);
   // A microphone noun phrase can be the remains of a lost mute request.
   // Keep it out of task submission without inferring an action from a noun.
   if(MicrophoneFragment(text)||command.StartsWith("完毕麦克风",StringComparison.Ordinal))return true;
   // Never turn a possible literal 补电 into an automatic correction.
   if(text.Contains("补电")&&RetryNavigation(text)!=null)return true;
   if(command.Length<=2&&!IsScroll(command)&&!IsResume(command)&&WindowNumber(command)==0&&!RefersToMark(command)&&
      !new[]{"复制","粘贴","撤销","保存","搜索","回车","刷新","返回","前进","后退","上滑","下滑"}.Contains(command))return true;
   // A two-syllable command with an address can be decoded as a weak
   // three-character phrase. Don't send that fragment as a new task.
   if(command.Length==3&&text.IndexOfAny(windowQuotes)<0&&!(confidence>=.70&&confidence<=1))return true;
   return !(confidence>=.70&&confidence<=1)&&WeakAction(text);
 }
 // Bare and repeated repairs are restricted to bounded navigation.
 // A key press, check box or write still needs a separate instruction.
 static bool RevisionControl(string clause){
   var goal=namedGoal.Match(clause);
   if(!goal.Success||goal.Groups[1].Value.EndsWith("勾选",StringComparison.Ordinal))return false;
   var label=goal.Groups[2].Value;
   return System.Text.RegularExpressions.Regex.IsMatch(label,@"\A[\u4e00-\u9fffA-Za-z0-9_-]{2,48}\z")&&
     !System.Text.RegularExpressions.Regex.IsMatch(label,@"不对|说错了|改成|改为|换成|算了|然后|接着|之后|并且|再帮我")&&
     !SpeechBoundary.UnsafeChange(label);
 }
 static bool RevisionCommand(string text){
   if(FileQuery.Refers(text))return true;
   return System.Text.RegularExpressions.Regex.Split(text,@"(?:然后|接着|之后|并且|再帮我)").All(part=>{
     var clause=ClauseCommand(part);
     return RefersToMark(SpokenReference(part))||WrittenScroll(clause)!=null||RevisionControl(clause)||
       System.Text.RegularExpressions.Regex.IsMatch(clause,"^"+correctionPage+"$");
   });
 }
 // Stack-local to one producer callback. Never memoize decisions about
 // the live capture, a pending approval or any earlier partial.
 struct SpeechInput {
   internal readonly string text;
   string body,compact,guardBody,provider,app;
   bool webParsed,more,possible,appParsed;
   int appChanges;
   int? revisions;
   bool? launch;
   LiteralMode? literal;
   internal SpeechInput(string text):this(){this.text=text;}
   internal string Body {get{return body??(body=SpeechRequestBody(text));}}
   // Only veto classification may close spaces between syllables. Never
   // submit the compact form or use it to construct a replacement command.
   internal string Compact {get{return compact??(compact=(text??"").Replace(" ",""));}}
   internal string GuardBody {get{
     return guardBody??(guardBody=Body.IndexOf(' ')<0?Body:SpeechRequestBody(Compact));
   }}
   internal LiteralMode Literal {get{if(!literal.HasValue)literal=SpeechLiteral(GuardBody);return literal.Value;}}
   internal bool LaunchConflict {get{if(!launch.HasValue)launch=CompetingLaunchBody(GuardBody);return launch.Value;}}
   internal string Application(out int changes){
     if(!appParsed){app=AppQuery.Revision(text,out appChanges);appParsed=true;}
     changes=appChanges;
     return app;
   }
   internal string Provider(out bool continuation){
     if(!webParsed){
       var heard=WebSearch.HeardForm(text);
       provider=WebSearch.Provider(heard,out more);
       possible=heard!=text&&provider!=null;
       webParsed=true;
     }
     continuation=more;
     return provider;
   }
   internal bool Possible {get{return webParsed?possible:WebSearch.Possible(text);}}
   internal int Revisions {get{if(!revisions.HasValue)revisions=WebSearch.RevisionCount(text);return revisions.Value;}}
 }
 // Carry only the syntax result within this one delivery. A number hint
 // or resolved window answer changes the text and needs a fresh parse.
 struct SpeechRevision {
   readonly string source,tail;
   internal SpeechRevision(string text){source=text;tail=RevisionTail(text);}
   internal SpeechRevision(SpeechInput heard){source=heard.text;tail=InputRevision(heard);}
   internal string For(string text){return text==source?tail:RevisionTail(text);}
 }
 static string RevisionTail(string text){
   return InputRevision(new SpeechInput(text));
 }
 static string InputRevision(SpeechInput heard){
   // Classification only. Parse the original text, preserving spaces in
   // quoted labels, search terms and dictated content.
   return RevisionMarker(heard.text,false)?ParseInputRevision(heard):null;
 }
 static string ParseRevision(string text){
   return ParseInputRevision(new SpeechInput(text));
 }
 static string ParseInputRevision(SpeechInput heard){
   var text=heard.text;
   if(text==null||text.IndexOfAny(windowQuotes)>=0)return null;
   if(WebSearch.Intent(text)||heard.Possible)return null;
   if(TextEdit.Intent(text))return null;
   if(AmbiguousRepairPrefix(text))return "";
   int appChanges;
   var app=heard.Application(out appChanges);
   if(app!=null)return app;
   var revised=RevisedWindow(text);
   if(revised!=null)return revised;
   // Repeated corrections are local only when each abandoned phrase is a
   // complete navigation or numbered selection. Never peel off dictation.
   var compact=Normal(text);
   if(compact.Contains("再改")||compact.Contains("再换成")||RepeatedRepair(compact)){
     var steps=System.Text.RegularExpressions.Regex.Split(compact,
       @"[，,。]*(?:(?:不对|说错了)[，,。]*(?:改成|改为|换成)?|再(?:改成|改为|换成))[，,。]*");
     if(steps.Length>1&&(steps[0]==""||RevisionCommand(steps[0]))){
       if(steps.Length>5||steps.Skip(1).Any(s=>!RevisionCommand(s)))return "";
       return steps.Last();
     }
   }
   var matches=System.Text.RegularExpressions.Regex.Matches(text,@"(?:不对|算了|说错了)[\s，,。]*(?:改成|改为|换成)");
   if(matches.Count==0){
     // A bare correction cancels the previous action before the replacement is complete.
     // Only reinterpret a bounded navigation or switch command, never arbitrary dictation.
     var direct=System.Text.RegularExpressions.Regex.Match(compact,@"^(.*?)[，,。！!]*(?:不对|说错了|算了)[，,。！!]*(.*)$");
     if(direct.Success){
       var before=direct.Groups[1].Value;
       var after=direct.Groups[2].Value;
       if(before.Length==0||RevisionCommand(before))return RevisionCommand(after)?after:"";
     }
     // Both local recognizers may return 部队 for 不对. Never reinterpret
     // arbitrary dictation, game labels or write commands on this homophone.
     const string navigation=@"(?:请)?(?:帮我)?(?:打开|进入|点击|选择)(?:设置|帮助|主页|首页|下一页|上一页)";
     var alternative=System.Text.RegularExpressions.Regex.Match(text,"^"+navigation+"部队(?:改成|改为|换成)("+navigation+")[。！]?$");
     if(alternative.Success)return alternative.Groups[1].Value;
     var repaired=NormalizeVoiceCommand(text);
     if(repaired!=text)return RevisionTail(repaired);
     return System.Text.RegularExpressions.Regex.IsMatch(text,"^"+navigation+"部队(?:改成|改为|换成)?$")?"":null;
   }
   var lastMatch=matches[matches.Count-1];
   // Keep a search term or unquoted dictation inside the original request.
   if(Clauses(text.Substring(0,lastMatch.Index)).Any(part=>
      System.Text.RegularExpressions.Regex.IsMatch(part,literalRequest)))return null;
   var result=text.Substring(lastMatch.Index+lastMatch.Length).Trim(' ','，',',','。','！');
   var original=ClauseCommand(text.Substring(0,lastMatch.Index)).TrimEnd(',','，','。');
   // A numbered repair must not turn a trailing fragment into an
   // unrelated write or submission. Keep immediate controls independent.
   if(RefersToMark(SpokenReference(original))&&!RevisionCommand(result)&&
      !EndpointControl(Normal(result)))return "";
   if((namedGoal.IsMatch(original)||namedGoal.IsMatch(ClauseCommand(result)))&&
      (original.Length!=0&&!RevisionCommand(original)||!RevisionCommand(result)))return "";
   return result;
 }
 static bool RepeatedRepair(string text){
   int first=text.IndexOf("不对",StringComparison.Ordinal);
   int other=text.IndexOf("说错了",StringComparison.Ordinal);
   return first>=0 ? other>=0||text.IndexOf("不对",first+2,StringComparison.Ordinal)>=0 :
     other>=0&&text.IndexOf("说错了",other+3,StringComparison.Ordinal)>=0;
 }
 static bool IsResume(string text){
   string body=Normal(text);
   return body=="继续"||body=="接着来"||body=="继续执行"||body=="继续任务"||body=="恢复任务";
 }
 // A partial stop consumes the rest of the utterance, even if rescoring disagrees.
 sealed class VoiceGate {
   public bool changed;
   public SpeechWindow origin;
   public bool LostWindow(Offline engine,SpeechWindow posted,bool final){
     if(PendingControl||pinned)return false;
     if(spokenFocus!=null){
       if(!changed&&spokenFocus.Captured(posted)&&spokenFocus.Captured(engine.LatestWindow)&&SpeechTargetMatches())return false;
       RejectWindow(final);return true;
     }
     if(spokenWindow!=null)return false;
     if(origin==null)origin=posted;
     if(!changed&&(origin==null||origin==engine.LatestWindow&&engine.ReadWindow(origin)==origin))return false;
     RejectWindow(final);
     return true;
   }
   public void RejectWindow(bool final){
     if(!changed){
       const string message="当前应用已改变，已停止，请重新说一遍";
       indicated=null;CancelSpeech();
       if(cancelledForCorrection==seq&&!busy&&pending==null){
         if(!NeedsResultCheck()){status.Text=message;resultVisible=true;}
       }else RejectVoiceInput(message);
       // A window change explains why the command was refused, but cannot
       // establish whether the original application completed the write.
       const string prefix="当前应用已改变 · ";
       if(NeedsResultCheck()&&!interruptedResult.StartsWith(prefix,StringComparison.Ordinal))
         status.Text=interruptedResult=prefix+interruptedResult;
     }
     changed=!final;
   }
   public bool PendingControl{get{return discard||holding;}}
   public bool PendingCorrection{get{return correcting;}}
   bool discard,correcting;
   FileResults correctingFiles;
   // Keep the longest agreed command at each explicit repair. A decoder
   // rewrite is not itself another request to change the destination.
   sealed class RepairProgress {
     int depth,required,minimumDepth;
     int fragmentIndex;
     string fragment;
     string[] agreed=new string[0];
     string application;
     bool conflict;
     const string connector=@"然后|接着|之后|并且|再帮我";
     // The final parser rejects an unfinished action or question. Preserve
     // the last complete prefix as evidence only, never as the final text.
     static string UnfinishedRoute(string text){
       if(text.Length>2000)return "";
       // A rejected intermediate step can make the entire prefix before
       // the last connector unparsable. Keep the first numbered choice
       // and every subsequent fragment as evidence, never as a command.
       var repairs=System.Text.RegularExpressions.Regex.Matches(text,
         @"(?:不对|说错了|算了)[\s，,。]*(?:(?:改成|改为|换成)[\s，,。]*)?|再(?:改成|改为|换成)[\s，,。]*");
       if(repairs.Count>0){
         var edit=repairs[repairs.Count-1];
         string choice=text.Substring(edit.Index+edit.Length);
         var boundary=System.Text.RegularExpressions.Regex.Match(choice,connector+@"|[，,。]");
         if(boundary.Success){
           string head=choice.Substring(0,boundary.Index);
           string rest=choice.Substring(boundary.Index+boundary.Length).Trim();
           if(RefersToMark(SpokenReference(head))&&(boundary.Length>1||Normal(rest).Length!=0))
             return head+"然后"+rest.Replace(',','，');
         }
       }
       var split=System.Text.RegularExpressions.Regex.Matches(text,connector);
       if(split.Count==0)return "";
       var last=split[split.Count-1];
       var tail=text.Substring(last.Index+last.Length).Trim();
       if(System.Text.RegularExpressions.Regex.IsMatch(Normal(tail),@"不对|算了|说错了|再改|再换"))return "";
       var prefix=RevisionTail(text.Substring(0,last.Index).TrimEnd(' ','，',',','。'));
       return String.IsNullOrEmpty(prefix)?"":prefix+"然后"+tail;
     }
     // A partial label may still be growing. Once a following clause
     // has begun, no part of the preceding target may be rewritten.
     static bool Agrees(string earlier,string later,bool growing){
       if(earlier==later)return true;
       if(SameSpokenOrdinal(earlier,later))return true;
       string direction=WrittenScroll(earlier);
       if(direction!=null)return direction==WrittenScroll(later);
       return growing&&RevisionControl(earlier)&&RevisionControl(later)&&
         namedGoal.Match(earlier).Groups[1].Value==namedGoal.Match(later).Groups[1].Value&&
         later.StartsWith(earlier,StringComparison.OrdinalIgnoreCase);
     }
     static bool SameSpokenOrdinal(string first,string second){
       // Only the digit may change spelling. Preserve verb, direction,
       // unit and clause boundaries, even when two indices coincide.
       if(first.IndexOfAny(windowQuotes)>=0||second.IndexOfAny(windowQuotes)>=0)return false;
       int a=Ordinal(first),b=Ordinal(second);
       if(a==0&&b==0){a=ReverseMark(first);b=ReverseMark(second);}
       if(a<1||a>9||a!=b)return false;
       const string digit=@"(?<=第)[1-9一二两三四五六七八九](?=[个项处]?$)";
       return System.Text.RegularExpressions.Regex.Replace(first,digit,"#")==
         System.Text.RegularExpressions.Regex.Replace(second,digit,"#");
     }
     internal bool Accept(string text,string replacement,bool final){
       if(replacement==null)return !final;
       var compact=Normal(text);
       int changes=System.Text.RegularExpressions.Regex.Matches(compact,
         @"不对|说错了|算了|部队(?=改成|改为|换成)|再(?=改成|改为|换成)").Count;
       if(System.Text.RegularExpressions.Regex.IsMatch(compact,@"再(?:改|换)$")){
         minimumDepth=Math.Max(minimumDepth,changes+1);
         return !final;
       }
       if(changes<depth||changes<minimumDepth)return !final;
       if(changes>depth){
         depth=changes;required=0;agreed=new string[0];application=fragment=null;conflict=false;
       }
       bool incomplete=!final&&String.IsNullOrWhiteSpace(replacement);
       if(incomplete)replacement=UnfinishedRoute(text);
       if(String.IsNullOrWhiteSpace(replacement))return !final;
       if(replacement.StartsWith("启动应用",StringComparison.Ordinal)){
         if(agreed.Length!=0||application!=null&&
            !replacement.StartsWith(application,StringComparison.OrdinalIgnoreCase))conflict=true;
         application=replacement;
         return !conflict;
       }
       if(application!=null)conflict=true;
       var parts=Clauses(replacement);
       int complete=0;
       while(complete<parts.Length&&(RevisionCommand(parts[complete])||WindowLabel(parts[complete]).Length>=2))
         complete++;
       // Once another clause follows an unresolved fragment, that
       // fragment cannot be completed by extending the end of the text.
       if(incomplete&&complete>0&&complete+1<parts.Length)conflict=true;
       // Once the next step has begun, a rescore cannot silently switch
       // its direction or replace it with a different action.
       if(fragment!=null&&parts.Length>fragmentIndex){
         var current=parts[fragmentIndex];
         if(current.StartsWith(fragment,StringComparison.OrdinalIgnoreCase)){
           fragment=complete>fragmentIndex?null:current;
         }else if(final||!fragment.StartsWith(current,StringComparison.OrdinalIgnoreCase))conflict=true;
       }
       if(complete>0){
         if(!final&&fragment==null&&parts.Length>complete){
           fragmentIndex=complete;fragment=parts[complete];
         }
         int overlap=Math.Min(agreed.Length,complete);
         for(int i=0;i<overlap;i++)
           if(!Agrees(agreed[i],parts[i],i==agreed.Length-1&&required<=agreed.Length))conflict=true;
         if(complete>=agreed.Length)agreed=parts.Take(complete).ToArray();
         // A dangling connector or unfinished next clause cannot disappear
         // on the final and turn a fragment into an executable request.
         bool trailing=System.Text.RegularExpressions.Regex.IsMatch(Normal(replacement),@"(?:"+connector+")$");
         if(parts.Length>complete||trailing)required=Math.Max(required,parts.Length+(trailing?1:0));
       }
       return !conflict&&(!final||parts.Length>=required&&parts.Take(agreed.Length).SequenceEqual(agreed));
     }
   }
   RepairProgress repair;
   // A rescored final must still contain the correction before we switch windows.
   bool revisingWindow,quotedWindow;
   // A lost continuation must not restore the old route. A new explicit
   // correction can replace a choice, but rescoring alone cannot do so.
   sealed class WindowProgress {
     int edits;
     string target="",steps="";
     bool conflict,continued,reverse;
     public bool Accept(string text,string selected,bool numbered,bool final){
       var clean=ClauseCommand(text);
       var parts=System.Text.RegularExpressions.Regex.Split(clean,windowConnector);
       int changes=System.Text.RegularExpressions.Regex.Matches(parts[0],numbered?numberEdit:switchEdit).Count;
       if(numbered&&System.Text.RegularExpressions.Regex.IsMatch(parts[0],@"再(?:改|换)$"))changes++;
       if(clean.Contains("算了"))conflict=true;
       if(changes>edits){
         edits=changes;target=steps="";continued=reverse=false;
       }
       if(changes<edits)return !final;
       if(numbered){
         var last=System.Text.RegularExpressions.Regex.Split(parts[0],numberEdit).Last();
         var phrase=System.Text.RegularExpressions.Regex.Replace(last,@"^[，,。！!]*(?:(?:改成|改为|换成)[，,。！!]*)?","");
         reverse|=ReverseWindowLead(phrase);
         if(reverse&&selected.Length!=0&&!selected.StartsWith("-",StringComparison.Ordinal))conflict=true;
         if(reverse&&final&&!ReverseWindowLead(phrase))return false;
       }
       if(selected.Length==0&&target.Length!=0&&final)return false;
       if(selected.Length!=0){
         if(target.Length!=0&&selected!=target&&(final||numbered||continued||!selected.StartsWith(target,StringComparison.Ordinal)))conflict=true;
         target=selected;
       }
       if(parts.Length>1){
         continued=true;
         var next=String.Join("然后",parts.Skip(1));
         if(!next.StartsWith(steps,StringComparison.Ordinal))conflict=true;
         steps=next;
       }else if(final&&continued)return false;
       return !conflict;
     }
   }
   WindowProgress numberedProgress,namedProgress;
   public string WindowAnswer(string text,bool final){
     string choice,next;
     bool valid=SplitWindowAnswer(text,out choice,out next);
     var tail=WindowRevision(choice);
     var number=WindowNumber(tail??choice);
     bool unfinished=System.Text.RegularExpressions.Regex.IsMatch(Normal(choice),@"再(?:改|换)$");
     if(numberedProgress==null&&(number!=0||tail!=null||ReverseWindowLead(text)||unfinished))numberedProgress=new WindowProgress();
     bool stable=numberedProgress==null||numberedProgress.Accept(text,number==0?"":number.ToString(),true,final);
     if(!final){
       if(!valid&&text.IndexOfAny(windowQuotes)>=0)quotedWindow=true;
       if(WindowCorrectionHeard(text))revisingWindow=true;
       return null;
     }
     var answer=tail??choice;
     if(!valid||quotedWindow||!stable||revisingWindow&&tail==null||
        number==0&&(unfinished||ReverseWindowLead(choice)))answer="";
     if(answer.Length!=0&&next.Length!=0)answer+="然后"+next;
     revisingWindow=quotedWindow=false;numberedProgress=null;
     return answer;
   }
   public bool Correct(ref string text,bool final,SpeechRevision syntax=default(SpeechRevision)){
     var replacement=syntax.For(text);
     if(replacement==null&&!correcting)return false;
     if(!correcting){
       correctingFiles=RevisableFiles();
       Stop(false,true);correcting=true;cancelledForCorrection=seq;
     }
     // A correction cannot safely replace a command that may already
     // have taken effect. Consume the rest of this repair, even if the
     // recognizer drops the correction marker in its final transcript.
     if(NeedsResultCheck()){
       indicated=null;correctingFiles=null;
       correcting=!final;
       if(final)cancelledForCorrection=null;
       return true;
     }
     status.Text="已打断 · 等待改口后的指令";
     bool named=namedProgress!=null||System.Text.RegularExpressions.Regex.IsMatch(ClauseCommand(text),"^"+switchVerb);
     if(named){
       if(namedProgress==null)namedProgress=new WindowProgress();
       var head=System.Text.RegularExpressions.Regex.Split(ClauseCommand(text),windowConnector)[0];
       var selected=RevisedWindow(head)??"";
       // WindowProgress compares the entire continuation separately,
       // including any later explicit change to the return destination.
       if(selected.Length==0&&!String.IsNullOrEmpty(replacement)&&text.IndexOfAny(windowQuotes)<0&&
          !String.IsNullOrEmpty(RevisedReturn(ClauseCommand(text))))selected=head;
       if(!namedProgress.Accept(text,selected,false,final)||final&&selected.Length==0)replacement=null;
       if(final)namedProgress=null;
     }
     if(!named||repair!=null){
       if(repair==null)repair=new RepairProgress();
       if(!repair.Accept(text,replacement,final))replacement=null;
     }
     if(!final)return true;
     repair=null;
     correcting=false;
     var list=cancelledForCorrection==seq?correctingFiles:null;
     correctingFiles=null;
     cancelledForCorrection=null;
     if(String.IsNullOrWhiteSpace(replacement)){indicated=null;status.Text="已打断，请重新说一遍";return true;}
     if(list!=null&&list.listed&&list.Current()&&FileQuery.Refers(replacement))foundFiles=list;
     text=replacement;return false;
   }
   bool holding;
   int? stoppedAt,cancelledForCorrection;
   public void ApplyStop(bool final){
     changed=false;
     // Keep consuming this utterance after its first stop. A later partial
     // or rescore should not end the same task again or erase a new status.
     // The correction already ended this task and kept its mark only for
     // the replacement. A veto in the same utterance retires that mark
     // without sending a second cancellation to the host.
     if(cancelledForCorrection==seq&&!busy&&pending==null){
       indicated=null;CancelSpeech();if(!NeedsResultCheck())status.Text="已停止";
     }else if(stoppedAt!=seq||busy||pending!=null||indicated!=null)Stop(false);
     cancelledForCorrection=null;
     stoppedAt=final?(int?)null:seq;
   }
   public bool Hold(string text,bool final,SpeechControl parsed=default(SpeechControl)){
     bool pause=holding||parsed.For(text)=="pause";
     if(pause){correcting=revisingWindow=quotedWindow=false;numberedProgress=namedProgress=null;repair=null;correctingFiles=null;}
     holding=pause&&!final;
     return pause;
   }
   public bool Consume(string text,bool final,SpeechControl parsed=default(SpeechControl)){
     bool stop=discard||parsed.For(text)=="stop";
     if(stop){holding=correcting=revisingWindow=quotedWindow=false;numberedProgress=namedProgress=null;repair=null;correctingFiles=null;}
     discard=stop&&!final;
     return stop;
   }
 }
 // Capture only published identities on the decoder thread. UI Automation
 // and the live window checks still run on the normal command path.
 sealed class SpokenMarkSnapshot {
   public readonly int choices;
   readonly Reference mark;
   readonly Func<bool> unchanged;
   public SpokenMarkSnapshot(int? atCapture=null){
     choices=atCapture??ChoiceRevision;
     mark=indicated;
     if(mark!=null)unchanged=BindMarkIdentity(mark);
   }
   public bool Changed(){
     return mark!=indicated||mark!=null&&(!mark.Active()||!unchanged());
   }
 }
 static bool StartsWithReference(string text,SpeechRevision syntax){
   var first=FirstClause(syntax.For(text)??text);
   var hint=NumberHint(first);
   return RefersToMark(SpokenReference(hint??first));
 }
 enum RejectedSpeech {Unclear,StopConflict,MuteConflict,BrowserConflict,AppConflict,LiteralConflict,PolarityConflict,Fragment,SearchEdit,ApplicationEdit,QuestionEdit,DraftEdit}
 // The Windows helper owns its CLR. Cache only a bounded set of regex
 // patterns, never transcript decisions, window identities or approvals.
 internal static void ConfigureSpeechPatterns(){
   if(System.Text.RegularExpressions.Regex.CacheSize<96)
     System.Text.RegularExpressions.Regex.CacheSize=96;
 }
 // A numbered reply can veto a different number on the next partial.
 // Streaming engines also use a clause boundary as permission to navigate.
 // Keep both histories intact even when the dispatcher is stalled.
 static bool ReplaceableCaption(Offline engine,string text,bool draftOnly,bool provisional){
   if(String.IsNullOrEmpty(text))return false;
   // Draft-only partials never dispatch an action. A provisional caption
   // also returns before SpeechEvent, even for quoted text and clauses.
   // Boundary/veto evidence has already been recorded on the producer.
   if(draftOnly)return true;
   if(activeChoices!=null||speechActing)return false;
   if(provisional)return true;
   if(text.IndexOfAny(windowQuotes)>=0)return false;
   return engine.RequiresFinalNavigation||!text.Contains("了后")&&!ClauseBreaks(text).Any();
 }
 // All input goes through veto, literal, correction and boundary checks
 // first. Consecutive order excludes an intervening final, stop or rejection.
 sealed class PendingPartial {
   sealed class Slot {
     internal PendingPartial owner;
     internal int stamp,request,choices,epoch,token;
     internal long order;
     internal SpeechWindow window;
     internal bool delayed,caption;
     internal string exact;
     internal Action deliver;
     // A method group is allocated only for a new dispatcher operation.
     // Superseding its text needs neither a closure nor a second wrapper.
     internal void Drain(){
       Action next;
       lock(owner.sync){
         if(owner.last==this)owner.last=null;
         next=deliver;deliver=null;
       }
       if(next!=null)next();
     }
   }
   readonly object sync=new object();
   Slot last;
   // Dispatcher aborts do not run Drain. A subsequent partial must not
   // merge into an abandoned slot and lose its only UI delivery.
   internal static void Release(Action callback){
     var slot=callback==null?null:callback.Target as Slot;
     if(slot==null)return;
     lock(slot.owner.sync){
       if(slot.owner.last==slot)slot.owner.last=null;
       slot.deliver=null;
     }
   }
   internal Action Queue(Action deliver,long order,int stamp,int request,int choices,int epoch,
      int token,SpeechWindow window,bool delayed,bool caption,string exact=null){
     lock(sync){
       if(last!=null&&unchecked(last.order+1)==order&&last.stamp==stamp&&last.request==request&&
          last.choices==choices&&last.epoch==epoch&&last.token==token&&last.window==window&&
          last.delayed==delayed&&last.caption==caption&&last.exact==exact){
         last.deliver=deliver;last.order=order;
         return null;
       }
       var slot=last=new Slot{owner=this,stamp=stamp,request=request,choices=choices,epoch=epoch,token=token,
         order=order,window=window,delayed=delayed,caption=caption,exact=exact,deliver=deliver};
       return slot.Drain;
     }
   }
 }
 // A control can be recognized while an older result is still waiting
 // at the same dispatcher priority. Scope the cutoff to this capture.
 sealed class QueuedControl {
   readonly Offline engine;
   int generation,request;
   long through;
   internal QueuedControl(Offline source){engine=source;}
   internal void Publish(int capture,int owner,long order){
     lock(this){
       if(order<=through||requestGeneration!=owner||!engine.SameCapture(capture))return;
       generation=capture;request=owner;through=order;
     }
   }
   internal bool Supersedes(int owner,long order){
     lock(this)return order<through&&owner==request&&engine.SameCapture(generation);
   }
 }
 // Route failures through Stop so dispatched writes, drops and interrupted
 // gestures retain their specific verification message.
 static void RejectVoiceInput(string message){
   Stop(false);
   if(NeedsResultCheck())return;
   status.Text=message;resultVisible=true;
 }
 // This path never calls Partial, Submit, Confirm or a model. Even a
 // spoken ordinal or "continue" is just text until the user sends it.
 static void DraftSpeech(VoiceGate gate,string text,bool final,SpeechControl parsed=default(SpeechControl)){
   ForgetHeard();
   if(gate.Consume(text,final,parsed)){gate.ApplyStop(final);return;}
   if(gate.Hold(text,final,parsed)){
     if(busy&&!paused)Pause();
     CancelSpeech();return;
   }
   if(final&&(text=="关闭麦克风"||text=="静音")){CloseMicrophone();return;}
   if(busy||pending!=null||windowNumbers!=null||Shown("controls")){
     if(busy&&!paused)Pause();
     CancelSpeech();return;
   }
   if(!final){
     provisionalCaption=true;
     if(input.Text.Length==0)Caption("只写草稿 · "+text);
     return;
   }
   CancelSpeech();
   if(String.IsNullOrWhiteSpace(text))return;
   if(!AppendSpeech(text))return;
   status.Text="只写草稿 · 核对后手动发送";resultVisible=false;
 }
 static bool AppendSpeech(string text){
   // WPF MaxLength limits keyboard input, not programmatic assignments.
   // Keep the complete prior draft, never append a truncated command.
   if(input.MaxLength>0&&text.Length>input.MaxLength-input.Text.Length){
     status.Text="草稿放不下整句话，未追加，请先整理文字。";resultVisible=true;return false;
   }
   input.AppendText(text);input.CaretIndex=input.Text.Length;
   return true;
 }
 static void WireVoice(Offline engine,Action<string,bool> observed=null,bool starting=false,Func<int> ticks=null){
   ConfigureSpeechPatterns();
   if(ticks==null)ticks=()=>Environment.TickCount;
   if(engine.ReadWindow==null)engine.ReadWindow=ReadSpeechWindow;
   speechLead=null;listener=engine;voiceStarting=starting;
   // Freeze the policy at listener creation. Decoder threads never read WPF.
   bool draftOnly=draftingVoice=Check("voiceDraft");
   int? drafted=null;
   Caption(VoiceCaption);
   var gate=new VoiceGate();
   var partials=new PendingPartial();
   var stopQueue=new QueuedControl(engine);
   // Pause and a confirmed mute suppress pending text, but cannot
   // suppress a safety rejection, a stop or another control.
   var holdQueue=new QueuedControl(engine);
   long issued=0,cutoff=0;
   var boundary=new SpeechBoundary(engine,ticks);
   SpokenMarkSnapshot onsetMark=null;
   int segment=engine.Revision;
   Func<int,int,bool> staleChoice=(stamp,posted)=>posted!=ChoiceRevision||
     stamp==segment&&onsetMark!=null&&onsetMark.choices!=ChoiceRevision;
   Action<int,bool> begin=(stamp,preservePreview)=>{
     if(stamp==segment)return;
     segment=stamp;
     if(!preservePreview){
       // Capture can announce the next phrase before the decoder advances
       // its segment. Retire the old caption without losing the new stop.
       var lead=speechLead;
       CancelSpeech();
       if(lead!=null&&lead.Current(engine))speechLead=lead;
     }
     gate=new VoiceGate();onsetMark=null;
   };
   var meter=voiceMeter=new VoiceMeter();
   engine.Volume=meter.Publish;
   engine.Immediate=text=>SpokenControl(text)!=""||text=="静音"||text=="关闭麦克风";
   Action<int> rejectDelayed=stamp=>{
     if(listener!=engine||!engine.TryInterrupt(stamp,true))return;
     if(stamp==segment&&gate.PendingControl)return;
     Stop(false);if(!NeedsResultCheck())status.Text="语音识别延迟，请重新说一遍";
   };
   engine.DelayedReview=stamp=>{
     int request=requestGeneration;
     if(boundary.Replaced(stamp,request))return;
     int choices=ChoiceRevision,edits=engine.InputAt(stamp);
     long order=System.Threading.Interlocked.Increment(ref issued);
     SpeechNotice.Result(engine,request,stamp,choices,edits,System.Windows.Threading.DispatcherPriority.Normal,
       ()=>{if(request==requestGeneration&&edits==inputChanges&&!staleChoice(stamp,choices)&&
          !stopQueue.Supersedes(request,order)&&!holdQueue.Supersedes(request,order))rejectDelayed(stamp);},false,order);
   };
   // A conflict or an empty final after a partial must retire the old
   // action even if decoding has already crossed a natural speech boundary.
   // Never transfer that cancellation to a new request or listener.
   Action<int,RejectedSpeech,string,string> reject=(stamp,reason,heard,suggestion)=>{
     int generation;
     int request=requestGeneration;
     if(boundary.Replaced(stamp,request))return;
     int choices=ChoiceRevision;
     if(!engine.TryCaptureStamp(stamp,out generation))return;
     int edits=engine.InputAt(stamp);
     int posted=suggestion==null?0:ticks(),epoch=engine.BacklogEpoch;
     var origin=engine.LatestWindow;
     long order=System.Threading.Interlocked.Increment(ref issued);
     Action rejectOnUI=()=>{
       if(listener!=engine||request!=requestGeneration||!engine.SameCapture(generation)||order<cutoff||stopQueue.Supersedes(request,order))return;
       if(reason!=RejectedSpeech.StopConflict){
         if(speaking||staleChoice(stamp,choices))return;
         if(edits!=inputChanges){
           // Retire only the exact approval being revised. Never apply a
           // delayed correction to the manual draft or a newer preview.
           if(reason==RejectedSpeech.SearchEdit&&boundary.MatchesPreview(stamp,reviewingSearch)||
              reason==RejectedSpeech.DraftEdit&&boundary.MatchesDraft(stamp,ActiveWriteReview)||
              reason==RejectedSpeech.ApplicationEdit&&boundary.MatchesApplication(stamp,reviewingApp)||
              reason==RejectedSpeech.QuestionEdit&&boundary.MatchesLaunch(stamp,waitingLaunch)){
             cutoff=order;gate=new VoiceGate();onsetMark=null;
             End("输入内容已修改，原确认已失效，请重新指定");
           }
           return;
         }
       }
       cutoff=order;
       if(stamp==segment&&gate.PendingControl)return;
       bool edit=suggestion!=null&&engine.CurrentTranscript(stamp)&&windowNumbers==null&&
         !speechActing&&spoken.Count==0&&input.Text.Length==0&&!engine.CatchingUp&&
         engine.BacklogEpoch==epoch&&!Offline.Late(posted,ticks())&&engine.LatestWindow==origin&&
         (origin==null||engine.ReadWindow(origin)==origin);
       if(draftOnly){RejectVoiceInput("语音未确认，草稿未修改。");return;}
       if(reason==RejectedSpeech.DraftEdit){
         var review=ActiveWriteReview;
         if(!boundary.MatchesDraft(stamp,review))return;
         gate=new VoiceGate();onsetMark=null;
         // Retire the partial caption before displaying the new preview or
         // an error. A slow UI cannot extend the split correction deadline.
         provisionalCaption=false;Panel("live",false);
         if(review!=ActiveWriteReview||!busy)return;
         if(review.TailExpired(Environment.TickCount))edit=false;
         if(batch!=null&&review==batch.review){
           if(edit)ChangeTransfer(review,suggestion,true);
           else End("选区改口未确认，未填写当前目标");
         }
         else if(edit)ChangeDraft(review,suggestion,true);
         else End("草稿改口未确认，未填写");
         return;
       }
       if(reason==RejectedSpeech.QuestionEdit){
         var wait=waitingLaunch;
         if(!boundary.MatchesLaunch(stamp,wait))return;
         gate=new VoiceGate();onsetMark=null;
         if(edit)ChangeLaunchQuestion(wait,suggestion,true);
         else End("问题改口已失效，未读取页面");
         return;
       }
       if(reason==RejectedSpeech.ApplicationEdit){
         var approval=reviewingApp;
         if(!boundary.MatchesApplication(stamp,approval))return;
         gate=new VoiceGate();onsetMark=null;
         if(edit)ChangeApplication(approval,suggestion,true);
         else End("应用改口已失效，请重新指定");
         return;
       }
       if(reason==RejectedSpeech.SearchEdit){
         var approval=reviewingSearch;
         if(!boundary.MatchesPreview(stamp,approval))return;
         gate=new VoiceGate();onsetMark=null;
         if(edit)RefreshSearch(approval,suggestion,true);
         else End("搜索改口已失效，请重新指定");
         return;
       }
       edit&=!busy;
       Stop(false);
       gate=new VoiceGate();onsetMark=null;
       // A rejected tail must not replace a dispatched operation's warning
       // with a retry prompt or offer to perform the operation again.
       if(NeedsResultCheck()){
         // Explain a conflicting command without suggesting a retry of
         // the previous operation or accumulating repeated captions.
         const string conflictNotice=" · 语音指令前后不一致，未执行新指令";
         if((reason==RejectedSpeech.BrowserConflict||reason==RejectedSpeech.AppConflict||
             reason==RejectedSpeech.LiteralConflict)&&!interruptedResult.Contains(conflictNotice))
           status.Text=interruptedResult=interruptedResult+conflictNotice;
         return;
       }
       if(edit&&OfferHeard(heard,suggestion,true,origin))return;
       status.Text=reason==RejectedSpeech.Fragment?"这句话可能还没说完，已停止。请重新说完整指令。":
         reason==RejectedSpeech.PolarityConflict?"没听清是“我要”还是“不要”，已停止。请重说或改用文字。":
         reason==RejectedSpeech.LiteralConflict?"听写或搜索指令前后不一致，已停止。请重新说完整指令。":
         reason==RejectedSpeech.BrowserConflict?"浏览器指令前后不一致，已停止。请重新说完整指令。":
         reason==RejectedSpeech.AppConflict?"打开应用的指令前后不一致，已停止。请重新说完整指令。":
         reason==RejectedSpeech.MuteConflict?muteWarning+"请重新说完整指令，或点击麦克风按钮关闭。":
         (reason==RejectedSpeech.StopConflict?"停止口令未确认，":"语音未确认，")+status.Text;
       resultVisible=true;
     };
     // Stop a pending provider commit before the UI can display the veto.
     // A retired capture, edited draft or replaced choice must not block a
     // new task while its stale callback is still sitting in the dispatcher.
     if(reason==RejectedSpeech.StopConflict)
       SpeechNotice.Post(engine,generation,request,null,null,rejectOnUI);
     else if(edits==inputChanges&&!draftOnly)
       SpeechNotice.Post(engine,generation,request,stamp,choices,rejectOnUI,replaceableOrder:order);
     else SpeechNotice.Post(engine,generation,request,stamp,choices,rejectOnUI,guard:false,replaceableOrder:order);
   };
   Action<int,RejectedSpeech> rejectSegment=(stamp,reason)=>reject(stamp,reason,null,null);
   engine.RejectedStop=stamp=>{
     if(!draftOnly)boundary.RejectedStop(stamp);
     rejectSegment(stamp,RejectedSpeech.StopConflict);
   };
   long muteConflictStamp=long.MinValue,launchConflictStamp=long.MinValue,polarityStamp=long.MinValue;
   long writingStamp=long.MinValue,searchStamp=long.MinValue,editingStamp=long.MinValue;
   var webSpeech=new WebSpeech();
   Func<SpeechInput,int,bool,LiteralMode,bool> lostLiteral=(parsed,stamp,final,mode)=>{
     return !webSpeech.AcceptInput(parsed,final,stamp)||
       System.Threading.Interlocked.Read(ref editingStamp)==stamp&&mode!=LiteralMode.Edit||
       System.Threading.Interlocked.Read(ref writingStamp)==stamp&&mode!=LiteralMode.Write||
       System.Threading.Interlocked.Read(ref searchStamp)==stamp&&mode!=LiteralMode.Search;
   };
   engine.Uncertain=(text,stamp)=>{
     int request=requestGeneration;
     int edits=engine.InputAt(stamp);
     if(stamp==engine.Revision)engine.HeardInput();
     if(engine.SegmentDelayed(stamp)){engine.DelayedReview(stamp);return;}
     string suggestion;
     var parsed=new SpeechInput(text);
     var fragment=boundary.ObserveInput(ref parsed,true,stamp,false,out suggestion,true);
     if(fragment==SpeechBoundary.Decision.Ignore)return;
     if(fragment==SpeechBoundary.Decision.UpdateDraft){reject(stamp,RejectedSpeech.DraftEdit,text,null);return;}
     if(fragment==SpeechBoundary.Decision.Reject){reject(stamp,RejectedSpeech.Fragment,text,suggestion);return;}
     if(String.IsNullOrEmpty(text)){rejectSegment(stamp,RejectedSpeech.Unclear);return;}
     if(UncertainPolarity(text)||System.Threading.Interlocked.Read(ref polarityStamp)==stamp){
       rejectSegment(stamp,RejectedSpeech.PolarityConflict);return;
     }
     bool conflict=lostLiteral(parsed,stamp,true,parsed.Literal)||System.Threading.Interlocked.Read(ref launchConflictStamp)==stamp&&
       (BrowserIntent(text)||parsed.Possible||AppQuery.First(text)!=null);
     var postedWindow=engine.LatestWindow;
     int choices=ChoiceRevision;
     int posted=ticks();
     int epoch=engine.BacklogEpoch;
     bool delayed=engine.CatchingUp;
     long order=System.Threading.Interlocked.Increment(ref issued);
     SpeechNotice.Result(engine,request,stamp,choices,edits,System.Windows.Threading.DispatcherPriority.Send,()=>{
       if(listener!=engine||speaking||request!=requestGeneration||staleChoice(stamp,choices)||
          stopQueue.Supersedes(request,order)||holdQueue.Supersedes(request,order))return;
       if(edits!=inputChanges){
         if(boundary.FlushUncertain(stamp)&&stamp==segment)CancelSpeech();
         return;
       }
       // A draft may have changed while this result waited in the dispatcher.
       // A full catch-up between posting and delivery is also a delay.
       if(delayed||engine.CatchingUp||epoch!=engine.BacklogEpoch||Offline.Late(posted,ticks())){rejectDelayed(stamp);return;}
       if(!boundary.FlushUncertain(stamp))return;
       // A rejected final is still the tail of the control utterance. Leave
       // the draft and the already applied stop/pause state untouched.
       if(stamp==segment&&gate.PendingControl)return;
       begin(stamp,false);
       if(NeedsResultCheck()){
         indicated=null;CancelSpeech();gate=new VoiceGate();onsetMark=null;return;
       }
       if(draftOnly){
         if(busy||pending!=null)Stop(false);else CancelSpeech();
         if(NeedsResultCheck())return;
         status.Text=MicrophoneFragment(text)?muteWarning+"草稿未修改。":"语音未确认，草稿未修改。";
         resultVisible=true;return;
       }
       if(gate.LostWindow(engine,postedWindow,true))return;
       // A partial repair may already have cancelled the task. An uncertain
       // final must not then look like idle dictation and append to a draft.
       if(gate.PendingCorrection||AmbiguousRepairPrefix(text)){
         gate.ApplyStop(true);gate=new VoiceGate();onsetMark=null;
         if(NeedsResultCheck())return;
         status.Text="改口未确认，已停止。请重新说完整指令。";resultVisible=true;return;
       }
       bool idle=!busy&&windowNumbers==null&&!speechActing&&spoken.Count==0;
       CancelSpeech();
       bool possibleMute=MicrophoneFragment(text);
       if(conflict&&!possibleMute){RejectVoiceInput("听写或搜索指令前后不一致，已停止。请重新说完整指令。");return;}
       if(!busy&&input.Text.Length>0&&text.Length>0){
         if(possibleMute)indicated=null;
         if(!AppendSpeech(text))return;
         status.Text=possibleMute?muteWarning+"请核对草稿，或点击麦克风按钮关闭。":"语音未确认，请核对草稿";return;
       }
       // End normally keeps the last successful reference. This command
       // was abandoned, so the next “点它” cannot reuse its hidden target.
       indicated=null;
        var retry=RetryNavigation(text);
        if(idle&&!possibleMute&&retry==null&&!BrowserFragment(text)&&OfferHeard(text,WebSearch.Suggest(text)))return;
        RejectVoiceInput(possibleMute?muteWarning+"请单独说“静音”或点击麦克风按钮。":
          BrowserIntent(text)||BrowserFragment(text)?"浏览器指令未听清，已停止。若要打开，请单独说“打开浏览器”。":
          retry!=null?"改口未确认，已停止。若要“"+retry+"”，请单独重说这一步。":
         WithoutAddress(text).Length<=3?"短句未听清，已停止操作，仍在收音。要关麦请说“静音”或点击麦克风按钮。":
         "语音未确认，已停止后续操作。请重说完整指令，或说“关闭麦克风”。");
     },replaceableOrder:order);
   };
   engine.CaptureSignal=queueAlert=>{
     int request=requestGeneration;
     int choices=queueAlert?ChoiceRevision:(engine.SignalChoices??ChoiceRevision);
     bool backlog=queueAlert||engine.CatchingUp;
     if(!backlog&&engine.SignalRequest.HasValue&&engine.SignalRequest.Value!=request)return;
     int stamp=engine.Revision;
     int generation;
     if(!engine.TryCaptureStamp(stamp,out generation))return;
     if(!queueAlert&&engine.SignalGeneration.HasValue&&engine.SignalGeneration.Value!=generation)return;
     int detected=ticks();
     var pulse=queueAlert?null:engine.SignalPulse;
     bool sameRequest=!engine.SignalRequest.HasValue||engine.SignalRequest.Value==request;
     long onsetOrder=System.Threading.Interlocked.Increment(ref issued);
     SpeechNotice.Post(engine,generation,request,null,backlog?(int?)null:choices,()=>{
       if(listener!=engine||request!=requestGeneration||!engine.SameCapture(generation))return;
       if(!queueAlert&&sameRequest&&!busy&&!speaking&&!voiceStarting&&choices==ChoiceRevision&&onsetOrder>cutoff){
         var lead=new SpeechLead{generation=generation,request=request,choices=choices,posted=detected,ticks=ticks,order=onsetOrder,pulse=pulse};
         if(lead.Current(engine)){speechLead=lead;SyncDisplay();}
       }
       if(backlog&&engine.Revision==stamp){
         // A latency reset retires the capture, including an already
         // queued stop, pause or mute. Let that newer control run first.
         if(speechActing&&!stopQueue.Supersedes(request,onsetOrder)&&!holdQueue.Supersedes(request,onsetOrder)){
           rejectDelayed(stamp);return;
         }
         speechEpoch++;clauseInFlight=null;
       }
       if(busy&&!paused&&(backlog||choices==ChoiceRevision)){Pause();Silence();}
     });
   };
   engine.Started=stamp=>{
     int generation;
     int request=requestGeneration;
     if(!engine.TryCaptureStamp(stamp,out generation))return;
     engine.InputAt(stamp);
     boundary.Started(stamp);
     if(boundary.Replaced(stamp,request))return;
     var atStart=new SpokenMarkSnapshot(engine.OnsetChoices);
     var atWindow=engine.OnsetWindow??engine.LatestWindow;
     SpeechNotice.Post(engine,generation,request,stamp,atStart.choices,()=>{
       if(listener!=engine||!engine.CurrentTranscript(stamp)||request!=requestGeneration)return;
       ForgetHeard();
       begin(stamp,atStart.choices!=ChoiceRevision);
       if(onsetMark==null)onsetMark=atStart;
       if(gate.origin==null)gate.origin=atWindow;
       if(atStart.choices!=ChoiceRevision)return;
       if(busy&&!paused){Pause();Silence();}
     });
   };
   engine.Failed=e=>SpeechNotice.Device(engine,()=>{
     if(listener!=engine)return;
     VoiceFailureNotice("语音不可用 · "+e.Message);
   });
   // A stop must overtake queued partials. Its final can clear gate.discard,
   // so also reject earlier callbacks by sequence when the queue drains.
   engine.Transcript=(text,final,stamp)=>{
     int request=requestGeneration,packetMark;
     int edits=engine.InputAt(stamp,out packetMark);
     if(stamp==engine.Revision)engine.HeardInput();
     // Check on the producer side. The urgent mute callback can overtake
     // every ordinary partial when the UI dispatcher has a backlog.
     bool mute=text=="静音"||text=="关闭麦克风";
     var parsed=new SpeechInput(text);
     // Conflicts are sticky within a segment. Once a conflict has been
     // published, later partials cannot undo it. A standalone control
     // never clears earlier evidence in this segment.
     bool checkPartial=!final&&stamp==engine.Revision&&!PlainInterrupt(text);
     if(checkPartial&&System.Threading.Interlocked.Read(ref muteConflictStamp)!=stamp&&MuteConflict(ref parsed))
       System.Threading.Interlocked.Exchange(ref muteConflictStamp,stamp);
     if(!draftOnly&&checkPartial&&stamp==engine.Revision&&
        System.Threading.Interlocked.Read(ref launchConflictStamp)!=stamp&&parsed.LaunchConflict)
       System.Threading.Interlocked.Exchange(ref launchConflictStamp,stamp);
     if(!draftOnly&&final&&System.Threading.Interlocked.Read(ref launchConflictStamp)==stamp){
       if(BrowserIntent(text)&&(BrowserTail(text)!=null||WebSearch.Intent(text))){
         rejectSegment(stamp,RejectedSpeech.BrowserConflict);return;
       }
       int changes;
       if(AppQuery.First(text)!=null||parsed.Application(out changes)!=null){rejectSegment(stamp,RejectedSpeech.AppConflict);return;}
     }
     if(final&&mute&&System.Threading.Interlocked.Read(ref muteConflictStamp)==stamp){
       rejectSegment(stamp,RejectedSpeech.MuteConflict);return;
     }
     // The portable recognizer can drop the leading verb while rescoring
     // "输入点击提交" or "搜索保存". Keep that intent on the decoder
     // thread, even if a final overtakes the preview on the UI dispatcher.
     // A stop or pause remains available at every point.
     var controlSyntax=new SpeechControl(text);
     string control=controlSyntax.For(text);
     string suggestion=null;
     if(draftOnly&&boundary.Replaced(stamp,request))return;
     var fragment=draftOnly?SpeechBoundary.Decision.Pass:boundary.ObserveInput(ref parsed,final,stamp,mute||control!="",out suggestion,controlSyntax:controlSyntax);
     if(fragment==SpeechBoundary.Decision.Ignore)return;
     if(final&&!mute&&control==""&&engine.SegmentDelayed(stamp)){
       engine.DelayedReview(stamp);return;
     }
     if(fragment==SpeechBoundary.Decision.UpdateQuestion){reject(stamp,RejectedSpeech.QuestionEdit,text,suggestion);return;}
     if(fragment==SpeechBoundary.Decision.UpdateDraft){reject(stamp,RejectedSpeech.DraftEdit,text,suggestion);return;}
     if(fragment==SpeechBoundary.Decision.UpdateApplication){reject(stamp,RejectedSpeech.ApplicationEdit,text,suggestion);return;}
     if(fragment==SpeechBoundary.Decision.UpdatePreview){reject(stamp,RejectedSpeech.SearchEdit,text,suggestion);return;}
     if(fragment==SpeechBoundary.Decision.Reject){reject(stamp,RejectedSpeech.Fragment,text,suggestion);return;}
     if(!draftOnly&&!mute&&control.Length==0&&stamp==engine.Revision){
       if(UncertainPolarity(text)||System.Threading.Interlocked.Read(ref polarityStamp)==stamp){
         if(final)rejectSegment(stamp,RejectedSpeech.PolarityConflict);
         else System.Threading.Interlocked.Exchange(ref polarityStamp,stamp);
         return;
       }
       var mode=parsed.Literal;
       if(lostLiteral(parsed,stamp,final,mode)){
         if(final)rejectSegment(stamp,RejectedSpeech.LiteralConflict);
         return;
       }
       if(final&&WebSearch.Suggest(text)!=null){engine.Uncertain(text,stamp);return;}
       if(final&&parsed.Possible){rejectSegment(stamp,RejectedSpeech.LiteralConflict);return;}
       if(!final&&mode==LiteralMode.Write)System.Threading.Interlocked.Exchange(ref writingStamp,stamp);
       if(!final&&mode==LiteralMode.Search)System.Threading.Interlocked.Exchange(ref searchStamp,stamp);
       if(!final&&mode==LiteralMode.Edit)System.Threading.Interlocked.Exchange(ref editingStamp,stamp);
     }
     if(fragment==SpeechBoundary.Decision.Wait&&(final||stamp!=engine.Revision))return;
     int choices=ChoiceRevision;
     int posted=ticks();
     int backlogEpoch=engine.BacklogEpoch;
     long order=System.Threading.Interlocked.Increment(ref issued);
     bool interrupt=control!=""||final&&mute;
     var postedWindow=engine.LatestWindow;
     var postedMark=final&&!interrupt?new SpokenMarkSnapshot():null;
     int generation=0;
     var syntax=draftOnly||interrupt?default(SpeechRevision):new SpeechRevision(parsed);
     bool repair=!draftOnly&&!interrupt&&syntax.For(text)!=null;
     if((interrupt||repair)&&!engine.TryCaptureStamp(stamp,out generation))return;
     if(control=="stop")stopQueue.Publish(generation,request,order);
     else if(interrupt)holdQueue.Publish(generation,request,order);
     // Keep ALL parts of a numbered response in FIFO order. An urgent
     // corrected final must not skip a quoted or conflicting earlier choice.
     bool orderedChoice=!draftOnly&&activeChoices!=null&&!interrupt&&!mute;
     bool urgent=!orderedChoice&&(interrupt||mute||repair||!draftOnly&&WindowCorrectionHeard(text));
     bool delayed=engine.SegmentDelayed(stamp);
     var priority=urgent?System.Windows.Threading.DispatcherPriority.Send:System.Windows.Threading.DispatcherPriority.Background;
     Action deliver=()=>{
       if(listener!=engine||request!=requestGeneration||speaking||order<cutoff)return;
       if(!interrupt&&!mute&&(stopQueue.Supersedes(request,order)||holdQueue.Supersedes(request,order)))return;
       // A queued stop can outlive a natural phrase boundary. Never extend
       // this exception to an action, a correction, a resume or a draft.
       if(interrupt ? !engine.SameCapture(generation) : !engine.CurrentTranscript(stamp))return;
       // Closing the listener retires every queued callback, including a
       // later stop. Honor both before invalidating this capture and keep
       // any warning about an action that may already have been sent.
       if(final&&mute&&stopQueue.Supersedes(request,order)){
         Stop(false);
         if(listener==engine)Mute();
         return;
       }
       if(control=="pause"&&stopQueue.Supersedes(request,order))return;
       // Dictation must not turn into a command if the user clears the
       // draft while decoding. Even an edit followed by undo retires it.
       if(!interrupt&&edits!=inputChanges){
         if(final){
           cutoff=order;
           if(stamp==segment){CancelSpeech();gate=new VoiceGate();onsetMark=null;}
           if(!busy){status.Text="输入内容已修改，已忽略上一句语音";resultVisible=true;}
         }
         return;
       }
       if(final&&speechLead!=null&&speechLead.order<=order)speechLead=null;
       if(urgent)cutoff=order;
       begin(stamp,!interrupt&&choices!=ChoiceRevision);
       if(draftOnly){
         if(!interrupt&&drafted==stamp)return;
         if(!interrupt&&(delayed||engine.CatchingUp||backlogEpoch!=engine.BacklogEpoch||Offline.Late(posted,ticks()))){
           if(final)rejectDelayed(stamp);
           return;
         }
         if(final){cutoff=order;drafted=stamp;}
         DraftSpeech(gate,text,final,controlSyntax);return;
       }
       // A spoken number belongs to the choices visible when the user
       // started speaking. Do not reuse it for another list or a mark.
       if(!interrupt&&!gate.PendingControl&&staleChoice(stamp,choices)){
         cutoff=order;
         if(final){onsetMark=null;gate=new VoiceGate();}
         return;
       }
       if(!interrupt&&gate.LostWindow(engine,postedWindow,final)){
         cutoff=order;
         if(final)onsetMark=null;
         return;
       }
       if(final){
         var start=onsetMark;onsetMark=null;
         if(postedMark!=null&&!gate.PendingControl&&input.Text.Length==0&&windowNumbers==null&&
            (packetMark!=SpeechMarkId||postedMark.Changed()||start!=null&&start.Changed())&&StartsWithReference(text,syntax)){
           cutoff=order;
           ResetSpeechState();gate=new VoiceGate();
           if(!busy&&!NeedsResultCheck()){status.Text="标记已变化，请重新指定目标。";resultVisible=true;}
           return;
         }
       }
       if(fragment==SpeechBoundary.Decision.Wait){
         // Keep captions and the stop button responsive without giving
         // provisional text to Partial or its asynchronous continuations.
         if(!gate.PendingControl&&bar.IsVisible&&input.Text.Length==0&&!delayed&&!engine.CatchingUp&&
            backlogEpoch==engine.BacklogEpoch&&!Offline.Late(posted,ticks())){
           provisionalCaption=true;Caption(text);SyncDisplay();
         }
         return;
       }
       provisionalCaption=false;
       if(observed!=null)observed(text,final);
       // Keep decoding control words and corrections. Never launch old
       // partials or submit an outdated command while the queue drains.
       if((delayed||engine.CatchingUp||backlogEpoch!=engine.BacklogEpoch||Offline.Late(posted,ticks()))&&
          (!urgent||final&&!interrupt)){
         if(final)rejectDelayed(stamp);
         return;
       }
       SpeechEvent(gate,text,final,syntax,controlSyntax);
     };
     if(interrupt){
       // The decoder has already published each stop/hold and advanced
       // InputEpoch. The spelling of a growing veto may change while
       // the interrupted action and its control kind remain identical.
       // A standalone stop or cancel is distinct from a growing veto
       // and from other explicit stop commands in the same segment.
       if(!final){
         deliver=partials.Queue(deliver,order,stamp,request,choices,backlogEpoch,seq,postedWindow,
           delayed,false,control=="stop"&&ExactStop(text)?text:control);
         if(deliver==null)return;
       }
       SpeechNotice.Post(engine,generation,request,null,null,deliver,heard:true,
         stopOrder:control=="stop"?order:0,holdOrder:control=="stop"?0:order);
     }
     else if(repair&&edits==inputChanges){
       // Identical adjacent partials carry no new correction evidence.
       // Never merge a changed target, a numbered response or a final.
       if(!final&&!orderedChoice){
         deliver=partials.Queue(deliver,order,stamp,request,choices,backlogEpoch,seq,postedWindow,
           delayed,fragment==SpeechBoundary.Decision.Wait,text);
         if(deliver==null)return;
       }
       SpeechNotice.Post(engine,generation,request,stamp,choices,deliver,priority,heard:true,replaceableOrder:order,retireOnHold:true);
     }
     else{
       // Quoted window choices carry a veto into the final. Keep them
       // ordered even if the quotation disappears on the next partial.
       if(!final&&!urgent&&ReplaceableCaption(engine,text,draftOnly,fragment==SpeechBoundary.Decision.Wait)){
         deliver=partials.Queue(deliver,order,stamp,request,choices,backlogEpoch,seq,postedWindow,
           delayed,fragment==SpeechBoundary.Decision.Wait);
         if(deliver==null)return;
       }
       SpeechNotice.Result(engine,request,stamp,choices,edits,priority,deliver,replaceableOrder:mute?0:order);
     }
   };
 }
 static void PrepareVoice(Offline engine){
   WireVoice(engine,starting:true);
   Btn("mic").Background=Brushes.DodgerBlue;Btn("mic").ToolTip="取消开启麦克风";
   var brand=(TextBlock)bar.FindName("brand");
   brand.Text=preparingVoice;
   if(!busy&&pending==null&&windowNumbers==null&&!Shown("controls"))status.Text=preparingVoice;
   engine.Listening=()=>SpeechNotice.Device(engine,()=>{
     if(listener!=engine||engine.Stopped||!voiceStarting)return;
     voiceStarting=false;
     Btn("mic").ToolTip="关闭麦克风";
     brand.Text=draftingVoice?"● 只写草稿":"● 正在听";
     if(Shown("live")&&((TextBlock)bar.FindName("transcript")).Text==preparingVoice)
       Caption(VoiceCaption);
     if(status.Text==preparingVoice)
       status.Text=draftingVoice?"语音只写草稿 · 请核对后手动发送":"请说话 · 说“停止”中止任务，或说“静音”关闭麦克风";
   });
 }
 static void VoiceFailed(Offline engine,Exception e){
   if(listener!=engine)return;
   if(e is Offline.VoiceIntegrityException){voiceNeedsRepair=true;VoiceFailureNotice(e.Message);}
   else VoiceFailureNotice("语音不可用 · "+e.Message+"，也可以在输入框按 Win + H。");
 }
 static void VoiceFailureNotice(string message){
   Stop(false);Mute();resultVisible=true;
   if(NeedsResultCheck())message=interruptedResult=interruptedResult+" · "+message;
   status.Text=message;
 }
 // Closing the mic invalidates callbacks immediately, but a native load or
 // decode may still be returning. Include disposal in the exclusive period
 // so a rapid reopen never loads two models or contends for one device.
 static readonly System.Threading.SemaphoreSlim voiceSlot=new System.Threading.SemaphoreSlim(1,1);
 static async System.Threading.Tasks.Task RunVoiceSession(Offline engine,Action run,Action release,int timeoutMs=3200){
   bool entered=false;
   var timer=System.Diagnostics.Stopwatch.StartNew();
   try{
     while(!engine.Stopped){
       int remaining=timeoutMs-(int)timer.ElapsedMilliseconds;
       if(remaining<=0)throw new TimeoutException("上一次语音仍在关闭，请稍后再试");
       entered=await voiceSlot.WaitAsync(Math.Min(remaining,50)).ConfigureAwait(false);
       if(!entered)continue;
       if(engine.Stopped)return;
       if(timer.ElapsedMilliseconds>=timeoutMs)throw new TimeoutException("上一次语音仍在关闭，请稍后再试");
       run();
       return;
     }
   }finally{
     try{release();}
     finally{if(entered)voiceSlot.Release();}
   }
 }
 static async void Voice(){
   CloseGuide(false);
   Panel("options",false);
   if(listener!=null){CloseMicrophone();return;}
   if(SpeechAssets.Portable&&(downloading!=null||!SpeechInstalled)){OfferVoiceDownload();return;}
   bool draftOnly=Check("voiceDraft");
   if(!busy&&!draftOnly)FollowApp();
   string policy=SpeechAssets.Portable?"说话时只预览，定稿后才自动导航。停止和暂停可随时打断。":"启用自动导航后可提前切换标签、滚动或切换到已点名的窗口。";
   if(draftOnly)policy="语音只写草稿，核对后手动发送。可随时说停止、暂停或关闭麦克风。";
   if(System.Windows.MessageBox.Show(bar,"开启后，本机将连续识别语音。"+policy+"需要模型处理的任务会提交给 DSH。"+Scope()+"。点击麦克风可关闭。","连续语音",System.Windows.MessageBoxButton.OKCancel,System.Windows.MessageBoxImage.None,System.Windows.MessageBoxResult.Cancel)!=System.Windows.MessageBoxResult.OK)return;
   resultVisible=false;Silence();
   var engine=new Offline();
   PrepareVoice(engine);
   try{await System.Threading.Tasks.Task.Run(()=>RunVoiceSession(engine,engine.Run,engine.Dispose));}
   catch(Exception e){VoiceFailed(engine,e);}
 }
}
