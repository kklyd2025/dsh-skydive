using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

partial class Dive {
 // Classic Notepad is a native multiline Edit, often exposed as a UIA Pane.
 // Never use this path for browser controls, other editors or password fields.
 sealed class ClassicNote {
   [DllImport("user32.dll",CharSet=CharSet.Unicode)]
   static extern IntPtr FindWindowEx(IntPtr parent,IntPtr previous,string type,string title);
   [DllImport("user32.dll",EntryPoint="SendMessageTimeoutW",ExactSpelling=true,CharSet=CharSet.Unicode)]
   static extern IntPtr Query(IntPtr h,uint msg,IntPtr wp,[Out]StringBuilder text,uint flags,uint timeout,out UIntPtr result);
   [DllImport("user32.dll",EntryPoint="SendMessageTimeoutW",ExactSpelling=true,CharSet=CharSet.Unicode)]
   static extern IntPtr Replace(IntPtr h,uint msg,IntPtr wp,string text,uint flags,uint timeout,out UIntPtr result);

   [DllImport("user32.dll",EntryPoint="SendMessageTimeoutW",ExactSpelling=true)]
   static extern IntPtr Native(IntPtr h,uint msg,IntPtr wp,IntPtr lp,uint flags,uint timeout,out UIntPtr result);
   internal static bool BodyLabel(string label){
     return label==""||label=="正文"||label=="编辑区"||label=="文本编辑器";
   }
   public Shared window;
   public IntPtr edit;
   public int[] Id {get{return new[]{-1,window.process,window.handle.ToInt32(),edit.ToInt32()};}}
   public Item Field {get{return new Item{name="正文",kind="Edit",rect=Bounds(edit)};}}
   static bool ClassIs(IntPtr h,string expected){
     var name=new StringBuilder(64);
     return GetClassName(h,name,name.Capacity)>0&&name.ToString()==expected;
   }
   public static bool MatchesFile(IntPtr handle,string name,string label){
     int dash=name.LastIndexOf(" - ",StringComparison.Ordinal);
     if(dash<1)return false;
     var file=Normal(name.Substring(0,dash).TrimStart('*'));
     if(!file.Equals(label,StringComparison.OrdinalIgnoreCase)&&
       !file.Equals(label+".txt",StringComparison.OrdinalIgnoreCase)&&
       !Normal(name.TrimStart('*')).Equals(label,StringComparison.OrdinalIgnoreCase))return false;
     return ClassIs(handle,"Notepad");
   }
   public void RefreshTitle(Shared destination){
     Check();
     if(ValidWindow(destination))return;
     var title=new StringBuilder(512);
     if(GetWindowText(destination.handle,title,title.Capacity)>0&&title.ToString()=="*"+destination.name)
       destination.name=title.ToString();
   }
   public static ClassicNote Open(Shared w){
     if(!ClassIs(w.handle,"Notepad"))return null;
     var child=FindWindowEx(w.handle,IntPtr.Zero,"Edit",null);
     if(child==IntPtr.Zero)return null;
     using(var process=Process.GetProcessById(w.process)){
       var path=process.MainModule.FileName;
       if(!String.Equals(path,Path.Combine(Environment.SystemDirectory,"notepad.exe"),StringComparison.OrdinalIgnoreCase)&&
          !String.Equals(path,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"notepad.exe"),StringComparison.OrdinalIgnoreCase))
         throw new Exception("无法核对记事本程序");
     }
     if(FindWindowEx(w.handle,child,"Edit",null)!=IntPtr.Zero)throw new Exception("记事本有多个编辑区");
     var note=new ClassicNote{window=w,edit=child};
     note.Check();return note;
   }
   public void Check(){
     int style=GetWindowLong(edit,-16);
     if(!SameClient(edit,window.handle,window.process)||!ClassIs(edit,"Edit")||
       !ClassIs(window.handle,"Notepad")||!IsWindowEnabled(window.handle)||(style&0x824)!=4)
       throw new Exception("记事本正文不可用或不可编辑");
   }
   public uint Signal(uint message,int a=0,int b=0){
     Check();UIntPtr result;
     if(Native(edit,message,new IntPtr(a),new IntPtr(b),0x23,650,out result)==IntPtr.Zero)
       throw new Exception("记事本响应超时");
     return unchecked((uint)result.ToUInt64());
   }
   public string Read(int limit){
     uint length=Signal(0x000e);
     if(length>limit)throw new Exception("记事本内容过长，请缩小文档范围");
     var data=new StringBuilder((int)length+2);UIntPtr count;
     if(Query(edit,0x000d,new IntPtr(data.Capacity),data,0x23,650,out count)==IntPtr.Zero||
        count.ToUInt64()!=length||data.Length!=length||Signal(0x000e)!=length)
       throw new Exception("记事本正文已变化");
     return data.ToString();
   }
   public string SelectedText(){
     uint span=Signal(0x00b0);
     int start=(int)(span&65535),end=(int)(span>>16);
     if(span==uint.MaxValue||end<=start||end-start>4096)throw new Exception("请在记事本中选择 1 至 4096 字");
     string text=Read(65534);
     if(end>text.Length||span!=Signal(0x00b0))throw new Exception("记事本选区有变化");
     string part=text.Substring(start,end-start);
     if(String.IsNullOrWhiteSpace(part))throw new Exception("请选择非空文字");
     return part;
   }
   public void Write(SelectionPlan plan,Func<bool> valid){
     if(plan.dispatched||!valid()||!ValidWindow(window)||Read(4096)!=plan.old||plan.output.IndexOf('\0')>=0)
       throw new Exception("记事本内容或目标已变化");
     bool span=plan.edit!=null&&plan.matches==1;
     int start=span?plan.offset:plan.append?plan.old.Length:0;
     int end=span?start+plan.length:plan.old.Length;
     string insert=span?plan.text:plan.output.Substring(start);
     if(Bounds(edit)!=plan.field.rect||!valid())throw new OperationCanceledException();
     // A user selection is evidence, never recreate it after a change.
     if(plan.edit==null||!plan.edit.Selection)Signal(0x00b1,start,end);
     if(!valid()||!ValidWindow(window)||Read(4096)!=plan.old||Signal(0x00b0)!=((uint)end<<16|(uint)start)||
        Bounds(edit)!=plan.field.rect||!valid())
       throw new Exception("目标已变化，已停止写入");
     UIntPtr result;
     plan.dispatched=true;
     if(Replace(edit,0x00c2,new IntPtr(1),insert,0x23,900,out result)==IntPtr.Zero)
       throw new Exception("记事本未及时响应，请核对正文，避免重复写入");
   }
 }
}
