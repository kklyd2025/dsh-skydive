using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Windows.Automation.Text;

partial class Dive {
 // Only a complete user request can select a local edit. Never treat a
 // model fill, a partial transcript, or the text inside a quote as a request.
 sealed class TextEdit {
   internal string label="",find,replacement,operation;
   internal bool all;
   internal bool Selection{get{return find==null;}}
   const string quoted=@"(?:“[^“”]+”|「[^「」]+」|『[^『』]+』|‘[^‘’]+’|""[^""]+"")";
   const string scope=@"(?:当前)?(?:输入框|文本框|编辑框|正文|"+quoted+@")(?:里|中|内)的?";
   const string start=@"\A(?:请[你您]?|麻烦[你您]?)?(?:帮我)?(?:在(?<label>"+scope+@"))?(?:把|将)?(?:(?<label>"+scope+@"))?";
   const string selected=@"(?:当前)?(?:选区|(?:我)?(?:选中|选定|选取|选择|所选)(?:的)?(?:这段|这些)?(?:文字|内容|文本|话|部分))";
   const string change=@"(?:替换为|替换成|换成|改为|改成)";
   const string transform=@"(?:转为大写|转成大写|转换为大写|改成大写|转为小写|转成小写|转换为小写|改成小写|去掉首尾空格|去除首尾空格|合并成一行|合并为一行)";
   internal static bool Intent(string command){
     if(String.IsNullOrWhiteSpace(command)||!command.Contains("选")&&command.IndexOfAny(windowQuotes)<0)return false;
     if(!Regex.IsMatch(command,@"替换|改成|改为|换成|大写|小写|首尾空格|合并成一行|合并为一行"))return false;
     string s=command.Trim().Replace(" ","");
     return Regex.IsMatch(s,start+@"(?:"+selected+@"|"+quoted+@"(?:都|全部|全都)?"+change+@")");
   }
   static string Unquote(string s){return s.Substring(1,s.Length-2);}
   // A correction changes only the replacement. Keep the original field,
   // match literal and occurrence policy, even for a replace-all request.
   internal TextEdit Revise(string command){
     var marker=Regex.Match(command,@"\A(?:既|嗯|啊)?(?:(?:不对|说错了)[ ，,。]*)?(?:再[ ，,。]*)?"+WebSearch.changeVerb+@"[ ，,。]*");
     if(!marker.Success)return null;
     var rest=command.Substring(marker.Length).Trim().TrimEnd('。','！','!');
     var parts=rest.IndexOfAny(windowQuotes)>=0?new[]{rest}:Regex.Split(rest,@"[ ，,。]*"+WebSearch.revision);
     if(parts.Length>4)return null;
     var next=(TextEdit)MemberwiseClone();
     foreach(var raw in parts){
       var part=raw.Trim();
       if(part.Length==0)return null;
       if(!Regex.IsMatch(part,@"\A"+quoted+@"\z")){
         var compact=part.Replace(" ","");
         if(SpeechBoundary.UnsafeChange(compact)||DraftQuery.HasDestination(compact)||HasLocalFiles(part)||
            Regex.IsMatch(compact,@"追加|替换|另起|填到|写到|提交|发送|删除|转账|支付|付款|回车|点击|打开|切换|然后|接着|并且|之后|不对|换成|改成|改为|说错了|算了|不要|停止|取消|暂停|关麦|静音"))return null;
       }
       var candidate=Parse("把选区改成"+part);
       if(candidate==null||candidate.replacement==null&&!Selection)return null;
       next.replacement=candidate.replacement;
       next.operation=candidate.operation;
     }
     return next;
   }
   internal static TextEdit Parse(string command){
     if(command.Length>2000||!DraftText(command))return null;
     string s=command.Trim().TrimEnd('。','！','!');
     // Spaces around quoted arguments are separators. Never normalize
     // spaces inside either the match or its replacement.
     if(s.IndexOfAny(windowQuotes)>=0&&Regex.IsMatch(s,quoted+@"\z"))
       s=Regex.Replace(s,quoted+@"| +",m0=>m0.Value[0]==' '?"":m0.Value);
     var m=Regex.Match(s,start+@"(?:(?<selected>"+selected+@")(?:(?<op>"+transform+@")|"+change+@"(?<to>"+quoted+@"|[^“”「」『』‘’""，,。！？?!\r\n]{1,100}))|(?<find>"+quoted+@")(?<all>全部|全都|都)?"+change+@"(?<to>"+quoted+@"))\z");
     if(!m.Success||m.Groups["label"].Captures.Count>1)return null;
     var edit=new TextEdit{operation=m.Groups["op"].Value,all=m.Groups["all"].Success};
     if(m.Groups["label"].Success){
       var field=Regex.Match(m.Groups["label"].Value,quoted);
       if(field.Success)edit.label=Normal(Unquote(field.Value));
       if(field.Success&&edit.label.Length==0||edit.label.Length>90||SensitiveField(edit.label))return null;
     }
     if(m.Groups["find"].Success){
       edit.find=Unquote(m.Groups["find"].Value);
       if(!DraftText(edit.find)||SensitiveField(edit.find))return null;
     }
     if(m.Groups["to"].Success){
       string value=m.Groups["to"].Value;
       if(Regex.IsMatch(value,@"\A"+quoted+@"\z"))value=Unquote(value);
       else if(Regex.IsMatch(value,@"然后|接着|之后|并且|再帮我|改成|改为|不对|不要|取消|暂停|停止|回车|大写|小写|提交|发送|付款|删除|保存|点击|打开|翻译|润色|总结|首尾空格|一行"))return null;
       if(!DraftText(value)||SensitiveField(value))return null;
       edit.replacement=value;
     }
     return edit;
   }
   // Never split a surrogate pair, CRLF, combining sequence or emoji join.
   static bool Boundary(string value,int pos){
     if(pos==0||pos==value.Length)return true;
     if(pos<0||pos>value.Length||Char.IsLowSurrogate(value[pos])||
        value[pos-1]=='\r'&&value[pos]=='\n'||value[pos-1]=='\u200d'||value[pos]=='\u200d')return false;
     int scalar=Char.ConvertToUtf32(value,pos);
     if(scalar>=0x1f3fb&&scalar<=0x1f3ff||scalar>=0x1f1e6&&scalar<=0x1f1ff)return false;
     var type=CharUnicodeInfo.GetUnicodeCategory(value,pos);
     return type!=UnicodeCategory.NonSpacingMark&&type!=UnicodeCategory.SpacingCombiningMark&&type!=UnicodeCategory.EnclosingMark;
   }
   internal void Prepare(SelectionPlan plan){
     var old=plan.old;
     if(String.IsNullOrEmpty(old)||old.Length>4096||old.Contains("\0"))throw new Exception("无法核对原文或超过 4096 字");
     int at=plan.offset,size=plan.length;
     plan.matches=1;
     if(!Selection){
       at=old.IndexOf(find,StringComparison.Ordinal);size=find.Length;
       if(at<0)throw new Exception("未找到指定的原文");
       int previous=at;
       for(int next=old.IndexOf(find,at+1,StringComparison.Ordinal);next>=0;next=old.IndexOf(find,next+1,StringComparison.Ordinal)){
         if(!all)throw new Exception("找到多处相同文字，请选中一处或明确说全部替换");
         if(next<previous+size||!Boundary(old,next)||!Boundary(old,next+size))
           throw new Exception("匹配重叠或截断字符，请重新指定原文");
         previous=next;plan.matches++;
       }
     }
     if(at<0||size<=0||size>old.Length||at>old.Length-size||!Boundary(old,at)||!Boundary(old,at+size))
       throw new Exception("选区无效或截断了字符");
     string part=old.Substring(at,size);
     if(String.IsNullOrWhiteSpace(part)||SensitiveField(part))throw new Exception("请选择不含敏感信息的普通文字");
     string insert=replacement;
     if(insert==null){
       if(operation.EndsWith("大写"))insert=part.ToUpperInvariant();
       else if(operation.EndsWith("小写"))insert=part.ToLowerInvariant();
       else if(operation.EndsWith("首尾空格"))insert=part.Trim(' ','\t','\u3000');
       else if(operation.EndsWith("一行"))insert=Regex.Replace(part,@"[ \t]*(?:\r\n|\r|\n)[ \t]*"," ");
     }
     if(!DraftText(insert))throw new Exception("替换文字为空或过长");
     if(plan.targetNote!=null)insert=Regex.Replace(insert,@"\r\n|\r|\n",Environment.NewLine);
     if(old.Length+(insert.Length-size)*plan.matches>4096)throw new Exception("替换后的内容超过 4096 字");
     plan.offset=at;plan.length=size;plan.text=insert;
     plan.output=all?old.Replace(find,insert):old.Substring(0,at)+insert+old.Substring(at+size);
     if(plan.output==old)throw new Exception("原文已符合要求，未写入");
   }
 }

