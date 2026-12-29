param([Parameter(Mandatory)][string]$Binary)
$ErrorActionPreference='Stop'
$bytes=[IO.File]::ReadAllBytes($Binary)
if([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($bytes)).Replace('-','') -cne '3E61F0AE85A115D7354FE403928CD9397C05F82515FD919D5D6E57901A540E67'){throw 'Expected isolated rc.4 binary'}
Add-Type -AssemblyName PresentationFramework,System.Windows.Forms
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$t=[Reflection.Assembly]::Load($bytes).GetType('Dive',$true)
$monitors=@([Windows.Forms.Screen]::AllScreens|Sort-Object {$_.Bounds.Left})
if($monitors.Count -ne 2){throw 'Expected two monitors'}
$left,$right=$monitors[0].Bounds,$monitors[1].Bounds
if($left.Right -ne $right.Left -or $left.Top -ne $right.Top){throw 'Requires adjacent screens'}
function Wait-FlightFrame([int]$Ms){
 $frame=[Windows.Threading.DispatcherFrame]::new()
 $timer=[Windows.Threading.DispatcherTimer]::new()
 $timer.Interval=[TimeSpan]::FromMilliseconds($Ms)
 $timer.add_Tick({$timer.Stop();$frame.Continue=$false})
 $timer.Start()
 try{[Windows.Threading.Dispatcher]::PushFrame($frame)}finally{$timer.Stop()}
}
$bar=[Windows.Window]::new()
$bar.ShowActivated=$false
$bar.ShowInTaskbar=$false
$bar.Width=1
$bar.Height=1
$bar.Left=$left.Left+40
$bar.Top=$left.Top+40
try{
 $helper=[Windows.Interop.WindowInteropHelper]::new($bar)
 $bar.Opacity=0
 $bar.IsHitTestVisible=$false
 $bar.WindowStyle='None'
 $bar.Show()
 $handle=$helper.Handle
 $t.GetField('bar',$flags).SetValue($null,$bar)
 $t.GetField('hwnd',$flags).SetValue($null,$handle)
 $t.GetField('opt',$flags).GetValue($null).animations=1
 $a=[Windows.Point]::new($left.Right-440,$left.Top+225)
 $b=[Windows.Point]::new($right.Left+440,$right.Top+225)
 $t.GetField('previousTip',$flags).SetValue($null,$a)
 $t.GetField('tipTime',$flags).SetValue($null,[Environment]::TickCount)
 $front=$t.GetMethod('GetForegroundWindow',$flags)
 $origin=$front.Invoke($null,$null)
 $mouse=[Windows.Forms.Cursor]::Position
 foreach($goal in $b,$a){
  $rect=[Windows.Rect]::new($goal.X-2,$goal.Y-2,4,4)
  $ms=$t.GetMethod('Fly',$flags).Invoke($null,@($rect,0,900))
  Wait-FlightFrame 350
  $mid=$t.GetMethod('Tip',$flags).Invoke($null,$null)
  Wait-FlightFrame 730
  $trip=$t.GetField('travel',$flags).GetValue($null)
  $arrived=$t.GetMethod('PreviewArrived',$flags).Invoke($null,@($trip,$rect))
  $tip=$t.GetMethod('Tip',$flags).Invoke($null,$null)
  $stable=$origin -eq $front.Invoke($null,$null)
  $still=$mouse -eq [Windows.Forms.Cursor]::Position
  "flightMs=$ms mid=$mid tip=$tip arrived=$arrived focusStable=$stable mouseStable=$still"
  if(!$arrived -or !$stable -or !$still -or $mid.X -le $a.X -or $mid.X -ge $b.X){throw 'Cross-screen flight failed'}
 }
 'PASS independent cursor on both displays, stable focus and pointer at checks'
}catch{
 $_.Exception.GetBaseException().ToString()
 $_.ScriptStackTrace
 throw
}finally{
 $t.GetMethod('ClearCursor',$flags).Invoke($null,$null)
 $bar.Close()
}
