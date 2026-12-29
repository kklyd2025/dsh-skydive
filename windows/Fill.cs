using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using A=System.Windows.Automation.AutomationElement;

partial class Dive {
 // Local to a single reply. Do not serialize the previous value into model
 // context, diagnostics, or the visible confirmation message.
 internal sealed class FillPreview {
   public IntPtr window;
   public int process;
   public Rect area,box,field;
   public int[] runtime;
   public string name,old,output;
   public bool byPoint;
   readonly int edits=inputChanges,request=requestGeneration;
   readonly bool scope=pinned;
   readonly LaunchAudio audio=new LaunchAudio();
   internal readonly int started=Environment.TickCount;
   readonly DateTime until=DateTime.UtcNow.AddSeconds(60);
   int consumed;
   internal bool Current(int? now=null){
     return System.Threading.Volatile.Read(ref consumed)==0&&Live(now);
   }
   internal bool Live(int? now=null){
     return edits==inputChanges&&request==requestGeneration&&
       scope==pinned&&audio.Current()&&SelectionPlan.ReviewLive(started,now??Environment.TickCount,until,DateTime.UtcNow);
   }
   // Reserve the provider call exactly once. Closing a pending approval
   // and dispatching race on the same word. No-op reads have no receipt.
   internal bool Take(bool writing){
     return Current()&&System.Threading.Interlocked.CompareExchange(ref consumed,writing?1:2,0)==0;
   }
   internal bool CloseWrite(){
     return System.Threading.Interlocked.CompareExchange(ref consumed,2,0)==1;
   }
   internal FillPreview Snapshot(){
     var copy=(FillPreview)MemberwiseClone();
     copy.runtime=runtime==null?null:(int[])runtime.Clone();
     return copy;
   }
   public bool Matches(FillPreview other){
     return SameField(other)&&old==other.old&&output==other.output;
   }
   internal bool SameField(FillPreview other){
     return other!=null&&window==other.window&&process==other.process&&area==other.area&&
       byPoint==other.byPoint&&box==other.box&&field==other.field&&name==other.name&&SameTransferId(runtime,other.runtime);
   }
 }
 static bool ApproveFill(Reply reply,bool manual,bool shown){
   var p=reply.previewFill;
   if(!manual||!shown||p==null||!p.Current()||p.window!=target||p.process!=pid||view==null||view.area!=p.area)return false;
   if(reply.editMode==null)return p.output==reply.text;
   try{return p.output==MergeEdit(reply.editMode,p.old,reply.text);}catch(Exception){return false;}
 }
 static bool InWindow(A element,IntPtr window){
   for(int depth=0;depth<60&&element!=null;depth++){
     if(element.Current.NativeWindowHandle==window.ToInt32())return true;
     element=TreeWalker.RawViewWalker.GetParent(element);
   }
   return false;
 }
 static A EditAt(POINT p,IntPtr window){
   if(GetAncestor(WindowFromPoint(p),2)!=window)return null;
   return A.FromPoint(new Point(p.x,p.y));
 }
 static FillPreview ReadFill(Item x,IntPtr window,int process,Rect area,string output,
     Action<ValuePattern,Item> writer=null,Func<POINT,IntPtr,A> locate=null,FillPreview expected=null,NativeEditEcho echo=null){
   if(window==IntPtr.Zero||output==null||Bounds(window)!=area)return null;
   bool byPoint=x.element==null;
   var at=DragPoint(x.rect);
   var edit=x;
   if(byPoint){
     var hit=(locate??EditAt)(at,window);
     if(hit==null)return null;
     var info=hit.Current;
     if(!info.BoundingRectangle.Contains(at.x,at.y))return null;
     edit=new Item{element=hit,kind="Edit",name=echo==null?info.Name??"":echo.before,rect=info.BoundingRectangle};
   }
   object provider;
   if(edit.kind!="Edit"||!PlainField(edit,process,echo)||!InWindow(edit.element,window)||
      !edit.element.TryGetCurrentPattern(ValuePattern.Pattern,out provider))return null;
   var field=(ValuePattern)provider;
   var id=edit.element.GetRuntimeId();
   if(field.Current.IsReadOnly||id==null||id.Length==0)return null;
   var result=new FillPreview{window=window,process=process,area=area,box=x.rect,field=edit.rect,runtime=(int[])id.Clone(),
     name=edit.originalName??edit.name,output=output,byPoint=byPoint};
   if(expected!=null&&!expected.SameField(result))return null;
   result.old=field.Current.Value;
   if(result.old==null||!PlainField(edit,process,echo)||!SameTransferId(id,edit.element.GetRuntimeId())||
      !InWindow(edit.element,window)||Bounds(window)!=area)return null;
   if(writer!=null)writer(field,edit);
   return result;
 }
 static bool CommitFill(Item item,FillPreview approved,string output,Func<bool> current,Func<POINT,IntPtr,A> locate=null,Func<bool> landing=null){
   if(approved==null||!approved.Current()||!current())throw new OperationCanceledException();
   ValuePattern writer=null;
   Item resolved=null;
   Action<ValuePattern,Item> bind=(w,x)=>{writer=w;resolved=x;};
   var fresh=ReadFill(item,approved.window,approved.process,approved.area,output,bind,locate,approved);
   if(!approved.Matches(fresh))throw new Exception("输入框或原值已变化，未写入，请重新确认");
   if(landing!=null){
     if(!landing()||!approved.Current())throw new OperationCanceledException();
     // Dispatcher access can block while the editor changes under us.
     fresh=ReadFill(item,approved.window,approved.process,approved.area,output,bind,locate,approved);
     if(!approved.Matches(fresh)||!landing()||writer.Current.IsReadOnly||writer.Current.Value!=approved.old)
       throw new Exception("核对光标时输入框或原值已变化，未写入");
   }
   var echo=NativeEditEcho.Capture(resolved,approved.window,approved.process,approved.old,output);
   if(!current())throw new OperationCanceledException();
   if(!WritableOriginal(resolved,approved.window,approved.process,approved.runtime,writer,approved.old))
     throw new Exception("输入框或原值已变化，未写入，请重新确认");
   if(!current()||!approved.Take(approved.old!=output))throw new OperationCanceledException();
   if(approved.old!=output)writer.SetValue(output);
   if(!VerifyWrittenValue(approved.old,output,()=>{
     var actual=ReadFill(item,approved.window,approved.process,approved.area,output,null,locate,approved,echo);
     return approved.SameField(actual)?actual.old:null;
   },()=>current()&&approved.Live()&&(landing==null||landing())&&current()))
     throw new Exception("未能确认填写结果，请核对目标");
   return true;
 }
 static System.Threading.Tasks.Task<bool> FillConfirmed(Reply a,Item x,int token,Func<bool> landing){
   var window=target;var process=pid;var area=view.area;var stamp=baseline;
   var plan=a.previewFill;
   if(plan==null||plan.window!=window||plan.process!=process||plan.area!=area)
     throw new Exception("填写目标已变化，请重新确认");
   return WriteField(window,token,confirmingWrite,current=>{
     Func<bool> valid=()=>current()&&target==window&&pid==process&&GetForegroundWindow()==window&&
       Bounds(window)==area&&LastInput()==stamp&&!MousePressed()&&
       (!plan.byPoint||Inside(DragPoint(plan.box))&&!new[]{16,17,18,91,92}.Any(k=>GetAsyncKeyState(k)<0))&&current();
     return CommitFill(x,plan,plan.output,valid,landing:landing);
   });
 }
}
