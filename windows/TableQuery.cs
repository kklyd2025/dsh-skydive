using System;
using System.Globalization;
using System.Text.RegularExpressions;

partial class Dive {
 // Coordinates always come from the explicit destination, never the
 // contents of a page, a model reply, or a spreadsheet's current cell.
 sealed class TableQuery {
   internal readonly int row,column;
   internal readonly string Label;
   TableQuery(int r,int c){
     row=r;column=c;
     Label="第"+r.ToString(CultureInfo.InvariantCulture)+"行第"+c.ToString(CultureInfo.InvariantCulture)+"列";
   }
   const string digits=@"(?:[1-9][0-9]{0,6}|[一二三四五六七八九两]|[一二三四五六七八九]?十[一二三四五六七八九]?)";
   static int Number(string value){
     if(value[0]>='1'&&value[0]<='9')return Int32.Parse(value,CultureInfo.InvariantCulture);
     const string chinese="零一二三四五六七八九";
     int ten=value.IndexOf('十');
     if(ten<0)return value=="两"?2:chinese.IndexOf(value[0]);
     return 10*(ten==0?1:chinese.IndexOf(value[0]))+(ten==value.Length-1?0:chinese.IndexOf(value[ten+1]));
   }
   internal static TableQuery Parse(string raw){
     if(String.IsNullOrEmpty(raw)||raw.Length>24)return null;
     raw=Regex.Replace(raw,@"[０-９]",m=>((char)('0'+m.Value[0]-'０')).ToString());
     var address=Regex.Match(raw,@"\A第(?<r>"+digits+@")行第(?<c>"+digits+@")列\z");
     if(!address.Success)return null;
     var r=Number(address.Groups["r"].Value);var c=Number(address.Groups["c"].Value);
     return r>1048576||c>16384?null:new TableQuery(r,c);
   }
   internal static bool SplitNumber(string raw){
     return Regex.IsMatch(raw,@"第[ \d零〇一二三四五六七八九十百千万两]*[\d零〇一二三四五六七八九十百千万两] +[\d零〇一二三四五六七八九十百千万两]");
   }
   const string ordinal=@"第[0-9０-９一二三四五六七八九两十]{1,7}";
   const string rowPart=ordinal+"行",columnPart=ordinal+"列";
   const string fullCell=rowPart+columnPart;
   const string sameRow=@"(?:同一?行的?"+columnPart+"|"+columnPart+"同一?行)";
   const string sameColumn=@"(?:同一?列的?"+rowPart+"|"+rowPart+"同一?列)";
   // Resolve shorthand once, before any previews. "Same" must identify
   // one axis across all earlier destinations, never the focused cell.
   static TableQuery ResolveCell(string phrase,TableQuery[] earlier,int index){
     if(phrase.IndexOf('同')<0)return Parse(phrase);
     if(index==0)return null;
     bool keepRow=Regex.IsMatch(phrase,@"\A"+sameRow+@"\z");
     var first=earlier[0];
     for(int i=1;i<index;i++){
       if(keepRow?earlier[i].row!=first.row:earlier[i].column!=first.column)return null;
     }
     string given=Regex.Match(phrase,ordinal+@"[行列]").Value;
     return Parse(keepRow?"第"+first.row.ToString(CultureInfo.InvariantCulture)+"行"+given:
       given+"第"+first.column.ToString(CultureInfo.InvariantCulture)+"列");
   }
   // A single address is a range only with an explicit start marker.
   // An enumerated list must assign exactly one distinct cell per source.
   internal static TableQuery[] Sequence(string tail,int count,out string destination){
     destination=null;
     if(count<2||count>3||String.IsNullOrEmpty(tail)||tail.Length>320||SplitNumber(tail))return null;
     const string name=@"(?<dest>「[^「」]{2,120}」|“[^“”]{2,120}”|""[^""]{2,120}""|[\p{L}\p{N}_-]{2,60}?)";
     const string cell=@"(?<cell>"+fullCell+")";
     const string following=@"(?<cell>"+fullCell+"|"+sameRow+"|"+sameColumn+")";
     const string write=@"(?:填到|填写到|填入|写入|写到|写进)";
     // Only a trailing bare 开始 defaults to downward. In the leading
     // 从...开始 form the direction must be complete before the verb.
     const string direction=@"(?<axis>向下|向右)";
     var m=Regex.Match(tail,@"\A(?:依次\s*"+write+@"\s*"+name+@"的\s*"+cell+
       @"(?:(?<range>开始"+direction+@"?)|(?:\s*[和与及、]\s*"+following+@"){1,2})|"+
       @"(?:依次\s*)?从\s*"+cell+@"(?<range>开始"+direction+")"+write+@"\s*"+name+@")\z");
     if(!m.Success)return null;
     // An extra or unfinished direction cannot become part of a bare title.
     var title=m.Groups["dest"].Value;
     if(title==TransferLabel(title)&&Regex.IsMatch(title,@"[向往](?:[上下左右]|\z)|[横纵竖斜]向|开始"))return null;
     var labels=m.Groups["cell"].Captures;
     var cells=new TableQuery[count];
     if(m.Groups["range"].Success){
       var start=Parse(labels[0].Value);
       bool right=m.Groups["axis"].Value=="向右";
       if(start==null||(right?start.column>16384-(count-1):start.row>1048576-(count-1)))return null;
       for(int i=0;i<count;i++)cells[i]=right?new TableQuery(start.row,start.column+i):new TableQuery(start.row+i,start.column);
     }else{
       if(labels.Count!=count)return null;
       for(int i=0;i<count;i++){
         cells[i]=ResolveCell(labels[i].Value,cells,i);
         if(cells[i]==null)return null;
         for(int j=0;j<i;j++)if(cells[j].Label==cells[i].Label)return null;
       }
     }
     destination=title;
     return cells;
   }
   // Malformed, partial, range and unsupported spreadsheet references
   // must not fall through to a named text field or a window's only edit.
   internal static bool Reserved(string raw){
     if(String.IsNullOrEmpty(raw))return false;
     return Regex.IsMatch(raw,@"单元格|\A同一?[行列]的?(?:第|\z)|第.{0,24}?[行列]|[\p{N}零〇一二三四五六七八九十百千万两][行列]|[行列][第\d]|(?:\A|[!！:：的])(?:\$?[A-Za-zＡ-Ｚａ-ｚ]{1,3}\$?\d+|[Rr]\d+[Cc]\d+)(?:\z|[:：,，、到至])");
   }
 }
}
