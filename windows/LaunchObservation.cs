using System;
using System.Collections.Generic;
using System.Threading.Tasks;

partial class Dive {
   // Dispatch is not a window receipt. Only accept a unique, newly
   // observed window of the approved executable across two observations.
   internal sealed class WindowCandidates {
     readonly HashSet<IntPtr> existing;
     readonly Func<int,bool> acceptsProcess;
     readonly Func<Shared,bool> acceptsWindow;
     Shared previous;
     internal WindowCandidates(HashSet<IntPtr> prior,Func<int,bool> process,Func<Shared,bool> window){
       existing=prior;acceptsProcess=process;acceptsWindow=window;
     }
     internal Shared Observe(IEnumerable<IntPtr> windows,Func<IntPtr,int> owner,Func<IntPtr,Shared> identity){
       Shared match=null;
       foreach(var h in windows){
         if(h==IntPtr.Zero||existing.Contains(h))continue;
         int process=owner(h);
         if(process<=0||!acceptsProcess(process))continue;
         var item=identity(h);
         if(item==null||item.process!=process||item.handle!=h||!acceptsWindow(item))continue;
         if(match!=null){previous=null;return null;}
         match=CopyWindow(item);
       }
       bool stable=match!=null&&SameWindow(previous,match);
       previous=match;
       return stable?CopyWindow(match):null;
     }
   }
 // Observe identity only. A pending launch is never repeated, even on
 // timeout, focus loss, ambiguity or a provider returning out of order.
 static async void ObserveLaunch(LaunchWait wait,Func<Shared,bool> accepts,Action<Shared> onMatch,bool readAllowed=false){
   int ticket=seq;
   var host=browserHost;var apps=appHost;
   var scope=new PageRead();var audio=new LaunchAudio();
   Shared previous=null;
   wait.observing=true;
   Func<bool> owns=()=>waitingLaunch==wait&&ticket==seq&&busy&&paused&&wait.observing&&!wait.checking&&!wait.changing;
   Func<bool> valid=()=>owns()&&browserHost==host&&appHost==apps&&wait.Valid()&&scope.PausedReview()&&audio.Current();
   string lastReason="";
   Action<string> note=reason=>{if(lastReason!=reason){lastReason=reason;HandoffTrace.Mark("window-"+reason);}};
   try{
     note("watch");
     if(readAllowed){
       Panel("controls",false);
       status.Text="正在等待目标窗口，切回后会自动核对…";
     }
     for(int i=0;valid();i++){
       await Task.Delay(i<16?125:i<40?300:650);
       if(!valid())return;
       if(i==19&&readAllowed)status.Text="仍在等待匹配的目标窗口。可切回目标，或随时停止。";
       var front=host.front();
       if(!valid())return;
       if(front==null||front.handle==IntPtr.Zero||front.process<=0||String.IsNullOrWhiteSpace(front.name)){
         previous=null;note("no-front");continue;
       }
       if(wait.priorWindows!=null&&AddressSearch.Excluded(wait.priorWindows,front.handle)){
         previous=null;note("existing");continue;
       }
       if(!accepts(front)){
         previous=null;note("title-pending");continue;
       }
       if(!SameWindow(previous,front)){previous=CopyWindow(front);note("candidate");continue;}
       var expected=CopyWindow(front);
       var lookup=identityLookups.Run(()=>CheckLaunch(wait,expected.process,expected));
       if(!await ProviderReady(lookup,2000)){note("lookup-timeout");return;}
       bool match=await lookup;
       if(!valid())return;
       if(!match){note("identity-rejected");previous=null;continue;}
       if(!SameWindow(expected,host.front())){previous=null;note("focus-lost");continue;}
       if(!valid())return;
       if(wait.priorWindows!=null&&wait.priorWindows.Contains(expected.handle))note("tab-bound");
       note("matched");
       if(!CanCommit(ticket)||!valid())return;
       if(host.worker&&readAllowed&&wait.priorWindows!=null){
         try{FitNewForeground(wait,expected);}catch(Exception){note("fit-unavailable");}
       }
       if(!valid())return;
       wait.observing=false;
       onMatch(expected);
       return;
     }
   }catch(Exception){if(owns())note("lookup-error");}
   finally{
     if(owns()){
       wait.observing=false;
       if(readAllowed){
         Panel("controls",true);
         if(!wait.Expired())wait.ShowQuestion("尚未读取，切回目标窗口后可继续。");
       }
     }
   }
 }
}
