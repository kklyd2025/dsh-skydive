using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

partial class Dive {
 // A provider accepting an activation is not proof of the page it opened.
 // Keep just the names and roles until the local comparison is finished.
 sealed class ActionReview {
   readonly HashSet<string> before;
   HashSet<string> previous;
   internal readonly string expect;
   internal readonly Activation activation;
   internal readonly string anchor;
   internal Observation origin;
   internal readonly AppHost host=appHost;
   internal readonly IntPtr window=target;
   internal readonly int process=pid,step=leg;
   internal readonly bool model;
   internal bool sent;
   internal string evidence="unconfirmed";
   internal void BeginRead(){sent=true;previous=null;}
   static IEnumerable<Item> Visible(View page){
     return page.controls.Where(x=>!String.IsNullOrWhiteSpace(x.name)&&x.kind!="Edit"&&
       x.kind!="OCR"&&(x.originalName==null||x.originalName==x.name)&&
       x.rect.Width>0&&x.rect.Height>0&&x.rect.Left<page.area.Right&&x.rect.Right>page.area.Left&&
       x.rect.Top<page.area.Bottom&&x.rect.Bottom>page.area.Top);
   }
   static string Key(Item x){return x.kind+"\n"+x.name.Trim();}
   static bool Name(Item x,string label){
     return String.Equals(x.name.Trim(),label,StringComparison.OrdinalIgnoreCase);
   }
   // An expected label can allow a different control at the old pixel.
   // Grant that exception to one visible item in this scan only.
   internal static Item Successor(View page,string label){
     if(label==null||Loading(label))return null;
     Item found=null;
     foreach(var x in Visible(page)){
       if(!Name(x,label))continue;
       if(found!=null)return null;
       found=x;
     }
     return found;
   }
   static string NextLabel(){
     if(leg+1>=route.Length)return null;
     string clause=route[leg+1];
     if(RefersToMark(clause))return null;
     foreach(string verb in new[]{"打开","点击","进入","选择","指出","标出","圈出","指向"}){
       if(clause.StartsWith(verb))return clause.Substring(verb.Length).Trim(' ','“','”','「','」','"');
     }
     return null;
   }
   internal ActionReview(Reply a,Item x,View page){
     model=a.fromModel;origin=a.observed;
     activation=new Activation(a,x,page);
     if(AgentRunning&&a.id>=0)anchor=AgentTask.Anchor(x,page);
     before=new HashSet<string>(Visible(page).Select(Key));
     string label=model?a.expect:NextLabel();
     if(!String.IsNullOrWhiteSpace(label)&&label.Length<=90&&!label.Any(Char.IsControl)&&
        !page.controls.Any(c=>String.Equals((c.name??"").Trim(),label.Trim(),StringComparison.OrdinalIgnoreCase)))
       expect=label.Trim();
   }
   internal bool Attached(){
     return this==reviewing&&host==appHost&&window==target&&process==pid&&step==leg&&input.Text.Length==0;
   }
   internal bool Current(){return Attached()&&origin.Current();}
   // A loading spinner, changed index, movement or a transient caption
   // cannot by itself release the next local action.
   internal bool Compare(View page){
     if(expect!=null){
       if(Successor(page,expect)==null)return false;
       evidence="appeared";return true;
     }
     var added=new HashSet<string>(Visible(page).Where(x=>!Loading(x.name)).Select(Key));
     added.ExceptWith(before);
     bool stable=previous!=null&&added.Overlaps(previous);
     previous=added;
     if(stable)evidence="changed";
     return stable;
   }
   static bool Loading(string text){
     string s=text.Trim().TrimEnd('.','…','。',' ');
     return s.Length==0||s=="加载中"||s=="正在加载"||s=="请稍候"||s=="请稍等"||
       s.Equals("Loading",StringComparison.OrdinalIgnoreCase)||s.Equals("Please wait",StringComparison.OrdinalIgnoreCase);
   }
 }
 // Retain only the activation target, never its page, text values or image.
 // Control ids are local to one scan. A repeated action may now use a
 // different id, an overlapping caption or a screenshot location.
 sealed class Activation {
   readonly int process=pid;
   readonly IntPtr handle=target;
   readonly string label;
   readonly int[] box;
   internal readonly string action;
   internal string evidence,expected;
   internal int completed;
   internal bool pageConfirmed;
   internal uint stamp;
   internal Activation(Reply a,Item x,View page){
     label=a.id<0?"":Normal(x.name);
     box=Region(x.rect,page.area);
     action=a.action;
   }
   internal bool Here {get{return handle==target&&process==pid;}}
   internal bool Matches(string normalized,int[] bounds,bool successor){
     if(!Here)return false;
     if(label.Length>0&&label.Equals(normalized,StringComparison.OrdinalIgnoreCase))return true;
     if(successor&&evidence=="appeared"&&label.Length>0)return false;
     if(bounds==null||bounds.Length!=4||box[0]>=box[2]||box[1]>=box[3])return false;
     int cx=(bounds[0]+bounds[2])/2,cy=(bounds[1]+bounds[3])/2;
     return cx>=box[0]&&cx<box[2]&&cy>=box[1]&&cy<box[3];
   }
 }
 static readonly List<Activation> activations=new List<Activation>();
 static ActionReview reviewing;
 static bool ActivationAction(Reply a){
   return a.action=="click"||a.action=="double"||a.action=="right"||a.action=="key"&&a.text=="enter";
 }
 static bool RepeatsActivation(Reply a,Item x,View page){
   if(!ActivationAction(a)||activations.Count==0)return false;
   var latest=activations.Last();
   bool successor=a.id>=0&&latest.completed==steps.Count&&latest.Here&&
     ActionReview.Successor(page,latest.expected)==x;
   return BlockedTarget(page,x,a.id<0,successor?latest:null);
 }
 static bool BlockedTarget(View page,Item item,bool pixel,Activation exception){
   var bounds=Region(item.rect,page.area);
   string name=pixel?null:Normal(item.name);
   foreach(var prior in activations)
     if(prior.Matches(name,bounds,prior==exception))return true;
   return false;
 }
 static int[] AvoidedControls(View page,Activation latest,Item successor){
   if(activations.Count==0)return Array.Empty<int>();
   var ids=new List<int>();
   foreach(var item in page.controls)
     if(BlockedTarget(page,item,false,item==successor?latest:null))ids.Add(item.id);
   return ids.ToArray();
 }
 static object ObservationData(View page,ObservationCause cause=ObservationCause.initial){
   var latest=activations.LastOrDefault();
   if(latest!=null&&latest.completed!=steps.Count)latest=null;
   Item successor=null;
   if(latest!=null&&latest.Here&&latest.expected!=null){
     successor=ActionReview.Successor(page,latest.expected);
     latest.evidence=successor!=null?"appeared":"unconfirmed";
   }
   var effect=latest==null||!latest.Here?null:new{action=latest.action,status=latest.evidence,expected=latest.expected,
     pageConfirmed=latest.pageConfirmed};
   var avoid=AvoidedControls(page,latest,successor);
   return new{cause=cause.ToString(),partial=page.unstable||page.limited,completed=steps.Count,canWait=reloads<maxReloads,waits=reloads,canCheck=true,effect,avoid};
 }
 static ActionReview BeginActionReview(Reply a,Item x){
   if(appHost==null||a.observed==null||!ActivationAction(a)||a.action=="click"&&x.kind=="TabItem")return null;
   if(!a.observed.Current()||input.Text.Length!=0)throw new OperationCanceledException();
   return reviewing=new ActionReview(a,x,view);
 }
 static async Task ReviewActivation(ActionReview check,int token,uint stamp){
   try{
     check.BeginRead();
     ExecutionTrail.Record("检查操作结果");
     check.activation.stamp=stamp;
     var scope=new PageRead(stamp);
     View found=null;
     bool observed=false;
     Func<bool> current=()=>check.Current()&&scope.Valid();
     foreach(int delay in new[]{160,320,640,1200}){
       if(!current())break;
       status.Text="正在核对操作结果…";
       await check.host.delay(delay);
       if(token!=seq||paused||!busy)return;
       if(!current())break;
       // Even in screenshot mode the local probes read accessibility data
       // only. A new image, if requested, belongs to the next model turn.
       try{
         var read=check.host.inspect(check.window,check.process,0);
         if(!await ProviderReady(read,1800)){
           // Never dispatch the control again on a provider timeout. One
           // fresh observation is allowed while the same task owns the UI.
           if(token==seq&&check.model&&AgentRunning&&current()&&!HostStopPending&&CanCommit(token)){
             found=null;check.evidence="unconfirmed";
             HandoffTrace.Mark("effect-scan-timeout");break;
           }
           if(token==seq)End("操作已发出，窗口响应超时，请核对结果");
           return;
         }
         found=await read;
       }catch(Exception error){
         if(!TransientControlRead(error))throw;
         found=null;
       }
       if(token!=seq||paused||!busy)return;
       if(!current())break;
       if(found==null||found.unstable){found=null;continue;}
       if(check.Compare(found)){observed=true;break;}
     }
     if(token!=seq||paused||!busy)return;
     if(!current()){
       if(!OfferChangedPage(check.origin,check))End("操作已发出，窗口、输入或共享方式已改变，请核对结果");
       return;
     }
     reviewing=null;
     var effect=check.activation;
     effect.evidence=check.evidence;effect.expected=check.expect;effect.completed=steps.Count;
     activations.Add(effect);Receipt(effect.action,effect.evidence,check.anchor);
     ExecutionTrail.Record(observed?"已观察到变化":"结果待核对");
     if(!check.model){
       string message=observed?(check.expect!=null?"已看到「"+check.expect+"」":"操作已发出，窗口内容已变化"):
         "操作已发出，未能核对结果，请检查当前窗口";
       if(!observed||leg+1>=route.Length){
         last=Clip(last+"\n"+task+" → "+message);End(message);return;
       }
       leg++;
     }
     Next(Combo("vision").SelectedIndex==0?found:null,check.origin);
   }catch(Exception){if(token==seq)End("操作已发出，未能读取窗口，请核对结果");}
 }
 static async Task ResumeReview(){
   var check=reviewing;
   if(!check.sent||!check.Current()){End("操作已发出，无法核对原窗口，请检查结果");return;}
   paused=false;Panel("controls",false);
   await ReviewActivation(check,++seq,browserHost.inputStamp());
 }
}
