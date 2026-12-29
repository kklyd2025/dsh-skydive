using System;
using System.IO;
using System.Linq;

partial class Dive {
 // Only open a named stream on the newly created fixture file. Framework
 // path parsing rejects a second colon, so use the same native file API.
 static void SettingsFixtureStream(string path,bool create){
   using(var handle=CreateFile(path+":settings-guard",create?0x40000000u:0x80000000u,FileShare.None,
       IntPtr.Zero,create?FileMode.CreateNew:FileMode.Open,0,IntPtr.Zero)){
     if(handle.IsInvalid)throw new IOException("isolated settings stream unavailable: "+
       System.Runtime.InteropServices.Marshal.GetLastWin32Error());
     using(var file=new FileStream(handle,create?FileAccess.Write:FileAccess.Read)){
       if(create)file.WriteByte(71);
       else if(file.Length!=1||file.ReadByte()!=71)throw new Exception("named stream changed");
     }
   }
 }
 public static void CheckSettingsGuard(string work){
   string dir=Path.Combine(work,"settings-guard-"+Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(dir);
   string path=Path.Combine(dir,"settings.json"),moved=path+".other";
   var store=new Preferences(path);
   var value=new Options{hot=3,speed=1,autoNavigate=false,voiceDraft=true};
   Action<Action> refuse=action=>{
     try{action();}catch(IOException){return;}
     throw new Exception("unexpected settings write");
   };
   try{
     File.WriteAllText(path,"{\"hot\":1,\"speed\":2}");
     var legacy=store.Load();
     if(store.warning!=""||legacy.autoNavigate!=true||legacy.hot!=1||legacy.speed!=2)
       throw new Exception("valid original settings not recognized");
     foreach(var raw in new[]{"{\"hot\":null,\"speed\":\"bad\"}","{\"hot\":99,\"speed\":1}",
         "{\"hot\":0,\"speed\":1.5}","{\"hot\":1,\"speed\":-1,\"autoNavigate\":null}"}){
       File.WriteAllText(path,raw);
       var damaged=store.Load();
       if(store.warning==""||damaged.autoNavigate!=false||damaged.read||!damaged.voiceDraft)
         throw new Exception("damaged legacy settings enabled navigation");
       refuse(()=>store.Store(value,false));
       if(File.ReadAllText(path)!=raw)throw new Exception("implicit save changed damaged settings");
     }
     var original=File.ReadAllBytes(path);
     bool staged=false;
     refuse(()=>store.Store(value,true,()=>{
       var tmp=Directory.GetFiles(dir,"*.tmp").Single();
       staged=true;
       File.Move(tmp,moved);
       throw new Exception("temporary settings could be replaced");
     }));
     if(!staged||!original.SequenceEqual(File.ReadAllBytes(path))||Directory.GetFiles(dir,"*.tmp").Length!=0)
       throw new Exception("temporary settings not held through publication");
     using(var hold=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
       refuse(()=>store.Store(value,true));
     if(!original.SequenceEqual(File.ReadAllBytes(path))||Directory.GetFiles(dir,"*.recovery").Length!=0)
       throw new Exception("failed repair left extra backup or changed original");
     store.Store(value,true);
     string first=store.recovery;
     if(first==null||!File.ReadAllBytes(first).SequenceEqual(original))throw new Exception("missing recovery copy");
     var malformed=new byte[]{0xff,0x00,0x81};
     File.WriteAllBytes(path,malformed);store.Load();store.Store(value,true);
     if(store.recovery==null||store.recovery==first||!File.ReadAllBytes(store.recovery).SequenceEqual(malformed)||
        !File.ReadAllBytes(first).SequenceEqual(original))throw new Exception("repair replaced prior recovery bytes");
     var current=File.ReadAllBytes(path);
     refuse(()=>store.Store(value,true,()=>{
       File.Move(path,moved);File.WriteAllBytes(path,current);
     }));
     if(!File.Exists(moved)||!File.ReadAllBytes(path).SequenceEqual(current)||
        Directory.GetFiles(dir,"*.recovery").Length!=2||Directory.GetFiles(dir,"*.tmp").Length!=0)
       throw new Exception("same-name replacement not retained");
     Console.WriteLine("PASS settings legacy validation, exclusive staging, replacement refusal and exact repair backups");
     store.Load();
     byte[] before=File.ReadAllBytes(path);
     refuse(()=>store.Store(value,false,()=>{
       var acl=File.GetAccessControl(path);
       // Protect this fixture's existing rights without granting anyone
       // new access or modifying the parent directory.
       acl.SetAccessRuleProtection(true,true);
       File.SetAccessControl(path,acl);
     }));
     var protectedFile=File.GetAccessControl(path);
     if(!protectedFile.AreAccessRulesProtected||!before.SequenceEqual(File.ReadAllBytes(path)))
       throw new Exception("staged write ignored a concurrent ACL change");
     var access=protectedFile.GetSecurityDescriptorBinaryForm();
     store.Load();store.Store(value,false);
     if(!access.SequenceEqual(File.GetAccessControl(path).GetSecurityDescriptorBinaryForm()))
       throw new Exception("custom settings permissions changed");
     File.WriteAllBytes(path,malformed);store.Load();store.Store(value,true);
     if(store.recovery==null||!malformed.SequenceEqual(File.ReadAllBytes(store.recovery))||
        !access.SequenceEqual(File.GetAccessControl(path).GetSecurityDescriptorBinaryForm())||
        !access.SequenceEqual(File.GetAccessControl(store.recovery).GetSecurityDescriptorBinaryForm()))
       throw new Exception("repair lost original permissions or bytes");
     Console.WriteLine("PASS settings ACL race rejected, protected owner/group/DACL retained on save, repair and recovery");
     before=File.ReadAllBytes(path);
     refuse(()=>store.Store(value,false,()=>SettingsFixtureStream(path,true)));
     SettingsFixtureStream(path,false);
     store.Load();
     refuse(()=>store.Store(value,true));
     SettingsFixtureStream(path,false);
     if(!before.SequenceEqual(File.ReadAllBytes(path))||
        !access.SequenceEqual(File.GetAccessControl(path).GetSecurityDescriptorBinaryForm())||
        Directory.GetFiles(dir,"*.recovery").Length!=3||Directory.GetFiles(dir,"*.tmp").Length!=0)
       throw new Exception("settings with named stream replaced or staging leaked");
     Console.WriteLine("PASS late and pre-existing settings streams block replacement without data loss");
   }finally{
     File.Delete(path);File.Delete(path+".lock");File.Delete(moved);
     foreach(var backup in Directory.GetFiles(dir,"settings.json.*.recovery"))File.Delete(backup);
     Directory.Delete(dir);
   }
 }
}
