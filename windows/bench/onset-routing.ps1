# Replay the callback order from onset-replay.ps1. Hidden draft and search
# preview only. No active window, recognizer, launcher, input or approval.
param([switch]$Baseline,[Parameter(Mandatory=$true)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash,
      [ValidatePattern('^windows-onset-(direct|queued)-[a-z]+-[0-9]+\.log$')][string]$Log='windows-onset-direct-before-01.log')
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$folder=if($Baseline){'onset-baseline'}else{'reference-check'}
$bytes=[IO.File]::ReadAllBytes("$root/.scratch/$folder/Skydive.exe")
$sha=[Security.Cryptography.SHA256]::Create()
try{
 if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -ne $BuildHash){throw 'Changed reference assembly'}
}finally{$sha.Dispose()}
Add-Type -AssemblyName PresentationFramework
$asm=[Reflection.Assembly]::Load($bytes)
$app=$asm.GetType('Dive',$true)
$speech=$asm.GetType('Offline',$true)
$static=[Reflection.BindingFlags]'Static,NonPublic,Public'
$instance=[Reflection.BindingFlags]'Instance,NonPublic,Public'
function Set-DiveMember([string]$name,[object]$value){$app.GetField($name,$static).SetValue($null,$value)}
function Get-DiveMember([string]$name){$app.GetField($name,$static).GetValue($null)}
function Test-Result([string]$name,[bool]$ok){
 if(!$ok){$script:bad++}
 $script:total++
 "case=$name ok=$ok"
}
$bar=[System.Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText("$root/Bar.xaml"))
Set-DiveMember bar $bar
foreach($name in 'input','status','choose','send','detail'){Set-DiveMember $name ($bar.FindName($name))}
$bar.FindName('auto').IsChecked=$false
$box=$bar.FindName('input')
$wire=$app.GetMethod('WireVoice',$static)
$submit=$app.GetMethod('Submit',$static)
$pump=$app.GetMethod('LayoutPump',$static)
$candidate=$speech.GetMethod('UpdateCandidate',$instance)
$commit=$app.GetMethod('CanCommit',$static)
$bad=$total=$rows=0
$lines=[IO.File]::ReadAllLines("$root/test-output/$Log")
$liveOrder=$lines -contains 'mode=queued'
if(!$liveOrder -and $lines -notcontains 'mode=direct'){throw 'Expected replay log'}
"build=$BuildHash input=$Log"
foreach($line in $lines){
 if($line -notmatch '^noise=(0|480) packetMs=(10|20|50) onsetMs=([0-9,]*) startedMs=([^ ]+) partials=([^ ]+) finals=用百度搜索上海天气@([0-9]+)#0 '){continue}
 $rows++
 $noise=$Matches[1];$ms=$Matches[2];$signals=$Matches[3];$onsets=$Matches[4];$words=$Matches[5]
 $events=@()
 if($liveOrder){
  if(!$signals -or $signals.Split(',').Count -ne $onsets.Split(',').Count){throw 'Missing producer signal'}
  foreach($point in $signals.Split(',')){$events+=@{at=[int]$point;signal=$true}}
 }
 foreach($point in $onsets.Split(',')){
  if($point -notmatch '^([0-9]+)#0$'){throw 'Unexpected segment revision'}
  $events+=@{at=[int]$Matches[1];word=''}
 }
 foreach($point in $words.Split('|')){
  if($point -notmatch '^([\u4e00-\u9fff]+)@([0-9]+)#0$'){throw 'Unexpected partial'}
  $events+=@{at=[int]$Matches[2];word=$Matches[1]}
 }
 # Windows PowerShell doesn't resolve a hashtable key as a sort property.
 $timeline=@($events | Sort-Object {$_.at})
 $previous=-1
 foreach($event in $timeline){
  if($event.at -lt $previous){throw 'Unordered callback replay'}
  $previous=$event.at
 }
 if(($timeline | Where-Object {$_.word} | Select-Object -Last 1).word -ne '用百度搜索上海天气'){throw 'Wrong last partial'}
 "noise=$noise packetMs=$ms eventMs=$(($timeline | ForEach-Object {$_.at}) -join ',')"
 foreach($order in 'pumped','queued','typed','uncertain','control'){
  $engine=$speech.GetMethod('PreviewOnlyEngine',$static).Invoke($null,@())
  try{
   Set-DiveMember pinned $true
   $box.Text='草稿'
   $wire.Invoke($null,@($engine,$null,$false,[Func[int]]{42}))
   $stamp=$engine.Revision
   $replacement=$null
   foreach($entry in $timeline){
    if($entry.signal){$engine.CaptureSignal.Invoke($false)}
    elseif(!$entry.word){
     if(!$liveOrder -and !$replacement){$engine.CaptureSignal.Invoke($false)}
     $engine.Started.Invoke($stamp)
    }else{
     $engine.Transcript.Invoke([string]$entry.word,$false,$stamp)
    }
    if($order -ne 'queued'){$pump.Invoke($null,@(12))}
    if($entry.word -eq '用百度搜索' -and $order -in 'typed','uncertain'){
     Set-DiveMember pinned $false
     $box.Text='用必应搜索武汉地铁'
     $submit.Invoke($null,@($null,$false,$false))
     $replacement=Get-DiveMember pending
     if(!$replacement -or !$bar.FindName('status').Text.Contains('武汉地铁')){throw 'Missing typed preview'}
     $box.Text='草稿'
    }
    if($entry.word -eq '用百度搜索' -and $order -eq 'control'){$engine.Transcript.Invoke('停止',$false,$stamp)}
   }
   if($order -eq 'uncertain'){$engine.Uncertain.Invoke('用百度搜索上海天气',$stamp)}
   else{$engine.Transcript.Invoke('用百度搜索上海天气',$true,$stamp)}
   $pump.Invoke($null,@(55))
   $ok=!$bar.IsVisible -and !$engine.Stopped
   if($order -in 'typed','uncertain'){
    $ok=$ok -and [object]::ReferenceEquals($replacement,(Get-DiveMember pending)) -and
       !(Get-DiveMember paused) -and $box.Text -eq '草稿' -and $bar.FindName('status').Text.Contains('武汉地铁')
   }elseif($order -eq 'control'){
    $ok=$ok -and $box.Text -eq '草稿' -and !(Get-DiveMember busy) -and $bar.FindName('status').Text -eq '已停止'
   }else{
    $ok=$ok -and $box.Text -eq '草稿用百度搜索上海天气' -and !(Get-DiveMember busy)
    if($ok){
     Set-DiveMember pinned $false
     $box.Text=$box.Text.Substring(2)
     $submit.Invoke($null,@($null,$true,$false))
     $ok=$null -ne (Get-DiveMember pending) -and $bar.FindName('status').Text.Contains('上海天气') -and
       $bar.FindName('status').Text.Contains('百度') -and $bar.FindName('approve').Content -eq '确认搜索'
    }
   }
   Test-Result "$noise-$ms-$order" $ok
  }finally{
   $app.GetMethod('Stop',$static).Invoke($null,@($false,$false))
   $app.GetMethod('Mute',$static).Invoke($null,@())
   $engine.Dispose()
  }
 }
}
if($rows -ne 6){throw 'Incomplete replay transcripts'}
foreach($kind in 'rising','knock','retired','newRequest','clear'){
 $engine=$speech.GetMethod('PreviewOnlyEngine',$static).Invoke($null,@())
 try{
  Set-DiveMember pinned $true
  $wire.Invoke($null,@($engine,$null,$false,$null))
  $request=Get-DiveMember requestGeneration
  $choices=$app.GetProperty('ChoiceRevision',$static).GetValue($null)
  if($kind -ne 'clear'){$candidate.Invoke($engine,@($true,0,$request,$choices))}
  if($kind -eq 'knock'){$candidate.Invoke($engine,@($false,0,$request,$choices))}
  if($kind -eq 'retired'){$engine.Interrupt($false)}
  if($kind -eq 'newRequest'){Set-DiveMember requestGeneration ([int]($request+1))}
  $allowed=$commit.Invoke($null,@((Get-DiveMember seq)))
  Test-Result "worker-$kind" ($allowed -eq ($kind -ne 'rising'))
 }finally{$app.GetMethod('Mute',$static).Invoke($null,@());$engine.Dispose()}
}
"rows=$rows cases=$total failed=$bad"
if($bad){exit 1}
