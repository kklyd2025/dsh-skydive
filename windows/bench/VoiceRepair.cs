using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

class VoiceRepair {
 const BindingFlags scope=BindingFlags.Static|BindingFlags.NonPublic;
 static int Main(string[] a){
  try{
   var t=Assembly.Load(File.ReadAllBytes(a[0])).GetType("Dive");
   var test=t.GetMethod("VoiceComplete",scope);
   var install=t.GetMethod("InstallVoice",scope);
   var dir=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"repair-"+Guid.NewGuid().ToString("N"))).FullName;
   var dest=Path.Combine(dir,"model");
   Directory.CreateDirectory(dest);
   File.WriteAllText(Path.Combine(dest,"keep.txt"),"original");
   if((bool)test.Invoke(null,new object[]{dest}))throw new Exception("incomplete accepted");
   // Archive inputs are read-only. Extract only in this test's work directory.
   foreach(var name in new[]{"cn.zip","vosk.zip"})File.Copy(Path.Combine(a[1],name),Path.Combine(dir,name));
   try{install.Invoke(null,new object[]{dir,dest,new System.Threading.CancellationToken(true)});throw new Exception("cancel ignored");}
   catch(TargetInvocationException e){if(!(e.GetBaseException() is OperationCanceledException))throw;}
   if(!File.Exists(Path.Combine(dest,"keep.txt")))throw new Exception("cancel damaged original");
   Console.WriteLine("PASS cancelled install left original intact");
   install.Invoke(null,new object[]{dir,dest,System.Threading.CancellationToken.None});
   if(!(bool)test.Invoke(null,new object[]{dest}))throw new Exception("not repaired");
   var old=Directory.GetDirectories(dir,"model.incomplete-*");
   if(old.Length!=1||File.ReadAllText(Path.Combine(old[0],"keep.txt"))!="original")throw new Exception("backup missing");
   Console.WriteLine("PASS repair, original folder preserved");
   var lib=Path.Combine(dest,"libwinpthread-1.dll");
   var bytes=File.ReadAllBytes(lib);
   File.WriteAllBytes(lib,new byte[2]);
   if((bool)test.Invoke(null,new object[]{dest}))throw new Exception("truncation accepted");
   File.WriteAllBytes(lib,bytes);
   File.WriteAllBytes(Path.Combine(dir,"vosk.zip"),new byte[2]);
   try{install.Invoke(null,new object[]{dir,dest,System.Threading.CancellationToken.None});throw new Exception("corruption accepted");}
   catch(TargetInvocationException e){if(!(e.GetBaseException() is InvalidDataException))throw;}
   if(!(bool)test.Invoke(null,new object[]{dest}))throw new Exception("damaged active model");
   Console.WriteLine("PASS truncated DLL detected, bad archive rejected, working install intact");
   Console.WriteLine(dir);
   return 0;
  }catch(Exception e){Console.WriteLine(e.GetBaseException());return 1;}
 }
}
