using System;
using System.Linq;
using System.Text.RegularExpressions;

partial class Dive {
 // One reviewed historical excerpt. A prior control ID is never carried
 // into a new scan, and the excerpt cannot be used as action authority.
 internal sealed class WindowExcerpt {
   readonly Shared source;
   readonly string routeKey,value;
   readonly ReadSettings settings=new ReadSettings();
   readonly int created=Environment.TickCount;
   internal WindowExcerpt(Shared from,string key,string text){
     source=CopyWindow(from);routeKey=key;value=text;
   }
   internal bool Replaces(WindowExcerpt old){
     return old.routeKey!=routeKey||SameWindow(source,old.source)&&value==old.value;
   }
   internal bool Live(){
     return unchecked((uint)(Environment.TickCount-created))<60000&&settings.Current()&&
       shared.Any(w=>SameWindow(w,source));
   }
   internal object Frame(){
     return new{source=shared.FindIndex(w=>SameWindow(w,source)),routeKey,value};
   }
   internal string Notice(){return "\n本任务内保留并发送给同一模型（60 秒）：「"+value+"」";}
 }
 static WindowExcerpt ExcerptFor(Reply a){
   if(!a.carryId.HasValue)return null;
   if(!AgentRunning||answerOnly||!a.fromModel||a.observed==null||view==null||
      !Regex.IsMatch(a.carryRoute??"",@"\A[a-f0-9-]{36}\z")||agentTask.scope==null||!agentTask.scope.SameScope())
     throw new InvalidOperationException("无法核对跨窗口引用");
   var origin=shared.SingleOrDefault(w=>w.handle==target&&w.process==pid);
   var item=view.controls.SingleOrDefault(x=>x.id==a.carryId.Value);
   if(origin==null||item==null||item.kind!="Text"||String.IsNullOrWhiteSpace(item.name)||
      item.name.Length>120||(item.originalName??item.name)!=item.name||SensitiveField(item.name)||
      Regex.IsMatch(item.name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|\d{7,}")||
      item.rect.Width<=0||item.rect.Height<=0||!view.area.IntersectsWith(item.rect))
     throw new InvalidOperationException("无法核对原文，未切换或保留内容");
   return new WindowExcerpt(origin,a.carryRoute,item.name);
 }
}
