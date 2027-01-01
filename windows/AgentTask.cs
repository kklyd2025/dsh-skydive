using System;
using System.Collections.Generic;
using System.Linq;

partial class Dive {
 // One owner per user objective. Window-specific observations, approvals
 // and control identifiers never live here. seq still owns individual calls.
 sealed class AgentTask {
   readonly string id=Guid.NewGuid().ToString("N");
   readonly Queue<string> receipts=new Queue<string>();
   readonly Queue<Shared> receiptSources=new Queue<Shared>();
   readonly List<Shared> visits=new List<Shared>();
   // Receipt-aligned hints, never a saved control, ID or authority to act.
   readonly Queue<string> anchors=new Queue<string>();
   static string KeyFor(Item item,System.Security.Cryptography.SHA256 hash){
     if(item==null||String.IsNullOrWhiteSpace(item.kind)||item.kind=="Edit"||item.kind=="OCR"||
        String.IsNullOrWhiteSpace(item.name)||item.name.Length>120||
        (item.originalName??item.name)!=item.name||SensitiveField(item.name)||
        item.name.Any(Char.IsControl)||System.Text.RegularExpressions.Regex.IsMatch(item.name,@"\d{7,}"))return null;
     return Convert.ToBase64String(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(item.kind+"\n"+item.name)));
   }
   internal static string Anchor(Item item,View page){
     if(page==null||page.limited||page.unstable||item==null||!page.controls.Contains(item)||
        !page.area.IntersectsWith(item.rect)||item.rect.Width<=0||item.rect.Height<=0||
        page.controls.Count(c=>c.kind==item.kind&&c.name==item.name)!=1)return null;
     using(var hash=System.Security.Cryptography.SHA256.Create())return KeyFor(item,hash);
   }
   internal Shared observedSource;
   Shared CurrentSource(){
     if(observedSource!=null&&observedSource.handle==target&&observedSource.process==pid)return observedSource;
     return shared.Find(w=>w.handle==target&&w.process==pid);
   }
   internal int[] References(View page){
     if(!Managed||page==null||page.unstable||page.limited||answerOnly||!anchors.Any(x=>x!=null))return null;
     var current=CurrentSource();
     if(current==null)return null;
     var matches=new Dictionary<string,int>();
     using(var hash=System.Security.Cryptography.SHA256.Create())
     foreach(var x in page.controls){
       var key=KeyFor(x,hash);
       if(key!=null)matches[key]=matches.ContainsKey(key)||!page.area.IntersectsWith(x.rect)||x.rect.Width<=0||x.rect.Height<=0?-1:x.id;
     }
     var resolved=anchors.Zip(receiptSources,(key,prior)=>{
       int found;
       return prior!=null&&SameWindow(prior,current)&&key!=null&&matches.TryGetValue(key,out found)?found:-1;
     }).ToArray();
     if(resolved.Any(index=>index>=0))RequireManual();
     return resolved;
   }
   internal bool CanSwitchTo(Shared destination){
     if(destination==null||destination.handle==target&&destination.process==pid)return false;
     int count=0;
     foreach(var prior in visits)if(SameWindow(prior,destination))count++;
     return count<2;
   }
   int[] SourceSlots(){
     // Resolve historical identities against this frame only. Never export
     // a native handle, stale title or a window removed from the scope.
     var slots=new List<int>();
     foreach(var prior in receiptSources)
       slots.Add(prior==null?-1:shared.FindIndex(w=>SameWindow(prior,w)));
     return slots.ToArray();
   }
   // Only user input from this task. Never insert observations or proposed terms.
   readonly Dictionary<string,string> details=new Dictionary<string,string>();
   internal void BindDetail(string field,string reply){
     if(QuestionTurn.Prompt(field)!=null&&!String.IsNullOrWhiteSpace(reply)&&reply.Length<=96)
       details[field]=reply;
   }
   internal Dictionary<string,string> Details(string goal){
     return details.Where(kv=>goal!=null&&goal.Contains(kv.Value)).ToDictionary(kv=>kv.Key,kv=>kv.Value);
   }
   int turn,revision,questions;
   readonly HashSet<string> launched=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   internal bool CanLaunchMore {get{return launched.Count<4;}}
   internal bool MayLaunch(string name){return CanLaunchMore&&!launched.Contains(name.Replace(" ",""));}
   internal void NoteLaunch(string name){launched.Add(name.Replace(" ",""));}
   internal bool CanAskAgain(){return !Exhausted&&++questions<=4;}
   // A new observation may justify a different decision. It never
   // authorizes replay of an already committed action.
   int recoveryStep=-1,recoveryRevision=-1;
   internal bool MayReobserve{
     get{return Managed&&!Exhausted&&reloads<maxReloads&&
       (recoveryStep!=steps.Count||recoveryRevision!=revision);}
   }
   internal bool Recover(PageRead permission,Observation origin){
     if(!MayReobserve||permission==null||permission!=scope||origin==null||
        !permission.Valid()||!Owns(task)||pending!=null||draft!=null||afterTransfer||
        background!=null||Combo("vision").SelectedIndex!=0)return false;
     recoveryStep=steps.Count;recoveryRevision=revision;
     Record("reobserve","unconfirmed");
     ExecutionTrail.Record("未执行，重新观察");
     return true;
   }
   internal PageRead scope;
   internal WindowExcerpt excerpt;
   readonly List<WindowExcerpt> context=new List<WindowExcerpt>();
   internal void Remember(WindowExcerpt next){
     context.RemoveAll(x=>!x.Live()||next.Replaces(x));
     context.Add(next);
     if(context.Count>4)context.RemoveAt(0);
     excerpt=next;RequireManual();
   }
   // An observation grants a single batch. A fresh query may offer new
   // URLs, but an already requested URL cannot be replayed in this task.
   readonly HashSet<string> consulted=new HashSet<string>(StringComparer.Ordinal);
   WebSearch lastBatch;
   internal void ResumeObservation(WebSearch lookup){
     // Release the batch, never its replay protection or the task budget.
     if(lookup!=null&&lookup==lastBatch)lastBatch=null;
   }
   internal bool CanConsult(WebSearch lookup){
     return lookup!=null&&lookup!=lastBatch&&consulted.Count<12;
   }
   internal SourceLink[] UnreadLinks(WebSearch lookup,SourceLink[] items){
     if(!CanConsult(lookup)||items==null)return new SourceLink[0];
     return items.Where(x=>x!=null&&!consulted.Contains(x.url)).ToArray();
   }
   internal bool CommitSources(WebSearch lookup,SourceLink[] selected){
     if(selected==null||selected.Length<1||selected.Length>3||consulted.Count+selected.Length>12||
        UnreadLinks(lookup,selected).Length!=selected.Length)return false;
     foreach(var link in selected)consulted.Add(link.url);
     lastBatch=lookup;return true;
   }
   internal string missing;
   int asked;
   internal bool Expired {get{return missing!=null&&unchecked((uint)(Environment.TickCount-asked))>=60000;}}
   internal void Ask(string field,Observation source){
     string prompt=QuestionTurn.Prompt(field);
     if(source==null||prompt==null||revision>=4||Exhausted||scope==null||!scope.SameScope()){
       End("无法安全接续任务，请重新指定目标");return;
     }
     pausedView=source;
     Pause("等待补充");
     if(!paused||agentTask!=this||pausedView!=source)return;
     missing=field;asked=Environment.TickCount;
     Panel("controls",false);ExecutionTrail.Record("等待补充");
     status.Text=prompt+"  60 秒内回复，后续操作逐次确认。";
   }
   internal bool CanRevise(string edit){
     return Managed&&!Exhausted&&revision<4&&objective.Length+edit.Length<=768&&
       scope!=null&&scope.command==objective&&scope.SameTargets();
   }
   // Preserve history for reasoning, but never use generated prompts or
   // superseded text as authority for a new external target.
   readonly List<string> targetInputs=new List<string>();
   internal bool NamesTarget(string name){
     return !String.IsNullOrWhiteSpace(name)&&targetInputs.Exists(text=>text.Contains(name));
   }
   internal void Revise(string edit){
     if(missing==null)details.Clear();else BindDetail(missing,edit);
     if(missing==null)targetInputs.Clear();
     if(missing==null||missing=="application"||missing=="target")targetInputs.Add(edit);
     objective+=(missing==null?"\n用户修正：":"\n用户补充（"+QuestionTurn.Prompt(missing)+"）：")+edit;
     missing=null;excerpt=null;context.Clear();
     task=objective;revision++;Manual=true;scope=null;
     Record("revision","bound");
   }
   internal bool First {get{return turn==0;}}
   string objective;
   internal bool Managed {get{return objective!=null;}}
   internal bool Manual {get;private set;}
   internal void RequireManual(){Manual=true;}
   internal void Begin(string goal,bool manual){
     if(Managed||String.IsNullOrWhiteSpace(goal))throw new InvalidOperationException("任务目标已失效");
     objective=goal;Manual=manual;targetInputs.Add(goal);
   }
   internal bool Owns(string goal){return !Managed||objective==goal;}
   internal bool Exhausted {get{return turn>=40;}}
   internal void Record(string verb,string state,string anchor=null){
     if(receipts.Count==12){receipts.Dequeue();receiptSources.Dequeue();anchors.Dequeue();}
     anchors.Enqueue(anchor);
     var source=anchor==null?shared.Find(w=>w.handle==target&&w.process==pid):CurrentSource();
     var identity=source==null?null:CopyWindow(source);
     receiptSources.Enqueue(identity);
     if(verb=="switch"&&state=="bound"&&identity!=null)visits.Add(identity);
     else if(verb=="revision"||state=="verified"||state=="appeared"||state=="changed")visits.Clear();
     receipts.Enqueue(verb+":"+state);
   }
   // Local change hints only. Never use them to approve an action or as
   // completion evidence. Control IDs and text remain frame-local.
   Dictionary<int,int> priorLabels;
   PageRead priorScope;
   internal object Frame(string stage,View page=null,PageRead read=null){
     List<int> appeared=null;
     int removed=0;
     if(page!=null&&read!=null){
       var labels=new Dictionary<int,int>();
       bool compare=priorLabels!=null&&priorScope.SameTargets()&&priorScope.command==read.command;
       if(compare)appeared=new List<int>();
       foreach(var item in page.controls){
         int key=unchecked((item.kind??"").GetHashCode()*397^(item.name??"").GetHashCode());
         int count;labels.TryGetValue(key,out count);labels[key]=count+1;
         if(!compare)continue;
         int old;
         if(priorLabels.TryGetValue(key,out old)&&old>0)priorLabels[key]=old-1;
         else appeared.Add(item.id);
       }
       if(compare)foreach(int count in priorLabels.Values)removed+=count;
       priorLabels=labels;priorScope=read;
     }else{priorLabels=null;priorScope=null;}
     if(Exhausted)throw new InvalidOperationException("已达到本次任务的观察次数上限，请核对进度。");
     if(excerpt!=null&&!excerpt.Live())excerpt=null;
     context.RemoveAll(x=>!x.Live());
     var excerpts=page!=null&&Managed&&!answerOnly?context.Select(x=>x.Frame()).ToArray():null;
     return new{id,revision,excerpts,targetInputs=Managed&&revision>0?targetInputs.ToArray():null,managed=Managed,references=References(page),excerpt=page!=null&&Managed&&!answerOnly&&excerpt!=null?excerpt.Frame():null,canReobserve=MayReobserve,canClarify=Managed&&revision<4,turn=++turn,stage,appeared,removed,history=receipts.ToArray(),sources=page==null?null:SourceSlots(),remaining=40-turn};
   }
 }
 static AgentTask agentTask;
 static void Receipt(string verb,string state,string anchor=null){
   if(agentTask==null)return;
   agentTask.Record(verb,state,anchor);
   if(AgentRunning&&(state=="verified"||state=="appeared"||state=="bound"))reloads=0;
 }
 // Corrections can replace an uncommitted proposal only. A committed
 // action still owns its readback and cannot be cancelled by a text edit.
 static bool ReviseAgent(string edit){
   if(!busy||!AgentRunning)return false;
   bool supplement=agentTask.missing!=null;
   if(!supplement&&!SpeechBoundary.EditIntent(edit))return false;
   if(supplement&&(agentTask.Expired||edit.Length>128||IsResume(edit)||SpokenControl(edit)!="")){
     End("未接收补充，请重新下达完整任务");return true;
   }
   if(CheckingWrite||confirmingWrite||navigating!=null||reviewing!=null||pageChange!=null||
      refreshReview!=null||waitingLaunch!=null||draft!=null||afterTransfer||background!=null||
      HasLocalFiles(edit)||SensitiveField(edit)||BrowserIntent(edit)||DraftQuery.Intent(edit)||
      FileQuery.ContainsRequest(edit)||!agentTask.CanRevise(edit)){
     if(!supplement)return false;
     End("补充内容或共享范围已变化，未继续操作");return true;
   }
   var origin=paused?pausedView:pending==null?modelView:pending.observed;
   if(origin==null)return false;
   int token=seq,edits=inputChanges;
   var owner=agentTask;
   bool same=origin.Current();
   if(token!=seq||edits!=inputChanges||agentTask!=owner||!busy)return true;
   if(!same||!owner.CanRevise(edit)){End("目标或共享条件已改变，已撤销旧操作");return true;}
   if(!paused)Pause("正在更新任务");
   if(!paused||agentTask!=owner||pausedView!=origin)return true;
   CancelSpeech();Silence();ClearMarkers();input.Clear();
   if(agentTask!=owner||!busy||!paused||!owner.CanRevise(edit))return true;
   owner.Revise(edit);reloads=0;view=null;indicated=null;
   route=new string[0];leg=0;cancelledOnPause=null;
   ExecutionTrail.Record(supplement?"收到补充，重新观察":"已改口，重新观察");
   Next(null,origin);return true;
 }
 static bool AgentRunning {get{return agentTask!=null&&agentTask.Managed;}}
}
