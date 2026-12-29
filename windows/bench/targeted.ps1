param(
 [Parameter(Mandatory=$true)][ValidatePattern('^[a-z0-9][a-z0-9-]{0,60}$')][string]$Run,
 [Parameter(Mandatory=$true)][ValidatePattern('^[A-Za-z]+(,[A-Za-z]+)*$')][string]$Groups,
 [ValidatePattern('^[a-z0-9][a-z0-9-]{0,60}$')][string]$ReuseRun
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$runner="$PSScriptRoot/references.ps1"
$allowed=((Get-Command $runner).Parameters['Only'].Attributes |
 Where-Object {$_ -is [System.Management.Automation.ValidateSetAttribute]}).ValidValues
$selected=$Groups.Split(',')
foreach($name in $selected){
 if($name -notin $allowed -or $name -in 'CheckSeek','Regression'){throw "Expected an individual reference check: $name"}
}
$scratch=[IO.Directory]::CreateDirectory("$root/.scratch").FullName
$work="$scratch/reference-check"
$outDir=[IO.Directory]::CreateDirectory("$root/test-output").FullName
$path=Join-Path $outDir "windows-$Run.log"
# Reserve one immutable run name before compiling, including on failed runs.
$file=[IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
$oldTemp,$oldTmp,$oldDir=$env:TEMP,$env:TMP,$env:TMPDIR
try{
 $env:TEMP=$env:TMP=$env:TMPDIR=$scratch
 $writer=[IO.StreamWriter]::new($file,[Text.UTF8Encoding]::new($false))
 $writer.AutoFlush=$true
 $hash=$null
 $verifyBuild={
   $hash=(Get-FileHash -LiteralPath "$work/Skydive.exe").Hash
   $files=Get-ChildItem "$root/windows/*.cs","$root/windows/checks/*.cs","$PSScriptRoot/checks/*.cs","$root/windows/Guide.xaml","$root/build.ps1","$PSScriptRoot/ReferenceReplay.cs","$PSScriptRoot/GridReplay.cs","$PSScriptRoot/DesktopProbe.cs"
   if(Get-ChildItem "$work/*.cs" | Where-Object Name -NotIn $files.Name){throw 'Unexpected reference sources'}
   $manifest=foreach($source in $files){
    $digest=(Get-FileHash -LiteralPath $source.FullName).Hash
    if($digest -ne (Get-FileHash -LiteralPath "$work/$($source.Name)").Hash){throw "Changed input $source"}
    "$($source.Name) $digest"
   }
   $layout=(Get-FileHash -LiteralPath "$root/Bar.xaml").Hash
   $summary="verifiedInputs=$($files.Count) assembly=$hash layout=$layout"
   if($ReuseRun){
    $prior=[IO.File]::ReadAllLines((Join-Path $outDir "windows-$ReuseRun.log"))
    $index=[Array]::IndexOf($prior,$summary)
    if($index -lt $manifest.Count){throw 'Missing or changed build manifest'}
    for($i=0;$i -lt $manifest.Count;$i++){
     if($prior[$index-$manifest.Count+$i] -cne $manifest[$i]){throw "Changed build input at index $i"}
    }
    $writer.WriteLine("reuse=$ReuseRun")
   }
   foreach($line in $manifest){$writer.WriteLine($line)}
   $writer.WriteLine($summary)
   $summary
 }
 if($ReuseRun){. $verifyBuild}
 foreach($name in $selected){
  $argsForCheck=@('-Only',$name)
  if($hash){$argsForCheck+=@('-BuildHash',$hash)}
  $writer.WriteLine("BEGIN $name")
  try{
   # Windows PowerShell maps stderr to ErrorRecord. Capture the entire
   # diagnostic, then use the child exit code to decide pass or failure.
   $ErrorActionPreference='Continue'
   & powershell.exe -NonInteractive -STA -NoProfile -File $runner @argsForCheck 2>&1 |
    ForEach-Object {$writer.WriteLine([string]$_)} -ErrorAction Stop
   $code=$LASTEXITCODE
  }finally{$ErrorActionPreference='Stop'}
  $writer.WriteLine("END $name exit=$code")
  if($code){throw "Failed $name, see $path"}
  if(!$hash){. $verifyBuild}
  if((Get-FileHash -LiteralPath "$root/Bar.xaml").Hash -ne $layout){throw 'Changed layout'}
  "PASS $name"
 }
 $writer.WriteLine("PASS groups=$($selected.Count)")
}finally{
 $env:TEMP,$env:TMP,$env:TMPDIR=$oldTemp,$oldTmp,$oldDir
 try{if($writer){$writer.Dispose()}}finally{$file.Dispose()}
}
