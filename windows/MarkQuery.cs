using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

partial class Dive {
 // Treat the label as data. A location question can produce only an
 // annotation, even when the UI element happens to be a button.
 sealed class MarkQuery {
   internal string command,label,action;
   internal static MarkQuery Parse(string text){
     if(String.IsNullOrEmpty(text)||text.Length>128)return null;
     var raw=text.Trim().Replace(" ","").TrimEnd('。','！','!');
     var m=Regex.Match(raw,@"\A(?:请[你您]?|麻烦[你您]?)?(?:帮我|给我)?(?:(指出|指向|标出|圈出|箭头指向)(.+)|(?:把|将)(.+?)圈出来|(.+?)(?:在哪里|在哪儿|在哪)[？?]?)\z");
     if(!m.Success)return null;
     string label=m.Groups[2].Value+m.Groups[3].Value+m.Groups[4].Value;
     var quoted=Regex.Match(label,@"\A(?:“([^”]+)”|「([^」]+)」|""([^""]+)"")\z");
     if(quoted.Success)label=quoted.Groups[1].Value+quoted.Groups[2].Value+quoted.Groups[3].Value;
     if(!Regex.IsMatch(label,@"\A[\p{L}\p{Nd}][\p{L}\p{Nd}+#()（）_-]{0,63}\z")||
        SensitiveField(label)||EndpointInterrupt(label)||SpokenControl(label)!=""||IsResume(label)||
        Regex.IsMatch(label,@"然后|接着|之后|再|并|不对|说错了|改成|改为|换成|算了|(?:吗|么)$|^(?:它|这个|那个|这里|那里|刚才那个)$|^(?:不要|别|禁止|点击|点它|确认|提交|付款|支付|发送|删除|运行|打开|启动|输入|填写|切换|关闭麦克风|关麦)"))return null;
     string verb=m.Groups[1].Value;
     string mode=verb=="箭头指向"?"arrow":m.Groups[3].Success||verb=="圈出"||verb=="标出"?"circle":"point";
     return new MarkQuery{label=label,action=mode,command=(mode=="circle"?"圈出":mode=="arrow"?"箭头指向":"指出")+label};
   }
   internal Reply Match(List<Item> controls){
     var matches=controls.Where(i=>String.Equals((i.originalName??i.name??"").Replace(" ",""),label,StringComparison.OrdinalIgnoreCase)).ToArray();
     // A checkbox and its nested caption represent one location.
     var boxes=matches.Where(x=>x.kind=="CheckBox").ToArray();
     if(boxes.Length==1&&matches.All(x=>x==boxes[0]||x.kind=="Text"&&boxes[0].rect.Contains(x.rect)))matches=boxes;
     if(matches.Length!=1)return null;
     var item=matches[0];
     return new Reply{action=action,id=item.id,message="这里是「"+item.name+"」"};
   }
 }
 // A browser opened for a local annotation cannot fall through to the
 // model, a different application or the general-purpose action parser.
 static async Task MarkBrowserControl(int token,MarkQuery mark){
   var host=browserHost;var page=browserPage;
   var stamp=host.inputStamp();
   var work=host.inspect(page.handle,page.process);
   if(!await ProviderReady(work,9000)){
     if(token==seq)End("浏览器没有响应，请稍后再试");
     return;
   }
   var found=await work;
   if(token!=seq||!busy||paused)return;
   if(page!=browserPage||host!=browserHost||pinned||input.Text.Length!=0||host.inputStamp()!=stamp){
     End("浏览器或指令已改变，已停止标注");return;
   }
   if(!LaunchPageCurrent())return;
   var result=mark.Match(found.controls);
   if(result==null){End("未找到唯一的浏览器控件，请核对页面后重新指定");return;}
   view=found;result.seq=seq;Receive(json.Serialize(result),true);
 }
}
