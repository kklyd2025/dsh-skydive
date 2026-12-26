using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

partial class Dive {
 sealed class WindowNumbers {
   public string label;
   public Shared[] items;
   public string[] captions;
   public DateTime until;
   public int ticket;
   public void Present(string hint="匹配到多个窗口。60 秒内点击标题，或说“第二个”"){
     status.Text=hint;
     for(int i=0;i<items.Length;i++){
       int number=i+1;
       string title=captions[i];
       var link=new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(number+"  "+title));
       link.Click+=delegate{
         if(windowNumbers==this&&input.Text.Length==0)AnswerWindowNumber(number.ToString());
       };
       status.Inlines.Add(new System.Windows.Documents.LineBreak());
       status.Inlines.Add(link);
     }
   }
   public Shared Resolve(int number,List<Shared> current){
     if(DateTime.UtcNow>=until||ticket!=seq||items.Length!=current.Count||
       !items.All(old=>current.Any(w=>w.handle==old.handle&&w.process==old.process&&w.name==old.name)))
       throw new InvalidOperationException("窗口列表已变化或等待超时，请重新指定窗口");
     if(number==-1)number=items.Length;
     return number>0&&number<=items.Length?items[number-1]:null;
   }
 }
 static WindowNumbers windowNumbers;
 // Only attach explicit navigation to a numbered reply. Never treat a write,
 // a quoted string or an incomplete second clause as permission to switch.
 static bool SplitWindowAnswer(string text,out string choice,out string tail){
   choice=text;tail="";
   var clean=Normal(text);
   const string connector=@"[，,。]*(?:然后|接着|之后|再帮我|并且)[，,。]*";
   var split=Regex.Match(clean,connector);
   if(!split.Success)return true;
   var head=clean.Substring(0,split.Index);
   if(WindowNumber(head)==0&&WindowRevision(head)==null)return true;
   choice=head;
   var parts=Regex.Split(clean.Substring(split.Index+split.Length),connector);
   tail=String.Join("然后",parts);
   return parts.All(p=>Regex.IsMatch(p,@"^(?:请)?(?:帮我)?(?:(?:打开|进入|选择)(?:设置|帮助|主页|首页|下一页|上一页)|[向往][上下]滚动)$"));
 }
 static void ContinueWindowRoute(string tail){
   if(tail.Length==0)return;
   // Keep the completed prefix. An explicit follow-up replaces the remaining
   // instructions, so a repeated request cannot execute the same action twice.
   route=route.Take(leg+1).Concat(Clauses(tail)).ToArray();
   task=String.Join("然后",route);
 }
 // Vosk can mishear the ordinal itself ("的一个窗口部队"). A partial
 // marker can veto a stale final, but never authorizes a selection.
 static bool WindowCorrectionHeard(string text){
   return Regex.IsMatch(Normal(text),@"不对|说错了|算了|部队");
 }
 static string WindowRevision(string text){
   if(!WindowCorrectionHeard(text)||text.IndexOfAny(new[]{'“','”','「','」','"'})>=0)return null;
   var parts=Regex.Split(Normal(text),@"[，,。！!]*(?:不对|说错了|算了|部队)[，,。！!]*(?:(?:改成|改为|换成)[，,。！!]*)?");
   if(parts.Length==1||parts[0].Length!=0&&WindowNumber(parts[0])==0)return null;
   if(parts[0].Length==0&&Normal(text).StartsWith("部队"))return null;
   for(int i=1;i<parts.Length;i++)if(WindowNumber(parts[i])==0)return "";
   return parts.Last();
 }
 static int WindowNumber(string text){
   var s=Regex.Replace(Normal(text),@"窗口$","");
   if(Regex.IsMatch(s,@"^[0-9一二两三四五六七八九十零]+$"))s="第"+s+"个";
   return Ordinal(s);
 }
 static void AskWindowNumber(string label,List<Shared> hits){
   // Keep display order fixed even if the desktop Z-order changes while listening.
   var captions=hits.Select(w=>Regex.Replace(w.name,@"[\p{Cc}\p{Cf}]"," ")).ToArray();
   var repeated=captions.GroupBy(x=>x).Where(g=>g.Count()>1).Select(g=>g.Key).ToArray();
   for(int i=0;i<hits.Count;i++){
     if(!repeated.Contains(captions[i]))continue;
     var box=Bounds(hits[i].handle);
     captions[i]+="  ·  左上角 ("+box.Left+", "+box.Top+")  ·  "+box.Width+" × "+box.Height;
   }
   CancelSpeech();indicated=null;
   Pause();
   windowNumbers=new WindowNumbers{items=hits.ToArray(),captions=captions,label=label,ticket=seq,until=DateTime.UtcNow.AddSeconds(60)};
   Panel("controls",false);
   windowNumbers.Present();
   SyncDisplay();
 }
 static bool AnswerWindowNumber(string text){
   var list=windowNumbers;
   if(list==null)return false;
   string choice,tail;
   if(!SplitWindowAnswer(text,out choice,out tail)){
     list.Present("请先单独确认窗口编号，再下达其他指令");return true;
   }
   int number=WindowNumber(choice);
   if(number==0)return false;
   input.Clear();CancelSpeech();
   try{
     var selected=list.Resolve(number,MatchingWindows(list.label));
     if(selected==null){list.Present("编号超出范围，请重新选择");return true;}
     if(!ValidWindow(selected))throw new InvalidOperationException("目标窗口已改变");
     ContinueWindowRoute(tail);
     windowNumbers=null;paused=false;Arm(0);
     OfferSwitch(selected,selected.name);
   }catch(Exception e){End(e.Message);}
   return true;
 }
}
