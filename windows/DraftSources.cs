using System;
using System.Linq;
using System.Text.RegularExpressions;

partial class Dive {
 // The selected window and sharing list stay fixed throughout. Each model
 // request sees one UIA tree and one question, never another answer.
 sealed class DraftSources {
   readonly Shared[] origins;
   readonly string[] parts;
   internal readonly DraftRows rows;
   readonly AppHost host=appHost;
   int index;
   string prompt;
   Reply offered;
   internal bool approved;
   internal bool Complete{get{return index==origins.Length;}}
   internal Shared CurrentSource{get{return origins[index];}}
   internal string Names{get{return String.Join("、",origins.Select(w=>"「"+w.name+"」"));}}
   internal string Progress{get{return "正在处理第 "+(index+1)+" / "+origins.Length+" 个窗口";}}
   internal DraftSources(DraftQuery query){
     if(!pinned||Combo("vision").SelectedIndex!=0)
       throw new Exception("请先手动共享各来源和目标窗口，并选择“只发送控件名称”");
     origins=query.sources.Select(label=>{
       var item=host.drafts.find(label);
       if(item==null||!shared.Any(w=>SameWindow(w,item))||!SafeTitle(item))
         throw new Exception("未找到唯一且已共享的来源窗口，请核对窗口名");
       return CopyWindow(item);
     }).ToArray();
     if(origins.Select(w=>w.handle).Distinct().Count()!=origins.Length)
       throw new Exception("两个名称指向同一窗口，请核对来源");
     parts=new string[origins.Length];
     if(query.cells!=null){
       rows=new DraftRows(query,origins,parts);
       if(query.letterWindow!=null){
         var letter=host.drafts.find(query.letterWindow);
         var table=host.drafts.find(query.window);
         if(!Allows(letter)||!Allows(table)||letter.handle==table.handle||
            !shared.Any(s=>SameWindow(s,letter))||!shared.Any(s=>SameWindow(s,table)))
           throw new Exception("请分别共享表格和另一个邮件草稿窗口");
         rows.BindLetter(table,letter);
       }
     }
   }
   static bool SafeTitle(Shared item){
     return item.handle!=IntPtr.Zero&&item.process>0&&!String.IsNullOrWhiteSpace(item.name)&&
       item.name.Length<=150&&!Regex.IsMatch(item.name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}「」]");
   }
   internal bool Allows(Shared dest){
     return dest!=null&&SafeTitle(dest)&&origins.All(w=>w.handle!=dest.handle);
   }
   internal bool Current(){
     return pinned&&host==appHost&&Combo("vision").SelectedIndex==0&&(rows==null||rows.TargetsCurrent(host))&&
       origins.All(w=>shared.Any(s=>SameWindow(s,w))&&SameWindow(w,host.identity(w.handle)));
   }
   internal void Offer(int token,DraftRequest owner){
     if(offered!=null||approved||index!=0)throw new InvalidOperationException();
     prompt="按顺序分别将以下窗口的控件文字交给模型，"+owner.query.question+"。\n"+
       (rows==null?Names+"\n本机合并后预览，再确认是否写入「"+owner.to.name+"」。":
       "目标「"+owner.to.name+"」，逐格预览并手动确认。\n"+rows.Mapping+
       (rows.Letter==null?"":"\n最后在本机拟邮件，另行确认写入「"+rows.Letter.name+"」正文，不发送。"));
     pending=offered=new Reply{action="draftSources",seq=token};
     status.Text=prompt;Btn("approve").Content="确认读取";Panel("controls",true);
   }
   internal bool Displayed(){
     return offered!=null&&pending==offered&&offered.seq==seq&&offered.action=="draftSources"&&
       prompt==status.Text&&Object.Equals(Btn("approve").Content,"确认读取")&&Shown("controls")&&!Shown("options");
   }
   internal void ConfirmRead(DraftRequest owner){
     int token=seq;
     try{
       if(!approved&&Displayed()&&owner.Current(true)&&Displayed()&&owner.Owns(token)&&CanCommit(token)){
         approved=true;offered=pending=null;Next();return;
       }
     }catch(Exception){}
     if(owner.Owns(token))End("来源或确认已变化，未读取");
   }
   internal string Accept(string body){
     if(!approved||Complete||!DraftText(body))throw new Exception("来源结果不完整，未填写");
     if(rows!=null){
       if(!SafeCellText(body,false))throw new Exception("第 "+(index+1)+" 个来源没有返回安全的单行纯文本，整批未填写");
       parts[index++]=body;
       return Complete?parts[0]:null;
     }
     parts[index]="【"+origins[index].name+"】"+Environment.NewLine+body;
     index++;
     string merged=String.Join(Environment.NewLine+Environment.NewLine,parts.Take(index));
     if(!DraftText(merged))throw new Exception("合并结果超过 2000 字，未截短或填写，请缩小提取范围");
     return Complete?merged:null;
   }
 }
 // Keep the original order separate from the current correction. Neither
 // a provider result nor a subsequent preview can change the next row.
 sealed class DraftRows {
   readonly string[] names,keys,values;
   readonly string destination,question;
   readonly TableQuery[] original;
   readonly string[] used;
   readonly SelectionPlan[] baseline;
   readonly SelectionPlan[] verified;
   readonly Func<bool>[] intact;
   readonly string letterKey;
   internal Shared Sheet{get;private set;}
   internal Shared Letter{get;private set;}
   internal string Body{get;private set;}
   internal SelectionPlan OriginalLetter{get;private set;}
   Func<bool> originalLetterIntact;
   internal int Done{get;private set;}
   internal int Count{get{return original.Length;}}
   internal string Value(int i){return values[i];}
   internal string Mapping{get{return String.Join("\n",names.Select((name,i)=>"「"+name+"」 → "+original[i].Label));}}
   internal string Caption{get{return "第 "+(Done+1)+" / "+Count+" 格 · 来源「"+names[Done]+"」";}}
   internal string Progress{get{return "已核对 "+Done+" / "+Count+" 格";}}
   internal DraftRows(DraftQuery query,Shared[] origins,string[] parts){
     names=origins.Select(w=>w.name).ToArray();keys=query.sources.ToArray();values=parts;
     destination=query.window;question=query.question;original=query.cells.ToArray();
     if(Count!=names.Length||Count<2||Count>3||original.Any(x=>x==null)||
        original.Select(x=>x.Label).Distinct().Count()!=Count||query.table!=original[0])
       throw new InvalidOperationException("来源和目标单元格无法一一对应");
     used=new string[Count];baseline=new SelectionPlan[Count];intact=new Func<bool>[Count];
     letterKey=query.letterWindow;verified=new SelectionPlan[Count];
   }
   internal void BindLetter(Shared sheet,Shared letter){
     Sheet=CopyWindow(sheet);Letter=CopyWindow(letter);
   }
   internal bool TargetsCurrent(AppHost host){
     return Letter==null||SameWindow(Sheet,host.identity(Sheet.handle))&&SameWindow(Letter,host.identity(Letter.handle))&&
       SameWindow(Sheet,host.drafts.find(destination))&&SameWindow(Letter,host.drafts.find(letterKey));
   }
   internal DraftQuery LetterQuery(){
     return new DraftQuery{letter=true,window=letterKey,field="正文",sources=keys.ToArray()};
   }
   internal string Compose(){
     var lines=names.Select((name,i)=>"「"+name+"」　"+values[i]);
     var body="您好，"+Environment.NewLine+Environment.NewLine+"以下是本次收集的报价，供您核对。"+
       Environment.NewLine+String.Join(Environment.NewLine,lines)+Environment.NewLine+Environment.NewLine+"如有需要补充的信息，请告诉我。谢谢！";
     if(!DraftText(body)||SensitiveField(body))throw new Exception("邮件正文过长或包含敏感内容，整批未填写");
     return body;
   }
   internal void CaptureLetter(SelectionPlan plan){
     if(plan.text!=Compose()||plan.label!="正文"||!SameWindow(plan.to,Letter)||plan.dispatched)
       throw new InvalidOperationException("无法核对邮件正文");
     OriginalLetter=plan;originalLetterIntact=plan.FreezeDraft();Body=plan.text;
   }
   internal bool LetterBound(DraftQuery query,Shared to,string body){
     return Done==Count&&Letter!=null&&SameWindow(Letter,to)&&body==Body&&Body!=null&&originalLetterIntact()&&
       query.letter&&query.window==letterKey&&query.field=="正文"&&query.table==null&&query.cells==null&&
       !query.append&&!query.newLine&&!query.previous&&query.edit==null&&query.relative==ReturnTo.None;
   }
   // A later write can cause recalculation or sorting of earlier rows.
   // Re-read only already approved destinations, including corrected cells.
   internal bool PriorCellsCurrent(DraftHost host,Shared sheet,Func<bool> live){
     if(Done==0)return true;
     if(sheet==null||!live()||!host.valid(sheet))return false;
     for(int i=0;i<Done;i++){
       if(!live()||!intact[i]()||!SameWindow(verified[i].to,sheet)||verified[i].label!=used[i]||
          host.readCellValue(verified[i])!=values[i]||!live()||!intact[i]())return false;
     }
     return host.valid(sheet)&&live();
   }
   internal bool Bound(DraftQuery query,int index,string body){
     if(index!=Done||index>=Count||query.window!=destination||query.question!=question||query.letterWindow!=letterKey||
        query.previous||query.relative!=ReturnTo.None||query.cells==null||query.sources==null||
        !original.SequenceEqual(query.cells)||!keys.SequenceEqual(query.sources)||query.table==null||
        body!=null&&body!=values[index])return false;
     var label=query.table.Label;
     return !used.Contains(label)&&!original.Skip(index+1).Any(c=>c.Label==label);
   }
   internal bool Ready{get{return baseline[Count-1]!=null&&(Letter==null||OriginalLetter!=null);}}
   internal bool NeedsRead(int i){return baseline[i]==null;}
   internal void Capture(int i,SelectionPlan plan){
     if(plan.label!=original[i].Label||plan.text!=values[i]||plan.output!=values[i]||plan.dispatched||
        baseline.Take(i).Any(p=>SameTransferId(p.fieldId,plan.fieldId)))
       throw new InvalidOperationException("无法区分目标单元格，未填写");
     baseline[i]=plan;intact[i]=plan.FreezeDraft();
   }
   internal SelectionPlan Initial(int i){
     if(!intact[i]()||baseline[i].dispatched)throw new InvalidOperationException("原单元格已变化");
     return baseline[i];
   }
   internal void Verified(int index,SelectionPlan plan){
     if(index!=Done||used.Contains(plan.label))throw new InvalidOperationException();
     verified[index]=plan;intact[index]=plan.FreezeDraft();used[Done++]=plan.label;
   }
 }
}
