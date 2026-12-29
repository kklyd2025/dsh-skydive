using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;

partial class Dive {
 sealed class WordCopy {
   internal static bool Intent(string text){
     return !String.IsNullOrEmpty(text)&&Regex.IsMatch(text,@"保留|带上|保持|富文本")&&
       Regex.IsMatch(text,@"格式|样式|链接|加粗|富文本")&&Regex.IsMatch(text,@"选中|选择|选取|选定|选的|这段|这些|这句话");
   }
   internal static string Command(string text){
     const string format=@"(?:保留(?:原有|原来|原)?(?:的)?(?:格式|样式|链接和加粗|加粗和链接|加粗|链接|富文本格式|富文本)|带上格式|保持原格式)";
     string raw=text.Trim().TrimEnd('。','！');
     string plain=Regex.Replace(raw,@"[，,]?\s*"+format+@"\z","");
     if(plain==raw)plain=Regex.Replace(raw,format+@"[，,]?(?=复制到|粘贴到|追加到|写入)","");
     var match=TransferSource(plain);
     if(raw==plain||!match.Success||Intent(plain)||Regex.IsMatch(raw,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|不要|别再|取消|不对|改成|停止|暂停|然后|接着|之后|提交|保存|发送|删除|覆盖|替换|点击|打开|关闭|并且")||
        SensitiveField(raw)||ClauseBreaks(plain,true).Any()||
        !Regex.IsMatch(match.Groups["tail"].Value,@"\A(?:复制到|粘贴到|追加到|写入)"))
       throw new FormatException("请说“把选中的文字追加到「目标窗口」，保留格式”，仅支持两份已打开的 Word 文档");
     return Regex.Replace(plain,@"(?<=[」”』’""])里\z","");
   }
   internal sealed class State {
     internal readonly IntPtr pane;
     internal readonly Rect area;
     internal readonly string document;
     internal readonly WordFragment fragment;
     internal readonly int start,end;
     internal State(IntPtr handle,Rect rect,string name,int first,int last,WordFragment data){
       pane=handle;area=rect;document=name;start=first;end=last;fragment=data;
     }
     internal bool Bound(State other){
       return other!=null&&pane==other.pane&&area==other.area&&document==other.document;
     }
     internal bool Same(State other){
       return Bound(other)&&start==other.start&&end==other.end&&fragment.Same(other.fragment);
     }
     internal Item Item{get{return new Item{kind="Document",name="Word 正文",rect=area};}}
     internal int[] Id{get{return new[]{unchecked((int)pane.ToInt64()),(int)(pane.ToInt64()>>32)};}}
   }
   readonly State source,destination;
   readonly WordFragment expected;
   readonly string package;
   internal string Description{get{return source.fragment.Description;}}
   WordCopy(State from,State to){
     if(String.Equals(from.document,to.document,StringComparison.OrdinalIgnoreCase)||from.pane==to.pane||
        !ReviewableSelection(from.fragment.Text)||from.fragment.Text.Contains("\r")||to.fragment.Text.Length>4096)
       throw new InvalidDataException("请选择另一份短文档，并选中一段正文，不含段落末尾标记");
     source=from;destination=to;
     package=source.fragment.Package();
     expected=destination.fragment.Append(source.fragment);
   }
   internal static SelectionPlan Plan(Shared from,Shared to,string label,State origin,State dest){
     return new SelectionPlan{from=from,to=to,label=label,append=true,rich=new WordCopy(origin,dest),
       source=origin.Item,sourceId=origin.Id,field=dest.Item,fieldId=dest.Id,text=origin.fragment.Text,old=dest.fragment.Text};
   }
   internal bool Same(WordCopy fresh){
     return fresh!=null&&source.Same(fresh.source)&&destination.Same(fresh.destination);
   }
   // The receiving document is never opened, saved or activated here.
   // Bind to an existing Word pane, not the global ActiveDocument.
   [DllImport("oleacc.dll")]
   static extern int AccessibleObjectFromWindow(IntPtr pane,uint objectId,ref Guid iid,
     [MarshalAs(UnmanagedType.IDispatch)]out object result);
   sealed class Pane:IDisposable {
     readonly Shared owner;
     readonly IntPtr handle;
     object window,document;
     static bool Class(IntPtr h,string expected){
       var name=new StringBuilder(64);
       return GetClassName(h,name,64)>0&&name.ToString()==expected;
     }
     internal Pane(Shared w){
       owner=w;
       if(!ValidWindow(w)||!Class(w.handle,"OpusApp"))throw new InvalidOperationException();
       using(var process=Process.GetProcessById(w.process))
         if(!String.Equals(process.ProcessName,"WINWORD",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException();
       IntPtr found=IntPtr.Zero;int hits=0;
       EnumChildWindows(w.handle,(h,data)=>{
         if(SameClient(h,w.handle,w.process)&&Class(h,"_WwG")){found=h;hits++;}
         return hits<2;
       },IntPtr.Zero);
       if(hits!=1)throw new InvalidOperationException();
       handle=found;
       try{
         var iid=new Guid("00020400-0000-0000-C000-000000000046");
         if(AccessibleObjectFromWindow(handle,0xfffffff0,ref iid,out window)!=0||window==null)throw new InvalidOperationException();
         document=((dynamic)window).Document;
         Check();
       }catch{Dispose();throw;}
     }
     void Check(){
       if(!SameClient(handle,owner.handle,owner.process)||!ValidWindow(owner)||
          (uint)(int)((dynamic)window).Hwnd!=unchecked((uint)owner.handle.ToInt64())||
          (int)((dynamic)document).ProtectionType!=-1||(bool)((dynamic)document).TrackRevisions)
         throw new InvalidOperationException();
     }
     internal State Read(bool selected){
       Check();
       object selection=null,range=null;
       try{
         if(selected){
           selection=((dynamic)window).Selection;
           if((int)((dynamic)selection).Type!=2)throw new InvalidOperationException();
           range=((dynamic)selection).Range;
         }else{
           if((bool)((dynamic)document).ReadOnly)throw new InvalidOperationException();
           range=((dynamic)document).Content;
         }
         int first=(int)((dynamic)range).Start,last=(int)((dynamic)range).End;
         if(first<0||last<=first||last-first>16384||(int)((dynamic)range).StoryType!=1)throw new InvalidOperationException();
         string text=(string)((dynamic)range).Text;
         if(!selected){
           if(first!=0||!text.EndsWith("\r",StringComparison.Ordinal))throw new InvalidOperationException();
           text=text.Substring(0,text.Length-1);
         }
         var fragment=WordFragment.Read((string)((dynamic)range).WordOpenXML,text);
         var state=new State(handle,Bounds(handle),(string)((dynamic)document).FullName,first,last,fragment);
         Check();return state;
       }finally{ReleaseShell(range);ReleaseShell(selection);}
     }
     internal void Append(State before,string xml,Func<bool> valid,Action sent){
       object range=null;
       try{
         range=((dynamic)document).Range(before.end-1,before.end-1);
         if(!before.Same(Read(false))||!valid()||(int)((dynamic)range).Start!=before.end-1||
            (int)((dynamic)range).End!=before.end-1)throw new OperationCanceledException();
         sent();
         ((dynamic)range).InsertXML(xml);
       }finally{ReleaseShell(range);}
     }
     public void Dispose(){
       ReleaseShell(document);document=null;ReleaseShell(window);window=null;
     }
   }
   internal static SelectionPlan Read(Shared from,Shared to,string label){
     try{
       using(var inputPane=new Pane(from))
       using(var outputPane=new Pane(to))
         return Plan(from,to,label,inputPane.Read(true),outputPane.Read(false));
     }catch(InvalidDataException){throw;}
     catch(Exception){throw new InvalidOperationException("请在两个普通 Word 窗口之间追加，选中一段正文并关闭修订，未按纯文本写入");}
   }
   internal bool Apply(SelectionPlan plan,Func<bool> valid,Func<State> readSource,Func<State> readTarget,
                       Action<State,string,Func<bool>,Action> append){
     if(plan.rich!=this||!plan.append||plan.newLine||plan.output!=expected.Text||plan.dispatched||!valid()||
        !destination.Same(readTarget())||!source.Same(readSource())||!valid())throw new OperationCanceledException();
     try{
       // Destination inspection may block while the source selection changes.
       append(destination,package,()=>valid()&&source.Same(readSource())&&valid(),()=>{
         if(plan.dispatched||!valid())throw new OperationCanceledException();
         plan.dispatched=true;
       });
     }catch{if(!plan.dispatched)throw;}
     if(!plan.dispatched||!valid())return false;
     var result=readTarget();
     // A hyperlink can add hidden field positions, so the visible string
     // length is not a Word Range delta. A real append must still extend
     // the same main story from its original beginning.
     return destination.Bound(result)&&result.start==destination.start&&result.end>destination.end&&
       expected.Same(result.fragment)&&valid();
   }
   internal bool Commit(SelectionPlan plan,Func<bool> valid){
     using(var inputPane=new Pane(plan.from))
     using(var outputPane=new Pane(plan.to))
       return Apply(plan,valid,()=>inputPane.Read(true),()=>outputPane.Read(false),outputPane.Append);
   }
 }
}
