using System;
using System.IO;
using System.Threading;

partial class Dive {
 public static void CheckVoicePublish(string work){
   var parent=Path.GetFullPath(work);
   if((File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)throw new Exception("linked scratch parent");
   CheckVoiceModelSource(parent);
   foreach(string cause in new[]{"changed","lateCancel","occupied","file","gone","fresh","collision"}){
     var root=Path.Combine(parent,"voice-publish-"+Guid.NewGuid().ToString("N"));
     if(Directory.Exists(root)||File.Exists(root))throw new Exception("occupied scratch folder");
     var dest=Path.Combine(root,"voice");
     var stage=Path.Combine(root,"stage");
     var displaced=Path.Combine(root,"displaced");
     var cache=Path.Combine(root,"retry.bin");
     string saved=null;
     bool old=cause!="fresh";
     Directory.CreateDirectory(root);
     try{
       if(old){
         Directory.CreateDirectory(dest);
         File.WriteAllText(Path.Combine(dest,"prior.bin"),"old");
       }
       File.WriteAllText(cache,"retry");
       // Enter immediately after the staging check. Simulate an editor
       // changing the candidate or moving it away across the final rename.
       Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(stage,voiceReadme)));
       File.WriteAllBytes(Path.Combine(stage,voiceReadme),new byte[readmeBytes]);
       int calls=0;
       using(var stop=new CancellationTokenSource()){
         try{
           PromoteVerifiedVoice(stage,dest,stop.Token,(from,to)=>{
             calls++;
             if(from==dest)saved=to;
             if(from==stage&&cause=="collision"){
               Directory.CreateDirectory(dest);
               File.WriteAllText(Path.Combine(dest,"other.txt"),"other");
             }
             Directory.Move(from,to);
             if(from!=stage)return;
             if(cause=="lateCancel")stop.Cancel();
             if(cause=="occupied"||cause=="file"||cause=="gone"){
               Directory.Move(dest,displaced);
               if(cause=="file")File.WriteAllText(dest,"other");
               if(cause=="occupied"){
                 Directory.CreateDirectory(dest);
                 File.WriteAllText(Path.Combine(dest,"other.txt"),"other");
               }
             }else{
               var replacement=new byte[readmeBytes];replacement[0]=42;
               File.WriteAllBytes(Path.Combine(dest,voiceReadme),replacement);
             }
           });
           throw new Exception("invalid published voice accepted "+cause);
         }catch(VoiceSwapException failure){
           if(failure.published!=(cause!="collision"))throw new Exception("wrong cache retention decision "+cause);
         }
       }
       if(calls!=(old?2:1)||File.ReadAllText(cache)!="retry"||
          old&&(saved==null||File.ReadAllText(Path.Combine(saved,"prior.bin"))!="old")||
          !old&&saved!=null)throw new Exception("lost voice backup or extra move "+cause);
       if(cause=="file"){
         if(File.ReadAllText(dest)!="other")throw new Exception("occupied file changed");
       }else if(cause=="gone"){
         if(Directory.Exists(dest)||File.Exists(dest))throw new Exception("missing target recreated");
       }else if(cause=="occupied"||cause=="collision"){
         if(File.ReadAllText(Path.Combine(dest,"other.txt"))!="other")throw new Exception("occupied folder replaced");
       }else if(File.ReadAllBytes(Path.Combine(dest,voiceReadme))[0]!=42)throw new Exception("new bytes overwritten");
       Console.WriteLine("PASS voice publication guard "+cause);
     }finally{
       if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new Exception("scratch replaced");
       foreach(var path in new[]{dest,stage,displaced,saved}){
         if(path==null||!Directory.Exists(path))continue;
         if(Path.GetDirectoryName(path)!=root||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
           throw new Exception("invalid scratch child");
         var folder=Path.GetDirectoryName(Path.Combine(path,voiceReadme));
         RemoveVoiceFile(folder,"README");
         RemoveEmptyVoiceDirectory(folder);
         RemoveVoiceFile(path,"prior.bin");
         RemoveVoiceFile(path,"other.txt");
         RemoveEmptyVoiceDirectory(path);
       }
       RemoveVoiceFile(root,"voice");
       RemoveVoiceFile(root,"retry.bin");
       RemoveEmptyVoiceDirectory(root);
     }
     if(Directory.Exists(root))throw new Exception("unreleased publication fixture "+cause);
   }
 }
 static void CheckVoiceModelSource(string parent){
   var dir=Path.Combine(parent,"voice-source-"+Guid.NewGuid().ToString("N"));
   if(Directory.Exists(dir)||File.Exists(dir))throw new Exception("occupied voice source fixture");
   Directory.CreateDirectory(dir);
   string model=Path.Combine(dir,"model.bin"),backup=Path.Combine(dir,"prior.bin"),healthy=Path.Combine(dir,"healthy.bin");
   var bytes=new byte[]{13,9,4,2};
   var buffer=new byte[256];
   var none=CancellationToken.None;
   string pin;
   using(var input=new MemoryStream(bytes))pin=VoiceDigest(input,buffer,none);
   try{
     File.WriteAllBytes(model,bytes);
     File.WriteAllBytes(healthy,bytes);
     VoiceModelSource candidate;
     using(var input=File.OpenRead(model))candidate=new VoiceModelSource(input);
     candidate.CheckPath(model,bytes.Length);
     using(var locked=File.Open(model,FileMode.Open,FileAccess.Read,FileShare.None)){
       try{candidate.CheckPath(model,bytes.Length);throw new Exception("occupied model accepted");}
       catch(IOException){}
     }
     // Simulate a replacement while the original is held with the delete
     // sharing required by File.Replace. Both paths still hash identically.
     using(var old=File.Open(model,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)){
       candidate.Require(old);
       File.Move(model,backup);
       File.WriteAllBytes(model,bytes);
       candidate.Require(old);
       if(!VoicePart.Matches(model,bytes.Length,pin,buffer,none))throw new Exception("replacement digest differs");
       try{candidate.CheckPath(model,bytes.Length);throw new Exception("identical replacement accepted");}
       catch(IOException error){if(!error.Message.Contains("已变化"))throw;}
       using(var other=File.OpenRead(model)){
         try{candidate.Require(other);throw new Exception("stale model handle accepted");}
         catch(IOException error){if(!error.Message.Contains("已变化"))throw;}
       }
     }
     candidate.CheckPath(backup,bytes.Length);
     foreach(bool cancel in new[]{false,true}){
       try{
         using(var kept=new VoiceRepairReads()){
           if(!VoicePart.Matches(healthy,bytes.Length,pin,buffer,none,kept))throw new Exception("retained model rejected");
           try{
             using(File.Open(healthy,FileMode.Open,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete)){}
             throw new Exception("retained model still writable");
           }catch(IOException blocked){if((blocked.HResult&65535)!=32)throw;}
           if(cancel)candidate.CheckPath(backup,bytes.Length);
           if(!VoicePart.Matches(model,bytes.Length,pin,buffer,new CancellationToken(cancel),kept))
             throw new Exception("unchanged model bytes rejected");
           if(cancel)throw new Exception("model verification ignored cancellation");
         }
       }catch(OperationCanceledException){if(!cancel)throw;}
       using(File.Open(healthy,FileMode.Open,FileAccess.Write,FileShare.None)){}
     }
     foreach(string path in new[]{backup,model,healthy})
       if(!VoicePart.Matches(path,bytes.Length,pin,buffer,none))throw new Exception("model fixture changed");
     Console.WriteLine("PASS voice model identity, occupied source, identical replacement, retained read leases and cancellation");
   }finally{
     if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new Exception("voice source fixture replaced");
     foreach(string path in new[]{backup,model,healthy})RemoveVoiceFile(dir,Path.GetFileName(path));
     RemoveEmptyVoiceDirectory(dir);
   }
   if(Directory.Exists(dir))throw new Exception("voice source fixture not released");
 }
}
