using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Text.RegularExpressions;
using System.Collections.Generic;

partial class Dive {
 sealed class MarkGroup{
   public string label,role;
   public int chosen;
   public int[][] ids;
   public Rect[] frames;
   public string[] names,kinds;
   public Rect area;
 }
 // Direction is relative to the last confirmed choice in this exact group.
 static int Neighbour(string command){
   var m=Regex.Match(Normal(command),@"^(?:请)?(?:帮我)?(?:再)?(?:点一下|点击|点|打开|选中|选择|选|切到|切换到|改点|改选|换成|换到)?(上|下)一(?:个|项|处)$");
   return !m.Success?0:m.Groups[1].Value=="上"?-1:1;
 }
 static int MarkIndex(Reference saved,string command){
   int n=Ordinal(command);
   if(n!=0)return n;
   int direction=Neighbour(command);
   if(saved==null||saved.group==null)return direction==0?0:10;
   int previous=saved.group.chosen;
   if(SwitchGoal(command).HasValue)return previous;
   if(previous==0)return 0;
   int index=previous+direction;
   return index>0?index:10;
 }
 static int Ordinal(string command){
   var m=Regex.Match(Normal(command),@"^(?:请)?(?:帮我)?(?:点一下|点击|点|打开|选中|选择|选|切到|切换到|改点|改选|换成|换到)?(?:第([一二两三四五六七八九十百零0-9]+)(?:个|项|处)?|([0-9]+)号|最后一个)$");
   if(!m.Success)return 0;
   if(!m.Groups[1].Success&&!m.Groups[2].Success)return -1;
   var digits=m.Groups[1].Value+m.Groups[2].Value;
   if(digits=="两")return 2;
   if(digits.Length!=1||digits=="0"||digits=="十"||digits=="百"||digits=="零")return 10;
   var value=digits[0];
   return value>='1'&&value<='9'?value-'0':"一二三四五六七八九".IndexOf(value)+1;
 }
 static Item[] Candidates(IEnumerable<Item> items,MarkGroup g){
   var clickable=new[]{"Button","TabItem","MenuItem","Hyperlink","RadioButton","CheckBox","ListItem","TreeItem"};
   return items.Where(i=>i.element!=null&&clickable.Contains(i.kind)&&
     (g.role==""||i.kind==g.role)&&(g.label==""||string.Equals(Normal(i.name),g.label,StringComparison.OrdinalIgnoreCase)))
     .OrderBy(i=>i.kind=="TabItem"?i.rect.Bottom:i.rect.Top).ThenBy(i=>i.rect.Left).ToArray();
 }
 static bool NumberTargets(string command,View found){
   var query=Regex.Replace(Normal(command).TrimEnd('?','!'),@"^预演[：:]?","");
   var match=Regex.Match(query,@"^(?:请)?(?:帮我)?(?:(?:圈出|指出|标出|指向|点一下|点击|打开|选择|点)(.+)|(.+?)(?:在哪里|在哪儿|在哪))$");
   if(!match.Success)return false;
   var label=(match.Groups[1].Value+match.Groups[2].Value).Trim('「','」','“','”','"');
   bool all=label.StartsWith("所有")||label.StartsWith("全部");
   var roles=new Dictionary<string,string>{{"标签页","TabItem"},{"选项卡","TabItem"},{"按钮","Button"},{"链接","Hyperlink"},{"复选框","CheckBox"}};
   string role="";
   if(all)label=label.Substring(2);
   if(all&&roles.ContainsKey(label)){role=roles[label];label="";}
   if(label.Length==0&&role=="")return false;
   var g=new MarkGroup{label=label,role=role,area=found.area};
   var options=Candidates(found.controls,g);
   if(options.Length==0&&role==""){
     foreach(var pair in roles)if(label.Length>pair.Key.Length&&label.EndsWith(pair.Key)){
       g.label=label.Substring(0,label.Length-pair.Key.Length);g.role=pair.Value;
       options=Candidates(found.controls,g);break;
     }
   }
   if(!all&&options.Length==1&&options[0].kind=="CheckBox"&&
      (!match.Groups[1].Success||Regex.IsMatch(query,@"^(?:请)?(?:帮我)?(?:标出|圈出|指出|指向)"))){
     var action=Regex.IsMatch(query,@"^(?:请)?(?:帮我)?(?:标出|圈出)")?"circle":"point";
     Receive(json.Serialize(new Reply{action=action,id=options[0].id,seq=seq,message="这里是「"+options[0].name+"」"}));
     return true;
   }
   if(!all&&options.Length<2)return false;
   if(options.Length==0){End("当前窗口没有可编号的匹配控件");return true;}
   if(options.Length>9){End("匹配超过九项，请缩小范围");return true;}
   if(options.Any(x=>x.name.Length>=90||!g.area.Contains(x.rect))||options.Select(x=>x.rect).Distinct().Count()!=options.Length){
     End("控件位置或名称无法区分，请缩小范围");return true;
   }
   g.ids=options.Select(x=>x.element.GetRuntimeId()).ToArray();
   if(g.ids.Any(ids=>ids==null||ids.Length==0)){End("无法核对控件身份");return true;}
   g.frames=options.Select(x=>x.rect).ToArray();
   g.names=options.Select(x=>x.name).ToArray();g.kinds=options.Select(x=>x.kind).ToArray();
   End("已标出 "+options.Length+" 处 · 说“点第一个”或输入编号加“号”");
   if(!pinned&&GetForegroundWindow()!=target)SetForegroundWindow(target);
   if(Bounds(target)!=g.area)throw new Exception("窗口已移动，请重新标出");
   ShowNumbers(g);
   indicated=new Reference{handle=target,process=pid,group=g,expires=DateTime.UtcNow.AddSeconds(90)};
   return true;
 }
 // WPF expands a selected header upward. Refresh the snapshot only after
 // verified selection, keeping identity, horizontal order and baseline exact.
 // A selected WPF header may expand symmetrically at the sides and on top.
 // Keep the baseline and horizontal center fixed. Never accept a translated tab.
 static bool TabHighlight(Rect was,Rect now,Rect area){
   return !now.IsEmpty&&area.Contains(now)&&now.Bottom==was.Bottom&&
     Math.Abs(now.Top-was.Top)<=4&&Math.Abs(now.Left-was.Left)<=2&&
     now.Left+now.Right==was.Left+was.Right;
 }
 static Rect? SingleTabFrame(Reference saved,Item clicked,Rect area){
   try{
     if(saved.kind!="TabItem"||saved.group!=null||saved.expires<=DateTime.UtcNow||
        saved.frame!=clicked.rect||saved.name!=clicked.name||!saved.runtime.SequenceEqual(clicked.element.GetRuntimeId())||
        Bounds(saved.handle)!=area)return null;
     var tab=Scan(saved.handle,saved.process).SingleOrDefault(x=>x.kind=="TabItem"&&x.name==saved.name&&
       x.element!=null&&saved.runtime.SequenceEqual(x.element.GetRuntimeId()));
     if(tab==null||!Selected(tab)||!TabHighlight(saved.frame,tab.rect,area)||Bounds(saved.handle)!=area)return null;
     return tab.rect;
   }catch(Exception){return null;}
 }
 static Rect[] TabFrames(Reference saved,Item clicked){
   try{
     var g=saved.group;
     if(g==null||Bounds(saved.handle)!=g.area)return null;
     var options=Candidates(Scan(saved.handle,saved.process),g);
     if(options.Length!=g.ids.Length||!Selected(clicked))return null;
     for(int i=0;i<options.Length;i++){
       var x=options[i];var was=g.frames[i];var now=x.rect;
       if(x.kind!=g.kinds[i]||x.name!=g.names[i]||!g.ids[i].SequenceEqual(x.element.GetRuntimeId()))return null;
       if(now!=was&&(x.kind!="TabItem"||!TabHighlight(was,now,g.area)))return null;
     }
     return options.Select(x=>x.rect).ToArray();
   }catch(Exception){return null;}
 }
 static Item MatchOrdinal(Reference saved,IEnumerable<Item> items,int number){
   var g=saved.group;
   if(g==null||number< -1||number==0||saved.expires<=DateTime.UtcNow||saved.handle!=target||saved.process!=pid||Bounds(saved.handle)!=g.area)return null;
   var options=Candidates(items,g);
   if(options.Length!=g.ids.Length||number>options.Length)return null;
   for(int i=0;i<options.Length;i++){
     var x=options[i];
     if(x.name!=g.names[i]||x.kind!=g.kinds[i]||x.rect!=g.frames[i]||!g.ids[i].SequenceEqual(x.element.GetRuntimeId()))return null;
   }
   return options[number<0?options.Length-1:number-1];
 }
 static void ShowNumbers(MarkGroup g){
   var scale=PresentationSource.FromVisual(bar).CompositionTarget.TransformFromDevice;
   var union=g.frames.Aggregate((a,b)=>Rect.Union(a,b));
   AvoidTarget(union);
   var area=Rect.Transform(union,scale);area.Inflate(14,14);
   var canvas=new Canvas();
   var blue=new SolidColorBrush(Color.FromRgb(47,116,227));
   for(int i=0;i<g.frames.Length;i++){
     var rect=Rect.Transform(g.frames[i],scale);
     double x=rect.Left-area.Left,y=rect.Top-area.Top;
     var outline=new Border{Width=rect.Width,Height=rect.Height,BorderBrush=blue,BorderThickness=new Thickness(2),CornerRadius=new CornerRadius(6)};
     Canvas.SetLeft(outline,x);Canvas.SetTop(outline,y);canvas.Children.Add(outline);
     var dot=new Border{Width=23,Height=23,Background=blue,BorderBrush=Brushes.White,BorderThickness=new Thickness(1.5),CornerRadius=new CornerRadius(12),
       Child=new TextBlock{Text=(i+1).ToString(),Foreground=Brushes.White,FontWeight=FontWeights.SemiBold,FontSize=13,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
     Canvas.SetLeft(dot,x-10);Canvas.SetTop(dot,y-10);canvas.Children.Add(dot);
   }
   markedArea=g.area;
   var w=marker=new Window{WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,
     Content=canvas,ShowActivated=false,ShowInTaskbar=false,Topmost=true,ResizeMode=ResizeMode.NoResize,
     Left=area.Left,Top=area.Top,Width=area.Width,Height=area.Height};
   PassThrough(w);w.Show();w.BeginAnimation(UIElement.OpacityProperty,Ease(0,1,160));
 }
}
