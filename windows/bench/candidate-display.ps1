param([Parameter(Mandatory)][string]$Binary,[Parameter(Mandatory)][string]$Digest)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms
$bytes=[IO.File]::ReadAllBytes($Binary)
if([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($bytes)).Replace('-','') -cne $Digest){throw 'Binary changed'}
$asm=[Reflection.Assembly]::Load($bytes)
$point=$asm.GetType('Dive+POINT',$true)
$type=$asm.GetType('Dive+DragDisplays',$true)
$capture=$type.GetMethod('Capture',[Reflection.BindingFlags]'Static,NonPublic')
$current=$type.GetMethod('Current',[Reflection.BindingFlags]'Instance,NonPublic')
$displays=@([Windows.Forms.Screen]::AllScreens|Sort-Object {$_.Bounds.Left})
if($displays.Count -ne 2){throw 'Requires two adjacent displays'}
$a,$b=$displays[0].Bounds,$displays[1].Bounds
$top=[Math]::Max($a.Top,$b.Top)
$bottom=[Math]::Min($a.Bottom,$b.Bottom)-1
if($a.Right -ne $b.Left -or $bottom -le $top){throw 'Expected a shared vertical edge'}
"Display bounds $a $b binary=$Digest"
function New-DisplayProbePoint([int]$X,[int]$Y){
 $p=[Activator]::CreateInstance($point)
 $p.x=$X
 $p.y=$Y
 $p
}
$paths=@()
foreach($edge in @($true,$false)){
 foreach($y in @($top,$bottom,[int](($top+$bottom)/2))){
  $p=New-DisplayProbePoint $(if($edge){$a.Right-1}else{$a.Left}) $y
  $q=New-DisplayProbePoint $(if($edge){$b.Left}else{$b.Right-1}) ($top+$bottom-$y)
  $paths+=,(($p,$q))
  $paths+=,(($q,$p))
 }
}
$timer=[Diagnostics.Stopwatch]::StartNew()
$proc=[Diagnostics.Process]::GetCurrentProcess()
for($n=1;$n -le 1000;$n++){
 foreach($path in $paths){
  $layout=$capture.Invoke($null,$path)
  if(!$layout -or !$current.Invoke($layout,$path)){throw "Cross-screen layout rejected $n"}
  if($current.Invoke($layout,($path[1],$path[0])) -or $current.Invoke($layout,$path)){throw 'Invalidated endpoint revived'}
 }
 if($n%250 -eq 0){
  $proc.Refresh()
  "round=$n ms=$($timer.ElapsedMilliseconds) handles=$($proc.HandleCount) privateBytes=$($proc.PrivateMemorySize64)"
 }
}
"PASS $($paths.Count*1000) cross-screen path captures, live layout rechecks and stale endpoint rejection, no pointer input"
