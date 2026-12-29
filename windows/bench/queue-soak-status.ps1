# Read-only snapshot. A live or truncated log is never a completed run.
param([Parameter(Mandatory)][ValidatePattern('^[a-z0-9-]{1,48}$')][string]$Run)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$base="$root/test-output/windows-$Run"
$report=@(Get-Content -LiteralPath "$base-report.log")
if($report[0] -notmatch '^RUNNING start=(\S+) pid=(\d+) rounds=(\d+) minSeconds=(\d+)$'){
 throw 'Invalid run header'
}
$started=[DateTimeOffset]::Parse($Matches[1])
$owner=[int]$Matches[2]
$rounds=[int]$Matches[3]
$minimumSec=[int]$Matches[4]
$rows=@(Get-Content -LiteralPath "$base.log")
$done=0
$elapsed=0L
$peak=0L
$peakHandles=0
$warm=0L
foreach($line in $rows){
 if($line -match '^sample=warm .* elapsedMs=(\d+)$'){$warm=[long]$Matches[1]}
 if($line -notmatch '^sample=(\d+) posted=0 privateBytes=(\d+) managedBytes=\d+ handles=(\d+) .* elapsedMs=(\d+)$'){continue}
 $done++
 if([int]$Matches[1] -ne $done -or [long]$Matches[4] -lt $elapsed -or $done -gt $rounds){throw 'Invalid sample sequence'}
 $peak=[Math]::Max($peak,[long]$Matches[2])
 $peakHandles=[Math]::Max($peakHandles,[int]$Matches[3])
 $elapsed=[long]$Matches[4]
}
$state='INCOMPLETE'
$age=((Get-Date)-(Get-Item -LiteralPath "$base.log").LastWriteTime).TotalSeconds
if($report -match '^COMPLETE end='){
 if($done -ne $rounds -or $elapsed-$warm -lt 1000L*$minimumSec -or
    !($report -match "^PASS verifiedInputs=\d+ rounds=$rounds perRoundChecks=8 ") -or
    $rows[-1] -cne "PASS queue lifetime rounds=$rounds posted=0 stopCandidates=0 holdCandidates=0 listener=none"){throw 'Completion evidence missing'}
 $state='COMPLETE'
}elseif(!($report -match '^INCOMPLETE ')){
 $process=Get-Process -Id $owner -ErrorAction SilentlyContinue
 if($process -and $process.ProcessName -eq 'pwsh' -and [Math]::Abs(($started.LocalDateTime-$process.StartTime).TotalSeconds) -lt 60){
  $state=if($age -lt 90){'RUNNING'}else{'STALE'}
 }
}
[pscustomobject]@{State=$state;Started=$started.ToString('o');RoundsDone=$done;RoundsPlanned=$rounds;
 SampleSeconds=[Math]::Round($elapsed/1000,1);LastUpdateAgeSec=[int]$age;PeakRoundMiB=[Math]::Round($peak/1MB,2);
 PeakRoundHandles=$peakHandles;MinimumEnd=$started.AddSeconds($minimumSec+$warm/1000).ToString('o')}
