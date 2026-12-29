#Requires -Version 7.3
param(
 [Parameter(Mandatory)][ValidatePattern('^[a-z0-9-]{1,48}$')][string]$Run,
 [Parameter(Mandatory)][ValidatePattern('^[a-z0-9-]{1,48}$')][string]$BuildRun,
 [ValidateRange(4,4800)][int]$Rounds=3600
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
if((Get-Location).Path -ne $root){throw 'Start in project root'}
$env:TEMP=$env:TMP=$env:TMPDIR=(Resolve-Path .scratch).Path
$manifest="test-output/windows-$BuildRun.log"
$log="test-output/windows-$Run.log"
$report="test-output/windows-$Run-report.log"
if((Test-Path $report) -or (Test-Path "test-output/windows-$Run.stop")){throw 'Use a new run name'}
$entries=Get-Content $manifest
$header=@($entries -cmatch '^verifiedInputs=')
if($entries[-1] -cnotmatch '^PASS groups=' -or $header.Count -ne 1 -or $header[0] -cnotmatch 'assembly=([A-F0-9]{64}) layout=([A-F0-9]{64})$'){throw 'Incomplete build manifest'}
$build=$Matches[1];$layout=$Matches[2]
$file=[IO.File]::Open($log,'CreateNew','Write','Read')
$writer=[IO.StreamWriter]::new($file)
$writer.AutoFlush=$true
$started=Get-Date
try{
 "RUNNING start=$($started.ToString('o')) pid=$PID rounds=$Rounds minSeconds=$($Rounds*3)" | Out-File $report -NoClobber
 powershell.exe -NoProfile -NonInteractive -STA -File windows/bench/queue-lifetime.ps1 -BuildHash $build -LayoutHash $layout -Rounds $Rounds -Soak $Run -MixedControls -Spaced 2>&1 | ForEach-Object {
  $line=[string]$_
  if($line.StartsWith('sample=') -or $line.StartsWith('assembly=') -or $line.StartsWith('PASS ') -or $_ -is [Management.Automation.ErrorRecord]){
   $writer.WriteLine($line)
  }
 }
 if($LASTEXITCODE){throw "Worker exit $LASTEXITCODE"}
 $writer.Dispose()
 $result=& "$PSScriptRoot/queue-lifetime-report.ps1" -Log $log -Manifest $manifest
 $result | Add-Content $report
 "COMPLETE end=$((Get-Date).ToString('o'))" | Add-Content $report
}catch{
 "INCOMPLETE end=$((Get-Date).ToString('o')) error=$($_.Exception.Message)" | Add-Content $report
 throw
}finally{$writer.Dispose();$file.Dispose()}
