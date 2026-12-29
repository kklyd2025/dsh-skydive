# Builds a disposable copy with a separate entry point. No tray, hotkeys,
# microphone, screen capture, pointer rendering or desktop activation.
param([Parameter(Mandatory)][string]$Log)
$ErrorActionPreference='Stop'
if($Log -notmatch '^extended-[a-z0-9-]+\.log$'){throw 'Expected the name of a local extended replay log'}
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$scratch=Get-Item -LiteralPath "$root/.scratch"
if($scratch.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected scratch link'}
$records=Get-Content -LiteralPath "$root/test-output/$Log" -Encoding UTF8
$samples=foreach($i in 0..3){
 $noise=@(0,140,300,480)[$i]
 $source=($i+1)*12
 if($records[$i] -notmatch "^$i noise=$noise expected=再点它 actual=([带在]点[他她它]) .* sourceRound=$source .* selected=1 verifiedRepeat=1 "){
  throw "Missing acoustically reviewed reference in round $source"
 }
 $Matches[1]
}
if($records.Count -ne 5 -or $records[-1] -notmatch '^matched=0/4 duplicates=0 elapsedMs=\d+$'){throw 'Expected four complete homophone samples'}
$name='mark-flow-'+[guid]::NewGuid().ToString('N')
$work=(New-Item -ItemType Directory -Path (Join-Path $scratch.FullName $name)).FullName
$old=$env:TEMP,$env:TMP,$env:TMPDIR
function Edit-FlowCopy([string]$File,[string]$From,[string]$To){
 $path=Join-Path $work $File
 $source=[IO.File]::ReadAllText($path)
 if(!$source.Contains($From)){throw "Missing test seam in $File $From"}
 [IO.File]::WriteAllText($path,$source.Replace($From,$To))
}
try{
 $env:TEMP=$env:TMP=$env:TMPDIR=$work
 Copy-Item "$root/windows/*.cs","$root/windows/checks/*.cs","$root/windows/Guide.xaml","$root/Bar.xaml","$root/build.ps1","$PSScriptRoot/VoiceMarkFlow.cs" $work
 [IO.File]::WriteAllLines("$work/samples.txt",[string[]]$samples)
 Edit-FlowCopy Main.cs 'static void Main(string[] args)' 'static void DisabledMain(string[] args)'
 Edit-FlowCopy Skydive.cs '[DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);' 'static bool SetForegroundWindow(IntPtr h){throw new Exception("unexpected activation");}'
 Edit-FlowCopy Actions.cs '[DllImport("user32")]static extern IntPtr GetForegroundWindow();' 'static IntPtr GetForegroundWindow(){return target;}'
 Edit-FlowCopy Session.cs 'Observe(handle,process,mode)' 'FlowObserve(handle,process,mode)'
 Edit-FlowCopy Session.cs 'Arm(' 'FlowArm('
 Edit-FlowCopy Session.cs 'LastInput()' 'FlowInput()'
 Edit-FlowCopy Session.cs 'ReadyForAction(' 'FlowReady('
 Edit-FlowCopy Session.cs ' Mark(' ' FlowMark('
 Edit-FlowCopy Session.cs 'Fly(x.rect,flight:flight)' 'FlowFlight()'
 Edit-FlowCopy Session.cs 'PulseCursor();' 'FlowPulse();'
 Edit-FlowCopy Session.cs 'SelectTab(x,()=>' 'FlowSelect(x,()=>'
 Edit-FlowCopy Session.cs 'var a=pending;pending=null;' 'var a=pending;pending=null;FlowCheck(a);'
 & "$work/build.ps1" -CompileOnly
 $path=Join-Path $root ("test-output/mark-flow-"+(Get-Date -Format yyyyMMdd-HHmmss-fff)+".log")
 Write-Output $path
 $info=[Diagnostics.ProcessStartInfo]::new("$work/Skydive.exe",'--flow')
 $info.UseShellExecute=$false
 $info.CreateNoWindow=$true
 $info.WorkingDirectory=$work
 $info.RedirectStandardOutput=$true
 $info.StandardOutputEncoding=[Text.Encoding]::UTF8
 $p=[Diagnostics.Process]::Start($info)
 try{
  $reading=$p.StandardOutput.ReadToEndAsync()
  if(!$p.WaitForExit(95000)){if(!$p.HasExited){$p.Kill()};throw 'Mark flow timed out'}
  $output=$reading.GetAwaiter().GetResult()
  [IO.File]::WriteAllText($path,$output)
  Write-Output $output
  if($p.ExitCode -ne 0 -or !$output.Contains('PASS hidden voice flow')){throw "Mark flow failed $($p.ExitCode)"}
 }finally{$p.Dispose()}
}finally{
 $env:TEMP,$env:TMP,$env:TMPDIR=$old
 $created=Get-Item -LiteralPath $work -Force
 if($created.Parent.FullName -ceq $scratch.FullName -and $created.Name -ceq $name -and $created.FullName -ceq $work -and
    !($created.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
    !((Get-Item -LiteralPath $scratch.FullName).Attributes -band [IO.FileAttributes]::ReparsePoint)){
  Remove-Item -LiteralPath $created.FullName -Recurse -Force
 }
}
