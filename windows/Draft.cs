using System;
using System.Linq;
using System.Threading.Tasks;

partial class Dive {
 // Text only. The model never selects a destination or authorizes a write.
 sealed class DraftHost {
   internal Func<string,Shared> find=FindDraftWindow;
   static Shared FindDraftWindow(string label){
     // Keep the ordinary ambiguity check. A compact-only match must not
     // redirect a Latin title, or a title with explicitly quoted spaces.
     var found=FindWindow(label);
     if(found==null||DraftTitleMatches(found.name,label,false))return found;
     if(DraftTitleMatches(found.name,label,true)&&ClassicNote.MatchesFile(found.handle,found.name,Normal(label)))return found;
     return null;
   }
   internal static bool DraftTitleMatches(string title,string label,bool note){
     if(!note&&label.IndexOf(' ')<0&&!System.Text.RegularExpressions.Regex.IsMatch(label,"[a-zA-Z]"))return true;
     if(note){
       title=title.TrimStart('*');
       int split=title.LastIndexOf(" - ",StringComparison.Ordinal);
       if(split<1)return false;
       var file=title.Substring(0,split);
       return file.Equals(label,StringComparison.OrdinalIgnoreCase)||file.Equals(label+".txt",StringComparison.OrdinalIgnoreCase)||
         title.Equals(label,StringComparison.OrdinalIgnoreCase);
     }
     return title.Split(new[]{" - "," — "," – "," | "},StringSplitOptions.None)
       .Concat(new[]{title}).Any(part=>part.Equals(label,StringComparison.OrdinalIgnoreCase));
   }
   internal Func<SelectionPlan,SelectionPlan> read=ReadDestination;
   internal Func<SelectionPlan,SelectionPlan> readEdit=ReadEdit;
   internal Func<SelectionPlan,int,int,SelectionPlan> readCell=ReadTableCell;
   internal Action<SelectionPlan,SelectionPlan,Func<bool>> commitCell=CommitTableCell;
   internal Func<SelectionPlan,string> readCellValue=ReadTableValue;
   internal Func<IntPtr> focus=GetForegroundWindow;
   internal Func<Shared,bool> valid=ValidWindow;
   internal Func<bool> pressed=MousePressed;
   internal Func<Item,Task<Func<bool>>> preview=async field=>{
     Fly(field.rect,flight:ActionFlight);
     var flightToField=travel;
     await flightToField.WaitForArrival();
     return ()=>PreviewArrived(flightToField,field.rect);
   };
   // Only isolated hosts override the built-in writer.
   internal Action<SelectionPlan,SelectionPlan,Func<bool>> commit=null;
   internal void Commit(SelectionPlan plan,SelectionPlan fresh,Func<bool> valid,Func<bool> live=null){
     if(commit!=null)commit(plan,fresh,valid);
     else if(fresh.targetNote!=null)fresh.targetNote.Write(plan,valid);
     else CommitPreparedField(plan,fresh,valid,live);
   }
   internal Func<SelectionPlan,string> readback=plan=>plan.CurrentValue();
 }
 // FollowApp rebuilds its transient list on submit. In that mode the
 // observation owns the source. Pinned lists must retain every binding.
 sealed class DraftScope {
   readonly ReadSettings settings=new ReadSettings();
   readonly bool fixedScope=pinned;
   readonly Shared[] windows=pinned?shared.Select(CopyWindow).ToArray():null;
   internal bool Current(){
     if(!settings.Current()||fixedScope!=pinned)return false;
     if(!fixedScope)return true;
     if(windows.Length!=shared.Count)return false;
     for(int i=0;i<windows.Length;i++)if(!SameWindow(windows[i],shared[i]))return false;
     return true;
   }
 }
 sealed class SavedAnswer {
   internal readonly DraftScope scope=new DraftScope();
   internal Observation source;
   internal Shared origin;
   internal string text;
   internal SavedAnswer older;
   internal bool carrying;
   internal string SelectText(DraftQuery.Recall selection){
     if(selection==DraftQuery.Recall.Latest)return text;
     if(older==null||older.Expired||!older.scope.Current()||!SameWindow(older.origin,origin))
       throw new Exception("没有两条可复用的回答，请在同一来源窗口连续提问，两条回答各保留 60 秒");
     return selection==DraftQuery.Recall.Older?older.text:older.text+Environment.NewLine+text;
   }
   internal DateTime until=DateTime.UtcNow.AddSeconds(60);
   readonly int created=Environment.TickCount;
   internal bool Expired{get{return DateTime.UtcNow>=until||unchecked((uint)(Environment.TickCount-created))>=60000;}}
 }
 static SavedAnswer recentAnswer,requestedAnswer;
 static bool WatchingAnswer{get{return recentAnswer!=null||requestedAnswer!=null&&requestedAnswer.carrying;}}
 static void WatchAnswer(IntPtr? previous=null){
   var answer=recentAnswer??requestedAnswer;
   if(answer==null)return;
   try{
     if(!answer.Expired&&answer.scope.Current()&&
        (pinned||!previous.HasValue||previous.Value==target)&&answer.source.Current())return;
   }catch(Exception){}
   if(recentAnswer==answer)recentAnswer=null;
   if(requestedAnswer==answer)requestedAnswer=null;
 }
 // Bind before launch so a new window with the same title cannot replace
 // the requested destination. Only the local controller sees this binding.
 internal sealed class DraftDelivery {
   readonly AppHost app=appHost;
   readonly DraftHost host;
   readonly Shared destination;
   readonly DraftQuery query;
   readonly int mode=Combo("vision").SelectedIndex;
   internal string Question{get{return query.question;}}
   internal bool ChangeSearchQuestion(string expected,string replacement){
     return ReviseSearchDraft(query,expected,replacement);
   }
   internal string Description{get{
     return "草稿待核对后"+(query.newLine?"另起一行追加":query.append?"追加":"填写")+"到「"+destination.name+"」"+
       (query.field.Length>0?"的「"+query.field+"」":"的唯一输入框");
   }}
   internal DraftDelivery(string text){
     query=DraftQuery.AfterLaunch(text);
     if(pinned||app==null||query==null)throw new InvalidOperationException();
     host=app.drafts;
     var found=host.find(query.window);
     if(found==null||found.handle==IntPtr.Zero||found.process<=0||String.IsNullOrWhiteSpace(found.name)||
        System.Text.RegularExpressions.Regex.IsMatch(found.name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")||
        !SameWindow(found,app.identity(found.handle)))throw new InvalidOperationException();
     destination=CopyWindow(found);
   }
   bool Bound(){
     return !pinned&&app==appHost&&host==app.drafts&&mode==Combo("vision").SelectedIndex;
   }
   internal bool Current(){
     try{
       int ticket=seq,request=requestGeneration;
       return Bound()&&SameWindow(destination,host.find(query.window))&&SameWindow(destination,app.identity(destination.handle))&&
         ticket==seq&&request==requestGeneration&&Bound();
     }catch(Exception){return false;}
   }
   internal bool Attach(){
     int ticket=seq,owner=requestGeneration;
     if(draft!=null||task!=query.question||!Current()||launchPage==null||target==destination.handle)return false;
     try{
       var request=new DraftRequest(query);
       if(ticket!=seq||owner!=requestGeneration||draft!=null||task!=query.question||!Bound()||
          !request.snapshot.Bound()||!SameWindow(request.to,destination)||!SameWindow(request.from,launchPage))return false;
       draft=request;return true;
     }catch(Exception){return false;}
   }
 }
 static bool DraftText(string text){
   return !String.IsNullOrWhiteSpace(text)&&text.Length<=2000&&
     !text.Any(c=>Char.IsControl(c)&&c!='\r'&&c!='\n'&&c!='\t'||c>='\u202a'&&c<='\u202e'||c>='\u2066'&&c<='\u2069');
 }
 static SavedAnswer TakeAnswer(string request){
   var answer=recentAnswer;recentAnswer=null;
   if(answer==null||busy||answer.Expired)return null;
   bool recall=DraftQuery.Intent(request);
   if(!recall&&(!ReadingQuestion(request)||ClauseBreaks(request).Any()))return null;
   try{
     if(!answer.scope.Current())return null;
     answer.origin=answer.source.Source();
     if(!recall)answer.older=null;
     answer.carrying=!recall;
     return answer.origin==null?null:answer;
   }catch(Exception){return null;}
 }
 // Carry at most one earlier answer into an adjacent read. Never extend
 // its deadline or send the local pair to a destination without preview.
 static void BindEarlierAnswer(Observation snapshot){
   var answer=requestedAnswer;
   if(answer==null||!answer.carrying)return;
   if(snapshot==null||answer.Expired||!answer.scope.Current()||!SameWindow(answer.origin,snapshot.Source())){
     if(requestedAnswer==answer)requestedAnswer=null;
     return;
   }
   answer.source=snapshot;
 }
 // Decoder callbacks retain a revocation flag, never the draft body.
 sealed class DraftReview {
   internal volatile bool changing;
   internal volatile bool awaitingTail;
   internal bool prompted;
   internal int markerAt;
   internal bool TailExpired(int now){
     return awaitingTail&&unchecked((uint)(now-markerAt))>8000;
   }
   internal string pausePrompt;
   internal int suspended;
 }
 static volatile DraftReview reviewingDraft;
 static void WatchWriteTail(){
   var review=ActiveWriteReview;
   if(review==null||!review.awaitingTail||!busy)return;
   if(listener==null||review.TailExpired(Environment.TickCount)){
     CancelSpeech();
     if(review==ActiveWriteReview&&busy)End("改口未说完整，未填写当前目标。请重新指定");
   }else if(!review.prompted&&input.Text.Length==0){
     review.prompted=true;
     Caption(draft!=null&&draft.query.edit!=null?"请接着说新的替换文字":
       draft!=null&&draft.query.table!=null?"请接着说完整行列，例如“第3行第4列”":"请接着说写入方式或目标，例如“另起一行追加”");
   }
 }
 sealed class DraftRequest {
   internal readonly AppHost app=appHost;
   internal readonly DraftHost host=appHost.drafts;
   internal readonly string command=task;
   internal readonly Observation snapshot=new Observation();
   readonly DraftScope scope=new DraftScope();
   internal readonly DraftQuery query;
   readonly TableQuery table;
   readonly bool letter;
   internal readonly DraftSources sources;
   internal readonly DraftRows rows;
   readonly int rowIndex;
   internal readonly SavedAnswer answers;
   internal readonly Shared from,to;
   readonly Func<bool> trailCurrent;
   internal SelectionPlan preview;
   SelectionPlan editOrigin;
   Func<bool> originalIntact;
   internal string text;
   string prompt,button;
   Reply shown;
   Func<bool> intact;
   internal bool writing;
   internal DateTime until=DateTime.UtcNow.AddSeconds(90);
   readonly int edits=inputChanges;
   int started=Environment.TickCount;
   volatile bool changed;
   bool revised,typing,recoveryUsed;
   LaunchAudio retryAudio;
   internal bool RetryingRead{get{return retryAudio!=null;}}
   int typedAt;
   internal void Edited(){
     if(reviewingDraft==null||draft!=this)return;
     if(!DraftQuery.TypingChange(input.Text.TrimStart())||
        inputChanges!=unchecked((typing?typedAt:edits)+1)){changed=true;return;}
     typing=true;typedAt=inputChanges;
   }
   internal bool Expired(int now){
     return DateTime.UtcNow>=until||unchecked((uint)(now-started))>=(preview==null&&!revised&&!recoveryUsed?90000u:60000u);
   }
   // The bar may hide a different foreground window before Click arrives.
   // Latch the observation. Never re-authorize by returning to the source.
   internal void BarActivated(IntPtr previous){
     if(draft!=this||!busy||pinned||changed||preview!=null&&preview.dispatched)return;
     if(previous!=from.handle){changed=true;return;}
     // A route switch may have left the pre-switch handle in recent.
     // Keep the bound PID. FrontApp verifies it against the live HWND,
     // then snapshot.Current verifies the complete source identity.
     recent=from.handle;recentProcess=from.process;
   }
   internal void WatchPreview(){
     if(preview!=null&&preview.dispatched||draft!=this||!busy)return;
     int token=seq;
     try{
       if(LocalBinding(typing)&&snapshot.Current()&&SameWindow(to,app.identity(to.handle))&&
          (sources==null||sources.Current()&&(sources.approved||sources.Displayed()))&&
          (trailCurrent==null||trailCurrent())&&LocalBinding(typing)&&
          (RetryingRead?(shown==null?pending==null:RetryDisplayed()):
           pending==null||pending.action!="draftPreview"||Shown("controls")&&Displayed()))return;
     }catch(Exception){}
     if(token!=seq||draft!=this||!busy||preview!=null&&preview.dispatched)return;
     changed=true;
     End(writing?"填写状态已变化，请核对目标窗口":"草稿已超时或窗口、输入已变化，未填写");
   }
   internal DraftRequest(DraftQuery parsed,SavedAnswer answer=null,DraftSources prior=null){
     query=parsed;table=query.table;letter=query.letter;from=snapshot.Source();
     if(from==null)throw new Exception("请先选择要读取的来源窗口");
     if(query.sources!=null){
       sources=prior??new DraftSources(query);
       if(prior!=null&&!prior.Complete)throw new InvalidOperationException();
       rows=sources.rows;
       if(rows!=null)rowIndex=rows.Done;
     }
     if(query.edit!=null){to=CopyWindow(from);return;}
     Shared dest;
     if(query.relative!=ReturnTo.None){
       var trail=windowTrail;
       if(trail==null||launchPage!=null||query.previous)
         throw new Exception("本次任务没有可核对的窗口记录，请直接指定目标窗口名");
       dest=trail.Destination(query.relative);
       var bound=trail.Guard(dest,null);
       trailCurrent=()=>trail==windowTrail&&bound();
     }else dest=host.find(query.window);
     if(query.previous){
       if(answer==null||answer.carrying||answer.Expired||!answer.scope.Current()||!SameWindow(answer.origin,from))
         throw new Exception("没有可复用的回答，请在原窗口回答后的 60 秒内直接指定目标");
       text=answer.SelectText(query.recall);
       answers=answer;
       if(dest==null)return;
     }
     if(dest==null||(sources!=null?!sources.Allows(dest):dest.handle==from.handle)||dest.handle==IntPtr.Zero||
        pinned&&!shared.Any(w=>SameWindow(w,dest)))throw new Exception("请指定另一个已打开且可用的目标窗口");
     to=CopyWindow(dest);
   }
   internal bool Owns(int token){return token==seq&&draft==this&&busy&&!paused;}
   // Window lookups can pump dispatcher messages. Finish with local state
   // only, so a returned identity cannot revive a superseded request.
   bool CellBinding(){
     if(query.letter!=letter)return false;
     if(letter)return rows!=null&&rows.LetterBound(query,to,text);
     if(rows!=null&&rows.Sheet!=null&&!SameWindow(to,rows.Sheet))return false;
     return table==query.table&&(rows==null?query.cells==null:rows.Bound(query,rowIndex,text))&&
       (table==null||query.field==table.Label&&!query.append&&!query.newLine&&
       query.edit==null&&(query.sources==null||rows!=null)&&query.recall!=DraftQuery.Recall.Both);
   }
   bool LocalBinding(bool allowTyping=false){
     return draft==this&&busy&&task==command&&app==appHost&&app.drafts==host&&
       CellBinding()&&!changed&&(retryAudio==null||retryAudio.Current())&&(intact==null||intact())&&
       (allowTyping?typing&&typedAt==inputChanges&&DraftQuery.TypingChange(input.Text.TrimStart()):inputChanges==edits&&input.Text.Length==0)&&
       !Expired(Environment.TickCount)&&scope.Current()&&snapshot.Bound()&&
       (!pinned||shared.Any(w=>SameWindow(w,to)));
   }
   bool Bound(int token){return token==seq&&!paused&&LocalBinding();}
   internal bool Current(bool lookup=false){
     int token=seq;
     return Bound(token)&&snapshot.Current()&&SameWindow(to,app.identity(to.handle))&&
       (sources==null||sources.Current())&&
       (trailCurrent!=null?trailCurrent():query.edit!=null||!lookup||SameWindow(to,host.find(query.window)))&&
       Bound(token);
   }
   internal bool CanRevise(DraftReview review,int token,bool voice){
     int before=inputChanges;
     Func<bool> bound=()=>review!=null&&review==reviewingDraft&&seq==token&&
       inputChanges==before&&!writing&&preview!=null&&!preview.dispatched&&intact!=null&&LocalBinding(!voice)&&
       Shown("controls")&&!Shown("options")&&
       (paused?pending==null&&review.suspended==seq&&review.pausePrompt==status.Text&&
         Object.Equals(Btn("approve").Content,"继续"):Displayed());
     return bound()&&snapshot.Current()&&SameWindow(to,app.identity(to.handle))&&
       (sources==null||sources.Current())&&
       (trailCurrent!=null?trailCurrent():query.edit!=null||SameWindow(to,host.find(query.window)))&&bound();
   }
   internal void Inherit(DraftRequest previous){
     if(!SameWindow(previous.from,from)||to==null||previous.Expired(Environment.TickCount)||
        (query.relative==ReturnTo.None?previous.query.window==query.window:previous.query.relative==query.relative)&&
        !SameWindow(previous.to,to))
       throw new Exception("改口期间窗口已变化，未填写");
     if(query.edit!=null){
       if(previous.query.edit==null||previous.preview.dispatched||!previous.intact())
         throw new InvalidOperationException();
       editOrigin=previous.preview;
       originalIntact=editOrigin.FreezeDraft();
     }else if(!query.previous)text=previous.text;
     recoveryUsed=previous.recoveryUsed;
     revised=true;until=previous.until;started=previous.started;
   }
   internal SelectionPlan Read(){
     if(!CellBinding())throw new InvalidOperationException();
     return ReadField(query,table,text);
   }
   SelectionPlan ReadField(DraftQuery query,TableQuery table,string text,Shared destination=null){
     var to=destination??this.to;
     if(table!=null&&!SafeCellText(text,false))
       throw new Exception("单元格仅接受非敏感的单行纯文本，不支持公式或追加");
     var request=new SelectionPlan{from=CopyWindow(from),to=CopyWindow(to),label=query.field,
       text=text,append=query.append,newLine=query.newLine,edit=query.edit};
     var plan=table!=null?host.readCell(request,table.row,table.column):query.edit==null?host.read(request):host.readEdit(request);
     if(plan==null||plan.edit!=query.edit||plan.text!=text||!SameWindow(plan.from,from)||!SameWindow(plan.to,to)||
        plan.dispatched||plan.label!=query.field||plan.append!=query.append||plan.newLine!=query.newLine||
        plan.field==null||plan.field.kind!="Edit"||plan.fieldId==null||plan.fieldId.Length==0||
        table!=null&&(plan.targetNote!=null||plan.rich!=null||plan.field.name!=table.Label||!SafeCellText(plan.old,true)||
          plan.fieldId.Length<2||plan.fieldId[0]!=table.row||plan.fieldId[1]!=table.column)||
        SensitiveField(plan.field.originalName??plan.field.name)||plan.old==null||plan.old.Length>4096)
       throw new Exception(table!=null?"无法核对目标单元格":"无法核对目标输入框");
     if(query.edit==null)PrepareOutput(plan);
     else query.edit.Prepare(plan);
     return plan;
   }
   // Complete preflight before offering the first write. A later row is
   // checked against its original value even if the first write changed it.
   async Task<bool> CheckRows(int token){
     for(int i=0;i<rows.Count;i++){
       if(!rows.NeedsRead(i))continue;
       if(!Owns(token)||!Current(true))throw new OperationCanceledException();
       var item=query.ForCell(i);var body=rows.Value(i);
       var read=WindowRead(to.handle,()=>ReadField(item,item.table,body));
       if(!await ProviderReady(read,8000))throw new Exception("核对表格超时，整批未填写");
       var plan=await read;
       if(!Owns(token))return false;
       if(!Current(true))throw new Exception("核对期间窗口已变化，整批未填写");
       rows.Capture(i,plan);
     }
     if(rows.Letter!=null&&rows.OriginalLetter==null){
       if(!Owns(token)||!Current(true))throw new OperationCanceledException();
       var body=rows.Compose();
       var read=WindowRead(rows.Letter.handle,()=>ReadField(rows.LetterQuery(),null,body,rows.Letter));
       if(!await ProviderReady(read,8000))throw new Exception("核对邮件正文超时，整批未填写");
       var plan=await read;
       if(!Owns(token))return false;
       if(!Current(true))throw new Exception("邮件或共享窗口已变化，整批未填写");
       rows.CaptureLetter(plan);
     }
     return true;
   }
   // Only a completed, read-only attempt on an already preflighted
   // destination can be retried. Keep the same row, answer and deadline.
   bool RetryDisplayed(){
     return RetryingRead&&preview==null&&shown!=null&&pending==shown&&shown.seq==seq&&
       shown.action=="draftRetry"&&Shown("controls")&&!Shown("options")&&
       status.Text==prompt&&Object.Equals(Btn("approve").Content,button);
   }
   bool OfferReadRetry(int token,Exception error,LaunchAudio audio){
     if(rows==null||rows.Done==0||!rows.Ready||preview!=null||writing||revised||recoveryUsed||
        !TemporaryReadFailure(error)||!Owns(token)||pending!=null||!audio.Current()||!CanCommit(token))return false;
     if(!Current(true)||!Owns(token)||pending!=null||!audio.Current()||!CanCommit(token))return false;
     recoveryUsed=true;retryAudio=audio;
     // This request was born with a 90s preparation budget. Shorten it
     // to 60s from creation, never give the recovered preview a new clock.
     until=until.AddSeconds(-30);
     if(Expired(Environment.TickCount))return false;
     prompt=rows.Progress+"。读取「"+to.name+"」的"+(letter?"邮件正文":query.field)+"暂时失败，本处未写入。\n"+
       "原期限内可手动重新核对一次。不会重复填写之前的格子，写入仍需另行确认。";
     button="重新核对";
     pending=shown=new Reply{action="draftRetry",seq=token};
     status.Text=prompt;Btn("approve").Content=button;Panel("controls",true);
     return true;
   }
   internal async Task RetryRead(){
     if(!RetryDisplayed()){End("重新核对的提示已变化，本处未填写");return;}
     // Consume the button before any lookup can pump a second click.
     int token=++seq;
     pending=shown=null;Panel("controls",false);
     try{
       if(!Owns(token)||!CanCommit(token)||!Current(true)||!Owns(token)||!CanCommit(token))
         throw new OperationCanceledException();
       await Present(token);
     }catch(Exception){
       if(Owns(token))End("未能重新核对原目标，本处未填写，请检查已完成的步骤");
     }
   }
   internal async Task Present(int token){
     if(!Owns(token)||!Current(true)||query.edit==null&&!DraftText(text)||writing)throw new Exception("草稿或窗口已变化，请重新下达指令");
     if(preview==null){
       status.Text=table!=null?"正在本机核对单元格「"+table.Label+"」…":"正在本机核对目标输入框…";
       bool initial=rows!=null&&!rows.Ready;
       if(initial&&!await CheckRows(token))return;
       SelectionPlan result;
       if(initial)result=rows.Initial(rowIndex);
       else{
         var audio=rows!=null&&rows.Done>0&&!revised&&!recoveryUsed?new LaunchAudio():null;
         var read=WindowRead(to.handle,(Func<SelectionPlan>)Read);
         if(!await ProviderReady(read,8000))throw new Exception("核对目标超时，未写入");
         try{result=await read;}
         catch(Exception error){
           if(audio!=null&&OfferReadRetry(token,error,audio))return;
           throw;
         }
       }
       if(token!=seq||draft!=this||!busy||paused)return;
       if(!Current(true))throw new Exception("窗口或输入已改变，未填写");
       if(letter&&(!SameFieldContent(rows.OriginalLetter,result)||rows.OriginalLetter.output!=result.output))
         throw new Exception("邮件正文已改变，未填写邮件");
       if(rows!=null&&!letter&&table.Label==query.cells[rowIndex].Label&&!SameFieldContent(rows.Initial(rowIndex),result))
         throw new Exception("原单元格已变化，本格未填写");
       if(editOrigin!=null){
         if(editOrigin.dispatched||!originalIntact()||!SameFieldContent(editOrigin,result)||
            editOrigin.edit.find!=query.edit.find||editOrigin.edit.all!=query.edit.all)
           throw new Exception("原文、选区或输入框已变化，未替换");
         editOrigin=null;originalIntact=null;
       }
       if(RetryingRead&&(!CanCommit(token)||!retryAudio.Current()))throw new OperationCanceledException();
       retryAudio=null;
       preview=result;text=result.text;
       if(!revised&&!recoveryUsed){started=Environment.TickCount;until=DateTime.UtcNow.AddSeconds(60);}
       var frozen=result.FreezeDraft();
       intact=()=>preview==result&&text==result.text&&frozen();
     }
     // Never rewrite a time phrase in the user's text, field or title.
     string deadline=revised||recoveryUsed?"请在原期限内":"请在 60 秒内";
     var verb=query.append?(query.newLine?"另起一行追加":"追加"):preview.old.Length==0?"填入":"替换原有 "+preview.old.Length+" 字";
     var label=ReviewFieldName(preview.field.originalName??preview.field.name,preview.old);
     if(String.IsNullOrEmpty(label))label="唯一输入框";
     if(table!=null)label="单元格「"+table.Label+"」";
     if(query.edit!=null){
       var where=query.edit.Selection?"选区":preview.matches==1?"唯一匹配":"全部 "+preview.matches+" 处";
       prompt="本地编辑 · 「"+to.name+"」的"+label+" · "+where+"，每处 "+preview.length+" 字"+
         "\n"+deadline+"核对替换文字。不会按回车\n"+text;
     }else prompt=(rows!=null?"":sources!=null?"合并草稿 · 从"+sources.Names:(query.previous?query.Caption:"模型草稿")+" · 从「"+from.name+"」")+verb+"到"+
       ReturnName(query.relative)+"「"+to.name+"」的"+label+
       (table!=null?"\n用单行纯文本覆盖该单元格，不按回车。目标应用可能自动保存。":"\n不按回车。")+
       deadline+"核对以下 "+text.Length+" 字\n"+text;
     if(preview.AlreadyMatches)prompt="「"+to.name+"」的"+label+"内容已一致，本次只核对，不写入。\n"+deadline+"核对以下 "+text.Length+" 字\n"+text;
     if(letter)prompt=rows.Progress+" · 本机拟稿，只填写正文，不发送。邮件应用可能自动保存。\n"+prompt;
     else if(rows!=null)prompt=rows.Caption+"\n"+prompt;
     if(revised)prompt="已改口 · "+prompt;
     if(recoveryUsed)prompt="上次读取暂时失败，未写入。手动确认后重新核对一次。\n"+prompt;
     status.Text=prompt;
     pending=shown=new Reply{action="draftPreview",seq=token};
     button=preview.AlreadyMatches?"仅核对":query.append?"确认追加":preview.old.Length==0?"确认填写":"确认替换";
     Btn("approve").Content=button;
     Panel("controls",true);
     reviewingDraft=new DraftReview();
   }
   internal bool Displayed(){
     return shown!=null&&pending==shown&&shown.action=="draftPreview"&&shown.seq==seq&&
       intact!=null&&intact()&&prompt!=null&&status.Text==prompt&&Object.Equals(Btn("approve").Content,button);
   }
   internal bool Matches(SelectionPlan fresh){
     return preview!=null&&!preview.dispatched&&preview.text==text&&fresh.text==text&&
       preview.output==fresh.output&&SameFieldContent(preview,fresh);
   }
   static bool SameFieldContent(SelectionPlan prior,SelectionPlan fresh){
     return prior.label==fresh.label&&prior.offset==fresh.offset&&prior.length==fresh.length&&prior.matches==fresh.matches&&
       prior.old==fresh.old&&prior.fieldId.SequenceEqual(fresh.fieldId)&&
       (prior.targetNote==null)==(fresh.targetNote==null)&&SameTransferItem(prior.field,fresh.field);
   }
   internal async Task ConfirmWrite(int token){
     try{
       if(!Owns(token)||!Current(true)||preview==null||writing||preview.dispatched||!DraftText(text))
         throw new Exception("草稿预览已失效，未填写");
       app.arm(0);
       if(!Owns(token))return;
       var source=listener;
       int audio=source==null?0:source.InputEpoch;
       Func<bool> unchanged=()=>!changed&&intact()&&edits==inputChanges&&source==listener&&
         (source==null||audio==source.InputEpoch&&!source.Stopped&&!source.CatchingUp);
       var stamp=browserHost.inputStamp;
       var front=host.focus();uint baselineInput=stamp();
       if(front==IntPtr.Zero||!Bound(token)||!unchanged())throw new Exception("前台窗口不稳定，未填写");
       var landed=await host.preview(preview.field);
       if(token!=seq||draft!=this||paused||!busy)return;
       if(!unchanged()||!Current(true)||!landed()||!Bound(token))throw new Exception("窗口或输入已变化，未填写");
       var visible=BindDispatcherCheck(()=>token==seq&&Current(true)&&landed()&&Bound(token));
       // The original binding authorizes the write. Only its readback can
       // accept Classic Notepad adding a single unsaved marker.
       Shared dirtyNote=null;
       Func<bool> verifiedWindow=()=>dirtyNote==null?Current(true):
         Bound(token)&&snapshot.EditedNote(from,dirtyNote)&&SameWindow(dirtyNote,app.identity(to.handle))&&Bound(token);
       var bound=BindDispatcherCheck(()=>token==seq&&verifiedWindow());
       Func<bool> ownsInput=()=>host.focus()==front&&stamp()==baselineInput&&!host.pressed();
       writing=true;
       bool rejectedRead=false,earlierChanged=false;
       var commitCell=table==null?null:host.commitCell;
       if(table!=null&&commitCell==null)throw new InvalidOperationException("缺少单元格写入支持");
       var readback=table==null?host.readback:host.readCellValue;
       var ok=await WriteField(to.handle,token,true,current=>{
         Func<bool> valid=()=>current()&&unchanged()&&!Expired(Environment.TickCount)&&ownsInput()&&
           host.valid(dirtyNote??from)&&host.valid(dirtyNote??to)&&ownsInput()&&!Expired(Environment.TickCount)&&unchanged()&&current();
         if(!valid())throw new OperationCanceledException();
         Func<Func<bool>,bool> priorCurrent=check=>{
           if(rows==null||rows.Done==0)return true;
           try{
             if(rows.PriorCellsCurrent(host,letter?rows.Sheet:to,()=>valid()&&check()&&valid()))return true;
           }catch(Exception){/* A failed re-read cannot authorize another write. */}
           earlierChanged=true;return false;
         };
         if(!priorCurrent(visible)||!valid())return false;
         SelectionPlan fresh;
         try{fresh=Read();}
         catch(Exception ex){
           if(!TemporaryReadFailure(ex)||recoveryUsed||preview.dispatched||!valid()||!visible()||!valid())throw;
           rejectedRead=true;
           return false;
         }
         var freshIntact=fresh.FreezeDraft();
         if(!Matches(fresh)||!visible()||!valid())throw new OperationCanceledException();
         if(fresh.old!=preview.output){
           Func<bool> ready=()=>current()&&visible()&&valid()&&freshIntact();
           try{
             if(commitCell!=null)commitCell(preview,fresh,ready);
             else host.Commit(preview,fresh,ready,()=>current()&&unchanged()&&!Expired(Environment.TickCount)&&
               ownsInput()&&freshIntact()&&current());
           }
           catch{if(!preview.dispatched)throw;}
         }
         if(query.edit!=null&&preview.dispatched&&fresh.targetNote!=null&&SameWindow(from,to)&&
            !String.IsNullOrEmpty(to.name)&&to.name[0]!='*'&&current()&&unchanged()&&ownsInput()&&freshIntact()){
           var expected=CopyWindow(to);expected.name="*"+to.name;
           if(host.valid(expected))dirtyNote=expected;
         }
         // A provider can block in either call. Never read from an invalid
         // binding or accept the right value after ownership changed.
         Func<bool> readable=()=>valid()&&bound()&&valid()&&freshIntact();
         return readable()&&VerifyWrittenValue(preview.old,preview.output,()=>readback(fresh),readable)&&
           valid()&&freshIntact()&&(letter||priorCurrent(bound))&&valid()&&freshIntact();
       });
       if(token!=seq||draft!=this||paused||!busy)return;
       // WriteField has joined the worker and released its reservation.
       // Only a returned read failure can re-arm the original preview.
       if(rejectedRead&&!recoveryUsed&&!preview.dispatched&&pending==null&&confirmingWrite&&
          Current(true)&&landed()&&ownsInput()&&unchanged()&&Bound(token)&&CanCommit(token)){
         recoveryUsed=true;writing=confirmingWrite=false;
         ClearMarkers();
         await Present(token);
         return;
       }
       bool verified=ok&&verifiedWindow()&&ownsInput()&&unchanged()&&Bound(token)&&CanCommit(token);
       if(!Owns(token))return;
       if(!verified){
         End(earlierChanged?(letter?"无法再次核对报价，未填写邮件":preview.dispatched?
           "本格填写已发出，之前的单元格无法再次核对，请检查表格":"之前的单元格无法再次核对，本格未填写"):
           preview.dispatched?"填写可能已发出，无法核对结果，请检查目标窗口":"无法核对目标内容，未填写",verifyResult:preview.dispatched);
         return;
       }
       if(letter){
         End(rows.Progress+"，已"+(preview.AlreadyMatches?"核对":"填写并核对")+"「"+to.name+"」正文，未发送");return;
       }
       if(rows!=null){
         rows.Verified(rowIndex,preview);
         bool last=rows.Done==rows.Count;
         if(last&&rows.Letter==null){End("已逐格核对「"+to.name+"」的 "+rows.Count+" 个单元格，未按回车");return;}
         writing=confirmingWrite=false;
         ClearMarkers();
         try{
           var next=new DraftRequest(last?rows.LetterQuery():query.ForCell(rows.Done),null,sources);
           if(!Owns(token))return;
           if(!scope.Current()||!snapshot.Current()||!SameWindow(next.to,last?rows.Letter:to)||!SameWindow(next.from,from)||
              !unchanged()||!ownsInput()||!CanCommit(token))throw new OperationCanceledException();
           if(!Owns(token))return;
           next.text=last?rows.Body:rows.Value(rows.Done);
           draft=next;token=++seq;
           await next.Present(token);
         }catch(Exception){
           if(token==seq&&busy&&draft!=null&&draft.rows==rows)
             End(last?rows.Progress+"，邮件正文或窗口已变化，未填写邮件":"后续单元格或窗口已变化，已停止");
         }
         return;
       }
       var destination="「"+to.name+"」"+(table==null?"":"的"+table.Label);
       End(preview.AlreadyMatches?"已核对"+destination+"内容一致，未重复填写":"已填写并核对"+destination+"，未按回车");
     }catch(Exception ex){
       if(!Owns(token))return;
       End(preview!=null&&preview.dispatched||ex is TimeoutException?"填写可能已发出，请检查目标窗口":
         table==null?"窗口、输入框或原值已改变，未填写。请重新核对":"窗口、单元格或原值已改变，未填写。请重新核对",verifyResult:preview!=null&&preview.dispatched||ex is TimeoutException);
     }
   }
 }
 static DraftRequest draft;
 static async void ChangeDraft(DraftReview review,string text,bool voice){
   int token=seq;
   var old=draft;
   if(review==null||review!=reviewingDraft||old==null)return;
   review.changing=true;
   try{
     var next=old.query.Revise(text);
     if(next==null||!old.CanRevise(review,token,voice)){
       if(token==seq&&draft==old)End("未确认草稿改口，未填写。请重新指定回答或目标");
       return;
     }
     // Revoke the old button before any lookup can pump another click.
     var revisedTrail=next.relative==ReturnTo.None?null:windowTrail.RevisedDraft();
     reviewingDraft=null;pending=null;
     requestGeneration++;token=++seq;paused=false;cancelledOnPause=null;pausedView=null;
     if(old.query.relative!=ReturnTo.None)windowTrail=revisedTrail;
     Panel("controls",false);
     if(token!=seq||draft!=old||!busy||paused)return;
     CancelSpeech();
     if(!voice)input.Clear();
     if(token!=seq||draft!=old||!busy||paused)return;
     var replacement=new DraftRequest(next,old.answers,old.sources);
     if(token!=seq||draft!=old||!busy||paused)return;
     replacement.Inherit(old);
     draft=replacement;
     await replacement.Present(token);
   }catch(Exception){
     if(token==seq&&busy)End("草稿或目标已变化，未填写。请重新指定");
   }
 }
 static async Task PrepareDraft(int token){
   if(appHost==null||background!=null||afterTransfer||browserPage!=null||target==IntPtr.Zero)
     throw new Exception("请先切到来源窗口，再指定要填写的另一个窗口");
   if(draft==null){
     var query=DraftQuery.Parse(task);
     if(query==null)throw new Exception(DraftQuery.Multiple(task)&&TableQuery.Reserved(task)?
       "请分别指定两到三个来源，例如“分别提取「报价甲」和「报价乙」的价格，依次填到报价表的第2行第3列开始”":
       DraftQuery.Multiple(task)?"请分别指定两到三个来源，例如“分别总结「资料甲」和「资料乙」，合并后写入会议笔记”":
       TextEdit.Intent(task)?"请说“把选中的文字改成周五”或“把「明天」替换为「周五」”，一次编辑一处输入框":
       TableQuery.Reserved(task)?"请说“把刚才的回答填到报价表的第2行第3列”，一次只填一个单元格，不支持追加":
       "请说“总结当前页面，然后把摘要填到笔记的正文”，一次指定一个窗口");
     var before=new PageRead();
     var answer=requestedAnswer;
     if(query.previous)requestedAnswer=null;
     var created=new DraftRequest(query,answer);
     if(token!=seq||!busy||paused||draft!=null)return;
     if(!before.Valid(false)||before.command!=task)throw new Exception("核对窗口时指令或共享范围已变化，未读取页面");
     // No destination was resolved. No field was read or write started.
     // Keep only the answers, never the failed command or any approval.
     if(created.to==null){
       bool retain=created.snapshot.Current()&&before.Valid(false)&&answer.scope.Current()&&!answer.Expired;
       if(token!=seq||!busy||paused||draft!=null)return;
       End(retain?"未找到目标，未填写。可在原期限内重新指定窗口和要用的回答":"目标或来源已变化，未填写");
       if(retain&&seq==unchecked(token+1)&&!busy){
         answer.source=created.snapshot;
         recentAnswer=answer;
       }
       return;
     }
     draft=created;
   }
   var current=draft;
   if(!current.Owns(token)||!current.Current(true))throw new Exception("来源或目标窗口已变化，已停止");
   if(current.query.edit!=null||current.text!=null){await current.Present(token);return;}
   var sources=current.sources;
   if(sources!=null&&!sources.approved){sources.Offer(token,current);return;}
   var mode=Combo("vision").SelectedIndex;
   var launch=launchPage;
   var read=new PageRead(launch==null?(uint?)null:browserHost.inputStamp());
   if(launch!=null&&(!SameWindow(current.from,launch)||mode!=launchMode))
     throw new Exception("启动后的来源窗口已改变，未发送页面");
   status.Text=sources==null?"正在读取来源页面，生成待确认草稿…":sources.Progress;
   var source=sources==null?current.from:sources.CurrentSource;
   var work=appHost.inspect(source.handle,source.process,mode);
   if(!await ProviderReady(work,9000)){
     throw new Exception("读取来源页面超时，已停止");
   }
   var page=await work;
   if(token!=seq||draft!=current||!busy||paused)return;
   pausedView=current.snapshot;
   if(YieldToSpeech()||PossibleOnset()&&!await WaitForOnset(token))return;
   if(token!=seq||!busy||paused)return;
   if(!read.Valid()||!current.Current(true)||!read.Valid(false)||launch!=null&&launchPage!=launch)
     throw new Exception("模型、窗口、输入或共享方式已改变，未发送页面");
   if(sources!=null&&(!String.IsNullOrEmpty(page.image)||mode!=0||source!=sources.CurrentSource))
     throw new Exception("来源或读取方式已改变，未发送页面");
   if(page.controls.Count==0&&String.IsNullOrEmpty(page.image))throw new Exception("未读到页面内容，请核对共享方式");
   answerOnly=true;modelView=current.snapshot;pausedView=null;
   var permission=hostChannel==null?null:new HostPage(read);
   // Do not serialize the destination, the original field value, prior
   // requests, shared window list, or instructions for any later stage.
   var question=current.rows==null?current.query.question:current.query.question+
     "。只返回一个明确的结果，用单行纯文字保留原值及单位，不要加标题。若结果不唯一或不确定，请用 answer 说明原因。";
   var payload=new{seq,task=question,answerOnly=true,draftOnly=true,model=opt.model,
     observation=new{canWait=reloads<maxReloads,waits=reloads},
     controls=page.controls.Select(x=>new{x.id,x.kind,x.name,box=Region(x.rect,page.area)}),image=page.image};
   string line=json.Serialize(payload);page.image=null;
   await SendHostPage(line,token,permission);StartModelDeadline(token,watched:page,read:read);
 }
}
