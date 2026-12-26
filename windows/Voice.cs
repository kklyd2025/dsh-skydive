using System;
using System.Linq;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Windows.Controls;
using System.Windows.Media;

partial class Dive {
 static Offline listener;
 static System.Media.SoundPlayer speaker;
 static int speechToken;
 static bool speaking;
 static void Mute(){
   CancelSpeech();
   var old=listener;listener=null;voiceLevel=0;
   if(old!=null){old.Stop();}
   Btn("mic").Background=Brushes.Transparent;
   ((TextBlock)bar.FindName("brand")).Text="Skydive";
   Btn("mic").ToolTip="连续语音 · Ctrl + D";
 }
 static void ReleaseSpeaker(){
   if(speaker==null)return;
   var stream=speaker.Stream;
   speaker.Stop();speaker.Dispose();speaker=null;
   if(stream!=null)stream.Dispose();
 }
 static void Silence(){speechToken++;ReleaseSpeaker();speaking=false;}
 static async System.Threading.Tasks.Task<byte[]> Synthesize(string text){
   try{return await System.Threading.Tasks.Task.Run(()=>LocalSpeech.Synthesize(text));}catch{}
   try{return await NativeSpeech(text);}catch{}return await System.Threading.Tasks.Task.Run(()=>FallbackVoice.Wav(text));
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
   try{
     speaking=true;var bytes=await Synthesize(msg);
     if(token!=speechToken)return;
     ReleaseSpeaker();
     speaker=new System.Media.SoundPlayer(new System.IO.MemoryStream(bytes));speaker.Play();
   }catch{if(token==speechToken)status.Text+=" · 本机朗读不可用";}
   finally{if(token==speechToken)speaking=false;}
 }
 static bool IsStop(string text){
   return new[]{"停止","不要继续","停滞","停下","停","取消","别动","停止操作","停止任务","马上停止"}.Contains(Normal(text));
 }
 static bool IsPause(string text){
   return new[]{"暂停","先停一下","等一下","暂停一下","暂停任务","暂停操作"}.Contains(Normal(text));
 }
 // Only voice accepts a control clause mid-sentence. Never interpret a
 // button label such as “点击停止” or a quoted field value as an interrupt.
 static string OutsideSpeechQuotes(string text){
   const string open="“「『‘\"";
   const string close="”」』’\"";
   if(String.IsNullOrEmpty(text)||text.IndexOfAny((open+close).ToCharArray())<0)return text;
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
 static string SpokenControl(string text){
   var clean=Normal(OutsideSpeechQuotes(text)).Trim('。','！','？','，',',','.','!','?');
   var clauses=System.Text.RegularExpressions.Regex.Split(clean,@"(?:然后|接着|之后|并且|不对|算了|[，。！？,!?])");
   foreach(var part in clauses){
     if(IsStop(part)||part=="先别动"||part=="别执行了"||part=="不用了")return "stop";
   }
   if(clauses.Any(part=>IsPause(part)||part=="等一等"||part=="停一下"))return "pause";
   return "";
 }
 static string SpokenReference(string text){
   var normalized=Normal(text).Replace('他','它').Replace('她','它');
   if(System.Text.RegularExpressions.Regex.IsMatch(normalized,@"^(?:请)?(?:帮我)?(?:再)?(?:点一下|点击|点)它$"))return "点它";
   return SwitchGoal(normalized).HasValue?normalized:text;
 }
 // Return null for normal recognition. Empty means the correction is incomplete.
 static string NumberHint(string text,bool final=true){
   if(String.IsNullOrEmpty(text)||text.IndexOfAny(new[]{'“','”','「','」','"'})>=0)return null;
   string word=Normal(text);
   if(System.Text.RegularExpressions.Regex.IsMatch(word,@"^(?:在|带)点[它他她]$"))return final?"再点它":null;
   int cut=word.IndexOf("部队",StringComparison.Ordinal);
   if(cut<=0)return null;
   string before=word.Substring(0,cut).TrimEnd('，',',');
   if(Ordinal(before)==0||!System.Text.RegularExpressions.Regex.IsMatch(before,@"^(?:请)?(?:帮我)?(?:点|选)"))return null;
   string after=word.Substring(cut+2).TrimStart('，',',');
   return Ordinal(after)!=0?after:"";
 }
 static bool RevisionCommand(string text){
   const string step=@"(?:(?:打开|进入|选择)(?:设置|帮助|主页|首页|下一页|上一页)|向[上下]滚动)";
   return RefersToMark(SpokenReference(text))||
     System.Text.RegularExpressions.Regex.IsMatch(text,"^(?:请)?(?:帮我)?"+step+"(?:(?:然后|接着|之后|并且)"+step+")*$");
 }
 static string RevisionTail(string text){
   if(text==null||text.IndexOfAny(new[]{'“','”','「','」','"'})>=0)return null;
   var matches=System.Text.RegularExpressions.Regex.Matches(text,@"(?:不对|算了|说错了)[\s，,。]*(?:改成|改为|换成)");
   if(matches.Count==0){
     // A bare correction cancels the previous action before the replacement is complete.
     // Only reinterpret a bounded navigation or switch command, never arbitrary dictation.
     var direct=System.Text.RegularExpressions.Regex.Match(Normal(text),@"^(.*?)[，,。！!]*(?:不对|说错了|算了)[，,。！!]*(.*)$");
     if(direct.Success){
       var before=direct.Groups[1].Value;
       var after=direct.Groups[2].Value;
       if(before.Length==0||RevisionCommand(before))return RevisionCommand(after)?after:"";
     }
     // Both local recognizers may return 部队 for 不对. Never reinterpret
     // arbitrary dictation, game labels or write commands on this homophone.
     const string navigation=@"(?:请)?(?:帮我)?(?:打开|进入|点击|选择)(?:设置|帮助|主页|首页|下一页|上一页)";
     var alternative=System.Text.RegularExpressions.Regex.Match(text,"^"+navigation+"部队(?:改成|改为|换成)("+navigation+")[。！]?$");
     return alternative.Success?alternative.Groups[1].Value:null;
   }
   var lastMatch=matches[matches.Count-1];
   return text.Substring(lastMatch.Index+lastMatch.Length).Trim(' ','，',',','。','！');
 }
 static bool IsResume(string text){
   return new[]{"继续","接着来","继续执行","继续任务","恢复任务"}.Contains(Normal(text));
 }
 // A partial stop consumes the rest of the utterance, even if rescoring disagrees.
 sealed class VoiceGate {
   public bool changed;
   bool discard,correcting;
   // A rescored final must still contain the correction before we switch windows.
   bool revisingWindow;
   int revisedNumber;
   public string WindowAnswer(string text,bool final){
     string choice,next;
     bool valid=SplitWindowAnswer(text,out choice,out next);
     var tail=WindowRevision(choice);
     if(!final){
       if(WindowCorrectionHeard(text))revisingWindow=true;
       if(!String.IsNullOrEmpty(tail))revisedNumber=WindowNumber(tail);
       return null;
     }
     var answer=tail??choice;
     if(!valid||revisingWindow&&(tail==null||revisedNumber!=0&&WindowNumber(tail)!=revisedNumber))answer="";
     if(answer.Length!=0&&next.Length!=0)answer+="然后"+next;
     revisingWindow=false;revisedNumber=0;
     return answer;
   }
   public bool Correct(ref string text,bool final){
     var replacement=RevisionTail(text);
     if(replacement==null&&!correcting)return false;
     if(!correcting){Stop(false,true);correcting=true;}
     status.Text="已打断 · 等待改口后的指令";
     if(!final)return true;
     correcting=false;
     if(String.IsNullOrWhiteSpace(replacement)){indicated=null;status.Text="已打断，请重新说一遍";return true;}
     text=replacement;return false;
   }
   bool holding;
   public bool Hold(string text,bool final){
     bool pause=holding||SpokenControl(text)=="pause";
     if(pause){correcting=revisingWindow=false;revisedNumber=0;}
     holding=pause&&!final;
     return pause;
   }
   public bool Consume(string text,bool final){
     bool stop=discard||SpokenControl(text)=="stop";
     if(stop){holding=correcting=revisingWindow=false;revisedNumber=0;}
     discard=stop&&!final;
     return stop;
   }
 }
 static void WireVoice(Offline engine,Action<string,bool> observed=null){
   listener=engine;
   Caption("正在听…");
   var gate=new VoiceGate();
   int segment=engine.Revision;
   Action<int> begin=stamp=>{
     if(stamp==segment)return;
     segment=stamp;CancelSpeech();gate=new VoiceGate();
   };
   engine.Volume=level=>voiceLevel=level;
   engine.Immediate=text=>SpokenControl(text)!=""||text=="静音"||text=="关闭麦克风";
   Action<int> rejectDelayed=stamp=>{
     if(listener!=engine||engine.Revision!=stamp)return;
     engine.Interrupt(true);Stop(false);status.Text="语音识别延迟，请重新说一遍";
   };
   engine.DelayedReview=stamp=>bar.Dispatcher.BeginInvoke(new Action(()=>rejectDelayed(stamp)));
   engine.EarlyVoice=()=>{
     int ticket=seq;
     bool backlog=engine.CatchingUp;
     int stamp=engine.Revision;
     bar.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send,new Action(()=>{
       if(listener!=engine)return;
       if(backlog&&engine.Revision==stamp){
         if(speechActing){rejectDelayed(stamp);return;}
         speechEpoch++;clauseInFlight=null;
       }
       if(listener==engine&&ticket==seq&&busy&&!paused){Pause();Silence();}
     }));
   };
   engine.Started=stamp=>bar.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send,new Action(()=>{
     if(listener!=engine||engine.Revision!=stamp)return;
     begin(stamp);
     if(busy&&!paused){Pause();Silence();}
   }));
   engine.Failed=e=>bar.Dispatcher.BeginInvoke(new Action(()=>{
     if(listener!=engine)return;
     Stop();Mute();End("语音复核失败，已停止 · "+e.Message);
   }));
   // A stop must overtake queued partials. Its final can clear gate.discard,
   // so also reject earlier callbacks by sequence when the queue drains.
   long issued=0,cutoff=0;
   engine.Transcript=(text,final,stamp)=>{
     int backlogEpoch=engine.BacklogEpoch;
     long order=System.Threading.Interlocked.Increment(ref issued);
     bool urgent=SpokenControl(text)!=""||RevisionTail(text)!=null||WindowCorrectionHeard(text)||text=="静音"||text=="关闭麦克风";
     bool delayed=engine.CatchingUp;
     var priority=urgent?System.Windows.Threading.DispatcherPriority.Send:System.Windows.Threading.DispatcherPriority.Background;
     bar.Dispatcher.BeginInvoke(priority,new Action(()=>{
       if(listener!=engine||engine.Revision!=stamp||speaking||order<cutoff)return;
       if(urgent)cutoff=order;
       begin(stamp);
       if(observed!=null)observed(text,final);
       // Keep decoding control words and corrections. Never launch old
       // partials or submit an outdated command while the queue drains.
       if((delayed||engine.CatchingUp||backlogEpoch!=engine.BacklogEpoch)&&(!urgent||final&&!engine.Immediate(text))){
         if(final)rejectDelayed(stamp);
         return;
       }
       SpeechEvent(gate,text,final);
     }));
   };
 }
 static void Voice(){
   CloseGuide(false);
   Panel("options",false);
   if(listener!=null){Mute();status.Text="麦克风已关闭";return;}
   if(SpeechAssets.Portable&&!SpeechInstalled){OfferVoiceDownload();return;}
   if(!busy)FollowApp();
   if(System.Windows.MessageBox.Show(bar,"开启后，本机将连续识别语音，说话时先定位，启用自动导航后可提前切换标签和滚动，按名称切换窗口。整句自动提交给 DSH 模型。"+Scope()+"。点击麦克风可关闭。","连续语音",System.Windows.MessageBoxButton.OKCancel)!=System.Windows.MessageBoxResult.OK)return;
   resultVisible=false;Silence();
   var engine=new Offline();
   WireVoice(engine);
   Btn("mic").Background=Brushes.DodgerBlue;Btn("mic").ToolTip="关闭麦克风";
   ((TextBlock)bar.FindName("brand")).Text="● 正在听";
   status.Text="请说话 · 说“停止”中止任务，或说“静音”关闭麦克风";
   System.Threading.Tasks.Task.Run(()=>{
     try{engine.Run();}
     catch(Exception e){bar.Dispatcher.BeginInvoke(new Action(()=>{
       if(listener==engine){Stop(false);Mute();resultVisible=true;status.Text="语音不可用 · "+e.Message+"，也可以在输入框按 Win + H。";}
     }));}
     finally{engine.Dispose();}
   });
 }
}
