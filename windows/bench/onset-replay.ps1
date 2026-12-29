# Use only the saved fixtures and the isolated portable decoder from isolated.ps1.
param([switch]$Direct,[switch]$Series,[switch]$ResetBetween,[switch]$TraceCalls,[switch]$Retry,[switch]$StopSeries,[switch]$StopGaps,
      [switch]$PacedRetry,[switch]$Baseline,[switch]$ColdStart,[switch]$LocalDecoder,[switch]$NoisyGaps,[switch]$Soft,
      [switch]$Opening,[switch]$Timing,[switch]$NativeTiming,[Parameter(Mandatory=$true)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash,
      [Parameter(Mandatory=$true)][ValidatePattern('^[A-F0-9]{64}$')][string]$DecoderHash)
$ErrorActionPreference='Stop'
if($NoisyGaps -and !$StopGaps){throw 'NoisyGaps requires StopGaps'}
if($StopGaps -and ($StopSeries -or $ColdStart -or $Retry -or $PacedRetry -or $Baseline -or $Direct -or $Series -or $TraceCalls -or $ResetBetween)){
 throw 'StopGaps runs its own paced sequence'
}
if($StopSeries -and ($ColdStart -or $Retry -or $PacedRetry -or $Baseline -or $Direct -or $Series -or $TraceCalls -or $ResetBetween)){
 throw 'StopSeries runs its own traced sequence'
}
if($ColdStart -and ($Retry -or $PacedRetry -or $Baseline -or $Direct -or $Series -or $TraceCalls -or $ResetBetween)){
 throw 'ColdStart runs its own paired, traced series'
}
if($Series -and $Direct){throw 'Series requires the paced queue'}
if($Retry -and ($Series -or $Direct)){throw 'Retry is a separate direct test'}
if($PacedRetry -and ($Retry -or $Series -or $Direct)){throw 'PacedRetry is a separate queue test'}
if($Baseline -and !$Retry -and !$PacedRetry){throw 'Baseline is only for retry comparisons'}
if(($TraceCalls -or $ResetBetween) -and !$Series){throw 'TraceCalls and ResetBetween require Series'}
$root=(Resolve-Path "$PSScriptRoot/../../.scratch").Path
$env:TEMP=$env:TMP=$env:TMPDIR=$root
$env:OPENBLAS_NUM_THREADS='1'
$model=(Resolve-Path "$root/voice-fix/*/vosk-cn-022").Path
if($model.Count -ne 1 -or !(Test-Path -LiteralPath "$model/libvosk.dll")){throw 'Missing unique project fixture'}
$dir=[IO.Directory]::CreateDirectory("$root/onset-replay")
foreach($path in $root,$dir.FullName,"$root/reference-check",$model){
 if((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected link'}
}
$work=$dir.FullName
$image="$root/reference-check/WebReplay.exe"
if($NativeTiming -and (!$Timing -or $LocalDecoder)){throw 'NativeTiming requires Timing alone'}
if($LocalDecoder -or $NativeTiming){
 $decoderDir=if($NativeTiming){"$root/timed-decoder"}else{"$root/replay-decoder"}
 $image="$decoderDir/Skydive.exe"
 foreach($entry in $decoderDir,$image){
   if((Get-Item -LiteralPath $entry -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected decoder link'}
 }
}
if((Get-FileHash -LiteralPath $image).Hash -ne $DecoderHash){throw 'Isolated decoder build changed'}
foreach($file in 'speech-root.txt','Skydive.exe','OnsetReplay.exe','OnsetReplay.inputs'){
 if((Test-Path -LiteralPath "$work/$file") -and ((Get-Item -LiteralPath "$work/$file" -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected link'}
}
[IO.File]::WriteAllText("$work/speech-root.txt",$model)
Copy-Item -LiteralPath $image -Destination "$work/Skydive.exe" -Force
if((Get-FileHash -LiteralPath "$work/Skydive.exe").Hash -ne $DecoderHash){throw 'Decoder copy failed'}
$driver=Join-Path $work 'OnsetReplay.exe'
$source=Join-Path $PSScriptRoot 'OnsetReplay.cs'
$hash=(Get-FileHash -LiteralPath $source).Hash
if(!(Test-Path -LiteralPath $driver) -or !(Test-Path -LiteralPath "$work/OnsetReplay.inputs") -or
   [IO.File]::ReadAllText("$work/OnsetReplay.inputs") -ne "$hash $((Get-FileHash -LiteralPath $driver).Hash)"){
 & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /platform:x64 /codepage:65001 "/out:$driver" $source
 if($LASTEXITCODE){throw 'Replay driver build failed'}
 [IO.File]::WriteAllText("$work/OnsetReplay.inputs","$hash $((Get-FileHash -LiteralPath $driver).Hash)")
}
"reference=$BuildHash decoder=$DecoderHash driver=$((Get-FileHash -LiteralPath $driver).Hash) seed=1729"
$mode=if($StopSeries){'stop-series'}elseif($ColdStart){'cold'}elseif($PacedRetry){'paced-retry'}elseif($Retry){'retry'}elseif($Direct){'direct'}elseif($Series){'series'}else{'queued'}
if($StopGaps){$mode='stop-gaps'}
if($NoisyGaps){$mode='noise-gaps'}
if($Soft){
 if($mode -ne 'queued' -or $TraceCalls -or $ResetBetween -or $Baseline){throw 'Soft runs its own paced fixtures'}
 $mode='soft'
}
if($Opening){
 if($mode -ne 'queued' -or $TraceCalls -or $ResetBetween -or $Baseline){throw 'Opening runs its own paced fixtures'}
 $mode='opening'
}
if($Timing){
 if($mode -ne 'queued' -or $TraceCalls -or $ResetBetween -or $Baseline){throw 'Timing runs its own paced fixtures'}
 $mode='timing'
}
"mode=$mode trace=$($StopSeries -or $ColdStart -or $TraceCalls -or $Retry -or $PacedRetry) reset=$ResetBetween baseline=$Baseline"
$info=[Diagnostics.ProcessStartInfo]::new($driver,('"{0}" {1} {2} {3} {4} {5}' -f $root,$BuildHash,$mode,$TraceCalls.IsPresent,$ResetBetween.IsPresent,$Baseline.IsPresent))
$info.WorkingDirectory=$work
if($NativeTiming){
 $logs=Get-Item -LiteralPath "$root/../test-output"
 if($logs.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected log link'}
 $trace=Join-Path $logs.FullName ("windows-packet-cost-"+[Guid]::NewGuid().ToString('N')+".log")
 $info.EnvironmentVariables['SKYDIVE_FIXTURE_TIMING']=$trace
 "packetLog=$trace"
}
$info.CreateNoWindow=$true
$info.UseShellExecute=$false
$info.RedirectStandardOutput=$true
$info.StandardOutputEncoding=[Text.Encoding]::UTF8
$job=[Diagnostics.Process]::Start($info)
try{
 if(!$job.HasExited){$job.PriorityClass='BelowNormal'}
 while($null -ne ($line=$job.StandardOutput.ReadLine())){$line}
 $job.WaitForExit()
 if($NativeTiming -and (Test-Path -LiteralPath $trace)){
   $frames=Get-Content -LiteralPath $trace
   if(@($frames -match '^child=\d+ frames=122 unit=us$').Count -ne 4 -or $frames.Count -ne 492){throw 'Incomplete packet trace'}
   $frames | Where-Object {$_ -match '^child=|^(37|42|56|104) '}
 }elseif($NativeTiming -and $job.ExitCode -eq 0){throw 'Missing packet trace'}
 "driverExit=$($job.ExitCode)"
 exit $job.ExitCode
}finally{$job.Dispose()}
