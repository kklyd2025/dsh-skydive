using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

partial class Dive {
 // A mixed repair publishes several paths. Keep each verified destination
 // open without write/delete sharing until the remaining paths are in place.
 // No copy of a retained library or model is needed on disk.
 sealed class VoiceRepairReads : IDisposable {
   readonly List<FileStream> files=new List<FileStream>();
   internal void Hold(FileStream file){files.Add(file);}
   public void Dispose(){
     foreach(var file in files)file.Dispose();
     files.Clear();
   }
 }
 static bool SameVoiceFile(Microsoft.Win32.SafeHandles.SafeFileHandle handle,DropFileInfo created){
   DropFileInfo info;
   return GetFileInformationByHandle(handle,out info)&&
     (info.attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0&&
     info.volume==created.volume&&info.indexHigh==created.indexHigh&&info.indexLow==created.indexLow&&
     info.created.dwHighDateTime==created.created.dwHighDateTime&&info.created.dwLowDateTime==created.created.dwLowDateTime;
 }
 // A repair may spend minutes waiting for a model download. The damaged
 // file belongs to the user: a byte-identical replacement is a new file,
 // not a disposable cache and not the original repair candidate.
 sealed class VoiceModelSource {
   readonly DropFileInfo original;
   internal VoiceModelSource(FileStream file){
     if(!GetFileInformationByHandle(file.SafeFileHandle,out original)||(original.indexHigh|original.indexLow)==0||
        (original.attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
       throw new IOException("无法核对原模型文件");
   }
   internal void Require(FileStream file){
     if(!SameVoiceFile(file.SafeFileHandle,original))throw new IOException("原模型文件已变化，校验失败，请重新修复");
   }
   internal void CheckPath(string path,long size){
     using(var current=OpenVoiceCache(path,size))Require(current);
   }
 }
 // Resolve each pinned component independently. A directory from an earlier
 // attempt is read-only until the whole replacement has been committed.
 sealed class VoicePart {
   internal readonly bool engine;
   internal readonly string name,digest,url,label;
   internal readonly long bytes;
   internal string archive;
   internal VoicePending archiveIdentity;
   // Retain at most one verified source per pinned file. A second broken
   // tree need only supply the files absent from the first one.
   readonly Dictionary<string,string> sources=new Dictionary<string,string>(StringComparer.Ordinal);
   bool complete;
   bool createEmpty;
   // A pinned empty file needs no source bytes. Prefer a verified real
   // source first, then synthesize only this entry after all salvage passes.
   internal void FinishSalvage(){
     if(engine||!Missing||!sources.ContainsKey(voiceReadme))return;
     foreach(var pair in voiceFiles){
       if(pair.Key.EndsWith(".dll",StringComparison.Ordinal)||sources.ContainsKey(pair.Key))continue;
       if(pair.Value.Size!=0)return;
     }
     createEmpty=complete=true;
   }
   internal string SourceFor(string key){
     string root;
     return sources.TryGetValue(key,out root)?root:null;
   }
   internal bool AllFrom(string root){
     if(!complete||createEmpty)return false;
     foreach(string path in sources.Values)if(path!=root)return false;
     return true;
   }
   internal VoicePart(bool native){
     engine=native;
     name=native?"vosk.zip":"cn.zip";
     digest=native?engineDigest:modelDigest;
     bytes=native?engineBytes:modelBytes;
     url=native?engineUrl:modelUrl;
     label=native?"下载识别引擎（PyPI）":"下载中文模型（Vosk）";
   }
   internal bool Missing{get{return archive==null&&!complete;}}
   internal void TryCache(string dir,byte[] buffer,CancellationToken cancel){
     TryCache(dir,name,buffer,cancel);
   }
   internal void TryCache(string dir,string candidate,byte[] buffer,CancellationToken cancel){
     if(!Missing)return;
     archive=FindOwnedCache(dir,candidate,bytes,digest,buffer,cancel,out archiveIdentity);
   }
   internal static string FindCache(string dir,string candidate,long bytes,string digest,byte[] buffer,CancellationToken cancel){
     VoicePending ignored;
     return FindOwnedCache(dir,candidate,bytes,digest,buffer,cancel,out ignored);
   }
   internal static string FindOwnedCache(string dir,string candidate,long bytes,string digest,byte[] buffer,CancellationToken cancel,out VoicePending identity){
     identity=null;
     cancel.ThrowIfCancellationRequested();
     try{
       if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)return null;
       string path=Path.Combine(dir,candidate);
       var info=new FileInfo(path);
       if(!info.Exists||info.Length!=bytes||(info.Attributes&FileAttributes.ReparsePoint)!=0)return null;
       using(var file=OpenVoiceCache(path,bytes)){
         if(VoiceDigest(file,buffer,cancel)!=digest)return null;
         // A later replacement can have the same pinned bytes. Only
         // release the file selected now, even after a long download.
         identity=new VoicePending(path);
         try{identity.Claim(file,digest);}
         catch(IOException){identity=null;} // Usable read-only, never delete.
         return path;
       }
     }catch(InvalidDataException){}catch(IOException){}catch(UnauthorizedAccessException){}
     return null;
   }
   internal void TryInstalled(string root,byte[] buffer,CancellationToken cancel){
     if(!Missing)return;
     int count=0;
     foreach(var pair in voiceFiles){
       if(engine!=pair.Key.EndsWith(".dll",StringComparison.Ordinal))continue;
       count++;
       Consider(root,pair.Key,pair.Value.Size,pair.Value.Digest,buffer,cancel);
     }
     if(!engine){
       count++;
       Consider(root,voiceReadme,readmeBytes,readmeDigest,buffer,cancel);
     }
     complete=count>0&&sources.Count==count;
   }
   void Consider(string root,string key,long size,string hash,byte[] buffer,CancellationToken cancel){
     cancel.ThrowIfCancellationRequested();
     if(sources.ContainsKey(key))return;
     try{
       if(Matches(Path.Combine(root,key),size,hash,buffer,cancel))sources.Add(key,root);
     }catch(IOException){}catch(UnauthorizedAccessException){}
   }
   internal static bool Matches(string path,long size,string hash,byte[] buffer,CancellationToken cancel,VoiceRepairReads kept=null){
     cancel.ThrowIfCancellationRequested();
     var f=new FileInfo(path);
     if(!f.Exists||f.Length!=size||(f.Attributes&FileAttributes.ReparsePoint)!=0)return false;
     var input=f.OpenRead();
     try{
       if(input.Length!=size||VoiceDigest(input,buffer,cancel)!=hash)return false;
       if(kept!=null){kept.Hold(input);input=null;}
       return true;
     }finally{if(input!=null)input.Dispose();}
   }
   internal ZipArchive Open(string work,byte[] buffer,CancellationToken cancel){
     cancel.ThrowIfCancellationRequested();
     if(complete){
       foreach(var root in new HashSet<string>(sources.Values,StringComparer.OrdinalIgnoreCase)){
         if((File.GetAttributes(Path.GetDirectoryName(root))&FileAttributes.ReparsePoint)!=0||
            !VoiceStageLayout(root,"",cancel,true))throw new IOException("旧语音目录已变化，请重新修复");
       }
       return null;
     }
     string path=archive??Path.Combine(work,name);
     if(((File.GetAttributes(path)|File.GetAttributes(Path.GetDirectoryName(path)))&FileAttributes.ReparsePoint)!=0)
       throw new IOException("语音缓存不能是链接");
     // Revalidate the very handle used for extraction, even after a slow download.
     return OpenVoiceArchive(path,bytes,digest,buffer,cancel);
   }
   internal void Write(ZipArchive zip,string key,string stage,byte[] buffer,CancellationToken cancel){
     string path=Path.Combine(stage,key);
     if(zip!=null){
       ExtractVoiceEntry(zip.GetEntry(engine?"vosk/"+key:key),path,buffer,cancel);
       return;
     }
     // Never use hard links to a directory the user can edit or remove.
     cancel.ThrowIfCancellationRequested();
     string root=SourceFor(key);
     if(createEmpty&&root==null&&key!=voiceReadme&&voiceFiles[key].Size==0){
       Directory.CreateDirectory(Path.GetDirectoryName(path));
       using(File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
       return;
     }
     if(!complete||root==null)throw new InvalidDataException("缺少已校验的语音文件");
     string source=root;
     if(((File.GetAttributes(root)|File.GetAttributes(Path.GetDirectoryName(root)))&FileAttributes.ReparsePoint)!=0)
       throw new IOException("语音来源目录已变化");
     foreach(string segment in key.Split('/')){
       source=Path.Combine(source,segment);
       if((File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0)throw new IOException("语音文件已变化");
     }
     Directory.CreateDirectory(Path.GetDirectoryName(path));
     using(var input=File.OpenRead(source)){
       if(input.Length!=(key==voiceReadme?readmeBytes:voiceFiles[key].Size))throw new IOException("语音文件已变化");
       using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
         CopyVoiceBytes(input,output,buffer,cancel);
     }
   }
 }
 sealed class VoiceRepairPlan {
   internal readonly VoicePart engine=new VoicePart(true),model=new VoicePart(false);
   string[] gaps;
   internal string gap{get{return gaps==null?null:gaps[0];}}
   internal int GapCount{get{return gaps==null?0:gaps.Length;}}
   string damagedDigest;
   long damagedSize;
   VoiceModelSource damagedFile;
   bool Includes(string key){
     return gaps!=null&&gaps.Any(branch=>ContainsKey(branch,key));
   }
   static bool ContainsKey(string branch,string key){
     return key==branch||key.StartsWith(branch+"/",StringComparison.Ordinal);
   }
   static bool Native(string key){return key.EndsWith(".dll",StringComparison.Ordinal);}
   long Payload(VoicePart part){
     long bytes=!part.engine&&(gaps==null||Includes(voiceReadme))?readmeBytes:0;
     foreach(var file in voiceFiles)
       if(Native(file.Key)==part.engine&&(gaps==null||Includes(file.Key)))bytes+=file.Value.Size;
     return bytes;
   }
   internal bool Needs(VoicePart part){
     // A missing empty config needs no archive even when other branches
     // require a nonzero payload from the native package.
     return part.Missing&&(gaps==null||Payload(part)>0);
   }
   internal long DownloadBytes{get{return (Needs(engine)?engineBytes:0)+(Needs(model)?modelBytes:0);}}
   internal long StageBytes{get{return Payload(engine)+Payload(model);}}
   internal long RequiredBytes{get{return StageBytes+DownloadBytes;}}
   internal long RemainingBytes(VoicePart part){
     return RequiredBytes-(!part.engine&&Needs(engine)?engineBytes:0);
   }
   // Publish missing paths without overwrite. An existing damaged native
   // library still requires the backed-up whole-tree replacement.
   // A short file is only a patch candidate if its entire content agrees
   // with a verified local source. Compare again against the staged bytes.
   static bool PrefixMatches(FileStream fragment,Stream source,byte[] buffer,CancellationToken cancel){
     int half=buffer.Length/2;
     while(fragment.Position<fragment.Length){
       cancel.ThrowIfCancellationRequested();
       int n=fragment.Read(buffer,0,half);
       if(n==0)return false;
       for(int offset=0;offset<n;){
         cancel.ThrowIfCancellationRequested();
         int count=source.Read(buffer,half+offset,n-offset);
         if(count==0)return false;
         offset+=count;
       }
       for(int i=0;i<n;i++)if(buffer[i]!=buffer[half+i])return false;
     }
     fragment.Position=0;
     return true;
   }
   bool TruncatedModel(FileStream fragment,string key,string stage,byte[] buffer,CancellationToken cancel){
     if(stage!=null&&key!=gap)return false;
     if(fragment.Length==0)return true;
     if(stage!=null){
       using(var source=File.OpenRead(Path.Combine(stage,key)))return PrefixMatches(fragment,source,buffer,cancel);
     }
     if(model.Missing)return false;
     using(var zip=model.Open(null,buffer,cancel)){
       if(zip!=null){
         var entry=zip.GetEntry(key);
         if(entry==null||entry.Length!=voiceFiles[key].Size)return false;
         using(var source=entry.Open())return PrefixMatches(fragment,source,buffer,cancel);
       }
       var root=model.SourceFor(key);
       if(root==null)return false;
       using(var source=File.OpenRead(Path.Combine(root,key)))
         return source.Length==voiceFiles[key].Size&&PrefixMatches(fragment,source,buffer,cancel);
     }
   }
   string[] FindBranches(string dest,byte[] buffer,CancellationToken cancel,out string damaged,out long size,string stage=null,VoiceRepairReads kept=null){
     damaged=null;size=0;
     cancel.ThrowIfCancellationRequested();
     if(!Directory.Exists(dest)||(File.GetAttributes(Path.GetDirectoryName(dest))&FileAttributes.ReparsePoint)!=0||
        !VoiceStageLayout(dest,"",cancel,true))return null;
     var absent=new SortedSet<string>(StringComparer.Ordinal);
     foreach(var pair in voiceFiles){
       string path=Path.Combine(dest,pair.Key);
       if(File.Exists(path))continue;
       if(Directory.Exists(path))return null;
       string candidate=pair.Key;
       while(!Directory.Exists(Path.GetDirectoryName(Path.Combine(dest,candidate)))){
         int slash=candidate.LastIndexOf('/');
         if(slash<0)return null;
         candidate=candidate.Substring(0,slash);
         if(File.Exists(Path.Combine(dest,candidate)))return null;
       }
       absent.Add(candidate);
     }
     if(absent.Count==0){
       if(!VoicePart.Matches(Path.Combine(dest,voiceReadme),readmeBytes,readmeDigest,buffer,cancel,kept))return null;
       string bad=null;
       foreach(var pair in voiceFiles){
         cancel.ThrowIfCancellationRequested();
         var file=File.OpenRead(Path.Combine(dest,pair.Key));
         try{
           if(file.Length>pair.Value.Size)return null;
           if(file.Length<pair.Value.Size&&(bad!=null||pair.Key.EndsWith(".dll",StringComparison.Ordinal)||
              !TruncatedModel(file,pair.Key,stage,buffer,cancel)))return null;
           string digest=VoiceDigest(file,buffer,cancel);
           if(digest==pair.Value.Digest){
             if(kept!=null){kept.Hold(file);file=null;}
             continue;
           }
           if(bad!=null||pair.Key.EndsWith(".dll",StringComparison.Ordinal))return null;
           if(stage==null)damagedFile=new VoiceModelSource(file);
           else if(damagedFile==null)return null;
           else damagedFile.Require(file);
           bad=pair.Key;damaged=digest;size=file.Length;
         }finally{if(file!=null)file.Dispose();}
       }
       return bad==null?null:new[]{bad};
     }
     // No existing payload to preserve: use the single directory swap.
     if(voiceFiles.Keys.All(key=>absent.Any(branch=>ContainsKey(branch,key))))return null;
     if(!absent.Any(branch=>ContainsKey(branch,voiceReadme))){
       var readme=Path.Combine(dest,voiceReadme);
       if(!File.Exists(readme))absent.Add(voiceReadme);
       else if(!VoicePart.Matches(readme,readmeBytes,readmeDigest,buffer,cancel,kept))return null;
     }
     foreach(var pair in voiceFiles){
       if(!absent.Any(branch=>ContainsKey(branch,pair.Key))&&
          !VoicePart.Matches(Path.Combine(dest,pair.Key),pair.Value.Size,pair.Value.Digest,buffer,cancel,kept))
         return null;
     }
     // VoiceVerified checks the runtime payload, not the README. Publish
     // it first so cancellation cannot strand it in a healthy installation.
     // Place the engine entry DLL after its libraries and the model.
     return absent.OrderBy(key=>key==voiceReadme?0:!Native(key)?1:key=="libvosk.dll"?3:2).ToArray();
   }
   internal void FindGap(string dest,byte[] buffer,CancellationToken cancel){
     try{gaps=FindBranches(dest,buffer,cancel,out damagedDigest,out damagedSize);}
     catch(IOException){gaps=null;}catch(UnauthorizedAccessException){gaps=null;}
   }
   void StagePart(VoicePart part,string work,string stage,byte[] buffer,CancellationToken cancel){
     cancel.ThrowIfCancellationRequested();
     var keys=voiceFiles.Keys.Where(key=>Native(key)==part.engine&&Includes(key)).ToList();
     if(!part.engine&&Includes(voiceReadme))keys.Add(voiceReadme);
     if(keys.Count==0)return;
     if(Payload(part)==0){
       foreach(var key in keys){
         cancel.ThrowIfCancellationRequested();
         var path=Path.Combine(stage,key);
         Directory.CreateDirectory(Path.GetDirectoryName(path));
         using(File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
       }
       return;
     }
     using(var zip=part.Open(work,buffer,cancel))
       foreach(var key in keys)part.Write(zip,key,stage,buffer,cancel);
   }
   internal void AddMissing(string work,string stage,string dest,CancellationToken cancel,Action<string,string> moveDirectory=null){
     if(moveDirectory==null)moveDirectory=Directory.Move;
     var buffer=new byte[65536];
     StagePart(model,work,stage,buffer,cancel);
     StagePart(engine,work,stage,buffer,cancel);
     if((File.GetAttributes(work)&FileAttributes.ReparsePoint)!=0||!VoiceStageLayout(stage,"",cancel))
       throw new InvalidDataException("待补充的语音文件校验失败");
     if(Includes(voiceReadme)&&!VoicePart.Matches(Path.Combine(stage,voiceReadme),readmeBytes,readmeDigest,buffer,cancel))
       throw new InvalidDataException("待补充的模型说明文件校验失败");
     foreach(var pair in voiceFiles){
       if(Includes(pair.Key)&&!VoicePart.Matches(Path.Combine(stage,pair.Key),pair.Value.Size,pair.Value.Digest,buffer,cancel))
         throw new InvalidDataException("待补充的语音文件校验失败");
     }
     using(var kept=new VoiceRepairReads())
       PublishMissing(work,stage,dest,buffer,cancel,moveDirectory,kept);
   }
   internal static void VerifyBranch(string root,string branch,byte[] buffer,CancellationToken cancel,VoiceRepairReads kept){
     if(ContainsKey(branch,voiceReadme)&&
        !VoicePart.Matches(Path.Combine(root,voiceReadme),readmeBytes,readmeDigest,buffer,cancel,kept))
       throw new InvalidDataException("补充语音文件时说明文件校验失败");
     foreach(var pair in voiceFiles)
       if(ContainsKey(branch,pair.Key)&&
          !VoicePart.Matches(Path.Combine(root,pair.Key),pair.Value.Size,pair.Value.Digest,buffer,cancel,kept))
         throw new InvalidDataException("补充语音文件时内容校验失败");
   }
   void PublishMissing(string work,string stage,string dest,byte[] buffer,CancellationToken cancel,
       Action<string,string> moveDirectory,VoiceRepairReads kept){
     string currentDigest;long currentSize;
     var current=FindBranches(dest,buffer,cancel,out currentDigest,out currentSize,stage,kept);
     if(current==null||!current.SequenceEqual(gaps,StringComparer.Ordinal)||
        currentDigest!=damagedDigest||currentSize!=damagedSize)
       throw new IOException("语音目录已变化，校验失败，请重新修复");
     cancel.ThrowIfCancellationRequested();
     if(damagedDigest!=null)ReplaceModelFile(Path.Combine(stage,gap),dest,buffer,cancel);
     else for(int i=0;i<gaps.Length;i++){
       string branch=gaps[i];
       // A crash or cancellation between renames leaves only verified
       // additions. The next repair computes the remaining gaps afresh.
       if(gaps.Length>1){
         if((File.GetAttributes(work)&FileAttributes.ReparsePoint)!=0||
            (File.GetAttributes(Path.GetDirectoryName(dest))&FileAttributes.ReparsePoint)!=0||
            !VoiceStageLayout(stage,"",cancel)||!VoiceStageLayout(dest,"",cancel,true))
           throw new IOException("补充语音文件时目录已变化，请重新修复");
         // The previous rename may have raced an editor. Check its bytes
         // before another library is made available. The last branch is
         // covered by the full verification below, even after cancellation.
         if(i>0)VerifyBranch(dest,gaps[i-1],buffer,cancel,kept);
         VerifyBranch(stage,branch,buffer,cancel,null);
       }
       cancel.ThrowIfCancellationRequested();
       var source=Path.Combine(stage,branch);var target=Path.Combine(dest,branch);
       if(branch==voiceReadme||voiceFiles.ContainsKey(branch))File.Move(source,target);
       else moveDirectory(source,target);
     }
     // The rename is the commit point. Never report cancellation or remove
     // a newly occupied path after it. Verify before releasing the caches.
     if(!PublishedVoiceVerified(dest))
       throw new InvalidDataException("补入文件后语音目录校验失败，请重新修复");
   }
   void ReplaceModelFile(string staged,string dest,byte[] buffer,CancellationToken cancel){
     string path=Path.Combine(dest,gap);
     string root=dest+".incomplete-"+Guid.NewGuid().ToString("N");
     string backup=Path.Combine(root,gap);
     if(File.Exists(root)||Directory.Exists(root))throw new IOException("语音备份目录已占用");
     // Deny writes while verifying the exact bytes to be backed up. The
     // OS replacement needs delete sharing on the original and write
     // access to the staged file, so close its verification handle first.
     using(var old=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)){
       damagedFile.Require(old);
       if(old.Length!=damagedSize||VoiceDigest(old,buffer,cancel)!=damagedDigest||
          !VoicePart.Matches(staged,voiceFiles[gap].Size,voiceFiles[gap].Digest,buffer,cancel))
         throw new IOException("语音文件已变化，校验失败，请重新修复");
       string folder=Path.GetDirectoryName(backup);
       try{
         Directory.CreateDirectory(folder);
         if(!VoiceStageLayout(root,"",cancel)||File.Exists(backup)||Directory.Exists(backup)||
            ((File.GetAttributes(path)|File.GetAttributes(staged))&FileAttributes.ReparsePoint)!=0)
           throw new IOException("语音文件或备份目录已变化，请重新修复");
         // File.Replace requires delete sharing on old. A rename during
         // hashing can therefore change the path even while old is held.
         damagedFile.CheckPath(path,damagedSize);
         cancel.ThrowIfCancellationRequested();
         File.Replace(staged,path,backup);
         if(!VoicePart.Matches(backup,damagedSize,damagedDigest,buffer,CancellationToken.None))
           throw new InvalidDataException("原模型备份校验失败，请检查备份后重试");
       }finally{
         for(string dir=folder;dir!=root;dir=Path.GetDirectoryName(dir))RemoveEmptyVoiceDirectory(dir);
         RemoveEmptyVoiceDirectory(root);
       }
     }
   }
   internal void TrySalvage(string folder,byte[] buffer,CancellationToken cancel){
     cancel.ThrowIfCancellationRequested();
     try{
       if(!Directory.Exists(folder)||(File.GetAttributes(Path.GetDirectoryName(folder))&FileAttributes.ReparsePoint)!=0||
          !VoiceStageLayout(folder,"",cancel,true))return;
     }catch(IOException){return;}catch(UnauthorizedAccessException){return;}
     foreach(var part in new[]{engine,model}){
       try{part.TryInstalled(folder,buffer,cancel);}
       catch(IOException){}catch(UnauthorizedAccessException){}
     }
   }
   internal void Extract(string work,string stage,CancellationToken cancel){
     cancel.ThrowIfCancellationRequested();
     var buffer=new byte[65536];
     using(var wheel=engine.Open(work,buffer,cancel))
     using(var zip=model.Open(work,buffer,cancel)){
       foreach(var key in voiceFiles.Keys){
         if(key.EndsWith(".dll",StringComparison.Ordinal))engine.Write(wheel,key,stage,buffer,cancel);
         else model.Write(zip,key,stage,buffer,cancel);
       }
       model.Write(zip,voiceReadme,stage,buffer,cancel);
     }
     cancel.ThrowIfCancellationRequested();
   }
   internal void ReleaseCaches(){
     foreach(var part in new[]{engine,model}){
       if(part.archive==null||part.archiveIdentity==null)continue;
       string dir=Path.GetDirectoryName(part.archive);
       ReleaseVoiceArchive(dir,Path.GetFileName(part.archive),part.digest,part.archiveIdentity);
       RemoveEmptyVoiceDirectory(dir);
     }
   }
 }
 [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
 static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file,
   int kind,ref int value,int size);
 // Hash and dispose through one exclusive handle. No path-based delete
 // after validation, even when the installer is releasing an old cache.
 static bool DiscardVoiceBytes(string path,long length,string digest,VoicePending pending){
   const uint readAndDelete=0x80010000,openReparsePoint=0x00200000;
   using(var handle=CreateFile(path,readAndDelete,FileShare.None,IntPtr.Zero,FileMode.Open,openReparsePoint,IntPtr.Zero)){
     DropFileInfo info;
     if(handle.IsInvalid||!GetFileInformationByHandle(handle,out info)||
        (info.attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0||
        pending!=null&&!pending.Matches(handle))return false;
     using(var stream=new FileStream(handle,FileAccess.Read)){
       if(stream.Length!=length||VoiceDigest(stream,new byte[65536],CancellationToken.None)!=digest)return false;
       int remove=1;
       return SetFileInformationByHandle(handle,4,ref remove,sizeof(int));
     }
   }
 }
 sealed class VoicePending {
   internal readonly string path;
   DropFileInfo created;
   bool owned,retain;
   internal VoicePending(string temp){path=temp;}
   string digest;
   internal void Claim(FileStream output,string written=null){
     if(written==null){
       output.Position=0;
       written=VoiceDigest(output,new byte[65536],CancellationToken.None);
     }
     DropFileInfo info;
     if(!GetFileInformationByHandle(output.SafeFileHandle,out info)||(info.indexHigh|info.indexLow)==0)
       throw new IOException("无法核对临时下载文件");
     lock(this){created=info;digest=written;owned=true;retain=false;}
   }
   internal bool Matches(Microsoft.Win32.SafeHandles.SafeFileHandle handle){
     lock(this)return owned&&SameVoiceFile(handle,created);
   }
   bool Complete(long expected,string pinnedDigest){
     return owned&&digest==pinnedDigest&&(((long)created.sizeHigh<<32)|created.sizeLow)==expected;
   }
   // A cancelled read or a lost EOF can follow the final successful write.
   // Both the attempt and the outer plan clean up. Keep the same candidate
   // through both calls, but never carry that choice into a new claim.
   internal void CleanupFailure(CancellationToken cancel,long expected,string pinnedDigest,bool lostReply=false){
     lock(this){
       if((retain||cancel.IsCancellationRequested||lostReply)&&Complete(expected,pinnedDigest)){
         retain=true;return;
       }
       Discard();
     }
   }
   internal bool VerifiedForRetry(long expected,string pinnedDigest,CancellationToken cancel){
     cancel.ThrowIfCancellationRequested();
     lock(this)if(!Complete(expected,pinnedDigest))return false;
     if(!File.Exists(path))return false;
     if((File.GetAttributes(Path.GetDirectoryName(path))&FileAttributes.ReparsePoint)!=0)
       throw new IOException("语音下载位置已变化，请重新修复");
     using(var input=OpenVoiceCache(path,expected)){
       if(!Matches(input.SafeFileHandle)||VoiceDigest(input,new byte[65536],cancel)!=pinnedDigest)
         throw new InvalidDataException("临时语音文件已变化，请重新修复");
     }
     cancel.ThrowIfCancellationRequested();
     return true;
   }
   internal void Discard(){
     lock(this){
       if(!owned)return;
       try{
         if((File.GetAttributes(Path.GetDirectoryName(path))&FileAttributes.ReparsePoint)!=0)return;
         long size=((long)created.sizeHigh<<32)|created.sizeLow;
         if(DiscardVoiceBytes(path,size,digest,this))owned=false;
       }catch(IOException){}catch(UnauthorizedAccessException){}
     }
   }
 }
 static async Task ExecuteVoicePlan(VoiceRepairPlan plan,string dest,CancellationToken cancel,
     Func<VoicePart,VoicePending,Task> fetch,Action<string> step,ulong? extractionSpace=null,
     Func<VoicePart,ulong> downloadSpace=null){
   cancel.ThrowIfCancellationRequested();
   string work=Path.Combine(Path.GetDirectoryName(dest),"download-"+Guid.NewGuid().ToString("N"));
   if(Directory.Exists(work))throw new IOException("安装临时目录已存在");
   Directory.CreateDirectory(work);
   var verified=new Dictionary<VoicePart,VoicePending>();
   try{
     foreach(var part in new[]{plan.engine,plan.model}){
       if(!plan.Needs(part))continue;
       cancel.ThrowIfCancellationRequested();
       // Other applications can consume the available space while a
       // download runs. Previously completed archives are already on disk.
       CheckVoiceSpace(work,plan.RemainingBytes(part),downloadSpace==null?(ulong?)null:downloadSpace(part));
       cancel.ThrowIfCancellationRequested();
       string path=Path.Combine(work,part.name);
       if((File.GetAttributes(work)&FileAttributes.ReparsePoint)!=0||File.Exists(path)||Directory.Exists(path))
         throw new IOException("语音下载位置已变化，请重新修复");
       // A late arrival at the fixed cache name does not belong to this
       // transfer. Only publish the verified temporary file without overwrite.
       string pending=Guid.NewGuid().ToString("N")+".part";
       string temp=Path.Combine(work,pending);
       var download=new VoicePending(temp);
       bool verifiedPending=false;
       System.Runtime.ExceptionServices.ExceptionDispatchInfo failure=null;
       try{
         await fetch(part,download);
         await Task.Run(()=>{
           cancel.ThrowIfCancellationRequested();
           if(((File.GetAttributes(work)|File.GetAttributes(temp))&FileAttributes.ReparsePoint)!=0)
             throw new IOException("语音缓存不能是链接");
           using(var file=File.OpenRead(temp)){
             if(!download.Matches(file.SafeFileHandle)||file.Length!=part.bytes||VoiceDigest(file,new byte[65536],cancel)!=part.digest)
               throw new InvalidDataException("下载的语音文件校验失败");
           }
           // A cancelled or failed rename must not discard a verified
           // download. Recovery checks the GUID file's size and digest
           // again. After a successful move the old name is no longer ours.
           verifiedPending=true;
           cancel.ThrowIfCancellationRequested();
           File.Move(temp,path);
         });
       }catch(Exception ex){failure=System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);}
       if(failure!=null){
         if(!verifiedPending)await Task.Run(()=>download.CleanupFailure(cancel,part.bytes,part.digest));
         failure.Throw();
       }
       verified.Add(part,download);
     }
     cancel.ThrowIfCancellationRequested();
     // Downloads may take minutes. Check again before allocating the tree.
     CheckVoiceSpace(work,plan.StageBytes,extractionSpace);
     step("校验并安装");
     await Task.Run(()=>{
       string stage=Path.Combine(work,"stage");
       cancel.ThrowIfCancellationRequested();
       if((File.GetAttributes(work)&FileAttributes.ReparsePoint)!=0||Directory.Exists(stage)||File.Exists(stage))
         throw new IOException("语音解压位置已变化，请重新修复");
       // A reused component may change during a download. Keep the archives
       // until the complete tree is verified, even on a model-only repair.
       try{
         if(plan.gap!=null)plan.AddMissing(work,stage,dest,cancel);
         else{
           plan.Extract(work,stage,cancel);
           CommitVoice(stage,dest,cancel);
         }
       }catch(VoiceSwapException failure){
         // After a failed publication check, stage has already moved.
         // Keep the verified archives as the recovery source instead.
         if(!failure.published)
           foreach(var pair in verified)ReleaseVoiceArchive(work,pair.Key.name,pair.Key.digest,pair.Value);
         throw;
       }catch{
         RemoveVoiceStage(work);
         throw;
       }
       // The destination may have become healthy since the plan was made.
       // CommitVoice then leaves the redundant staged tree in place.
       RemoveVoiceStage(work);
       plan.ReleaseCaches();
       foreach(var pair in verified)ReleaseVoiceArchive(work,pair.Key.name,pair.Key.digest,pair.Value);
     });
   }catch(VoiceSwapException){throw;}
   catch{
     // Only verified files have a reusable archive name. Leave them for
     // retry even if cancellation raced with a successful rename.
     cancel.ThrowIfCancellationRequested();
     throw;
   }
   finally{
     RemoveEmptyVoiceDirectory(work);
   }
 }
}
