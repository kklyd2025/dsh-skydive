using System;
using System.Windows.Automation;
using System.Threading.Tasks;
using System.Text.RegularExpressions;

partial class Dive {
 static bool? SwitchGoal(string text){
   var s=Regex.Replace(Normal(text),@"^(?:请)?(?:帮我)?","");
   if(Regex.IsMatch(s,@"^(?:(?:打开|开启|勾选)它|把它(?:打开|开启|勾选))$"))return true;
   if(Regex.IsMatch(s,@"^(?:(?:关掉|关闭|取消勾选)它|把它(?:关掉|关闭|取消勾选))$"))return false;
   return null;
 }
 static bool ReadSwitch(Item item,Func<bool> changeIf=null,bool desired=false){
   object p;
   var el=item.element;
   if(el==null||item.kind!="CheckBox"||!el.Current.IsEnabled||el.Current.IsPassword||el.Current.IsOffscreen||
      el.Current.Name!=item.name||el.Current.ProcessId!=pid||!el.TryGetCurrentPattern(TogglePattern.Pattern,out p))
     throw new Exception("无法核对开关状态，已停止");
   var toggle=(TogglePattern)p;
   var state=toggle.Current.ToggleState;
   if(state!=ToggleState.On&&state!=ToggleState.Off)throw new Exception("开关状态不明确，已停止");
   bool current=state==ToggleState.On;
   if(changeIf!=null&&current!=desired){
     if(!changeIf())throw new OperationCanceledException();
     toggle.Toggle();
   }
   return current;
 }
 static async Task SetMarkedSwitch(Item x,bool desired,int token){
   if(!confirmingWrite)throw new Exception("更改开关需要确认");
   var reference=indicated;
   bool already=await Task.Run(()=>ReadSwitch(x,()=>token==seq&&busy&&reference==indicated&&
      reference.expires>DateTime.UtcNow&&LastInput()==baseline&&GetForegroundWindow()==target,desired))==desired;
   for(int i=0;i<6&&token==seq&&busy;i++){
     if(!already)await Task.Delay(100);
     if(token!=seq||!busy)return;
     bool ok=already||await Task.Run(()=>ReadSwitch(x))==desired;
     if(token!=seq||!busy)return;
     if(ok){
       confirmingWrite=false;
       End((already?"已是目标状态":"已核对")+" · "+x.name+(desired?" · 已开启":" · 已关闭"));return;
     }
   }
   if(token==seq&&busy)End("未确认开关结果，请检查应用。未重复点击。");
 }
}
