using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

partial class Dive {
 // Only the local file grammar may build this plan. Neither model replies
 // nor text read from files are accepted as paths or rename instructions.
 sealed class FileOrder {
   const string move=@"(?:移动到|移到|归档到)";
   const string rename=@"(?:批量改名为|统一改名为|加前缀|统一加前缀|按)";
   const string undo=@"\A(?:请)?(?:帮我)?撤销(?:上次|刚才的?)文件整理[。！]?\z";
   internal static bool Undo(string text){
     return !String.IsNullOrEmpty(text)&&text.IndexOf('撤')>=0&&Regex.IsMatch(text.Replace(" ",""),undo);
   }
   static bool MentionsUndo(string plain){
     return Regex.IsMatch(plain.Replace(" ",""),@"撤销.{0,12}文件整理");
   }
   internal static bool Intent(string text){
     if(String.IsNullOrEmpty(text))return false;
     if(Undo(text))return true;
     if(!Regex.IsMatch(text,@"移动到|移到|归档|改名|重命名|加前缀|编号|撤"))return false;
     string plain=Regex.Replace(text,QuotedDropPath,"「」");
     // A drop recipient may itself be called "签到，然后归档". Keep the
     // title opaque, including when the user did not quote that title.
     if(Regex.IsMatch(plain,@"^(?:请)?(?:帮我)?(?:拖放文件|拖入文件)"))return false;
     var first=Regex.Match(plain,@"拖到|投放到|拖入|放到|移动到|移到|归档到|改名|重命名|加前缀|按\s*「」编号");
     if(first.Success&&Regex.IsMatch(first.Value,@"^(?:拖到|投放到|拖入|放到)$")&&!MentionsUndo(plain.Substring(0,first.Index)))return false;
     // Route negated, modified and chained undo requests locally to reject
     // them. Only Undo's exact grammar may retrieve an existing record.
     if(MentionsUndo(plain))return true;
     return Regex.IsMatch(plain,@"文件|目录|第.{1,5}份|(?:前|后).{1,3}份|批量改名|归档到|「」(?:里|中|内)")&&
       Regex.IsMatch(plain,@"移动到|移到|归档|改名|重命名|加前缀|按\s*「」编号");
   }
   internal readonly FileQuery source;
   readonly string folder,prefix;
   readonly bool numbered;
   FileOrder(FileQuery from,string path,string stem,bool number){
     source=from;folder=path;prefix=stem;numbered=number;
   }
   static FormatException Usage(){
     return new FormatException("请先查找文件，再说“把前两份移到「完整目录路径」”或“把这些文件按「报价」编号”");
   }
   internal static FileOrder Parse(string text){
     string s=text.Trim().TrimEnd('。','！');
     if(s.Length>1000||Regex.IsMatch(s,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")||ClauseBreaks(s,true).Any())throw Usage();
     string plain=Regex.Replace(s,QuotedDropPath,m=>new string('_',m.Length));
     if(MentionsUndo(plain))throw new FormatException("请单独说“撤销上次文件整理”，不会覆盖或删除文件");
     if(Regex.IsMatch(plain,@"不要|不用|不对|别再|取消|停止|暂停|算了|改成|改为|删除|上传|发送|[;；]"))throw Usage();
     var verb=Regex.Match(plain,move+@"|(?:批量改名为|统一改名为|统一加前缀|加前缀|按(?=\s*_+编号))");
     if(!verb.Success||verb.Index==0)throw Usage();
     var from=FileQuery.ParseSingle(s.Substring(0,verb.Index).Trim(),true);
     var part=Regex.Match(s.Substring(verb.Index),@"\A(?:"+move+@"\s*(?<folder>"+QuotedDropPath+@"))?(?:(?:并|再)?(?<verb>"+rename+@")\s*(?<prefix>"+QuotedDropPath+@")(?<number>编号)?)?\z");
     if(!part.Success)throw Usage();
     string path=part.Groups["folder"].Success?TransferLabel(part.Groups["folder"].Value):null;
     string stem=part.Groups["prefix"].Success?TransferLabel(part.Groups["prefix"].Value):null;
     var action=part.Groups["verb"].Value;
     if(path==null&&stem==null||path!=null&&!PlainDropPath(path)||
        (action=="按")!=part.Groups["number"].Success||
        stem!=null&&(stem.Trim()!=stem||stem.Length>80||stem.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
          stem=="."||stem==".."||stem.EndsWith(".")))throw Usage();
     return new FileOrder(from,path,stem,!action.EndsWith("加前缀"));
   }
   internal FilePlan Build(FileResults list,Action check){
     var chosen=source.Choose(list.files);
     if(chosen.Length<1||chosen.Length>9)throw Usage();
     var changes=new List<FileChange>();
     string root=folder==null?null:FileResults.Folder(folder).FullName;
     foreach(var f in chosen){
       check();
       string name=Path.GetFileName(f.FullName);
       if(prefix!=null)name=numbered?prefix+"-"+(changes.Count+1).ToString("D2")+Path.GetExtension(name):prefix+name;
       string dest=Path.Combine(root??Path.GetDirectoryName(f.FullName),name);
       changes.Add(new FileChange(f,dest));
     }
     return FilePlan.Preview(changes.ToArray(),check);
   }
 }

 sealed class FileChange {
   internal readonly DropFile before;
   internal readonly string after;
   internal FileChange(DropFile file,string dest){
     before=file;after=dest;
     if(!PlainDropPath(dest)||dest.Length>=260||!String.Equals(Path.GetExtension(dest),
        Path.GetExtension(file.FullName),StringComparison.OrdinalIgnoreCase)||
        Regex.IsMatch(Path.GetFileName(dest),@"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *(?:\.|\z)",RegexOptions.IgnoreCase)||
        String.Equals(file.FullName,dest,StringComparison.OrdinalIgnoreCase))
       throw new IOException("新文件名无效、过长或与原名相同，未整理");
   }
 }
 // Pin every directory component without delete sharing during the move.
 // Reject junctions and directory replacements between preview and click.
 sealed class FolderLocks:IDisposable {
   readonly Dictionary<string,SafeFileHandle> held=new Dictionary<string,SafeFileHandle>(StringComparer.OrdinalIgnoreCase);
   internal readonly Dictionary<string,DropFileInfo> stamps=new Dictionary<string,DropFileInfo>(StringComparer.OrdinalIgnoreCase);
   readonly Dictionary<string,DropFileInfo> expected;
   internal FolderLocks(Dictionary<string,DropFileInfo> prior){expected=prior;}
   internal uint Pin(string path,Action check){
     var parts=new Stack<DirectoryInfo>();
     if(held.ContainsKey(path))return stamps[path].volume;
     for(var d=FileResults.Folder(path);d.Parent!=null&&!held.ContainsKey(d.FullName);d=d.Parent)parts.Push(d);
     while(parts.Count>0){
       check();
       var full=parts.Pop().FullName;
       var h=CreateFile(full,0x80,FileShare.ReadWrite,IntPtr.Zero,FileMode.Open,0x02200000,IntPtr.Zero);
       held.Add(full,h);
       DropFileInfo info,old;
       if(h.IsInvalid||!GetFileInformationByHandle(h,out info)||(info.indexHigh|info.indexLow)==0||
          (info.attributes&FileAttributes.Directory)==0||
          (info.attributes&(FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System|FileAttributes.Offline))!=0||
          expected!=null&&(!expected.TryGetValue(full,out old)||old.volume!=info.volume||
           old.indexLow!=info.indexLow||old.indexHigh!=info.indexHigh||
           old.created.dwHighDateTime!=info.created.dwHighDateTime||old.created.dwLowDateTime!=info.created.dwLowDateTime))
         throw new IOException("目录已被替换、占用或不可用，请重新指定");
       stamps.Add(full,info);
     }
     return stamps[path].volume;
   }
   public void Dispose(){foreach(var h in held.Values)h.Dispose();}
 }
 sealed class FileDestinationOccupied:IOException {
   internal FileDestinationOccupied(string path):base("目标已存在，不会覆盖 · "+path){}
 }
 sealed class FilePlan {
   readonly FileChange[] changes;
   readonly Dictionary<string,DropFileInfo> folders;
   internal int Count{get{return changes.Length;}}
   internal string Describe(){
     return String.Join("\n",changes.Select((c,i)=>(i+1)+". "+c.before.FullName+"\n    → "+c.after));
   }
   FilePlan(FileChange[] items,Dictionary<string,DropFileInfo> snapshot){changes=items;folders=snapshot;}
   internal static FilePlan Preview(FileChange[] items,Action check){
     // Callers can reuse a selection array, but the approved plan must
     // keep exactly the original source and destination pairs.
     items=(FileChange[])items.Clone();
     if(items.Length==0||items.Length>9||items.SelectMany(x=>new[]{x.before.FullName,x.after})
        .Distinct(StringComparer.OrdinalIgnoreCase).Count()!=items.Length*2)
       throw new IOException("原路径或新路径重复，未整理");
     using(var locks=new FolderLocks(null)){
       foreach(var item in items)
         using(var handle=Open(item,locks,false,check)){CheckVacant(item.after);}
       return new FilePlan(items,locks.stamps);
     }
   }
   static void CheckVacant(string path){
     if(File.Exists(path)||Directory.Exists(path))throw new FileDestinationOccupied(path);
   }
   static SafeFileHandle Open(FileChange item,FolderLocks dirs,bool write,Action check){
     check();
     var file=item.before;
     uint volume=dirs.Pin(Path.GetDirectoryName(item.after),check);
     if(dirs.Pin(Path.GetDirectoryName(file.FullName),check)!=volume)
       throw new IOException("仅支持同一磁盘内整理");
     var h=CreateFile(file.FullName,write?0x10080u:0x80u,write?FileShare.Read:FileShare.ReadWrite|FileShare.Delete,
       IntPtr.Zero,FileMode.Open,0x00200000,IntPtr.Zero);
     try{
       if(!file.CanRename(h,volume))throw new IOException("文件已变化、占用或不支持整理 · "+file.FullName);
       return h;
     }catch{h.Dispose();throw;}
   }
   [DllImport("kernel32.dll",EntryPoint="SetFileInformationByHandle",SetLastError=true)]
   static extern bool RenameHandle(SafeFileHandle file,int kind,byte[] data,int length);
   static void Rename(SafeFileHandle h,string path,Action check){
     // FILE_RENAME_INFO with ReplaceIfExists=false and a full local path.
     int offset=IntPtr.Size*2;
     byte[] name=Encoding.Unicode.GetBytes(path);
     byte[] data=new byte[offset+4+name.Length+2];
     Buffer.BlockCopy(BitConverter.GetBytes(name.Length),0,data,offset,4);
     Buffer.BlockCopy(name,0,data,offset+4,name.Length);
     check();
     if(!RenameHandle(h,3,data,data.Length))
       throw new IOException("无法移动文件，未覆盖已有内容 · Windows "+Marshal.GetLastWin32Error());
   }
   internal void CheckUndo(Action check){
     using(var dirs=new FolderLocks(folders)){
       // An occupied destination must not hide a replaced source elsewhere
       // in the batch and make a stale undo look recoverable.
       foreach(var item in changes)using(var h=Open(item,dirs,false,check)){}
       foreach(var item in changes){check();CheckVacant(item.after);}
     }
   }
   internal FilePlan Apply(Action check,Action<int> issued,Action<int> verified,out string error){
     FilePlan blocked;
     return Apply(check,issued,verified,out error,out blocked);
   }
   internal FilePlan Apply(Action check,Action<int> issued,Action<int> verified,out string error,out FilePlan blocked){
     var reversed=new List<FileChange>();
     var handles=new List<SafeFileHandle>();
     error=null;blocked=null;
     int attempted=0;
     using(var dirs=new FolderLocks(folders)){
       try{
         foreach(var item in changes)handles.Add(Open(item,dirs,true,check));
         foreach(var item in changes)CheckVacant(item.after);
         for(int i=0;i<changes.Length;i++){
           var item=changes[i];
           if(!item.before.CanRename(handles[i],dirs.stamps[Path.GetDirectoryName(item.after)].volume))
             throw new IOException("源文件已变化");
           Rename(handles[i],item.after,()=>{
             check();
             CheckVacant(item.after);
             check();
             attempted=i+1;
             issued(attempted);
           });
           var fresh=LocalFile(item.after);
           if(!item.before.SamePayload(fresh)||File.Exists(item.before.FullName)||Directory.Exists(item.before.FullName))
             throw new IOException("操作已发出，无法核对新旧路径，请检查文件");
           reversed.Add(new FileChange(fresh,item.before.FullName));
           verified(reversed.Count);
         }
       }catch(FileDestinationOccupied e){
         error=e.Message;
         // Keep only operations that never reached the OS, with their original identities.
         if(attempted==reversed.Count&&attempted<changes.Length)
           blocked=new FilePlan(changes.Skip(attempted).ToArray(),folders);
       }catch(Exception e){error=e is OperationCanceledException?"已停止后续整理":e.Message;}
       finally{foreach(var h in handles)h.Dispose();}
     }
     reversed.Reverse();
     return reversed.Count==0?null:new FilePlan(reversed.ToArray(),folders);
   }
 }
 sealed class FileUndo {
   internal readonly int created=Environment.TickCount;
   readonly int request=requestGeneration;
   readonly int process=pid;
   readonly IntPtr window=target;
   readonly bool fixedScope=pinned;
   readonly bool retried;
   bool revoked;
   internal readonly FilePlan plan;
   internal FileUndo(FilePlan reverse){plan=reverse;}
   FileUndo(FilePlan remaining,FileUndo previous){
     plan=remaining;retried=true;created=previous.created;
     window=previous.window;process=previous.process;fixedScope=previous.fixedScope;
   }
   internal FileUndo Retry(FilePlan remaining){
     if(remaining==null||retried||!Current(true))return null;
     revoked=true;
     return new FileUndo(remaining,this);
   }
   internal string RetryNotice(){
     return "\n请先处理同名目标，在原 60 秒期限内再说一次“撤销上次文件整理”，手动确认剩余 "+plan.Count+" 份";
   }
   internal bool WithinDeadline(int now){return unchecked((uint)(now-created))<60000;}
   internal bool Current(bool next){
     if(window!=target||process!=pid||fixedScope!=pinned||!WithinDeadline(Environment.TickCount))revoked=true;
     return !revoked&&unchecked(request+(next?1:0))==requestGeneration;
   }
 }
 static FileUndo fileUndo;
 static FileApproval fileOrder;
 static int fileOrderActive;
 sealed class FileApproval {
   readonly int created=Environment.TickCount,request=requestGeneration,edits=inputChanges;
   readonly string command=task,prompt,button;
   readonly Reply approval;
   readonly FileWindows binding;
   readonly FileResults results;
   readonly FilePlan plan;
   readonly Func<IntPtr,int,bool,string[]> read;
   readonly FileUndo undo;
   int issued,verified;
   internal bool writing;
   internal FileApproval(int token,FilePlan work,FileResults list,FileWindows windows,
                         Func<IntPtr,int,bool,string[]> shell,FileUndo prior=null){
     plan=work;results=list;binding=windows;read=shell;undo=prior;
     button=prior==null?"确认整理":"确认撤销";
     prompt=(prior==null?"整理":"撤销整理")+" "+plan.Count+" 份文件 · 不覆盖同名文件\n"+
       plan.Describe()+"\n请逐项核对，手动确认后才会移动或改名";
     pending=approval=new Reply{action="organizeFiles",seq=token};
     status.Text=prompt;Btn("approve").Content=button;
     Panel("controls",true);
   }
   internal bool Revisable(){
     return !writing&&!paused&&results!=null&&results==requestedFiles&&pending==approval&&seq==approval.seq;
   }
   internal bool Expired(){
     return !writing&&(unchecked((uint)(Environment.TickCount-created))>=60000||
       (undo!=null?!undo.Current(true):!results.Current()));
   }
   internal string Progress(){
     return "已停止后续整理 · 已核对 "+Volatile.Read(ref verified)+" / "+plan.Count+
       (Volatile.Read(ref issued)>Volatile.Read(ref verified)?"，请检查最后一项是否已移动":"");
   }
   bool Bound(int token){
     return fileOrder==this&&seq==token&&busy&&!paused&&task==command&&request==requestGeneration&&
       edits==inputChanges&&input.Text.Length==0&&unchecked((uint)(Environment.TickCount-created))<60000&&
       (undo!=null?undo.Current(true):results==requestedFiles&&results.Current()&&fileWindows==binding);
   }
   internal async Task ConfirmOrder(){
     int token=seq;
     if(writing||pending!=approval||approval.seq!=token||approval.action!="organizeFiles")return;
     if(!Bound(token)||!Shown("controls")||Shown("options")||prompt!=status.Text||
        !Object.Equals(Btn("approve").Content,button)||!CanCommit(token)){
       End("文件列表、确认或输入已变化，未整理");return;
     }
     if(Interlocked.CompareExchange(ref fileOrderActive,1,0)!=0){End("上次整理尚未结束，请稍后再试");return;}
     writing=confirmingWrite=true;pending=null;Panel("controls",false);token=++seq;
     var speech=new SpeechSource(listener);
     var engine=listener;int audio=engine==null?0:engine.InputEpoch;
     Func<bool> live=()=>seq==token&&inputChanges==edits&&speech.Current&&CanCommit(token)&&
       (engine==null||engine.InputEpoch==audio);
     try{
       status.Text="正在核对文件和目标目录…";
       if(binding!=null){
         binding.Check();
         await ReadDropInfo(token,check=>{results.Recheck(token,read,check);return true;});
       }
       if(!live()||!Bound(token))throw new OperationCanceledException();
       var current=BindDispatcherCheck(()=>Bound(token)&&(binding==null||binding.Current())&&Bound(token));
       string error=null;FilePlan blocked=null;
       var reverse=await Task.Run(()=>plan.Apply(()=>{
         if(!live()||!current()||!live()||undo!=null&&!undo.WithinDeadline(Environment.TickCount))
           throw new OperationCanceledException();
       },n=>Volatile.Write(ref issued,n),n=>Volatile.Write(ref verified,n),out error,out blocked));
       if(seq!=token||fileOrder!=this)return;
       string outcome=(undo==null?"整理":"撤销整理")+"已核对 "+verified+" / "+plan.Count+" 份";
       if(error!=null)outcome+=" · "+error;
       if(issued>verified)outcome+="\n第 "+issued+" 份尚未核对，请检查新旧路径";
       FileUndo offer=null;
       if(Bound(token)&&live()){
         if(undo==null&&reverse!=null)offer=new FileUndo(reverse);
         if(undo!=null&&issued==verified)offer=undo.Retry(blocked);
       }
       if(offer!=null)outcome+=undo==null?"\n60 秒内可说“撤销上次文件整理”，需再次确认":offer.RetryNotice();
       End(outcome,verifyResult:issued>0);
       if(offer!=null&&!busy&&seq==unchecked(token+1)&&offer.Current(false))fileUndo=offer;
     }catch(Exception){
       if(seq==token&&fileOrder==this)End(issued>0?Progress():"文件、来源或输入已变化，未整理",verifyResult:issued>0);
     }finally{Volatile.Write(ref fileOrderActive,0);}
   }
 }
 static async Task PreviewFileOrder(int token,FileOrder order,FileResults result,FileWindows binding,
                                   Func<IntPtr,int,bool,string[]> read){
   var plan=await ReadDropInfo(token,check=>order.Build(result,check));
   if(token!=seq||paused||!busy)return;
   binding.Check();
   if(token!=seq||!result.Current()||!busy||paused)throw new OperationCanceledException();
   requestedFiles=result;
   fileOrder=new FileApproval(token,plan,result,binding,read);
 }
 static async Task PreviewFileUndo(int token){
   var previous=fileUndo;fileUndo=null;
   int edits=inputChanges;
   if(previous==null||!previous.Current(true))throw new IOException("没有可撤销的文件整理，或记录已过期");
   try{
     await ReadDropInfo(token,check=>{previous.plan.CheckUndo(check);return true;});
   }catch(FileDestinationOccupied e){
     if(token!=seq||!busy||paused)return;
     var retry=previous.Retry(previous.plan);
     if(retry==null||edits!=inputChanges||input.Text.Length!=0||!CanCommit(token))throw;
     End(e.Message+retry.RetryNotice());
     if(!busy&&seq==unchecked(token+1)&&retry.Current(false))fileUndo=retry;
     return;
   }
   if(token!=seq||!busy||paused)return;
   if(!previous.Current(true)||edits!=inputChanges||input.Text.Length!=0)throw new IOException("撤销请求已变化，未操作");
   fileOrder=new FileApproval(token,previous.plan,null,null,null,previous);
 }
}
