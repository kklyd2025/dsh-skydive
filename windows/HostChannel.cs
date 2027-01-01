using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

partial class Dive {
 static volatile HostChannel hostChannel;
 // The destination can change during a handoff, but the settings that
 // govern the next model request must stay as reviewed.
 sealed class ReadSettings {
   readonly string model=opt.model,instructions=opt.custom;
   readonly int mode=Combo("vision").SelectedIndex;
   readonly bool pixels=WatchPixels();
   readonly AppHost app=appHost;
   readonly BrowserHost front=browserHost;
   internal bool Current(){
     return pixels==WatchPixels()&&app==appHost&&front==browserHost&&model==opt.model&&instructions==opt.custom&&
       mode==Combo("vision").SelectedIndex;
   }
 }
 // Bind the read before calling the provider. A later queue check must
 // not grant a new model permission to receive an earlier capture.
 sealed class PageRead {
   internal SourceLink[] links,confirmedLinks; internal bool openOnly,evidenceOnly,boundOriginal;
   internal uint sourceStamp; internal string routeKey;
   internal bool displayOnly;
   internal readonly object receipt=new object();
   internal string command{get;private set;}
   // Local routing may finish a prefix before handing the remainder to
   // the agent. Retain the original pre-scan scope, including input epoch.
   internal bool BindRemainder(string[] path,int completed){
     if(completed<1||completed>=path.Length||command!=task||!Valid()||
        command!=task||path!=route||completed!=leg||!Current())return false;
     string remaining=String.Join("然后",path.Skip(completed));
     if(String.IsNullOrWhiteSpace(remaining))return false;
     command=task=remaining;
     return true;
   }
   readonly int ticket=seq,request=requestGeneration,edits=inputChanges;
   readonly ReadSettings settings=new ReadSettings();
   readonly IntPtr handle=target;
   readonly int process=pid;
   readonly bool fixedScope=pinned;
   readonly DraftRequest writing=draft;
   readonly Shared other=background==null?null:CopyWindow(background);
   readonly Shared[] windows=shared.Select(CopyWindow).ToArray();
   readonly LaunchAudio audio=new LaunchAudio();
   // System-wide mouse activity is not an edit to a read-only task.
   // Only a bound public document may use this narrower validation.
   readonly WebSearch document=publicRead;
   internal bool DocumentOnly(){
     return document!=null&&document==publicRead&&document==activeLookup&&answerOnly&&
       launchQuestion==command&&command==task&&launchPage!=null&&launchPage==reviewedSearchWindow&&
       handle==launchPage.handle&&process==launchPage.process&&writing==null&&background==null&&
       !afterTransfer&&PublicLookup(document,true);
   }
   internal readonly uint? stamp;
   internal PageRead(uint? previous=null){stamp=previous;command=task;}
   internal bool Current(){
     return ticket==seq&&request==requestGeneration&&edits==inputChanges&&audio.Current();
   }
   internal bool SameScope(){
     return edits==inputChanges&&input.Text.Length==0&&SameTargets();
   }
   internal bool SameTargets(){
     if(!settings.Current()||
        handle!=target||process!=pid||fixedScope!=pinned||writing!=draft||
        windows.Length!=shared.Count||windows.Where((w,i)=>!SameWindow(w,shared[i])).Any())return false;
     return other==null?background==null:SameWindow(other,background);
   }
   // A fresh manual click may follow a spoken pause. It cannot approve
   // edits or a different sharing list, even when the title is unchanged.
   internal bool PausedReview(){
     return busy&&paused&&ticket==seq&&request==requestGeneration&&SameScope();
   }
   internal bool Valid(bool checkStamp=true){
     return Current()&&busy&&!paused&&SameScope()&&
       (!checkStamp||!stamp.HasValue||stamp.Value==browserHost.inputStamp()||DocumentOnly());
   }
 }
 // Queue time starts after scanning. Only Approved runs on the UI thread.
 sealed class HostPage {
   readonly int started=Environment.TickCount,ticket=seq;
   readonly string command=task;
   readonly Observation source=modelView;
   readonly PageRead read;
   internal object Receipt{get{return read.receipt;}}
   readonly uint stamp;
   // Only this closed serializer can issue a text-only permit. A page
   // cannot borrow it, even if the sequence number is identical.
   internal readonly string intent;
   readonly SwitchTargets plan;
   internal bool Expired{get{return unchecked((uint)(Environment.TickCount-started))>=(intent==null?1500u:4000u);}}
   internal static HostPage Plan(PageRead scope){
     var query=new{seq,task,canResolveDate=true,hasRecentArea=recentArea!=null&&recentArea.Live(Environment.TickCount),agent=agentTask==null?null:agentTask.Frame("plan"),priorReadOnly=answeringDetail!=null&&(answeringDetail.readGoal||ReadingQuestion(answeringDetail.goal)),bindings=answeringDetail==null||agentTask==null?null:agentTask.Details(answeringDetail.goal),priorGoal=answeringDetail==null?null:answeringDetail.goal,missingField=answeringDetail==null?null:answeringDetail.field,model=opt.model,answerOnly,queryOnly=true,hasWindow=modelView!=null,canLaunch=requestedWindows.canLaunch,lookupPreview=requestedWindows.lookupPreview,queryPlanning=1,controls=new object[0]};
     return new HostPage(scope,json.Serialize(query));
   }
   HostPage(PageRead scope,string line){read=scope;intent=line;plan=requestedWindows;}
   internal HostPage(PageRead scope=null){
     read=scope??new PageRead();stamp=read.stamp??browserHost.inputStamp();
   }
   internal bool Current(){
     return !Expired&&read.Current()&&CanCommit(ticket);
   }
   internal bool Approved(){
     if(intent!=null)return Current()&&read.Valid(false)&&command==task&&source==modelView&&
       plan!=null&&plan==requestedWindows&&plan.planning&&!HostStopPending;
     if(!Current()||!read.Valid()||command!=task||source!=modelView)return false;
     if(source!=null&&!source.Current()||draft!=null&&!draft.Current())return false;
     if(background!=null){
       if(appHost==null||!SameWindow(background,appHost.identity(background.handle)))return false;
     }else if(target!=IntPtr.Zero&&source==null)return false;
     return (stamp==browserHost.inputStamp()||read.DocumentOnly())&&Current()&&read.Valid(false)&&command==task&&source==modelView;
   }
 }
 // StreamReader.ReadLine accepts a final unterminated line. A host crash
 // must not turn a partially delivered action into a complete command.
 sealed partial class HostChannel {
   const int MaxLine=1048576,MaxPending=64,StopReceiptMs=3000;
   readonly Dispatcher ui;
   readonly Action close;
   readonly TextWriter output;
   readonly int pipeLimit;
   int closed,waiting,characters;
   internal bool Closed{get{return Volatile.Read(ref closed)!=0;}}
   internal HostChannel(Dispatcher ui,TextWriter output,Action close,int pipeLimit=10000){
     this.ui=ui;this.output=output;this.close=close;
     this.pipeLimit=pipeLimit;
   }
   // The pipe owner closes the UI on a stall. Do not close a synchronous
   // stream from the dispatcher: the stream may hold its lock inside I/O.
   sealed partial class Deadline:IDisposable {
     readonly HostChannel channel;
     readonly int started=Environment.TickCount;
     readonly Timer timer;
     internal readonly int limit;
     int settled;
     internal Deadline(HostChannel channel,bool receipt=false){
       this.channel=channel;
       limit=receipt?Math.Min(StopReceiptMs,channel.pipeLimit):channel.pipeLimit;
       timer=new Timer(Expire,null,limit,Timeout.Infinite);
     }
     void Expire(object state){
       if(Interlocked.Exchange(ref settled,1)==0)channel.Disconnect();
     }
     internal bool Finish(){
       if(Interlocked.Exchange(ref settled,1)!=0)return false;
       if(unchecked((uint)(Environment.TickCount-started))>=limit)channel.Disconnect();
       return !channel.Closed;
     }
     public void Dispose(){Interlocked.Exchange(ref settled,1);timer.Dispose();}
   }
   internal void Read(Stream input){
     var bytes=new byte[4096];
     var encoding=new UTF8Encoding(false,true);
     var decoder=encoding.GetDecoder();
     var buffer=new char[encoding.GetMaxCharCount(bytes.Length)];
     var frame=new StringBuilder();
     Deadline partial=null;
     object frameReceipt=null;
     try{
       int size;
       while(!Closed&&(size=input.Read(bytes,0,bytes.Length))>0){
         // A later newline cannot authorize an earlier fragment.
         var chunkReceipt=sent;
         var receipt=partial==null?chunkReceipt:frameReceipt;
         // Idle channels need no timer. A frame starts at the first byte,
         // even if it is only the leading byte of a UTF-8 character.
         if(partial!=null&&Array.IndexOf(bytes,(byte)10,0,size)>=0){
           if(!partial.Finish())return;
           partial.Dispose();partial=null;
         }
         if(partial==null&&bytes[size-1]!=10){
           partial=new Deadline(this);
           frameReceipt=chunkReceipt;
         }
         int count=decoder.GetChars(bytes,0,size,buffer,0,false);
         int start=0;
         while(start<count&&!Closed){
           int end=Array.IndexOf(buffer,'\n',start,count-start);
           int length=(end<0?count:end)-start;
           if(frame.Length+length>MaxLine)return;
           frame.Append(buffer,start,length);
           if(end<0)break;
           if(frame.Length>0&&frame[frame.Length-1]=='\r')frame.Length--;
           if(frame.Length>0){
             if(!Post(frame.ToString(),receipt))return;
             if(frame.Capacity>65536)frame=new StringBuilder();else frame.Clear();
           }
           receipt=chunkReceipt;
           start=end+1;
         }
       }
     }catch(IOException){}catch(DecoderFallbackException){}catch(InvalidOperationException){}
     finally{if(partial!=null)partial.Dispose();Disconnect();}
   }
   // Capture the write in progress at arrival, before dispatching to WPF.
   // A reply queued before its page cannot acquire a later permission.
   volatile object sent;
   internal bool Post(string line){return Post(line,sent);}
   bool Post(string line,object receipt){
     if(Closed)return false;
     long number;
     bool stop=HostStopLine(line,out number);
     int size=line.Length;
     // Reserve one bounded control frame even when normal replies have
     // filled the dispatcher budget. HostStopLine limits its exact shape.
     if(Interlocked.Increment(ref waiting)>MaxPending+(stop?1:0)){Interlocked.Decrement(ref waiting);return false;}
     if(Interlocked.Add(ref characters,size)>2*MaxLine+(stop?64:0)){
       Interlocked.Decrement(ref waiting);Interlocked.Add(ref characters,-size);return false;
     }
     if(stop)Interlocked.Increment(ref hostStops);
     int released=0;
     Action release=()=>{
       if(Interlocked.Exchange(ref released,1)!=0)return;
       if(stop)Interlocked.Decrement(ref hostStops);
       Interlocked.Decrement(ref waiting);Interlocked.Add(ref characters,-size);
     };
     try{
       if(stop)WakeDragForSpeech(requestGeneration);
       var op=ui.BeginInvoke(stop?DispatcherPriority.Send:DispatcherPriority.Normal,new Action(()=>{
         try{
           if(Closed)return;
           if(!stop){Receive(line,fromHost:true,receipt:receipt);return;}
           Stop();ReportNativeBusy(false);
           if(number>0)Say(new{stopped=number});
         }finally{release();}
       }));
       op.Aborted+=(s,e)=>release();
       if(op.Status==DispatcherOperationStatus.Aborted){release();return false;}
       return true;
     }catch{release();throw;}
   }
   enum StopOutput {None,Cancel,Idle,Receipt}
   sealed class Message {
     internal string text;internal int? token;internal HostPage page;internal StopOutput slot;
     internal Deadline deadline;
   }
   readonly LinkedList<Message> outgoing=new LinkedList<Message>();
   LinkedListNode<Message> pendingPage;
   Deadline activeWrite;
   bool draining;
   // Stop can emit three frames while the pipe is busy. Give each its own
   // bounded slot. Keep FIFO order: a stale busy=true must not follow the
   // acknowledgement, and an older cancel must not abort a newer request.
   static StopOutput StopSlot(string text){
     if(text=="{\"cancel\":true}")return StopOutput.Cancel;
     if(text=="{\"nativeBusy\":false}")return StopOutput.Idle;
     if(text!=null&&text.Length<=32&&text.StartsWith("{\"stopped\":",StringComparison.Ordinal)&&System.Text.RegularExpressions.Regex.IsMatch(text,
        @"\A\{""stopped"":[1-9][0-9]{0,15}\}\z"))return StopOutput.Receipt;
     return StopOutput.None;
   }
   // Caller holds outgoing. Page replacement may free a normal slot.
   bool Enqueue(string text,int? token,HostPage page){
     if(pendingPage!=null&&(pendingPage.Value.token!=seq||token.HasValue)){
       outgoing.Remove(pendingPage);pendingPage=null;
     }
     var slot=StopOutput.None;
     if(outgoing.Count>=MaxPending&&outgoing.Count(m=>m.slot==StopOutput.None)>=MaxPending){
       if(token.HasValue)return false;
       slot=StopSlot(text);
       if(slot==StopOutput.None||outgoing.Any(m=>m.slot==slot))return false;
     }
     var node=outgoing.AddLast(new Message{text=text,token=token,page=page,slot=slot});
     if(token.HasValue)pendingPage=node;
     return true;
   }
   internal void Send(string text,int? token=null,HostPage page=null){
     if(Closed)return;
     lock(outgoing){
       if(Closed)return;
       if(Enqueue(text,token,page)){
         // A series of slow but individually successful writes must not
         // indefinitely postpone cancellation. The host waits three
         // seconds for a numbered stop. Keep its budget through Flush.
         var control=token.HasValue?StopOutput.None:StopSlot(text);
         if(control==StopOutput.Cancel||control==StopOutput.Receipt)
           outgoing.Last.Value.deadline=new Deadline(this,control==StopOutput.Receipt);
         if(!draining){draining=true;Task.Run((Action)Drain);}
         return;
       }
     }
     Disconnect();
   }
   bool Authorized(HostPage page,string line){
     if(page!=null&&page.intent!=null&&!Object.ReferenceEquals(line,page.intent))return false;
     if(page==null||!page.Current()||Closed)return false;
     var check=ui.InvokeAsync(()=>!Closed&&page.Approved(),page.intent==null?DispatcherPriority.Background:DispatcherPriority.Input);
     try{
       int start=Environment.TickCount;
       while(!check.Task.Wait(25)){
         // A priority stop can retire a page while the dispatcher is
         // busy. Release the sender without waiting out the deadline.
         // The editor can be serving an accessibility request. Keep the
         // original text-only permit alive until its own deadline. Never
         // lengthen the deadline for page sharing or replay a submission.
         if(!Closed&&page.Current()&&(page.intent!=null||unchecked((uint)(Environment.TickCount-start))<1000))continue;
         HandoffTrace.Mark(page.Expired?"commit-expired":!page.Current()?"commit-retired":"commit-ui-timeout");
         check.Abort();ObserveLateProvider(check.Task);return false;
       }
       bool approved=check.Task.Result&&page.Current();
       if(!approved)HandoffTrace.Mark("commit-rejected");
       return approved;
     }catch(AggregateException){return false;}
   }
   // A synchronous pipe can stall in either WriteLine or Flush. The
   // watchdog retires the channel without touching a blocked writer or
   // retrying a frame whose delivery is unknown. Each timer belongs to
   // one write, so a queued callback cannot expire a subsequent frame.
   bool Write(Message item){
     using(var deadline=item.deadline??new Deadline(this)){
       lock(outgoing){
         if(Closed)return false;
         if(item.token.HasValue&&(item.token.Value!=seq||HostStopPending))return true;
         activeWrite=deadline;
         if(item.token.HasValue)sent=item.page.Receipt;
       }
       if(Closed)return false;
       output.WriteLine(item.text);
       if(Closed)return false;
       output.Flush();
       return deadline.Finish();
     }
   }
   void Drain(){
     try{
       for(;;){
         Message item;
         lock(outgoing){
           activeWrite=null;
           if(Closed||outgoing.Count==0){draining=false;return;}
           if(outgoing.First==pendingPage)pendingPage=null;
           item=outgoing.First.Value;
           outgoing.RemoveFirst();
         }
         if(item.token.HasValue){
           int token=item.token.Value;
           if(!CanCommit(token)||!Authorized(item.page,item.text)||!CanCommit(token)){
             if(token==seq&&!Closed)ui.BeginInvoke(DispatcherPriority.Send,new Action(()=>{
               if(token==seq&&busy&&!paused&&!HostStopPending&&!Closed)
                 End(item.page!=null&&item.page.intent!=null?
                   (item.page.Expired?"指令排队超时，未发送指令":"输入、任务或共享设置已变化，或核对超时，未发送指令"):
                   "发送前窗口、输入或共享条件已变化，或等待超时，未发送页面");
             }));
             continue;
           }
         }
         if(!Write(item))return;
       }
     }catch(IOException){Disconnect();}catch(InvalidOperationException){Disconnect();}
      catch(EncoderFallbackException){Disconnect();}
   }
   internal void Disconnect(){
     if(Interlocked.Exchange(ref closed,1)!=0)return;
     // Closed already vetoes writes. Notify the dispatcher before waiting
     // for an in-flight sender to release the outgoing queue.
     try{
       if(close!=null&&!ui.HasShutdownStarted)ui.BeginInvoke(DispatcherPriority.Send,close);
     }finally{
       try{WakeDragForSpeech(requestGeneration);}
       finally{
         lock(outgoing){
           if(activeWrite!=null)activeWrite.Dispose();
           activeWrite=null;
           foreach(var item in outgoing)if(item.deadline!=null)item.deadline.Dispose();
           pendingPage=null;outgoing.Clear();sent=null;
         }
       }
     }
   }
 }
 static Task SendHostPage(string line,int token,HostPage permission){
   var channel=hostChannel;
   if(channel==null)return Console.Out.WriteLineAsync(line);
   if(token==seq)channel.Send(line,token,permission);
   return Task.FromResult(true);
 }
 static async void CloseDisconnectedHost(){
   HandoffTrace.Mark("channel-closed");
   Stop();Mute();
   // Allow an interrupted drag to send cancel and button-up off the UI
   // thread before WPF shuts down the process. Do not wait indefinitely.
   if(await dragGate.WaitAsync(2000))dragGate.Release();
   if(!bar.Dispatcher.HasShutdownStarted)bar.Close();
 }
}
