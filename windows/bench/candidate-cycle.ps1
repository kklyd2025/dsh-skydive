#Requires -Version 7.3
param([switch]$PackageOnly,[switch]$RecoveryCuts,[switch]$HostCycles,[switch]$OfflineInstall)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$scratch=Get-Item -LiteralPath "$root/.scratch" -Force
if($scratch.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Invalid scratch'}
$runName='cycle-'+[guid]::NewGuid().ToString('N')
$work=(New-Item -ItemType Directory -Path (Join-Path $scratch.FullName $runName)).FullName
try{
$live="$work/plugin"
$repair="$root/windows/repair-plus.ps1"
$rc='0.8.35-rc.19'
$pins=@{
 $rc='4D1C3F181341AB8272C2B347392CA51EDE7A9E87EA079757A0A2F75DF5FFD8A3'
 '0.8.35-rc.18'='B137840F1B8178335DC1F1E4DCD29E145B8A9C360D89B6F4F1083A5F7E4A983B'
 '0.8.35-rc.17'='4FADF12D4C3D6350D44D882643A48465192DF5E551B4013C4B16368C3ED53222'
 '0.8.35-rc.16'='6C7262FB340D7C1E7AF07D84D77628578D682E996E9D800AAF9EADFC4A0685AD'
 '0.8.35-rc.15'='D3EC7729BA50FB31847BC212229FD611598D9E8D0F15F7811732E7AEA087A5CD'
 '0.8.35-rc.14'='2AF77DB439F6CEF3A0816D7395874DBDA70A3102944BC5108F868EA887142D95'
 '0.8.35-rc.13'='29D47571A2B56EF5AAB8552B5F8FBE68099149E2DA82FD637F4F54A901DF5F25'
 '0.8.35-rc.12'='990B7E73D2BB962DCC43BC28C78FDD746504CB38C437254476BA0812E2B649C7'
 '0.8.35-rc.11'='DDF46F2103F12AFC208D8DCD78F034E03513FCA36F5F4750A0EDACFCC3D5B8C0'
 '0.8.35-rc.10'='A1DFB66EC33BB09AB2CCCBFAE3265D0BE3EC7A092B21A36350295A71F58FADDF'
 '0.8.35-rc.9'='4C54BE9E41B06C3A58C32628B4AFF78CA751DAA55F590FEFFB62ACAC52BB7299'
 '0.8.35-rc.8'='CBBB3722AD531311142F47C00F7BF8F904DE2ACD785F8BEBCA44C2D6002F0977'
 '0.8.35-rc.7'='8E736E7F1693827053A96B0213B9926F1B4A9109F07CBEEA7F45BADFFECDE1D1'
 '0.8.34'='71E19521FA004235B0E56FE4A4B4766EE855D6C19FDA8B967366F5CE030026C7'
 '0.8.35-rc.2'='79022218C93F9B3D32ADD260F28B2D39E23CACA3E44B9EA4FB64002772E611C4'
 '0.8.35-rc.5'='25FB74F7E373651209DFD24F8C93DE188C3F0CF985B6B668A6E12ACAB2F1BDA7'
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
if($OfflineInstall){
 # npm only sees a fresh local project, private cache and pinned file: archives.
 $profile=(New-Item -ItemType Directory -Path "$work/离线 安装").FullName
 $modules=Join-Path $profile 'node_modules/dsh-skydive-plus'
 [IO.File]::WriteAllText("$profile/package.json",'{"name":"isolated-skydive-test","private":true}')
 [IO.File]::WriteAllText("$profile/fixture-settings.json",'{"unchanged":true}')
 foreach($name in 'user','global'){[IO.File]::WriteAllText("$work/$name.npmrc",'')}
 $flags=@('--offline','--ignore-scripts','--no-audit','--no-fund','--no-bin-links','--no-update-notifier','--logs-max=0','--progress=false','--workspaces=false',
  '--cache',"$work/npm-cache",'--prefix',$profile,'--userconfig',"$work/user.npmrc",'--globalconfig',"$work/global.npmrc")
 Push-Location $profile
 try{
  $previous='empty'
  foreach($version in $rc,'0.8.34',$rc,'0.8.35-rc.5',$rc,'0.8.35-rc.7',$rc,'0.8.35-rc.8',$rc,'0.8.35-rc.9',$rc,'0.8.35-rc.10',$rc,'0.8.35-rc.11',$rc,'0.8.35-rc.12',$rc,'0.8.35-rc.13',$rc,'0.8.35-rc.14',$rc,'0.8.35-rc.15',$rc,'0.8.35-rc.16',$rc,'0.8.35-rc.17',$rc,'0.8.35-rc.18',$rc){
   $tgz="$root/test-output/dsh-skydive-plus-$version.tgz"
   if((Get-FileHash -LiteralPath $tgz).Hash -cne $pins[$version]){throw 'Archive changed'}
   npm.cmd install @flags --save-exact $tgz
   if($LASTEXITCODE){throw "npm failed $previous -> $version"}
   $installed=Get-Content "$modules/package.json" -Raw | ConvertFrom-Json
   $lock=Get-Content "$profile/package-lock.json" -Raw | ConvertFrom-Json -AsHashtable
   $entry=$lock.packages.'node_modules/dsh-skydive-plus'
   $integrity='sha512-'+[Convert]::ToBase64String([Convert]::FromHexString((Get-FileHash $tgz -Algorithm SHA512).Hash))
   if($entry.integrity -cne $integrity -or $entry.version -cne $version -or $installed.version -cne $version -or
      (Get-CycleSignature $modules) -cne $sign[$version] -or
      @(Get-ChildItem -LiteralPath $modules -File -Force -Recurse).Count -ne $sign[$version].Split('|').Count -or
      [IO.File]::ReadAllText("$profile/fixture-settings.json") -cne '{"unchanged":true}'){throw "Offline mismatch $previous -> $version"}
   if($version -eq $rc){
    node --experimental-import-meta-resolve "$PSScriptRoot/package-metadata.mjs" $modules $rc
    if($LASTEXITCODE){throw 'Offline installed metadata mismatch'}
   }
   "PASS isolated npm offline $previous -> $version, exact files, lock integrity and adjacent settings"
   $previous=$version
  }
  # Keep the known-good profile out of npm ci's replacement directory.
  # A different cache and a sibling project model a disconnected restore.
  $stage=(New-Item -ItemType Directory -Path "$work/重建 副本").FullName
  $cleanFlags=$flags.Clone()
  $cleanFlags[[array]::IndexOf($cleanFlags,$profile)]=$stage
  $cleanFlags[[array]::IndexOf($cleanFlags,"$work/npm-cache")]="$work/empty-cache"
  foreach($m in 'package.json','package-lock.json'){Copy-Item -LiteralPath "$profile/$m" -Destination $stage}
  $locked=(Get-FileHash "$stage/package-lock.json").Hash
  Push-Location $stage
  try{
   npm.cmd ci @cleanFlags
   if($LASTEXITCODE -or (Get-CycleSignature "$stage/node_modules/dsh-skydive-plus") -cne $sign[$rc] -or
       (Get-FileHash "$stage/package-lock.json").Hash -cne $locked){throw 'Fresh cache restore failed'}
   'PASS offline lockfile restore in new staging profile with empty cache'
   $stageModule="$stage/node_modules/dsh-skydive-plus"
   [IO.File]::WriteAllText("$stageModule/client.js","simulated incomplete install")
   [IO.File]::WriteAllText("$stageModule/icon.png","damaged")
   $settings=(Get-FileHash "$profile/fixture-settings.json").Hash
   $repairArgs=@{PluginRoot=$stageModule;Archive=$tgz;Sha512=(Get-FileHash $tgz -Algorithm SHA512).Hash}
   $damage=Get-CycleSignature $stageModule
   if(((& $repair @repairArgs).Changed -join ',') -cne 'client.js,icon.png'){throw 'Installed damage not detected'}
   & $repair @repairArgs -Repair | Out-Null
   if((Get-CycleSignature $stageModule) -cne $sign[$rc]){throw 'Installed repair mismatch'}
   & $repair @repairArgs -Rollback | Out-Null
   if((Get-CycleSignature $stageModule) -cne $damage){throw 'Installed rollback mismatch'}
   & $repair @repairArgs -Repair | Out-Null
   & $repair @repairArgs -Finalize -ConfirmFinalize | Out-Null
   if((Get-CycleSignature $stageModule) -cne $sign[$rc] -or (Get-CycleSignature $modules) -cne $sign[$rc] -or
      (Get-FileHash "$profile/fixture-settings.json").Hash -cne $settings -or
      (Get-FileHash "$stage/package-lock.json").Hash -cne $locked){throw 'Repaired profile changed'}
   'PASS installed JS and PNG damage, repair, undo and finalize with unchanged lockfile and original profile'
  }finally{Pop-Location}
 }finally{Pop-Location}
 return
}
$archive="$root/test-output/dsh-skydive-plus-$rc.tgz"
$opts=@{Archive=$archive;Sha512=(Get-FileHash $archive -Algorithm SHA512).Hash;PluginRoot=$live}
foreach($version in '0.8.34','0.8.35-rc.2','0.8.35-rc.5','0.8.35-rc.7','0.8.35-rc.8','0.8.35-rc.9','0.8.35-rc.10','0.8.35-rc.11','0.8.35-rc.12','0.8.35-rc.13','0.8.35-rc.14','0.8.35-rc.15','0.8.35-rc.16','0.8.35-rc.17','0.8.35-rc.18'){
 Copy-Item -LiteralPath "$work/$version" -Destination $live -Recurse
 $refused=$false
 try{& $repair @opts -Repair|Out-Null}catch{if($_.Exception.Message -notlike '*version mismatch*'){throw};$refused=$true}
 if(!$refused -or (Get-CycleSignature $live) -cne $sign[$version]){throw 'Wrong-version repair'}
 Rename-Item -LiteralPath $live -NewName "saved-$version"
 Copy-Item -LiteralPath "$work/$rc" -Destination $live -Recurse
 if((Get-CycleSignature $live) -cne $sign[$rc] -or (& $repair @opts).Changed.Count){throw 'Staging mismatch'}
 $damaged=@('Bar.xaml','icon.png','locale/en.json','locale/zh.json')
 foreach($member in $damaged){[IO.File]::WriteAllText("$live/$member","test-damage")}
 $broken=Get-CycleSignature $live
 $member=if($version -eq '0.8.34'){'locale/zh.json'}else{'locale/en.json'}
 $reader=[IO.File]::OpenRead("$live/$member")
 try{
  $refused=$false
  try{& $repair @opts -Repair|Out-Null}
  catch{if($_.Exception.Message -notlike 'Cannot replace *' -or !$_.Exception.Message.EndsWith('Cannot lock recovery file.')){throw};$refused=$true}
  $audit=& $repair @opts
  if(!$refused -or $audit.RecoveryMarker -cne 'None' -or [IO.Path]::Exists($audit.State) -or
     ($audit.Changed -join ',') -cne ($damaged -join ',') -or (Get-CycleSignature $live) -cne $broken){
   throw "Shared lock changed the fixture for $member"
  }
 }finally{$reader.Dispose()}
 "PASS $member occupied before repair, no state created, 11 files unchanged"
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
 "PASS isolated directory swap $version -> $rc -> $version, wrong-version refusal, damage, repair, undo and repair, all old and 11 new files verified including icon and both locales"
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
node --experimental-import-meta-resolve "$PSScriptRoot/package-metadata.mjs" $live $rc
if($LASTEXITCODE){throw 'Repaired package metadata failed'}
powershell.exe -NoProfile -NonInteractive -STA -File "$PSScriptRoot/candidate-offline.ps1" -Binary "$live/Skydive.exe"
if($LASTEXITCODE){throw 'Packaged offline checks failed'}
# Only use a fresh copy under this run's random scratch directory. Model
# process loss on either side of every atomic replacement, never kill a process.
if($RecoveryCuts){
 $trial="$work/interrupted"
 Copy-Item -LiteralPath "$work/$rc" -Destination $trial -Recurse
 $params=$opts.Clone()
 $params.PluginRoot=$trial
 $members='voice-on-demand','Bar.xaml','Skydive.exe','client.js','cordis.patch.yml','README.md','package.json','index.js','icon.png','locale/en.json','locale/zh.json'
 $missing='voice-on-demand','client.js','README.md','index.js','locale/zh.json'
 function Get-CutSignature {
  ($members | ForEach-Object {
   if([IO.File]::Exists("$trial/$_")){(Get-FileHash -LiteralPath "$trial/$_").Hash}else{'-'}
  }) -join '|'
 }
 $healthy=Get-CutSignature
 foreach($member in $members){
  if($member -in $missing){[IO.File]::Move("$trial/$member","$work/aside-"+[IO.Path]::GetFileName($member))}
  elseif($member -eq 'package.json'){[IO.File]::AppendAllText("$trial/$member"," ")}
  else{[IO.File]::WriteAllText("$trial/$member","broken $member")}
 }
 $broken=Get-CutSignature
 $audit=& $repair @params
 if(($audit.Changed -join '|') -cne ($members -join '|')){throw 'Unexpected repair order'}
 $state=$audit.State
 if([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($state)) -ine [IO.Path]::GetFullPath($trial)){throw 'Unexpected fixture state'}
 [IO.File]::WriteAllText("$trial/unrelated.txt",'untouched')
 for($cut=0;$cut -le $members.Count;$cut++){
  foreach($marker in 'journal.json','rollback.json'){
   & $repair @params -Repair | Out-Null
   if((Get-CutSignature) -cne $healthy){throw 'Initial repair failed'}
   [IO.File]::Move("$state/complete.json","$state/$marker")
   for($k=$members.Count-1;$k -ge $cut;$k--){
    $name=$members[$k]
    if($name -in $missing){[IO.File]::Move("$trial/$name","$state/$k.new")}
    else{[IO.File]::Replace("$state/$k.old","$trial/$name","$state/$k.new")}
   }
   $interrupted=Get-CutSignature
   if((& $repair @params).RecoveryMarker -cne $marker -or (Get-CutSignature) -cne $interrupted){throw 'Unstable inspection'}
   if($marker -eq 'journal.json'){
    & $repair @params -Repair | Out-Null
    if((Get-CutSignature) -cne $healthy){throw "Failed repair at $cut"}
   }else{
    $refused=$false
    try{& $repair @params -Repair | Out-Null}
    catch{if($_.Exception.Message -notlike 'Rollback interrupted*'){throw};$refused=$true}
    if(!$refused -or (Get-CutSignature) -cne $interrupted){throw "Wrong direction accepted at $cut"}
   }
   & $repair @params -Rollback | Out-Null
   if((Get-CutSignature) -cne $broken -or [IO.Path]::Exists($state) -or
      [IO.File]::ReadAllText("$trial/unrelated.txt") -cne 'untouched'){throw "Failed rollback at $cut"}
  }
  "PASS interrupted repair and rollback at $cut/11 applied, opposite repair refused, unrelated file preserved"
 }
}
if($HostCycles){
 node "$PSScriptRoot/candidate-host.mjs" $live
 if($LASTEXITCODE){throw 'Candidate host cycles failed'}
}
if($PackageOnly -or $HostCycles -or $RecoveryCuts){return}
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
