using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;

partial class Dive {
 // Expose a separate explicit submission operation for accessibility
 // clients which cannot synthesize keys. Setting the editor never sends.
 // A public read-only search can be approved by an accessibility client
 // only by echoing the exact prompt and its single-use review identity.
 sealed class SearchButton:Button {
   protected override AutomationPeer OnCreateAutomationPeer(){return new SearchPeer(this);}
   sealed class SearchPeer:ButtonAutomationPeer,IValueProvider {
     internal SearchPeer(Button owner):base(owner){}
     public override object GetPattern(PatternInterface kind){
       return kind==PatternInterface.Value?this:base.GetPattern(kind);
     }
     SearchApproval Active(){
       var review=reviewingSearch;
       return review!=null&&review.includePublicRead&&review.delivery==null&&review.Displayed()&&
         PublicLookup(review.search,true)&&pending!=null&&pending.search==review&&pending.localBrowser&&pending.action=="browser"&&pending.seq==seq&&
         busy&&!paused&&!filming&&!dismissing&&!pinned&&!Shown("options")&&listener==null&&
         Owner==Btn("approve")&&Owner.IsVisible&&Owner.IsEnabled&&bar.IsVisible&&
         bar.WindowState!=WindowState.Minimized&&!HostStopPending&&!review.redeemed?review:null;
     }
     public bool IsReadOnly {get{return Active()==null;}}
     public string Value {get{var review=Active();return review==null?"":review.receipt;}}
     public void SetValue(string value){
       var review=Active();
       if(review==null||value!=review.receipt)throw new InvalidOperationException("当前没有匹配的公开搜索");
       var current=ReviewGesture.CaptureFor((Button)Owner);
       if(current==null||!current()||Active()!=review)
         throw new InvalidOperationException("请重新核对当前搜索请求");
       review.redeemed=true;
       HandoffTrace.Mark("search-accessible");
       Confirm(true);
     }
   }
 }
 sealed class DraftButton:Button {
   protected override AutomationPeer OnCreateAutomationPeer(){return new DraftPeer(this);}
   sealed class DraftPeer:ButtonAutomationPeer,IValueProvider {
     internal DraftPeer(Button owner):base(owner){}
     public override object GetPattern(PatternInterface kind){
       return kind==PatternInterface.Value?this:base.GetPattern(kind);
     }
     public bool IsReadOnly {get{return !Available();}}
     public string Value {get{return String.Empty;}}
     bool Available(){
       return Owner==send&&send.IsEnabled&&send.IsVisible&&bar.IsVisible&&bar.WindowState!=WindowState.Minimized&&
         (input.IsFocused||input.IsKeyboardFocusWithin||send.IsKeyboardFocused)&&!input.IsReadOnly&&!String.IsNullOrWhiteSpace(input.Text)&&
         !busy&&!paused&&!filming&&!dismissing&&!Shown("options")&&!Shown("controls")&&
         pending==null&&listener==null;
     }
     public void SetValue(string value){
       if(!Available()||!String.Equals(value,input.Text,StringComparison.Ordinal))
          throw new InvalidOperationException("请先核对当前草稿");
       HandoffTrace.Mark("send-accessible");
       SendDraft();
     }
   }
 }
 static Button BindDraftButton(Button original){
   return ReplaceButton(original,new DraftButton(),"send");
 }
 static Button ReplaceButton(Button original,Button replacement,string name){
   var panel=(System.Windows.Controls.Panel)original.Parent;
   int index=panel.Children.IndexOf(original);

   var values=original.GetLocalValueEnumerator();
   while(values.MoveNext()){
     var entry=values.Current;
     if(!entry.Property.ReadOnly)replacement.SetValue(entry.Property,entry.Value);
   }
   replacement.Style=(Style)bar.FindResource(typeof(Button));
   if(name=="send")AutomationProperties.SetHelpText(replacement,"提交当前草稿。无障碍客户端可将完整草稿原样写入此发送按钮确认提交。");
   panel.Children.RemoveAt(index);
   bar.UnregisterName(name);
   panel.Children.Insert(index,replacement);
   bar.RegisterName(name,replacement);
   return replacement;
 }
}
