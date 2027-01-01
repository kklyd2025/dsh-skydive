using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;

partial class Dive {
 static volatile int inputChanges;
 internal static int SpeechInputId{get{return inputChanges;}}
 static void RecordInputChange(){
   inputChanges++;
   if(batch!=null)batch.Edited();
   if(reviewingDraft!=null&&draft!=null)draft.Edited();
   if(waitingFocus!=null&&focusWait!=null)focusWait.edits.Changed();
   if(waitingLaunch!=null)waitingLaunch.edits.Changed();
   if(busy&&!paused)switchEdits++;
 }
 // A WPF button normally clicks on release. The task may have changed
 // while the pointer or Space was down, even if the label is identical.
 sealed class ReviewGesture {
   readonly Button button;
   readonly Action use;
   sealed class Press {
     internal Key key;
     internal bool releasing;
     internal Func<bool> current;
   }
   Press held;
   readonly bool confirmOnRelease;
   internal ReviewGesture(Button button,Action use,bool confirmOnRelease=false){
     this.button=button;this.use=use;this.confirmOnRelease=confirmOnRelease;
   }
   // WPF may invoke on Enter down. Arm input monitoring only after the
   // matching release, using the approval snapshot captured on key down.
   internal void FinishEnter(bool eligible){
     var press=held;
     if(press==null||press.key!=Key.Enter||press.releasing)return;
     held=null;
     if(eligible&&press.current!=null&&press.current())use();
   }
   static bool Same(int[] copy,int[] value){
     return copy==null?value==null:value!=null&&copy.SequenceEqual(value);
   }
   static Func<bool> CaptureAction(){
     var a=pending;
     if(a==null)return ()=>pending==null;
     int serial=a.seq,id=a.id,window=a.window;
     string action=a.action,text=a.text,message=a.message;
     var box=a.box==null?null:a.box.ToArray();
     var end=a.end==null?null:a.end.ToArray();
     var search=a.search;var fill=a.previewFill;var range=a.previewRange;
     var goal=a.goal;var mode=a.editMode;var control=a.validControl;var scroll=a.browserScroll;
     var browser=a.validBrowser;var launch=a.launchLive;
     bool pointer=a.requiresPointer,local=a.localBrowser;
     return ()=>pending==a&&a.seq==serial&&a.id==id&&a.window==window&&a.action==action&&
       a.text==text&&a.message==message&&Same(box,a.box)&&Same(end,a.end)&&
       a.goal==goal&&a.editMode==mode&&a.validControl==control&&a.browserScroll==scroll&&
       a.validBrowser==browser&&a.launchLive==launch&&
       a.search==search&&a.previewFill==fill&&a.previewRange==range&&a.requiresPointer==pointer&&a.localBrowser==local;
   }
   Func<bool> Capture(){return CaptureFor(button);}
   internal static Func<bool> CaptureFor(Button button){
     var source=listener;
     var voice=new SpeechSource(source);
     int audio=source==null?0:source.InputEpoch;
     if(SpeechNotice.Waiting()||PossibleOnset())return null;
     var sameAction=CaptureAction();
     int token=seq,request=requestGeneration,choices=ChoiceRevision,process=pid,mode=Combo("vision").SelectedIndex,edits=inputChanges;
     var handle=target;var snapshot=view;var content=button.Content;
     string command=task,typed=input.Text,prompt=status.Text;
     var search=reviewingSearch;var heard=heardReview;var launch=waitingLaunch;var page=pageChange;var refresh=refreshReview;
     var application=applicationRequest;var writing=draft;var review=reviewing;var focus=waitingFocus;
     bool running=busy,waiting=paused,fixedWindow=pinned,controls=Shown("controls"),options=Shown("options");
     bool mouse=Shown("systemDrag"),consent=Check("systemDrag"),automatic=Check("auto");
     return ()=>button.IsEnabled&&Object.Equals(button.Content,content)&&seq==token&&requestGeneration==request&&
       ChoiceRevision==choices&&pid==process&&target==handle&&pinned==fixedWindow&&snapshot==view&&
       busy==running&&paused==waiting&&command==task&&input.Text==typed&&inputChanges==edits&&status.Text==prompt&&
       reviewingSearch==search&&heardReview==heard&&waitingLaunch==launch&&pageChange==page&&refreshReview==refresh&&
       applicationRequest==application&&draft==writing&&reviewing==review&&waitingFocus==focus&&
       controls==Shown("controls")&&options==Shown("options")&&mode==Combo("vision").SelectedIndex&&
       mouse==Shown("systemDrag")&&consent==Check("systemDrag")&&automatic==Check("auto")&&
       sameAction()&&voice.Current&&!SpeechNotice.Waiting()&&!PossibleOnset()&&(source==null||audio==source.InputEpoch);
   }
   internal void Begin(Key key){
     held=new Press{key=key,current=Capture()};
   }
   internal void Release(Key key){
     // An unmatched release cannot be treated as an accessibility invoke.
     if(held==null||held.key!=key)held=new Press{key=key};
     var done=held;done.releasing=true;
     // WPF releases mouse capture before raising Click in this same event.
     button.Dispatcher.BeginInvoke(new Action(()=>{if(held==done)held=null;}));
   }
   internal void Lost(Key key){
     if(held!=null&&held.key==key&&!held.releasing){held.current=null;Release(key);}
   }
   internal void Invoke(){
     if(confirmOnRelease)HandoffTrace.Mark("review-click");
     if(confirmOnRelease&&held!=null&&held.key==Key.Enter)return;
     var press=held;held=null;
     if(press!=null){
       if(press.current==null||!press.current())return;
     }else{
       // Automation and access keys can raise Click directly.
       var current=Capture();
       if(current==null||!current())return;
     }
     use();
   }
   internal void Bind(){
     button.PreviewMouseLeftButtonDown+=(s,e)=>{if(confirmOnRelease)HandoffTrace.Mark("review-down");Begin(Key.None);};
     button.PreviewMouseLeftButtonUp+=(s,e)=>Release(Key.None);
     button.LostMouseCapture+=(s,e)=>Lost(Key.None);
     button.PreviewKeyDown+=(s,e)=>{
       if(e.Key!=Key.Space&&e.Key!=Key.Enter)return;
       if(e.IsRepeat){e.Handled=true;return;}
       if(confirmOnRelease&&e.Key==Key.Enter){
         e.Handled=true;
         if(held==null&&Keyboard.Modifiers==ModifierKeys.None)Begin(Key.Enter);
         else if(held!=null)held.current=null;
         return;
       }
       Begin(e.Key);
     };
     button.PreviewKeyUp+=(s,e)=>{
       if(confirmOnRelease&&e.Key==Key.Enter){
         e.Handled=true;
         FinishEnter(button.IsVisible&&button.IsEnabled&&button.IsKeyboardFocused&&Keyboard.Modifiers==ModifierKeys.None);
       }else if(e.Key==Key.Space||e.Key==Key.Enter)Release(e.Key);
     };
     button.LostKeyboardFocus+=(s,e)=>{Lost(Key.Space);Lost(Key.Enter);};
     button.IsVisibleChanged+=(s,e)=>{if(!button.IsVisible&&held!=null)held.current=null;};
     button.Click+=(s,e)=>{if(button.IsVisible&&button.IsEnabled)Invoke();else held=null;};
   }
 }
}
