param(
  [string]$PackageDir,
  [string]$Fixtures,
  [ValidateSet('basic','extended','negative')][string]$Suite='basic'
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if(!$PackageDir){$PackageDir=Join-Path $root '.scratch/plus-npm'}
if(!$Fixtures){$Fixtures=Join-Path $root 'test-output/voice-fixtures-0835.tgz'}
$helper=(Resolve-Path (Join-Path $PackageDir 'Skydive.exe')).Path
$work=[IO.Directory]::CreateDirectory((Join-Path $root ('.scratch/replay-'+[guid]::NewGuid().ToString('N')))).FullName
Copy-Item -LiteralPath (Join-Path $PackageDir 'voice-on-demand') -Destination $work
& tar.exe -xf $Fixtures -C $work
if($LASTEXITCODE){throw 'Fixture extraction failed'}
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 "/out:$work\VoiceReplay.exe" (Join-Path $PSScriptRoot 'VoiceReplay.cs')
if($LASTEXITCODE){throw 'Replay build failed'}
$params=switch($Suite){
  basic { @("$work\voice-fix",120) }
  extended { @("$work\windows-rc",48,"$work\windows-rc\labels.txt") }
  negative { @("$work\rc-negative",32,"$work\rc-negative\labels.txt") }
}
$log=Join-Path $work 'replay.log'
Write-Output $log
& "$work\VoiceReplay.exe" $helper @params | Tee-Object $log
$code=$LASTEXITCODE
if($code -gt 1 -or $code -lt 0){throw 'Replay failed to run'}
$lines=Get-Content $log
if(!($lines[-1] -match 'duplicates=0 ')){throw 'Duplicate or incomplete results'}
if($Suite -eq 'negative'){
  if($lines -match 'actual=(停止|取消|静音|暂停|关闭麦克风) '){throw 'False control trigger'}
}elseif($code -ne 0){
  throw 'Not all transcripts matched. Inspect HOLD entries and incorrect words in the log.'
}
