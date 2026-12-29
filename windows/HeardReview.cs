using System;
using System.Text.RegularExpressions;

partial class Dive {
 // A low-confidence transcript is never a pending action. The only way
 // to reuse it is to deliberately copy the visible suggestion into input.
 sealed class HeardReview {
   internal readonly string prompt,draft;
   internal DateTime until=DateTime.UtcNow.AddSeconds(60);
   internal readonly int shown=Environment.TickCount;
   internal bool Live(int now){return SelectionPlan.ReviewLive(shown,now,until,DateTime.UtcNow);}
   readonly SpeechSource source=new SpeechSource(listener);
   readonly int request=requestGeneration;
   readonly SpeechWindow origin;
   internal HeardReview(string raw,string suggestion,SpeechWindow origin){
     this.origin=origin;
     draft=suggestion??raw;
     prompt="未执行。听到「"+raw+"」"+(suggestion==null?"":"\n可能是「"+draft+"」")+
       "\n请重说，或在 60 秒内点下方按钮核对文字。";
   }
   internal bool Current(bool editing=false){
     var owner=listener;
     if(owner==null||!source.Current||request!=requestGeneration||busy||pending!=null||!Live(Environment.TickCount))return false;
     if(origin!=null&&(owner.LatestWindow!=origin||editing&&owner.ReadWindow(origin)!=origin||owner.LatestWindow!=origin))return false;
     return heardReview==this&&source.Current&&request==requestGeneration&&!busy&&pending==null&&
       Live(Environment.TickCount)&&input.Text.Length==0&&status.Text==prompt&&!Shown("options")&&
       Shown("editHeard")&&!Shown("controls");
   }
 }
 static HeardReview heardReview;
 static void ForgetHeard(){
   var old=heardReview;
   if(old==null)return;
   heardReview=null;Panel("editHeard",false);
   if(status.Text==old.prompt){status.Text="";resultVisible=false;}
 }
 static void EditHeard(){
   var review=heardReview;
   if(review==null)return;
   bool valid=review.Current(true);
   if(heardReview!=review)return;
   ForgetHeard();
   if(!valid)return;
   requestGeneration++;
   listener.Interrupt();
   CancelSpeech();
   input.Text=review.draft;
   input.CaretIndex=input.Text.Length;
   status.Text="请核对文字，回车发送";
 }
 static bool OfferHeard(string raw,string suggestion,bool stopped=false,SpeechWindow origin=null){
   if(listener==null||busy||input.Text.Length!=0||windowNumbers!=null||Shown("options")||
      raw.Length<4||raw.Length>256||SpokenControl(raw)!=""||IsResume(raw)||EndpointInterrupt(raw)||
      SensitiveField(raw)||HasLocalFiles(raw)||Regex.IsMatch(raw,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|://|麦克风|关麦|静音")||
      bar.FindName("editHeard")==null)return false;
   if(suggestion==null&&(WebSearch.Possible(raw)||BrowserIntent(raw)&&WebSearch.Parse(raw)==null&&BrowserTail(raw)==null))return false;
   if(!stopped)End("");
   heardReview=new HeardReview(raw,suggestion,origin);
   status.Text=heardReview.prompt;resultVisible=true;
   Btn("editHeard").Content=suggestion==null?"编辑原句":"编辑建议";
   Panel("editHeard",true);
   return true;
 }
 // In noise, 不要 can be decoded as 我要 throughout the utterance. Don't
 // infer permission, and don't propose a positive version for approval.
 static bool UncertainPolarity(string text){
   if(String.IsNullOrEmpty(text)||text.IndexOf('我')<0||text.IndexOf('要')<0)return false;
   var command=SpeechRequestBody(Normal(OutsideSpeechQuotes(text)));
   if(!command.Contains("我要"))return false;
   command=NavigationControlTail(command)??command;
   if(!command.StartsWith("我要",StringComparison.Ordinal)||UncertainMutePrefix(command))return false;
   var tail=SpeechRequestBody(command.Substring(2));
   return WebSearch.Intent(tail)||WebSearch.Possible(tail)||Regex.IsMatch(tail,"^(?:"+actionVerbs+"|"+navigationVerbs+"|"+
     writingVerbs+"|"+searchVerbs+"|关闭|付款|支付|运行|安装|上传|下载|分享|发布|继续|清空|退出)");
 }
}
