using System;
using System.IO;
using System.Threading;

partial class Dive {
 static void CheckCancelledVoiceArchive(string dir,byte[] bytes,string pin,byte[] buffer){
   var name=Guid.NewGuid().ToString("N")+".part";
   var pending=Path.Combine(dir,name);
   const string published="cn.zip";
   var cache=Path.Combine(dir,published);
   try{
     var download=new VoicePending(pending);
     using(var file=new FileStream(pending,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
       file.Write(bytes,0,bytes.Length);
       download.Claim(file);
     }
     download.CleanupFailure(new CancellationToken(true),bytes.Length,pin);
     download.CleanupFailure(CancellationToken.None,bytes.Length,pin);
     VoicePending selected;
     if(VoicePart.FindOwnedCache(dir,name,bytes.Length,pin,buffer,CancellationToken.None,out selected)!=pending||selected==null)
       throw new Exception("cancelled complete cache not reusable");
     File.Move(pending,cache);
     File.WriteAllBytes(pending,bytes);
     if(DiscardVoiceBytes(pending,bytes.Length,pin,selected)||!File.Exists(pending))
       throw new Exception("identical replacement of cancelled cache removed");
     if(!DiscardVoiceBytes(cache,bytes.Length,pin,download)||File.Exists(cache))
       throw new Exception("published owned cache not released");
     if(VoicePart.FindOwnedCache(dir,name,bytes.Length,pin,buffer,CancellationToken.None,out selected)!=pending||
        selected==null||!DiscardVoiceBytes(pending,bytes.Length,pin,selected)||File.Exists(pending))
       throw new Exception("reselected cancelled cache not released");
     Console.WriteLine("PASS voice cancelled cache reused, identical replacement preserved, original and reselected cache released");
   }finally{
     RemoveVoiceFile(dir,name);
     RemoveVoiceFile(dir,published);
   }
 }
 static void CheckVoiceReadLease(string path,bool held){
   using(File.OpenRead(path)){}
   try{
     using(File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete)){}
   }catch(IOException e){
     if(!held||(e.HResult&65535)!=32)throw;
     return;
   }
   if(held)throw new Exception("verified voice path still writable");
 }
 public static void CheckVoiceCache(string work){
   var parent=Path.GetFullPath(work);
   var dir=Path.Combine(parent,"voice-guard-"+Guid.NewGuid().ToString("N"));
   if(Directory.Exists(dir)||File.Exists(dir)||(File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)
     throw new Exception("unexpected scratch location");
   const string branch="vosk-model-small-cn-0.22/ivector/online_cmvn.conf";
   string added=Path.Combine(dir,branch),retained=Path.Combine(dir,"retained.bin");
   var folder=Path.GetDirectoryName(added);
   var none=CancellationToken.None;
   var bytes=new byte[]{5,7,13,17};
   var buffer=new byte[256];
   string pin;
   using(var memory=new MemoryStream(bytes))pin=VoiceDigest(memory,buffer,none);
   Directory.CreateDirectory(folder);
   try{
     CheckCancelledVoiceArchive(dir,bytes,pin,buffer);
     File.WriteAllBytes(retained,bytes);
     foreach(string cause in new[]{"complete","changed","missing","cancel","badSource"}){
       File.WriteAllBytes(added,new byte[0]);
       bool refused=false;
       try{
         using(var kept=new VoiceRepairReads())
         using(var stop=new CancellationTokenSource()){
           if(cause=="badSource"){
             if(VoicePart.Matches(retained,bytes.Length,"wrong",buffer,none,kept))
               throw new Exception("changed source accepted");
             CheckVoiceReadLease(retained,false);
           }
           if(!VoicePart.Matches(retained,bytes.Length,pin,buffer,none,kept))
             throw new Exception("retained file rejected");
           CheckVoiceReadLease(retained,true);
           VoiceRepairPlan.VerifyBranch(dir,branch,buffer,none,null);
           CheckVoiceReadLease(added,false);
           if(cause=="changed")File.WriteAllBytes(added,bytes);
           if(cause=="missing")File.Delete(added);
           if(cause=="cancel")stop.Cancel();
           VoiceRepairPlan.VerifyBranch(dir,branch,buffer,stop.Token,kept);
           CheckVoiceReadLease(retained,true);
           CheckVoiceReadLease(added,true);
         }
       }catch(InvalidDataException){
         if(cause!="changed"&&cause!="missing")throw;
         refused=true;
       }catch(OperationCanceledException){
         if(cause!="cancel")throw;
         refused=true;
       }
       if(refused!=(cause=="changed"||cause=="missing"||cause=="cancel"))
         throw new Exception("unexpected voice branch result "+cause);
       CheckVoiceReadLease(retained,false);
       if(File.Exists(added))CheckVoiceReadLease(added,false);
       Console.WriteLine("PASS voice mixed repair read handles "+cause+" released");
     }
   }finally{
     if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new Exception("scratch replaced");
     RemoveVoiceFile(folder,Path.GetFileName(added));
     RemoveVoiceFile(dir,"retained.bin");
     RemoveEmptyVoiceDirectory(folder);
     RemoveEmptyVoiceDirectory(Path.GetDirectoryName(folder));
     RemoveEmptyVoiceDirectory(dir);
   }
   if(Directory.Exists(dir))throw new Exception("voice fixture not released");
 }
}
