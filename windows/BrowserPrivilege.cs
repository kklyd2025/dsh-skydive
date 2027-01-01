using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
partial class Dive {
 // Read only TokenElevation (one DWORD). No token data is retained.
 [DllImport("advapi32.dll",SetLastError=true)] static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
 [DllImport("advapi32.dll",SetLastError=true)] static extern bool GetTokenInformation(IntPtr token,int kind,out int value,int size,out int returned);
 static bool? ElevatedProcess(int id){
   IntPtr process=OpenProcess(0x1000,false,id),token;
   if(process==IntPtr.Zero)return null;
   try{
     if(!OpenProcessToken(process,8,out token))return null;
     try{
       int value,length;
       if(!GetTokenInformation(token,20,out value,4,out length)||length!=4)return null;
       return value!=0;
     }finally{CloseHandle(token);}
   }finally{CloseHandle(process);}
 }
 sealed class BrowserAccessException:IOException {
   internal BrowserAccessException(BrowserAccess access):base(access==BrowserAccess.Elevated?
     "浏览器正以管理员权限运行，未启动。请保存工作后以普通权限重新打开浏览器。":
     "无法核对现有浏览器窗口的权限，未启动。请检查浏览器与助手是否均以普通权限运行。"){}
 }
 static string CheckedBrowserPath(){
   var path=DefaultBrowserPath();
   var access=BrowserWindowAccess(path);
   if(access!=BrowserAccess.Available)throw new BrowserAccessException(access);
   return path;
 }
 enum BrowserAccess { Available, Elevated, Unknown }
 static BrowserAccess CombineAccess(bool normal,bool higher,bool unknown){
   return normal?BrowserAccess.Available:higher?BrowserAccess.Elevated:unknown?BrowserAccess.Unknown:BrowserAccess.Available;
 }
 static BrowserAccess BrowserWindowAccess(string path){
   if(!BrowserPath(path)||ElevatedProcess(ownPid)!=false)return BrowserAccess.Available;
   bool higher=false,ordinary=false,unknown=false;
   var visited=new System.Collections.Generic.HashSet<int>();
   EnumWindows((h,data)=>{
     if(!IsWindowVisible(h))return true;
     var cls=new System.Text.StringBuilder(128);
     if(GetClassName(h,cls,128)==0)return true;
     if(!cls.ToString().StartsWith("Chrome_WidgetWin_",StringComparison.Ordinal)&&cls.ToString()!="MozillaWindowClass")return true;
     int id;
     if(GetWindowThreadProcessId(h,out id)==0||!visited.Add(id)||
        !String.Equals(ProcessImage(id),path,StringComparison.OrdinalIgnoreCase))return true;
     var level=ElevatedProcess(id);
     if(!level.HasValue)unknown=true;
     else if(level.Value)higher=true;
     else ordinary=true;
     return !ordinary;
   },IntPtr.Zero);
   return CombineAccess(ordinary,higher,unknown);
 }
}