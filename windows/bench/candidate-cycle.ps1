#Requires -Version 7.3
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$scratch=Get-Item -LiteralPath "$root/.scratch" -Force
if($scratch.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Invalid scratch'}
$runName='cycle-'+[guid]::NewGuid().ToString('N')
$work=(New-Item -ItemType Directory -Path (Join-Path $scratch.FullName $runName)).FullName
try{
$live="$work/plugin"
$repair="$root/windows/repair-plus.ps1"
$rc='0.8.35-rc.5'
$pins=@{
 '0.8.34'='71E19521FA004235B0E56FE4A4B4766EE855D6C19FDA8B967366F5CE030026C7'
 '0.8.35-rc.2'='79022218C93F9B3D32ADD260F28B2D39E23CACA3E44B9EA4FB64002772E611C4'
 $rc='25FB74F7E373651209DFD24F8C93DE188C3F0CF985B6B668A6E12ACAB2F1BDA7'
}
function Get-CycleSignature([string]$Dir){
 $files=(Get-Content "$Dir/package.json" -Raw|ConvertFrom-Json).files
 $expected=@($files)+@('package.json','README.md')
 if($expected.Count -notin 8,11){throw 'Unexpected member count'}
 ($expected|ForEach-Object {"$_=$((Get-FileHash -LiteralPath (Join-Path $Dir $_)).Hash)"}) -join '|'
}
$sign=@{}
foreach($version in $pins.Keys){
 $archive="$root/test-output/dsh-skydive-plus-$version.tgz"
 if((Get-FileHash $archive).Hash -cne $pins[$version]){throw "Unexpected archive $version"}
 $dir=(New-Item -ItemType Directory -Path "$work/$version").FullName
 tar.exe -xf $archive -C $dir --strip-components 1
 if($LASTEXITCODE){throw 'Extraction failed'}
 $pkg=Get-Content "$dir/package.json" -Raw|ConvertFrom-Json
 if($pkg.name -cne 'dsh-skydive-plus' -or $pkg.version -cne $version){throw 'Unexpected package'}
 $sign[$version]=Get-CycleSignature $dir
}
$archive="$root/test-output/dsh-skydive-plus-$rc.tgz"
$opts=@{Archive=$archive;Sha512=(Get-FileHash $archive -Algorithm SHA512).Hash;PluginRoot=$live}
foreach($version in '0.8.34','0.8.35-rc.2'){
 Copy-Item -LiteralPath "$work/$version" -Destination $live -Recurse
 $refused=$false
 try{& $repair @opts -Repair|Out-Null}catch{if($_.Exception.Message -notlike '*version mismatch*'){throw};$refused=$true}
 if(!$refused -or (Get-CycleSignature $live) -cne $sign[$version]){throw 'Wrong-version repair'}
 Rename-Item -LiteralPath $live -NewName "saved-$version"
 Copy-Item -LiteralPath "$work/$rc" -Destination $live -Recurse
 if((Get-CycleSignature $live) -cne $sign[$rc] -or (& $repair @opts).Changed.Count){throw 'Staging mismatch'}
 $damaged=@('Bar.xaml','icon.png','locale/en.json','locale/zh.json')
 foreach($member in $damaged){[IO.File]::WriteAllText("$live/$member","test-damage")}
 if(((& $repair @opts -Repair).Changed -join ',') -cne ($damaged -join ',') -or (Get-CycleSignature $live) -cne $sign[$rc]){throw 'Repair failed'}
 & $repair @opts -Rollback|Out-Null
 foreach($member in $damaged){
  if([IO.File]::ReadAllText("$live/$member") -cne 'test-damage'){throw 'Repair rollback failed'}
 }
 & $repair @opts -Repair|Out-Null
 if((Get-CycleSignature $live) -cne $sign[$rc]){throw 'Repeat repair failed'}
 Rename-Item -LiteralPath $live -NewName "tested-$version"
 Rename-Item -LiteralPath "$work/saved-$version" -NewName plugin
 if((Get-CycleSignature $live) -cne $sign[$version]){throw 'Version rollback failed'}
 Rename-Item -LiteralPath $live -NewName "returned-$version"
 "PASS isolated directory swap $version -> $rc -> $version, wrong-version refusal, damage, repair, undo and repair, 8 old and 11 new files verified including icon and both locales"
}
Copy-Item -LiteralPath "$work/$rc" -Destination $live -Recurse
Rename-Item -LiteralPath "$live/locale" -NewName 'aside'
if(((& $repair @opts).Changed -join ',') -cne 'locale/en.json,locale/zh.json' -or (Test-Path -LiteralPath "$live/locale")){
 throw 'Missing locale inspection changed disk or missed files'
}
& $repair @opts -Repair|Out-Null
if((Get-CycleSignature $live) -cne $sign[$rc]){throw 'Missing locale repair failed'}
& $repair @opts -Rollback|Out-Null
if(@(Get-ChildItem -LiteralPath "$live/locale" -Force).Count){throw 'New locale files survived undo'}
& $repair @opts -Repair|Out-Null
& $repair @opts -Finalize -ConfirmFinalize|Out-Null
if((Get-CycleSignature $live) -cne $sign[$rc]){throw 'Missing locale repeat repair failed'}
"PASS missing locale folder, read-only inspection, restore, undo, repeat repair and finalize"
$bin="$work/$rc/Skydive.exe"
powershell.exe -NonInteractive -NoProfile -STA -File "$PSScriptRoot/candidate-display.ps1" -Binary $bin -Digest (Get-FileHash $bin).Hash
if($LASTEXITCODE){throw 'Live monitor check failed'}

}finally{
 $created=Get-Item -LiteralPath $work -Force
 if($created.Parent.FullName -cne $scratch.FullName -or $created.Name -cne $runName -or
    ($created.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    ((Get-Item -LiteralPath $scratch.FullName -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    (Get-ChildItem -LiteralPath $work -Force -Recurse -Attributes ReparsePoint)){
  throw 'Unexpected cycle path. Skipped cleanup.'
 }
 Remove-Item -LiteralPath $created.FullName -Recurse -Force
}
