# A held decoder and a hidden search preview. No device, native decode,
# foreground sampling, launch, approval, model or desktop input.
param([Parameter(Mandatory=$true)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash,
      [switch]$Baseline)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$env:TEMP=$env:TMP=$env:TMPDIR="$root/.scratch"
$assembly=if($Baseline){'ownership-before.exe'}else{'reference-check/Skydive.exe'}
$bytes=[IO.File]::ReadAllBytes("$root/.scratch/$assembly")
$sha=[Security.Cryptography.SHA256]::Create()
try{
 if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -ne $BuildHash){throw 'Changed assembly'}
}finally{$sha.Dispose()}
Add-Type -AssemblyName PresentationFramework
# Block exclusively on the mock's worker. The final interruption inside
# Started always returns Feed before it can attempt native recognition.
Add-Type -TypeDefinition @'
using System;
using System.Reflection;
using System.Threading;
public sealed class CaptureBarrier : IDisposable {
  readonly ManualResetEventSlim decode=new ManualResetEventSlim();
  readonly ManualResetEventSlim ready=new ManualResetEventSlim();
  readonly ManualResetEventSlim finish=new ManualResetEventSlim();
  public readonly Action Before;
  public readonly Func<int> Clock=()=>100;
  public CaptureBarrier(object engine) {
    var t=engine.GetType();
    var window=t.GetField("ReadWindow",BindingFlags.Instance|BindingFlags.NonPublic);
    var empty=typeof(CaptureBarrier).GetMethod("Empty").MakeGenericMethod(window.FieldType.GetGenericArguments()[0]);
    window.SetValue(engine,Delegate.CreateDelegate(window.FieldType,empty));
    Before=()=>{if(!decode.Wait(8000))throw new TimeoutException("decode");};
    var start=t.GetField("Started");
    var prior=(Action<int>)start.GetValue(engine);
    start.SetValue(engine,new Action<int>(stamp=>{
      if(ready.IsSet){prior(stamp);return;}
      try{
        prior(stamp);
        ready.Set();
        if(!finish.Wait(8000))throw new TimeoutException("finish");
      }finally{t.GetMethod("Interrupt").Invoke(engine,new object[]{false});}
    }));
  }
  public static T Empty<T>(T previous){return default(T);}
  public void Decode(){decode.Set();if(!ready.Wait(4000))throw new TimeoutException("onset");}
  public void Release(){finish.Set();decode.Set();}
  public void Dispose(){finish.Dispose();ready.Dispose();decode.Dispose();}
}
'@
$asm=[Reflection.Assembly]::Load($bytes)
$app=$asm.GetType('Dive',$true)
$speech=$asm.GetType('Offline',$true)
$flags=[Reflection.BindingFlags]'Static,NonPublic,Public'
$ctor=$asm.GetType('Offline+CaptureQueue',$true).GetConstructors([Reflection.BindingFlags]'NonPublic,Instance') | Where-Object {$_.GetParameters().Length -eq 3}
function Set-DiveValue([string]$name,[object]$value){$app.GetField($name,$flags).SetValue($null,$value)}
function Get-DiveValue([string]$name){$app.GetField($name,$flags).GetValue($null)}
$bar=[System.Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText("$root/Bar.xaml"))
Set-DiveValue bar $bar
foreach($name in 'input','status','choose','send','detail'){Set-DiveValue $name ($bar.FindName($name))}
$box=$bar.FindName('input')
$bar.FindName('auto').IsChecked=$false
$pump=$app.GetMethod('LayoutPump',$flags)
function New-Preview {
 $box.Text='用必应搜索武汉地铁'
 $app.GetMethod('Submit',$flags).Invoke($null,@($null,$false,$false))
 if(!(Get-DiveValue pending) -or !$bar.FindName('status').Text.Contains('武汉地铁')){throw 'Missing search preview'}
 $box.Text='新草稿'
}
function New-LoudPacket([int]$ms){
 $frame=[byte[]]::new($ms*32)
 for($i=1;$i -lt $frame.Length;$i+=2){$frame[$i]=8}
 return ,$frame
}
$bad=$total=0
"assembly=$BuildHash"
foreach($case in 'before','after','late-start','final','uncertain','delayed','edit','lost-prefix','stop','pause','new-segment','split-10','split-20','split-50','knock-20'){
 $engine=$speech.GetMethod('PreviewOnlyEngine',$flags).Invoke($null,@())
 $gate=$queue=$null
 try{
  Set-DiveValue pinned $false
  $box.Clear()
  $app.GetMethod('WireVoice',$flags).Invoke($null,@($engine,$null,$false,$null))
  $gate=[CaptureBarrier]::new($engine)
  $queue=$ctor.Invoke(@($engine,$gate.Before,$gate.Clock))
  $stamp=$engine.Revision
  $split=$case -match '^(split|knock)-(\d+)$'
  if($split){$ms=[int]$Matches[2]}
  if($case -eq 'before'){New-Preview}
  if($split){$queue.Accept((New-LoudPacket $ms))}
  else{$queue.Accept((New-LoudPacket 100))}
  if($case -eq 'after'){$gate.Decode()}
  if($case -ne 'before'){New-Preview}
  $preview=Get-DiveValue pending
  if($split){
   if($case -like 'knock*'){$queue.Accept([byte[]]::new(32*$ms))}
   else{for($n=$ms;$n -lt 100;$n+=$ms){$queue.Accept((New-LoudPacket $ms))}}
  }elseif($case -ne 'after'){$gate.Decode()}
  switch($case){
   'final' {$engine.Transcript.Invoke('原话',$true,$stamp)}
   'uncertain' {$engine.Uncertain.Invoke('原话',$stamp)}
   'delayed' {$engine.DelayedReview.Invoke($stamp)}
   'edit' {$engine.Transcript.Invoke('改成上海天气',$true,$stamp)}
   'lost-prefix' {$engine.Transcript.Invoke('输入',$false,$stamp);$engine.Transcript.Invoke('点击提交',$true,$stamp)}
   'stop' {$engine.Transcript.Invoke('停止',$true,$stamp)}
   'pause' {$engine.Transcript.Invoke('暂停',$true,$stamp)}
   'new-segment' {$speech.GetMethod('SimulateBoundary',[Reflection.BindingFlags]'NonPublic,Instance').Invoke($engine,@())}
  }
  $pump.Invoke($null,@(70))
  $paused=Get-DiveValue paused
  $busy=Get-DiveValue busy
  $same=[object]::ReferenceEquals($preview,(Get-DiveValue pending))
  $waiting=$speech.GetProperty('OnsetQueued',[Reflection.BindingFlags]'NonPublic,Instance').GetValue($engine)
  $ok=!$bar.IsVisible -and $box.Text -eq '新草稿' -and !$engine.Stopped -and !$waiting
  if($case -in 'before','pause','new-segment'){$ok=$ok -and $busy -and $paused -and !$same}
  elseif($case -eq 'stop'){$ok=$ok -and !$busy -and !$same -and $bar.FindName('status').Text -eq '已停止'}
  else{$ok=$ok -and $busy -and !$paused -and $same -and $bar.FindName('status').Text.Contains('武汉地铁')}
  "case=$case busy=$busy paused=$paused samePreview=$same draftUnchanged=$($box.Text -eq '新草稿') ok=$ok"
  $total++
  if(!$ok){$bad++}
 }finally{
  $engine.Interrupt($false)
  if($gate){$gate.Release()}
  if($queue){$queue.Dispose()}
  if($gate){$gate.Dispose()}
  $app.GetMethod('Stop',$flags).Invoke($null,@($false,$false))
  $app.GetMethod('Mute',$flags).Invoke($null,@())
  $engine.Dispose()
 }
}
"cases=$total failed=$bad"
if($bad){exit 1}
