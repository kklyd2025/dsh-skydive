using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
partial class Dive {
 static readonly System.Collections.Generic.List<DispatcherTimer> visibleTimers=
   new System.Collections.Generic.List<DispatcherTimer>();
 static void WhileVisible(DispatcherTimer timer,FrameworkElement owner=null){
   owner=owner??bar;
   visibleTimers.Add(timer);
   owner.IsVisibleChanged+=delegate{if(owner.IsVisible)timer.Start();else timer.Stop();};
   bar.Closed+=delegate{timer.Stop();visibleTimers.Remove(timer);};
   if(owner.IsVisible)timer.Start();
 }
 static Border pill,detail;
 static Grid strip;
 static double requestedWidth=240;
 static int? micMovedAt;
 static bool MicClickAllowed(bool listening,int? moved,int now){
   return listening||!moved.HasValue||unchecked((uint)(now-moved.Value))>=350;
 }
 static void MicClick(){
   if(!MicClickAllowed(listener!=null,micMovedAt,Environment.TickCount))return;
   Voice();
 }
 static double DraftWidth(){
   if(input.Text.Length==0)return 240;
   if(input.Text.Length>160)return 392;
   var font=new Typeface(input.FontFamily,input.FontStyle,input.FontWeight,input.FontStretch);
   var text=new FormattedText(input.Text,System.Globalization.CultureInfo.CurrentUICulture,
     input.FlowDirection,font,input.FontSize,Brushes.Black,VisualTreeHelper.GetDpi(input).PixelsPerDip);
   return Math.Min(392,Math.Max(240,Math.Ceiling(text.WidthIncludingTrailingWhitespace)+96));
 }
 // Each listener writes only its own meter, even if an old capture
 // callback resumes after the next listener has started.
 sealed class VoiceMeter {
   internal volatile float level;
   internal void Publish(float value){level=value;}
 }
 static volatile VoiceMeter voiceMeter=new VoiceMeter();
 static float voiceLevel{get{return voiceMeter.level;}set{voiceMeter.level=value;}}
 static void Caption(string text){
   var box=(Border)bar.FindName("live");
   if(!Shown("live")){
     Panel("live",true);
     box.RenderTransform=new TranslateTransform();
     AlignBubbles();
     box.RenderTransform.BeginAnimation(TranslateTransform.YProperty,Ease(-5,0,160));
     box.BeginAnimation(UIElement.OpacityProperty,Ease(0,1,150));
   }
   ((TextBlock)bar.FindName("transcript")).Text=text;
   ((ScrollViewer)bar.FindName("speechTail")).ScrollToEnd();
 }
 static void Meter(){
   var meter=(StackPanel)bar.FindName("meter");
   for(int i=0;i<11;i++)meter.Children.Add(new Border{Width=2,Height=3,Margin=new Thickness(1,0,1,0),CornerRadius=new CornerRadius(1),Background=new SolidColorBrush(Color.FromRgb(49,67,95)),VerticalAlignment=VerticalAlignment.Center});
   var clock=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(55)};
   var levels=new double[6];
   var previous=voiceMeter;
   clock.Tick+=delegate{
     if(!meter.IsVisible)return;
     var source=voiceMeter;
     if(source!=previous){Array.Clear(levels,0,levels.Length);previous=source;}
     for(int k=5;k>0;k--)levels[k]=levels[k-1];
     levels[0]=Math.Min(1,source.level);
     for(int i=0;i<11;i++){
       var item=(Border)meter.Children[i];var k=Math.Abs(i-5);
       item.BeginAnimation(FrameworkElement.HeightProperty,Ease(item.ActualHeight,3+levels[k]*(18-k*2),85));
     }
   };
   meter.IsVisibleChanged+=delegate{
     if(meter.IsVisible)clock.Start();else{clock.Stop();Array.Clear(levels,0,levels.Length);}
   };
 }
 static bool AnimateBar{get{return opt.animations==1||opt.animations!=2&&SystemParameters.ClientAreaAnimation;}}
 static DoubleAnimation Ease(double from,double to,int ms){
   return new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(AnimateBar?ms:0)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
 }
 static bool resultVisible;
 static int clarifyAt=-1;
 static bool dismissing;
 static int visibilityTicket;
 static void ResetDismissal(){
   visibilityTicket++;dismissing=false;
   var stack=(Grid)bar.FindName("stack");
   stack.BeginAnimation(UIElement.OpacityProperty,null);
   stack.RenderTransform=Transform.Identity;
   stack.IsHitTestVisible=true;
 }
 static async void DismissBar(){
   if(!bar.IsVisible||dismissing)return;
   if(!AnimateBar){HideBar();return;}
   int ticket=++visibilityTicket;
   dismissing=true;
   // Stop input and native actions immediately. Only the visual exit waits.
   Stop();Mute();
   var stack=(Grid)bar.FindName("stack");
   stack.IsHitTestVisible=false;
   stack.RenderTransform=new TranslateTransform();
   stack.RenderTransform.BeginAnimation(TranslateTransform.YProperty,Ease(0,-7,135));
   stack.BeginAnimation(UIElement.OpacityProperty,Ease(stack.Opacity,0,130));
   await System.Threading.Tasks.Task.Delay(145);
   if(ticket!=visibilityTicket||!dismissing||!bar.IsVisible)return;
   bar.Hide();ResetDismissal();Panel("options",false);ResizePill(240);
 }
 static void ResizePill(double width){
   if(pill==null||requestedWidth==width)return;
   requestedWidth=width;
   micMovedAt=Environment.TickCount;
   // Settle the send target in the same layout pass as the draft. An
   // animated expansion can put the mic under a just-pressed send icon.
   if(input.Text.Length!=0){
     pill.BeginAnimation(FrameworkElement.WidthProperty,null);
     pill.Width=width;
     return;
   }
   pill.BeginAnimation(FrameworkElement.WidthProperty,Ease(pill.Width,width,180));
 }
 static void Appear(bool takeFocus=true){
   if(strip==null)return;
   strip.RenderTransform.BeginAnimation(TranslateTransform.YProperty,Ease(-9,0,240));
   strip.BeginAnimation(UIElement.OpacityProperty,Ease(0,1,170));
   ResizePill(DraftWidth());if(takeFocus)input.Focus();SyncDisplay();
 }
 static bool Shown(string n){return ((FrameworkElement)bar.FindName(n)).Visibility==Visibility.Visible;}
 // Activity can precede the first transcript by seconds on cold start.
 // Offer cancellation only. An onset is never text or consent to act.
 sealed class SpeechLead {
   internal int generation,request,choices,posted;
   internal Offline.SpeechPulse pulse;
   internal long order;
   internal Func<int> ticks;
   internal bool Current(Offline engine){
     return engine!=null&&engine.SameCapture(generation)&&request==requestGeneration&&choices==ChoiceRevision&&
       (pulse==null?unchecked((uint)(ticks()-posted))<3200:pulse.Recent());
   }
 }
 static SpeechLead speechLead;
 static bool CanStopSpeech(){
   if(speechLead!=null&&!speechLead.Current(listener))speechLead=null;
   return listener!=null&&(speechLead!=null||provisionalCaption||latestPartial.Length!=0||speechActing||queuedFinal!=null||heardReview!=null);
 }
 static void SyncDisplay(){
   if(pill==null||!bar.IsVisible||dismissing)return;
   UpdateBarContent();
 }
 static void ExpireFileUndo(){
   // Submit clears unrelated offers and advances the generation before input.Clear redraws the bar.
   if(fileUndo!=null&&!fileUndo.Current(false)&&!(FileOrder.Undo(task)&&fileUndo.Current(true)))fileUndo=null;
 }
 static void UpdateBarContent(){
   if(pending!=null&&pending.proposal!=null&&pending.proposal.Expired())End("共享确认已超时，未切换窗口");
   if(AgentRunning&&agentTask.excerpt!=null&&!agentTask.excerpt.Live())agentTask.excerpt=null;
   if(AgentRunning&&agentTask.Expired)End("补充时间已过，请重新指定任务。");
   if(waitingDetail!=null&&!waitingDetail.Live())ExpireDetail();
   if(heardReview!=null&&!heardReview.Current())ForgetHeard();
   if(foundFiles!=null&&!foundFiles.Current())foundFiles=null;
   ExpireFileUndo();
   if(fileOrder!=null&&fileOrder.Expired())End("文件整理已超时或来源已变化，未操作");
   if(transfer!=null&&(paused||pending==transfer.preview)&&!transfer.Current(Environment.TickCount))
     End("文件投放已超时或输入、来源已改变，请重新指定");
   if(reviewingSearch!=null&&reviewingSearch.Expired(Environment.TickCount))
     End("搜索确认已超时，未发送搜索词");
   if(waitingLaunch!=null&&waitingLaunch.Expired())
     End("窗口核对已超时，未继续操作");
   if(waitingFocus!=null&&focusWait!=null&&focusWait.Expired(Environment.TickCount))
     End("等待切换窗口已超时，未继续操作");
   if(reviewingApp!=null&&reviewingApp.Expired())
     End("打开应用的确认已超时，未启动");
   if(pageChange!=null&&pageChange.Expired())
     End("页面核对已超时，未继续操作");
   if(refreshReview!=null&&refreshReview.Expired())
     End("重新查看已超时，未发送新页面");
   if(windowNumbers!=null&&!windowNumbers.Current)
     End("等待已超时，请重新指定窗口");
   bool edit=input.Text.Length>0;
   bool options=Shown("options");
   bool confirm=Shown("controls");
   if(busy||options||confirm||edit||listener!=null||windowNumbers!=null)CloseGuide(false);

   // An ambiguous mute must remain visible next to the editable draft, even
   // if the task just ended or the user deletes the last draft character.
   bool warnMute=!busy&&listener!=null&&status.Text.StartsWith(muteWarning,StringComparison.Ordinal);
   if((edit||warnMute&&latestPartial.Length==0)&&Shown("live"))Panel("live",false);
   if(!warnMute&&!edit&&!busy&&!options&&!confirm&&!resultVisible&&listener!=null&&!Shown("live"))Caption(VoiceCaption);
   bool listen=Shown("live");
   bool asking=AgentRunning&&agentTask.missing!=null;
   bool active=busy&&!asking&&!confirm&&!options&&!listen&&windowNumbers==null;
   bool stoppable=busy||CanStopSpeech();
   input.CaretBrush=stoppable&&!edit?Brushes.Transparent:Brushes.Black;
   bool show=asking||options||confirm||windowNumbers!=null||warnMute||(!listen&&!busy&&resultVisible&&(!edit||draftingVoice||clarifyAt==seq||NeedsResultCheck()));
   if(edit&&paused&&busy&&!options&&windowNumbers==null)show=false;
   send.Margin=new Thickness(0,0,edit&&stoppable?5:0,0);
   // Stop cancels the task. Closing an open mic must remain a separate
   // choice even during a preview, a confirmation or a running task.
   bool showSend=edit&&(!busy||paused);
   if(showSend!=Shown("send")||stoppable!=Shown("stop"))micMovedAt=Environment.TickCount;
   Panel("stop",stoppable);Panel("mic",!stoppable||listener!=null);Panel("send",showSend);
   Panel("header",options);
   Panel("status",!options&&(!listen||confirm||warnMute));
   if(active!=Shown("activity")){
     Panel("activity",active);
     if(active){
       var activity=(StackPanel)bar.FindName("activity");
       activity.RenderTransform=new TranslateTransform();
       AlignBubbles();
       activity.RenderTransform.BeginAnimation(TranslateTransform.YProperty,Ease(-5,0,185));
       activity.BeginAnimation(UIElement.OpacityProperty,Ease(0,1,175));
     }
   }
   if(active){
     var caption=(TextBlock)bar.FindName("progress");var line=status.Text.Split('\n')[0];
     if(route.Length>1&&leg<route.Length)line=(leg+1)+" / "+route.Length+"   "+line;
     if(modelDeadline!=null){
       uint seconds=unchecked((uint)(Environment.TickCount-modelStartedAt))/1000;
       if(seconds>=2)line="等待模型 "+seconds+" 秒 · "+line;
     }
     if(caption.Text!=line){caption.Text=line;caption.BeginAnimation(UIElement.OpacityProperty,Ease(.4,1,140));}
   }
   ExecutionTrail.Paint(active,show&&!options);
   if(show!=Shown("detail")){
     Panel("detail",show);
     if(show){
       detail.RenderTransform=new TranslateTransform();
       detail.RenderTransform.BeginAnimation(TranslateTransform.YProperty,Ease(-6,0,180));
       detail.BeginAnimation(UIElement.OpacityProperty,Ease(0,1,160));
     }
   }
 }
 static void OptionsPanel(){
   if(busy)Stop();
   Mute();resultVisible=false;Panel("options",true);SyncDisplay();
 }
 static void Motion(){
   // A display can disappear and return between rendering ticks, with
   // the same pixel coordinates and even the same monitor handle.
   var cursorOwner=System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(bar).Handle);
   if(cursorOwner!=null)cursorOwner.AddHook((IntPtr h,int message,IntPtr wp,IntPtr lp,ref bool handled)=>{
     if(message==0x007e)InvalidateCursorLayout(); // WM_DISPLAYCHANGE
     return IntPtr.Zero;
   });
   Meter();
   pill=(Border)bar.FindName("pill");strip=(Grid)bar.FindName("strip");detail=(Border)bar.FindName("detail");
   var icon=(Grid)bar.FindName("bloom");
   var bloom=((TransformGroup)icon.RenderTransform).Clone();
   icon.RenderTransform=bloom;
   var shape=(System.Windows.Shapes.Path)icon.Children[0];
   var start=System.Diagnostics.Stopwatch.StartNew();
   var frame=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(33)};
   frame.Tick+=delegate{
     if(!icon.IsVisible)return;
     double time=start.Elapsed.TotalSeconds;
     var outline=new StreamGeometry();
     using(var path=outline.Open()){
       for(int i=0;i<120;i++){
         double angle=i*Math.PI/60;
         // Outer envelope of eight overlapping round petals.
         double offset=Math.IEEERemainder(angle+.06*Math.Sin(time*3),Math.PI/4);
         double y=6.96*Math.Sin(offset);
         double radius=6.96*Math.Cos(offset)+Math.Sqrt(35.4-y*y)+.12*Math.Sin(3*angle+time*3.4);
         var point=new Point(13+radius*Math.Cos(angle),13+radius*Math.Sin(angle));
         if(i==0)path.BeginFigure(point,true,true);else path.LineTo(point,true,true);
       }
     }
     outline.Freeze();shape.Stretch=Stretch.None;shape.Data=outline;
   };
   icon.IsVisibleChanged+=delegate{if(icon.IsVisible&&AnimateBar)frame.Start();else frame.Stop();};
   var spin=new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(5800)){RepeatBehavior=RepeatBehavior.Forever};
   var pulse=new DoubleAnimation(.94,1,TimeSpan.FromMilliseconds(580)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}};
   icon.IsVisibleChanged+=delegate{
     bool run=icon.IsVisible&&AnimateBar;
     bloom.Children[1].BeginAnimation(RotateTransform.AngleProperty,run?spin:null);
   bloom.Children[0].BeginAnimation(ScaleTransform.ScaleXProperty,run?pulse:null);
   bloom.Children[0].BeginAnimation(ScaleTransform.ScaleYProperty,run?pulse:null);
   };
   input.TextChanged+=delegate{
     if(input.Text.Length>0){
       if(CanStopSpeech())Stop();
       resultVisible=false;
       if(busy&&!paused)Pause("正在输入新指令");
     }
     ResizePill(DraftWidth());SyncDisplay();
   };
   strip.MouseEnter+=delegate{Btn("close").IsHitTestVisible=true;Btn("close").BeginAnimation(UIElement.OpacityProperty,Ease(Btn("close").Opacity,1,90));};
   strip.MouseLeave+=delegate{Btn("close").IsHitTestVisible=false;Btn("close").BeginAnimation(UIElement.OpacityProperty,Ease(Btn("close").Opacity,0,180));};
   pill.PreviewMouseRightButtonUp+=(s,e)=>{e.Handled=true;OptionsPanel();};
   BindGrip();
   strip.MouseLeftButtonDown+=DragBar;
   bar.SizeChanged+=delegate{
     if(!moved||!bar.IsVisible||homeTop.HasValue)return;
     var work=DockWork(hwnd);
     bar.Top=PlaceFeedback(work,freeTop,bar.ActualHeight);
   };
   strip.SizeChanged+=delegate{AlignStrip();};
   ((FrameworkElement)bar.FindName("activity")).SizeChanged+=delegate{AlignBubbles();};
   ((FrameworkElement)bar.FindName("live")).SizeChanged+=delegate{AlignBubbles();};
   bar.Activated+=delegate{if(!busy&&!pinned)RememberApp();};
   bar.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.OemComma&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;OptionsPanel();}};
   var watch=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(75)};
   watch.Tick+=delegate{
     if(!bar.IsVisible)return;
     if((!busy||waitingLaunch!=null)&&!pinned&&!followingSpeech){
       RememberApp();
       var review=waitingLaunch;
       if(review!=null&&review.webQuestion&&!review.checking&&review.ReviewVisible()){
         var front=GetForegroundWindow();
         if(front!=hwnd)review.ObserveFront(front==recent&&Eligible(front)?WindowIdentity(front):null,Environment.TickCount);
       }
     }
     if(refreshReview!=null)refreshReview.CheckReturn(Environment.TickCount);
     if(WatchingAnswer)WatchAnswer();
     WatchWriteTail();
     if(draft!=null)draft.WatchPreview();
     SyncDisplay();
   };WhileVisible(watch);
 }
}
