using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

partial class Dive {
 const string engineUrl="https://files.pythonhosted.org/packages/c0/4c/deb0861f7da9696f8a255f1731bb73e9412cca29c4b3888a3fcb2a930a59/vosk-0.3.45-py3-none-win_amd64.whl";
 const string modelUrl="https://alphacephei.com/vosk/models/vosk-model-small-cn-0.22.zip";
 const string engineDigest="6994DDC68556C7E5730C3B6F6BAD13320E3519B13CE3ED2AA25A86724E7C10AC";
 const string modelDigest="3AF8B0E7E0F835AE9D414CE5DF580237A3CFB08D586C9FBBB0F7FF29AD5B14BA";
 sealed class VoiceClient:IDisposable {
   const int idleLimitMs=90000;
   const int attemptLimitMs=15*60*1000;
   readonly CancellationTokenSource stop=new CancellationTokenSource();
   public readonly CancellationToken Token;
   CancellationToken attemptToken;
   internal VoiceClient(){Token=attemptToken=stop.Token;}
   public void Dispose(){stop.Dispose();}
   public void CancelDownload(){stop.Cancel();}
   Action progress;
   public Task CopyDownload(Stream source,Stream output,long expected,long length,Action<int> report){
     return CopyDownload(source,output,expected,length,report,attemptToken);
   }
   async Task CopyDownload(Stream source,Stream output,long expected,long length,Action<int> report,CancellationToken cancel,SHA256 written=null){
     if(length>=0&&length!=expected)throw new InvalidDataException("语音下载大小不匹配");
     byte[] buffer=new byte[65536];
     long received=0;
     int last=-1;
     for(;;){
       cancel.ThrowIfCancellationRequested();
       int count;
       try{count=await source.ReadAsync(buffer,0,buffer.Length,cancel).ConfigureAwait(false);}
       catch(IOException e){throw new WebException("语音下载中断",e,WebExceptionStatus.ReceiveFailure,null);}
       cancel.ThrowIfCancellationRequested();
       if(count==0)break;
       if(count>expected-received)throw new InvalidDataException("语音下载超出大小限制");
       var refresh=progress;
       if(refresh!=null)refresh();
       // Do not turn a local write failure into a network retry.
       await output.WriteAsync(buffer,0,count,cancel).ConfigureAwait(false);
       if(written!=null)written.TransformBlock(buffer,0,count,null,0);
       cancel.ThrowIfCancellationRequested();
       received+=count;
       int percent=(int)(100*received/expected);
       if(percent>last){last=percent;report(percent);}
     }
     if(received!=expected)throw new WebException("语音下载不完整",WebExceptionStatus.ConnectionClosed);
   }
   internal async Task WritePending(Stream source,VoicePending download,long expected,long length,Action<int> report,CancellationToken cancel){
     using(var written=SHA256.Create())
     using(var output=new FileStream(download.path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true)){
       try{
         await CopyDownload(source,output,expected,length,report,cancel,written).ConfigureAwait(false);
       }finally{
         written.TransformFinalBlock(new byte[0],0,0);
         download.Claim(output,BitConverter.ToString(written.Hash).Replace("-",""));
       }
     }
   }
   public Task Fetch(VoicePart part,VoicePending download,Action<string> step,long required){
     string path=download.path;
     HttpWebRequest request=null;
     int generation=0;
     bool previous=false;
     return FetchWithRetry(part.label,step,()=>{
       var cancel=attemptToken;
       cancel.ThrowIfCancellationRequested();
       int attempt=Interlocked.Increment(ref generation);
       IProgress<int> display=new Progress<int>(percent=>{
         if(!cancel.IsCancellationRequested&&attempt==Volatile.Read(ref generation)&&downloading==this)
           Btn("mic").ToolTip=part.label+" · "+percent+"% · 点击取消";
       });
       Volatile.Write(ref request,null);
       return Task.Run(async ()=>{
         // A response can finish just as the idle deadline wins. Only a
         // completed attempt that created this file may leave it for retry.
         cancel.ThrowIfCancellationRequested();
         // Backoff can outlive the free-space check made by the plan.
         var folder=Path.GetDirectoryName(path);
         if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)
           throw new IOException("语音下载位置已变化，请重新修复");
         if(previous){
           download.Discard();previous=false;
         }
         if(File.Exists(path)||Directory.Exists(path))throw new IOException("临时下载位置被占用，请重新修复");
         CheckVoiceSpace(folder,required);
         cancel.ThrowIfCancellationRequested();
         var active=(HttpWebRequest)WebRequest.Create(part.url);
         active.Timeout=active.ReadWriteTimeout=idleLimitMs;
         Volatile.Write(ref request,active);
         try{
           await ReceivePending(download,part.bytes,part.digest,cancel,async ()=>{
             using(var response=await active.GetResponseAsync().ConfigureAwait(false)){
               cancel.ThrowIfCancellationRequested();
               if(response.ResponseUri.Scheme!=Uri.UriSchemeHttps)throw new InvalidDataException("语音下载地址不可用");
               using(var source=response.GetResponseStream())
                 await WritePending(source,download,part.bytes,response.ContentLength,display.Report,cancel).ConfigureAwait(false);
             }
           }).ConfigureAwait(false);
           previous=true;
         }finally{Interlocked.Increment(ref generation);}
       });
     },()=>{var active=Volatile.Read(ref request);if(active!=null)active.Abort();},Task.Delay,idleLimitMs,
       recover:()=>download.VerifiedForRetry(part.bytes,part.digest,Token));
   }
   static bool CanRecoverPayload(WebExceptionStatus status){
     return status==WebExceptionStatus.ReceiveFailure||status==WebExceptionStatus.ConnectionClosed||
       status==WebExceptionStatus.Timeout;
   }
   internal static async Task ReceivePending(VoicePending download,long bytes,string digest,CancellationToken cancel,Func<Task> receive){
     bool complete=false,lostReply=false;
     try{
       cancel.ThrowIfCancellationRequested();
       await receive().ConfigureAwait(false);
       cancel.ThrowIfCancellationRequested();
       complete=true;
     }catch(WebException error){
       lostReply=CanRecoverPayload(error.Status);
       throw;
     }finally{
       if(!complete)download.CleanupFailure(cancel,bytes,digest,lostReply);
     }
   }
   // Never run the transport's Abort on the WPF thread. A stuck transport
   // retains the download slot, but must not retain the user's waiter.
   static Task draining;
   internal static Task Draining{get{return Volatile.Read(ref draining);}}
   static async Task Drain(Task transfer,Action abort){
     var closing=Task.Run(abort);
     try{await transfer.ConfigureAwait(false);}
     catch(WebException ex){try{if(ex.Response!=null)ex.Response.Close();}catch(Exception){}}
     catch(Exception){}
     try{await closing.ConfigureAwait(false);}catch(Exception){}
   }
   async Task Transfer(Func<Task> start,Action abort,int idleMs,int totalMs){
     var prior=Draining;
     if(prior!=null&&!prior.IsCompleted)throw new IOException("上次语音下载仍在关闭，请稍后重试");
     // A trickle of bytes resets the idle timer but not the whole attempt.
     using(var total=new CancellationTokenSource(totalMs))
     using(var idle=CancellationTokenSource.CreateLinkedTokenSource(Token,total.Token)){
       var elapsed=System.Diagnostics.Stopwatch.StartNew();
       attemptToken=idle.Token;
       progress=()=>idle.CancelAfter(idleMs);
       try{
         Token.ThrowIfCancellationRequested();
         idle.CancelAfter(idleMs);
         var interrupted=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
         using(idle.Token.Register(()=>interrupted.TrySetResult(true))){
           var transfer=start();
           await Task.WhenAny(transfer,interrupted.Task).ConfigureAwait(false);
           if(!idle.IsCancellationRequested&&elapsed.ElapsedMilliseconds<totalMs){
             await transfer.ConfigureAwait(false);return;
           }
           if(!idle.IsCancellationRequested)idle.Cancel();
           var cleanup=Task.Run(()=>Drain(transfer,abort));
           Volatile.Write(ref draining,cleanup);
           using(var limit=new CancellationTokenSource()){
             await Task.WhenAny(cleanup,Task.Delay(500,limit.Token)).ConfigureAwait(false);
             limit.Cancel();
           }
           Token.ThrowIfCancellationRequested();
           if(!cleanup.IsCompleted)throw new IOException("下载超时，连接尚未关闭，已停止重试");
           if(total.IsCancellationRequested||elapsed.ElapsedMilliseconds>=totalMs)
             throw new IOException("语音下载耗时过长，已停止自动重试，请检查网络后重新修复");
           throw new WebException("下载长时间没有进展",WebExceptionStatus.Timeout);
         }
       }finally{progress=null;attemptToken=Token;}
     }
   }
   public async Task FetchWithRetry(string label,Action<string> step,Func<Task> start,Action abort,
                                  Func<int,CancellationToken,Task> delay,int idleMs,int totalMs=attemptLimitMs,Func<bool> recover=null){
     for(int attempt=0;;attempt++){
       Token.ThrowIfCancellationRequested();
       step(label+(attempt==0?"":" · 重试 "+attempt+"/2"));
       bool checkPayload;
       System.Runtime.ExceptionServices.ExceptionDispatchInfo failure;
       try{
         await Transfer(start,abort,idleMs,totalMs);
         Token.ThrowIfCancellationRequested();
         return;
       }catch(WebException ex){
         using(ex.Response){
           Token.ThrowIfCancellationRequested();
           var response=ex.Response as HttpWebResponse;
           if(!RetryVoice(ex.Status,response==null?0:(int)response.StatusCode))throw;
           checkPayload=recover!=null&&CanRecoverPayload(ex.Status);
           failure=System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
         }
       }
       // Transfer has drained the transport. Recheck the closed file off
       // the UI thread before backoff, even on the last allowed attempt.
       if(checkPayload&&await Task.Run(recover,Token)){
         Token.ThrowIfCancellationRequested();
         return;
       }
       if(attempt>=2)failure.Throw();
       await delay(1000<<attempt,Token);
     }
   }
 }
 // Derived from the two pinned archives below. online_cmvn.conf is empty.
 sealed class VoiceFile {
   public readonly long Size;
   public readonly string Digest;
   public VoiceFile(long size,string digest){Size=size;Digest=digest;}
 }
 static readonly System.Collections.Generic.Dictionary<string,VoiceFile> voiceFiles=new System.Collections.Generic.Dictionary<string,VoiceFile>{
   {"libgcc_s_seh-1.dll",new VoiceFile(606425,"201BF8A54EBB490F93EA4BEB20740A483BF67036B90B5720F32D0C746A72D1E9")},
   {"libstdc++-6.dll",new VoiceFile(26619146,"A1D96A848A567D7657E152CFE92E2FD62DA412968CC11EC8BDB04BF20EBC5747")},
   {"libvosk.dll",new VoiceFile(26447872,"9331C2F6A32CF77141AF27C9750E79532718F51BBC2E3CEA3C60F14CA4251E4E")},
   {"libwinpthread-1.dll",new VoiceFile(366907,"92CAEB8A4EA281C674003462A233F3B445B685B0A6F93EB11254FEDA2DDA9CDE")},
   {"vosk-model-small-cn-0.22/am/final.mdl",new VoiceFile(15901896,"91EDA2C04C4F599361CB92B0E5298CCDF6B3C7A1FA52BFCEFCD2C4E07AA1C131")},
   {"vosk-model-small-cn-0.22/graph/Gr.fst",new VoiceFile(26082259,"46D41A9B1723ABCCDCB354D731A5B58D87C060100D88ADA1A3E31220F52B0434")},
   {"vosk-model-small-cn-0.22/graph/disambig_tid.int",new VoiceFile(234,"C9200318C2A265549EBFBEA7E0176FA62E131E953ABD140C9B0B39FE61E24015")},
   {"vosk-model-small-cn-0.22/graph/phones/word_boundary.int",new VoiceFile(7161,"11CA784B99F03188B451FB54714C2DE3DD694E662A5F88E82DF435C2789B9AEC")},
   {"vosk-model-small-cn-0.22/graph/HCLr.fst",new VoiceFile(16158762,"798AF0D9BA6F2D727747F58E1E7B2305F8618BC8EA7F6C51BEECD8A2C965B965")},
   {"vosk-model-small-cn-0.22/ivector/online_cmvn.conf",new VoiceFile(0,"E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855")},
   {"vosk-model-small-cn-0.22/ivector/final.ie",new VoiceFile(9927287,"C39D46FBFF04EFB7BAA9660AE7A728B0E2F35A4A1250B56ED3A599E26956DF86")},
   {"vosk-model-small-cn-0.22/ivector/final.mat",new VoiceFile(44975,"42706D88818070EA0D0182B4D11367BA52A13B9A2BE45630F60858A422109ADA")},
   {"vosk-model-small-cn-0.22/ivector/final.dubm",new VoiceFile(168048,"E33276CBD548C0A03AE5812C98115940614997DFF23A6D59968AF6EAF7630FF8")},
   {"vosk-model-small-cn-0.22/ivector/splice.conf",new VoiceFile(35,"9F0C5F7C82D18EAF25D8BCE470EFA9F7741F88411FE428774BC0A9BB69A24756")},
   {"vosk-model-small-cn-0.22/ivector/global_cmvn.stats",new VoiceFile(1090,"B267DC89C1556FDD5BC358F0A480929DA1743EECCFA06A67DAF8DB629CA336BB")},
   {"vosk-model-small-cn-0.22/conf/mfcc.conf",new VoiceFile(153,"6C326FEA5741C2D78BE12F76EB1B36EA2ACE040DA9E355E4CFE6BB80E5F7D5AB")},
   {"vosk-model-small-cn-0.22/conf/model.conf",new VoiceFile(289,"468A8125C07530F96ADCC219A0A5F993E8E0721CCF18ACBD3169B77FC685FB9B")},
 };
 // Cheap presence check for the guide. Content checks run off the UI thread.
 static bool VoiceComplete(string root){
   try{
     foreach(var pair in voiceFiles){
       var file=new FileInfo(Path.Combine(root,pair.Key));
       if(!file.Exists||file.Length!=pair.Value.Size)return false;
     }
     return true;
   }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
 }
 static string VoiceDigest(Stream source,byte[] buffer,CancellationToken cancel,Func<bool> stopping=null){
   using(var sha=new SHA256Cng()){
     using(var digest=new CryptoStream(Stream.Null,sha,CryptoStreamMode.Write))
       CopyVoiceBytes(source,digest,buffer,cancel,stopping);
     return BitConverter.ToString(sha.Hash).Replace("-","");
   }
 }
 internal static bool VoiceVerified(string root,CancellationToken cancel,Func<bool> stopping=null){
   cancel.ThrowIfCancellationRequested();
   if(!Directory.Exists(root)||!VoiceStageLayout(root,"",cancel,true))return false;
   return VoicePayloadVerified(root,cancel,stopping);
 }
 static bool VoicePayloadVerified(string root,CancellationToken cancel,Func<bool> stopping=null){
   if(!VoiceComplete(root))return false;
   var buffer=new byte[65536];
   foreach(var pair in voiceFiles){
     cancel.ThrowIfCancellationRequested();
     using(var file=File.OpenRead(Path.Combine(root,pair.Key))){
       if(file.Length!=pair.Value.Size||VoiceDigest(file,buffer,cancel,stopping)!=pair.Value.Digest)return false;
     }
   }
   return true;
 }
 const string voiceReadme="vosk-model-small-cn-0.22/README";
 const string readmeDigest="7362BE411C609F2A1C9D2DFE22C2D72555C15EB90BFE47C41772F49EF94840CE";
 const long engineBytes=13997596,modelBytes=43898754,readmeBytes=82;
 // The existing installation and any preserved backup stay on disk. Count
 // only the additional payload, plus the downloads if they are not cached.
 static long VoiceInstallBytes(bool download){
   long bytes=readmeBytes+(download?engineBytes+modelBytes:0);
   foreach(var file in voiceFiles.Values)bytes+=file.Size;
   return bytes;
 }
 [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
 static extern bool GetDiskFreeSpaceEx(string dir,out ulong available,out ulong total,out ulong free);
 static void CheckVoiceSpace(string parent,bool download,ulong? availableBytes=null){
   CheckVoiceSpace(parent,VoiceInstallBytes(download),availableBytes);
 }
 static void CheckVoiceSpace(string parent,long required,ulong? availableBytes=null){
   ulong available,total,free;
   if(availableBytes.HasValue)available=availableBytes.Value;
   else if(!GetDiskFreeSpaceEx(parent,out available,out total,out free))
     throw new IOException("无法确认安装目录的可用空间，请检查磁盘后重试");
   if(available<(ulong)required)throw new IOException("语音安装空间不足，本次至少需要 "+
     Math.Ceiling(required/1048576.0)+" MiB 可用空间。请清理空间后重试。");
 }
 // Only promote the exact tree produced by extraction, never a link or an extra DLL.
 static bool VoiceStageLayout(string path,string prefix,CancellationToken cancel,bool installed=false){
   if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return false;
   foreach(string entry in Directory.EnumerateFileSystemEntries(path)){
     cancel.ThrowIfCancellationRequested();
     var flags=File.GetAttributes(entry);
     if((flags&FileAttributes.ReparsePoint)!=0)return false;
     string key=prefix+Path.GetFileName(entry);
     if((flags&FileAttributes.Directory)==0){
       // Explorer can add metadata after installation. It never belongs in
       // a staged replacement and must never be accepted through a link.
       if(installed&&(String.Equals(Path.GetFileName(entry),"desktop.ini",StringComparison.OrdinalIgnoreCase)||
                      String.Equals(Path.GetFileName(entry),"Thumbs.db",StringComparison.OrdinalIgnoreCase)))continue;
       if(key!=voiceReadme&&!voiceFiles.ContainsKey(key))return false;
     }else{
       string child=key+"/";
       bool known=false;
       foreach(var file in voiceFiles.Keys)if(file.StartsWith(child,StringComparison.Ordinal)){known=true;break;}
       if(!known||!VoiceStageLayout(entry,child,cancel,installed))return false;
     }
   }
   return true;
 }
 static bool VoiceStageVerified(string stage,CancellationToken cancel){
   cancel.ThrowIfCancellationRequested();
   if(!Directory.Exists(stage)||!VoiceStageLayout(stage,"",cancel))return false;
   string readme=Path.Combine(stage,voiceReadme);
   if(!File.Exists(readme))return false;
   using(var file=File.OpenRead(readme)){
     if(file.Length!=readmeBytes||VoiceDigest(file,new byte[128],cancel)!=readmeDigest)return false;
   }
   return VoicePayloadVerified(stage,cancel);
 }
 sealed class VoiceSwapException:IOException {
   internal readonly bool published;
   public VoiceSwapException(Exception cause,bool moved=false):base(moved?
     "语音目录替换后校验失败，已保留现有目录、备份和可用缓存。请检查目录后重试。":
     "语音目录替换失败，已保留校验后的文件。请关闭正在使用语音的程序后重试。",cause){published=moved;}
   public VoiceSwapException(Exception cause,Exception rollback):base("语音替换和回退均未完成。旧目录和已校验的文件仍在，请解除占用后再点修复。",new AggregateException(cause,rollback)){}
 }
 static void CommitVoice(string stage,string dest,CancellationToken cancel){
   if(!VoiceStageVerified(stage,cancel))throw new InvalidDataException("语音文件不完整或校验失败");
   PromoteVerifiedVoice(stage,dest,cancel);
 }
 // A concurrent repair or editor can replace staged files while the old
 // destination is checked. Verify the published tree under read leases.
 // After the rename, neither a late cancellation nor a new occupant
 // authorizes us to roll back over the destination.
 static bool PublishedVoiceVerified(string dest){
   var none=CancellationToken.None;
   if(!Directory.Exists(dest)||!VoiceStageLayout(dest,"",none,true))return false;
   using(var kept=new VoiceRepairReads()){
     var buffer=new byte[65536];
     if(!VoicePart.Matches(Path.Combine(dest,voiceReadme),readmeBytes,readmeDigest,buffer,none,kept))return false;
     foreach(var pair in voiceFiles)
       if(!VoicePart.Matches(Path.Combine(dest,pair.Key),pair.Value.Size,pair.Value.Digest,buffer,none,kept))return false;
     return VoiceStageLayout(dest,"",none,true);
   }
 }
 static bool PromoteVerifiedVoice(string stage,string dest,CancellationToken cancel,Action<string,string> move=null){
   bool moved=false;
   try{
     if(VoiceVerified(dest,cancel))return false;
     cancel.ThrowIfCancellationRequested();
     ReplaceVoiceDirectory(stage,dest,cancel,move);
     moved=true;
     if(!PublishedVoiceVerified(dest))throw new IOException("替换后的语音文件缺失或内容已变化");
     return true;
   }
   catch(VoiceSwapException){throw;}
   catch(IOException e){throw new VoiceSwapException(e,moved);}
   catch(UnauthorizedAccessException e){throw new VoiceSwapException(e,moved);}
 }
 static void ReplaceVoiceDirectory(string stage,string dest,CancellationToken cancel=default(CancellationToken),Action<string,string> move=null){
   if(move==null)move=Directory.Move;
   cancel.ThrowIfCancellationRequested();
   if(!Directory.Exists(dest)){move(stage,dest);return;}
   if((File.GetAttributes(dest)&FileAttributes.ReparsePoint)!=0)
     throw new IOException("语音目录是链接，请检查目录");
   // Keep the damaged folder outside the temporary tree, even if rollback fails.
   var saved=dest+".incomplete-"+Guid.NewGuid().ToString("N");
   move(dest,saved);
   try{
     cancel.ThrowIfCancellationRequested();
     move(stage,dest);
   }catch(Exception failure){
     try{
       if(File.Exists(dest)||Directory.Exists(dest))throw new IOException("目标位置已被占用");
       move(saved,dest);
     }catch(Exception rollback){throw new VoiceSwapException(failure,rollback);}
     throw;
   }
 }
 static VoiceClient downloading;
 static bool voiceNeedsRepair;
 static bool RetryVoice(WebExceptionStatus status,int code){
   return status==WebExceptionStatus.Timeout||status==WebExceptionStatus.ConnectFailure||
     status==WebExceptionStatus.ConnectionClosed||status==WebExceptionStatus.ReceiveFailure||
     status==WebExceptionStatus.NameResolutionFailure||code==408||code==429||code>=500&&code<=599;
 }
 // The process can exit after the damaged installation was moved aside. Only
 // look for a staged replacement on the next explicitly confirmed install.
 static VoiceRepairPlan PrepareVoiceRepair(string dest,CancellationToken cancel){
   cancel.ThrowIfCancellationRequested();
   if(Directory.Exists(dest)&&(File.GetAttributes(dest)&FileAttributes.ReparsePoint)!=0)
     throw new IOException("语音目录是链接，请检查目录");
   if(File.Exists(dest))throw new IOException("语音目录已被文件占用，原文件已保留");
   if(VoiceVerified(dest,cancel))return null;
   string parent=Path.GetDirectoryName(dest);
   var folders=new System.Collections.Generic.List<string>();
   foreach(string temp in Directory.EnumerateDirectories(parent,"download-*")){
     cancel.ThrowIfCancellationRequested();
     string name=Path.GetFileName(temp);
     Guid id;
     if(name.Length!=41||!name.StartsWith("download-",StringComparison.Ordinal)||!Guid.TryParseExact(name.Substring(9),"N",out id))continue;
     string stage=Path.Combine(temp,"stage");
     try{
       if((File.GetAttributes(temp)&FileAttributes.ReparsePoint)!=0)continue;
       folders.Add(temp);
       if(!VoiceStageVerified(stage,cancel))continue;
     }catch(IOException){continue;}catch(UnauthorizedAccessException){continue;}
     cancel.ThrowIfCancellationRequested();
     // A complete installation can appear while an old stage is hashed.
     // Only release a prior attempt's inputs when its stage was consumed.
     if(PromoteVerifiedVoice(stage,dest,cancel))ReleaseVoiceDownloads(temp);
     return null;
   }
   var plan=new VoiceRepairPlan();
   var buffer=new byte[65536];
   foreach(string dir in folders){
     plan.engine.TryCache(dir,buffer,cancel);
     plan.model.TryCache(dir,buffer,cancel);
     if(plan.DownloadBytes==0)break;
   }
   // A crash can leave all bytes on disk just before the cache rename.
   // Never overwrite an occupied cache name or trust a partial digest.
   foreach(string dir in folders){
     if(plan.DownloadBytes==0)break;
     try{
       if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)continue;
       foreach(string file in Directory.EnumerateFiles(dir,"*.part")){
         cancel.ThrowIfCancellationRequested();
         var candidate=Path.GetFileName(file);
         if(!VoicePendingName(candidate))continue;
         plan.engine.TryCache(dir,candidate,buffer,cancel);
         plan.model.TryCache(dir,candidate,buffer,cancel);
         if(plan.DownloadBytes==0)break;
       }
     }catch(IOException){}catch(UnauthorizedAccessException){}
   }
   if(plan.DownloadBytes!=0&&Directory.Exists(dest)&&VoiceStageLayout(dest,"",cancel,true)){
     plan.engine.TryInstalled(dest,buffer,cancel);
     plan.model.TryInstalled(dest,buffer,cancel);
   }
   // Complementary partial extractions can supply a complete component.
   // Never promote these directories wholesale or delete the user's backup.
   foreach(string dir in folders){
     if(plan.DownloadBytes==0)break;
     plan.TrySalvage(Path.Combine(dir,"stage"),buffer,cancel);
   }
   if(plan.DownloadBytes!=0){
     string prefix=Path.GetFileName(dest)+".incomplete-";
     foreach(var saved in Directory.EnumerateDirectories(parent)){
       cancel.ThrowIfCancellationRequested();
       var name=Path.GetFileName(saved);Guid id;
       if(!name.StartsWith(prefix,StringComparison.Ordinal)||!Guid.TryParseExact(name.Substring(prefix.Length),"N",out id))continue;
       plan.TrySalvage(saved,buffer,cancel);
       if(plan.DownloadBytes==0)break;
     }
   }
   cancel.ThrowIfCancellationRequested();
   plan.model.FinishSalvage();
   plan.FindGap(dest,buffer,cancel);
   CheckVoiceSpace(parent,plan.RequiredBytes);
   return plan;
 }
 static bool VoiceArchivePair(string dir){
   var engine=new FileInfo(Path.Combine(dir,"vosk.zip"));
   var model=new FileInfo(Path.Combine(dir,"cn.zip"));
   return (File.GetAttributes(dir)&FileAttributes.ReparsePoint)==0&&
     engine.Exists&&model.Exists&&((engine.Attributes|model.Attributes)&FileAttributes.ReparsePoint)==0&&
     engine.Length==engineBytes&&model.Length==modelBytes;
 }
 static bool VoicePendingName(string name){
   Guid id;
   return name.Length==37&&name.EndsWith(".part",StringComparison.Ordinal)&&Guid.TryParseExact(name.Substring(0,32),"N",out id);
 }
 static void ReleaseVoiceArchive(string dir,string name,string digest,VoicePending identity=null){
   try{
     if(digest!=engineDigest&&digest!=modelDigest)return;
     if(name!=(digest==engineDigest?"vosk.zip":"cn.zip")&&!VoicePendingName(name))return;
     if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)return;
     string path=Path.Combine(dir,name);
     if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return;
     DiscardVoiceBytes(path,digest==engineDigest?engineBytes:modelBytes,digest,identity);
   }catch(IOException){}catch(UnauthorizedAccessException){}
 }
 static void ReleaseVoiceDownloads(string dir){
   // Never recursively remove a directory left by an earlier process.
   // A locked, changed or unrelated file stays in place.
   ReleaseVoiceArchive(dir,"vosk.zip",engineDigest);
   ReleaseVoiceArchive(dir,"cn.zip",modelDigest);
   try{
     if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)==0)Directory.Delete(dir,false);
   }catch(IOException){}catch(UnauthorizedAccessException){}
 }
 static void RemoveVoiceFile(string folder,string name){
   try{
     if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)return;
     var file=Path.Combine(folder,name);
     if((File.GetAttributes(file)&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0)File.Delete(file);
   }catch(IOException){}catch(UnauthorizedAccessException){}
 }
 static void RemoveEmptyVoiceDirectory(string dir){
   try{
     if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)==0)Directory.Delete(dir,false);
   }catch(IOException){}catch(UnauthorizedAccessException){}
 }
 // Never recursively remove an entire download tree. Walk only the known
 // stage layout, leaving unexpected entries and links untouched.
 static void RemoveVoiceStage(string work){
   try{
     if((File.GetAttributes(work)&FileAttributes.ReparsePoint)!=0)return;
     RemoveVoiceStageEntries(Path.Combine(work,"stage"),"");
   }catch(IOException){}catch(UnauthorizedAccessException){}
 }
 static void RemoveVoiceStageEntries(string folder,string prefix){
   try{
     if(!Directory.Exists(folder)||(File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)return;
     foreach(var entry in Directory.GetFileSystemEntries(folder)){
       var name=Path.GetFileName(entry);
       var key=prefix+name;
       if(key==voiceReadme||voiceFiles.ContainsKey(key)){RemoveVoiceFile(folder,name);continue;}
       foreach(var known in voiceFiles.Keys){
         if(!known.StartsWith(key+"/",StringComparison.Ordinal))continue;
         RemoveVoiceStageEntries(entry,key+"/");break;
       }
     }
     RemoveEmptyVoiceDirectory(folder);
   }catch(IOException){}catch(UnauthorizedAccessException){}
 }
 static async Task InstallOrRecoverVoice(string dest,CancellationToken cancel,Func<VoiceRepairPlan,Task> download){
   cancel.ThrowIfCancellationRequested();
   var parent=Directory.CreateDirectory(Path.GetDirectoryName(dest));
   if((parent.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("语音安装目录不能是链接");
   // The OS releases the handle even if an installer exits between renames.
   using(var guard=new FileStream(dest+".install.lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
     var plan=await Task.Run(()=>PrepareVoiceRepair(dest,cancel));
     if(plan==null)return;
     cancel.ThrowIfCancellationRequested();
     if(plan.DownloadBytes==0)await ExecuteVoicePlan(plan,dest,cancel,null,s=>{});
     else await download(plan);
   }
 }
 static async Task DownloadVoice(VoiceClient client,VoiceRepairPlan plan,string dest,Action<string> step){
   // .NET Framework's legacy defaults can negotiate only TLS 1.0.
   var before=ServicePointManager.SecurityProtocol;
   try{
     ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
     await ExecuteVoicePlan(plan,dest,client.Token,(part,path)=>client.Fetch(part,path,step,plan.RemainingBytes(part)),step);
   }finally{
     if(ServicePointManager.SecurityProtocol==SecurityProtocolType.Tls12)ServicePointManager.SecurityProtocol=before;
   }
 }
 static void CopyVoiceBytes(Stream input,Stream output,byte[] buffer,CancellationToken cancel,Func<bool> stopping=null){
   for(;;){
     cancel.ThrowIfCancellationRequested();
     if(stopping!=null&&stopping())throw new OperationCanceledException();
     int count=input.Read(buffer,0,buffer.Length);
     cancel.ThrowIfCancellationRequested();
     if(count==0)return;
     output.Write(buffer,0,count);
   }
 }
 // Inspect the opened file itself before reading any payload. A cache name
 // can be replaced between discovery and extraction, even by a larger file.
 static FileStream OpenVoiceCache(string path,long bytes){
   const uint read=0x80000000,openReparsePoint=0x00200000;
   var handle=CreateFile(path,read,FileShare.Read,IntPtr.Zero,FileMode.Open,openReparsePoint,IntPtr.Zero);
   try{
     DropFileInfo info;
     if(handle.IsInvalid||!GetFileInformationByHandle(handle,out info)||
        (info.attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
       throw new IOException("无法读取语音缓存，请重新修复");
     if((((long)info.sizeHigh<<32)|info.sizeLow)!=bytes)
       throw new InvalidDataException("语音缓存大小已变化，请重新修复");
     return new FileStream(handle,FileAccess.Read);
   }catch{handle.Dispose();throw;}
 }
 static ZipArchive OpenVoiceArchive(string path,long bytes,string expected,byte[] buffer,System.Threading.CancellationToken cancel){
   cancel.ThrowIfCancellationRequested();
   var file=OpenVoiceCache(path,bytes);
   try{
     if(VoiceDigest(file,buffer,cancel)!=expected)throw new InvalidDataException("语音文件校验失败");
     // Keep the verified file open through extraction. ZipArchive owns it.
     file.Position=0;
     return new ZipArchive(file,ZipArchiveMode.Read);
   }catch{file.Dispose();throw;}
 }
 static void ExtractVoiceEntry(ZipArchiveEntry entry,string path,byte[] buffer,System.Threading.CancellationToken cancel){
   cancel.ThrowIfCancellationRequested();
   if(entry==null)throw new InvalidDataException("语音文件缺失");
   Directory.CreateDirectory(Path.GetDirectoryName(path));
   using(var input=entry.Open())
   using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
     CopyVoiceBytes(input,output,buffer,cancel);
 }
 static void InstallVoice(string temp,string dest,System.Threading.CancellationToken cancel){
   cancel.ThrowIfCancellationRequested();
   string stage=Path.Combine(temp,"stage");
   ExtractVoiceArchives(temp,stage,cancel);
   CommitVoice(stage,dest,cancel);
   ReleaseVoiceArchive(temp,"vosk.zip",engineDigest);
   ReleaseVoiceArchive(temp,"cn.zip",modelDigest);
 }
 static void ExtractVoiceArchives(string archives,string stage,CancellationToken cancel){
   new VoiceRepairPlan().Extract(archives,stage,cancel);
 }
 static async void OfferVoiceDownload(){
   if(downloading!=null){downloading.CancelDownload();return;}
   bool repair=voiceNeedsRepair||Directory.Exists(SpeechAssets.Root);
   string prompt=repair?"修复中文语音组件？其余文件校验通过时可单独补缺，或备份并替换一个损坏的模型文件。截短的非空文件须与已校验的本地来源前缀一致。整套替换时保留原目录。":"安装中文离线识别组件？";
   if(busy||MessageBox.Show(bar,prompt+"\n优先复用本地和上次中断后校验通过的文件，缺少的组件从 PyPI 和 Vosk 官网下载。完整下载约 55 MiB，整套安装另需约 117 MiB 空间。再点麦克风可取消。完成后不会自动开麦。",repair?"修复中文语音":"安装中文语音",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
   using(var client=new VoiceClient()){
     downloading=client;
     string result,stage="检查本地语音组件";
     try{
       await InstallOrRecoverVoice(SpeechAssets.Root,client.Token,plan=>DownloadVoice(client,plan,SpeechAssets.Root,label=>{
         stage=label;
         if(!busy&&input.Text.Length==0){status.Text=label+"…";resultVisible=true;SyncDisplay();}
       }));
       voiceNeedsRepair=false;
       result=(repair?"中文语音已修复":"中文语音已安装")+"，再点麦克风确认开启。";
     }catch(OperationCanceledException){result="已取消语音安装，重试时会复用已校验的组件。";}
     catch(Exception e){result="语音安装失败 · "+stage+" · "+e.Message+"。仍可输入文字。";}
     finally{
       downloading=null;
       Btn("mic").ToolTip="连续语音 · Ctrl + D";
     }
     if(!busy&&input.Text.Length==0){status.Text=result;resultVisible=true;SyncDisplay();}
   }
 }
}
