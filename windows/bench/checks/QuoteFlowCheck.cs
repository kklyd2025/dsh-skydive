using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

partial class Dive {
 // Hidden controller, mock windows and deterministic replies. No live UIA,
 // foreground operations or external models participate in this replay.
 public static void CheckQuoteFlow(string xaml){
   const string command="分别提取「报价甲」和「报价乙」的价格，依次填到报价表的第2行第3列开始";
   const string first="128 元",second="239 元";
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");choose=Btn("choose");
   input.TextChanged+=delegate{RecordInputChange();};
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");opt.read=false;
   Combo("vision").SelectedIndex=0;
   var a=new Shared{handle=new IntPtr(723),process=83,name="报价甲"};
   var b=new Shared{handle=new IntPtr(724),process=84,name="报价乙"};
   var to=new Shared{handle=new IntPtr(725),process=85,name="报价表"};
   var windows=new[]{b,to,a}; // Shared list order must not decide the output rows.
   var pages=new List<string>();var sent=new List<int>();var verified=new List<int>();
   var values=new Dictionary<int,string>();
   int plain=0,version=1;
   bool lateFailure=false,missing=false,drift=false,recalculate=false,priorUnreadable=false;
   bool horizontal=false;
   int failReads=0,nextReads=0,mailBusy=0;
   Func<SelectionPlan,int> slot=p=>horizontal?p.fieldId[1]-1:p.fieldId[0];
   var helper=new DraftHost{
     focus=()=>a.handle,pressed=()=>false,preview=x=>Task.FromResult<Func<bool>>(()=>true),
     find=name=>{var w=windows.SingleOrDefault(i=>i.name==name);return w==null?null:CopyWindow(w);},
     valid=w=>windows.Any(i=>SameWindow(i,w)),
     read=p=>{plain++;throw new InvalidOperationException();},
     readEdit=p=>{plain++;throw new InvalidOperationException();},
     commit=(p,f,valid)=>{plain++;throw new InvalidOperationException();},
     readback=p=>{plain++;throw new InvalidOperationException();},
     readCell=(p,r,c)=>{
       if(missing&&r==3)throw new InvalidOperationException("missing second row");
       int index=horizontal?c-1:r;
       if(!SameWindow(p.to,to)||(horizontal?r!=2||c<3||c>4:c!=3)||!values.ContainsKey(index)||p.label!="第"+r+"行第"+c+"列"){
         plain++;throw new InvalidOperationException();
       }
       if(index==3&&sent.Count==1){
         nextReads++;
         if(failReads>0){failReads--;throw new TimeoutException("temporary cell read");}
       }
       p.fieldId=new[]{r,c,version};
       p.field=new Item{name=p.label,kind="Edit",rect=new System.Windows.Rect(c*100,r*30,100,30)};
       p.old=values[index];return p;
     },
     commitCell=(p,f,valid)=>{
       int row=slot(f);
       if(!valid()||p.dispatched||p.old!=values[row]||p.output!=p.text||p.output!=f.output)
         throw new OperationCanceledException();
       p.dispatched=true;sent.Add(row);
       if(drift&&row==2)values[3]="已重算";
       if(recalculate&&row==3)values[2]="首格重算";
       if(lateFailure){values[row]="外部改动";throw new IOException("provider returned late");}
       values[row]=p.output;
     },
     readCellValue=p=>{
       int row=slot(p);verified.Add(row);
       if(priorUnreadable&&row==2)throw new IOException("earlier cell unavailable");
       return values[row];
     }
   };
   var oldApp=appHost;var oldBrowser=browserHost;
   appHost=new AppHost{
     drafts=helper,arm=ms=>{},delay=ms=>Task.FromResult(0),
     identity=h=>CopyWindow(windows.Single(w=>w.handle==h)),
     inspect=(h,p,m)=>{
       var origin=windows.Single(w=>w.handle==h&&w.process==p);
       pages.Add(origin.name);
       if(m!=0||h==to.handle)throw new InvalidOperationException();
       return Task.FromResult(ReviewPage("正文"+origin.name));
     }
   };
   browserHost=new BrowserHost{front=()=>CopyWindow(a),inputStamp=()=>30u};
   var output=Console.Out;var messages=new StringWriter();
   Action<Func<bool>> until=ready=>{
     var clock=System.Diagnostics.Stopwatch.StartNew();
     while(!ready()&&clock.ElapsedMilliseconds<3000)LayoutPump(10);
     if(!ready())throw new Exception("quote flow timeout "+status.Text);
   };
   Action<string> reply=body=>Receive(json.Serialize(new{seq,action="draft",text=body,row=81,column=93}));
   Action<string,string> isolated=(name,other)=>{
     var text=messages.ToString();
     if(!text.Contains("\"draftOnly\":true")||!text.Contains("正文"+name)||!text.Contains("价格")||
        text.Contains(other)||text.Contains(to.name)||text.Contains("第2行")||text.Contains(first)||
        text.Contains("私有原值")||text.Contains("旧会话"))
       throw new Exception("quote source isolation "+name+" "+status.Text);
     messages.GetStringBuilder().Clear();
   };
   Action<string> collect=body=>{
     Stop(false);input.Clear();messages.GetStringBuilder().Clear();last="旧会话";
     pinned=true;to.process=85;target=to.handle;pid=to.process;
     shared.Clear();foreach(var w in windows)shared.Add(CopyWindow(w));
     pages.Clear();sent.Clear();verified.Clear();version=1;lateFailure=false;
     for(int i=2;i<=4;i++)values[i]="私有原值"+i;
     input.Text=command+(horizontal?"向右":"");Submit(null,true);
     if(!busy||pending==null||pending.action!="draftSources"||!status.Text.Contains(a.name)||
        !status.Text.Contains("第2行第3列")||!status.Text.Contains(horizontal?"第2行第4列":"第3行第3列")||
        !status.Text.Contains(b.name)||!status.Text.Contains(to.name))throw new Exception("quote read offer "+status.Text);
     Confirm();Receive(json.Serialize(new{seq,action="draftSources"}));reply("伪造");
     if(pages.Count!=0||sent.Count!=0||messages.ToString().Contains("\"task\""))
       throw new Exception("implicit quote read");
     Confirm(true);isolated(a.name,b.name);
     int ticket=seq;reply(first);
     Receive(json.Serialize(new{seq=ticket,action="draft",text="迟到回复"}));
     isolated(b.name,a.name);
     if(pending!=null||sent.Count!=0||!pages.SequenceEqual(new[]{a.name,b.name}))
       throw new Exception("premature quote preview "+status.Text);
     reply(body);until(()=>!busy||pending!=null);
     if(sent.Count!=0)throw new Exception("premature quote write");
   };
   Action<int> preview=row=>{
     string name=row==2?a.name:b.name,amount=row==2?first:second;
     if(!busy||draft==null||pending==null||pending.action!="draftPreview"||!draft.Displayed()||
        !status.Text.Contains(name)||!status.Text.Contains("第"+row+"行第3列")||!status.Text.Contains(amount)||
        status.Text.Contains("私有原值")||status.Text.Contains("迟到回复"))
       throw new Exception("quote preview row "+row+" "+status.Text);
     int before=sent.Count;
     Confirm();Confirm(false,pending);
     if(sent.Count!=before||pending==null||!draft.Displayed())throw new Exception("implicit quote confirmation");
   };
   Action advance=()=>{
     var old=pending;Confirm(true);
     until(()=>!busy||pending!=null&&pending!=old);
   };
   Action<string> finished=cause=>{
     if(busy||pending!=null||draft!=null)throw new Exception("quote flow retained approval "+cause+" "+status.Text);
     Confirm(true);
     if(busy||pending!=null||draft!=null||!pages.SequenceEqual(new[]{a.name,b.name})||
        messages.ToString().Contains("\"task\"")||plain!=0||bar.IsVisible)
       throw new Exception("quote flow left its approved scope "+cause+" "+status.Text);
   };
   try{
     Console.SetOut(messages);
     foreach(var bad in new[]{"=A1"," ＋2","两行\n内容","验证码"}){
       collect(bad);finished("unsafe");
       if(sent.Count!=0)throw new Exception("unsafe second quote allowed a partial write");
     }
     missing=true;collect(second);finished("missing second cell");missing=false;
     if(sent.Count!=0)throw new Exception("incomplete preflight allowed a partial write");
     drift=true;collect(second);preview(2);advance();finished("second cell recalculated");drift=false;
     if(!sent.SequenceEqual(new[]{2})||values[3]!="已重算"||!status.Text.Contains("已核对 1 / 2 格"))
       throw new Exception("changed next cell or partial progress lost "+status.Text);
     foreach(var cause in new[]{"ok","again","edit","prior","scope","pause","stop","expire","button","action","typing"}){
       horizontal=cause=="ok";
       nextReads=0;failReads=cause=="again"?2:1;
       collect(second);preview(2);advance();
       var owner=draft;var offer=pending;
       if(!busy||owner==null||offer==null||offer.action!="draftRetry"||!owner.RetryingRead||
          !status.Text.Contains("已核对 1 / 2 格")||!status.Text.Contains(horizontal?"第2行第4列":"第3行第3列")||
          !Object.Equals(Btn("approve").Content,"重新核对")||nextReads!=1||sent.Count!=1)
         throw new Exception("missing quote retry "+cause+" "+status.Text);
       var deadline=owner.until;
       Confirm();Confirm(false,offer);
       Receive(json.Serialize(new{seq,action="draftRetry"}));reply("代替确认");
       if(pending!=offer||nextReads!=1||sent.Count!=1)throw new Exception("implicit retry "+cause);
       if(cause=="edit")values[3]="改过的原值";
       if(cause=="prior")values[2]="首格手动更新";
       if(cause=="scope")shared.Single(w=>w.handle==b.handle).process++;
       if(cause=="pause"){Pause();Confirm();}
       if(cause=="stop")Stop(false);
       if(cause=="expire")owner.until=DateTime.UtcNow.AddSeconds(-1);
       if(cause=="button")Btn("approve").Content="确认填写";
       if(cause=="action")offer.action="draftPreview";
       if(cause=="typing"){input.Text="新指令";input.Clear();}
       if(busy)advance();
       bool ready=cause=="ok"||cause=="prior";
       if(ready){
         if(draft!=owner||draft.until!=deadline||!draft.Displayed()||draft.RetryingRead||
            !status.Text.Contains("原期限")||!status.Text.Contains(second)||sent.Count!=1||nextReads!=2)
           throw new Exception("recovery renewed or dispatched "+cause+" "+status.Text);
         Confirm(false,offer);Confirm();
         if(sent.Count!=1)throw new Exception("recovery inherited write permission");
         advance();
       }
       finished("retry "+cause);
       if(!sent.SequenceEqual(cause=="ok"?new[]{2,3}:new[]{2})||
          values[2]!=(cause=="prior"?"首格手动更新":first)||
          values[3]!=(cause=="edit"?"改过的原值":cause=="ok"?second:"私有原值3")||
          nextReads!=(cause=="ok"?3:ready||cause=="again"||cause=="edit"?2:1))
         throw new Exception("wrong retry effects "+cause+" "+nextReads+" "+status.Text);
       horizontal=false;failReads=0;
     }
     foreach(var cause in new[]{"manual","unreadable","recalculate"}){
       collect(second);preview(2);advance();preview(3);
       if(cause=="manual")values[2]="手动改过";
       priorUnreadable=cause=="unreadable";recalculate=cause=="recalculate";
       advance();finished(cause);
       if(!sent.SequenceEqual(recalculate?new[]{2,3}:new[]{2})||values[3]!=(recalculate?second:"私有原值3")||
          values[2]!=(recalculate?"首格重算":priorUnreadable?first:"手动改过")||
          !status.Text.Contains("之前的单元格无法再次核对")||!status.Text.Contains(recalculate?"填写已发出":"本格未填写"))
         throw new Exception("earlier cell not guarded "+cause+" "+status.Text);
       priorUnreadable=recalculate=false;
     }
     foreach(var cause in new[]{"ok","revise","repeated","replace","cell","changed","stop","failure","staleSource"}){
       collect(second);preview(2);
       if(cause=="failure")lateFailure=true;
       advance();
       if(cause=="failure"){
         finished(cause);
         if(!sent.SequenceEqual(new[]{2})||values[2]!="外部改动")throw new Exception("quote failure resent");
         continue;
       }
       if(!sent.SequenceEqual(new[]{2})||values[2]!=first||!verified.Contains(2)||values[3]!="私有原值3")
         throw new Exception("second preview before first verification "+cause+" "+status.Text);
       preview(3);
       if(cause=="revise"||cause=="repeated"){
         var previous=pending;
         input.Text=cause=="revise"?"改成第4行第3列":"改成第2行第3列";Submit();
         until(()=>!busy||pending!=null&&pending!=previous);
         if(cause=="revise"){
           preview(4);
           if(sent.Count!=1)throw new Exception("revised quote inherited approval");
         }else if(busy||pending!=null)throw new Exception("duplicate quote row offered "+status.Text);
       }
       if(cause=="replace")to.process++;
       if(cause=="cell")version++;
       if(cause=="changed")values[3]="新原文";
       if(cause=="stop")Stop(false);
       if(cause=="staleSource")shared.Single(w=>w.handle==a.handle).process++;
       if(busy)advance();
       finished(cause);
       int row=cause=="revise"?4:3;
       bool success=cause=="ok"||cause=="revise";
       if(!sent.SequenceEqual(success?new[]{2,row}:new[]{2})||values[2]!=first||
          success&&(!verified.Contains(row)||values[row]!=second)||cause=="revise"&&values[3]!="私有原值3")
         throw new Exception("wrong quote cells "+cause+" "+status.Text);
     }
     // Three sources, a grid and a separate text field. A model reply can
     // supply a price only. The controller must compose the mail locally.
     const string mailCommand="分别提取「报价甲」、「报价乙」和「报价丙」的价格，依次填到报价表的第2行第3列开始"+
       "然后根据报价拟一封邮件，写入「邮件草稿」的正文";
     const string initialBody="私有旧邮件";
     var third=new Shared{handle=new IntPtr(726),process=86,name="报价丙"};
     var mail=new Shared{handle=new IntPtr(727),process=87,name="邮件草稿"};
     windows=new[]{b,mail,to,third,a};
     var names=new[]{a.name,b.name,third.name};
     var prices=new[]{first,second,"372 元"};
     string bodyText="",approvedText="";
     int attempts=0,mailWrites=0,mailChecks=0;
     bool checkedBeforeWrite=false;
     helper.read=p=>{
       if(!SameWindow(p.to,mail)||p.label!="正文"||p.append||p.newLine){
         plain++;throw new InvalidOperationException();
       }
       if(sent.Count==0)checkedBeforeWrite=true;
       if(sent.Count==3&&mailBusy>0){
         mailBusy--;throw new System.Runtime.InteropServices.COMException("busy",unchecked((int)0x8001010A));
       }
       p.fieldId=new[]{87,501};
       p.field=new Item{name="正文",kind="Edit",rect=new System.Windows.Rect(30,60,420,280)};
       p.old=bodyText;return p;
     };
     helper.commit=(p,f,valid)=>{
       attempts++;
       if(!valid()||p.dispatched||!SameWindow(f.to,mail)||p.old!=bodyText||p.output!=approvedText||
          f.output!=approvedText||p.label!="正文"||f.label!="正文")throw new OperationCanceledException();
       p.dispatched=true;mailWrites++;bodyText=p.output;
     };
     helper.readback=p=>{
       if(!SameWindow(p.to,mail)||p.label!="正文"){plain++;throw new InvalidOperationException();}
       mailChecks++;return bodyText;
     };
     foreach(var cause in new[]{"ok","retry","stop","replaced","edited","gridChanged","lastFailed"}){
       mailBusy=cause=="retry"?1:0;
       Stop(false);input.Clear();messages.GetStringBuilder().Clear();last="旧会话";
       pinned=true;to.process=85;mail.process=87;target=to.handle;pid=to.process;
       shared.Clear();foreach(var w in windows)shared.Add(CopyWindow(w));
       pages.Clear();sent.Clear();verified.Clear();version=1;lateFailure=false;
       bodyText=initialBody;approvedText="";attempts=mailWrites=mailChecks=0;checkedBeforeWrite=false;
       for(int i=2;i<=4;i++)values[i]="私有原值"+i;
       input.Text=mailCommand;Submit(null,true);
       if(!busy||pending==null||pending.action!="draftSources"||pages.Count!=0||
          names.Any(n=>!status.Text.Contains(n)))throw new Exception("quote mail read offer "+status.Text);
       Confirm(true);
       for(int i=0;i<names.Length;i++){
         var packet=messages.ToString();
         if(!packet.Contains("\"draftOnly\":true")||!packet.Contains("正文"+names[i])||
            names.Any(n=>n!=names[i]&&packet.Contains(n))||prices.Any(v=>packet.Contains(v))||
            packet.Contains("邮件")||packet.Contains(to.name)||packet.Contains("私有原值")||
            packet.Contains("旧会话")||packet.Contains("第2行")||sent.Count!=0||attempts!=0)
           throw new Exception("quote mail model isolation "+i+" "+status.Text);
         messages.GetStringBuilder().Clear();reply(prices[i]);
       }
       until(()=>!busy||pending!=null);
       for(int i=0;i<names.Length;i++){
         int row=i+2;
         if(!busy||pending==null||draft==null||!draft.Displayed()||!SameWindow(draft.to,to)||
            draft.text!=prices[i]||!status.Text.Contains(names[i])||!status.Text.Contains("第"+row+"行第3列")||
            attempts!=0||sent.Count!=i)throw new Exception("quote mail grid order "+row+" "+status.Text);
         if(cause=="lastFailed"&&row==4)lateFailure=true;
         advance();
         if(!checkedBeforeWrite||sent.Count!=i+1||sent[i]!=row||attempts!=0||
            !lateFailure&&(!verified.Contains(row)||values[row]!=prices[i]))
           throw new Exception("quote mail grid verification "+row+" "+status.Text);
       }
       if(!lateFailure){
         if(cause=="retry"){
           if(!busy||pending==null||pending.action!="draftRetry"||!status.Text.Contains("已核对 3 / 3 格")||
              !status.Text.Contains("邮件正文")||attempts!=0||mailBusy!=0)throw new Exception("letter retry "+status.Text);
           var deadline=draft.until;
           advance();
           if(draft==null||draft.until!=deadline||sent.Count!=3||attempts!=0)throw new Exception("letter retry replay");
         }
         if(!busy||pending==null||pending.action!="draftPreview"||draft==null||!draft.Displayed()||
            !SameWindow(draft.to,mail)||!status.Text.Contains(mail.name)||!status.Text.Contains("正文")||
            status.Text.Contains(initialBody)||String.IsNullOrEmpty(draft.text)||!status.Text.Contains(draft.text))
           throw new Exception("quote mail preview "+status.Text);
         approvedText=draft.text;
         int offset=0;
         for(int i=0;i<names.Length;i++){
           int nameAt=approvedText.IndexOf(names[i],offset,StringComparison.Ordinal);
           int priceAt=approvedText.IndexOf(prices[i],offset,StringComparison.Ordinal);
           if(nameAt<0||priceAt<nameAt)throw new Exception("quote mail source and price "+i);
           offset=priceAt+prices[i].Length;
         }
         Confirm();Confirm(false,pending);
         if(attempts!=0||pending==null||!draft.Displayed())throw new Exception("implicit mail approval");
         if(cause=="stop")Stop(false);
         if(cause=="replaced")mail.process++;
         if(cause=="gridChanged")values[2]="手动编辑的首格";
         if(cause=="edited")bodyText="手动编辑的正文";
         if(busy)advance();
       }
       if(busy||pending!=null||draft!=null)throw new Exception("quote mail still pending "+cause+" "+status.Text);
       Confirm(true);
       bool wrote=cause=="ok"||cause=="retry";
       if(attempts!=(wrote?1:0)||mailWrites!=attempts||wrote&&mailChecks==0||
          bodyText!=(wrote?approvedText:cause=="edited"?"手动编辑的正文":initialBody)||
          cause=="gridChanged"&&values[2]!="手动编辑的首格"||
          !sent.SequenceEqual(new[]{2,3,4})||!pages.SequenceEqual(names)||messages.ToString().Contains("\"task\"")||
          plain!=0||bar.IsVisible)throw new Exception("quote mail terminal state "+cause+" "+status.Text);
     }
   }finally{
     Stop(false);Console.SetOut(output);messages.Dispose();appHost=oldApp;browserHost=oldBrowser;pinned=false;
   }
   Console.WriteLine("PASS quote flow manual source approval, isolated replies, verified per-cell writes, correction, overlap, stop, stale bindings, late failure and unsafe second values");
   Console.WriteLine("PASS quote full preflight blocks missing second cell and rejects recalculation after first write with partial progress");
   Console.WriteLine("PASS earlier approved cells rechecked before and after later writes, manual change, unavailable read and recalculation");
   Console.WriteLine("PASS horizontal quote flow and 11 manual read retry cases, original deadline, no replay, mail retry before separate write");
   Console.WriteLine("PASS quote mail three isolated sources, three verified cells, local body with separate approval, stop, stale mail, changed body, changed earlier cell and failed last cell");
 }
}
