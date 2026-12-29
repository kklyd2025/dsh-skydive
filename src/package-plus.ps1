#Requires -Version 7.3
param([switch]$VerifyOnly,[switch]$PackageChecksOnly)
$ErrorActionPreference='Stop'
if($PackageChecksOnly -and !$VerifyOnly){throw 'PackageChecksOnly requires VerifyOnly'}
$version='0.8.35-rc.5'
$archiveName="dsh-skydive-plus-$version.tgz"
$target=Join-Path $PSScriptRoot "test-output/$archiveName"
if(!$VerifyOnly -and (Test-Path -LiteralPath $target)){
 throw "Refusing to overwrite $archiveName. Use -VerifyOnly for an isolated check."
}
function Get-PlusSources {
 Get-ChildItem -LiteralPath windows,windows/checks -File -Filter '*.cs'
 Get-Item -LiteralPath windows/Guide.xaml,Bar.xaml,build.ps1
}
function Get-InputHash {
 $inputs=@(Get-PlusSources)
 $inputs+=Get-Item -LiteralPath icon.png,locale/en.json,locale/zh.json,index.js,client.js,cordis.patch.yml,test.mjs,PUBLIC.md,package.json,package-plus.ps1,windows/check-plus-package.ps1,windows/bench/package-start.mjs,windows/bench/package-guards.ps1,windows/PlusArchive.ps1
 $lines=foreach($file in ($inputs|Sort-Object FullName)){
  $relative=[IO.Path]::GetRelativePath($PSScriptRoot,$file.FullName)
  "$relative $((Get-FileHash -LiteralPath $file.FullName).Hash)"
 }
 [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($lines -join "`n")))
}
function Edit-PublicSource([string]$file,[string]$dest,[scriptblock]$rewrite){
 $text=[IO.File]::ReadAllText((Resolve-Path -LiteralPath $file))
 [IO.File]::WriteAllText($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($dest),(& $rewrite $text),[Text.UTF8Encoding]::new($false))
}
$scratch=[IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '.scratch'))
if($scratch.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected scratch link'}
$runName='plus-build-'+[guid]::NewGuid().ToString('N')
$work=New-Item -ItemType Directory -Path (Join-Path $scratch.FullName $runName)
$oldTemp,$oldTmp,$oldTmpDir=$env:TEMP,$env:TMP,$env:TMPDIR
Push-Location -LiteralPath $PSScriptRoot
try{
 $dir=New-Item -ItemType Directory -Path "$work/src"
 $out=New-Item -ItemType Directory -Path "$work/npm"
 $pack=New-Item -ItemType Directory -Path "$work/pack"
 $env:TEMP=$env:TMP=$env:TMPDIR=(New-Item -ItemType Directory -Path "$work/tmp").FullName
 $hash=Get-InputHash
 "Plus build inputs SHA256 $hash"
 $sources=@(Get-PlusSources)
 if($sources|Group-Object Name|Where-Object Count -gt 1){throw 'Duplicate source file name in Windows build'}
 $sources|Copy-Item -Destination $dir.FullName
 foreach($file in 'Main.cs','Voice.cs','Bar.xaml'){
  Edit-PublicSource "$dir/$file" "$dir/$file" {param($t) $t.Replace('DSH-Skydive"','DSH-Skydive-Plus"')}
 }
 if(!(Get-Content "$dir/Main.cs" -Raw).Contains('"DSH-Skydive-Plus","settings.json"')){
  throw 'Missing isolated Plus settings path'
 }
 Edit-PublicSource "$dir/SpeechAssets.cs" "$dir/SpeechAssets.cs" {param($t) "#define SKYDIVE_PLUS`n"+$t}
 & "$dir/build.ps1" -CompileOnly
 Copy-Item "$dir/Skydive.exe","$dir/Bar.xaml" -Destination $out.FullName -Force
 foreach($file in 'index.js','client.js','cordis.patch.yml','test.mjs'){
  Edit-PublicSource $file "$out/$file" {param($t) $t.Replace('dsh-skydive','dsh-skydive-plus').Replace('DSH-Skydive','DSH-Skydive-Plus').Replace("id:'skydive'","id:'skydive-plus'")}
 }
 Copy-Item icon.png -Destination $out.FullName
 Copy-Item locale -Recurse -Destination $out.FullName
 Copy-Item PUBLIC.md "$out/README.md" -Force
 'Vosk 0.3.45 / cn-0.22'|Set-Content "$out/voice-on-demand" -Encoding ascii
 $pkg=Get-Content package.json -Raw|ConvertFrom-Json -AsHashtable
 $pkg.name='dsh-skydive-plus';$pkg.version=$version
 $pkg.description='Skydive for Windows x64. Preview edits, transfer text between apps and stop at any time.'
 $pkg.os=@('win32');$pkg.cpu=@('x64')
 $pkg.keywords=@('dsh','deepseek-harness','skydive','windows')
 $pkg.files=@('index.js','client.js','cordis.patch.yml','Bar.xaml','Skydive.exe','voice-on-demand','icon.png','locale/en.json','locale/zh.json')
 # Keep the bound JSON compact. Cold start permits extra formatting
 # whitespace but still compares every token against this exact file.
 $pkg|ConvertTo-Json -Depth 10 -Compress|Set-Content "$out/package.json" -Encoding utf8NoBOM -NoNewline
 $payload=[ordered]@{}
 foreach($file in 'package.json','voice-on-demand','Bar.xaml','client.js','cordis.patch.yml','Skydive.exe','icon.png','locale/en.json','locale/zh.json'){
  $item=Get-Item -LiteralPath "$out/$file"
  $payload[$file]=@{size=$item.Length;sha256=(Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
 }
 $encoded=$payload|ConvertTo-Json -Compress
 Edit-PublicSource "$out/index.js" "$out/index.js" {
  param($t)
  $anchor='const windowsPayload=null'
  if($t.IndexOf($anchor) -lt 0 -or $t.IndexOf($anchor) -ne $t.LastIndexOf($anchor)){throw 'Unexpected payload anchor'}
  $t.Replace($anchor,"const windowsPayload=$encoded")
 }
 Push-Location $out
 try{
  if(!$PackageChecksOnly){
   node test.mjs
   if($LASTEXITCODE){throw 'JS tests failed'}
  }
  node "$PSScriptRoot/windows/bench/package-start.mjs" $out.FullName "$work/fixture"
  if($LASTEXITCODE){throw 'Windows Plus startup validation failed'}
  $report=npm.cmd pack --json --cache ../npm-cache --userconfig ../user.npmrc --globalconfig ../global.npmrc --offline --ignore-scripts --logs-max=0 --no-update-notifier --pack-destination ../pack
  if($LASTEXITCODE){throw 'pack failed'}
 }finally{Pop-Location}
 $archive=Join-Path $pack.FullName $archiveName
 $info=@(($report -join "`n")|ConvertFrom-Json)
 $digest=[Convert]::FromHexString((Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash)
 if($info.Count -ne 1 -or $info[0].filename -cne $archiveName -or
    $info[0].integrity -cne ('sha512-'+[Convert]::ToBase64String($digest))){
  throw 'Archive differs from npm pack output'
 }
 & "$PSScriptRoot/windows/check-plus-package.ps1" -Archive $archive -Staging $out.FullName -Version $version
 . "$PSScriptRoot/windows/PlusArchive.ps1"
 $readable=Read-SkydivePlusArchive -Archive $archive -Sha512 ([Convert]::ToHexString($digest))
 if($readable.Version -cne $version -or $readable.Files.Count -ne 11){throw 'Offline repair reader mismatch'}
 'PASS archive readable for offline repair'
 if($VerifyOnly){& "$PSScriptRoot/windows/bench/package-guards.ps1" -Staging $out.FullName}
 if((Get-InputHash) -cne $hash){throw 'Source files changed during packaging'}
 if($VerifyOnly){
  'Verification only, no archive saved.'
 }else{
  [void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
  [IO.File]::Move($archive,$target)
  "Saved $target"
 }
}finally{
 Pop-Location
 $env:TEMP,$env:TMP,$env:TMPDIR=$oldTemp,$oldTmp,$oldTmpDir
 $created=Get-Item -LiteralPath $work.FullName -Force
 if($created.Parent.FullName -cne $scratch.FullName -or $created.Name -cne $runName -or
    ($created.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    ((Get-Item -LiteralPath $scratch.FullName).Attributes -band [IO.FileAttributes]::ReparsePoint)){
  throw 'Unexpected build directory, skipped cleanup'
 }
 Remove-Item -LiteralPath $created.FullName -Recurse -Force
}

