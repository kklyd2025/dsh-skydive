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
 static volatile bool busy;
 static List<string> steps=new List<string>();
 
 static JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=32000000};
 static Button Btn(string n){return (Button)bar.FindName(n);}
 static void Show(bool takeFocus=true){
   ResetDismissal();RememberApp();PlaceBar();
   bar.ShowActivated=takeFocus;bar.WindowState=WindowState.Normal;bar.Show();
   if(takeFocus){
     bar.Activate();
     // Restore keyboard focus once layout/activation has settled, only
     // when the user has not moved to another window or another control.
     bar.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,new Action(()=>{
       if(bar.IsActive&&bar.IsVisible&&!busy&&!dismissing&&!Shown("options")&&
           (System.Windows.Input.Keyboard.FocusedElement==null||System.Windows.Input.Keyboard.FocusedElement==bar))
         input.Focus();
       HandoffTrace.Mark(input.IsKeyboardFocusWithin?"editor-focused":"editor-unfocused");
     }));
   }
   Appear(takeFocus);
   string warning=(preferences==null?"":preferences.warning)+HotWarning();
   if(!busy&&input.Text.Length==0&&!resultVisible&&warning!=""){status.Text=warning;resultVisible=true;SyncDisplay();}
   if(takeFocus)FirstGuide();
   ReportVisibility();}
 sealed class BarReceipt {
   long pending;
   bool expected;
   internal void Expect(long number,bool visible){
     pending=number;expected=visible;
   }
   internal long Take(bool visible){
     if(pending<=0||expected!=visible)return 0;
     long result=pending;pending=0;return result;
   }
 }
 static readonly BarReceipt barReceipt=new BarReceipt();
 static void ReportVisibility(){
   bool visible=bar.IsVisible;
   long barRequest=barReceipt.Take(visible);
   if(barRequest>0)Say(new{visible,barRequest});
   else Say(new{visible});
 }
 static void Say(object data){
   var channel=hostChannel;
   if(channel!=null){if(!channel.Closed)channel.Send(json.Serialize(data));return;}
   Console.WriteLine(json.Serialize(data));Console.Out.Flush();
 }
 static string interruptedResult;
 static int interruptedAt;
 static bool NeedsResultCheck(){
   return !busy&&resultVisible&&interruptedAt==seq&&interruptedResult!=null&&status.Text==interruptedResult;
 }
 static void End(string s,bool verifyResult=false){
   HandoffTrace.Mark(s=="已停止"?"stop":verifyResult?"verify-result":waitingLaunch!=null?"review-ended":"task-ended");
   agentTask=null;waitingDetail=answeringDetail=null;
   bool stopping=s=="已停止";
   if(stopping)ExecutionTrail.Reset();
   bool fillSent=waitingPreview!=null&&waitingPreview.CloseWrite();
   if(fillSent)verifyResult=true;
   if(stopping&&fileOrder!=null&&fileOrder.writing){s=fileOrder.Progress();verifyResult=true;}
   fileOrder=null;fileUndo=null;
   // A second stop while the same dispatched result is still on screen
   // has no new host work to cancel. Keep local stop cleanup active.
   bool repeatedStop=stopping&&NeedsResultCheck();
   if(repeatedStop)s=interruptedResult;
   if(s=="已停止"&&LaunchPending())s="启动请求可能已发出，已停止后续操作，请核对窗口";
   if(windowTrail!=null&&windowTrail.Owns(indicated))indicated=null;
   windowTrail=null;routeFocus=null;
   ForgetHeard();
   if(transfer!=null&&transfer.dispatched){
     // OLE may return or throw after the receiver took the request.
     // A rejected PostMessage, in contrast, did not transfer ownership.
     if(transfer.ole)verifyResult=true;
     if(s=="已停止")s="投放请求已发出，已停止后续操作，请核对目标应用";
   }
   // A provider can fail after the dispatch callback but before readback.
   // Keep its specific diagnostic through a later stop or rejected utterance.
   if(InterruptNavigation()){
     verifyResult=true;
     if(s=="已停止"||String.IsNullOrWhiteSpace(s))s="已停止后续操作 · 控件操作可能已发出，请核对窗口";
   }
   if(InterruptDrag()){
     // The worker may already have returned a specific release error.
     // Keep that diagnostic until the user can verify the target.
     verifyResult=true;
     if(s=="已停止"||String.IsNullOrWhiteSpace(s))s="拖动已中断，请核对应用中的落点";
   }
   CancelModelDeadline();
   requestedWindows=null;
   // An onset can pause the request before the decoder recognizes "停止".
   // Only suppress the second abort if nothing has run since that pause.
   bool notify=!repeatedStop&&(!paused||cancelledOnPause!=seq);
   cancelledOnPause=null;
   if(s=="已停止"&&CheckingWrite&&(waitingPreview==null||fillSent))
     s="已停止后续操作 · 填写可能已发出，请核对目标";
   if(s=="已停止"&&draft!=null&&draft.writing)s="已停止后续操作 · 填写可能已发出，请核对目标";
   if(draft!=null&&draft.rows!=null&&draft.rows.Done>0&&
      (draft.rows.Done<draft.rows.Count||draft.query.letter&&!s.StartsWith(draft.rows.Progress,StringComparison.Ordinal))){
     s=draft.rows.Progress+"。未自动撤销之前的填写。\n"+s;
     verifyResult=true;
   }
   reviewingDraft=null;draft=null;recentAnswer=requestedAnswer=null;
   foundFiles=requestedFiles=null;
   fileWindows=null;fileHandoff=null;
   reviewingSearch=null;reviewingApp=null;
   if(s=="已停止"&&reviewing!=null)s="已停止后续操作 · 刚才的操作可能已发出，请核对结果";
   reviewing=null;activations.Clear();
   waitingPreview=null;waitingFill=null;
   paused=false;windowNumbers=null;waitingFocus=null;focusTail=null;focusWait=null;
   publicRead=null;waitingLaunch=null;reviewedSearchWindow=launchPage=browserPage=null;launchQuestion=null;activeLookup=null;applicationRequest=null;
   modelView=pausedView=null;pageChange=null;refreshReview=null;reloads=0;
   if(batch!=null&&batch.next>0&&(batch.next<batch.plans.Count||verifyResult||stopping||
       afterTransfer&&leg<route.Length)){
     string progress=batch.Progress();
     if(progress!=null){
       s=String.IsNullOrEmpty(s)?progress:s+" · "+progress;
       verifyResult=true;
     }
   }
   seq++;busy=false;pending=null;transfer=null;selection=null;batch=null;afterTransfer=false;layout=null;resultVisible=!String.IsNullOrWhiteSpace(s)&&s!="已停止";
   interruptedResult=verifyResult||stopping&&resultVisible?s:null;
   interruptedAt=seq;
   CancelDropRead();
   if(notify)Say(new{cancel=true});
   Panel("controls",false);Panel("stop",false);status.Text=s;ClearMarkers();
 }
 static void Stop(bool interrupt=true,bool keepReference=false){
   if(waitingPreview!=null)waitingPreview.CloseWrite();
   // Capture may already have heard the user while the decoder still
   // sees silence. Do not treat the rest of that utterance as a fresh task.
   if(interrupt&&listener!=null)listener.Interrupt(speechLead!=null&&speechLead.Current(listener));
   if(!keepReference)indicated=null;
   ResetSpeechState();End("已停止");Panel("live",false);Silence();}
 static void HideBar(){
   CloseGuide(false);
   ResetDismissal();
   if(!bar.IsVisible)return;
   bar.Hide();ReportVisibility();
   Stop();previousTip=null;Mute();Panel("options",false);ResizePill(240);
 }
 static void Toggle(){if(bar.IsVisible&&!dismissing)DismissBar();else Show();}
 internal class Shared {
   public IntPtr handle;
   public string name;
   public int process;
 }
 static List<Shared> shared=new List<Shared>();
 static void Select(Shared w){
   launchPage=null;
   if(target!=w.handle||pid!=w.process){indicated=null;view=null;foundFiles=null;}
   CancelSpeech();target=w.handle;pid=w.process;
   choose.Content=w.name.Substring(0,Math.Min(12,w.name.Length))+" ▾";
   choose.ToolTip=w.name;ClearMarkers();
 }
 // Only a manual change revokes the capture. Select is also used by
 // normal multi-window requests and must not interrupt those requests.
 static bool ChangeSharing(Shared requested){
   var prior=requested==null?null:shared.Find(w=>w.handle==requested.handle);
   if(requested==null?!pinned:pinned&&target==requested.handle&&pid==requested.process&&SameWindow(prior,requested))return false;
   requestGeneration++;
   if(listener!=null)listener.Interrupt(true);
   Stop(false);
   if(requested==null||!pinned){shared.Clear();last="";view=null;}
   else if(prior!=null&&!SameWindow(prior,requested)){
     // Same HWND can now name a different document or even another process.
     shared.RemoveAll(w=>w.handle==requested.handle);last="";view=null;
   }
   pinned=requested!=null;
   if(!pinned){
     recent=target=IntPtr.Zero;recentProcess=pid=0;choose.ToolTip=null;
   }else{
     var selected=shared.Find(i=>i.handle==requested.handle&&i.process==requested.process);
     if(selected==null){selected=requested;shared.Add(selected);}
     Select(selected);
   }
   return true;
 }
 static bool PickShared(Shared offered,Shared current){
   if(!SameWindow(offered,current)){
     if(!busy)status.Text="窗口已变化，请重新选择共享窗口";
     return false;
   }
   return ChangeSharing(current);
 }
 static void Pick(){
   var menu=new ContextMenu();
   var auto=new MenuItem{Header="自动跟随当前应用",IsChecked=!pinned};
   auto.Click+=delegate{if(ChangeSharing(null)){FollowApp();status.Text="跟随当前应用 · "+Scope();}};menu.Items.Add(auto);
   menu.Items.Add(new Separator());
   foreach(A a in A.RootElement.FindAll(TreeScope.Children,System.Windows.Automation.Condition.TrueCondition)){
     try{
       var c=a.Current;var handle=new IntPtr(c.NativeWindowHandle);
       if(c.ProcessId==System.Diagnostics.Process.GetCurrentProcess().Id||!IsWindowVisible(handle)||IsIconic(handle)||String.IsNullOrWhiteSpace(c.Name))continue;
       var offered=WindowIdentity(handle);
       if(offered==null||offered.process!=c.ProcessId)continue;
       var name=offered.name;var process=offered.process;
       var w=pinned?shared.Find(i=>i.handle==handle&&i.process==process):null;
       var m=new MenuItem{Header=name.Substring(0,Math.Min(name.Length,55)).Replace("_","__"),IsChecked=w!=null};
       m.Click+=delegate{
         if(!PickShared(offered,Eligible(handle)?WindowIdentity(handle):null))return;
         status.Text="已共享 "+shared.Count+" 个窗口 · "+Scope();input.Focus();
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
   internal bool documentText;
   internal string originalName;
   public string name,kind;
   public int id;
   public Rect rect;
 }
 static List<Item> Scan(IntPtr hwnd,int process,bool includeDocuments=false,bool speechPreview=false,bool requireComplete=false,Action<bool> incomplete=null,bool documentOnly=false,string expectedUrl=null){
   var root=A.FromHandle(hwnd);
   if(root.Current.ProcessId!=process||IsIconic(hwnd))throw new Exception("请重新选择可见窗口");
   var result=new List<Item>();
   var walk=TreeWalker.ControlViewWalker;
   // Fetch display properties in one provider call per preview item. Actions
   // always re-read Current, and password/edit subtrees remain excluded.
   var cache=new CacheRequest();
   bool cached=speechPreview||documentOnly;
   if(cached){
     cache.Add(A.IsPasswordProperty);cache.Add(A.ControlTypeProperty);
     cache.Add(A.BoundingRectangleProperty);cache.Add(A.IsOffscreenProperty);
     cache.Add(A.NameProperty);cache.Add(A.IsScrollPatternAvailableProperty);
   }
   A matchedDocument=null;
   var documents=new Queue<bool>();documents.Enqueue(false);
   var queue=new Queue<A>(); queue.Enqueue(root);
   int seen=0;
   int nodeLimit=documentOnly?1200:650;
   while(queue.Count>0&&seen<nodeLimit&&result.Count<180){
     var parent=queue.Dequeue();bool inDocument=documents.Dequeue();
     try{
       for(var a=cached?walk.GetFirstChild(parent,cache):walk.GetFirstChild(parent);a!=null&&seen++<nodeLimit&&result.Count<180;a=cached?walk.GetNextSibling(a,cache):walk.GetNextSibling(a)){
         var c=cached?a.Cached:a.Current;
         if(c.IsPassword)continue;
         var type=c.ControlType;
         if(expectedUrl!=null&&type==ControlType.Document){
           if(inDocument||c.IsOffscreen||!DocumentAddress(a,expectedUrl))continue;
           if(matchedDocument!=null)return new List<Item>();
           matchedDocument=a;
         }
         if(type!=ControlType.Edit){queue.Enqueue(a);documents.Enqueue(inDocument||type==ControlType.Document&&!c.IsOffscreen);}
         
         // Keep the traversal bounded, but do not spend the public document budget on window chrome.
         if(documentOnly&&(!inDocument||type!=ControlType.Text&&type!=ControlType.Hyperlink))continue;
         var r=c.BoundingRectangle;
         if(c.IsOffscreen||r.IsEmpty||r.Width<2||r.Height<2)continue;
         var n=c.Name??"";
         if(n.Length==0&&type!=ControlType.Edit&&!(includeDocuments&&type==ControlType.Document)){
           if((type!=ControlType.List&&type!=ControlType.Document&&type!=ControlType.Pane&&type!=ControlType.DataGrid)||!(bool)(speechPreview?a.GetCachedPropertyValue(A.IsScrollPatternAvailableProperty):a.GetCurrentPropertyValue(A.IsScrollPatternAvailableProperty)))continue;
         }
         result.Add(new Item{element=a,documentText=inDocument&&(type==ControlType.Text||type==ControlType.Hyperlink),id=result.Count,originalName=n,name=n.Substring(0,Math.Min(n.Length,90)),kind=type.ProgrammaticName.Substring(12),rect=r});
       }
     }catch(ElementNotAvailableException){if(requireComplete)return null;if(incomplete!=null)incomplete(true);}
   }
   if(expectedUrl!=null&&!DocumentAddress(matchedDocument,expectedUrl))return new List<Item>();
   // A preview may be partial. An automatic click cannot infer that its
   // target is unique when a branch vanished or the scan reached its cap.
   if(seen>=nodeLimit||result.Count>=180||queue.Count!=0){
     if(requireComplete)return null;
     if(incomplete!=null)incomplete(false);
   }
   return result;
 }

}
