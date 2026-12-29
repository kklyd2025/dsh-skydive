using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

partial class Dive {
 // Keep filenames literal throughout. They never become another instruction,
 // a model prompt, a shell pattern or command-line arguments.
 sealed class FileQuery {
   const string lookup=@"(?:查找|找一下|找出|找|列出|筛选|搜索)";
   const string prefix=@"^(?:请)?(?:帮我)?(?:把|将)?(?:从|在)?";
   const string selection=@"(?:当前)?(?:选中|选好|选择)(?:的)?(?:这些)?文件";
   const string folder=@"(?:(?:当前|这个)(?:文件夹|目录)|(?<downloads>下载(?:文件夹|目录)))";
   const string quoted=@"(?:「[^」]+」|“[^”]+”|""[^""]+"")";
   const string drop=@"(?:拖到|拖入|投放到|放到)";
   const string number=@"[一二两三四五六七八九1-9]";
   const string recent=@"(?:刚才|刚刚|上次)";
   const string referred=recent+@"?(?:找到|查到|搜到|搜索到|列出|筛选出)的";
   const string unit=@"(?:份|个|项)";
   const string digits=@"[零一二两三四五六七八九十百0-9]+";
   const string counted=@"(?<counted>[这那](?<total>"+number+@")?"+unit+@"文件)";
   // Keep invalid ranges local too, so a malformed file selection cannot
   // fall through to a model action or become a generic pointer drag.
   const string reference=@"(?:"+referred+@"|"+recent+@"的?[这那](?:"+digits+@")?"+unit+@"文件|这些文件|(?:(?:倒数)?第"+digits+@"(?:"+unit+@"?(?:到|至)第?"+digits+@")?|(?:前|后|最后)"+digits+@")"+unit+@"(?:文件)?(?=和|及|、|"+drop+@"))";
   internal string path,term,extension,destination;
   internal bool selected,downloads,oldest,size,recall;
   internal int limit;
   int expectedCount;
   internal int[] indices;
   internal DateTime? start,end;
   internal bool Explorer{get{return path==null&&!downloads;}}
   internal static bool Intent(string text){
     if(String.IsNullOrEmpty(text))return false;
     if(FileOrder.Intent(text))return true;
     string recipient;
     if(DropRequest(text)&&ParseDrop(text,out recipient)!=null&&recipient!=null)return false;
     string s=text.Replace(" ","");
     return Regex.IsMatch(s,prefix+@"(?:"+lookup+@")?(?:从|在)?(?:"+folder+@"|"+selection+@"(?=里|中|内|的|最|按|"+lookup+@")|(?=[「“""][A-Za-z]:\\)"+quoted+@"(?!"+drop+@"|到))")||
       Regex.IsMatch(s,prefix+lookup+selection+@"[。！]?$")||
       Regex.IsMatch(s,prefix+reference+@".*"+drop);
   }
   internal static bool Refers(string text){
     if(!Intent(text))return false;
     try{return FileOrder.Intent(text)?FileOrder.Parse(text).source.recall:Parse(text).recall;}
     catch(FormatException){return false;}
   }
   internal static bool ContainsRequest(string text){
     if(String.IsNullOrEmpty(text))return false;
     if(FileOrder.Intent(text))return true;
     if(!Regex.IsMatch(text,@"文件|目录|[A-Za-z]:\\|拖到|拖入|投放到|放到"))return false;
     return Intent(text)||RawClauses(text).Skip(1).Any(Intent);
   }
   static Exception Usage(){
     return new FormatException("请指定文件范围和条件，例如“找当前文件夹里最新的三份PDF”或“把第二份文件拖到邮件”");
   }
   internal static FileQuery Parse(string text){
     var parts=RawClauses(text);
     if(parts.Length==2){
       var first=ParseSingle(parts[0]);
       var second=ParseSingle(parts[1]);
       if(first.destination!=null||!second.recall)throw Usage();
       first.indices=second.indices;first.destination=second.destination;first.expectedCount=second.expectedCount;
       return first;
     }
     return ParseSingle(text);
   }
   internal static FileQuery ParseSingle(string text,bool organize=false){
     var s=text.Trim().TrimEnd('。','！');
     if(s.Length>1000||Regex.IsMatch(s,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")||ClauseBreaks(s,true).Any())throw Usage();
     var q=new FileQuery();
     // Locate the verb outside quoted path/name literals only.
     var plain=Regex.Replace(s,quoted,m=>new string('_',m.Length));
     var verb=Regex.Match(plain,drop);
     if(verb.Success){
       if(organize)throw Usage();
       var to=s.Substring(verb.Index+verb.Length).Trim();
       if(!Regex.IsMatch(to,"^"+TransferName+@"\z")||Regex.IsMatch(plain.Substring(verb.Index+verb.Length),drop+@"|不要|取消|停止|改成|改为|别拖|不对|说错了|算了|[;；]"))throw Usage();
       q.destination=TransferLabel(to).Trim();
       if(q.destination.Length<2)throw Usage();
       s=s.Substring(0,verb.Index).Trim();
     }
     s=Regex.Replace(s,prefix,"").Trim();
     string compact=s.Replace(" ","");
     // A stated total describes the previous list, never a request to
     // silently take the first N entries from a larger result.
     var list=Regex.Match(compact,@"\A(?:"+referred+@"(?:"+counted+@"|文件)|"+recent+@"的?"+counted+
       @")(?:(?:里|中|内)的?(?=.+)|\z)");
     if(list.Success){
       if(q.destination==null&&!organize)throw Usage();
       if(list.Groups["counted"].Success)
         q.expectedCount=list.Groups["total"].Success?Ordinal("第"+list.Groups["total"].Value):1;
       compact=compact.Substring(list.Length);
       if(compact.Length==0){q.recall=true;return q;}
     }
     var span=Regex.Match(compact,@"\A(?:"+referred+@")?(?:第(?<lo>"+number+@")"+unit+@"?(?:到|至)第?(?<hi>"+number+
       @")|(?<side>前|后|最后)(?<count>"+number+@"))"+unit+@"(?:文件)?\z");
     if(span.Success){
       if(q.destination==null&&!organize)throw Usage();
       q.recall=true;
       if(span.Groups["side"].Success){
         int count=Ordinal("第"+span.Groups["count"].Value);
         q.indices=Enumerable.Range(span.Groups["side"].Value=="前"?1:-count,count).ToArray();
       }else{
         int lo=Ordinal("第"+span.Groups["lo"].Value),hi=Ordinal("第"+span.Groups["hi"].Value);
         if(hi<=lo)throw Usage();
         q.indices=Enumerable.Range(lo,hi-lo+1).ToArray();
       }
       return q;
     }
     const string one=@"(?<ordinal>(?:倒数)?第"+number+@"|最后一)(?:份|个|项)(?:文件)?";
     var pick=Regex.Match(compact,@"^(?:(?:"+referred+@"|这些)文件|(?:"+referred+@")?"+one+@"(?:[和及、]"+one+@"){0,8})$");
     if(pick.Success){
       if(q.destination==null&&!organize)throw Usage();
       q.recall=true;
       q.indices=pick.Groups["ordinal"].Captures.Cast<Capture>().Select(n=>n.Value=="最后一"?-1:
         n.Value.StartsWith("倒数",StringComparison.Ordinal)?-Ordinal(n.Value.Substring(2)):Ordinal(n.Value)).ToArray();
       return q;
     }
     var src=Regex.Match(s,@"^(?<find>"+lookup+@")?\s*(?:在|从)?\s*(?:(?<selected>"+selection+@")|"+folder+@"|(?<path>"+quoted+@"))\s*(?:里|中|内)?(?:的)?\s*(?<find>"+lookup+@")?\s*(?<rest>.*)$");
     if(!src.Success||!organize&&q.destination==null&&!src.Groups["find"].Success)throw Usage();
     q.selected=src.Groups["selected"].Success;
     q.downloads=src.Groups["downloads"].Success;
     if(src.Groups["path"].Success)q.path=TransferLabel(src.Groups["path"].Value);
     string filter=src.Groups["rest"].Value.Trim();
     var day=Regex.Match(filter,@"^(今天|昨天|最近七天|最近7天)(?:修改)?(?:的)?");
     if(day.Success){
       var today=DateTime.Today;
       string period=day.Groups[1].Value;
       q.start=today.AddDays(period=="今天"?0:period=="昨天"?-1:-6).ToUniversalTime();
       q.end=today.AddDays(period=="昨天"?0:1).ToUniversalTime();
       filter=filter.Substring(day.Length).Trim();
     }
     var order=Regex.Match(filter,@"^(?<sort>(?:按修改时间)?(?:最新|最近修改|最早修改|最早)|最大|最小)(?:的)?\s*(?:(?<count>"+number+@")\s*(?:个|份|项))?");
     if(order.Success){
       string sort=order.Groups["sort"].Value;
       q.size=sort=="最大"||sort=="最小";
       q.oldest=sort.Contains("最早")||sort=="最小";
       q.limit=order.Groups["count"].Success?Ordinal("第"+order.Groups["count"].Value):1;
       filter=filter.Substring(order.Length).Trim();
     }
     var name=Regex.Match(filter,@"^(?:(?:文件名|名称)?(?:包含|含有|带有))?\s*("+quoted+@")\s*(?:的)?");
     if(name.Success){
       q.term=TransferLabel(name.Groups[1].Value);
       if(String.IsNullOrWhiteSpace(q.term)||q.term.IndexOfAny(Path.GetInvalidFileNameChars())>=0)throw Usage();
       filter=filter.Substring(name.Length);
     }
     var kind=Regex.Match(filter.Trim(),@"^(?:\.?(?<ext>[A-Za-z][A-Za-z0-9]{0,11})\s*)?(?:文件)?$");
     if(!kind.Success){
       if(q.term!=null||!Regex.IsMatch(filter,@"^[\u4e00-\u9fff]{2,24}$")||
          Regex.IsMatch(filter,@"不要|取消|停止|改|别|不|除|仅|只|最|第|个|份|包含|所有|全部|文件|目录|拖|发送|上传|删除"))throw Usage();
       q.term=filter;
     }else if(kind.Groups["ext"].Success)q.extension="."+kind.Groups["ext"].Value;
     if((q.destination!=null||organize&&!q.selected)&&q.limit==0&&q.term==null&&q.extension==null&&!q.start.HasValue)throw Usage();
     return q;
   }
   internal bool Matches(string file){
     return (extension==null||String.Equals(Path.GetExtension(file),extension,StringComparison.OrdinalIgnoreCase))&&
       (term==null||Path.GetFileName(file).IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0);
   }
   internal DropFile[] Choose(DropFile[] files){
     if(expectedCount!=0&&files.Length!=expectedCount)
       throw new InvalidOperationException("指定份数与刚才的文件列表不符，请重新查找或明确编号");
     if(indices==null||indices.Length==0)return files;
     var positions=indices.Select(n=>n<0?files.Length+n:n-1).ToArray();
     if(positions.Any(i=>i<0||i>=files.Length)||positions.Distinct().Count()!=positions.Length)
       throw new Exception("文件编号重复或超出列表，请重新查找");
     return positions.Select(i=>files[i]).ToArray();
   }
   internal long Rank(DropFile f){return size?f.Length:f.LastWriteTimeUtc.Ticks;}
 }
 [DllImport("shell32.dll",ExactSpelling=true)]
 static extern int SHGetKnownFolderPath(ref Guid id,uint flags,IntPtr user,out IntPtr path);
 static string DownloadsFolder(){
   var id=new Guid("374DE290-123F-4565-9164-39C4925E467B");
   IntPtr path;
   int hr=SHGetKnownFolderPath(ref id,0x4000,IntPtr.Zero,out path); // KF_FLAG_DONT_VERIFY
   try{
     if(hr!=0||path==IntPtr.Zero)throw new Exception("无法定位下载目录，请指定本地文件夹");
     return Marshal.PtrToStringUni(path);
   }finally{Marshal.FreeCoTaskMem(path);}
 }
 sealed class FileResults {
   internal FileQuery query;
   internal Shared sourceWindow;
   internal string[] origin;
   internal DropFile[] files;
   internal readonly IntPtr handle=target;
   internal readonly int process=pid;
   internal readonly bool fixedWindow=pinned;
   internal bool listed;
   internal int generation=requestGeneration;
   internal int created=Environment.TickCount;
   internal FileResults NextRequest(){
     var copy=(FileResults)MemberwiseClone();
     copy.generation=unchecked(requestGeneration+1);
     return copy;
   }
   internal bool Current(){
     return generation==requestGeneration&&handle==target&&process==pid&&fixedWindow==pinned&&
       unchecked((uint)(Environment.TickCount-created))<60000;
   }
   const FileAttributes excluded=FileAttributes.Hidden|FileAttributes.System|FileAttributes.Offline|FileAttributes.ReparsePoint;
   internal static DirectoryInfo Folder(string path){
     if(String.IsNullOrEmpty(path)||path.TrimEnd('\\').Length<=3||!Regex.IsMatch(path,@"^[A-Za-z]:\\[^:""<>/|?*\p{Cc}\p{Cf}]+\z")||
        path.TrimEnd('\\').Substring(3).Split('\\').Any(x=>x.Length==0||x.EndsWith(".")||x.EndsWith(" "))||
        new DriveInfo(path.Substring(0,3)).DriveType!=DriveType.Fixed)throw new Exception("请指定本地磁盘的普通子目录");
     var folder=new DirectoryInfo(path);
     var dirs=new Stack<DirectoryInfo>();
     for(var d=folder;d.Parent!=null;d=d.Parent)dirs.Push(d);
     foreach(var d in dirs)
       if(!d.Exists||(d.Attributes&excluded)!=0)throw new Exception("目录不可用，不能查找隐藏、系统、离线或链接目录");
     return folder;
   }
   internal void Read(int token,Func<IntPtr,int,bool,string[]> shell,Action check=null){
     if(check==null)check=()=>{if(token!=seq)throw new OperationCanceledException();};
     check();
     origin=query.Explorer?shell(handle,process,!query.selected):new[]{query.downloads?DownloadsFolder():query.path};
     check();
     if(origin==null||origin.Length<1||origin.Length>(query.selected?100:1))throw new Exception("请重新指定文件来源");
     var matches=new List<DropFile>();
     if(query.selected){
       foreach(var f in CaptureDropFiles(origin,check)){
         check();
         if(query.Matches(f.FullName)&&(File.GetAttributes(f.FullName)&excluded)==0)matches.Add(f);
       }
     }else{
       int visited=0;
       using(var entries=Folder(origin[0]).EnumerateFileSystemInfos().GetEnumerator())
       for(;;){
         check();
         if(!entries.MoveNext())break;
         check();
         var f=entries.Current;
         if(++visited>1024)throw new Exception("目录超过 1024 项，请缩小范围或先选中文件");
         if((f.Attributes&(excluded|FileAttributes.Directory))!=0||!query.Matches(f.Name))continue;
         var item=LocalFile(f.FullName);
         if(!InRange(item))continue;
         if(matches.Count>=100)throw new Exception("匹配超过 100 项，请补充文件名或类型");
         matches.Add(item);
       }
     }
     check();
     if(query.selected)matches.RemoveAll(f=>!InRange(f));
     if(matches.Count==0)throw new Exception("没有找到匹配的本地普通文件");
     if(query.limit==0&&matches.Count>9)throw new Exception("超过 9 份，请指定数量、文件名或类型");
     if(matches.Count<query.limit)throw new Exception("只有 "+matches.Count+" 份符合条件，请核对数量");
     var ranked=(query.oldest?matches.OrderBy(query.Rank):matches.OrderByDescending(query.Rank))
       .ThenBy(f=>f.FullName,StringComparer.OrdinalIgnoreCase).ToArray();
     int count=query.limit==0?ranked.Length:query.limit;
     if(count<ranked.Length&&query.Rank(ranked[count-1])==query.Rank(ranked[count]))
       throw new Exception("有多份文件"+(query.size?"大小":"修改时间")+"相同，请补充文件名或先选中文件");
     files=ranked.Take(count).ToArray();
     if(files.Any(f=>Regex.IsMatch(f.FullName,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")))throw new Exception("文件名含不可见字符，请重新选择");
   }
   bool InRange(DropFile file){
     return !query.start.HasValue||file.LastWriteTimeUtc>=query.start.Value&&file.LastWriteTimeUtc<query.end.Value;
   }
   internal void Recheck(int token,Func<IntPtr,int,bool,string[]> shell,Action check=null){
     var now=(FileResults)MemberwiseClone();
     now.Read(token,shell,check);
     if(!origin.SequenceEqual(now.origin,StringComparer.Ordinal)||files.Length!=now.files.Length||
        files.Where((f,i)=>f.FullName!=now.files[i].FullName||!f.Matches(now.files[i])).Any())
       throw new Exception("来源、文件或排序已变化，请重新查找");
   }
   internal string Describe(){
     return "找到 "+files.Length+" 份 · "+(query.size?(query.oldest?"从小到大":"从大到小"):"按修改时间从"+(query.oldest?"早到晚":"晚到早"))+" · 60 秒内可说“把第一份拖到窗口名”\n"+
       String.Join("\n",files.Select((f,i)=>(i+1)+". "+f.FullName+" · "+f.Length+" 字节 · "+f.LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")));
   }
 }
 static FileResults foundFiles,requestedFiles;
 static FileResults RevisableFiles(){
   if(!busy)return foundFiles;
   if(fileOrder!=null&&fileOrder.Revisable())return requestedFiles;
   if(confirmingWrite||transfer==null||transfer.results!=requestedFiles||
      !paused&&transfer.preview!=pending)return null;
   return requestedFiles;
 }
 static FileResults TakeFiles(string text){
   var previous=RevisableFiles();foundFiles=null;
   return previous!=null&&previous.listed&&previous.Current()&&FileQuery.Refers(text)?previous.NextRequest():null;
 }
 static async Task PrepareFileQuery(int token,Action<DropFile[],string,IntPtr,int,FileResults> preview=null,
   Func<string,Shared> resolve=null,Func<IntPtr,Shared> identity=null,Func<IntPtr,int,bool,string[]> read=null){
   if(FileOrder.Undo(task)){await PreviewFileUndo(token);return;}
   var order=FileOrder.Intent(task)?FileOrder.Parse(task):null;
   var q=order==null?FileQuery.Parse(task):order.source;
   int edits=inputChanges;
   var result=requestedFiles;
   if(q.recall&&result==null||result!=null&&!result.Current())throw new Exception("没有可用的文件列表，请重新查找");
   var binding=BindFiles((result==null?q:result.query).Explorer,q.destination,result,resolve,identity);
   if(read==null)read=ExplorerPaths;
   status.Text="正在核对本地文件…";
   if(result==null){
     result=new FileResults{query=q,sourceWindow=binding.source};
     await ReadDropInfo(token,check=>{result.Read(token,read,check);return true;});
   }else await ReadDropInfo(token,check=>{result.Recheck(token,read,check);return true;});
   if(token!=seq||!busy||paused)return;
   if(edits!=inputChanges||input.Text.Length!=0)throw new Exception("核对文件时指令已变化，请重新指定");
   if(!result.Current())throw new Exception("文件来源已变化，请重新查找");
   binding.Check();
   if(order!=null){
     await PreviewFileOrder(token,order,result,binding,read);
     return;
   }
   if(q.destination==null){
     End(result.Describe());result.listed=true;foundFiles=result;return;
   }
   requestedFiles=result;
   if(preview==null)preview=PresentDrop;
   preview(q.Choose(result.files),q.destination,result.query.Explorer?result.handle:IntPtr.Zero,result.process,result);
 }
}
