using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using A=System.Windows.Automation.AutomationElement;

partial class Dive {
 // Only a user-addressed, visible GridPattern cell exposing ValuePattern
 // can be used. No focus change, selection, clipboard or keystroke fallback.
 sealed class GridCell {
   internal A element;
   internal int[] identity;
   internal Rect rect;
   internal Func<string> read;
   internal Action<string> set;
   internal Func<bool> current;
 }
 static InvalidOperationException CellChanged(){
   return new InvalidOperationException("无法核对表格、单元格或原值，请重新指定可见的可编辑单元格");
 }
 static bool SafeCellText(string value,bool allowEmpty){
   if(value==null||value.Length>2000)return false;
   if(value.Length==0)return allowEmpty;
   // Compatibility normalization is for the veto only. Never change
   // spaces, punctuation or the actual text shown for approval.
   string normalized;
   try{normalized=value.Normalize(NormalizationForm.FormKC);}
   catch(ArgumentException){return false;}
   var left=normalized.TrimStart();
   return left.Length!=0&&"=+-@−'".IndexOf(left[0])<0&&
     !Regex.IsMatch(normalized,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")&&!SensitiveField(normalized);
 }
 static bool SafeCellMetadata(string name){
   if(name==null||name.Length>2000)return false;
   if(name.Length==0)return true;
   string normal;
   try{normal=name.Normalize(NormalizationForm.FormKC);}
   catch(ArgumentException){return false;}
   return !SensitiveField(normal)&&!Regex.IsMatch(normal,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]");
 }
 static void CheckCellRequest(SelectionPlan plan,int row,int column){
   if(row<1||column<1||row>1048576||column>16384||plan.to==null||
      plan.label!="第"+row.ToString(CultureInfo.InvariantCulture)+"行第"+column.ToString(CultureInfo.InvariantCulture)+"列"||
      plan.append||plan.newLine||plan.edit!=null||plan.rich!=null||plan.targetNote!=null||
      !SafeCellText(plan.text,false))
     throw new InvalidOperationException("表格仅支持指定一个单元格，写入非敏感单行纯文字，不支持公式或追加");
 }
 // The composite identity is compared by the existing selection and draft
 // approval paths. Row and column alone are not stable across a grid refresh.
 static int[] CellIdentity(int row,int column,int rows,int columns,int[] table,int[] cell,params string[] labels){
   if(row<1||row>rows||column<1||column>columns||table==null||cell==null||table.Length==0||
      cell.Length==0||SameTransferId(table,cell))throw CellChanged();
   var parts=new List<int>{row,column,rows,columns,table.Length};
   parts.AddRange(table);parts.Add(cell.Length);parts.AddRange(cell);
   foreach(string name in labels){
     if(!SafeCellMetadata(name)||name.Length>256)throw CellChanged();
     parts.Add(name.Length);
     foreach(char c in name)parts.Add(c);
   }
   return parts.ToArray();
 }
 static bool UsableGridItem(A item,Shared window){
   if(item==null)return false;
   var c=item.Current;
   return c.ProcessId==window.process&&!c.IsPassword&&c.IsEnabled&&!c.IsOffscreen&&
     SafeCellMetadata(c.AutomationId)&&SafeCellMetadata(c.Name)&&InWindow(item,window.handle);
 }
 static bool GridWindowClass(IntPtr handle,string expected){
   var name=new StringBuilder(64);
   if(GetClassName(handle,name,name.Capacity)<=0)throw CellChanged();
   return name.ToString()==expected;
 }
 static IntPtr UniqueWorksheet(string title,string image,IEnumerable<IntPtr> panes){
   if(!String.Equals(System.IO.Path.GetFileName(image),"EXCEL.EXE",StringComparison.OrdinalIgnoreCase))
     throw CellChanged();
   if(String.IsNullOrEmpty(title)||title.Contains("受保护的视图")||title.Contains("受保护视图")||
      title.IndexOf("Protected View",StringComparison.OrdinalIgnoreCase)>=0)
     throw new InvalidOperationException("Excel 处于受保护的视图或无法核对标题，已停止");
   var candidates=panes.Take(2).ToArray();
   if(candidates.Length!=1||candidates[0]==IntPtr.Zero)
     throw new InvalidOperationException("无法唯一定位 Excel 工作表窗格，已停止");
   return candidates[0];
 }
 static IntPtr GridRoot(Shared window){
   if(!GridWindowClass(window.handle,"XLMAIN"))return window.handle;
   var panes=new List<IntPtr>();
   bool failed=false;
   EnumChildWindows(window.handle,(h,data)=>{
     try{
       if(SameClientOwner(h,window.handle,window.process)&&IsWindowVisible(h)&&GridWindowClass(h,"EXCEL7"))panes.Add(h);
     }catch{failed=true;}
     return !failed&&panes.Count<2;
   },IntPtr.Zero);
   if(failed||!ValidWindow(window))throw CellChanged();
   var pane=UniqueWorksheet(window.name,ProcessImage(window.process),panes);
   if(!SameClient(pane,window.handle,window.process))throw CellChanged();
   return pane;
 }
 static A OnlyGrid(Shared window,out IntPtr scope){
   scope=IntPtr.Zero;
   if(!ValidWindow(window))throw CellChanged();
   scope=GridRoot(window);
   var root=A.FromHandle(scope);
   if(root.Current.ProcessId!=window.process)throw CellChanged();
   // Search for top-level grids only. A large data table can have millions
   // of row children. Resolve a single cell directly through GetItem.
   var walk=TreeWalker.ControlViewWalker;
   var nodes=new Queue<A>();nodes.Enqueue(root);
   A found=null;
   int count=1;
   while(nodes.Count>0){
     var node=nodes.Dequeue();
     if(node.Current.IsPassword)continue;
     if((bool)node.GetCurrentPropertyValue(A.IsGridPatternAvailableProperty)){
       if(node.Current.IsOffscreen)continue;
       if(found!=null)throw new InvalidOperationException("有多个可见表格，请只保留一个目标表格");
       found=node;
       continue;
     }
     if(node.Current.ControlType==ControlType.Edit)continue;
     for(var child=walk.GetFirstChild(node);child!=null;child=walk.GetNextSibling(child)){
       if(++count>650)throw CellChanged();
       nodes.Enqueue(child);
     }
   }
   if(scope!=window.handle&&(found==null||found.Current.AutomationId!="Grid"))
     throw new InvalidOperationException("Excel 工作表未提供可核对的正文网格，已停止");
   if(!UsableGridItem(found,window)||
      found.Current.ControlType!=ControlType.DataGrid&&found.Current.ControlType!=ControlType.Table)throw CellChanged();
   return found;
 }
 // Reordering rows or columns may preserve both the accessible caption
 // and the runtime ID of a recycled slot. Bind the actual header too.
 static string CellHeaderKey(int[] id){
   if(id==null||id.Length==0)throw CellChanged();
   return String.Join(".",id.Select(n=>n.ToString(CultureInfo.InvariantCulture)));
 }
 sealed class CellHeader {
   internal int[] id;
   internal string automationId,name;
 }
 static CellHeader[] ReadCellAxis(A[] items,Shared window){
   if(items==null||items.Length>16)throw CellChanged();
   return items.Select(header=>{
     if(!UsableGridItem(header,window))throw CellChanged();
     return new CellHeader{id=header.GetRuntimeId(),automationId=header.Current.AutomationId,name=header.Current.Name};
   }).ToArray();
 }
 static string[] CellHeaderIdentity(int[] table,int[] cell,CellHeader[] columns,CellHeader[] rows){
   var seen=new HashSet<string>(StringComparer.Ordinal){CellHeaderKey(table),CellHeaderKey(cell)};
   var names=new List<string>();
   foreach(var axis in new[]{columns,rows}){
     if(axis==null||axis.Length>16)throw CellChanged();
     names.Add(axis.Length.ToString(CultureInfo.InvariantCulture));
     var caption=new StringBuilder();var identifiers=new StringBuilder();
     foreach(var header in axis){
       if(header==null||!SafeCellMetadata(header.automationId)||!SafeCellMetadata(header.name))throw CellChanged();
       var key=CellHeaderKey(header.id);
       if(!seen.Add(key))throw CellChanged();
       names.Add(key);names.Add(header.automationId);names.Add(header.name);
       caption.Append(header.name.Trim());identifiers.Append(header.automationId.Trim());
     }
     // Multi-level headings can split a sensitive label across levels.
     if(!SafeCellMetadata(caption.ToString())||!SafeCellMetadata(identifiers.ToString()))throw CellChanged();
   }
   return names.ToArray();
 }
 static bool HasCellHeaders(bool advertised,bool available){
   if(advertised!=available)throw CellChanged();
   return available;
 }
 static string[] CellHeaders(A cell,Shared window,int[] tableId,int[] cellId){
   object pattern;
   bool advertised=(bool)cell.GetCurrentPropertyValue(A.IsTableItemPatternAvailableProperty);
   if(!HasCellHeaders(advertised,cell.TryGetCurrentPattern(TableItemPattern.Pattern,out pattern)))return new string[0];
   var info=((TableItemPattern)pattern).Current;
   return CellHeaderIdentity(tableId,cellId,ReadCellAxis(info.GetColumnHeaderItems(),window),
     ReadCellAxis(info.GetRowHeaderItems(),window));
 }
 static bool CellPosition(int row,int column,int[] tableId,int r,int c,int rowSpan,int columnSpan,int[] gridId){
   return r==row-1&&c==column-1&&rowSpan==1&&columnSpan==1&&SameTransferId(tableId,gridId);
 }
 static bool CellPosition(int row,int column,int[] tableId,GridItemPattern pattern){
   var at=pattern.Current;
   return CellPosition(row,column,tableId,at.Row,at.Column,at.RowSpan,at.ColumnSpan,at.ContainingGrid.GetRuntimeId());
 }
 static string WorksheetAddress(int row,int column){
   if(row<1||row>1048576||column<1||column>16384)throw CellChanged();
   string address=row.ToString(CultureInfo.InvariantCulture);
   while(column>0){column--;address=(char)('A'+column%26)+address;column/=26;}
   return address;
 }
 static bool CellActionSafe(string address,ControlType kind,string id,string name,bool invoke,bool toggle){
   if(toggle)return false;
   if(address==null)return !invoke;
   return kind==ControlType.DataItem&&id==address&&name==address;
 }
 static bool WritableCell(A item,Shared window,ControlType kind,Rect box,string automationId,string address){
   var info=item.Current;
   return info.ProcessId==window.process&&info.ControlType==kind&&info.BoundingRectangle==box&&
     info.IsEnabled&&!info.IsOffscreen&&!info.IsPassword&&info.AutomationId==automationId&&SafeCellMetadata(info.Name)&&
     Object.Equals(item.GetCurrentPropertyValue(ValuePattern.IsReadOnlyProperty,true),false)&&
     CellActionSafe(address,kind,info.AutomationId,info.Name,
       (bool)item.GetCurrentPropertyValue(A.IsInvokePatternAvailableProperty),
       (bool)item.GetCurrentPropertyValue(A.IsTogglePatternAvailableProperty));
 }
 static GridCell LocateCell(Shared window,int row,int column){
   IntPtr scope;
   var table=OnlyGrid(window,out scope);
   var grid=(GridPattern)table.GetCurrentPattern(GridPattern.Pattern);
   int rows=grid.Current.RowCount,columns=grid.Current.ColumnCount;
   // Excel's first UIA row and column are headers. Never retry a
   // neighbouring slot. Require both A1 identifiers and GridItem coordinates.
   bool excel=scope!=window.handle;
   string address=excel?WorksheetAddress(row,column):null;
   int r=excel?row:row-1,c=excel?column:column-1;
   if(row<1||column<1||r>=rows||c>=columns)throw CellChanged();
   var cell=grid.GetItem(r,c);
   if(!UsableGridItem(cell,window))throw CellChanged();
   var kind=cell.Current.ControlType;
   if(kind!=ControlType.Edit&&kind!=ControlType.DataItem&&kind!=ControlType.Custom)throw CellChanged();
   var position=(GridItemPattern)cell.GetCurrentPattern(GridItemPattern.Pattern);
   var writer=(ValuePattern)cell.GetCurrentPattern(ValuePattern.Pattern);
   var tableId=table.GetRuntimeId();var cellId=cell.GetRuntimeId();
   var box=cell.Current.BoundingRectangle;
   var names=new[]{table.Current.Name,table.Current.AutomationId,cell.Current.AutomationId,kind.ProgrammaticName};
   var headers=CellHeaders(cell,window,tableId,cellId);
   var id=CellIdentity(row,column,rows,columns,tableId,cellId,names.Concat(headers).ToArray());
   Func<bool> current=()=>{
     if(!ValidWindow(window)||scope!=window.handle&&GridRoot(window)!=scope||!UsableGridItem(table,window)||!InWindow(cell,window.handle)||
        box.IsEmpty||box.Width<2||box.Height<2||!Bounds(window.handle).Contains(box)||
        !table.Current.BoundingRectangle.Contains(box)||!WritableCell(cell,window,kind,box,names[2],address))return false;
     if(!CellPosition(r+1,c+1,tableId,position)||!SameTransferId(tableId,table.GetRuntimeId())||
        grid.Current.RowCount!=rows||grid.Current.ColumnCount!=columns||!SameTransferId(cellId,cell.GetRuntimeId())||
        names[0]!=table.Current.Name||names[1]!=table.Current.AutomationId)return false;
     // Recycled slots may reuse an ID while the original pattern still
     // reports the former position. Check the newly resolved slot itself.
     var slot=grid.GetItem(r,c);
     return slot!=null&&SameTransferId(cellId,slot.GetRuntimeId())&&WritableCell(slot,window,kind,box,names[2],address)&&
       headers.SequenceEqual(CellHeaders(slot,window,tableId,cellId))&&
       CellPosition(r+1,c+1,tableId,(GridItemPattern)slot.GetCurrentPattern(GridItemPattern.Pattern));
   };
   // A missing Value property must not be mistaken for a blank cell.
   return new GridCell{element=cell,identity=id,rect=box,current=current,
     read=()=>cell.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string,set=writer.SetValue};
 }
 static string ReadBoundCell(GridCell cell,string expected=null){
   if(!cell.current())throw CellChanged();
   string value=cell.read();
   if(!SafeCellText(value,true)||!cell.current())throw CellChanged();
   // A transient old value may still settle. Only confirm a match if it
   // survived the identity probe, before advancing to the next operation.
   if(value==expected&&(cell.read()!=value||!cell.current()))throw CellChanged();
   return value;
 }
 static SelectionPlan ReadTableCell(SelectionPlan plan,int row,int column){
   return PreviewCell(plan,row,column,LocateCell);
 }
 static SelectionPlan PreviewCell(SelectionPlan plan,int row,int column,Func<Shared,int,int,GridCell> locate){
   CheckCellRequest(plan,row,column);
   var cell=locate(plan.to,row,column);
   plan.old=ReadBoundCell(cell);
   plan.field=new Item{kind="Edit",name=plan.label,element=cell.element,rect=cell.rect};
   plan.fieldId=cell.identity.ToArray();
   return plan;
 }
 static GridCell RebindCell(SelectionPlan plan,Func<Shared,int,int,GridCell> locate){
   if(plan.fieldId==null||plan.fieldId.Length<2||plan.field==null||plan.field.name!=plan.label||
      plan.field.kind!="Edit"||plan.output!=null&&plan.text!=plan.output)throw CellChanged();
   int row=plan.fieldId[0],column=plan.fieldId[1];
   CheckCellRequest(plan,row,column);
   var cell=locate(plan.to,row,column);
   if(!SameTransferId(plan.fieldId,cell.identity)||cell.rect!=plan.field.rect)throw CellChanged();
   return cell;
 }
 static void CommitTableCell(SelectionPlan preview,SelectionPlan fresh,Func<bool> valid){
   WriteBoundCell(preview,fresh,valid,LocateCell);
 }
 static void WriteBoundCell(SelectionPlan preview,SelectionPlan fresh,Func<bool> valid,Func<Shared,int,int,GridCell> locate){
   string approved=preview.output,original=preview.old;
   if(preview.to==null)throw CellChanged();
   var targetWindow=CopyWindow(preview.to);
   if(preview.dispatched||fresh.dispatched||!valid())throw new OperationCanceledException();
   if(!SameWindow(targetWindow,preview.to)||!SameWindow(targetWindow,fresh.to)||preview.label!=fresh.label||preview.text!=fresh.text||
      preview.output!=preview.text||preview.old!=fresh.old||!SameTransferId(preview.fieldId,fresh.fieldId)||
      preview.fieldId.Length<2||preview.field==null||fresh.field==null||!SameTransferItem(preview.field,fresh.field))
     throw CellChanged();
   CheckCellRequest(preview,preview.fieldId[0],preview.fieldId[1]);
   var cell=RebindCell(fresh,locate);
   if(ReadBoundCell(cell)!=original)throw CellChanged();
   if(original==approved)return;
   // ValuePattern reads and the dispatcher guard may pump a table refresh.
   // Check the mapping again after the final read and keep cancellation last.
   if(!valid()||!cell.current()||cell.read()!=original||!valid()||
      ReadBoundCell(cell)!=original||!valid()||preview.dispatched||fresh.dispatched||
      preview.old!=original||fresh.old!=original||preview.output!=approved||preview.text!=approved||
      fresh.text!=approved||!SafeCellText(approved,false)||!SameTransferId(preview.fieldId,cell.identity)||
      !SameTransferId(fresh.fieldId,cell.identity)||!SameWindow(targetWindow,preview.to)||!SameWindow(targetWindow,fresh.to))
     throw new OperationCanceledException();
   preview.dispatched=true;
   cell.set(approved);
 }
 static string ReadTableValue(SelectionPlan fresh){
   return ReadBoundCell(RebindCell(fresh,LocateCell),fresh.text);
 }
}
