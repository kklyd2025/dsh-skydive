param([string]$PluginRoot=(Join-Path $HOME '.dsh\plugins\dsh-skydive'),[switch]$FirstInstall,[switch]$Rollback,[switch]$ReuseSpeech)
$ErrorActionPreference='Stop'
$PluginRoot=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PluginRoot)
$manifest=Join-Path $PluginRoot 'package.json'
$entry=Join-Path $PluginRoot 'index.js'
$utf8=[Text.UTF8Encoding]::new($false)
$files='client.js','package.json','cordis.patch.yml','index.js'
$backup=Join-Path $PluginRoot 'previous'
function Publish-SkydiveFile([string]$Path,[byte[]]$Bytes){
  if(Test-Path -LiteralPath $Path){
    if((Get-Item -LiteralPath $Path).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected file link'}
    if([Convert]::ToBase64String([IO.File]::ReadAllBytes($Path)) -ceq [Convert]::ToBase64String($Bytes)){return}
  }
  $tmp=$Path+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
  try{
    [IO.File]::WriteAllBytes($tmp,$Bytes)
    if([IO.File]::Exists($Path)){[IO.File]::Replace($tmp,$Path,[System.Management.Automation.Language.NullString]::Value)}
    else{[IO.File]::Move($tmp,$Path)}
  }finally{if([IO.File]::Exists($tmp)){Remove-Item -LiteralPath $tmp -Force}}
}
if(($FirstInstall -and $Rollback) -or ($ReuseSpeech -and ($FirstInstall -or $Rollback))){throw 'Choose one deployment mode'}
if(!$FirstInstall){
  $PluginRoot=(Get-Item -LiteralPath $PluginRoot).FullName
  foreach($dir in $PluginRoot,$backup){
    if((Test-Path -LiteralPath $dir) -and ((Get-Item -LiteralPath $dir).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected plugin link'}
  }
}
if($FirstInstall){
  if(Test-Path $PluginRoot){throw 'Existing installation detected'}
}else{
  if((Get-Content $manifest -Raw | ConvertFrom-Json).name -ne 'dsh-skydive'){throw 'Unexpected plugin'}
}
if($Rollback){
  $record=Get-Content -LiteralPath (Join-Path $backup 'restore.json') -Raw|ConvertFrom-Json
  if($record.slot -notin 'native-a','native-b'){throw 'Invalid backup slot'}
  $prior=Join-Path $PluginRoot $record.slot
  foreach($name in ($files+@('Skydive.exe','Bar.xaml','speech-root.txt'))){
    $folder=if($files -contains $name){$backup}else{$prior}
    if((Get-FileHash -LiteralPath (Join-Path $folder $name)).Hash -ne $record.hashes.$name){throw "Backup changed: $name"}
  }
  foreach($name in $files){Publish-SkydiveFile (Join-Path $PluginRoot $name) ([IO.File]::ReadAllBytes((Join-Path $backup $name)))}
  Write-Output "Restored $prior"
  return
}
$old=if(!$FirstInstall){Get-Content $entry -Raw -Encoding UTF8}else{''}
$speechRoot=$PSScriptRoot
if($ReuseSpeech){
  $version=(Get-Content -LiteralPath $manifest -Raw|ConvertFrom-Json).version
  if($version -ne '0.8.30'){throw 'This update requires Skydive 0.8.30'}
  if($old -notmatch '\./(native-[ab])/Skydive\.exe'){throw 'Unknown installed slot'}
  $origin=Join-Path $PluginRoot $Matches[1]
  if((Get-Item -LiteralPath $origin).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected slot link'}
  $speechRoot=(Get-Content -LiteralPath (Join-Path $origin 'speech-root.txt') -Raw -Encoding UTF8).Trim()
  if($speechRoot -notmatch '^[a-zA-Z]:[\\/]'){throw 'Expected local speech assets'}
}
foreach($asset in ($files+@('Skydive.exe','Bar.xaml'))){
  if(!(Test-Path -LiteralPath (Join-Path $PSScriptRoot $asset) -PathType Leaf)){throw "Missing $asset"}
}
foreach($asset in 'speak.py','listen.py','python.txt','runtime','vosk-model-small-cn-0.22','sherpa-onnx-paraformer-zh-int8-2025-10-07','vits-zh-hf-fanchen-C','libvosk.dll','libgcc_s_seh-1.dll','libstdc++-6.dll','libwinpthread-1.dll','espeak-ng.dll','espeak-ng-data'){
  if(!(Test-Path -LiteralPath (Join-Path $speechRoot $asset))){throw "Missing $asset"}
}
$slot=if($old.Contains('./native-a/Skydive.exe')){'native-b'}else{'native-a'}
# A previous release can already be staged while DSH still runs the other slot.
$running=@(Get-Process -Name Skydive -ErrorAction SilentlyContinue | ForEach-Object { $_.Path })
$restage=$running -contains (Join-Path $PluginRoot "$slot\Skydive.exe")
if($restage){
  $slot=if($slot -eq 'native-a'){'native-b'}else{'native-a'}
  if($running -contains (Join-Path $PluginRoot "$slot\Skydive.exe")){throw 'Both plugin slots are running'}
}
$native=Join-Path $PluginRoot $slot
$source=(Get-Content (Join-Path $PSScriptRoot 'index.js') -Raw -Encoding UTF8).Replace('./Skydive.exe',"./$slot/Skydive.exe")
if(!$source.Contains("./$slot/Skydive.exe")){throw 'Missing executable reference'}
New-Item -ItemType Directory -Path $native -Force | Out-Null
if((Get-Item $native).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected link'}
foreach($name in 'Skydive.exe','Bar.xaml'){
  $path=Join-Path $PSScriptRoot $name
  $copy=Join-Path $native $name
  Publish-SkydiveFile $copy ([IO.File]::ReadAllBytes($path))
  if((Get-FileHash $copy).Hash -ne (Get-FileHash $path).Hash){throw 'Copy verification failed'}
}
Publish-SkydiveFile (Join-Path $native 'speech-root.txt') ($utf8.GetBytes($speechRoot))
if(!$FirstInstall -and !$restage){
  New-Item -ItemType Directory -Path $backup -Force | Out-Null
  foreach($name in $files){Publish-SkydiveFile (Join-Path $backup $name) ([IO.File]::ReadAllBytes((Join-Path $PluginRoot $name)))}
  if($old -match '\./(native-[ab])/Skydive\.exe'){
    $prior=$Matches[1]
    $hashes=@{}
    foreach($name in ($files+@('Skydive.exe','Bar.xaml','speech-root.txt'))){
      $folder=if($files -contains $name){$backup}else{Join-Path $PluginRoot $prior}
      $hashes[$name]=(Get-FileHash -LiteralPath (Join-Path $folder $name)).Hash
    }
    $record=@{slot=$prior;hashes=$hashes}|ConvertTo-Json
    Publish-SkydiveFile (Join-Path $backup 'restore.json') ($utf8.GetBytes($record))
  }
}
foreach($name in $files){
  $bytes=if($name -eq 'index.js'){$utf8.GetBytes($source)}else{[IO.File]::ReadAllBytes((Join-Path $PSScriptRoot $name))}
  Publish-SkydiveFile (Join-Path $PluginRoot $name) $bytes
}
Write-Output "Installed $native with shared speech assets in $speechRoot"
