# Verify the mixed text workload independently of the benchmark process.
param(
 [Parameter(Mandatory)][string]$Log,
 [Parameter(Mandatory)][string]$Manifest
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$lines=Get-Content -LiteralPath $Log
if($lines[0] -cnotmatch '^assembly=([A-F0-9]{64}) layout=([A-F0-9]{64}) rounds=(\d+) warmup=1 microphone=false decoder=false legacyMeter=False meterOnly=False spaced=True mixedControls=True$'){throw 'Expected mixed text workload'}
$build=$Matches[1]
$layout=$Matches[2]
$n=[int]$Matches[3]
if($n -lt 4 -or $n -gt 4800 -or (Get-FileHash "$root/Bar.xaml").Hash -cne $layout){throw 'Invalid rounds or changed layout'}
$files=Get-ChildItem "$root/windows/*.cs","$root/windows/checks/*.cs","$PSScriptRoot/checks/*.cs","$root/windows/Guide.xaml","$root/build.ps1","$PSScriptRoot/ReferenceReplay.cs","$PSScriptRoot/GridReplay.cs","$PSScriptRoot/DesktopProbe.cs"
$prior=Get-Content -LiteralPath $Manifest
$end=[array]::IndexOf($prior,"verifiedInputs=$($files.Count) assembly=$build layout=$layout")
if($end -lt $files.Count -or $prior[-1] -cnotmatch '^PASS groups='){throw 'Missing successful build manifest'}
foreach($file in $files){
 $entry="$($file.Name) $((Get-FileHash -LiteralPath $file.FullName).Hash)"
 if($prior[($end-$files.Count)..($end-1)] -cnotcontains $entry){throw "Changed input $file"}
}
$phases=@('meter-init','warm')+@(1..$n)+@('released')
$checks=@('4 pause or mute finals','512 growing vetoes','fresh stop and pause','8 chained veto rescores','6 chained stops','5 delayed finals','spaced correction comparisons=960','3 ambiguous homophones')
$i=0
$j=0
$last=-1
$samples=foreach($line in $lines){
 if($i -ge 2 -and $i -lt $n+2 -and $line.StartsWith('PASS ')){
  if($j -ge $checks.Count -or !$line.StartsWith("PASS $($checks[$j])")){throw "Unexpected check at round $($i-1): $line"}
  $j++
 }
 if(!$line.StartsWith('sample=')){continue}
 if($i -ge 2 -and $i -lt $n+2 -and $j -ne $checks.Count){throw "Missing check at round $($i-1)"}
 if($line -cnotmatch '^sample=(\S+) posted=0 privateBytes=(\d+) managedBytes=(\d+) handles=(\d+) threads=- meterAllocated=\d+ gen2=\d+ elapsedMs=(\d+)$'){throw "Invalid sample $line"}
 if($i -ge $phases.Count -or $Matches[1] -cne "$($phases[$i])" -or [long]$Matches[5] -lt $last){throw "Out of sequence sample $i"}
 $last=[long]$Matches[5]
 [pscustomobject]@{phase=$Matches[1];privateBytes=[long]$Matches[2];managedBytes=[long]$Matches[3];handles=[int]$Matches[4];elapsedMs=$last}
 $i++
 $j=0
}
if($i -ne $phases.Count -or $lines[-1] -cne "PASS queue lifetime rounds=$n posted=0 stopCandidates=0 holdCandidates=0 listener=none"){throw 'Incomplete run'}
function Get-PrivateMedian($Rows){
 $ordered=$Rows.privateBytes | Sort-Object
 $mid=[int]($ordered.Count/2)
 ($ordered[$mid-1]+$ordered[$mid])/2
}
$width=[int][Math]::Min(32,2*[Math]::Floor($n/4))
$first=Get-PrivateMedian $samples[2..($width+1)]
$final=Get-PrivateMedian $samples[($n+2-$width)..($n+1)]
"PASS verifiedInputs=$($files.Count) rounds=$n perRoundChecks=$($checks.Count) elapsedMs=$last"
"privateBytes medianWindow=$width first=$first last=$final delta=$($final-$first) peak=$(($samples | Measure-Object privateBytes -Maximum).Maximum)"
"peakHandles=$(($samples | Measure-Object handles -Maximum).Maximum)"
$samples[1,-1] | ConvertTo-Json -Compress
