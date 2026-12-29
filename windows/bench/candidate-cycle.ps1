#Requires -Version 7.3
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$scratch=Get-Item -LiteralPath "$root/.scratch" -Force
if($scratch.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Invalid scratch'}
$work=(New-Item -ItemType Directory -Path "$scratch/cycle-$([guid]::NewGuid().ToString('N'))").FullName
$live="$work/plugin"
$repair="$root/windows/repair-plus.ps1"
$rc='0.8.35-rc.4'
$pins=@{
 '0.8.34'='71E19521FA004235B0E56FE4A4B4766EE855D6C19FDA8B967366F5CE030026C7'
 '0.8.35-rc.2'='79022218C93F9B3D32ADD260F28B2D39E23CACA3E44B9EA4FB64002772E611C4'
 $rc='0862EF8477AAB387EE956D7086BC87F59DB094905B70BFD60BA5471D7B0061AC'
}
function Get-CycleSignature([string]$Dir){
 $items=@(Get-ChildItem -LiteralPath $Dir -File -Force|Sort-Object Name)
 if($items.Count -ne 8){throw 'Unexpected member count'}
 ($items|ForEach-Object {"$($_.Name)=$((Get-FileHash -LiteralPath $_.FullName).Hash)"}) -join '|'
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
 [IO.File]::WriteAllText("$live/Bar.xaml","test-damage")
 if(((& $repair @opts -Repair).Changed -join ',') -cne 'Bar.xaml' -or (Get-CycleSignature $live) -cne $sign[$rc]){throw 'Repair failed'}
 & $repair @opts -Rollback|Out-Null
 if([IO.File]::ReadAllText("$live/Bar.xaml") -cne 'test-damage'){throw 'Repair rollback failed'}
 & $repair @opts -Repair|Out-Null
 if((Get-CycleSignature $live) -cne $sign[$rc]){throw 'Repeat repair failed'}
 Rename-Item -LiteralPath $live -NewName "tested-$version"
 Rename-Item -LiteralPath "$work/saved-$version" -NewName plugin
 if((Get-CycleSignature $live) -cne $sign[$version]){throw 'Version rollback failed'}
 Rename-Item -LiteralPath $live -NewName "returned-$version"
 "PASS isolated directory swap $version -> $rc -> $version, wrong-version refusal, damage, repair, undo and repair, 8 files verified"
}
$bin="$work/$rc/Skydive.exe"
powershell.exe -NonInteractive -NoProfile -STA -File "$PSScriptRoot/candidate-display.ps1" -Binary $bin -Digest (Get-FileHash $bin).Hash
if($LASTEXITCODE){throw 'Live monitor check failed'}
