using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Markup;
using Path=System.IO.Path;

partial class Dive {
 static int guideIndex;
 static bool offeredGuide;
 static Window guideWindow;
 static Grid guideRoot;
 static string GuideMarker {get{return Path.Combine(Path.GetDirectoryName(pref),"guide-v1.done");}}
 static bool SpeechInstalled {get{return SpeechAssets.Portable?!voiceNeedsRepair&&VoiceComplete(SpeechAssets.Root):
   File.Exists(Path.Combine(SpeechAssets.Root,"libvosk.dll"))&&File.Exists(Path.Combine(SpeechAssets.Root,"python.txt"))&&
   Directory.Exists(Path.Combine(SpeechAssets.Root,"vosk-model-small-cn-0.22"));}}
 static void BindGuide(){Btn("guideOpen").Click+=delegate{OpenGuide();};}
 static void FirstGuide(){
   if(offeredGuide||File.Exists(GuideMarker)||Environment.GetCommandLineArgs().Any(a=>a.StartsWith("--verify-")||a.EndsWith("-check")||a=="--sidebar-host"))return;
   OpenGuide();
 }
 static Button GuideButton(string key){return (Button)guideRoot.FindName(key);}
 static void OpenGuide(bool test=false){
   if(busy||listener!=null||Shown("controls")||windowNumbers!=null||guideWindow!=null)return;
   offeredGuide=true;Panel("options",false);
   using(var res=typeof(Dive).Assembly.GetManifestResourceStream("Guide.xaml"))guideRoot=(Grid)XamlReader.Load(res);
   double size=Math.Min(540,Math.Min(SystemParameters.WorkArea.Width,SystemParameters.WorkArea.Height)-30);
   guideWindow=new Window{Title="Skydive Plus",Width=size,Height=size,WindowStyle=WindowStyle.None,
     ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterScreen,Topmost=true,ShowInTaskbar=false,
     AllowsTransparency=true,Background=Brushes.Transparent,Content=new Viewbox{Child=guideRoot}};
   guideRoot.Clip=new RectangleGeometry(new Rect(0,0,540,540),20,20);
   guideWindow.Closed+=delegate{if(art!=null)art.Children.Clear();art=null;guideWindow=null;guideRoot=null;};
   guideWindow.PreviewKeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Escape){e.Handled=true;CloseGuide(true);}};
   guideRoot.MouseLeftButtonDown+=(s,e)=>{if(e.LeftButton==System.Windows.Input.MouseButtonState.Pressed)guideWindow.DragMove();};
   GuideButton("next").Click+=delegate{if(guideIndex==4)CloseGuide(true);else GuidePage(guideIndex+1);};
   GuideButton("back").Click+=delegate{if(guideIndex>0)GuidePage(guideIndex-1);};
   GuideButton("skip").Click+=delegate{CloseGuide(true);};
   GuidePage(0);
   if(!test){guideWindow.Owner=bar;guideWindow.Show();}
 }
 static void CloseGuide(bool remember){
   if(guideWindow==null)return;
   guideWindow.Close();
   if(remember){
     try{Directory.CreateDirectory(Path.GetDirectoryName(pref));File.WriteAllText(GuideMarker,"1");}
     catch(IOException){status.Text="无法保存引导进度";resultVisible=true;}
     catch(UnauthorizedAccessException){status.Text="无法保存引导进度";resultVisible=true;}
     if(bar.IsVisible)input.Focus();
   }
 }
 static Color Ink(string s){return (Color)ColorConverter.ConvertFromString(s);}
 static SolidColorBrush Paint(string s){return new SolidColorBrush(Ink(s));}
 static Canvas art;
 static T Put<T>(T e,double x,double y) where T:FrameworkElement{
   Canvas.SetLeft(e,x);Canvas.SetTop(e,y);art.Children.Add(e);return e;
 }
 static Border GuideTile(double x,double y,double w,double h,double r,string color,bool shadow=false){
   var b=new Border{Width=w,Height=h,CornerRadius=new CornerRadius(r),Background=Paint(color)};
   if(shadow)b.Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=26,ShadowDepth=8,Direction=270,Opacity=.23,Color=Ink("#111428")};
   return Put(b,x,y);
 }
 static TextBlock Words(string text,double x,double y,double w,double font,string color){
   return Put(new TextBlock{Text=text,FontSize=font,Width=w,Foreground=Paint(color),TextAlignment=TextAlignment.Center},x,y);
 }
 static void CursorArt(double x,double y){
   var arrow=Put(new System.Windows.Shapes.Path{Data=Geometry.Parse("M1,4 Q0,0 4,1 L27,11 Q31,13 27,15 L17,18 L13,28 Q11,31 9,27 Z"),Fill=Paint("#172033"),Stroke=Brushes.White,StrokeThickness=2,StrokeLineJoin=PenLineJoin.Round},x,y);
   var tr=new TranslateTransform();arrow.RenderTransform=tr;
   tr.BeginAnimation(TranslateTransform.XProperty,Ease(48,0,720));tr.BeginAnimation(TranslateTransform.YProperty,Ease(34,0,720));
 }
 static void Island(string text,double y,bool stop){
   GuideTile(149,y,242,40,20,"#F5FBFCFF",true);
   Words(text,161,y+9,180,15,"#253044");
   GuideTile(354,y+6,28,28,14,"#212A3F");
   if(stop)GuideTile(364,y+16,8,8,2,"#FFFFFF");
   else Words("↑",354,y+5,28,18,"#FFFFFF");
 }
 static void Scene(int i){
   if(art!=null)art.Children.Clear();
   art=(Canvas)guideRoot.FindName("art");art.Children.Clear();
   if(i==0||i==1){
     Island(i==0?"把天空调成落日色":"标出调色板的位置",35,true);
     GuideTile(65,109,410,286,16,"#ECF5F7FF",true);
     for(int n=0;n<3;n++)GuideTile(82+12*n,124,7,7,4,"#AFB6C9");
     Words("Studio    /    湖畔",168,119,204,12,"#485268");
     var lake=GuideTile(79,146,300,192,9,"#514A94");
     lake.Background=new LinearGradientBrush(new GradientStopCollection{
       new GradientStop(Ink("#687BC0"),0),new GradientStop(Ink("#F9A190"),.42),new GradientStop(Ink("#FFDB9E"),.59),new GradientStop(Ink("#C688A5"),.60),new GradientStop(Ink("#4E5285"),1)},90);
     if(i==0&&AnimateBar){
       var dawn=new[]{"#426DC2","#75BAE2","#CDF2FF","#709BC2","#354B82"};
       var stops=((LinearGradientBrush)lake.Background).GradientStops;
       for(int n=0;n<stops.Count;n++){
         var sunset=stops[n].Color;stops[n].Color=Ink(dawn[n]);
         stops[n].BeginAnimation(GradientStop.ColorProperty,new ColorAnimation(sunset,TimeSpan.FromMilliseconds(900)){
           BeginTime=TimeSpan.FromMilliseconds(640)});
       }
     }
     GuideTile(244,192,52,52,27,"#FFFFE4");
     Action<string,string> ridge=(path,c)=>Put(new System.Windows.Shapes.Path{Data=Geometry.Parse(path),Fill=Paint(c)},79,146);
     ridge("M0,59 L38,74 74,54 98,69 118,82 154,95 174,113 0,113Z","#8D6A90");
     ridge("M300,37 L262,66 245,71 223,94 197,104 167,114 300,114Z","#695886");
     ridge("M0,86 L35,97 55,94 95,108 119,116 0,116Z","#373D6A");
     for(int n=0;n<13;n++)GuideTile(263-((n*7)%15),264+5*n,8+(n*13)%22,1.6,1,"#99FFE8BE");
     ridge("M300,132 L258,145 243,154 198,161 179,187 175,192 291,192 Q300,192 300,183Z","#242F54");
     ridge("M0,141 L35,143 64,159 80,163 98,184 115,192 9,192 Q0,192 0,183Z","#303966");
     var colors=new[]{"#657AC6","#FD9986","#FFC582","#52416B"};
     for(int n=0;n<4;n++)GuideTile(407,155+47*n,32,32,16,colors[n]);
     var ring=GuideTile(402,197,42,42,21,"#00000000");ring.BorderThickness=new Thickness(2);ring.BorderBrush=Paint("#E86F54");
     if(i==1){var mark=GuideTile(393,141,60,203,23,"#00000000");mark.BorderThickness=new Thickness(2);mark.BorderBrush=Paint("#1464F4");}
     CursorArt(426,220);
   }else if(i==2){
     GuideTile(27,82,486,188,16,"#D3D9E5",true);
     string[] rows={"QWERTYUIOP","ASDFGHJKL","ZXCVBNM"};
     for(int j=0;j<3;j++)for(int k=0;k<rows[j].Length;k++){
       int x=38+(10-rows[j].Length)*23+47*k,y=93+j*42;
       GuideTile(x,y,41,36,7,"#F6F8FD");Words(rows[j][k].ToString(),x,y+8,41,14,"#48526A");
     }
     var hot=activeHot>=0&&activeHot<3?HotName(activeHot):"DSH 侧边栏";
     int left=38;
     foreach(var key in hot.Split('+')){
       int width=key.Trim()=="Space"?298:hot.Contains("+")?78:464;
       var cap=GuideTile(left,219,width,39,8,"#DDEBFF");cap.BorderBrush=Paint("#3385EE");cap.BorderThickness=new Thickness(2);
       Words(key.Trim(),left,228,width,14,"#244594");left+=width+5;
     }
   }else if(i==3){
     Island("打开设置，然后向下滚动",79,true);
     for(int n=0;n<39;n++){
       double h=8+Math.Abs(Math.Sin(n*.45)*Math.Cos(n*.22))*99;
       var wave=GuideTile(99+n*9,202-h/2,5,h,3,"#F2FFFFFF");
       if(AnimateBar){
         var zoom=new ScaleTransform(1,1);wave.RenderTransformOrigin=new Point(.5,.5);wave.RenderTransform=zoom;
         zoom.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(.38,1,TimeSpan.FromMilliseconds(340+17*(n%11))){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever});
       }
     }
   }else{
     GuideTile(234,76,72,72,36,"#DAF5F8FF",true);
     Put(new System.Windows.Shapes.Path{Data=Geometry.Parse("M0,0 L32,0 32,24 Q29,38 16,44 Q3,38 0,24Z"),Fill=Paint("#314B84")},254,91);
     Put(new System.Windows.Shapes.Path{Data=Geometry.Parse("M0,8 L6,14 18,0"),Stroke=Brushes.White,StrokeThickness=3,StrokeLineJoin=PenLineJoin.Round},261,104);
     Island("正在操作…",175,true);CursorArt(371,198);
   }
   art.BeginAnimation(UIElement.OpacityProperty,Ease(.35,1,230));
 }
 static void GuidePage(int page){
   guideIndex=page;Scene(page);
   var hot=activeHot>=0&&activeHot<3?HotName(activeHot):"DSH 侧边栏";
   string[] titles={"欢迎使用 Skydive Plus","从当前窗口开始","随时呼出浮条","说话也能操作","随时停下，放心开始"};
   string[] captions={"先输入“打开浏览器”，在本机打开空白页。\n这条指令无需配置模型 API。",
     "复杂任务需要在 DSH 中配置可用的模型服务。\n任务和控件名称可能发给模型，截图可在设置中选择。",
     (hot.Contains("+")?"按 "+hot+"，或点击 DSH 侧边栏图标。":"点击 DSH 侧边栏的 Skydive 图标。")+"\n右键浮条可修改快捷键。",
     (SpeechInstalled?"点击麦克风并确认后，语音在本机转成文字。":"点麦克风可下载中文语音组件，约 55 MB。")+"\n本地指令直接处理，复杂任务的转写会发给模型。",
     "点击停止按钮"+(stopHot?"或按 Ctrl + Alt + Esc":"")+"，可中断后续操作。\n执行前核对确认提示，已完成的操作会保留。"};
   ((TextBlock)guideRoot.FindName("heading")).Text=titles[page];
   ((TextBlock)guideRoot.FindName("caption")).Text=captions[page];
   GuideButton("next").Content=page==4?"开始使用":page==0?"开始了解":"继续";
   GuideButton("back").Visibility=page==0?Visibility.Hidden:Visibility.Visible;
   var dots=(StackPanel)guideRoot.FindName("dots");dots.Children.Clear();
   for(int i=0;i<5;i++)dots.Children.Add(new Border{CornerRadius=new CornerRadius(3),Margin=new Thickness(3,0,3,0),Width=i==page?17:5,Height=5,Background=Paint(i==page?"#28365A":"#D1D5DF")});
 }
 static void VerifyGuide(){
   string dir=Path.Combine(SpeechAssets.Output,"guide-check");Directory.CreateDirectory(dir);
   pref=Path.Combine(dir,Guid.NewGuid().ToString("N"),"settings.json");
   opt.animations=2;activeHot=0;stopHot=true;
   Action<string> click=key=>GuideButton(key).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   input.Text="草稿";OpenGuide(true);
   for(int i=0;i<5;i++){
     if(guideWindow==null||guideWindow.IsVisible||guideIndex!=i||listener!=null||busy)throw new Exception("state");
     guideRoot.Measure(new Size(540,540));guideRoot.Arrange(new Rect(0,0,540,540));guideRoot.UpdateLayout();LayoutPump(80);
     var bitmap=new RenderTargetBitmap(1080,1080,192,192,PixelFormats.Pbgra32);bitmap.Render(guideRoot);
     var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
     using(var file=File.Create(Path.Combine(dir,"step-"+(i+1)+".png")))png.Save(file);
     if(i==1){click("back");if(guideIndex!=0)throw new Exception("back");click("next");}
     click("next");
   }
   offeredGuide=false;FirstGuide();
   if(guideWindow!=null||!File.Exists(GuideMarker))throw new Exception("completion");
   OpenGuide(true);click("skip");
   if(guideWindow!=null||input.Text!="草稿")throw new Exception("draft");
   busy=true;OpenGuide(true);if(guideWindow!=null)throw new Exception("busy");
   File.Delete(GuideMarker);Directory.Delete(Path.GetDirectoryName(pref));
   Console.WriteLine("PASS guide 5 pages, back, finish, reopen, skip, draft, busy, voiceAssets="+SpeechInstalled);
 }
}

