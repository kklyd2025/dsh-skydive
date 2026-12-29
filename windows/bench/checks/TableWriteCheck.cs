using System;
using System.IO;
using System.Linq;
using System.Windows;

partial class Dive {
 static void CheckTableHeaders(){
   var grid=new[]{42,101};var cell=new[]{42,201};
   Func<int,string,CellHeader> header=(id,name)=>new CellHeader{id=new[]{42,id},name=name,automationId=""};
   var columns=new[]{header(301,"报价"),header(302,"金额")};
   var rows=new[]{header(303,"北区"),header(304,"客户甲")};
   var original=CellHeaderIdentity(grid,cell,columns,rows);
   if(!HasCellHeaders(true,true)||HasCellHeaders(false,false)||
      !original.SequenceEqual(CellHeaderIdentity(grid,cell,columns,rows))||
      original.SequenceEqual(CellHeaderIdentity(grid,cell,columns.Reverse().ToArray(),rows))||
      original.SequenceEqual(CellHeaderIdentity(grid,cell,columns.Take(1).ToArray(),columns.Skip(1).Concat(rows).ToArray())))
     throw new Exception("table header ordering or axis boundary");
   foreach(string cause in new[]{"missing","unadvertised","absentRow","noMetadata","alias","duplicate","sameAxis",
     "oversized","split","splitId","control","malformed"}){
     var a=header(501,"名称");var b=header(502,"价格");
     var axis=new[]{a,b};
     if(cause=="noMetadata")b.name=null;
     if(cause=="alias")a.id=cell;
     if(cause=="duplicate")b.id=rows[1].id;
     if(cause=="sameAxis")b.id=a.id;
     if(cause=="oversized")axis=Enumerable.Range(0,17).Select(n=>header(n,"金额")).ToArray();
     if(cause=="split"){a.name="密 ";b.name=" 码";}
     if(cause=="splitId"){a.automationId="ＡＰＩ";b.automationId="＿ＫＥＹ";}
     if(cause=="control")b.name="密\0码";
     if(cause=="malformed")a.name="\ud800";
     try{
       HasCellHeaders(cause!="unadvertised",cause!="missing");
       CellHeaderIdentity(grid,cell,axis,cause=="absentRow"?null:rows);
       throw new Exception("table metadata accepted "+cause);
     }catch(InvalidOperationException){}
   }
   Console.WriteLine("PASS table multi-level header keys, separate axes, optional plain grid and 12 missing, duplicate or unsafe header cases");
 }
 // Deterministic provider seam only. No desktop enumeration or real cells.
 public static void CheckTableWrite(){
   CheckTableHeaders();
   var dataItem=System.Windows.Automation.ControlType.DataItem;
   if(WorksheetAddress(2,3)!="C2"||WorksheetAddress(1,26)!="Z1"||WorksheetAddress(1,27)!="AA1"||
      WorksheetAddress(1048576,16384)!="XFD1048576"||
      !CellActionSafe("C2",dataItem,"C2","C2",true,false)||
      CellActionSafe("C2",dataItem,"B1","B1",true,false)||
      CellActionSafe("C2",dataItem,"C2","B1",false,false)||
      CellActionSafe("C2",dataItem,"C2","C2",true,true)||
      CellActionSafe(null,dataItem,"C2","C2",true,false)||
      CellActionSafe("C2",System.Windows.Automation.ControlType.Edit,"C2","C2",true,false))
     throw new Exception("Excel address and action guard");
   Console.WriteLine("PASS Excel address checks, header offset guard, mismatches and generic invoke veto");
   var pane=new IntPtr(78);
   if(UniqueWorksheet("工作簿1 - Excel","excel.exe",new[]{pane})!=pane)throw new Exception("sheet pane");
   Action<string,string,IntPtr[]> rejectPane=(title,image,panes)=>{
     try{UniqueWorksheet(title,image,panes);}catch(InvalidOperationException){return;}
     throw new Exception("ambiguous or protected Excel pane accepted");
   };
   rejectPane("工作簿1","EXCEL.EXE",new IntPtr[0]);
   rejectPane("工作簿1","EXCEL.EXE",new[]{pane,new IntPtr(79)});
   rejectPane("工作簿1","EXCEL.EXE",new[]{IntPtr.Zero});
   rejectPane("工作簿1","other.exe",new[]{pane});
   rejectPane("报价621.xlsx [受保护的视图] - Excel","EXCEL.EXE",new[]{pane});
   rejectPane("Book [Protected View]","EXCEL.EXE",new[]{pane});
   var rejected=new[]{null,""," ","=A1","  +1","-2","@cmd","　＝2","＋１","−12","'=1",
     "\t=3","first\rnext","one\ntwo","one\u2028two","\u200b=1","a\u202eb","密码","API_KEY",
     "验证码",new string('a',2001)};
   foreach(string text in rejected)
     if(SafeCellText(text,false))throw new Exception("unsafe table input");
   if(!SafeCellText("",true)||!SafeCellText("  报价 1200 元 ",false)||!SafeCellText("项目 A+B",false))
     throw new Exception("valid plain text rejected");
   Console.WriteLine("PASS table text blocked="+rejected.Length+" formula, full-width signs, controls, sensitive and length");
   int count=0;
   foreach(string cause in new[]{"ok","equal","blank","source","readOnly","old","lateOld","header","cell","grid",
     "columnCount","position","label","wrongWindow","outside","cancel","interrupt","oldFormula","formula","tamper",
     "append","second","lateError","readback","retired","lateFormula","lateIdentity","headerWidth",
     "headerSwapped","headerGone","readMove","lastReadMove","lateWindow","lateValue","lateCancel",
     "readbackDrift","readbackMoved","mergedRow","mergedColumn","slotRow","slotColumn","foreignGrid",
     "readbackMerged","readbackMissing","readbackHeader","emptyMetadata"}){
     count++;
     var to=new Shared{process=42,handle=new IntPtr(1234),name="月报"};
     const string content="  项目 A+B  ";
     string value=cause=="equal"?content:cause=="blank"?"":"原始记录";
     var box=new Rect(-10,25,90,30);
     int writes=0,reads=0,checks=0,readbacks=0;
     bool changing=false,held=true;
     int[] gridId=new[]{42,101};
     Func<Shared,int,int,GridCell> locate=(window,row,column)=>{
       if(!SameWindow(window,to)||row!=2||column!=3)throw new Exception("invalid provider address");
       int[] identity=CellIdentity(row,column,5,changing&&cause=="columnCount"?6:7,
         new[]{42,changing&&cause=="grid"?100:101},new[]{42,changing&&cause=="cell"?200:201},
         CellHeaderKey(changing&&cause=="headerGone"?null:new[]{42,changing&&cause=="headerSwapped"?302:301}),
         changing&&cause=="header"?"密码":changing&&cause=="headerWidth"?"ＡＰＩ＿ＫＥＹ":"名称");
       return new GridCell{identity=identity,rect=changing&&cause=="position"?new Rect(-9,25,90,30):box,
         current=()=>held&&!(changing&&cause=="readOnly")&&
           HasCellHeaders(true,cause!="readbackHeader"||writes==0)&&
           CellPosition(row,column,gridId,changing&&cause=="slotRow"?2:1,changing&&cause=="slotColumn"?3:2,
             changing&&cause=="mergedRow"||writes>0&&cause=="readbackMerged"?2:1,
             changing&&cause=="mergedColumn"?2:1,changing&&cause=="foreignGrid"?new[]{42,100}:gridId),
         read=()=>{
           if(changing&&cause=="emptyMetadata"||writes>0&&cause=="readbackMissing")return null;
           if(changing&&writes==0){
             reads++;
             if(reads==2&&cause=="lateOld")value="用户输入";
             if(reads==2&&cause=="readMove"||reads==3&&cause=="lastReadMove")held=false;
           }
           if(writes>0&&++readbacks==2){
             if(cause=="readbackDrift")value="外部重算";
             if(cause=="readbackMoved")held=false;
           }
           return value;
         },
         set=s=>{
           if(s!=content)throw new Exception("altered table data");
           ++writes;value=s;
           if(cause=="lateError")throw new IOException("late");
         }};
     };
     Func<SelectionPlan> preview=()=>{
       var plan=new SelectionPlan{to=CopyWindow(to),label="第2行第3列",text=content};
       PreviewCell(plan,2,3,locate);
       PrepareOutput(plan);
       return plan;
     };
     var approved=preview();var fresh=preview();
     if(cause=="source")fresh.output=null;
     if(cause=="label")fresh.label="第3行第2列";
     if(cause=="wrongWindow")fresh.to.process++;
     if(cause=="outside")approved.fieldId[0]=fresh.fieldId[0]=0;
     if(cause=="old")value="修改";
     if(cause=="oldFormula")value="=SUM(A1:A2)";
     if(cause=="formula")approved.text=approved.output=fresh.text=fresh.output="=1+1";
     if(cause=="tamper")approved.output="改写";
     if(cause=="append")fresh.append=true;
     changing=true;
     Func<bool> valid=()=>{
       checks++;
       if(checks==3&&cause=="lateFormula")approved.output="=1+1";
       if(checks==3&&cause=="lateIdentity")fresh.fieldId[0]++;
       if(checks==3&&cause=="lateWindow"){approved.to.process++;fresh.to.process++;}
       if(checks==3&&cause=="lateValue")value="用户编辑";
       return cause!="cancel"&&(cause!="interrupt"||checks<3)&&(cause!="lateCancel"||checks<4);
     };
     bool failed=false;
     try{WriteBoundCell(approved,fresh,valid,locate);}
     catch(InvalidOperationException){failed=true;}
     catch(OperationCanceledException){failed=true;}
     catch(IOException e){if(cause!="lateError"||e.Message!="late")throw;failed=true;}
     bool stale=cause=="retired"||cause=="readbackMoved"||cause=="readbackDrift"||
       cause=="readbackMerged"||cause=="readbackMissing"||cause=="readbackHeader";
     bool sent=cause=="ok"||cause=="blank"||cause=="source"||cause=="second"||cause=="lateError"||
       cause=="readback"||stale;
     if(writes!=(sent?1:0)||approved.dispatched!=sent||
        failed!=((!sent&&cause!="equal")||cause=="lateError"))throw new Exception("table commit veto "+cause);
     if(sent){
       try{WriteBoundCell(approved,fresh,valid,locate);throw new Exception("table duplicate allowed");}
       catch(OperationCanceledException){}
       if(writes!=1)throw new Exception("table duplicate write");
       if(cause=="retired")held=false;
       if(cause=="readback")value="外部修改";
       try{
         var result=ReadBoundCell(RebindCell(fresh,locate),fresh.text);
         if(stale||result!=(cause=="readback"?"外部修改":content))throw new Exception("invalid table readback");
       }catch(InvalidOperationException){if(!stale)throw;}
       if(writes!=1)throw new Exception("table readback retried a write");
     }
   }
   Console.WriteLine("PASS table synthetic cell guards="+count+" identity, position, cancellation, single dispatch and readback");
 }
}
