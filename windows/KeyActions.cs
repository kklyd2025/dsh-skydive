using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

partial class Dive {
 // No platform shortcuts, arbitrary virtual keys, clipboard or macros.
 static readonly Dictionary<string,ushort[]> keyPlans=BuildKeyPlans();
 static Dictionary<string,ushort[]> BuildKeyPlans(){
   var keys=new Dictionary<string,ushort>{
     {"enter",13},{"escape",27},{"tab",9},{"left",37},{"up",38},{"right",39},{"down",40},{"backspace",8},
     {"home",36},{"end",35},{"pageup",33},{"pagedown",34},{"f3",114},{"f6",117},
     {"ctrl",17},{"shift",16},{"alt",18},{"a",65},{"f",70},{"l",76},{"t",84}
   };
   const string allowed="enter tab escape left up right down backspace home end pageup pagedown f3 f6 "+
     "shift+tab shift+f3 shift+left shift+right shift+up shift+down shift+home shift+end "+
     "ctrl+a ctrl+f ctrl+l ctrl+t ctrl+tab ctrl+shift+tab ctrl+home ctrl+end ctrl+left ctrl+right "+
     "ctrl+shift+left ctrl+shift+right alt+left alt+right";
   return allowed.Split(' ').ToDictionary(x=>x,x=>x.Split('+').Select(k=>keys[k]).ToArray());
 }
 // x64 INPUT contains an eight-byte-aligned union sized for MOUSEINPUT.
 [StructLayout(LayoutKind.Explicit,Size=40)]
 struct KeyStroke {
   [FieldOffset(0)]public uint type;
   [FieldOffset(8)]public ushort key;
   [FieldOffset(12)]public uint flags;
 }
 [DllImport("user32.dll",SetLastError=true)]
 static extern uint SendInput(uint count,KeyStroke[] inputs,int size);
 static KeyStroke Stroke(ushort key,bool up){
   return new KeyStroke{type=1,key=key,flags=(up?2u:0u)|(key>=33&&key<=40?1u:0u)};
 }
 static void SendKeyPlan(string text,Func<bool> allowed,Func<KeyStroke[],uint> send){
   ushort[] keys;
   if(text==null||!keyPlans.TryGetValue(text,out keys))throw new Exception("不支持该按键组合");
   var batch=keys.Select(k=>Stroke(k,false)).Concat(keys.Reverse().Select(k=>Stroke(k,true))).ToArray();
   if(!allowed())throw new OperationCanceledException();
   uint sent=send(batch);
   if(sent==batch.Length)return;
   // If the OS accepted only a prefix, release only the still-held keys.
   // Never repeat a key-down to recover a failed dispatch.
   if(sent>0&&sent<batch.Length){
     int held=Math.Min((int)sent,batch.Length-(int)sent);
     var release=keys.Take(held).Reverse().Select(k=>Stroke(k,true)).ToArray();
     if(send(release)!=release.Length)throw new Exception("按键释放未确认，请检查修饰键状态");
   }
   throw new Exception("按键未完整发送，请核对应用状态。未自动重试。");
 }
 // Focus may block in another process. Cancellation after focus must
 // prevent the key batch, but never suppress a partial batch's key-ups.
 static void FocusAndSend(NavigationCall call,string plan,Func<bool> current,Action focus,
   Func<bool> focused,Func<KeyStroke[],uint> send){
   if(!current())throw new OperationCanceledException();
   call.BeginFocus();
   focus();
   SendKeyPlan(plan,()=>{
     if(!call.Current()||!current()||!focused()||!current())return false;
     call.DispatchKeys();
     return true;
   },send);
 }
 static bool KeysReleased(string plan){
   ushort[] keys;
   return plan!=null&&keyPlans.TryGetValue(plan,out keys)&&
     new[]{16,17,18,91,92}.All(k=>GetAsyncKeyState(k)>=0)&&keys.All(k=>GetAsyncKeyState(k)>=0);
 }
}
