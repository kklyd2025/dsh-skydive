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
 static bool ReadSwitch(Item item,Action change=null,bool desired=false){
   object p;
   var el=item.element;
   if(el==null||item.kind!="CheckBox"||!el.Current.IsEnabled||el.Current.IsPassword||el.Current.IsOffscreen||
      el.Current.Name!=item.name||el.Current.ProcessId!=pid||!el.TryGetCurrentPattern(TogglePattern.Pattern,out p))
     throw new Exception("无法核对开关状态，已停止");
   var toggle=(TogglePattern)p;
   var state=toggle.Current.ToggleState;
   if(state!=ToggleState.On&&state!=ToggleState.Off)throw new Exception("开关状态不明确，已停止");
   bool current=state==ToggleState.On;
   if(change!=null&&current!=desired){
     change();
     toggle.Toggle();
   }
   return current;
 }
 // Only the initial read can toggle. Verification shares its deadline and
 // reservation, including when a provider stops responding after Toggle.
 static bool VerifySwitch(NavigationCall call,bool desired,Func<Action,bool> read,Func<bool> valid,Action wait,out bool already){
   Action check=()=>{if(!call.Current()||!valid())throw new OperationCanceledException();};
   check();
   already=read(()=>{check();call.Dispatch();})==desired;
   check();
   if(already)return true;
   for(int i=0;i<6;i++){
     wait();
     check();
     bool reached=read(null)==desired;
     check();
     if(reached)return true;
   }
   return false;
 }
 static async Task SetMarkedSwitch(Item x,bool desired,int token,Func<bool> validMark,Func<bool> landing){
   if(!confirmingWrite)throw new Exception("更改开关需要确认");
   if(validMark==null||!validMark())throw new Exception("标记目标已变化，请重新定位");
   var stamp=baseline;var handle=target;int process=pid;
   var call=navigating=new NavigationCall(label:"开关",landing:landing);
   bool already=false;
   Func<bool> valid=()=>token==seq&&busy&&confirmingWrite&&pid==process&&target==handle&&
     LastInput()==stamp&&GetForegroundWindow()==handle&&validMark()&&CanCommit(token);
   bool ok=await call.Run(()=>VerifySwitch(call,desired,change=>ReadSwitch(x,change,desired),
     valid,()=>System.Threading.Thread.Sleep(100),out already));
   if(token!=seq||!busy)return;
   if(!valid()||!call.Unedited()){End("开关标记或输入已变化，请核对结果");return;}
   if(!ok){End("未确认开关结果，请检查应用。未重复点击。");return;}
   navigating=null;
   FinishReference((already?"已是目标状态":"已核对")+" · "+x.name+(desired?" · 已开启":" · 已关闭"));
 }
}
