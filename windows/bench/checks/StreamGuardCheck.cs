using System;

partial class Dive {
 static void CheckHeldSpeechDelivery(){
   var previous=listener;
   try{
     using(var engine=new Offline()){
       listener=engine;
       int start=Int32.MaxValue-300;
       int before=unchecked(start+Offline.DelayLimitMs-1),due=unchecked(before+1);
       var original=new SpeechSource(engine,start);
       var nextClause=original;
       if(!nextClause.ReadyToDeliver(before)||nextClause.ReadyToDeliver(due)||
          nextClause.ReadyToDeliver(unchecked(due+2000))||!original.Current)
         throw new Exception("speech handoff deadline drifted or expired active work");
       var fresh=new SpeechSource(engine,due);
       if(!fresh.ReadyToDeliver(due)||original.ReadyToDeliver(due))
         throw new Exception("fresh partial renewed stale speech");
       engine.BeginBacklog();
       var during=new SpeechSource(engine,due);
       if(during.ReadyToDeliver(due)||fresh.ReadyToDeliver(due))
         throw new Exception("delayed speech accepted while draining");
       engine.CatchingUp=false;
       var recovered=new SpeechSource(engine,due);
       if(!recovered.ReadyToDeliver(due)||during.ReadyToDeliver(due)||fresh.ReadyToDeliver(due))
         throw new Exception("backlog recovery revived old speech");
       engine.Stop();
       if(recovered.ReadyToDeliver(due))throw new Exception("stop released held speech");
       Console.WriteLine("PASS held speech 799/800 ms, tick rollover, fresh partial, backlog recovery and stop");
     }
   }finally{listener=previous;}
 }
 static void CheckSpeechRead(){
   foreach(var phrase in new[]{"输入打开设置","填写点击提交","听写向下滚动","搜索明天天气","帮我解释这段话","总结当前页面","今天过得怎么样"})
     if(PreviewControls(phrase))throw new Exception("unnecessary control scan "+phrase);
   foreach(var phrase in new[]{"打开设置","进入帮助","选择账户","点击更多","右键点击文件","双击首页","箭头指向帮助","把设置圈出来","帮助在哪里"})
     if(!PreviewControls(phrase))throw new Exception("lost local control preview "+phrase);
   var previous=listener;
   var handle=target;
   int process=pid,ticket=seq,request=requestGeneration,version=scanVersion;
   bool scope=pinned;
   try{
     listener=null;target=new IntPtr(212);pid=17;pinned=false;
     int start=Int32.MaxValue-30;
     var source=new SpeechSource(null);
     var timed=new SpeechRead(new SpeechSource(null,start),start);
     if(!timed.CanStart(unchecked(start+799))||timed.CanStart(unchecked(start+800))||
        !timed.Current(unchecked(start+2799))||timed.Current(unchecked(start+2800)))
       throw new Exception("partial scan deadline changed");
     var snapshot=new View();
     int reads=0;
     var active=new SpeechRead(source,Environment.TickCount);
     if(active.Read(()=>{reads++;return snapshot;})!=snapshot||reads!=1)
       throw new Exception("active preview scan not delivered");
     foreach(bool during in new[]{false,true}){
       foreach(string cause in new[]{"new scan","stop","request","mode","handle","process"}){
         var scan=new SpeechRead(source,Environment.TickCount);
         Action revoke=()=>{
           if(cause=="new scan")new SpeechRead(source,Environment.TickCount);
           if(cause=="stop")seq++;
           if(cause=="request")requestGeneration++;
           if(cause=="mode")pinned=true;
           if(cause=="handle")target=new IntPtr(213);
           if(cause=="process")pid++;
         };
         reads=0;
         if(!during)revoke();
         try{
           scan.Read(()=>{reads++;if(during)revoke();return snapshot;});
           throw new Exception("obsolete scan delivered "+cause);
         }catch(OperationCanceledException){}
         if(reads!=(during?1:0))throw new Exception("late scan started "+cause);
         seq=ticket;requestGeneration=request;pinned=false;target=new IntPtr(212);pid=17;
       }
     }
     Console.WriteLine("PASS speculative scans skip dictation and questions, reject 12 stale starts/results at unchanged 2800 ms limit");
   }finally{
     listener=previous;target=handle;pid=process;pinned=scope;seq=ticket;requestGeneration=request;scanVersion=version;
   }
 }
 // Synthetic capture observations only. Never enumerate or focus a window.
 public static void CheckStreamGuard(){
   CheckHeldSpeechDelivery();
   CheckSpeechRead();
   var previous=spokenWindow;
   var handle=target;
   int process=pid;
   bool fixedScope=pinned;
   try{
     var wanted=new Shared{handle=new IntPtr(824),process=39,name="会议笔记"};
     var from=new SpeechWindow(new IntPtr(823),38);
     var first=new SpeechWindow(wanted.handle,wanted.process);
     var back=new SpeechWindow(wanted.handle,wanted.process);
     Func<IntPtr,Shared> identity=h=>h==wanted.handle?CopyWindow(wanted):null;
     pinned=false;target=wanted.handle;pid=wanted.process;spokenWindow=CopyWindow(wanted);
     var guard=new SpokenDestination(wanted,from);
     if(!guard.Current(()=>from,identity)||!guard.Current(()=>first,identity)||!guard.Current(()=>first,identity))
       throw new Exception("audio producer could not catch up with the switch");
     if(guard.Current(()=>back,identity)||guard.Current(()=>first,identity))
       throw new Exception("returning to the same handle revived the previous clause");
     guard=new SpokenDestination(wanted,from);
     if(guard.Observe(new SpeechWindow(wanted.handle,wanted.process+1))||guard.Observe(first))
       throw new Exception("different process accepted during capture handoff");
     guard=new SpokenDestination(wanted,first);
     var latest=first;
     if(guard.Current(()=>latest,h=>{latest=back;return identity(h);}))
       throw new Exception("capture changed during document lookup");
     pinned=true;
     foreach(var change in new[]{"rename","process","scope","target","binding","request"}){
       pinned=true;target=wanted.handle;spokenWindow=CopyWindow(wanted);
       guard=new SpokenDestination(spokenWindow,null);
       if(!guard.Current(()=>null,identity))throw new Exception("stable pinned document refused");
       int request=requestGeneration;
       try{
         bool current=guard.Current(()=>null,h=>{
           var live=identity(h);
           if(change=="rename")live.name="另一份笔记";
           if(change=="process")live.process++;
           if(change=="scope")pinned=false;
           if(change=="target")target=new IntPtr(823);
           if(change=="binding")spokenWindow.name="改名";
           if(change=="request")requestGeneration++;
           return live;
         });
         if(current)throw new Exception("stale pinned destination accepted: "+change);
       }finally{requestGeneration=request;pinned=true;target=wanted.handle;spokenWindow=CopyWindow(wanted);}
       if(guard.Current(()=>null,identity))throw new Exception("restored state revived clause: "+change);
     }
     Console.WriteLine("PASS spoken switch capture continuity, reentrant lookup and pinned document identity");
   }finally{spokenWindow=previous;target=handle;pid=process;pinned=fixedScope;}
 }
}
