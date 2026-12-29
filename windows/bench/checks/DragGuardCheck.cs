using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

partial class Dive {
 // Run the worker against a message sink and check results on a hidden bar.
 static void CheckMotionReceipts(){
   int cases=0;
   var oldRoute=route;int oldLeg=leg;string oldLast=last;
   foreach(string mode in new[]{"release","cancel","both","sent","last","follow","located","preflight","slider","file","ole","accepted","refused","oleFault"})
   foreach(bool voice in new[]{false,true}){
     int token=++seq,downs=0,ups=0,cancels=0;
     busy=true;paused=false;pending=null;input.Text="保留草稿";
     string warning="";
     var output=Console.Out;
     using(var log=new System.IO.StringWriter()){
       try{
         Console.SetOut(log);
         if(mode=="file"||mode=="ole"||mode=="accepted"||mode=="refused"||mode=="oleFault"){
           var job=transfer=new Transfer{ole=mode!="file",files=new DropFile[2]};
           if(mode!="refused"&&!job.Dispatch())throw new Exception("mock dispatch refused");
           var other=new Transfer{ole=job.ole,files=job.files,dispatched=true};
           FinishDropResult(other,token,true);
           FinishDropResult(job,token-1,true);
           if(!busy||seq!=token||transfer!=job)throw new Exception("stale drop took over");
           if(mode=="oleFault")End("投放请求已发出，目标应用未返回结果，请先核对文件");
           else FinishDropResult(job,token,mode=="accepted");
           string expected=mode=="file"?"2 个文件":mode=="ole"?"未能核对":mode=="accepted"?"已接受复制":
             mode=="oleFault"?"未返回结果":"未接受复制";
           if(!status.Text.Contains(expected)||busy||transfer!=null)throw new Exception("wrong drop result "+mode);
           FinishDropResult(job,token,true);
           if(!status.Text.Contains(expected))throw new Exception("drop replay");
         }else if(mode=="preflight"){
           ReadMotion(token,stop=>Task.FromResult(false)).GetAwaiter().GetResult();
           End("未通过起点检查");
         }else if(mode=="slider"){
           CommitMotion(token,stop=>Task.FromResult(true)).GetAwaiter().GetResult();
           End("滑块操作可能已发出，请核对结果");
         }else{
           var drag=new ClientDrag{
             owns=()=>true,ready=p=>true,coordinate=p=>new IntPtr(p.x),
             display=(p,stop)=>Task.FromResult(true),
             verify=(drop,stop)=>Task.FromResult(!drop||mode!="cancel"&&mode!="both"),
             send=(msg,key,point)=>{
               if(msg==0x201)downs++;
               if(msg==0x1F){cancels++;return false;}
               if(msg==0x202){ups++;return mode!="release"&&mode!="both";}
               return true;
             }
           };
           try{
             ExclusiveDrag(()=>CommitMotion(token,stop=>drag.Run(new POINT{x=10},new POINT{x=85},0,stop))).GetAwaiter().GetResult();
             if(mode=="release"||mode=="cancel"||mode=="both")throw new Exception("cleanup failure missed");
             leg=0;route=mode=="follow"?new[]{"拖动","提交"}:mode=="last"?new[]{"拖动"}:new string[0];
             FinishDragResult(token,mode=="located");
             if(leg!=(mode=="last"?1:0)||status.Text.Contains("已停止后续步骤")!=(mode=="follow"))
               throw new Exception("wrong drag continuation "+mode);
           }catch(Exception error){
             if(!error.Message.Contains("未确认")||mode=="both"&&!error.Message.Contains("松开"))throw;
             End(error.Message);
           }
           if(downs!=1||ups!=1||cancels!=((mode=="cancel"||mode=="both")?1:0))
             throw new Exception("motion repeated "+mode);
         }
         warning=status.Text;
         bool verify=mode!="located"&&mode!="preflight"&&mode!="refused";
         if(voice)RejectVoiceInput("语音未确认");else Stop(false);
         if(NeedsResultCheck()!=verify||status.Text!=(verify?warning:voice?"语音未确认":"已停止")||
            busy||paused||transfer!=null||moving!=null||input.Text!="保留草稿"||bar.IsVisible)
           throw new Exception("motion receipt "+mode+" voice="+voice+" before="+warning+" after="+status.Text);
         int aborts=log.ToString().Split(new[]{"\"cancel\":true"},StringSplitOptions.None).Length-1;
         if(verify&&aborts!=1)throw new Exception("duplicate motion cancel "+mode);
       }finally{Console.SetOut(output);RetireMotion(token);}
     }
     int fresh=seq,writes=0;busy=true;
     ExclusiveDrag(()=>CommitMotion(fresh,stop=>{writes++;return Task.FromResult(true);})).GetAwaiter().GetResult();
     RetireMotion(fresh);End("已核对控件新位置");
     if(writes!=1||NeedsResultCheck()||moving!=null||dragGate.CurrentCount!=1)throw new Exception("fresh motion failed "+mode);
     cases++;
   }
   route=oldRoute;leg=oldLeg;last=oldLast;input.Clear();
   Console.WriteLine("PASS "+cases+" motion receipts, single release, preserved warning and fresh drag gate");
 }
 // Synthetic contacts and a message sink only. No screen, pointer or
 // automation calls are required to exercise the real cancellation path.
 public static void CheckDragGuard(){
   var start=new POINT{x=-120,y=90};
   var end=new POINT{x=40,y=50};
   Func<POINT,int,DragContact> make=(p,id)=>new DragContact{
     point=p,bounds=new Rect(p.x-10,p.y-10,20,20),runtime=new[]{7,id},process=21,kind=5,name="item"
   };
   var approved=new[]{make(start,1),make(end,2)};
   foreach(var mode in new[]{"normal","beforeDown","beforeUp","moved","renamed","retired","stop","tipLost","readError","between"}){
     using(var stop=new CancellationTokenSource()){
       bool active=true,tipChecked=false;
       int presses=0,moves=0,ups=0,cancels=0,reads=0;
       var gesture=new ClientDrag{
         owns=()=>true,ready=p=>true,coordinate=p=>new IntPtr(p.x),
         display=(p,token)=>Task.FromResult(true),
         send=(msg,key,point)=>{
           if(msg==0x201)presses++;
           else if(msg==0x200)moves++;
           else if(msg==0x1F)cancels++;
           else if(msg==0x202)ups++;
           else throw new Exception("unexpected drag message");
           return true;
         },
         verify=(drop,expiry)=>{
           tipChecked=false;
           return RecheckAfterTip(approved,drop,()=>{
             tipChecked=true;
             if(drop&&mode=="stop")stop.Cancel();
             if(drop&&mode=="retired")active=false;
             return Task.FromResult(!drop||mode!="tipLost");
           },()=>active,(p,live)=>{
             reads++;
             bool source=!Movement(p,start);
             if(!tipChecked||!live()||drop&&source||!source&&Movement(p,end))
               throw new InvalidOperationException("unexpected recheck");
             if(!drop&&source&&mode=="between")active=false;
             if(!drop&&source&&mode=="beforeDown"||drop&&mode=="beforeUp")return make(p,3);
             var contact=make(p,source?1:2);
             if(drop&&mode=="moved")contact.bounds.Offset(1,0);
             if(drop&&mode=="renamed")contact.name="other";
             if(drop&&mode=="readError")throw new InvalidOperationException("provider unavailable");
             return contact;
           },expiry);
         }
       };
       bool done=false;
       try{gesture.Run(start,end,0,stop.Token).GetAwaiter().GetResult();done=true;}
       catch(OperationCanceledException){}
       bool held=mode!="beforeDown"&&mode!="between";
       int expectedReads=!held?1:mode=="stop"||mode=="retired"||mode=="tipLost"?2:3;
       if(done!=(mode=="normal")||presses!=(held?1:0)||moves!=(held?dragSteps:0)||ups!=presses||
          cancels!=(held&&!done?1:0)||reads!=expectedReads)
         throw new Exception("post-tip guard "+mode+" down="+presses+" up="+ups+" cancel="+cancels+" reads="+reads);
     }
   }
   int writes=0;
   try{
     VerifyMove(()=>true,live=>RecheckDragContacts(approved,false,live,p=>make(p,1)),
       ()=>writes++,live=>MoveRead.Arrived,CancellationToken.None).GetAwaiter().GetResult();
     throw new Exception("replaced direct move target accepted");
   }catch(OperationCanceledException){}
   if(writes!=0)throw new Exception("direct move sent after target change");
   Console.WriteLine("PASS 10 simulated post-tip drag guards, single cancel/release, stale direct move blocked");
   foreach(bool fault in new[]{false,true})
   using(var stop=new CancellationTokenSource()){
     int latePaints=0,downs=0,ups=0,cancels=0,moves=0;
     Action queued=null;
     var gesture=new ClientDrag{
       owns=()=>true,ready=p=>true,coordinate=p=>new IntPtr(p.x),
       verify=(drop,expiry)=>Task.FromResult(true),
       send=(msg,key,point)=>{
         if(msg==0x201)downs++;
         else if(msg==0x200)moves++;
         else if(msg==0x1F)cancels++;
         else if(msg==0x202)ups++;
         return true;
       },
       display=(p,expiry)=>{
         queued=()=>{if(!expiry.IsCancellationRequested)latePaints++;};
         if(fault)throw new InvalidOperationException("frame dispatch failed");
         // Stop before the dispatcher has returned a frame task. The
         // drawing delegate must already see cancellation on this stack.
         stop.Cancel();
         queued();
         return Task.FromResult(true);
       }
     };
     try{
       gesture.Run(start,end,0,stop.Token).GetAwaiter().GetResult();
       throw new Exception("interrupted frame accepted");
     }catch(OperationCanceledException){if(fault)throw;}
      catch(InvalidOperationException error){if(!fault||error.Message!="frame dispatch failed")throw;}
     if(queued==null)throw new Exception("missing synthetic frame");
     queued();
     if(latePaints!=0||downs!=1||ups!=1||cancels!=1||moves!=0)
       throw new Exception("stale frame or repeated drag after dispatch interruption");
   }
   Console.WriteLine("PASS frame revoked during synchronous stop and dispatch failure, single cancel/release");
   CheckIdleCursorFrames();
   CheckDragMonitorGap();
   CheckDragReleaseGuards();
   CheckStopDuringDragRead();
   Task.Run((Func<Task>)CheckPendingLanding).GetAwaiter().GetResult();
 }
 static void CheckStopDuringDragRead(){
   var start=new POINT{x=-204,y=20};
   var end=new POINT{x=345,y=51};
   int late=0;
   for(int frame=1;frame<=dragSteps+1;frame++)
   using(var stop=new CancellationTokenSource()){
     int frames=0,cancels=0,ups=0;
     var drag=new ClientDrag{
       owns=()=>true,
       ready=p=>{if(frames==frame)stop.Cancel();return true;},
       coordinate=p=>{if(stop.IsCancellationRequested)late++;return new IntPtr(p.x);},
       display=(p,t)=>Task.FromResult(true),verify=(drop,t)=>Task.FromResult(true),
       send=(message,key,p)=>{
         if(message==0x1F)cancels++;
         else if(message==0x202)ups++;
         else frames++;
         return true;
       }
     };
     try{drag.Run(start,end,0,stop.Token).GetAwaiter().GetResult();throw new Exception("stopped client drag accepted");}
     catch(OperationCanceledException){}
     if(frames!=frame||ups!=1||cancels!=1)throw new Exception("client drag cleanup "+frame);
   }
   int after=0;
   foreach(bool duringReady in new[]{true,false})
   using(var stop=new CancellationTokenSource()){
     bool released=false;
     int ups=0,restores=0;
     var drag=new SystemDrag{
       ready=p=>{if(stop.IsCancellationRequested)after++;if(released&&duringReady)stop.Cancel();return true;},
       current=held=>{
         if(stop.IsCancellationRequested)after++;
         if(released&&!duringReady)stop.Cancel();
         return true;
       },
       display=(p,t)=>Task.FromResult(true),verify=(drop,t)=>Task.FromResult(true),
       move=p=>{},press=()=>{},release=()=>{released=true;ups++;},sent=()=>{},restore=()=>restores++
     };
     try{drag.Run(start,end,0,stop.Token).GetAwaiter().GetResult();throw new Exception("stopped restore accepted");}
     catch(OperationCanceledException){}
     if(ups!=1||restores!=0)throw new Exception("pointer reclaimed after cancellation");
   }
   if(late!=0||after!=0)throw new Exception("reads after stop client="+late+" system="+after);
   Console.WriteLine("PASS "+(dragSteps+1)+" client stops and 2 system restore stops, no late reads, single release");
 }
 static void CheckDragReleaseGuards(){
   var start=new POINT{x=16,y=10};
   var end=new POINT{x=404,y=129};
   foreach(string mode in new[]{"down","move","up","afterUp"}){
     int downs=0,moves=0,ups=0,cancels=0,owners=0;
     bool armed=false,shifted=false;
     var drag=new ClientDrag{
       owns=()=>{if(++owners==2&&mode=="up")armed=true;return true;},
       ready=p=>{if(armed)shifted=true;return true;},
       coordinate=p=>new IntPtr(p.x+(shifted?1:0)),
       verify=(drop,token)=>{if(!drop&&mode=="down")armed=true;return Task.FromResult(true);},
       display=(p,token)=>{if(moves==2&&mode=="move")armed=true;return Task.FromResult(true);},
       send=(msg,key,coord)=>{
         if(msg==0x201)downs++;
         else if(msg==0x200)moves++;
         else if(msg==0x1F)cancels++;
         else if(msg==0x202){ups++;if(mode=="afterUp")armed=true;}
         return true;
       }
     };
     try{drag.Run(start,end,0).GetAwaiter().GetResult();throw new Exception("client shift accepted "+mode);}
     catch(OperationCanceledException){}
     if(!shifted||downs!=(mode=="down"?0:1)||ups!=downs||
        moves!=(mode=="down"?0:mode=="move"?2:dragSteps)||cancels!=(mode=="up"||mode=="move"?1:0))
       throw new Exception("stale coordinate dispatched during "+mode);
   }
   foreach(bool throwCancel in new[]{false,true})
   foreach(bool throwUp in new[]{false,true})
   using(var stop=new CancellationTokenSource()){
     int cancels=0,ups=0,presses=0;
     var drag=new ClientDrag{
       owns=()=>true,ready=p=>true,coordinate=p=>new IntPtr(p.x),
       verify=(drop,token)=>Task.FromResult(true),display=(p,token)=>Task.FromResult(true),
       send=(msg,key,coord)=>{
         stop.Cancel();
         if(msg==0x201){presses++;return true;}
         if(msg==0x1F){cancels++;if(throwCancel)throw new TimeoutException("cancel");}
         else if(msg==0x202){ups++;if(throwUp)throw new TimeoutException("release");}
         else throw new Exception("unexpected message after stop");
         return false;
       }
     };
     try{drag.Run(start,end,0,stop.Token).GetAwaiter().GetResult();throw new Exception("cleanup failures ignored");}
     catch(InvalidOperationException error){
       if(!error.Message.Contains("未确认取消")||!error.Message.Contains("未确认松开")||
          throwCancel&&throwUp&&!(error.InnerException is AggregateException))throw;
     }
     if(presses!=1||ups!=1||cancels!=1)throw new Exception("cleanup repeated after stop");
   }
   using(var stop=new CancellationTokenSource()){
     int releases=0,moves=0,lateReads=0;
     bool held=false;
     var gesture=new SystemDrag{
       ready=p=>{if(held)stop.Cancel();return true;},
       current=down=>{if(stop.IsCancellationRequested)lateReads++;return held==down;},
       verify=(drop,token)=>Task.FromResult(true),display=(p,token)=>Task.FromResult(true),
       move=p=>moves++,press=()=>held=true,release=()=>{releases++;held=false;},sent=()=>{},
       restore=()=>{throw new Exception("pointer reclaimed after stop");}
     };
     try{gesture.Run(start,end,0,stop.Token).GetAwaiter().GetResult();throw new Exception("stopped system drag accepted");}
     catch(OperationCanceledException){}
     if(held||moves!=1||releases!=1||lateReads!=0)throw new Exception("delayed release after stop during readiness check");
   }
   Console.WriteLine("PASS 4 client shifts during readiness, 4 dual cleanup failures, immediate system release after stop");
 }
 static async Task CheckPendingLanding(){
   const int start=int.MaxValue-12;
   if(CursorTravel.LandingBudget(start,start)!=400||
      CursorTravel.LandingBudget(start,unchecked(start+399))!=1||
      CursorTravel.LandingBudget(start,unchecked(start+400))!=0)
     throw new Exception("landing timer did not preserve the remaining budget");
   var saved=travel;
   var goal=new POINT{x=-501,y=371};
   int queued=0,aborted=0,reads=0;
   try{
     for(int i=0;i<64;i++){
       var flight=travel=new CursorTravel(null,System.Windows.Media.Matrix.Identity,goal,goal,0){
         mover=new CursorSurfaceMover{
           active=()=>true,
           sample=()=>{reads++;return new CursorSurface{corner=goal,tip=goal};},
           position=p=>{throw new Exception("unexpected movement during landing check");}
         }
       };
       flight.Advance(0);
       await flight.WaitForArrival((check,token)=>Task.FromResult(check()));
       int before=reads;
       var pending=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
       Func<bool> late=null;
       Func<Func<bool>,CancellationToken,Task<bool>> post=(check,token)=>{
         queued++;late=check;
         token.Register(()=>{aborted++;pending.TrySetCanceled();});
         return pending.Task;
       };
       var waiting=flight.WaitForArrival(post);
       for(int j=0;j<8;j++)if(waiting!=flight.WaitForArrival(post))
         throw new Exception("parallel observers queued duplicate cursor checks");
       flight.Cancel();
       flight.Cancel();
       if(!pending.Task.IsCanceled||late==null||late()||reads!=before||queued!=i+1||aborted!=queued)
         throw new Exception("retired cursor left a pending callback");
       try{await waiting;throw new Exception("retired cursor reported arrival");}
       catch(OperationCanceledException){}
     }
   }finally{travel=saved;}
   Console.WriteLine("PASS 64 simulated landing queues, shared observer wait, immediate retirement and no late reads");
 }
 static void CheckDragMonitorGap(){
   // Left display starts above the primary. Their common edge covers
   // only y=0..179. No monitor queries or real messages in this check.
   bool primary=true;
   Func<POINT,bool> visible=p=>p.x<0?
     p.x>=-1920&&p.y>=-900&&p.y<180:
     primary&&p.x<2560&&p.y>=0&&p.y<1440;
   var start=new POINT{x=-1920,y=0};
   var end=new POINT{x=2559,y=179};
   if(!DragPathVisible(start,end,visible)||!DragPathVisible(end,start,visible)||
      DragPathVisible(start,new POINT{x=2560,y=179},visible)||
      DragPathVisible(new POINT{x=-1921,y=0},end,visible))
     throw new Exception("signed display boundary changed");
   var high=new POINT{x=-900,y=-800};
   var low=new POINT{x=900,y=0};
   if(!visible(high)||!visible(low)||DragPathVisible(high,low,visible)||DragPathVisible(low,high,visible))
     throw new Exception("drag crossed an unlit display gap");
   int presses=0,moves=0,cancels=0,releases=0;
   var drag=new ClientDrag{
     owns=()=>true,ready=visible,coordinate=p=>new IntPtr(p.x),
     verify=(drop,expiry)=>Task.FromResult(true),display=(p,expiry)=>Task.FromResult(true),
     send=(msg,key,point)=>{
       if(msg==0x201)presses++;
       else if(msg==0x200){moves++;if(point.ToInt32()>=0)primary=false;}
       else if(msg==0x1F)cancels++;
       else if(msg==0x202)releases++;
       return true;
     }
   };
   try{
     drag.Run(start,end,0).GetAwaiter().GetResult();
     throw new Exception("drag continued after display loss");
   }catch(OperationCanceledException){}
   if(primary||presses!=1||moves==0||moves>=dragSteps||cancels!=1||releases!=1)
     throw new Exception("drag was not released once after display loss");
   Console.WriteLine("PASS signed monitor edges, staggered display gap and single release on simulated disconnect");
 }
 static void CheckIdleCursorFrames(){
   var from=new POINT{x=-600,y=-300};
   var to=new POINT{x=1250,y=650};
   foreach(string mode in new[]{"arrive","pause","expired"}){
     var tip=from;
     int reads=0,writes=0;
     var path=new CursorTravel(null,System.Windows.Media.Matrix.Identity,from,to,165){
       mover=new CursorSurfaceMover{
         active=()=>true,
         sample=()=>{reads++;return new CursorSurface{corner=tip,tip=tip};},
         position=p=>{writes++;tip=p;}
       }
     };
     path.Advance(0);
     path.RenderAt(16,false);
     int before=reads;
     path.RenderAt(34,true);
     if(reads!=before||path.NextWake(34).TotalMilliseconds!=34)
       throw new Exception("timer duplicated an active renderer");
     path.RenderAt(68,true);
     if(Movement(tip,path.Frame(68))||writes!=2)throw new Exception("missed intermediate cursor frame");
     // A delayed wake samples only the latest position. Even if the last
     // sample was recent, the terminal pixel is still due on schedule.
     path.RenderAt(154,true);
     if(Movement(tip,path.Frame(154))||writes!=3||path.NextWake(154).TotalMilliseconds!=11)
       throw new Exception("cursor fallback replayed frames or delayed the final wake");
     if(mode=="pause")path.Cancel();
     if(mode=="expired"){
       try{path.RenderAt(565,true);throw new Exception("expired fallback accepted");}
       catch(OperationCanceledException){}
     }
     path.RenderAt(165,true);
     bool arrived=mode=="arrive";
     if(path.Reached(to,165)!=arrived||writes!=(arrived?4:3))
       throw new Exception("unexpected fallback landing "+mode);
     before=reads;
     path.RenderAt(180,false);
     path.RenderAt(195,true);
     if(reads!=before||Movement(tip,arrived?to:path.Frame(154)))
       throw new Exception("retired cursor still sampled or moved "+mode);
   }
   Console.WriteLine("PASS simulated cursor fallback, exact final wake, pause and stale frame retirement");
 }
}
