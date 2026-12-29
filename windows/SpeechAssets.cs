using System;
using System.IO;
using System.Runtime.InteropServices;

static class SpeechAssets {
 // A Plus binary never follows a stale legacy speech runtime path.
 static readonly bool PlusBuild=
#if SKYDIVE_PLUS
   true;
#else
   false;
#endif
 public static readonly string Root=Locate();
 public static readonly string Output=OutputPath();
 static string OutputPath(){
   if(Portable)return Path.GetDirectoryName(Root);
   var bin=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
   if(!File.Exists(Path.Combine(bin.FullName,"speech-root.txt")))return bin.FullName;
   return Path.Combine(Root,"test-output",bin.Name);
 }
 public static void ConfigureTemp(){
   var temp=Directory.CreateDirectory(Path.Combine(Portable?Output:Root,".scratch","native")).FullName;
   foreach(string key in new[]{"TEMP","TMP","TMPDIR"})Environment.SetEnvironmentVariable(key,temp);
   Directory.CreateDirectory(Output);
 }
 static string Locate(){
   var baseDir=AppDomain.CurrentDomain.BaseDirectory;
   var file=Path.Combine(baseDir,"speech-root.txt");
   if(!PlusBuild&&File.Exists(file))return File.ReadAllText(file).Trim();
   if(PlusBuild||File.Exists(Path.Combine(baseDir,"voice-on-demand")))return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DSH-Skydive-Plus","vosk-cn-022");
   return baseDir;
 }
 public static bool Portable{get{return PlusBuild||File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"voice-on-demand"))&&!File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"speech-root.txt"));}}
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern IntPtr LoadLibraryEx(string name,IntPtr reserved,uint flags);
 public static void Load(string name){
   string path=Path.Combine(Root,name);
   // Resolve dependencies from the model directory and Windows, never the working directory.
   if(!File.Exists(path)||LoadLibraryEx(path,IntPtr.Zero,0x100|0x800)==IntPtr.Zero)
     throw new InvalidOperationException("离线语音组件不可用，请检查 "+path);
 }
}
