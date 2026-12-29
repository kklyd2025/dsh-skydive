# Hidden view, preview-only recognizer, text replies only. No native entry point.
param([Parameter(Mandatory=$true)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$bytes=[IO.File]::ReadAllBytes("$root/.scratch/reference-check/Skydive.exe")
$sha=[Security.Cryptography.SHA256]::Create()
try{
 if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -ne $BuildHash){throw 'Changed reference assembly'}
}finally{$sha.Dispose()}
Add-Type -AssemblyName PresentationFramework
$asm=[Reflection.Assembly]::Load($bytes)
$app=$asm.GetType('Dive',$true)
$speech=$asm.GetType('Offline',$true)
$flags=[Reflection.BindingFlags]'Static,NonPublic,Public'
function Set-DiveMember([string]$name,[object]$value){$app.GetField($name,$flags).SetValue($null,$value)}
function Get-DiveMember([string]$name){$app.GetField($name,$flags).GetValue($null)}
$bar=[System.Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText("$root/Bar.xaml"))
Set-DiveMember bar $bar
foreach($name in 'input','status','choose','send','detail'){Set-DiveMember $name ($bar.FindName($name))}
Set-DiveMember pinned $true
$wire=$app.GetMethod('WireVoice',$flags)
$receive=$app.GetMethod('Receive',$flags)
$pump=$app.GetMethod('LayoutPump',$flags)
$failed=0
$count=0
"assembly SHA256=$BuildHash"
foreach($kind in 'capture','started','backlog','停止','暂停','不要提交','clear','retired','replacement'){
 $engine=$speech.GetMethod('PreviewOnlyEngine',$flags).Invoke($null,@())
 try{
  $wire.Invoke($null,@($engine,$null,$false,$null))
  Set-DiveMember busy $true
  Set-DiveMember paused $false
  Set-DiveMember task '查看当前窗口'
  Set-DiveMember last ''
  $bar.FindName('status').Text='等待模型'
  $token=Get-DiveMember seq
  if($kind -eq 'started'){$engine.Started.Invoke($engine.Revision)}
  elseif($kind -eq 'backlog'){$engine.CaptureSignal.Invoke($true)}
  elseif($kind -in 'capture','retired','replacement'){$engine.CaptureSignal.Invoke($false)}
  elseif($kind -ne 'clear'){$engine.Transcript.Invoke($kind,$false,$engine.Revision)}
  if($kind -eq 'retired'){$engine.Interrupt($false)}
  if($kind -eq 'replacement'){Set-DiveMember requestGeneration ([int]((Get-DiveMember requestGeneration)+1))}
  $json=@{action='answer';seq=$token;message='模拟回复'} | ConvertTo-Json -Compress
  $receive.Invoke($null,@($json.PSObject.BaseObject,$false))
  $early=($bar.FindName('status').Text -eq '模拟回复')
  $pump.Invoke($null,@(45))
  $accepted=(Get-DiveMember last).Contains('模拟回复')
  $want=($kind -in 'clear','retired','replacement')
  $ok=$early -eq $want -and $accepted -eq $want -and !$bar.IsVisible
  if(!$ok){$failed++}
  $count++
  "kind=$kind displayedBeforeDispatcher=$early saved=$accepted expected=$want ok=$ok"
 }finally{
  $app.GetMethod('Stop',$flags).Invoke($null,@($false,$false))
  $app.GetMethod('Mute',$flags).Invoke($null,@())
  $engine.Dispose()
 }
}
"total=$count failed=$failed"
if($failed){exit 1}
