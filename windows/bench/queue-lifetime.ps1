# Reuse one hidden controller and one dispatcher. No listener startup,
# device access, decoder, real applications or host connections.
param(
 [Parameter(Mandatory)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash,
 [Parameter(Mandatory)][ValidatePattern('^[A-F0-9]{64}$')][string]$LayoutHash,
 [ValidateRange(4,128)][int]$Rounds=16,
 [switch]$LegacyMeter,
 [switch]$Spaced,
 [switch]$MeterOnly
)
$ErrorActionPreference='Stop'
if([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA'){throw 'Expected Windows PowerShell -STA'}
$root=(Resolve-Path -LiteralPath "$PSScriptRoot/../..").Path
$scratch=Get-Item -LiteralPath "$root/.scratch" -Force
$work=Get-Item -LiteralPath "$root/.scratch/reference-check" -Force
$file=Get-Item -LiteralPath "$work/Skydive.exe" -Force
$layout=Get-Item -LiteralPath "$root/Bar.xaml" -Force
foreach($item in $scratch,$work,$file,$layout){
 if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked reference input'}
}
$env:TEMP=$env:TMP=$env:TMPDIR=$scratch.FullName
$bytes=[IO.File]::ReadAllBytes($file.FullName)
$sha=[Security.Cryptography.SHA256]::Create()
try{
 if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -cne $BuildHash){throw 'Changed assembly'}
 if((Get-FileHash -LiteralPath $layout.FullName).Hash -cne $LayoutHash){throw 'Changed layout'}
}finally{$sha.Dispose()}
$type=[Reflection.Assembly]::Load($bytes).GetType('Dive',$true)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
if($MeterOnly -and $Spaced){throw 'Select either meter-only or mixed text workload'}
$checks=@('CheckHoldBacklog','CheckControlBurst','CheckAbortedPartial')
if($Spaced){$checks+='CheckSpacedRevisions'}
$helpers=foreach($name in $checks){
 $method=$type.GetMethod($name,$flags)
 if(!$method){throw "Missing queue check $name"}
 $method
}
$notice=$type.GetNestedType('SpeechNotice',[Reflection.BindingFlags]::NonPublic)
$posted=$notice.GetField('posted',$flags)
$stop=$notice.GetField('stopCandidates',$flags)
$hold=$notice.GetField('holdCandidates',$flags)
$listener=$type.GetField('listener',$flags)
$offline=$type.Assembly.GetType('Offline',$true)
$sample=$offline.GetMethod('SampleSoak',$flags)
$privateField=$sample.ReturnType.GetField('privateBytes',[Reflection.BindingFlags]'Instance,NonPublic')
$self=[Diagnostics.Process]::GetCurrentProcess()
$parameters=[object[]]@($self.Handle,[uint32]0)
function Write-SkydiveQueueSample([string]$Phase,[switch]$Collect){
 if($Collect){[GC]::Collect();[GC]::WaitForPendingFinalizers();[GC]::Collect()}
 $left=$posted.GetValue($null).Count
 if($left -ne 0 -or $stop.GetValue($null) -ne 0 -or $hold.GetValue($null) -ne 0 -or $null -ne $listener.GetValue($null)){
  throw "Queue or listener retained after $Phase"
 }
 # Refresh plus Threads can allocate a large process snapshot on .NET
 # Framework. Reuse the x64 sampler from the existing voice soak bench.
 $allocated=[GC]::GetAllocatedBytesForCurrentThread()
 if($LegacyMeter){
  $self.Refresh()
  $privateBytes=$self.PrivateMemorySize64
  $handles=$self.HandleCount
  $threads=$self.Threads.Count
 }else{
  $counters=$sample.Invoke($null,$parameters)
  $privateBytes=$privateField.GetValue($counters)
  $handles=$parameters[1]
  $threads='-'
 }
 $cost=[GC]::GetAllocatedBytesForCurrentThread()-$allocated
 [Console]::WriteLine("sample=$Phase posted=$left privateBytes=$privateBytes managedBytes=$([GC]::GetTotalMemory($false)) handles=$handles threads=$threads meterAllocated=$cost gen2=$([GC]::CollectionCount(2))")
}
try{
 [Console]::WriteLine("assembly=$BuildHash layout=$LayoutHash rounds=$Rounds warmup=1 microphone=false decoder=false legacyMeter=$LegacyMeter meterOnly=$MeterOnly spaced=$Spaced")
 $type.GetMethod('CheckStopQueue').Invoke($null,@($layout.FullName))
 if($Spaced){$helpers[-1].Invoke($null,$null)}
 Write-SkydiveQueueSample 'meter-init' 
 Write-SkydiveQueueSample 'warm' -Collect
 for($i=1;$i -le $Rounds;$i++){
  if(!$MeterOnly){foreach($method in $helpers){$method.Invoke($null,$null)}}
  Write-SkydiveQueueSample "$i"
 }
 Write-SkydiveQueueSample 'released' -Collect
 $mode=if($MeterOnly){'meter only'}else{'queue lifetime'}
 [Console]::WriteLine("PASS $mode rounds=$Rounds posted=0 stopCandidates=0 holdCandidates=0 listener=none")
}catch{
 [Console]::WriteLine($_.Exception.GetBaseException().ToString())
 throw
}finally{$self.Dispose()}
