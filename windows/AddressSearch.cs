using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Automation;
using System.Threading.Tasks;

partial class Dive {
 // Windows Chromium resolves one "? <term>" startup argument through the
 // user's profile. No remote control port, simulated typing or shell.
 internal sealed class AddressSearch {
   internal Shared source;
   internal volatile bool dispatched,submitted;
   internal HashSet<IntPtr> priorWindows;
   internal bool AwaitingPage{get{return submitted&&priorWindows!=null&&source==null;}}
   internal static bool Supported(string path){
     return BrowserPath(path)&&Array.Exists(new[]{"msedge.exe","chrome.exe","brave.exe"},
       name=>String.Equals(Path.GetFileName(path),name,StringComparison.OrdinalIgnoreCase));
   }
   internal static string Arguments(string term){
     if(String.IsNullOrWhiteSpace(term)||term.Length>256||term.Trim()!=term||
        System.Text.RegularExpressions.Regex.IsMatch(term,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}\\]"))
       throw new ArgumentException("无效搜索词");
     return "\"? "+term.Replace("\"","\\\"")+"\"";
   }
   internal static bool Matches(Shared seen,string term){
     if(seen==null||String.IsNullOrEmpty(seen.name)||String.IsNullOrWhiteSpace(term))return false;
     string page=SearchTitleForReview(seen.name);
     if(SearchPageTitle(null,seen,term)!=SearchPageState.Normal)return false;
     return page.Equals(term,StringComparison.OrdinalIgnoreCase)||
       (page.StartsWith(term,StringComparison.OrdinalIgnoreCase)&&page.Length>term.Length&&
        " -_—–|·".IndexOf(page[term.Length])>=0);
   }
   internal sealed class TabReceipt {
     internal int pid;
     internal string active;
     internal readonly HashSet<string> ids=new HashSet<string>();
     internal bool Added(TabReceipt now){
       return now!=null&&pid>0&&pid==now.pid&&active!=null&&ids.Contains(active)&&
         now.active!=null&&now.ids.Contains(now.active)&&!ids.Contains(now.active)&&
         now.ids.Count==ids.Count+1&&ids.IsSubsetOf(now.ids);
     }
     // Inspect browser chrome only. No tab titles, URLs or document data.
     internal static TabReceipt Capture(IntPtr h,int id){
       try{
         var root=AutomationElement.FromHandle(h);
         var queue=new Queue<AutomationElement>();queue.Enqueue(root);
         var walker=TreeWalker.ControlViewWalker;
         int left=220;
         while(queue.Count!=0&&left>0){
           var parent=queue.Dequeue();
           var tabs=new TabReceipt{pid=id};
           for(var e=walker.GetFirstChild(parent);e!=null;e=walker.GetNextSibling(e)){
             if(--left<0)return null;
             var kind=e.Current.ControlType;
             if(kind==ControlType.TabItem){
               var key=String.Join(".",e.GetRuntimeId());
               if(key.Length==0||!tabs.ids.Add(key))return null;
               if(Object.Equals(e.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty,true),true)){
                 if(tabs.active!=null)return null;
                 tabs.active=key;
               }
             }else if(kind!=ControlType.Document&&kind!=ControlType.Button&&kind!=ControlType.Edit&&kind!=ControlType.Text)queue.Enqueue(e);
           }
           if(tabs.active!=null)return tabs;
         }
       }catch(Exception){}
       return null;
     }
   }
   internal sealed class Origins:HashSet<IntPtr>{
     internal readonly Dictionary<IntPtr,TabReceipt> tabs=new Dictionary<IntPtr,TabReceipt>();
   }
   internal static bool Excluded(HashSet<IntPtr> prior,IntPtr h){
     var origins=prior as Origins;
     return prior.Contains(h)&&(origins==null||!origins.tabs.ContainsKey(h));
   }
   internal static bool UniqueLateResult(HashSet<IntPtr> prior,string path,string term,Shared expected){
     if(prior==null||expected==null||Excluded(prior,expected.handle))return false;
     var old=prior.Contains(expected.handle)?((Origins)prior).tabs[expected.handle]:null;
     string selected=null;
     var ignored=new HashSet<IntPtr>(prior);
     ignored.Remove(expected.handle);
     var results=new WindowCandidates(ignored,id=>String.Equals(ProcessImage(id),path,StringComparison.OrdinalIgnoreCase),w=>Matches(w,term));
     for(int n=0;n<2;n++){
       var handles=new List<IntPtr>();
       if(!EnumWindows((h,data)=>{if(!ignored.Contains(h)&&Eligible(h))handles.Add(h);return true;},IntPtr.Zero))return false;
       var match=results.Observe(handles,h=>{int id;return GetWindowThreadProcessId(h,out id)==0?0:id;},WindowIdentity);
       if(old!=null){
         var now=TabReceipt.Capture(expected.handle,expected.process);
         if(!old.Added(now)||n!=0&&selected!=now.active)return false;
         selected=now.active;
       }
       if(n==1)return SameWindow(expected,match);
       Thread.Sleep(125);
     }
     return false;
   }
   internal bool Run(ProcessStartInfo info,string term,Func<bool> valid,Func<ProcessStartInfo,bool> start){
     if(!Supported(info.FileName)||info.UseShellExecute||info.Arguments!=Arguments(term))return false;
     var existing=new Origins();
     if(!EnumWindows((h,data)=>{existing.Add(h);return true;},IntPtr.Zero)||!valid())return false;
     var budget=Stopwatch.StartNew();
     foreach(var h in existing){
       if(budget.ElapsedMilliseconds>1800)break;
       int id;
       if(!IsWindowVisible(h)||GetWindowThreadProcessId(h,out id)==0||
          !String.Equals(ProcessImage(id),info.FileName,StringComparison.OrdinalIgnoreCase))continue;
       var scan=WindowRead(h,()=>TabReceipt.Capture(h,id));
       if(!scan.Wait(Math.Max(1,1800-(int)budget.ElapsedMilliseconds)))break;
       if(scan.Result!=null)existing.tabs[h]=scan.Result;
     }
     if(!valid())return false;
     HandoffTrace.Mark(existing.tabs.Count>0?"tab-baseline":"tab-unobserved");
     priorWindows=existing;
     dispatched=true;
     if(!start(info))return false;
     submitted=true;
     HandoffTrace.Mark("accepted");
     // Submission is the only effect. Window observation is owned by
     // the task on the dispatcher, never by the launch worker.
     return true;
   }
 }
}
