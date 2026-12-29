using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Windows.Data.Json;

partial class Dive {
 // Settings and drag-to-dock use the same snapshot. A stale tray instance
 // must not undo a later change to voice handling or automatic navigation.
 sealed class Preferences {
   const int limit=65536;
   static readonly UTF8Encoding utf8=new UTF8Encoding(false,true);
   readonly string path;
   byte[] loaded,permissions;
   DropFileInfo original;
   bool readable;
   internal string warning="";
   internal string recovery;
   internal Preferences(string file){path=file;}
   static DropFileInfo Identity(FileStream file){
     DropFileInfo info;
     if(!GetFileInformationByHandle(file.SafeFileHandle,out info)||(info.indexHigh|info.indexLow)==0||
        info.links!=1||(info.attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
       throw new IOException("无法核对设置文件，未覆盖。");
     return info;
   }
   [DllImport("kernel32.dll",EntryPoint="GetFileInformationByHandleEx",SetLastError=true)]
   static extern bool QueryStreams(SafeFileHandle handle,int kind,[Out] byte[] data,int length);
   static void CheckStreams(FileStream file){
     // FILE_STREAM_INFO, class 7. Only the unnamed data stream is part
     // of the settings format. Never read or discard a named stream.
     var data=new byte[1024];
     const string unnamed="::$DATA";
     if(!QueryStreams(file.SafeFileHandle,7,data,data.Length))
       throw new IOException("无法核对设置文件的数据流，未覆盖。");
     if(BitConverter.ToInt32(data,0)!=0||BitConverter.ToInt32(data,4)!=unnamed.Length*2||
        Encoding.Unicode.GetString(data,24,unnamed.Length*2)!=unnamed)
       throw new IOException("设置文件有额外数据流，未覆盖。");
   }
   [DllImport("advapi32.dll",SetLastError=true)]
   static extern bool GetKernelObjectSecurity(SafeFileHandle handle,uint fields,[Out] byte[] descriptor,int size,out int needed);
   [DllImport("advapi32.dll")]
   static extern uint SetSecurityInfo(SafeFileHandle handle,int type,uint fields,IntPtr owner,IntPtr group,IntPtr dacl,IntPtr sacl);
   static void CopyDacl(SafeFileHandle handle,byte[] descriptor){
     // Self-relative descriptor from GetKernelObjectSecurity. Let the OS
     // retain inheritance metadata, then check the entire descriptor.
     int offset=BitConverter.ToInt32(descriptor,16);
     if(offset<20||offset>descriptor.Length-8)throw new IOException("无法保留原设置权限，未覆盖。");
     uint fields=(BitConverter.ToUInt16(descriptor,2)&0x1000)!=0?0x80000004u:0x40000004u;
     var pin=GCHandle.Alloc(descriptor,GCHandleType.Pinned);
     try{
       if(SetSecurityInfo(handle,1,fields,IntPtr.Zero,IntPtr.Zero,
          IntPtr.Add(pin.AddrOfPinnedObject(),offset),IntPtr.Zero)!=0)
         throw new IOException("无法保留原设置权限，未覆盖。");
     }finally{pin.Free();}
   }
   static byte[] Permissions(FileStream file){
     // Preserve ACE order. FileSecurity can reorder a protected DACL
     // on each round trip through its managed representation.
     const uint ownerGroupDacl=7;
     int size;
     if(GetKernelObjectSecurity(file.SafeFileHandle,ownerGroupDacl,null,0,out size)||
        Marshal.GetLastWin32Error()!=122||size<20||size>131072)
       throw new IOException("无法核对设置文件权限，未覆盖。");
     var data=new byte[size];
     if(!GetKernelObjectSecurity(file.SafeFileHandle,ownerGroupDacl,data,data.Length,out size)||size!=data.Length)
       throw new IOException("设置文件权限读取失败，未覆盖。");
     return data;
   }
   byte[] Read(out DropFileInfo identity,out byte[] access,bool saving=false){
     identity=default(DropFileInfo);
     access=null;
     try{
       if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("设置路径已变化");
       using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)){
         identity=Identity(file);
         if(file.Length>limit)throw new InvalidDataException();
         if(saving)CheckStreams(file);
         access=Permissions(file);
         var bytes=new byte[(int)file.Length];
         for(int i=0;i<bytes.Length;){
           int read=file.Read(bytes,i,bytes.Length-i);
           if(read==0)throw new EndOfStreamException();
           i+=read;
         }
         return bytes;
       }
     }catch(FileNotFoundException){return null;}
     catch(DirectoryNotFoundException){return null;}
   }
   static int Index(JsonObject data,string key,int min,int max,int fallback){
     IJsonValue v;
     if(!data.TryGetValue(key,out v)||v.ValueType!=JsonValueType.Number)return fallback;
     double n=v.GetNumber();
     return n>=min&&n<=max&&n==Math.Truncate(n)?(int)n:fallback;
   }
   static string Text(JsonObject data,string key,int max){
     IJsonValue value;
     if(!data.TryGetValue(key,out value)||value.ValueType==JsonValueType.Null)return null;
     var s=value.GetString();
     if(s.Length>max)throw new InvalidDataException();
     return s;
   }
   static Options Parse(byte[] bytes){
     string raw=utf8.GetString(bytes);
     if(raw.StartsWith("\uFEFF",StringComparison.Ordinal))raw=raw.Substring(1);
     var data=JsonObject.Parse(raw);
     bool current=data.ContainsKey("settingsVersion");
     if(current&&Index(data,"settingsVersion",1,1,0)!=1)throw new NotSupportedException();
     if(!data.ContainsKey("hot")||!data.ContainsKey("speed")||
        current&&(!data.ContainsKey("voiceDraft")||
          !data.ContainsKey("autoNavigate")||!data.ContainsKey("read")))throw new InvalidDataException();
     IJsonValue automatic;
     bool legacy=!data.TryGetValue("autoNavigate",out automatic)||automatic.ValueType==JsonValueType.Null;
     if(legacy&&(current||data.ContainsKey("voiceDraft")||
        Index(data,"hot",0,3,-1)<0||Index(data,"speed",0,2,-1)<0))throw new InvalidDataException();
     return new Options{
       speed=Index(data,"speed",0,2,1),hot=Index(data,"hot",0,3,3),
       dock=Index(data,"dock",-1,1,0),animations=Index(data,"animations",0,2,0),
       custom=Text(data,"custom",1500),model=Text(data,"model",4096),
       autoNavigate=legacy||automatic.GetBoolean(),
       read=data.ContainsKey("read")&&data.GetNamedBoolean("read"),
       voiceDraft=data.ContainsKey("voiceDraft")&&data.GetNamedBoolean("voiceDraft")
     };
   }
   internal Options Load(){
     readable=false;warning="";recovery=null;
     try{
       loaded=Read(out original,out permissions);readable=true;
       // A prior save attempt distinguishes a missing settings file from
       // a clean installation. Never silently restore permissive defaults.
       if(loaded==null){
         try{File.GetAttributes(path+".lock");throw new InvalidDataException();}
         catch(FileNotFoundException){}
         catch(DirectoryNotFoundException){}
       }
       return loaded==null?new Options{speed=1,autoNavigate=true}:Parse(loaded);
     }catch(Exception e){
       if(e is NotSupportedException)readable=false;
       warning="设置无法读取，已关闭自动导航和朗读，语音只写草稿。"+(readable?
         (loaded==null?"请核对后点击保存。":"请核对后点击保存，原文件将保留为 .recovery 副本。"):"请检查文件权限、大小或版本。");
       return new Options{speed=1,hot=3,autoNavigate=false,voiceDraft=true};
     }
   }
   void CheckSnapshot(){
     DropFileInfo identity;
     byte[] access;
     var disk=Read(out identity,out access,true);
     if(loaded==null?disk!=null:disk==null||identity.volume!=original.volume||
        identity.indexHigh!=original.indexHigh||identity.indexLow!=original.indexLow||!loaded.SequenceEqual(disk))
       throw new IOException("设置已在其他位置修改，未覆盖。请重新打开 Skydive 后核对。");
     if(disk!=null&&!permissions.SequenceEqual(access))
       throw new IOException("设置文件权限已变化，未覆盖。请重新打开 Skydive 后核对。");
   }
   [DllImport("kernel32.dll",EntryPoint="SetFileInformationByHandle",SetLastError=true)]
   static extern bool PublishFile(SafeFileHandle handle,int kind,byte[] data,int length);
   // Hold the exact file from creation through publication or removal.
   // A replacement at the temporary path must never be renamed or deleted.
   sealed class StagedFile : IDisposable {
     readonly FileStream file;
     internal readonly byte[] access;
     internal bool keep;
     internal StagedFile(string name,byte[] bytes,byte[] expected){
       const uint readWriteDelete=0xc0010000,writeDac=0x40000;
       var handle=CreateFile(name,readWriteDelete|(expected==null?0u:writeDac),FileShare.None,IntPtr.Zero,FileMode.CreateNew,0,IntPtr.Zero);
       if(handle.IsInvalid){handle.Dispose();throw new IOException("无法创建设置文件，未覆盖。");}
       try{
         file=new FileStream(handle,FileAccess.ReadWrite);
         // A sibling can inherit wider access than the original. Apply
         // its DACL before the first byte of settings or recovery data.
         access=Permissions(file);
         if(expected!=null&&!access.SequenceEqual(expected)){
           CopyDacl(handle,expected);
           access=Permissions(file);
           if(!access.SequenceEqual(expected))throw new IOException("无法保留原设置的所有者、组或权限，未覆盖。");
         }
         file.Write(bytes,0,bytes.Length);file.Flush(true);
         file.Position=0;
         for(int i=0;i<bytes.Length;i++)if(file.ReadByte()!=bytes[i])throw new IOException("设置文件写入不完整。");
         if(file.Length!=bytes.Length)throw new IOException("设置文件长度有误。");
       }catch{
         if(file!=null)Dispose();else handle.Dispose();
         throw;
       }
     }
     internal void Verify(){
       CheckStreams(file);
       if(!access.SequenceEqual(Permissions(file)))throw new IOException("暂存设置文件权限已变化，未覆盖。");
     }
     internal DropFileInfo Commit(string destination,bool replace){
       var identity=Identity(file);
       // FILE_RENAME_INFO with a fully qualified path on the same volume.
       int offset=IntPtr.Size*2;
       byte[] name=Encoding.Unicode.GetBytes(Path.GetFullPath(destination));
       byte[] data=new byte[offset+4+name.Length+2];
       if(replace)data[0]=1;
       Buffer.BlockCopy(BitConverter.GetBytes(name.Length),0,data,offset,4);
       Buffer.BlockCopy(name,0,data,offset+4,name.Length);
       if(!PublishFile(file.SafeFileHandle,3,data,data.Length))
         throw new IOException("无法保存设置，未覆盖原文件。Windows "+Marshal.GetLastWin32Error());
       keep=true;return identity;
     }
     public void Dispose(){
       try{
         if(!keep){
           int remove=1;
           SetFileInformationByHandle(file.SafeFileHandle,4,ref remove,sizeof(int));
         }
       }finally{file.Dispose();}
     }
   }
   internal void Store(Options value,bool manual,Action staged=null){
     if(!readable||!manual&&warning!="")throw new IOException("请先核对原设置文件，未覆盖。");
     var bytes=utf8.GetBytes(json.Serialize(value));
     if(bytes.Length>limit)throw new InvalidDataException();
     Parse(bytes);
     string folder=Path.GetDirectoryName(path);
     Directory.CreateDirectory(folder);
     // The empty lock is shared by cooperating processes. Keep it in place
     // so another writer cannot acquire a different file during close.
     using(new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
       CheckSnapshot();
       string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
       using(var file=new StagedFile(tmp,bytes,permissions)){
         if(staged!=null)staged();
         CheckSnapshot();
         string backup=warning!=""&&loaded!=null?path+"."+Guid.NewGuid().ToString("N")+".recovery":null;
         using(var copy=backup==null?null:new StagedFile(backup,loaded,permissions)){
           if(copy!=null)copy.Verify();
           file.Verify();
           CheckSnapshot();
           original=file.Commit(path,loaded!=null);
           if(copy!=null)copy.keep=true;
           loaded=bytes;permissions=file.access;warning="";recovery=backup;
         }
       }
     }
   }
 }
 static Preferences preferences;
}
