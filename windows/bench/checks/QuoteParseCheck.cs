using System;

partial class Dive {
 public static void CheckQuoteParse(){
   foreach(var text in new[]{"把刚才的回答 写入 「Task A」 的 「Unit Price」",
     "把上次回答，不对改成刚才的回答写入「Task A」的「Unit Price」",
     "总结页面然后写入「Task A」的「Unit Price」","把最近两条回答合并后写入「Task A」的「Unit Price」"}){
     var plan=DraftQuery.Parse(text);
     var changed=plan==null?null:plan.Revise("改成 写入 「Task  B」 的「Unit Cost」");
     if(plan==null||plan.window!="Task A"||plan.field!="Unit Price"||changed==null||
        changed.window!="Task  B"||changed.field!="Unit Cost")throw new Exception("quoted draft spaces lost "+text);
   }
   var after=DraftQuery.AfterLaunch("总结并填到「Task A」的日期");
   if(after==null||after.window!="Task A"||DraftQuery.Parse("把上次回答填到「Task A」的「密 码」")!=null||
      DraftQuery.Parse("把上次回答填到「Task A」的「发 送」")!=null||
      !DraftHost.DraftTitleMatches("Task A - Editor","Task A",false)||DraftHost.DraftTitleMatches("TaskA - Editor","Task A",false)||
      DraftHost.DraftTitleMatches("Task A - Editor","TaskA",false)||!DraftHost.DraftTitleMatches("*Task A.txt - 记事本","Task A",true)||
      DraftHost.DraftTitleMatches("*TaskA.txt - 记事本","Task A",true)||MatchesFieldLabel("UnitPrice","Unit Price")||
      MatchesFieldLabel("Unit Price","UnitPrice")||!MatchesFieldLabel("Unit Price","Unit Price"))
     throw new Exception("space-sensitive window and field identity");
   Console.WriteLine("PASS literal draft spaces in recalled answers, revisions, search handoff, window and field matching");
   const string source="分别提取「报价甲」和「报价乙」的价格，";
   const string target="依次填到报价表的";
   const string start="第2行第3列开始";
   var q=DraftQuery.Parse(source+target+start);
   if(q==null||q.cells==null||q.cells.Length!=2||q.table!=q.cells[0]||q.field!="第2行第3列"||
      q.cells[1].Label!="第3行第3列"||q.sources[0]!="报价甲"||q.sources[1]!="报价乙"||
      q.window!="报价表"||q.question!="提取当前窗口的价格"||q.previous||q.append||q.newLine||
      q.relative!=ReturnTo.None||DraftQuery.AfterLaunch(source+target+start)!=null)
     throw new Exception("quote rows not local or incorrectly bound");
   var second=q.ForCell(1);
   if(q==second||second.table!=q.cells[1]||second.field!="第3行第3列"||second.window!=q.window||
      second.sources!=q.sources||second.question!=q.question||second.cells!=q.cells||q.table!=q.cells[0])
     throw new Exception("quote slot selection mutated source or destination");
   foreach(int invalid in new[]{-1,2}){
     try{q.ForCell(invalid);throw new Exception("quote slot out of range");}
     catch(ArgumentOutOfRangeException){}
   }
   var revised=second.Revise("改成第五行第三列");
   if(revised==null||revised.window!="报价表"||revised.field!="第5行第3列"||revised.sources!=q.sources||
      revised.cells!=q.cells||second.field!="第3行第3列"||q.cells[1].Label!="第3行第3列")
     throw new Exception("quote correction affected another slot");
   foreach(var invalid in new[]{"改成第2行第3列","改成追加","改成替换","改成填到其他表的第5行第3列",
     "改成第5行第3列开始","改成第5行第3列和第6行第3列","改成最近两条回答"})
     if(second.Revise(invalid)!=null)throw new Exception("unsafe quote correction "+invalid);
   var pair=DraftQuery.Parse(source+target+"第2行第3列和第4行第3列");
   var triple=DraftQuery.Parse("分别提取「报价甲」、「报价乙」和「报价丙」的价格，从第1048574行第16384列开始向下填到报价表");
   var scattered=DraftQuery.Parse("分别提取报价甲、报价乙和报价丙的价格，依次填到「我的报价表」的第六行第二列、第2行第8列和第９行第４列");
   if(pair==null||pair.cells==null||pair.ForCell(1).field!="第4行第3列"||
      triple==null||triple.cells==null||triple.ForCell(2).field!="第1048576行第16384列"||
      scattered==null||scattered.cells==null||scattered.window!="我的报价表"||
      scattered.field!="第6行第2列"||scattered.ForCell(1).field!="第2行第8列"||scattered.ForCell(2).field!="第9行第4列")
     throw new Exception("quote order or last valid row");
   const string three="分别提取报价甲、报价乙和报价丙的价格，";
   var across=DraftQuery.Parse(source+target+"第2行第3列和同一行的第五列");
   var along=DraftQuery.Parse(source+target+"第2行第3列和第4行同列");
   var sameAxis=DraftQuery.Parse(three+target+"第２行第６列、同列第三行和同一列的第五行");
   var mixed=DraftQuery.Parse(three+target+"第九行第二列、第9行第5列和第７列同一行");
   if(across==null||across.ForCell(1).field!="第2行第5列"||along==null||along.ForCell(1).field!="第4行第3列"||
      sameAxis==null||sameAxis.ForCell(1).field!="第3行第6列"||sameAxis.ForCell(2).field!="第5行第6列"||
      mixed==null||mixed.ForCell(2).field!="第9行第7列")
     throw new Exception("quote same row or column resolution");
   var firstChange=across.ForCell(0).Revise("改成第8行第3列");
   if(firstChange==null||firstChange.ForCell(1).field!="第2行第5列"||across.ForCell(0).Revise("改成第2行第5列")!=null)
     throw new Exception("quote shorthand reinterpreted after correction");
   foreach(var invalid in new[]{
     source+target+"同一行第3列和第2行第4列",source+target+"第2行第3列和同一列的第2行",
     source+target+"第2行第3列和同行第三列",source+target+"第2行第3列和同一行的第16385列",
     source+target+"第2行第3列和第1048577行同列",source+target+"第2行第3列和同列第0行",
     source+target+"第2行第3列和第5列",source+target+"第2行第3列和同一行的第5行",
     source+target+"第2行第3列和同列第4行再发送",three+target+"第2行第3列、第4行第3列和同一行的第6列",
     three+target+"第2行第3列、同一行的第四列和同列第五行"})
     if(!DraftQuery.Intent(invalid)||DraftQuery.Parse(invalid)!=null)throw new Exception("ambiguous relative cell "+invalid);
   Console.WriteLine("PASS quote same row and column references, fixed before corrections, ambiguous axes and collisions blocked");
   var horizontal=DraftQuery.Parse(source+target+start+"向右");
   var fromRight=DraftQuery.Parse(source+"从第2行第3列开始向右填到报价表");
   var lastColumn=DraftQuery.Parse(three+"从第1048576行第16382列开始向右填到「Quote Sheet」");
   var explicitDown=DraftQuery.Parse(source+target+start+"向下");
   if(horizontal==null||horizontal.field!="第2行第3列"||horizontal.ForCell(1).field!="第2行第4列"||
      fromRight==null||fromRight.window!="报价表"||fromRight.field!=horizontal.field||
      fromRight.ForCell(1).field!=horizontal.ForCell(1).field||fromRight.sources[1]!="报价乙"||
      lastColumn==null||lastColumn.window!="Quote Sheet"||lastColumn.ForCell(1).field!="第1048576行第16383列"||
      lastColumn.ForCell(2).field!="第1048576行第16384列"||
      explicitDown==null||explicitDown.ForCell(1).field!=q.ForCell(1).field)
     throw new Exception("quote horizontal order, upper bound or downward default");
   var revisedRight=horizontal.Revise("改成第4行第6列");
   if(revisedRight==null||revisedRight.ForCell(1).field!="第2行第4列"||horizontal.Revise("改成第2行第4列")!=null)
     throw new Exception("quote horizontal correction changed a later slot");
   foreach(var invalid in new[]{
     source+target+"第2行第16384列开始向右",three+"从第2行第16383列开始向右填到报价表",
     source+target+start+"向",source+target+start+"右",source+target+start+"向左",source+target+start+"向右向下",
     source+target+start+"向下或向右",source+target+"第2行第3列和第4行第3列开始向右",
     source+"从第2行第3列开始向填到报价表",source+"从第2行第3列开始填到报价表",
     source+"从第2行第3列开始向右向下填到报价表",source+"从第2行第3列开始向右填到报价表向下",
     source+"从第2行第3列开始向右填到报价表向",source+"从第2行第3列开始向右填到报价表向右"})
     if(!DraftQuery.Intent(invalid)||DraftQuery.Parse(invalid)!=null)throw new Exception("unsafe quote direction "+invalid);
   Console.WriteLine("PASS quote rows to the right, both word orders, last column, ambiguous directions blocked, default down preserved");
   foreach(var invalid in new[]{
     source+target+"第2行第3列",source+target+"第1048576行第3列开始",source+target+"第2行第16385列开始",
     source+target+"第2行第3列和第二行第三列",source+target+"第2行第3列和第4行第3列和第6行第3列",
     source+target+"第2行第3列至第5行第3列",source+target+"第2行第3列向右开始",source+target+start+"然后发送",
     source+"依次追加到报价表的"+start,source+"依次填到报价甲的"+start,source+"依次填到密码表的"+start,
     source+"依次填到报价表和预算表的"+start,
     source+"依次填到上一个窗口的"+start,source+"从第2行第3列开始向下填到报价表并提交",
     source+"合并后写入报价表的第2行第3列",source+"依次填到报价表的正文",source+"依次合并后写入普通笔记",
     "分别提取报价甲和报价甲的价格，"+target+start,"分别提取报价甲和报价乙，"+target+start,
     "分别提取报价甲和报价乙的验证码，"+target+start,"分别总结报价甲和报价乙的价格，"+target+start,
     "分别提取报价甲、报价乙和报价丙的价格，"+target+"第2行第3列和第4行第3列"})
     if(!DraftQuery.Intent(invalid)||DraftQuery.Parse(invalid)!=null)throw new Exception("quote fallback "+invalid);
   var merge=DraftQuery.Parse(source+"合并后写入会议笔记的记录");
   if(merge==null||merge.cells!=null||merge.table!=null||merge.sources.Length!=2||merge.field!="记录")
     throw new Exception("ordinary merge no longer available");
   Console.WriteLine("PASS quote parsing, ordered rows and explicit addresses, bounds, isolated correction, no merge fallback");
   const string letterTail="然后根据报价拟一封邮件，写入「邮件草稿」的正文";
   const string shortTail="然后拟一封邮件写入「Mail  Draft」的正文";
   const string full=source+target+start;
   var letterPlan=DraftQuery.Parse(full+letterTail);
   var rightLetter=DraftQuery.Parse(source+target+"第二行第３列开始向右"+letterTail);
   if(rightLetter==null||rightLetter.letterWindow!="邮件草稿"||rightLetter.ForCell(1).field!="第2行第4列")
     throw new Exception("horizontal quote letter lost destination");
   var explicitPlan=DraftQuery.Parse(source.Replace("价格","报价")+target+"第2行第3列和第4行第3列，"+shortTail);
   if(letterPlan==null||letterPlan.letterWindow!="邮件草稿"||letterPlan.letter||letterPlan.question!=q.question||
      letterPlan.window!=q.window||letterPlan.field!=q.field||q.letterWindow!=null||q.letter||
      explicitPlan==null||explicitPlan.letterWindow!="Mail  Draft"||explicitPlan.question!="提取当前窗口的报价"||
      explicitPlan.ForCell(1).field!="第4行第3列"||explicitPlan.ForCell(1).letterWindow!="Mail  Draft")
     throw new Exception("quote letter target leaked, altered or lost");
   var adjusted=letterPlan.ForCell(1).Revise("改成第6行第2列");
   if(adjusted==null||adjusted.letterWindow!=letterPlan.letterWindow||adjusted.field!="第6行第2列"||adjusted.letter)
     throw new Exception("quote letter binding changed during cell revision");
   var final=new DraftQuery{letter=true,window=letterPlan.letterWindow,field="正文"};
   foreach(var change in new[]{"改成填到其他窗口的正文","改成追加","改成替换","改成第6行第2列"})
     if(final.Revise(change)!=null)throw new Exception("quote letter redirected "+change);
   foreach(var invalid in new[]{
     full+letterTail+"并发送",full+letterTail+"然后保存",full+letterTail+letterTail,
     full+letterTail.Replace("写入","追加到"),full+letterTail.Replace("正文","收件人"),
     full+letterTail.Replace("正文","主题"),full+letterTail.Replace("「邮件草稿」","邮件草稿"),
     full+letterTail.Replace("邮件草稿","报价甲"),full+letterTail.Replace("邮件草稿","报 价乙"),
     full+letterTail.Replace("邮件草稿","报价表"),full+letterTail.Replace("邮件草稿","上一个窗口"),
     full+letterTail.Replace("邮件草稿","密码框"),full+letterTail.Replace("邮件草稿","邮件草稿」和「其他草稿"),
     full.Replace("报价甲","MailDraft")+shortTail,full.Replace("价格","数量")+letterTail,
     source+"合并后写入会议笔记的记录"+letterTail,full+letterTail.Replace("根据报价","根据备注")})
     if(!DraftQuery.Intent(invalid)||DraftQuery.Parse(invalid)!=null)throw new Exception("unsafe quote letter "+invalid);
   Console.WriteLine("PASS quote letter suffix, distinct quoted window, body only, no redirection, append or send");
 }
}
