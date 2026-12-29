using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32.SafeHandles;

partial class Dive {
 [DllImport("user32.dll",SetLastError=true)] static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
 [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd,out Box rect);
 [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd,ref POINT point);
 [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags,UIntPtr size);
 [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr block);
 [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr block);
 [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr block);
 const uint FileDropMessage=0x233;
 // Resolve the recipient before shell/file I/O. Keep the same identities
 // across a pause, including a pause before the first preview is ready.
 sealed class FileWindows {
   readonly int request=requestGeneration,edits=inputChanges;
   readonly bool restricted=pinned;
   readonly string command=task,label;
   readonly Func<string,Shared> find;
   readonly Func<IntPtr,Shared> identity;
   bool revoked;
   internal readonly Shared source,recipient;
   internal FileWindows(bool explorer,string destination,Shared prior,Func<string,Shared> resolve,Func<IntPtr,Shared> read){
     find=resolve;identity=read;
     if(explorer){
       var origin=prior??read(target);
       if(origin==null||origin.handle!=target||origin.process!=pid||String.IsNullOrWhiteSpace(origin.name))
         throw new InvalidOperationException("资源管理器来源已变化，请重新选择");
       source=CopyWindow(origin);
     }
     if(destination!=null){
       label=Normal(destination);
       var match=find(label);
       if(match==null)throw new InvalidOperationException("未找到目标窗口，请核对窗口标题");
       recipient=CopyWindow(match);
     }
   }
   bool InScope(Shared expected){
     return expected==null||!restricted||shared.Any(w=>SameWindow(expected,w));
   }
   bool Local(){
     return request==requestGeneration&&edits==inputChanges&&restricted==pinned&&task==command&&
       (source==null||target==source.handle&&pid==source.process)&&InScope(source)&&InScope(recipient);
   }
   // A nested provider callback may revoke the preview while an outer
   // check is suspended. Never call a provider again just to read this.
   internal bool Intact{get{return !revoked&&Local();}}
   internal bool Current(){return Current(false);}
   internal bool Current(bool resolveRecipient){
     // A newly ambiguous title or a replaced window invalidates this
     // preview permanently, even if the original window later returns.
     if(revoked)return false;
     try{
       if(!Local()||resolveRecipient&&recipient!=null&&!SameWindow(recipient,find(label))||
          !Local()||source!=null&&!SameWindow(source,identity(source.handle))||
          !Local()||recipient!=null&&!SameWindow(recipient,identity(recipient.handle))||!Local())revoked=true;
       return !revoked;
     }catch{revoked=true;throw;}
   }
   internal bool MatchesRecipient(string destination,Shared expected){
     return recipient!=null&&label==destination&&SameWindow(recipient,expected)&&Current(true);
   }
   internal void Check(){
     if(input.Text.Length!=0||!Current(true)||input.Text.Length!=0)
       throw new InvalidOperationException("文件来源、指令或接收窗口已变化，请重新指定");
   }
 }
 static FileWindows fileWindows;
 static Shared fileHandoff;
 static bool FilesAfterSwitch(){
   if(afterTransfer||leg+2!=route.Length)return false;
   var tail=route[leg+1];
   return DropRequest(tail)||FileQuery.Intent(tail);
 }
 static FileWindows BindFiles(bool explorer,string destination,FileResults result,
    Func<string,Shared> resolve=null,Func<IntPtr,Shared> read=null){
   if(fileWindows==null)fileWindows=new FileWindows(explorer,destination,
     result==null?fileHandoff:result.sourceWindow,resolve??FindWindow,read??TrailIdentity);
   fileWindows.Check();
   return fileWindows;
 }
 sealed class Transfer {
   internal FileWindows binding;
   internal DropEndpoint endpoint;
   bool siteLost;
   internal bool CheckEndpoint(DropEndpoint actual){
     if(endpoint==null||!endpoint.Matches(actual)){siteLost=true;fileCheckStarted=null;}
     return !siteLost;
   }
   internal bool dispatched;
   internal int? fileCheckStarted;
   internal const int FreshMs=400;
   internal static bool Fresh(int started,int now){
     return unchecked((uint)(now-started))<FreshMs;
   }
   internal bool VerifiedAt(int now){
     return fileCheckStarted.HasValue&&Fresh(fileCheckStarted.Value,now);
   }
   internal bool DispatchVerified(int now){
     return VerifiedAt(now)&&Dispatch();
   }
   internal string label;
   internal bool Dispatch(){
     if(dispatched||siteLost||binding!=null&&(binding!=fileWindows||!binding.Intact))return false;
     dispatched=true;return true;
   }
   internal int created=Environment.TickCount;
   readonly int request=requestGeneration,edits=inputChanges;
   readonly bool fixedScope=pinned;
   readonly Offline voice=listener;
   readonly int audio=listener==null?0:listener.InputEpoch;
   Func<bool> unchanged;
   internal Rect? pickup;
   internal void Seal(){
     if(unchanged!=null)throw new InvalidOperationException("投放已预览，请重新指定");
     var owner=binding;var list=results;var expected=CopyWindow(window);var boundSite=endpoint;
     var items=files.ToArray();var sourceArea=pickup;
     var from=source;var process=sourcePid;var to=receiver;var child=hit;var offset=hitOffset;
     var site=destination;var bounds=area;var box=client;var mode=ole;var name=label;
     var prompt=preview;var flight=previewFlight;var start=created;
     unchanged=()=>owner==binding&&list==results&&boundSite==endpoint&&SameWindow(window,expected)&&
       from==source&&process==sourcePid&&sourceArea==pickup&&to==receiver&&child==hit&&offset==hitOffset&&
       !Movement(destination,site)&&bounds==area&&box.left==client.left&&box.right==client.right&&
       box.top==client.top&&box.bottom==client.bottom&&mode==ole&&name==label&&
       preview==prompt&&previewFlight==flight&&created==start&&SameFiles(items);
   }
   bool SameFiles(DropFile[] items){
     if(files==null||items.Length!=files.Length)return false;
     for(int i=0;i<items.Length;i++)if(items[i]!=files[i])return false;
     return true;
   }
   internal bool Local(int now){
     return !dispatched&&!siteLost&&unchecked((uint)(now-created))<60000&&request==requestGeneration&&edits==inputChanges&&fixedScope==pinned&&
       (binding==null||binding==fileWindows&&binding.Intact)&&(results==null||results.Current())&&(unchanged==null||unchanged());
   }
   internal bool Current(int now){
     return Local(now)&&(binding==null||binding.Current()&&Local(Environment.TickCount));
   }
   internal bool Uninterrupted(){
     return voice==listener&&(voice==null||!voice.Stopped&&!voice.CatchingUp&&voice.InputEpoch==audio);
   }
   internal void CheckResume(DropFile[] next,Shared recipient,IntPtr origin,int process,FileResults list){
     if(!Current(Environment.TickCount)||results!=list||source!=origin||sourcePid!=process||
        !SameWindow(window,recipient)||files==null||next==null||files.Length!=next.Length||
        files.Where((f,i)=>f.FullName!=next[i].FullName||!f.Matches(next[i])).Any())
       throw new InvalidOperationException("投放预览已超时或文件、窗口已变化，请重新指定");
   }
   public Reply preview;
   public CursorTravel previewFlight;
   public Shared window;
   public DropFile[] files;
   public IntPtr receiver,hit;
   public bool ole;
   public Rect area;
   public POINT destination;
   public IntPtr hitOffset;
   public Box client;
   public IntPtr source;
   public int sourcePid;
   public FileResults results;
 }
 static Transfer transfer;
 static void EnableFileInput(){
   bar.AllowDrop=true;
   bar.PreviewDragOver+=(sender,e)=>{
     if(!e.Data.GetDataPresent(DataFormats.FileDrop))return;
     e.Handled=true;
     e.Effects=!busy&&input.Text.Length==0?DragDropEffects.Copy:DragDropEffects.None;
   };
   bar.PreviewDrop+=(sender,e)=>{
     if(!e.Data.GetDataPresent(DataFormats.FileDrop))return;
     e.Handled=true;e.Effects=DragDropEffects.None;
     if(busy||input.Text.Length!=0)return;
     var paths=e.Data.GetData(DataFormats.FileDrop) as string[];
     if(!StageFiles(paths))return;
     input.Focus();input.CaretIndex=input.Text.Length;
     status.Text="输入目标窗口名，回车预览";e.Effects=DragDropEffects.Copy;
   };
 }
 static bool StageFiles(string[] paths){
   if(paths==null||paths.Length==0||paths.Length>100||paths.Any(p=>!PlainDropPath(p))){
     End("请拖入本地文件");return false;
   }
   var command="拖放文件 "+String.Join(" ",paths.Select(p=>"\""+p+"\""))+" 到 ";
   if(command.Length>input.MaxLength-32){End("文件路径过长，请分批投放");return false;}
   Mute();ClearMarkers();indicated=null;input.Text=command;
   return true;
 }
 const string Selection=@"(?:把|将)?(?:当前)?(?:选中|选好|选择)(?:的)?(?:这些)?文件";
 static bool DropRequest(string s){
   return Regex.IsMatch(s,@"^(?:请)?(?:帮我)?(?:拖放文件|拖入文件|(?:把文件|将文件)(?=.*(?:拖到|拖入|放到|投放到))|(?:把|将)\s*[「“『‘""]?[A-Za-z]:\\|"+Selection+@"(?=.*(?:拖到|拖入|放到|投放到)))");
 }
 [DllImport("user32")]static extern bool EnumChildWindows(IntPtr root,Visit visit,IntPtr data);
 [DllImport("user32")]static extern bool IsWindowEnabled(IntPtr window);
 static bool DropArea(Shared w,IntPtr h){
   int process;
   return IsWindowVisible(h)&&IsWindowEnabled(h)&&(GetWindowLong(h,-20)&0x10)!=0&&
     GetWindowThreadProcessId(h,out process)!=0&&process==w.process&&GetAncestor(h,2)==w.handle;
 }
 static IntPtr Receiver(Shared w){
   if(!ValidWindow(w)||!IsWindowEnabled(w.handle))throw new Exception("接收窗口已变化");
   if(DropArea(w,w.handle))return w.handle;
   var hits=new List<IntPtr>();
   EnumChildWindows(w.handle,(h,data)=>{if(DropArea(w,h))hits.Add(h);return hits.Count<2;},IntPtr.Zero);
   if(hits.Count==0)return IntPtr.Zero;
   if(hits.Count>1)throw new Exception("窗口内有多个投放区域，请直接拖入");
   return hits[0];
 }
 [StructLayout(LayoutKind.Sequential)]
 struct DropFileInfo {
   public FileAttributes attributes;
   public System.Runtime.InteropServices.ComTypes.FILETIME created,accessed,written;
   public uint volume,sizeHigh,sizeLow,links,indexHigh,indexLow;
 }
 [StructLayout(LayoutKind.Sequential)]
 struct DropBasicInfo {
   public long created,accessed,written,changed;
   public FileAttributes attributes;
 }
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern SafeFileHandle CreateFile(string path,uint access,FileShare share,IntPtr security,FileMode mode,uint flags,IntPtr template);
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool GetFileInformationByHandle(SafeFileHandle file,out DropFileInfo info);
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out DropBasicInfo info,int bytes);
 // Snapshot only metadata. Never read the payload or hold the user's files
 // open while waiting for confirmation.
 sealed class DropFile {
   public readonly string FullName;
   public readonly long Length;
   public readonly DateTime LastWriteTimeUtc;
   readonly uint volume;
   readonly ulong id;
   readonly long created,changed;
   public DropFile(string path){
     FullName=path;
     const uint readAttributes=0x80,openReparsePoint=0x00200000;
     using(var h=CreateFile(path,readAttributes,FileShare.ReadWrite|FileShare.Delete,IntPtr.Zero,FileMode.Open,openReparsePoint,IntPtr.Zero)){
       DropFileInfo file;
       DropBasicInfo basic;
       if(h.IsInvalid||!GetFileInformationByHandle(h,out file)||
          !GetFileInformationByHandleEx(h,0,out basic,Marshal.SizeOf(typeof(DropBasicInfo)))||
          (basic.attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0||
          (file.indexHigh==0&&file.indexLow==0))throw new Exception("无法核对本地文件，请重新选择");
       volume=file.volume;id=((ulong)file.indexHigh<<32)|file.indexLow;
       Length=((long)file.sizeHigh<<32)|file.sizeLow;
       LastWriteTimeUtc=DateTime.FromFileTimeUtc(basic.written);
       created=basic.created;changed=basic.changed;
     }
   }
   public bool Matches(DropFile other){
     return SamePayload(other)&&changed==other.changed;
   }
   internal bool SamePayload(DropFile other){
     return volume==other.volume&&id==other.id&&created==other.created&&
       Length==other.Length&&LastWriteTimeUtc==other.LastWriteTimeUtc;
   }
   internal bool CanRename(SafeFileHandle handle,uint targetVolume){
     DropFileInfo info;DropBasicInfo basic;
     return !handle.IsInvalid&&GetFileInformationByHandle(handle,out info)&&info.links==1&&
       GetFileInformationByHandleEx(handle,0,out basic,Marshal.SizeOf(typeof(DropBasicInfo)))&&
       (basic.attributes&(FileAttributes.Directory|FileAttributes.ReadOnly|FileAttributes.Hidden|
         FileAttributes.System|FileAttributes.Offline|FileAttributes.ReparsePoint))==0&&
       volume==targetVolume&&volume==info.volume&&id==(((ulong)info.indexHigh<<32)|info.indexLow)&&
       created==basic.created&&changed==basic.changed&&LastWriteTimeUtc.ToFileTimeUtc()==basic.written&&
       Length==(((long)info.sizeHigh<<32)|info.sizeLow);
   }
 }
 static bool PlainDropPath(string path){
   return !String.IsNullOrEmpty(path)&&Regex.IsMatch(path,@"\A[A-Za-z]:\\[^:""<>/|?*\p{Cc}\p{Cf}\p{Zl}\p{Zp}]+\z")&&
     !path.Substring(3).Split('\\').Any(part=>part.Length==0||part.EndsWith(".")||part.EndsWith(" "));
 }
 static DropFile LocalFile(string path){
   if(!PlainDropPath(path)||new DriveInfo(path.Substring(0,3)).DriveType!=DriveType.Fixed)
     throw new Exception("仅支持本地磁盘文件");
   var file=new FileInfo(path);
   if(!file.Exists||(file.Attributes&FileAttributes.ReparsePoint)!=0)throw new Exception("文件不存在或是链接");
   for(var dir=file.Directory;dir!=null;dir=dir.Parent)
     if((dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new Exception("不支持链接目录中的文件");
   return new DropFile(file.FullName);
 }
 const string DropVerb=@"(?:投放到|拖到|拖入|放到|到)";
 const string QuotedDropPath=@"(?:""[^""]+""|「[^」]+」|“[^”]+”|『[^』]+』|‘[^’]+’)";
 static string[] ParseDrop(string command,out string destination){
   destination=null;
   var prefix=Regex.Match(command,@"^(?:请)?(?:帮我)?(?:(?<selected>"+Selection+@")|拖放文件|拖入文件|把文件|将文件|把|将)\s*");
   if(!prefix.Success)return null;
   var tail=command.Substring(prefix.Length).Trim();
   string[] names=null;
   if(!prefix.Groups["selected"].Success){
     var paths=new List<string>();
     while(tail.Length>0&&"「“『‘\"".Contains(tail[0])){
       var path=Regex.Match(tail,"^"+QuotedDropPath);
       if(!path.Success||paths.Count>=100)return null;
       paths.Add(TransferLabel(path.Value));
       tail=tail.Substring(path.Length).TrimStart();
     }
     if(paths.Count==0){
       // Prefer an explicit separator. A bare 到 can be part of either
       // the file name or the destination title, so never guess a split.
       var breaks=Regex.Matches(tail,@"\s+"+DropVerb).Cast<Match>().ToArray();
       if(breaks.Length==0)breaks=Regex.Matches(tail,@"投放到|拖到|拖入|放到").Cast<Match>().ToArray();
       if(breaks.Length==0)breaks=Regex.Matches(tail,"到").Cast<Match>().ToArray();
       if(breaks.Length!=1)return null;
       paths.Add(tail.Substring(0,breaks[0].Index).TrimEnd());
       tail=tail.Substring(breaks[0].Index).TrimStart();
     }
     if(paths.Any(p=>!PlainDropPath(p)))return null;
     names=paths.ToArray();
   }
   var recipient=Regex.Match(tail,"^"+DropVerb+@"\s*(?<name>"+TransferName+@")\z");
   if(!recipient.Success)return null;
   var label=TransferLabel(recipient.Groups["name"].Value);
   if(!String.IsNullOrWhiteSpace(label))destination=label;
   return names;
 }
 // Explorer's automation objects stay on one background STA for the
 // lifetime of a read. Never queue another request behind a stuck provider.
 static readonly SemaphoreSlim dropReader=new SemaphoreSlim(1,1);
 // Detach the waiter immediately on pause/stop. The STA still owns the
 // permit until the shell call returns and cannot publish another result.
 static Action cancelDropRead;
 static void CancelDropRead(){
   var cancel=Volatile.Read(ref cancelDropRead);
   if(cancel!=null)cancel();
 }
 static Task<T> ReadDropInfo<T>(int token,Func<T> read,int timeoutMs=1800){
   return ReadDropInfo(token,check=>read(),timeoutMs);
 }
 static async Task<T> ReadDropInfo<T>(int token,Func<Action,T> read,int timeoutMs=1800){
   if(token!=seq)throw new OperationCanceledException();
   if(!dropReader.Wait(0))throw new InvalidOperationException("上次文件核对尚未返回，请稍后再试");
   var result=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
   Action cancel=()=>result.TrySetCanceled();
   Volatile.Write(ref cancelDropRead,cancel);
   Action release=()=>{
     Interlocked.CompareExchange(ref cancelDropRead,null,cancel);
     dropReader.Release();
   };
   var elapsed=System.Diagnostics.Stopwatch.StartNew();
   Action check=()=>{
     if(token!=seq||result.Task.IsCanceled)throw new OperationCanceledException();
     if(elapsed.ElapsedMilliseconds>=timeoutMs)throw new TimeoutException("文件核对超时，已取消投放");
   };
   try{
     var worker=new Thread(()=>{
       T value=default(T);Exception error=null;
       try{
         check();
         value=read(check);
         check();
       }catch(Exception ex){error=ex;}
       finally{release();}
       if(error==null)result.TrySetResult(value);
       else result.TrySetException(error);
     });
     worker.IsBackground=true;worker.SetApartmentState(ApartmentState.STA);worker.Start();
   }catch{release();throw;}
   using(var timer=new CancellationTokenSource()){
     if(await Task.WhenAny(result.Task,Task.Delay(timeoutMs,timer.Token)).ConfigureAwait(false)!=result.Task){
       ObserveLateProvider(result.Task);
       throw new TimeoutException("文件核对超时，已取消投放");
     }
     timer.Cancel();
     T value;
     try{value=await result.Task.ConfigureAwait(false);}
     catch{
       // A stale provider failure must not revive a retryable conflict.
       check();
       throw;
     }
     check();
     return value;
   }
 }
 static DropFile[] CaptureDropFiles(string[] names,Action check){
   check();
   if(names==null||names.Length==0||names.Length>100)throw new Exception("请选中 1 至 100 个本地文件");
   var files=names.Select(name=>{check();return LocalFile(name);}).ToArray();
   if(files.Select(f=>f.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)throw new Exception("有重复文件，请重新选择");
   return files;
 }
 static POINT DropCenter(Box box){
   if(box.left!=0||box.top!=0||box.right<=0||box.bottom<=0)
     throw new Exception("没有可用的投放区域");
   return new POINT{x=box.right/2,y=box.bottom/2};
 }
 static POINT DropDestination(IntPtr receiver,out Box box){
   if(!GetClientRect(receiver,out box))throw new Exception("无法核对接收区域");
   var at=DropCenter(box);
   if(!ClientToScreen(receiver,ref at))throw new Exception("无法定位接收区域");
   return at;
 }
 static bool SameDropSite(Transfer job,Box box,POINT at){
   return job.client.left==box.left&&job.client.top==box.top&&job.client.right==box.right&&
     job.client.bottom==box.bottom&&!Movement(job.destination,at);
 }
 // A stable top-level title and HWND alone do not bind an embedded control.
 // Retain the actual receiver, including the client geometry behind the tip.
 sealed class DropEndpoint {
   readonly IntPtr handle;
   readonly uint rootThread,thread;
   readonly string kind;
   readonly Rect rootArea,childArea;
   readonly Box client;
   readonly POINT offset;
   internal DropEndpoint(IntPtr h,uint rootOwner,uint owner,string name,Rect root,Rect child,Box box,POINT local){
     handle=h;rootThread=rootOwner;thread=owner;kind=name;
     rootArea=root;childArea=child;client=box;offset=local;
   }
   internal bool Matches(DropEndpoint other){
     return other!=null&&handle==other.handle&&rootThread==other.rootThread&&thread==other.thread&&kind==other.kind&&
       rootArea==other.rootArea&&childArea==other.childArea&&client.left==other.client.left&&client.top==other.client.top&&
       client.right==other.client.right&&client.bottom==other.client.bottom&&!Movement(offset,other.offset);
   }
 }
 static bool DropMapping(Transfer job,Box box,POINT local,POINT screen){
   if(Movement(job.destination,screen)||box.left!=0||box.top!=0||local.x<0||local.y<0||
      local.x>=box.right||local.y>=box.bottom)return false;
   if(!job.ole)return SameDropSite(job,box,screen)&&!Movement(local,DropCenter(box));
   return OlePointFits(screen)&&local.x<=32767&&local.y<=32767&&
     job.hitOffset==new IntPtr(local.x|(local.y<<16));
 }
 static DropEndpoint ReadDropEndpoint(Transfer job){
   var w=job.window;
   if(Receiver(w)!=job.receiver||job.ole!=(job.receiver==IntPtr.Zero))return null;
   var h=job.ole?job.hit:job.receiver;
   if(!SameClient(h,w.handle,w.process))return null;
   int rootPid,pidAt;
   uint rootThread=GetWindowThreadProcessId(w.handle,out rootPid),thread=GetWindowThreadProcessId(h,out pidAt);
   if(rootThread==0||thread==0||rootPid!=w.process||pidAt!=w.process)return null;
   var kind=new StringBuilder(257);
   if(GetClassName(h,kind,kind.Capacity)<=0||kind.Length>=kind.Capacity-1)return null;
   var root=Bounds(w.handle);var child=h==w.handle?root:Bounds(h);
   if((job.ole?root:child)!=job.area)return null;
   Box box;
   var local=job.destination;
   if(!GetClientRect(h,out box)||!ScreenToClient(h,ref local))return null;
   var screen=local;
   if(!ClientToScreen(h,ref screen)||!DropMapping(job,box,local,screen)||
      (job.ole?WindowFromPoint(screen)!=h:!DropArea(w,h))||
      !SameClient(h,w.handle,w.process)||GetWindowThreadProcessId(h,out pidAt)!=thread||pidAt!=w.process)return null;
   return new DropEndpoint(h,rootThread,thread,kind.ToString(),root,child,box,local);
 }
 static void CheckDropTarget(Transfer job){
   if(job.binding==null?!SameWindow(job.window,FindWindow(job.label)):!job.binding.MatchesRecipient(job.label,job.window))
     throw new Exception("投放窗口已变化，请重新确认");
   if(!job.CheckEndpoint(ReadDropEndpoint(job)))throw new Exception("投放位置或接收区域已变化");
 }
 static async Task PrepareDrop(int token,Action<DropFile[],string,IntPtr,int,FileResults> preview=null,
   Func<string,Shared> resolve=null,Func<IntPtr,Shared> identity=null,Func<IntPtr,int,string[]> read=null){
   string destination;
   var paths=ParseDrop(task,out destination);
   if(destination==null){End(@"请用引号标明路径，例如“拖放文件「D:\资料\图.png」到窗口名”");return;}
   bool selected=paths==null;
   var binding=BindFiles(selected,destination,null,resolve,identity);
   var source=selected?target:IntPtr.Zero;
   int process=pid,edits=inputChanges;
   status.Text="正在核对文件…";
   if(read==null)read=ExplorerFiles;
   var files=await ReadDropInfo(token,check=>CaptureDropFiles(selected?read(source,process):paths,check));
   if(token!=seq||!busy||paused)return;
   if(edits!=inputChanges||input.Text.Length!=0)throw new Exception("核对文件时指令已变化，请重新指定");
   if(selected&&(target!=source||pid!=process))throw new Exception("来源窗口已变化，请重新选择");
   binding.Check();
   if(preview==null)preview=PresentDrop;
   preview(files,destination,source,process,null);
 }
 static void PresentDrop(DropFile[] files,string destination,IntPtr source,int process,FileResults results){
   var label=Normal(destination);
   var w=fileWindows.recipient;
   if(w==null)throw new Exception("未找到目标窗口，请核对窗口标题");
   var prior=transfer;
   if(prior!=null)prior.CheckResume(files,w,source,process,results);
   var receiver=Receiver(w);
   transfer=new Transfer{binding=fileWindows,window=w,label=label,receiver=receiver,source=source,sourcePid=process,files=files,results=results,ole=receiver==IntPtr.Zero,area=Bounds(receiver==IntPtr.Zero?w.handle:receiver)};
   if(prior!=null)transfer.created=prior.created;
   pending=transfer.preview=new Reply{action="drop"};
   status.Text=(fileWindows.source==null?"":"来源「"+fileWindows.source.name+"」\n")+
     "将 "+files.Length+" 个文件交给「"+w.name+"」\n目标应用可能打开或上传文件。\n"+String.Join("\n",files.Select(f=>f.FullName));
   if(transfer.ole){
     var point=transfer.destination=DragPoint(transfer.area);
     AvoidTarget(new Rect(point.x-18,point.y-18,36,36));
     // Preview must not activate the destination before mouse consent.
     transfer.hit=WindowFromPoint(point);
     if(!SameClient(transfer.hit,w.handle,w.process))throw new Exception("请先让目标窗口中心完整可见");
     transfer.hitOffset=ClientPoint(transfer.hit,point);
     Fly(new Rect(point.x,point.y,0,0),files.Length);
     transfer.previewFlight=travel;
     status.Text="系统拖放到窗口中心 · 仅复制，可能不被接受\n"+status.Text;
     ((System.Windows.Controls.CheckBox)bar.FindName("systemDrag")).IsChecked=false;
     Panel("systemDrag",true);
   }else transfer.destination=DropDestination(receiver,out transfer.client);
   if(source!=IntPtr.Zero)transfer.pickup=Bounds(source);
   transfer.endpoint=ReadDropEndpoint(transfer);
   if(transfer.endpoint==null||prior!=null&&(prior.endpoint==null||!prior.endpoint.Matches(transfer.endpoint)))
     throw new Exception("投放位置或接收区域已变化，请重新指定");
   transfer.Seal();
   var prompt=status.Text;var shownJob=transfer;
   pending.validControl=()=>transfer==shownJob&&shownJob.Current(Environment.TickCount)&&shownJob.Uninterrupted()&&
     status.Text==prompt&&input.Text.Length==0&&Object.Equals(Btn("approve").Content,"确认投放");
   Btn("approve").Content="确认投放";Panel("controls",true);
 }
 static void CheckDropSelection(Transfer job,Func<IntPtr,int,string[]> read){
   if(job.source==IntPtr.Zero)return;
   var current=read(job.source,job.sourcePid);
   if(current==null||!current.SequenceEqual(job.files.Select(f=>f.FullName),StringComparer.Ordinal))
     throw new Exception("资源管理器选区已变化，请重新确认");
 }
 static bool DropOwned(Transfer job,int token){
   return job!=null&&job==transfer&&confirmingWrite&&busy&&!paused&&job.Local(Environment.TickCount)&&job.Uninterrupted()&&CanCommit(token);
 }
 static bool DropInput(uint stamp){
   var info=new InputInfo{size=8};
   return !MousePressed()&&GetLastInputInfo(ref info)&&info.time==stamp;
 }
 // Read the input stamp after any window provider that could pump messages.
 // No more provider calls between the final local guard and dispatch.
 static bool DropStillApproved(Transfer job,int token,uint stamp,Func<uint,bool> inputCheck=null,Func<IntPtr,Rect> bounds=null,
    Func<Transfer,DropEndpoint> readEndpoint=null){
   if(!DropOwned(job,token)||job.binding!=null&&(!job.binding.Current()||!DropOwned(job,token)))return false;
   if(job.pickup.HasValue)CheckPickup(job.pickup.Value,(bounds??Bounds)(job.source));
   // Source checks can pump messages. Recheck the receiver afterwards,
   // before the final input stamp and local cancellation guards.
   if(job.endpoint!=null){
     if(!DropOwned(job,token)||!job.CheckEndpoint((readEndpoint??ReadDropEndpoint)(job))||!DropOwned(job,token))return false;
   }
   return (inputCheck??DropInput)(stamp)&&DropOwned(job,token);
 }
 static bool ApproveDrop(Transfer job,Reply prompt,bool manual,bool shown){
   return manual&&shown&&job!=null&&prompt!=null&&prompt==job.preview&&prompt.action=="drop"&&
     job.Current(Environment.TickCount)&&job.Uninterrupted();
 }
 static bool DropPreviewCurrent(Transfer job){
   if(job==null)return false;
   if(!job.ole)return true;
   try{return job.previewFlight!=null&&job.previewFlight.Arrived(job.destination);}
   catch(OperationCanceledException){return false;}
   catch(InvalidOperationException){return false;}
 }
 static void VerifyDropSource(Transfer job,int token,Action check){
   if(job.results!=null)job.results.Recheck(token,ExplorerPaths,check);
   else CheckDropSelection(job,ExplorerFiles);
 }
 static async Task<bool> VerifyDrop(Transfer job,int token){
   job.fileCheckStarted=null;
   // Include selection/ranking and the metadata scan in the same freshness
   // window. A detached STA must never publish a successful verification.
   int started=Environment.TickCount;
   await ReadDropInfo(token,check=>{
     VerifyDropSource(job,token,check);
     CheckFiles(job,check);
     return true;
   },Transfer.FreshMs).ConfigureAwait(false);
   if(token!=seq)throw new OperationCanceledException();
   if(!Transfer.Fresh(started,Environment.TickCount))throw new TimeoutException("文件核对超时，已取消投放");
   job.fileCheckStarted=started;
   return true;
 }
 static bool DropArrived(POINT at,Matrix scale,Matrix current,Point tip){
   return (DragTip(at,scale,current)-tip).Length<=1;
 }
 static void CheckDropCursor(CursorTravel cursor,POINT at,Matrix scale){
   RequireArrival(cursor,at);
   if(!DropArrived(at,scale,BarScale(),Tip()))throw new OperationCanceledException();
 }
 static void CheckPickup(Rect expected,Rect actual){
   if(expected.IsEmpty||expected.Width<=0||expected.Height<=0||expected!=actual)
     throw new InvalidOperationException("来源窗口位置已变化，请重新确认投放");
 }
 // A receiver can pump the UI while accepting a drop. Only the original
 // task may publish its completion, even when the next task uses the same files.
 static void FinishDropResult(Transfer job,int token,bool copied){
   if(token!=seq||job!=transfer||!busy||paused)return;
   if(!job.dispatched){End("目标未接受复制或操作被打断");return;}
   string message=job.ole?(copied?"目标已接受复制，请核对导入结果":"投放请求已发出，未能核对复制结果，请检查目标应用"):
     "已发送 "+job.files.Length+" 个文件的投放请求，请核对目标应用。";
   End(message,verifyResult:true);
 }
 static async Task SendDrop(Transfer job,int token){
   uint stamp=baseline;
   if(!DropStillApproved(job,token,stamp))throw new OperationCanceledException();
   CheckDropTarget(job);
   var scale=PresentationSource.FromVisual(bar).CompositionTarget.TransformFromDevice;
   if(job.source!=IntPtr.Zero){
     await ReadDropInfo(token,check=>{VerifyDropSource(job,token,check);return true;});
     if(!DropStillApproved(job,token,stamp)||!job.pickup.HasValue)throw new OperationCanceledException();
     var sourceArea=job.pickup.Value;
     var from=DragPoint(sourceArea);
     Fly(new Rect(from.x,from.y,0,0),flight:ActionFlight);
     var origin=travel;
     await origin.WaitForArrival();
     if(!DropStillApproved(job,token,stamp))throw new OperationCanceledException();
     CheckDropCursor(origin,from,scale);
     if(AnimateBar){PulseCursor();await Task.Delay(110);}
     if(!DropStillApproved(job,token,stamp))throw new OperationCanceledException();
     CheckDropCursor(origin,from,scale);
     CheckDropTarget(job);
   }
   var to=job.destination;
   Fly(new Rect(to.x,to.y,0,0),job.files.Length);
   var cursor=travel;
   await cursor.WaitForArrival();
   if(!DropStillApproved(job,token,stamp))throw new OperationCanceledException();
   CheckDropCursor(cursor,to,scale);
   // The selection may have changed during the animation or a slow provider call.
   await VerifyDrop(job,token);
   if(!DropStillApproved(job,token,stamp))throw new OperationCanceledException();
   CheckDropCursor(cursor,to,scale);
   if(job.ole){
     CheckDropTarget(job);CheckDropCursor(cursor,to,scale);
     if(!job.VerifiedAt(Environment.TickCount))throw new OperationCanceledException();
     await OleCopy(job,token,stamp);return;
   }
   var local=DropCenter(job.client);
   byte[] names=Encoding.Unicode.GetBytes(String.Join("\0",job.files.Select(f=>f.FullName))+"\0\0");
   var memory=GlobalAlloc(0x42,(UIntPtr)(20+names.Length));
   if(memory==IntPtr.Zero)throw new Exception("无法准备文件投放");
   try{
     var ptr=GlobalLock(memory);
     if(ptr==IntPtr.Zero)throw new Exception("无法准备文件投放");
     try{
       Marshal.WriteInt32(ptr,0,20);
       Marshal.WriteInt32(ptr,4,local.x);Marshal.WriteInt32(ptr,8,local.y);
       Marshal.WriteInt32(ptr,16,1);
       Marshal.Copy(names,0,IntPtr.Add(ptr,20),names.Length);
     }finally{GlobalUnlock(memory);}
     CheckDropTarget(job);
     CheckDropCursor(cursor,to,scale);
     if(!DropStillApproved(job,token,stamp))throw new OperationCanceledException();
     if(!job.DispatchVerified(Environment.TickCount))throw new OperationCanceledException();
     if(!PostMessage(job.receiver,FileDropMessage,memory,IntPtr.Zero))throw new Exception("系统未接受投放请求");
     memory=IntPtr.Zero; // Recipient calls DragFinish.
     PulseCursor();FinishDropResult(job,token,false);
   }finally{if(memory!=IntPtr.Zero)GlobalFree(memory);}
 }
}
