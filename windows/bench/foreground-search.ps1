#Requires -Version 7.3
param([Parameter(Mandatory)][ValidatePattern('^front-search-[a-z0-9-]{1,32}$')][string]$Run)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
if((Get-Location).Path -ne $root -or (Test-Path "test-output/$Run.log")){throw "Use project root and new name"}
$env:TEMP=$env:TMP=$env:TMPDIR=(Resolve-Path .scratch).Path
$work=New-Item -ItemType Directory ".scratch/$Run"
Copy-Item windows/*.cs,windows/checks/*.cs,windows/Guide.xaml,build.ps1,Bar.xaml,windows/bench/ForegroundSearch.cs $work
$path="$work/Main.cs";$s=[IO.File]::ReadAllText($path)
$i=$s.IndexOf('   Btn("approve").PreviewGotKeyboardFocus+=')
$j=$s.IndexOf('   var menu=new Forms.ContextMenu();',$i)
if($i -lt 0 -or $j -le $i){throw 'missing activation hook'}
$hook=$s.Substring($i,$j-$i)
$entry='[STAThread] static void Main(string[] args){'
if(!$s.Contains($entry)){throw 'missing entry'}
$s=$s.Replace($entry,"static void BindLaunchTestHook(){`n$hook }`n$entry CheckForegroundSearch(args); }`n static void UnusedAppEntry(string[] args){")
[IO.File]::WriteAllText($path,$s)
$live="$work/LiveCheck.cs"
[IO.File]::WriteAllText($live,[IO.File]::ReadAllText($live).Replace('Path.Combine(SpeechAssets.Output,"diagnostic.log")','Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"../../test-output/'+$Run+'-steps.log")'))
$desktop="$work/DesktopCheck.cs"
[IO.File]::WriteAllText($desktop,[IO.File]::ReadAllText($desktop).Replace('if(checkResume)Record("resume verified=', 'if(!completed||!active||!clicked||!seen)throw new Exception("desktop verification failed");if(checkResume)Record("resume verified='))
& "$work/build.ps1" -CompileOnly
Get-FileHash "$work/Skydive.exe"|ForEach-Object Hash
