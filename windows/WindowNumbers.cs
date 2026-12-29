using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;

partial class Dive {
 sealed class WindowNumbers {
   public string label;
   public Shared[] items;
   public string[] captions;
   public DateTime until;
   public int ticket;
   readonly int request=requestGeneration,started=Environment.TickCount;
   readonly bool fixedScope=pinned;
   internal bool Live(int now){
     return request==requestGeneration&&pinned==fixedScope&&DateTime.UtcNow<until&&
       unchecked((uint)(now-started))<60000;
   }
   internal bool Current{get{return Live(Environment.TickCount);}}
   Shared[] original;
   Shared[] scope;
   string[] path,displayed;
   string command,query;
   IntPtr source;
   int sourceProcess,step;
   WindowTrail history;
   Rect?[] positions;
   Func<IntPtr,Rect> measure;
   public void Describe(List<Shared> hits,Func<IntPtr,Rect> bounds){
     command=task;query=label;step=leg;path=(string[])route.Clone();history=windowTrail;
     source=target;sourceProcess=pid;scope=shared.Select(CopyWindow).ToArray();
     items=hits.ToArray();
     original=hits.Select(CopyWindow).ToArray();
     captions=hits.Select(w=>Regex.Replace(w.name,@"[\p{Cc}\p{Cf}]"," ")).ToArray();
     var repeated=captions.GroupBy(x=>x).Where(g=>g.Count()>1).Select(g=>g.Key).ToArray();
     positions=new Rect?[items.Length];measure=bounds;
     for(int i=0;i<items.Length;i++){
       if(!repeated.Contains(captions[i]))continue;
       var box=bounds(items[i].handle);
       positions[i]=box;
       captions[i]+="  ·  左上角 ("+box.Left+", "+box.Top+")  ·  "+box.Width+" × "+box.Height;
     }
     if(captions.Distinct().Count()!=captions.Length)
       throw new InvalidOperationException("同名窗口的位置和尺寸相同，请先移开一个窗口再选择");
     displayed=(string[])captions.Clone();
   }
   // The accepted reply may deliberately replace the tail. Freeze the
   // old route only until that handoff, not across the new switch preview.
   internal bool Pending(){
     return ticket==seq&&Current&&query==label&&command==task&&step==leg&&history==windowTrail&&
       source==target&&sourceProcess==pid&&path!=null&&path.SequenceEqual(route)&&
       scope.Length==shared.Count&&!scope.Where((w,i)=>!SameWindow(w,shared[i])).Any();
   }
   public bool SamePosition(Shared selected){
     int index=Array.IndexOf(items,selected);
     if(index<0||original==null)return false;
     return SameWindow(original[index],selected)&&
       (!positions[index].HasValue||measure(selected.handle)==positions[index].Value);
   }
   public void Present(string hint="匹配到多个窗口。60 秒内点击标题，或说“第二个”"){
     status.Text=hint;
     for(int i=0;i<items.Length;i++){
       int number=i+1;
       string title=captions[i];
       var link=new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(number+"  "+title));
       link.Click+=delegate{
         if(windowNumbers==this&&input.Text.Length==0&&!SpeechNotice.Waiting()&&!PossibleOnset())
           AnswerWindowNumber(number.ToString());
       };
       status.Inlines.Add(new System.Windows.Documents.LineBreak());
       status.Inlines.Add(link);
     }
   }
   public bool StillListed(List<Shared> current){
     var snapshot=original;
     // Measuring another row may dispatch a command. Recheck every
     // displayed identity after the last native read, without further I/O.
     return Current&&current!=null&&items!=null&&items.Length==current.Count&&
       items.All(SamePosition)&&snapshot==original&&query==label&&displayed.SequenceEqual(captions)&&
       items.Length==current.Count&&items.Length==snapshot.Length&&
       !snapshot.Where((w,i)=>!SameWindow(w,items[i])||current.Count(row=>SameWindow(w,row))!=1).Any()&&Current;
   }
   public Shared Resolve(int number,List<Shared> current){
     if(!Pending()||!StillListed(current)||!Pending())
       throw new InvalidOperationException("窗口列表已变化或等待超时，请重新指定窗口");
     if(number<0&&number>=-items.Length)number=items.Length+number+1;
     return number>0&&number<=items.Length?items[number-1]:null;
   }
 }
 // The decoder only tests for a published list and reads its revision.
 // List contents and updates belong to the dispatcher.
 static volatile WindowNumbers activeChoices;
 static int choiceRevision;
 internal static int ChoiceRevision{get{return System.Threading.Volatile.Read(ref choiceRevision);}}
 static WindowNumbers windowNumbers{
   get{return activeChoices;}
   set{
     if(activeChoices==value)return;
     activeChoices=value;
     System.Threading.Interlocked.Increment(ref choiceRevision);
   }
 }
 static readonly char[] windowQuotes="“”「」『』‘’\"".ToCharArray();
 // Only attach explicit navigation to a numbered reply. Never treat a write,
 // a quoted string or an incomplete second clause as permission to switch.
 const string windowConnector=@"[，,。]*(?:然后|接着|之后|再帮我|并且|再(?=切回|切换回|返回|回到))[，,。]*";
 static bool WindowSteps(string remainder,out string tail){
   var parts=Regex.Split(remainder,windowConnector);
   tail=String.Join("然后",parts);
   return parts.All(p=>WindowReturn(ClauseCommand(p))!=ReturnTo.None||
     Regex.IsMatch(p,@"^(?:请)?(?:帮我)?(?:(?:打开|进入|选择)(?:设置|帮助|主页|首页|下一页|上一页)|[向往][上下]滚动)$"));
 }
 static bool SplitWindowAnswer(string text,out string choice,out string tail){
   choice=text;tail="";
   // Normal strips outer quotation marks. Preserve literal dictation, but
   // never consume a quoted ordinal as permission to switch applications.
   int quote=text.IndexOfAny(windowQuotes);
   if(quote>=0){
     var prefix=Normal(text.Substring(0,quote));
     return prefix.Length>0&&!Regex.IsMatch(prefix,@"^(?:第|最后一|[0-9一二两三四五六七八九十零]|不对|说错了|算了)")&&
       !ReverseWindowLead(prefix)&&WindowNumber(prefix)==0;
   }
   var clean=Normal(text);
   var split=Regex.Match(clean,windowConnector);
   if(!split.Success)return true;
   var head=clean.Substring(0,split.Index);
   if(WindowNumber(head)==0&&WindowRevision(head)==null)return true;
   choice=head;
   return WindowSteps(clean.Substring(split.Index+split.Length),out tail);
 }
 static void ContinueWindowRoute(string tail){
   if(tail.Length==0)return;
   // Keep the completed prefix. An explicit follow-up replaces the remaining
   // instructions, so a repeated request cannot execute the same action twice.
   var next=Clauses(tail);
   if(Math.Max(leg,steps.Count)+1+next.Length>24)throw new InvalidOperationException("本次切换和后续操作超过 24 步，请分开指定");
   route=route.Take(leg+1).Concat(next).ToArray();
   task=String.Join("然后",route);
 }
 // Vosk can mishear the ordinal itself ("的一个窗口部队"). A partial
 // marker can veto a stale final, but never authorizes a selection.
 const string numberEdit=@"(?:不对|说错了|算了|部队|再(?=改成|改为|换成))";
 // Scan the same ASCII-space-free sequence as Normal without copying a
 // growing partial. Edge punctuation cannot occur inside these markers.
 // Window choices require a complete numberEdit. The general parser must
 // also see unfinished 再改 and the ambiguous navigation homophone 补电.
 static bool RevisionMarker(string text,bool windowOnly){
   if(String.IsNullOrEmpty(text))return false;
   char previous='\0',earlier='\0';
   foreach(char c in text){
     if(c==' ')continue;
     if(previous=='不'&&c=='对'||previous=='部'&&c=='队'||
        c=='了'&&(previous=='算'||earlier=='说'&&previous=='错')||
        earlier=='再'&&(previous=='改'&&(c=='成'||c=='为')||previous=='换'&&c=='成')||
        !windowOnly&&(previous=='再'&&c=='改'||previous=='补'&&c=='电'))return true;
     earlier=previous;previous=c;
   }
   return false;
 }
 static bool WindowCorrectionHeard(string text){
   return RevisionMarker(text,true);
 }
 static string WindowRevision(string text){
   if(!WindowCorrectionHeard(text)||text.IndexOfAny(windowQuotes)>=0)return null;
   var parts=Regex.Split(Normal(text),@"[，,。！!]*"+numberEdit+@"[，,。！!]*(?:(?:改成|改为|换成)[，,。！!]*)?");
   if(parts.Length==1||parts[0].Length!=0&&WindowNumber(parts[0])==0)return null;
   if(text.Contains("算了")||parts.Length>5)return "";
   if(parts[0].Length==0&&Normal(text).StartsWith("部队"))return null;
   for(int i=1;i<parts.Length;i++)if(WindowNumber(parts[i])==0)return "";
   return parts.Last();
 }
 static bool ReverseWindowLead(string text){
   return Regex.IsMatch(Normal(text),@"^(?:请)?(?:帮我)?(?:再)?(?:选择|选中|选|切换到|切到|改选|换成|换到)?(?:倒数|从后往前数)");
 }
 static int WindowNumber(string text){
   if(text!=null&&text.IndexOfAny(windowQuotes)>=0)return 0;
   var clean=Normal(text);
   var s=Regex.Replace(clean,@"窗口$","");
   // Bare reverse ordinals remain mark references. Explicit window
   // ordinals count from the frozen list, never the current Z-order.
   if(s!=clean&&ReverseWindowLead(s))return -ReverseMark(s);
   if(Regex.IsMatch(s,@"^[0-9一二两三四五六七八九十零]+$"))s="第"+s+"个";
   return Ordinal(s);
 }
 static void AskWindowNumber(string label,List<Shared> hits){
   // Keep display order fixed even if the desktop Z-order changes while listening.
   var list=new WindowNumbers{label=label};
   list.Describe(hits,Bounds);
   CancelSpeech();indicated=null;
   Pause();
   list.ticket=seq;list.until=DateTime.UtcNow.AddSeconds(60);
   windowNumbers=list;
   Panel("controls",false);
   windowNumbers.Present();
   SyncDisplay();
 }
 static bool AnswerWindowNumber(string text,bool corrected=false){
   var list=windowNumbers;
   if(list==null)return false;
   if(!list.Pending()){End("窗口列表已变化或等待超时，请重新指定窗口");return true;}
   string choice,tail;
   if(!SplitWindowAnswer(text,out choice,out tail)){
     list.Present("请先单独确认窗口编号，再下达其他指令");return true;
   }
   var revision=WindowRevision(choice);
   if(revision==""){list.Present("改口未说完整，请重新选择一个编号");return true;}
   int number=WindowNumber(revision??choice);
   if(number==0)return false;
   int generation=ChoiceRevision;
   Func<bool> owns=()=>windowNumbers==list&&generation==ChoiceRevision&&seq==list.ticket;
   input.Clear();
   if(!owns())return true;
   CancelSpeech();
   var attempt=new FocusAttempt();
   bool offered=false;
   try{
     var selected=list.Resolve(number,MatchingWindows(list.label));
     if(!owns())return true;
     if(selected==null){list.Present("编号超出范围，请重新选择");return true;}
     if(!ValidWindow(selected))throw new InvalidOperationException("目标窗口已改变");
     if(!owns())return true;
     if(!list.Pending()||!attempt.Current())throw new InvalidOperationException("选择期间输入或窗口已变化，请重新指定");
     if(corrected||revision!=null)confirmWindowChange=true;
     ContinueWindowRoute(tail);
     PrepareWindowTrail();
     if(!owns())return true;
     if(!attempt.Current())throw new InvalidOperationException("选择期间输入已变化，请重新指定");
     windowNumbers=null;offered=true;paused=false;Arm(0);
     OfferSwitch(selected,list.captions[Array.IndexOf(list.items,selected)],
       ()=>list.StillListed(MatchingWindows(list.label)));
   }catch(Exception e){
     if(owns()||offered&&windowNumbers==null&&seq==list.ticket&&ChoiceRevision==unchecked(generation+1))
       End(e.Message);
   }
   return true;
 }
}
