using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

partial class Dive {
 static void ReleaseShell(object obj){
   if(obj!=null&&Marshal.IsComObject(obj))Marshal.ReleaseComObject(obj);
 }
 static string[] ExplorerFiles(IntPtr source,int process){
   return ExplorerPaths(source,process,false);
 }
 static string[] ExplorerPaths(IntPtr source,int process,bool directory){
   var cls=new StringBuilder(80);int actual;
   if(!Eligible(source)||GetWindowThreadProcessId(source,out actual)==0||actual!=process||
      GetClassName(source,cls,cls.Capacity)==0||cls.ToString()!="CabinetWClass")
     throw new Exception("请先在资源管理器中选中文件，再唤出浮条");
   object shell=null,windows=null,folder=null,items=null,match=null;
   try{
     shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true));
     windows=((dynamic)shell).Windows();
     int count=((dynamic)windows).Count;
     for(int i=0;i<count;i++){
       object candidate=null;
       try{
         candidate=((dynamic)windows).Item(i);
         if(candidate==null||(long)((dynamic)candidate).HWND!=source.ToInt64())continue;
         if(match!=null)throw new Exception("此窗口有多个标签，请将选中的文件直接拖入浮条");
         match=candidate;candidate=null;
       }catch(COMException){throw new Exception("资源管理器窗口已变化，请重试");}
       finally{ReleaseShell(candidate);}
     }
     if(match==null)throw new Exception("无法读取选区，请直接拖入文件");
     folder=((dynamic)match).Document;
     if(directory){
       object current=null,self=null;
       try{
         current=((dynamic)folder).Folder;
         self=((dynamic)current).Self;
         if(!(bool)((dynamic)self).IsFileSystem||!(bool)((dynamic)self).IsFolder||(bool)((dynamic)self).IsLink)
           throw new Exception("请先打开一个本地文件夹");
         return new[]{(string)((dynamic)self).Path};
       }finally{ReleaseShell(self);ReleaseShell(current);}
     }
     items=((dynamic)folder).SelectedItems();
     int size=((dynamic)items).Count;
     if(size<1||size>100)throw new Exception("请选中 1 至 100 个文件");
     var paths=new List<string>();
     for(int i=0;i<size;i++){
       object item=((dynamic)items).Item(i);
       try{
         if(!(bool)((dynamic)item).IsFileSystem||(bool)((dynamic)item).IsFolder||(bool)((dynamic)item).IsLink)
           throw new Exception("仅支持本地普通文件");
         paths.Add((string)((dynamic)item).Path);
       }finally{ReleaseShell(item);}
     }
     return paths.ToArray();
   }finally{
     ReleaseShell(items);ReleaseShell(folder);ReleaseShell(match);ReleaseShell(windows);ReleaseShell(shell);
   }
 }
}
