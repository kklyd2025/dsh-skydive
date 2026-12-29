using System;
using System.IO;
using System.Threading.Tasks;

partial class Dive {
 public static void CheckTableQuery(string xaml){
   const string query="总结页面然后填到报价表的第2行第3列";
   const string recall="把刚才的回答填到报价表的第2行第3列";
   var prior=DraftQuery.Parse(recall);
   var reading=DraftQuery.Parse(query);
   var spoken=DraftQuery.Parse("把刚才的回答写入「我的报价表」的「第十二行第三十六列」");
   if(prior==null||!prior.previous||prior.window!="报价表"||prior.table==null||prior.table.row!=2||
      prior.table.column!=3||prior.field!="第2行第3列"||reading==null||reading.previous||
      reading.question!="总结页面"||reading.table==null||spoken==null||spoken.field!="第12行第36列"||
      spoken.window!="我的报价表"||TableQuery.Parse("第1048576行第16384列")==null||
      TableQuery.Parse("第２行第３列").Label!=prior.field)
     throw new Exception("table destination binding");
   var revised=prior.Revise("改成第三行第四列");
   var moved=prior.Revise("改成填到明细表的第5行第6列");
   if(revised==null||revised.field!="第3行第4列"||revised.window!="报价表"||prior.field!="第2行第3列"||
      moved==null||moved.table==null||moved.window!="明细表"||moved.field!="第5行第6列"||
      prior.Revise("改成追加")!=null||prior.Revise("改成填到明细表的正文")!=null||
      prior.Revise("改成第3行")!=null||prior.Revise("改成第3 4行第5列")!=null||prior.Revise("改成最近两条回答")!=null)
     throw new Exception("table revision scope");
   foreach(var suffix in new[]{"第0行第3列","第2行第0列","第-2行第3列","第2行第16385列","第1048577行第1列",
     "第1行第2列到第4行第5列","第2行","第3列","第2列第3行","第2行第3列并提交","A1","A1:B3","R2C3","单元格",
     "同列","同行","同一行的第5列","第4行同列"})
     if(DraftQuery.Parse("把刚才的回答填到报价表的"+suffix)!=null)throw new Exception("table fallback "+suffix);
   if(prior.Revise("改成同一行的第5列")!=null||prior.Revise("改成第4行同列")!=null)
     throw new Exception("relative table reference outside a destination list");
   foreach(var invalid in new[]{"总结页面然后追加到报价表的第2行第3列","把最近两条回答填到报价表的第2行第3列",
     "把刚才的回答填到报价表第2行第3列","总结页面然后填到密码表的第2行第3列",
     "分别总结资料甲和资料乙，合并后写入报价表的第2行第3列"})
     if(DraftQuery.Parse(invalid)!=null)throw new Exception("unsafe table command "+invalid);
   Console.WriteLine("PASS table queries, Chinese ordinals, full corrections and malformed destinations blocked");

   // Exercise the actual controller with a hidden bar and synthetic bindings.
   // Both the plain-field path and live accessibility providers are excluded.
   bar=(System.Windows.Window)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(xaml));
   input=(System.Windows.Controls.TextBox)bar.FindName("input");choose=Btn("choose");
   input.TextChanged+=delegate{RecordInputChange();};
   status=(System.Windows.Controls.TextBlock)bar.FindName("status");opt.read=false;
   Combo("vision").SelectedIndex=0;
   var source=new Shared{handle=new IntPtr(715),process=81,name="产品页"};
   var dest=new Shared{handle=new IntPtr(716),process=82,name="报价表"};
   int reads=0,writes=0,plain=0,version=1,verified=0;
   string value="",written="";
   var fake=new DraftHost{
     focus=()=>source.handle,pressed=()=>false,preview=x=>Task.FromResult<Func<bool>>(()=>true),
     find=name=>name==dest.name?CopyWindow(dest):null,
     valid=w=>SameWindow(w,source)||SameWindow(w,dest),
     read=p=>{plain++;throw new InvalidOperationException();},
     readEdit=p=>{plain++;throw new InvalidOperationException();},
     commit=(p,f,valid)=>{plain++;throw new InvalidOperationException();},
     readback=p=>{plain++;throw new InvalidOperationException();},
     readCell=(p,r,c)=>{
       reads++;
       p.fieldId=new[]{r,c,version};
       p.field=new Item{name=p.label,kind="Edit",rect=new System.Windows.Rect(c*100,r*30,100,30)};
       p.old=value;return p;
     },
     commitCell=(p,f,valid)=>{
       if(!valid()||p.dispatched||p.old!=value||p.output!=p.text)throw new OperationCanceledException();
       p.dispatched=true;writes++;written=f.label;value=f.output;
     },
     readCellValue=p=>{verified++;return value;}
   };
   var originalBrowser=browserHost;var originalApp=appHost;
   appHost=new AppHost{
     drafts=fake,arm=ms=>{},delay=ms=>Task.FromResult(0),
     identity=h=>h==source.handle?CopyWindow(source):h==dest.handle?CopyWindow(dest):null,
     inspect=(h,p,m)=>{
       if(h!=source.handle||p!=source.process||m!=0)throw new InvalidOperationException();
       return Task.FromResult(new View{area=new System.Windows.Rect(0,0,600,400),
         controls=new System.Collections.Generic.List<Item>{
           new Item{name="来源内容",kind="Button",id=0,rect=new System.Windows.Rect(10,20,120,30)}}});
     }
   };
   browserHost=new BrowserHost{front=()=>CopyWindow(source),inputStamp=()=>30u};
   var output=Console.Out;var messages=new StringWriter();
   Action reset=()=>{
     Stop(false);messages.GetStringBuilder().Clear();input.Clear();pinned=false;
     target=source.handle;pid=source.process;shared.Clear();shared.Add(CopyWindow(source));shared.Add(CopyWindow(dest));
     reads=writes=verified=0;version=1;value="保密原文";written="";
   };
   Action<Func<bool>> until=ready=>{
     var clock=System.Diagnostics.Stopwatch.StartNew();
     while(!ready()&&clock.ElapsedMilliseconds<2500)LayoutPump(10);
     if(!ready())throw new Exception("table timeout "+status.Text);
   };
   Action<string> submit=s=>{input.Text=s;Submit(null,true);};
   Action<string> offer=body=>{
     submit(query);
     var sent=messages.ToString();
     if(!busy||!answerOnly||draft==null||reads!=0||!sent.Contains("\"draftOnly\":true")||
        sent.Contains("报价表")||sent.Contains("第2行")||sent.Contains("保密原文"))
       throw new Exception("table request leaked its target "+status.Text);
     Receive(json.Serialize(new{action="draft",seq,text=body,row=99,column=99}));
     until(()=>pending!=null||!busy);
   };
   try{
     Console.SetOut(messages);
     reset();offer("新单价");
     if(pending==null||!busy||writes!=0||reads!=1||!status.Text.Contains("第2行第3列")||
        !status.Text.Contains("自动保存")||!status.Text.Contains("单行纯文本")||status.Text.Contains(value))
       throw new Exception("table preview "+status.Text);
     var original=draft;
     Confirm();Confirm(false,pending);
     input.Text="改成第3行第4列";Submit();until(()=>!busy||pending!=null);
     if(draft==null||draft==original||draft.until!=original.until||writes!=0||reads!=2||
        !draft.Displayed()||!status.Text.Contains("第3行第4列"))throw new Exception("table correction "+status.Text);
     Confirm(true);until(()=>!busy);Confirm(true);
     if(writes!=1||written!="第3行第4列"||value!="新单价"||verified!=1||reads!=3)
       throw new Exception("table commit/readback "+status.Text);
     reset();submit("总结当前页面");
     Receive(json.Serialize(new{seq,action="answer",message="回答摘要",copyable=true}));
     if(busy||recentAnswer==null)throw new Exception("table recall missing");
     messages.GetStringBuilder().Clear();submit(recall);until(()=>pending!=null||!busy);
     if(pending==null||writes!=0||messages.ToString().Contains("\"task\""))throw new Exception("table recall scope");
     Confirm(true);until(()=>!busy);
     if(value!="回答摘要"||written!="第2行第3列"||writes!=1||verified!=1)throw new Exception("table recall target");
     foreach(var cause in new[]{"identity","content","stop","tamper","prompt","same"}){
       reset();offer(cause=="same"?value:"新值");
       if(pending==null||writes!=0)throw new Exception("table preview missing "+cause);
       if(cause=="identity")version++;
       if(cause=="content")value="用户输入";
       if(cause=="stop")Stop(false);
       if(cause=="tamper")draft.query.table=TableQuery.Parse("第9行第9列");
       if(cause=="prompt")status.Text="第9行第9列";
       Confirm(true);until(()=>!busy);
       if(writes!=0||cause=="same"&&verified!=1)throw new Exception("unsafe table write "+cause);
     }
     foreach(var invalid in new[]{"第一行\n第二行","=A1","验证码"}){
       reset();offer(invalid);
       if(busy||pending!=null||reads!=0||writes!=0)throw new Exception("table body accepted");
     }
     if(plain!=0||bar.IsVisible)throw new Exception("table used ordinary field or visible UI");
   }finally{
     Stop(false);Console.SetOut(output);messages.Dispose();appHost=originalApp;browserHost=originalBrowser;pinned=false;
   }
   Console.WriteLine("PASS table draft and recall, isolated destination, manual revised cell, readback, stale and unsafe writes blocked");
 }
}
