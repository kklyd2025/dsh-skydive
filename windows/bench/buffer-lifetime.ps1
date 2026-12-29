# Windows PowerShell, same Framework runtime as references.ps1. Only invoke
# the synthetic queue and in-memory pipe helpers, never the application entry.
param(
 [Parameter(Mandatory)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash,
 [ValidateRange(8,100)][int]$Rounds=16,
 [switch]$InspectRetention
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath "$PSScriptRoot/../..").Path
$scratch=(Get-Item -LiteralPath "$root/.scratch" -Force)
$bench=(Get-Item -LiteralPath "$root/.scratch/reference-check" -Force)
$file=Get-Item -LiteralPath "$bench/Skydive.exe" -Force
foreach($item in $scratch,$bench,$file){
 if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected link in reference build'}
}
$env:TEMP=$env:TMP=$env:TMPDIR=$scratch.FullName
$bytes=[IO.File]::ReadAllBytes($file.FullName)
$sha=[Security.Cryptography.SHA256]::Create()
try{
 $actual=[BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')
 if($actual -cne $BuildHash){throw 'Changed reference build'}
}finally{$sha.Dispose()}
$type=[Reflection.Assembly]::Load($bytes).GetType('Offline',$true)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$queue=$type.GetMethod('CheckOwnedStream',$flags)
$copies=$type.GetMethod('MeasureAudioCopies',$flags)
if(!$queue -or !$copies){throw 'Expected synthetic buffer helpers'}
$self=[Diagnostics.Process]::GetCurrentProcess()
$clock=[Diagnostics.Stopwatch]::StartNew()
function Write-RetentionSample([string]$Phase){
 # Only run at phase boundaries in the optional diagnostic process. Leave
 # normal runtime collections and all timed samples untouched.
 [GC]::Collect()
 [GC]::WaitForPendingFinalizers()
 [GC]::Collect()
 [Threading.Thread]::Sleep(150)
 $self.Refresh()
 [Console]::WriteLine("collected=$Phase privateBytes=$($self.PrivateMemorySize64) workingSet=$($self.WorkingSet64) managedBytes=$([GC]::GetTotalMemory($false)) handles=$($self.HandleCount) threads=$($self.Threads.Count)")
}
try{
 [Console]::WriteLine("assembly=$actual pid=$PID rounds=$Rounds warmup=2 queueFramesPerRound=36000 copyFramesPerRound=36000 reviewsPerRound=600 microphone=false decoder=false")
 $phases=if($InspectRetention){'monitor','queue','copies','both'}else{'both'}
 foreach($phase in $phases){
 for($i=-1;$i -le $Rounds;$i++){
   if($InspectRetention -and $i -eq 1){Write-RetentionSample "$phase-start"}
   $started=$clock.ElapsedMilliseconds
   if($phase -in 'both','queue'){$queue.Invoke($null,@())}
   $queueMs=$clock.ElapsedMilliseconds-$started
   $allocated=0
   if($phase -in 'both','copies'){$allocated=$copies.Invoke($null,@($true,36000))}
   if($allocated -gt 65536){throw "Excessive copy allocation $allocated"}
   $elapsed=$clock.ElapsedMilliseconds-$started
   Start-Sleep -Milliseconds 75
   $self.Refresh()
   $line="round=$i elapsedMs=$elapsed queueMs=$queueMs copyAllocated=$allocated"
   $line+=" privateBytes=$($self.PrivateMemorySize64) workingSet=$($self.WorkingSet64) managedBytes=$([GC]::GetTotalMemory($false))"
   $line+=" handles=$($self.HandleCount) threads=$($self.Threads.Count) cpuMs=$([long]$self.TotalProcessorTime.TotalMilliseconds)"
   $line+=" gen0=$([GC]::CollectionCount(0)) gen1=$([GC]::CollectionCount(1)) gen2=$([GC]::CollectionCount(2))"
   [Console]::WriteLine("$line phase=$phase")
 }
 if($InspectRetention){Write-RetentionSample "$phase-end"}
 }
 $runs=if($InspectRetention){2*$Rounds}else{$Rounds}
 [Console]::WriteLine("PASS roundsPerPhase=$Rounds afterWarmupQueueFrames=$($runs*36000) afterWarmupReviews=$($runs*600) totalMs=$($clock.ElapsedMilliseconds)")
}finally{$self.Dispose()}