 // Obtain actual offsets from UIA ranges. Searching for the selected string
 // cannot distinguish equal passages at different positions in the field.
 static bool SelectedRange(Item field,out int start,out int length,out string document){
   start=length=0;document=null;
   object obj;
   if(!field.element.TryGetCurrentPattern(TextPattern.Pattern,out obj))return false;
   var pattern=(TextPattern)obj;
   var ranges=pattern.GetSelection();
   if(ranges==null||ranges.Length==0)return false;
   if(ranges.Length!=1)throw new Exception("有多个选区，请只保留一处");
   var range=ranges[0];
   string part=range.GetText(4097);
   if(String.IsNullOrEmpty(part))return false;
   var all=pattern.DocumentRange;
   string content=all.GetText(4097);
   if(content==null||content.Length>4096)throw new Exception("输入框内容过长，无法核对选区");
   var head=all.Clone();var tail=all.Clone();
   head.MoveEndpointByRange(TextPatternRangeEndpoint.End,range,TextPatternRangeEndpoint.Start);
   tail.MoveEndpointByRange(TextPatternRangeEndpoint.Start,range,TextPatternRangeEndpoint.End);
   string prefix=head.GetText(4097),suffix=tail.GetText(4097);
   if(prefix==null||suffix==null||content!=prefix+part+suffix)throw new Exception("无法核对选区边界");
   start=prefix.Length;length=part.Length;document=content;return true;
 }
 static void VerifySelectedRange(SelectionPlan plan,Item field){
   int start,length;string content;
   if(!SelectedRange(field,out start,out length,out content)||start!=plan.offset||length!=plan.length||content!=plan.old)
     throw new Exception("选区已改变，未写入");
 }
 static SelectionPlan ReadEdit(SelectionPlan plan){
   if(!ValidWindow(plan.to))throw new Exception("编辑窗口已改变");
   var note=ClassicNote.Open(plan.to);
   if(note==null)return ReadEditField(plan);
   if(!ClassicNote.BodyLabel(plan.label))throw new Exception("请指定记事本正文");
   plan.targetNote=note;plan.field=note.Field;plan.fieldId=note.Id;
   plan.old=note.Read(4096);
   if(plan.edit.Selection){
     uint span=note.Signal(0x00b0);
     plan.offset=(int)(span&65535);plan.length=(int)(span>>16)-plan.offset;
     if(span==uint.MaxValue||plan.length<=0)throw new Exception("请先在记事本中选中文字");
   }
   return plan;
 }
 static SelectionPlan ReadEditField(SelectionPlan plan){
   if(!plan.edit.Selection)return ReadDestinationField(plan);
   var to=plan.to;
   var items=Scan(to.handle,to.process,false,false,true);
   if(items==null)throw new Exception("未能完整核对编辑区");
   foreach(var field in items){
     if(field.kind!="Edit"||!PlainField(field,to.process)||!InWindow(field.element,to.handle)||
         plan.label!=""&&Normal(field.originalName??field.name)!=plan.label)continue;
     int start,length;string document;
     if(!SelectedRange(field,out start,out length,out document))continue;
     if(plan.field!=null)throw new Exception("有多个输入框保留了选区，请明确指定名称");
     object value;
     if(!field.element.TryGetCurrentPattern(ValuePattern.Pattern,out value)||(plan.writer=(ValuePattern)value).Current.IsReadOnly||
        plan.writer.Current.Value!=document)throw new Exception("选区和可编辑原文不一致，未写入");
     plan.field=field;plan.fieldId=field.element.GetRuntimeId();plan.old=document;
     plan.offset=start;plan.length=length;
   }
   if(plan.field==null)throw new Exception("没有可核对的选区，请先在支持文字选择的输入框中选中文字");
   return plan;
 }
}
