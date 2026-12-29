using System;
using System.IO;

partial class Dive {
 static void CheckRevokedDropBinding(DropEndpoint original,System.Windows.Rect area){
   var prior=transfer;var priorBinding=fileWindows;
   bool working=busy,writing=confirmingWrite,held=paused,restricted=pinned;
   try{
     busy=confirmingWrite=true;paused=pinned=false;
     foreach(bool ole in new[]{false,true})
     foreach(string stage in new[]{"source","endpoint","stamp","dispatch","ok"}){
       var recipient=new Shared{handle=new IntPtr(901),name="测试目标",process=32};
       var live=recipient;
       var binding=fileWindows=new FileWindows(false,recipient.name,null,label=>live,h=>live);
       var job=transfer=new Transfer{binding=binding,window=recipient,files=new DropFile[0],endpoint=original,
         source=new IntPtr(902),pickup=area,ole=ole,fileCheckStarted=Environment.TickCount};
       job.Seal();
       int reads=0;bool finalCheck=!ole;
       Action<string> inspect=where=>{
         if(!finalCheck||where!=stage)return;
         live=null;
         if(binding.Current())throw new Exception("replacement not detected");
         live=recipient;
       };
       Func<bool> ready=()=>DropStillApproved(job,seq,55,s=>{inspect("stamp");return true;},
         h=>{inspect("source");return area;},t=>{reads++;inspect("endpoint");return original;});
       Func<bool> send=()=>{inspect("dispatch");return job.DispatchVerified(Environment.TickCount);};
       bool issued=ole?new OleRelease().Query(false,true,200,ready,()=>System.Threading.Tasks.Task.FromResult(true),send,()=>finalCheck=true)
         ==System.Windows.Forms.DragAction.Drop:ready()&&send();
       if(issued!=(stage=="ok")||job.dispatched!=issued||issued&&send()||stage=="source"&&reads!=(ole?1:0)||
          !issued&&(job.Local(Environment.TickCount)||ready()||send()))
         throw new Exception("revoked binding "+stage+" ole="+ole+" sent="+issued+" reads="+reads);
     }
   }finally{transfer=prior;fileWindows=priorBinding;busy=working;confirmingWrite=writing;paused=held;pinned=restricted;}
   Console.WriteLine("PASS 8 revoked bindings at source, endpoint, input and dispatch, two valid drops, no replay");
 }
 static void CheckDropReceiverChanges(){
   var screen=new POINT{x=-1540,y=73};
   var client=new Box{right=640,bottom=400};
   var local=DropCenter(client);
   var root=new System.Windows.Rect(-1920,-160,820,510);
   var child=new System.Windows.Rect(-1860,-127,640,400);
   var receiver=new IntPtr(903);
   var original=new DropEndpoint(receiver,41,42,"Panel",root,child,client,local);
   CheckRevokedDropBinding(original,root);
   var shifted=screen;shifted.x++;
   var moved=child;moved.Offset(1,0);
   var resized=client;resized.bottom++;
   var offset=local;offset.y++;
   if(!OlePointFits(new POINT{x=-32768,y=32767})||OlePointFits(new POINT{x=-32769})||OlePointFits(new POINT{y=32768}))
     throw new Exception("OLE coordinate would wrap in a wake message");
   var prior=transfer;bool working=busy,writing=confirmingWrite,held=paused;
   try{
     busy=confirmingWrite=true;paused=false;
     foreach(bool ole in new[]{false,true}){
       var location=new Transfer{ole=ole,client=client,destination=screen,hitOffset=new IntPtr(local.x|(local.y<<16))};
       if(!DropMapping(location,client,local,screen)||DropMapping(location,client,offset,screen)||
          DropMapping(location,client,local,shifted)||DropMapping(location,new Box{left=1,right=640,bottom=400},local,screen))
         throw new Exception("drop client round trip "+ole);
       foreach(var replacement in new[]{
         original,null,new DropEndpoint(new IntPtr(904),41,42,"Panel",root,child,client,local),
         new DropEndpoint(receiver,45,42,"Panel",root,child,client,local),
         new DropEndpoint(receiver,41,43,"Panel",root,child,client,local),
         new DropEndpoint(receiver,41,42,"Editor",root,child,client,local),
         new DropEndpoint(receiver,41,42,"Panel",moved,child,client,local),
         new DropEndpoint(receiver,41,42,"Panel",root,moved,client,local),
         new DropEndpoint(receiver,41,42,"Panel",root,child,resized,local),
         new DropEndpoint(receiver,41,42,"Panel",root,child,client,offset)}){
         var job=transfer=new Transfer{ole=ole,endpoint=original,source=new IntPtr(902),pickup=root,files=new DropFile[0],
           window=new Shared{handle=new IntPtr(901),name="模拟目标",process=32},fileCheckStarted=Environment.TickCount};
         job.Seal();
         var live=original;bool last=!ole;
         int reads=0,token=seq;
         Func<bool> ready=()=>DropStillApproved(job,token,55,s=>s==55,h=>{
           if(last)live=replacement;
           return root;
         },t=>{reads++;return live;});
         Func<bool> send=()=>job.DispatchVerified(Environment.TickCount);
         var gate=new OleRelease();
         bool issued=ole?gate.Query(false,true,200,ready,()=>System.Threading.Tasks.Task.FromResult(true),send,
           ()=>last=true)==System.Windows.Forms.DragAction.Drop:ready()&&send();
         if(issued!=(replacement==original)||job.dispatched!=issued||reads!=(ole?2:1))
           throw new Exception("late drop receiver replacement "+ole);
         if(!issued&&(job.fileCheckStarted.HasValue||job.CheckEndpoint(original)||job.Local(Environment.TickCount)))
           throw new Exception("restored receiver revived stale approval");
         if(send())throw new Exception("drop issued twice or retried after cancellation");
       }
     }
   }finally{transfer=prior;busy=working;confirmingWrite=writing;paused=held;}
   Console.WriteLine("PASS direct and OLE receiver changes after source lookup, client round trip, no replay or coordinate wrap");
 }
 public static void CheckOrderRecovery(string work){
   string path=Path.GetFullPath(work);
   if(!path.EndsWith(@"\.scratch\reference-check",StringComparison.OrdinalIgnoreCase)||!Directory.Exists(path))
     throw new Exception("expected isolated reference directory");
   for(var d=new DirectoryInfo(path);d!=null;d=d.Parent)
     if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new Exception("unexpected link in reference directory");
   CheckDropReceiverChanges();
   foreach(string command in new[]{"不要撤销上次文件整理","撤销上次文件整理并覆盖","撤销刚才的文件整理然后删除原件","撤销文件整理"}){
     if(FileOrder.Undo(command)||!FileQuery.Intent(command))throw new Exception("unsafe undo escaped local handling");
     try{FileOrder.Parse(command);throw new Exception("unsafe undo accepted");}
     catch(FormatException){}
   }
   if(FileOrder.Intent("把第一份文件拖到撤销上次文件整理")||FileOrder.Intent("打开「撤销上次文件整理」"))
     throw new Exception("literal undo title interpreted as a command");
   Console.WriteLine("PASS ambiguous undo and overwrite requests refused locally, literal window names unaffected");
   string root=Path.Combine(path,"recovery-"+Guid.NewGuid().ToString("N"));
   string a=Path.Combine(root,"甲.txt"),b=Path.Combine(root,"乙.txt");
   string x=Path.Combine(root,"01.txt"),y=Path.Combine(root,"02.txt");
   int generation=requestGeneration;
   bool scope=pinned;
   IntPtr window=target;
   Directory.CreateDirectory(root);
   try{
     File.WriteAllText(a,"A");File.WriteAllText(b,"B");
     var listed=new[]{LocalFile(a),LocalFile(b)};
     const string ordered="把刚才搜到的文件里第二份和倒数第二份拖到会议笔记";
     const string oneFile="把刚才那两份文件中的第一份放到会议笔记";
     var reversed=FileQuery.Parse(ordered).Choose(listed);
     var single=FileQuery.Parse(oneFile).Choose(listed);
     var compound=FileQuery.Parse("找当前文件夹里最新的两份PDF然后"+oneFile);
     if(!FileQuery.Refers(ordered)||!FileQuery.Refers(oneFile)||!HasLocalFiles(ordered)||reversed.Length!=2||
        reversed[0]!=listed[1]||reversed[1]!=listed[0]||single.Length!=1||single[0]!=listed[0]||
        FileQuery.Parse(oneFile).destination!="会议笔记"||compound.recall||compound.Choose(listed)[0]!=listed[0]||
        FileQuery.Intent("把倒数第二个按钮拖到右边"))
       throw new Exception("spoken list reference changed order or recipient");
     try{compound.Choose(new[]{listed[0]});throw new Exception("compound command lost stated total");}
     catch(InvalidOperationException){}
     foreach(string command in new[]{"把刚才那三份文件里的第一份拖到会议笔记","把刚才找到的那份文件拖到会议笔记",
        "把刚才列出的文件里倒数第三份拖到会议笔记","把刚才找到的文件中第一份和倒数第二份拖到会议笔记"}){
       if(!FileQuery.Refers(command))throw new Exception("spoken list reference escaped local handling");
       var parsed=FileQuery.Parse(command);
       bool refused=false;
       try{parsed.Choose(listed);}catch(Exception){refused=true;}
       if(!refused)throw new Exception("ambiguous list selection accepted "+command);
     }
     Console.WriteLine("PASS spoken file totals and reverse ordinals preserve order and refuse mismatch, overlap or overflow");

     pinned=false;
     var recipient=new Shared{handle=new IntPtr(77),process=18,name="会议笔记"};
     var other=new Shared{handle=new IntPtr(78),process=18,name=recipient.name};
     foreach(var replacement in new[]{null,other}){
       Shared match=recipient;
       var binding=new FileWindows(false,recipient.name,null,s=>match,h=>recipient);
       if(!binding.MatchesRecipient(Normal(recipient.name),recipient))throw new Exception("synthetic recipient not bound");
       match=replacement;
       if(binding.MatchesRecipient(Normal(recipient.name),recipient))throw new Exception("retargeted list accepted");
       match=recipient;
       if(binding.Current())throw new Exception("old recipient preview restored after mismatch");
     }
     pinned=scope;
     Console.WriteLine("PASS ambiguous or replaced file recipient invalidates preview even after original returns");
     var selection=new[]{new FileChange(LocalFile(a),x),new FileChange(LocalFile(b),y)};
     var plan=FilePlan.Preview(selection,()=>{});
     string preview=plan.Describe();
     selection[0]=new FileChange(LocalFile(a),y);
     if(preview!=plan.Describe())throw new Exception("mutated preview after selection reuse");
     string error;
     FilePlan blocked;
     var reverse=plan.Apply(()=>{},n=>{},n=>{},out error,out blocked);
     if(error!=null||blocked!=null||reverse==null||reverse.Count!=2)throw new Exception("setup failed "+error);
     var undo=new FileUndo(reverse);
     var changedScope=new FileUndo(reverse);
     var changedWindow=new FileUndo(reverse);
     requestGeneration++;
     Directory.CreateDirectory(b);
     try{reverse.CheckUndo(()=>{});throw new Exception("directory collision not detected");}
     catch(FileDestinationOccupied){}
     int issued=0,verified=0;
     reverse.Apply(()=>{},n=>issued=n,n=>verified=n,out error,out blocked);
     if(error==null||blocked==null||blocked.Count!=2||issued!=0||verified!=0||!Directory.Exists(b))
       throw new Exception("preflight conflict did not retain intact batch");
     pinned=!scope;
     if(changedScope.Retry(blocked)!=null)throw new Exception("changed scope retained undo");
     pinned=scope;
     target=window==IntPtr.Zero?new IntPtr(1):IntPtr.Zero;
     if(changedWindow.Current(true))throw new Exception("changed work window accepted undo");
     target=window;
     if(changedScope.Retry(blocked)!=null||changedWindow.Retry(blocked)!=null)
       throw new Exception("scope restored stale undo");
     Directory.Delete(b);
     Console.WriteLine("PASS undo detects directory conflict before issuance and rejects scope changes");

     reverse.Apply(()=>{},n=>issued=n,n=>{
       verified=n;
       if(n==1)File.WriteAllText(a,"occupied");
     },out error,out blocked);
     if(error==null||issued!=1||verified!=1||blocked==null||blocked.Count!=1||blocked.Describe().Contains(b)||
        File.ReadAllText(a)!="occupied"||File.ReadAllText(b)!="B"||File.ReadAllText(x)!="A"||File.Exists(y))
       throw new Exception("late collision corrupted completed or pending items");
     var retry=undo.Retry(blocked);
     if(retry==null||!retry.Current(false)||retry.plan!=blocked)throw new Exception("missing remaining undo");
     if(undo.Current(true)||undo.Retry(blocked)!=null)throw new Exception("consumed undo created duplicate retry");
     if(retry.created!=undo.created||!retry.WithinDeadline(unchecked(undo.created+59999))||
        retry.WithinDeadline(unchecked(undo.created+60000)))throw new Exception("retry extended confirmation deadline");
     Console.WriteLine("PASS switching back cannot revive observed stale scope, single retry shares original 60-second deadline");
     requestGeneration++;
     if(!retry.Current(true)||retry.Retry(blocked)!=null||undo.Retry(blocked)!=null)
       throw new Exception("undo reusable across extra requests");
     File.Delete(a);
     File.WriteAllText(b,"edited");
     retry.plan.CheckUndo(()=>{});
     retry.plan.Apply(()=>{},n=>{},n=>{},out error,out blocked);
     if(error!=null||blocked!=null||File.ReadAllText(a)!="A"||File.ReadAllText(b)!="edited"||File.Exists(x))
       throw new Exception("retry touched completed item or skipped pending one");
     Console.WriteLine("PASS one explicit retry retains only unissued undo items and preserves intervening edits");

     var snapshot=LocalFile(a);
     var selected=new Transfer{files=new[]{snapshot},source=new IntPtr(11)};
     CheckDropSelection(selected,(h,p)=>new[]{a});
     bool changed=false;
     try{CheckDropSelection(selected,(h,p)=>new[]{Path.ChangeExtension(a,".TXT")});}
     catch(Exception){changed=true;}
     if(!changed)throw new Exception("case-changed selection retained drop approval");
     const int start=int.MaxValue-100;
     if(!Transfer.Fresh(start,unchecked(start+399))||Transfer.Fresh(start,unchecked(start+400)))
       throw new Exception("drop freshness boundary failed across tick wrap");
     var stale=new Transfer{fileCheckStarted=start};
     if(stale.DispatchVerified(unchecked(start+400))||stale.dispatched)throw new Exception("expired handoff issued");
     Console.WriteLine("PASS frozen order preview, exact selection paths and 400 ms drop bound across tick wrap");

     int previousToken=seq;
     try{
       try{
         ReadDropInfo<int>(previousToken,check=>{
           seq=unchecked(previousToken+1);
           throw new FileDestinationOccupied(a);
         }).GetAwaiter().GetResult();
         throw new Exception("stale provider succeeded");
       }catch(OperationCanceledException){}
     }finally{seq=previousToken;}
     var direct=new Transfer{files=new[]{snapshot},fileCheckStarted=Environment.TickCount};
     try{
       VerifyDrop(direct,unchecked(seq-1)).GetAwaiter().GetResult();
       throw new Exception("stale verification succeeded");
     }catch(OperationCanceledException){}
     if(direct.fileCheckStarted.HasValue||direct.DispatchVerified(Environment.TickCount))
       throw new Exception("cancelled verification retained prior approval");
     Console.WriteLine("PASS cancellation supersedes a late conflict and clears prior dispatch freshness");

     var fresh=FilePlan.Preview(new[]{new FileChange(LocalFile(a),x)},()=>{});
     issued=0;
     fresh.Apply(()=>{throw new OperationCanceledException();},n=>issued=n,n=>{},out error,out blocked);
     if(error==null||blocked!=null||issued!=0||File.Exists(x))throw new Exception("stop retained retry");
     File.Move(a,y);File.WriteAllText(a,"A");File.WriteAllText(x,"unrelated");
     direct.fileCheckStarted=Environment.TickCount;
     bool replaced=false;
     try{VerifyDrop(direct,seq).GetAwaiter().GetResult();}
     catch(Exception e){if(e.Message!="文件已变化，请重新确认")throw;replaced=true;}
     if(!replaced||direct.fileCheckStarted.HasValue||direct.DispatchVerified(Environment.TickCount))
       throw new Exception("replaced file inherited a fresh drop approval");
     try{fresh.CheckUndo(()=>{});throw new Exception("replacement accepted during preflight");}
     catch(FileDestinationOccupied){throw new Exception("conflict masked replacement");}
     catch(IOException){}
     fresh.Apply(()=>{},n=>issued=n,n=>{},out error,out blocked);
     if(error==null||blocked!=null||issued!=0||File.ReadAllText(x)!="unrelated")throw new Exception("replacement retained retry");
     Console.WriteLine("PASS stop and same-content replacement refuse retry even when destination is occupied");
   }finally{
     requestGeneration=generation;pinned=scope;target=window;
     if(Directory.Exists(b))Directory.Delete(b);
     foreach(string file in new[]{a,b,x,y})File.Delete(file);
     Directory.Delete(root);
   }
 }
}
