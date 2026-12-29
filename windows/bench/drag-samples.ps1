# Timed in-memory receiver only. Never run Main or resolve any native target.
param([Parameter(Mandatory=$true)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash,[switch]$Lifecycle)
$ErrorActionPreference='Stop'
$bytes=[IO.File]::ReadAllBytes("$PSScriptRoot/../../.scratch/reference-check/Skydive.exe")
$sha=[Security.Cryptography.SHA256]::Create()
try{
 if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -ne $BuildHash){throw 'Changed reference assembly'}
}finally{$sha.Dispose()}
$asm=[Reflection.Assembly]::Load($bytes)
$type=$asm.GetType('Dive+DragProbe',$true)
function Measure-SimulatedPath([int]$ms){
 $probe=[Activator]::CreateInstance($type,$true)
 $clock=[Diagnostics.Stopwatch]::StartNew()
 $null=$probe.Play($ms).GetAwaiter().GetResult()
 $clock.Stop()
 if($probe.frames -ne 23 -or $probe.displayed -ne 23 -or $probe.releases -ne 1 -or $probe.cancels -ne 0){
  throw 'Incomplete movement or release'
 }
 return [int][Math]::Round($clock.Elapsed.TotalMilliseconds)
}
if($Lifecycle){
 # Exercise allocation and disposal with a real timer but a fake receiver.
 # Check native handles before a forced GC could mask missed disposal.
 function Test-InterruptedPath([int]$after){
  $sample=[Activator]::CreateInstance($type,$true)
  $sample.stopAfter=$after
  $cancelled=$false
  try{$null=$sample.Play(265).GetAwaiter().GetResult()}
  catch{
   if($_.Exception.GetBaseException() -isnot [OperationCanceledException]){throw}
   $cancelled=$true
  }
  if(!$cancelled -or $sample.frames -ne $after -or $sample.displayed -ne 0 -or
     $sample.releases -ne $after -or $sample.cancels -ne $after){throw "Bad cleanup after $after frames"}
 }
 "assembly SHA256=$BuildHash sink=memory cancelAfter=0,1"
 $self=[Diagnostics.Process]::GetCurrentProcess()
 try{
  foreach($i in 1..16){Test-InterruptedPath 0;Test-InterruptedPath 1}
  $self.Refresh()
  $before=$self.HandleCount
  "warmup=32 handles=$before"
  foreach($block in 1..4){
   foreach($i in 1..64){Test-InterruptedPath 0;Test-InterruptedPath 1}
   $self.Refresh()
   "cancelled=$($block*128) handles=$($self.HandleCount) managedKiB=$([int]([GC]::GetTotalMemory($false)/1024))"
  }
  $elapsed=Measure-SimulatedPath 165
  $self.Refresh()
  $delta=$self.HandleCount-$before
  "recoveryMs=$elapsed frames=23 releases=1 handleDelta=$delta"
  if($delta -gt 16){throw 'Unexpected handle growth during simulated cancellations'}
  # Distinguish allocations during PowerShell exception handling from
  # retained objects. Collect only in the isolated benchmark process.
  foreach($round in 0..3){
   if($round -gt 0){
    foreach($i in 1..128){Test-InterruptedPath 0;Test-InterruptedPath 1}
   }
   $raw=[int]([GC]::GetTotalMemory($false)/1024)
   $live=[int]([GC]::GetTotalMemory($true)/1024)
   $self.Refresh()
   "additionalStops=$($round*256) managedKiB=$raw afterCollectionKiB=$live handles=$($self.HandleCount) shellErrors=$($Error.Count)"
  }
 }finally{$self.Dispose()}
 return
}
"assembly SHA256=$BuildHash sink=memory frames=23 callback=immediate"
$null=Measure-SimulatedPath 0
$null=Measure-SimulatedPath 165
$times=@{165=@();265=@();530=@()}
foreach($i in 1..5){
 foreach($ms in 165,265,530){
  $elapsed=Measure-SimulatedPath $ms
  $times[$ms]+=$elapsed
  "round=$i nominalMs=$ms elapsedMs=$elapsed"
 }
}
foreach($ms in 165,265,530){
 $values=@($times[$ms] | Sort-Object)
 "nominalMs=$ms medianMs=$($values[2]) minMs=$($values[0]) maxMs=$($values[4])"
}
