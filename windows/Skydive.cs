using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using A=System.Windows.Automation.AutomationElement;

partial class Dive {
 [DllImport("user32")] static extern bool RegisterHotKey(IntPtr h,int id,uint mods,uint key);
 [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32")] static extern void keybd_event(byte key,byte scan,uint flags,UIntPtr extra);
 [DllImport("user32")] static extern bool IsIconic(IntPtr h);
 [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32")] static extern IntPtr WindowFromPoint(POINT p);
 [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr h,uint flag);
 [DllImport("user32")] static extern bool SetProcessDPIAware();
 struct POINT {public int x,y;}
 static Window bar;
 static TextBlock status;
 static TextBox input;
 static Button send,choose;
 static IntPtr target;
 static volatile int seq;
 static int pid;
 static string task,last="";
 static bool busy;
 static List<string> steps=new List<string>();
 
 static JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=32000000};
 static Button Btn(string n){return (Button)bar.FindName(n);}
 static void Show(){ResetDismissal();RememberApp();PlaceBar();bar.WindowState=WindowState.Normal;bar.Show();bar.Activate();Appear();
   if(!busy&&input.Text.Length==0&&!resultVisible&&HotWarning()!=""){status.Text=HotWarning();resultVisible=true;SyncDisplay();}
   FirstGuide();
   Say(new{visible=bar.IsVisible});}
 static void Say(object data){Console.WriteLine(json.Serialize(data));Console.Out.Flush();}
 static void End(string s){
   paused=false;windowNumbers=null;waitingFocus=null;focusTail=null;
   if(batch!=null&&batch.next>0&&batch.next<batch.plans.Count)
     s+=" · 已核对 "+batch.next+" / "+batch.plans.Count+" 处，已写入的内容会保留";
   seq++;busy=false;pending=null;transfer=null;selection=null;batch=null;afterTransfer=false;layout=null;resultVisible=!String.IsNullOrWhiteSpace(s)&&s!="已停止";
   Panel("controls",false);Panel("stop",false);status.Text=s;ClearMarkers();
   Say(new{cancel=true});
 }
 static void Stop(bool interrupt=true,bool keepReference=false){
   if(interrupt&&listener!=null)listener.Interrupt();
   if(!keepReference)indicated=null;
   CancelSpeech();End("已停止");Silence();}
 static void HideBar(){
   CloseGuide(false);
   ResetDismissal();
   if(!bar.IsVisible)return;
   bar.Hide();Say(new{visible=false});
   Stop();previousTip=null;Mute();Panel("options",false);ResizePill(240);
 }
 static void Toggle(){if(bar.IsVisible&&!dismissing)DismissBar();else Show();}
 class Shared {
   public IntPtr handle;
   public string name;
   public int process;
 }
 static List<Shared> shared=new List<Shared>();
 static void Select(Shared w){
   CancelSpeech();target=w.handle;pid=w.process;
   choose.Content=w.name.Substring(0,Math.Min(12,w.name.Length))+" ▾";
   choose.ToolTip=w.name;ClearMarkers();
 }
 static void Pick(){
   if(busy)Stop();
   var menu=new ContextMenu();
   var auto=new MenuItem{Header="自动跟随当前应用",IsChecked=!pinned};
   auto.Click+=delegate{Unpin();};menu.Items.Add(auto);
   menu.Items.Add(new Separator());
   foreach(A a in A.RootElement.FindAll(TreeScope.Children,System.Windows.Automation.Condition.TrueCondition)){
     try{
       var c=a.Current;var handle=new IntPtr(c.NativeWindowHandle);
       if(c.ProcessId==System.Diagnostics.Process.GetCurrentProcess().Id||!IsWindowVisible(handle)||IsIconic(handle)||String.IsNullOrWhiteSpace(c.Name))continue;
       var name=c.Name;var process=c.ProcessId;
       var w=pinned?shared.Find(i=>i.handle==handle&&i.process==process):null;
       var m=new MenuItem{Header=name.Substring(0,Math.Min(name.Length,55)).Replace("_","__"),IsChecked=w!=null};
       m.Click+=delegate{
         if(!pinned){shared.Clear();last="";pinned=true;}
         if(w==null){w=new Shared{handle=handle,process=process,name=name};shared.Add(w);}
         Select(w);status.Text="已共享 "+shared.Count+" 个窗口 · "+Scope();input.Focus();
       };
       menu.Items.Add(m);
     }catch(ElementNotAvailableException){}
   }
   var reset=new MenuItem{Header="取消全部共享并清空对话"};
   reset.Click+=delegate{Reset();};
   menu.Items.Add(new Separator());menu.Items.Add(reset);
   menu.PlacementTarget=choose;menu.IsOpen=true;
 }
 class Item {
   public A element;
   internal string originalName;
   public string name,kind;
   public int id;
   public Rect rect;
 }
 static List<Item> Scan(IntPtr hwnd,int process,bool includeDocuments=false,bool speechPreview=false){
   var root=A.FromHandle(hwnd);
   if(root.Current.ProcessId!=process||IsIconic(hwnd))throw new Exception("请重新选择可见窗口");
   var result=new List<Item>();
   var walk=TreeWalker.ControlViewWalker;
   // Fetch display properties in one provider call per preview item. Actions
   // always re-read Current, and password/edit subtrees remain excluded.
   var cache=new CacheRequest();
   if(speechPreview){
     cache.Add(A.IsPasswordProperty);cache.Add(A.ControlTypeProperty);
     cache.Add(A.BoundingRectangleProperty);cache.Add(A.IsOffscreenProperty);
     cache.Add(A.NameProperty);cache.Add(A.IsScrollPatternAvailableProperty);
   }
   var queue=new Queue<A>(); queue.Enqueue(root);
   int seen=0;
   while(queue.Count>0&&seen<650&&result.Count<180){
     var parent=queue.Dequeue();
     try{
       for(var a=speechPreview?walk.GetFirstChild(parent,cache):walk.GetFirstChild(parent);a!=null&&seen++<650&&result.Count<180;a=speechPreview?walk.GetNextSibling(a,cache):walk.GetNextSibling(a)){
         var c=speechPreview?a.Cached:a.Current;
         if(c.IsPassword)continue;
         var type=c.ControlType;
         if(type!=ControlType.Edit)queue.Enqueue(a);
         
         var r=c.BoundingRectangle;
         if(c.IsOffscreen||r.IsEmpty||r.Width<2||r.Height<2)continue;
         var n=c.Name??"";
         if(n.Length==0&&type!=ControlType.Edit&&!(includeDocuments&&type==ControlType.Document)){
           if((type!=ControlType.List&&type!=ControlType.Document&&type!=ControlType.Pane&&type!=ControlType.DataGrid)||!(bool)(speechPreview?a.GetCachedPropertyValue(A.IsScrollPatternAvailableProperty):a.GetCurrentPropertyValue(A.IsScrollPatternAvailableProperty)))continue;
         }
         result.Add(new Item{element=a,id=result.Count,originalName=n,name=n.Substring(0,Math.Min(n.Length,90)),kind=type.ProgrammaticName.Substring(12),rect=r});
       }
     }catch(ElementNotAvailableException){}
   }
   return result;
 }

}
