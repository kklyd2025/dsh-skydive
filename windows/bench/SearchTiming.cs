using System;
using System.Text.RegularExpressions;

// Bench-only. The disposable copy reuses NavigationTail's floor, onset,
// gap and backlog tests, separately from navigation and interrupt control.
sealed partial class Offline {
 internal sealed partial class NavigationTail {
   internal bool SearchOnly;
   internal int stable;
   internal int tailMs{get{return tail/16;}}
   string prefix;
   internal void ClearSearch(){
     Reset();stable=0;prefix=null;
   }
   internal bool SearchDue(string word,string prior,double rms,int peak,int count){
     if(word!=prior){
       stable=0;
       if(word.Length==0){blocked=true;return false;}
       if(prefix==null){
         foreach(string start in new[]{"用百度搜索","用必应搜索","用浏览器搜索","打开浏览器搜索"}){
           if(start.StartsWith(word,StringComparison.Ordinal)&&word!=start)return false;
           if(word.StartsWith(start,StringComparison.Ordinal)){prefix=start;break;}
         }
       }
       if(prefix==null||!word.StartsWith(prefix,StringComparison.Ordinal)){
         blocked=true;return false;
       }
       string term=word.Substring(prefix.Length);
       if(term.Length>24||Regex.IsMatch(term,@"[^\u4e00-\u9fff]|不|别|停|改|换|取消|算了|然后|提交|支付|付款|输入|打开|关闭|点|搜索|接着|之后|并|再|部队")){
         blocked=true;return false;
       }
       candidate=null;
       if(term.Length>=3){
         var plan=Dive.WebSearch.Parse(word);
         if(plan!=null&&!plan.corrected&&plan.question.Length==0&&plan.transfer==null&&plan.query==term)candidate=word;
       }
     }else stable=Math.Min(32000,stable+count);
     tail=Matches(rms,peak)?Math.Min(32000,tail+count):0;
     return candidate!=null&&stable>=4800&&tail>=Dive.quietNavigationSamples;
   }
 }
 readonly NavigationTail searchTrial=new NavigationTail{SearchOnly=true};
 readonly bool forceTrial=Environment.GetEnvironmentVariable("SKYDIVE_BENCH_WEB_ENDPOINT")=="trial";
 public string SearchTiming;
 void TrySearchEnd(bool onset,ref int state,ref string text,int stamp,CaptureQueue queue,int arrival,double rms,int peak,int samples){
   if(state!=0||queue==null||!portable)return;
   if(!searchTrial.Due(onset,text,previous,CatchingUp,BacklogEpoch,rms,peak,samples)||
      stamp!=Revision||CatchingUp||!queue.ReadyForEndpoint(arrival)||SearchTiming!=null)return;
   int epoch=BacklogEpoch;
   SearchTiming=(forceTrial?"trial":"natural")+"/"+searchTrial.tailMs+"/"+(searchTrial.stable/16)+"/"+text;
   if(!forceTrial)return;
   var elapsed=System.Diagnostics.Stopwatch.StartNew();
   text=FinishPacket();
   bool ok=NavigationTail.Agrees(previous,text,scoredWords,confidence)&&epoch==BacklogEpoch&&
     !CatchingUp&&stamp==Revision&&queue.StillQuiet(arrival,searchTrial);
   SearchTiming+="/"+text+"/"+confidence.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)+"/"+elapsed.ElapsedMilliseconds+"/"+(ok?"agree":"rejected");
   if(!ok&&!Dive.EndpointInterrupt(text))text="";
   state=1;
 }
}
