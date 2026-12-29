# Measure startup and repeated finals in separate low-priority processes.
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$scratch=Get-Item -Force -LiteralPath "$root/.scratch"
if($scratch.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Expected local scratch'}
$id='reader-'+(Get-Date -Format 'yyyyMMdd-HHmmss-fff')
$exe=Join-Path $scratch.FullName "$id.exe"
$log=Join-Path $root "test-output/$id.log"
$framework="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$sdk="C:\Program Files (x86)\Windows Kits\10\UnionMetadata\10.0.26100.0\Windows.winmd"
if((Test-Path -LiteralPath $log) -or (Test-Path -LiteralPath $exe)){throw 'Bench name collision'}
$old=$env:TEMP,$env:TMP
try{
 $env:TEMP=$env:TMP=$scratch.FullName
 & "$framework\csc.exe" /nologo /platform:x64 /codepage:65001 /r:System.Web.Extensions.dll,System.Runtime.Serialization.dll "/r:$framework\System.Runtime.dll" "/r:$framework\System.Runtime.InteropServices.WindowsRuntime.dll" "/r:$sdk" "/out:$exe" "$PSScriptRoot\ReaderTime.cs"
 if($LASTEXITCODE){throw 'Reader comparison compile failed'}
 $log
 foreach($mode in 'managed','web','native','native','managed','web','web','native','managed'){
  $info=[Diagnostics.ProcessStartInfo]::new($exe,$mode)
  $info.UseShellExecute=$false
  $info.CreateNoWindow=$true
  $info.RedirectStandardOutput=$true
  $p=[Diagnostics.Process]::Start($info)
  try{
   if(!$p.WaitForExit(15000)){throw 'Reader time limit'}
   $row=$p.StandardOutput.ReadToEnd().Trim()
   if($p.ExitCode -or $row -notmatch "^reader=$mode setupMs=\d+ "){throw ("Reader {0} exit=0x{1:X8} {2}" -f $mode,$p.ExitCode,$row)}
   $row
   [IO.File]::AppendAllText($log,$row+[Environment]::NewLine)
  }finally{$p.Dispose()}
 }
}finally{
 $env:TEMP,$env:TMP=$old
 if(Test-Path -LiteralPath $exe -PathType Leaf){Remove-Item -LiteralPath $exe -Force}
}
