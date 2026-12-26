using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;

partial class Dive {
 [DllImport("user32.dll",SetLastError=true)] static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
 [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd,out Box rect);
 [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags,UIntPtr size);
 [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr block);
 [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr block);
 [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr block);
 const uint FileDropMessage=0x233;
 sealed class Transfer {
   public Shared window;
   public FileInfo[] files;
   public IntPtr receiver,hit;
   public bool ole;
   public Rect area;
   public IntPtr source;
   public int sourcePid;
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
   if(paths==null||paths.Length==0||paths.Any(p=>!Regex.IsMatch(p,@"^[A-Za-z]:\\")||p.Contains("\""))){
     End("请拖入本地文件");return false;
   }
   var command="拖放文件 "+String.Join(" ",paths.Select(p=>"\""+p+"\""))+" 到 ";
   if(command.Length>input.MaxLength-32){End("文件路径过长，请分批投放");return false;}
   Mute();ClearMarkers();indicated=null;input.Text=command;
   return true;
 }
 const string Selection=@"(?:把|将)?(?:当前)?(?:选中|选好|选择)(?:的)?(?:这些)?文件";
 static bool DropRequest(string s){
   return Regex.IsMatch(s,@"^(?:请)?(?:帮我)?(?:拖放文件|拖入文件|(?:把文件|将文件)(?=.*(?:拖到|拖入|放到))|(?:把|将)\s*[「“""]?[A-Za-z]:\\|"+Selection+@"(?=.*(?:拖到|拖入|放到|投放到)))");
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
 static FileInfo LocalFile(string path){
   if(!Regex.IsMatch(path,@"^[A-Za-z]:\\[^:""<>\r\n|?*]+$")||new DriveInfo(path.Substring(0,3)).DriveType!=DriveType.Fixed)
     throw new Exception("仅支持本地磁盘文件");
   var file=new FileInfo(path);
   if(!file.Exists||(file.Attributes&FileAttributes.ReparsePoint)!=0)throw new Exception("文件不存在或是链接");
   for(var dir=file.Directory;dir!=null;dir=dir.Parent)
     if((dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new Exception("不支持链接目录中的文件");
   return file;
 }
 static string[] DropPaths(string source){
   if(!source.StartsWith("\""))return new[]{source.Trim('「','」','“','”')};
   var names=Regex.Matches(source,@"""([^""]+)""").Cast<Match>().ToArray();
   if(names.Length==0||Regex.Replace(source,@"""[^""]+""","").Trim().Length!=0)throw new Exception("请分别用双引号括住每个路径");
   return names.Select(m=>m.Groups[1].Value).ToArray();
 }
 static void PrepareDrop(){
   var m=Regex.Match(task,@"^(?:请)?(?:帮我)?(?:(?<selected>"+Selection+@")|(?:拖放文件|拖入文件|把文件|将文件|把|将)\s*(?<files>(?:""[^""]+""\s*)+|[「“]?[A-Za-z]:\\[^:""<>\r\n|?*]+?))\s*(?:投放到|拖到|拖入|放到|到)\s*[「“""]?(.+?)[」”""]?$");
   if(!m.Success){End(@"请使用“拖放文件 D:\资料\图.png 到 窗口名”");return;}
   var source=m.Groups["selected"].Success?target:IntPtr.Zero;
   var names=m.Groups["selected"].Success?ExplorerFiles(source,pid):DropPaths(m.Groups["files"].Value.Trim());
   var files=names.Select(LocalFile).ToArray();
   if(files.Length==0||files.Length>100)throw new Exception("请选中 1 至 100 个本地文件");
   if(files.Select(f=>f.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)throw new Exception("有重复文件，请重新选择");
   var w=FindWindow(Normal(m.Groups[1].Value));
   if(w==null)throw new Exception("未找到目标窗口，请核对窗口标题");
   var receiver=Receiver(w);
   transfer=new Transfer{window=w,receiver=receiver,source=source,sourcePid=pid,files=files,ole=receiver==IntPtr.Zero,area=Bounds(receiver==IntPtr.Zero?w.handle:receiver)};
   pending=new Reply{action="drop"};
   status.Text="将 "+files.Length+" 个文件交给「"+w.name+"」\n目标应用可能打开或上传文件。\n"+String.Join("\n",files.Select(f=>f.FullName));
   if(transfer.ole){
     var point=DragPoint(transfer.area);
     AvoidTarget(new Rect(point.x-18,point.y-18,36,36));
     if(GetForegroundWindow()!=w.handle)SetForegroundWindow(w.handle);
     transfer.hit=WindowFromPoint(point);
     if(!SameClient(transfer.hit,w.handle,w.process))throw new Exception("请先让目标窗口中心完整可见");
     ClientPoint(transfer.hit,point);
     Fly(transfer.area,files.Length);
     status.Text="系统拖放到窗口中心 · 仅复制，可能不被接受\n"+status.Text;
     ((System.Windows.Controls.CheckBox)bar.FindName("systemDrag")).IsChecked=false;
     Panel("systemDrag",true);
   }
   Btn("approve").Content="确认投放";Panel("controls",true);
 }
 static async Task SendDrop(Transfer job,int token){
   if(job==null||Receiver(job.window)!=job.receiver)throw new Exception("接收区域已变化");
   if(job.source!=IntPtr.Zero){
     if(!ExplorerFiles(job.source,job.sourcePid).SequenceEqual(job.files.Select(f=>f.FullName),StringComparer.OrdinalIgnoreCase))
       throw new Exception("资源管理器选区已变化，请重新确认");
     Fly(Bounds(job.source));await Task.Delay(290);
     if(seq!=token||!busy||paused)return;
     PulseCursor();await Task.Delay(110);
     if(seq!=token||!busy||paused)return;
   }
   Fly(job.area,job.files.Length);await Task.Delay(430);
   if(seq!=token||!busy||paused)return;
   CheckFiles(job);
   if(job.ole){await OleCopy(job,token);return;}
   Box client;
   if(Receiver(job.window)!=job.receiver||Bounds(job.receiver)!=job.area||!GetClientRect(job.receiver,out client))
     throw new Exception("接收区域已变化");
   if(LastInput()!=baseline){Pause("投放前检测到输入");return;}
   byte[] names=Encoding.Unicode.GetBytes(String.Join("\0",job.files.Select(f=>f.FullName))+"\0\0");
   var memory=GlobalAlloc(0x42,(UIntPtr)(20+names.Length));
   if(memory==IntPtr.Zero)throw new Exception("无法准备文件投放");
   try{
     var ptr=GlobalLock(memory);
     if(ptr==IntPtr.Zero)throw new Exception("无法准备文件投放");
     try{
       Marshal.WriteInt32(ptr,0,20);
       Marshal.WriteInt32(ptr,4,client.right/2);Marshal.WriteInt32(ptr,8,client.bottom/2);
       Marshal.WriteInt32(ptr,16,1);
       Marshal.Copy(names,0,IntPtr.Add(ptr,20),names.Length);
     }finally{GlobalUnlock(memory);}
     if(!PostMessage(job.receiver,FileDropMessage,memory,IntPtr.Zero))throw new Exception("系统未接受投放请求");
     memory=IntPtr.Zero; // Recipient calls DragFinish.
     PulseCursor();End("已发送 "+job.files.Length+" 个文件的投放请求，请核对目标应用。");
   }finally{if(memory!=IntPtr.Zero)GlobalFree(memory);}
 }
}
