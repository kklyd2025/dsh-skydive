using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Threading;

partial class Dive {
 // No application entry point, foreground API, UI input or clipboard.
 // Only the child that owns the HWND can alter its test setup.
 static partial class DesktopProbe {
   const string selected="测试内容 42",original="原稿 ",secondOriginal="第二处 ";
   [DllImport("user32",CharSet=CharSet.Unicode,SetLastError=true)]
   static extern IntPtr OpenDesktop(string name,uint flags,bool inherit,uint access);
   [DllImport("user32",EntryPoint="SendMessageW")]
   static extern IntPtr EditMessage(IntPtr edit,uint message,IntPtr start,IntPtr end);
   static void PeerBody(string name,bool source,IntPtr desk){
     Bind(desk,name);
     IntPtr top=IntPtr.Zero,other=IntPtr.Zero,second=IntPtr.Zero;
     try{
       top=Make(source?"来源测试":"目标测试",source?10:380,IntPtr.Zero);
       var field=Make(source?"甲"+selected+"乙":original,10,top);
       if(source)EditMessage(field,0xb1,(IntPtr)1,(IntPtr)(selected.Length+1));
       else {other=Make("其他测试",740,IntPtr.Zero);second=Make(secondOriginal,10,other);}
       var dispatcher=Dispatcher.CurrentDispatcher;
       var timeout=new DispatcherTimer{Interval=TimeSpan.FromSeconds(60)};
       timeout.Tick+=delegate{dispatcher.InvokeShutdown();};
       timeout.Start();
       var reader=new Thread(()=>{
         try{
           for(;;){
             string line=Console.ReadLine();
             if(line==null||line=="quit")break;
             dispatcher.Invoke(new Action(()=>{
               if(line=="change"&&source)EditMessage(field,0xb1,IntPtr.Zero,(IntPtr)1);
               else if(line=="restore"&&source)EditMessage(field,0xb1,(IntPtr)1,(IntPtr)(selected.Length+1));
               else if(line=="alter"&&!source)SetWindowText(field,"手动修改");
               else if(line=="reset"&&!source)SetWindowText(field,original);
               else if(line=="lock"&&!source)EditMessage(field,0xcf,(IntPtr)1,IntPtr.Zero);
               else if(line=="unlock"&&!source)EditMessage(field,0xcf,IntPtr.Zero,IntPtr.Zero);
               else if(line=="alter2"&&!source)SetWindowText(second,"手动修改");
               else if(line=="reset2"&&!source)SetWindowText(second,secondOriginal);
               else if(line=="replace2"&&!source){
                 DestroyWindow(second);second=Make(secondOriginal,10,other);
               }else if(line=="reopen2"&&!source){
                 DestroyWindow(other);other=Make("其他测试",740,IntPtr.Zero);
                 second=Make(secondOriginal,10,other);
               }
               else if((line=="other"||line=="target")&&!source){
                 var local=line=="other"?other:top;
                 SetActiveWindow(local);
                 if(GetActiveWindow()!=local)throw Failure("local activation");
               }else if(line!="read"&&(source||line!="read2"))throw new InvalidOperationException("unknown fixture command");
               var value=new StringBuilder(128);
               GetWindowText(line.EndsWith("2",StringComparison.Ordinal)?second:field,value,value.Capacity);
               Console.WriteLine("VALUE "+Convert.ToBase64String(Encoding.UTF8.GetBytes(value.ToString())));
             }));
           }
         }catch(Exception e){Console.Error.WriteLine(e.Message);}
         finally{if(!dispatcher.HasShutdownStarted)dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);}
       });
       reader.IsBackground=true;
       Console.WriteLine("READY "+top.ToInt64()+" "+field.ToInt64()+" "+other.ToInt64()+" "+second.ToInt64());
       reader.Start();
       Dispatcher.Run();
       timeout.Stop();
     }finally{
       if(other!=IntPtr.Zero)DestroyWindow(other);
       if(top!=IntPtr.Zero)DestroyWindow(top);
     }
   }
   internal static void Serve(string name,bool source){
     var desk=OpenDesktop(name,0,false,0xc3);
     if(desk==IntPtr.Zero)throw Failure("Open test desktop");
     try{
       Exception failure=null;
       var worker=new Thread(()=>{try{PeerBody(name,source,desk);}catch(Exception e){failure=e;}});
       worker.SetApartmentState(ApartmentState.STA);
       worker.IsBackground=true;worker.Start();
       if(!worker.Join(68000))throw new TimeoutException("desktop peer");
       if(failure!=null)throw failure;
     }finally{if(!CloseDesktop(desk))throw Failure("close peer desktop");}
   }
   sealed class Peer:IDisposable {
     readonly Process child;
     internal readonly Shared window,other;
     internal readonly IntPtr field;
     internal Peer(string script,string hash,string desktop,string role){
       var exe=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
       child=Process.Start(new ProcessStartInfo(exe,"-NonInteractive -NoProfile -File \""+script+"\" -Desktop "+
         desktop+" -Role "+role+" -BuildHash "+hash){
         UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
         RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true});
       try{
         string[] ids=Read().Split(' ');
         if(ids.Length!=5||ids[0]!="READY")throw new IOException("unverified peer");
         window=WindowIdentity(new IntPtr(long.Parse(ids[1])));
         field=new IntPtr(long.Parse(ids[2]));
         if(window==null||window.process!=child.Id||!ValidWindow(window)||!SameClient(field,window.handle,child.Id))
           throw new Exception("wrong peer window");
         if(role=="Target"){
           other=WindowIdentity(new IntPtr(long.Parse(ids[3])));
           if(other==null||other.process!=child.Id||other.handle==window.handle||!ValidWindow(other)||
              !SameClient(new IntPtr(long.Parse(ids[4])),other.handle,child.Id))throw new Exception("wrong secondary peer");
         }
       }catch{Dispose();throw;}
     }
     string Read(){
       var response=child.StandardOutput.ReadLineAsync();
       if(!response.Wait(20000))throw new TimeoutException("desktop peer response");
       if(response.Result==null)throw new IOException("desktop peer exited "+child.StandardError.ReadToEnd());
       return response.Result;
     }
     internal string Ask(string command){
       child.StandardInput.WriteLine(command);
       var reply=Read();
       if(!reply.StartsWith("VALUE ",StringComparison.Ordinal))throw new IOException("missing peer value");
       return Encoding.UTF8.GetString(Convert.FromBase64String(reply.Substring(6)));
     }
     public void Dispose(){
       try{
         if(!child.HasExited)child.StandardInput.Close();
         if(!child.WaitForExit(7000))throw new TimeoutException("desktop peer cleanup");
         if(child.ExitCode!=0)throw new IOException("desktop peer exit "+child.StandardError.ReadToEnd());
       }finally{child.Dispose();}
     }
   }
   static void Transfer(Peer source,Peer targetPeer){
     if(source.window.process==targetPeer.window.process)throw new Exception("expected separate processes");
     Console.WriteLine("PASS distinct peers, verified private desktop and native edit ownership");
     var plan=ReadSelection(source.window,targetPeer.window,"");
     plan.append=true;PrepareOutput(plan);
     if(plan.text!=selected||plan.old!=original||plan.output!=original+selected)throw new Exception("wrong native preview");
     var fresh=ReadSelection(source.window,targetPeer.window,"");
     if(!SameTransfer(plan,fresh))throw new Exception("native identity mismatch");
     Func<bool> current=()=>ValidWindow(plan.from)&&ValidWindow(plan.to);
     if(source.Ask("change")!="甲"+selected+"乙")throw new Exception("source text changed");
     bool refused=false;
     try{CommitTransferField(plan,fresh,current);}
     catch(Exception e){refused=e.Message.Contains("来源选区已变化");}
     if(!refused||plan.dispatched||targetPeer.Ask("read")!=original)throw new Exception("changed selection written");
     source.Ask("restore");
     if(targetPeer.Ask("alter")!="手动修改")throw new Exception("fixture edit");
     refused=false;
     try{CommitTransferField(plan,fresh,current);}
     catch(Exception e){refused=e.Message.Contains("输入框已变化");}
     if(!refused||plan.dispatched||targetPeer.Ask("read")!="手动修改")throw new Exception("user edit overwritten");
     targetPeer.Ask("reset");targetPeer.Ask("lock");
     refused=false;
     try{CommitTransferField(plan,fresh,current);}
     catch(Exception e){refused=e.Message.Contains("输入框已变化");}
     if(!refused||plan.dispatched||targetPeer.Ask("unlock")!=original)throw new Exception("read-only input not protected");
     int checks=0;
     try{CommitTransferField(plan,fresh,()=>current()&&++checks<3);throw new Exception("ignored stop");}
     catch(OperationCanceledException){}
     if(checks!=3||plan.dispatched||targetPeer.Ask("read")!=original)throw new Exception("stop after preflight");
     Console.WriteLine("PASS native selection change, manual edit, read-only and late stop all refused before dispatch");
     var late=ReadSelection(source.window,targetPeer.window,"");
     late.append=true;PrepareOutput(late);
     checks=0;refused=false;
     try{CommitTransferField(late,ReadSelection(late.from,late.to,""),()=>{
       if(++checks==3)targetPeer.Ask("alter");return current();
     },current);}
     catch(Exception e){refused=e.Message.Contains("输入框已变化");}
     if(!refused||checks!=3||late.dispatched||targetPeer.Ask("read")!="手动修改")throw new Exception("last selection check lost edit");
     targetPeer.Ask("reset");
     var box=Scan(late.to.handle,late.to.process,false,false,true).Single(x=>x.kind=="Edit");
     var fill=ReadFill(box,late.to.handle,late.to.process,Bounds(late.to.handle),"替换");
     if(fill==null||fill.name!=original||ReviewFieldName(fill.name,fill.old)!="未命名输入框"||
        ReviewFieldName("主题",fill.old)!="主题")throw new Exception("review echoed prior value");
     checks=0;refused=false;
     try{CommitFill(box,fill,fill.output,()=>{if(++checks==2)targetPeer.Ask("alter");return current();});}
     catch(Exception e){refused=e.Message.Contains("未写入");}
     if(!refused||checks!=2||targetPeer.Ask("read")!="手动修改")throw new Exception("last fill check lost edit");
     targetPeer.Ask("reset");
     Console.WriteLine("PASS preserved edits during final transfer and fill checks, old value omitted as label");
     // A new preview and a new synthetic approval after the negative cases.
     plan=ReadSelection(source.window,targetPeer.window,"");
     plan.append=true;PrepareOutput(plan);
     fresh=ReadSelection(source.window,targetPeer.window,"");
     if(!SameTransfer(plan,fresh))throw new Exception("native second preview mismatch");
     CommitTransferField(plan,fresh,current);
     var actual=fresh.field.element.Current;
     Console.WriteLine("readback owner="+(targetPeer.Ask("read")==plan.output)+" provider="+(fresh.writer.Current.Value==plan.output)+
       " field="+PlainField(fresh.field,plan.to.process)+" id="+SameTransferId(fresh.fieldId,fresh.field.element.GetRuntimeId())+
       " child="+InWindow(fresh.field.element,plan.to.handle)+" sameLabel="+(actual.Name==fresh.field.originalName)+
       " oldIsLabel="+(fresh.field.originalName==original)+" labelIsOutput="+(actual.Name==plan.output)+
       " enabled="+actual.IsEnabled+" password="+actual.IsPassword+" offscreen="+actual.IsOffscreen+
       " rect="+(fresh.field.rect==actual.BoundingRectangle)+" class="+actual.ClassName);
     if(!plan.dispatched||!VerifyWrittenValue(plan.old,plan.output,fresh.CurrentValue,current)||
        targetPeer.Ask("read")!=plan.output||source.Ask("read")!="甲"+selected+"乙")throw new Exception("native append failed");
     Console.WriteLine("PASS native TextPattern selection, append through ValuePattern, independent owner readback");
     try{CommitTransferField(plan,fresh,current);throw new Exception("replayed append");}
     catch(OperationCanceledException){}
     if(targetPeer.Ask("other")!=plan.output||targetPeer.Ask("target")!=plan.output)
       throw new Exception("activation lost appended text");
     if(targetPeer.Ask("alter")!="手动修改")throw new Exception("fixture alteration");
     refused=false;
     try{fresh.CurrentValue();}
     catch(Exception e){refused=e.Message.Contains("无法核对原输入框");}
     if(!refused||targetPeer.Ask("read")!="手动修改")throw new Exception("unexpected name accepted");
     Console.WriteLine("PASS one-shot append, thread-local activation and unrelated post-write value refused");
     foreach(bool byPoint in new[]{false,true}){
       var window=targetPeer.window;
       var field=Scan(window.handle,window.process,false,false,true).Single(x=>x.kind=="Edit");
       var item=byPoint?new Item{rect=field.rect}:field;
       Func<POINT,IntPtr,System.Windows.Automation.AutomationElement> locate=(pt,w)=>
         w==window.handle?field.element:null;
       string output=byPoint?"坐标写入":"普通写入";
       var approval=ReadFill(item,window.handle,window.process,Bounds(window.handle),output,null,locate);
       if(approval==null||!CommitFill(item,approval,output,current,locate,()=>true)||
          targetPeer.Ask("read")!=output||approval.Current())throw new Exception("native fill "+byPoint);
       try{CommitFill(item,approval,output,current,locate);throw new Exception("replayed native fill");}
       catch(OperationCanceledException){}
     }
     Console.WriteLine("PASS two native fills and independent readback, provided hit test, no approval replay");
     Sequence(source,targetPeer);
   }
   static void Sequence(Peer source,Peer peer){
     foreach(var scenario in new[]{"clean","alter2","replace2","reopen2"}){
       peer.Ask("reset");peer.Ask("reset2");
       var owner=new SelectionBatch();
       foreach(var destination in new[]{peer.window,peer.other}){
         var p=ReadSelection(source.window,destination,"");
         p.append=true;PrepareOutput(p);owner.plans.Add(p);
       }
       var first=owner.plans[0];var second=owner.plans[1];
       Action<int,SelectionPlan> dispatch=(index,p)=>{
         Func<bool> live=()=>owner.AtStep(index,2,p)&&ValidWindow(p.from)&&ValidWindow(p.to);
         var fresh=ReadSelection(p.from,p.to,"");
         if(!live()||!SameTransfer(p,fresh))throw new Exception("bad batch preview");
         CommitTransferField(p,fresh,live);
         if(!p.dispatched||!VerifyWrittenValue(p.old,p.output,fresh.CurrentValue,live))throw new Exception("unverified batch step");
         owner.next++;
       };
       dispatch(0,first);
       if(owner.AtStep(0,2,first)||owner.AtStep(1,2,first)||owner.AtStep(1,3,second)||!owner.AtStep(1,2,second)||
          peer.Ask("read")!=original+selected||peer.Ask("read2")!=secondOriginal)throw new Exception("batch progress");
       if(scenario=="clean")dispatch(1,second);
       else{
         peer.Ask(scenario);
         if(scenario=="reopen2"){
           if(ValidWindow(second.to))throw new Exception("reopened window accepted");
         }else if(SameTransfer(second,ReadSelection(second.from,second.to,"")))throw new Exception("changed second accepted");
       }
       string expected=scenario=="clean"?secondOriginal+selected:scenario=="alter2"?"手动修改":secondOriginal;
       if(peer.Ask("read")!=original+selected||peer.Ask("read2")!=expected||
          second.dispatched!=(scenario=="clean")||owner.next!=(scenario=="clean"?2:1))throw new Exception("batch mismatch "+scenario);
       Console.WriteLine("PASS two-target append "+scenario+" verified steps="+owner.next+" first unchanged");
     }
   }
   internal static void RunTransfer(string script,string hash){
     var name="SkydiveBench"+Guid.NewGuid().ToString("N");
     var desk=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0xc3,IntPtr.Zero);
     if(desk==IntPtr.Zero)throw Failure("create test desktop");
     try{
       Exception failure=null;
       var worker=new Thread(()=>{
         try{
           Bind(desk,name);
           using(var source=new Peer(script,hash,name,"Source"))
           using(var destination=new Peer(script,hash,name,"Target"))Transfer(source,destination);
         }catch(Exception e){failure=e;}
       });
       worker.SetApartmentState(ApartmentState.MTA);
       worker.IsBackground=true;worker.Start();
       if(!worker.Join(90000))throw new TimeoutException("native transfer");
       if(failure!=null)throw new Exception("native transfer failed",failure);
     }finally{if(!CloseDesktop(desk))throw Failure("close transfer desktop");}
     Console.WriteLine("PASS both peer processes exited and private desktop closed");
   }
 }
 public static void RunDesktopPeer(string name,string role){
   if(!Console.IsInputRedirected||!Console.IsOutputRedirected||
      !System.Text.RegularExpressions.Regex.IsMatch(name,@"\ASkydiveBench[0-9a-f]{32}\z")||
      role!="Source"&&role!="Target")throw new ArgumentException("test peer only");
   DesktopProbe.Serve(name,role=="Source");
 }
 public static void CheckNativeTransfer(string script,string hash){DesktopProbe.RunTransfer(script,hash);}
}
