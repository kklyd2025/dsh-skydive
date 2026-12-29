#Requires -Version 7.3
param()
$ErrorActionPreference='Stop'
. "$PSScriptRoot/repair-fixture.ps1"
$repairScript=Join-Path $PSScriptRoot '../repair-plus.ps1'
$scratch=Get-Item -LiteralPath "$PSScriptRoot/../../.scratch" -Force
if(!$scratch.PSIsContainer -or ($scratch.Attributes -band [IO.FileAttributes]::ReparsePoint)){
 throw 'Expected a real project scratch directory'
}

function Assert-SkydiveFixturePath([string]$Path){
 $item=Get-Item -LiteralPath $Path -Force
 while($item -and $item.FullName -cne $work.FullName){
  if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Linked fixture path $Path"}
  $item=if($item -is [IO.DirectoryInfo]){$item.Parent}else{$item.Directory}
 }
 if(!$item){throw "Fixture escaped its temporary directory $Path"}
}

# Check the entire temporary tree for unexpected writes during inspection.
# A repair can create rollback data, so compare just the original plugin
# members and unrelated sentinel files when checking restored contents.
function Get-SkydiveFixtureState([switch]$Tree,[switch]$WithoutHistory){
 $items=if($Tree){
  Get-ChildItem -LiteralPath $work.FullName -Force -Recurse | Sort-Object FullName | ForEach-Object FullName
 }else{$members}
 $lines=foreach($path in $items){
  if($WithoutHistory -and ($path -ceq $state -or
     $path.StartsWith($state+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase))){continue}
  if(!(Test-Path -LiteralPath $path)){"$path missing";continue}
  $item=Get-Item -LiteralPath $path -Force
  if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Unexpected link $path"}
  if($item.PSIsContainer){"$path directory";continue}
  $stamp=if($Tree){$item.LastWriteTimeUtc.Ticks}else{''}
  "$path $stamp $((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash)"
 }
 $lines -join "`n"
}

function Assert-SkydiveRepairResult([object[]]$Result,[string[]]$Expected){
 if($Result.Count -ne 1 -or $Result[0].Changed -isnot [array] -or
    $Result[0].Changed.Count -ne $Expected.Count -or
    (($Result[0].Changed | Sort-Object) -join '|') -cne (($Expected | Sort-Object) -join '|')){
  throw "Unexpected repair report. Expected [$($Expected -join ', ')] and got [$($Result.Changed -join ', ')]"
 }
}

function Assert-SkydiveRepairFailure([string]$Case,[scriptblock]$Invoke){
 try{$null=& $Invoke}catch{return}
 throw "Expected repair rejection for $Case"
}

function Assert-InspectionMarker([string]$Expected){
 $snapshot=Get-SkydiveFixtureState -Tree
 $report=& $repairScript @options
 if($report.RecoveryMarker -cne $Expected -or (Get-SkydiveFixtureState -Tree) -cne $snapshot){
  throw "Read-only inspection marker expected $Expected got $($report.RecoveryMarker)"
 }
 "PASS read-only marker $Expected"
}
function Assert-SkydiveHistoryPreserved([string]$Case,[scriptblock]$Operation){
 $snapshot=Get-SkydiveFixtureState -Tree
 Assert-SkydiveRepairFailure $Case $Operation
 if((Get-SkydiveFixtureState -Tree) -cne $snapshot){throw "Rejected operation changed files during $Case"}
}

function Assert-SkydiveFinalize([string[]]$Expected){
 $installed=Get-SkydiveFixtureState -Tree -WithoutHistory
 $report=@(& $repairScript @options -Finalize -ConfirmFinalize)
 Assert-SkydiveRepairResult $report $Expected
 if($report[0].Mode -cne 'Finalize' -or $report[0].Version -cne $fixture.Version -or
    [IO.Path]::Exists($state) -or (Get-SkydiveFixtureState -Tree) -cne $installed -or
    (Get-SkydiveFixtureState) -cne $healthy){throw 'Cleanup changed installed files or left recovery data'}
}

$name='repair-plus-check-'+[guid]::NewGuid().ToString('N')
$work=New-Item -ItemType Directory -Path (Join-Path $scratch.FullName $name)
$previousTemp,$previousTmp,$previousTmpDir=$env:TEMP,$env:TMP,$env:TMPDIR
try{
 $env:TEMP=$env:TMP=$env:TMPDIR=$scratch.FullName
 $fixture=New-SkydiveRepairFixture -Root $work.FullName -Version '0.8.35-rc.1'
 $plugin=$fixture.PluginRoot
 Assert-SkydiveFixturePath $plugin
 Assert-SkydiveFixturePath $fixture.Archive
 $options=@{PluginRoot=$plugin;Archive=$fixture.Archive;Sha512=$fixture.Sha512}
 $manifest=Join-Path $plugin 'package.json'
 $main=Join-Path $plugin 'index.js'
 $layout=Join-Path $plugin 'Bar.xaml'
 $client=Join-Path $plugin 'client.js'
 $changes=@('index.js','Bar.xaml','client.js')
 foreach($path in $manifest,$main,$layout,$client){Assert-SkydiveFixturePath $path}
 $extra=New-Item -ItemType Directory -Path (Join-Path $plugin 'local-check-data')
 [IO.File]::WriteAllText((Join-Path $extra.FullName 'settings.json'),'{"keep":true}')
 [IO.File]::WriteAllText((Join-Path $plugin 'unmanaged.txt'),'keep this file')
 $members=@(Get-ChildItem -LiteralPath $plugin -Recurse -File -Force | ForEach-Object FullName)
 $healthy=Get-SkydiveFixtureState
 $intactTree=Get-SkydiveFixtureState -Tree
 Assert-InspectionMarker 'None'
 Assert-SkydiveRepairResult @(& $repairScript @options) @()
 if((Get-SkydiveFixtureState -Tree) -cne $intactTree){throw 'Inspection modified the intact fixture'}
 Remove-Item -LiteralPath $main,$layout
 [IO.File]::WriteAllBytes($client,[byte[]](0,255,82,17))
 $broken=Get-SkydiveFixtureState
 $brokenTree=Get-SkydiveFixtureState -Tree
 Assert-SkydiveRepairResult @(& $repairScript @options) $changes
 if((Get-SkydiveFixtureState -Tree) -cne $brokenTree){throw 'Inspection modified the damaged fixture'}
 'PASS read-only checks identify two missing members and one corrupt member'

 $wrong=$options.Clone()
 $hash=[string]$fixture.Sha512
 $mid=[int]($hash.Length/2)
 $replacement=if($hash[$mid] -ceq 'a'){'b'}else{'a'}
 $wrong.Sha512=$hash.Remove($mid,1).Insert($mid,$replacement)
 Assert-SkydiveRepairFailure 'wrong archive digest' {& $repairScript @wrong -Repair}
 if((Get-SkydiveFixtureState) -cne $broken){throw 'Digest mismatch modified the plugin'}
 $versionText=[IO.File]::ReadAllText($manifest)
 $versionBytes=[IO.File]::ReadAllBytes($manifest)
 if(!$versionText.Contains($fixture.Version)){throw 'Missing fixture version'}
 try{
  [IO.File]::WriteAllText($manifest,$versionText.Replace($fixture.Version,'0.8.35-rc.2'))
  $otherVersion=Get-SkydiveFixtureState
  Assert-SkydiveRepairFailure 'different installed version' {& $repairScript @options -Repair}
  if((Get-SkydiveFixtureState) -cne $otherVersion){throw 'Version mismatch modified the plugin'}
  $invalid=@(
   '"version":"0.8.34"','"name":"other"','"VERSION":"0.8.34"','"na\u006de":"other"',
   '"meta":[{"key":1,"KEY":2}]','"scripts":{"test":"placeholder"}'
  )
  foreach($field in $invalid){
   [IO.File]::WriteAllText($manifest,$versionText.Insert($versionText.IndexOf('{')+1,$field+','))
   Assert-SkydiveHistoryPreserved "inspect $field" {& $repairScript @options}
   Assert-SkydiveHistoryPreserved "repair $field" {& $repairScript @options -Repair}
  }
  'PASS 6 ambiguous or scripted installed manifests refused on inspection and repair without changes'
  [IO.File]::WriteAllText($manifest,$versionText.Insert($versionText.IndexOf('{')+1,'"meta":[{"key":1},{"key":2}],'))
  Assert-SkydiveRepairResult @(& $repairScript @options) ($changes+@('package.json'))
  'PASS distinct metadata objects with matching key names remain repairable'
 }finally{[IO.File]::WriteAllBytes($manifest,$versionBytes)}
 $lock=[IO.File]::Open($client,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
 try{
  Assert-SkydiveRepairFailure 'locked damaged member' {& $repairScript @options -Repair}
 }finally{$lock.Dispose()}
 if((Get-SkydiveFixtureState) -cne $broken){throw 'Locked plugin left a partial repair'}
 'PASS digest, version and exclusive file lock failures leave the plugin untouched'

 # Change only the free-space reading in a private script copy. No drive
 # quotas, large files, real installation paths or external downloads.
 $probe='[IO.DriveInfo]::new([IO.Path]::GetPathRoot($root)).AvailableFreeSpace'
 $scriptText=[IO.File]::ReadAllText($repairScript)
 if(!$scriptText.Contains($probe)){throw 'Capacity probe missing'}
 $limited=Join-Path $work.FullName 'limited.ps1'
 [IO.File]::WriteAllText($limited,$scriptText.Replace($probe,'$mockFreeBytes'))
 Copy-Item -LiteralPath "$PSScriptRoot/../PlusArchive.ps1" -Destination $work.FullName
 $mockFreeBytes=0L
 $expectLowSpace={
  $snapshot=Get-SkydiveFixtureState -Tree
  try{$null=& $limited @options -Repair;throw 'Unexpected repair success'}
  catch{if($_.Exception.Message -notlike 'Insufficient space*'){throw}}
  if((Get-SkydiveFixtureState -Tree) -cne $snapshot){throw 'Low space altered installation or repair history'}
 }
 & $expectLowSpace
 'PASS simulated empty drive rejected before creating journal or staging directory'
 $liveStream=$client+':guard'
 [IO.File]::WriteAllText($liveStream,'prior content')
 try{
  Assert-SkydiveHistoryPreserved 'live file with extra stream before repair' {& $repairScript @options -Repair}
  if([IO.File]::ReadAllText($liveStream) -cne 'prior content'){throw 'Lost additional live stream'}
 }finally{[IO.File]::Delete($liveStream)}
 'PASS live file with extra stream refused before staging'

 Assert-SkydiveRepairResult @(& $repairScript @options -Repair) $changes
 if((Get-SkydiveFixtureState) -cne $healthy){throw 'Repair changed unrelated files or failed to restore originals'}
 $fixedTree=Get-SkydiveFixtureState -Tree
 Assert-SkydiveRepairResult @(& $repairScript @options -Repair) @()
 if((Get-SkydiveFixtureState -Tree) -cne $fixedTree){throw 'Repeated repair changed the fixture or rollback state'}
 Assert-SkydiveRepairResult @(& $repairScript @options -Rollback) $changes
 if((Get-SkydiveFixtureState) -cne $broken){throw 'Rollback lost prior bytes or recreated a previously absent member'}
 'PASS repair, idempotent second repair, exact rollback and unrelated file preservation'

 $state=(& $repairScript @options).State
 $journal=Join-Path $state 'journal.json'
 $complete=Join-Path $state 'complete.json'
 $undo=Join-Path $state 'rollback.json'
 $finalizing=Join-Path $state 'finalizing.json'
 $cleanup={& $repairScript @options -Finalize -ConfirmFinalize}
 $entryStage=Join-Path $state '7.new'
 $savedClient=Join-Path $state '3.old'
 # A reader that denies delete allows hashing but prevents replacement.
 $lock=[IO.File]::OpenRead($client)
 try{
  Assert-SkydiveHistoryPreserved 'shared read must fail before staging' {& $repairScript @options -Repair}
 }finally{$lock.Dispose()}
 'PASS shared read lock rejected before creating repair state'

 # Inject a real lock only after the first replacement in an isolated copy.
 $lateScript=Join-Path $work.FullName 'late-lock.ps1'
 $loop='foreach($name in $changes){Invoke-RepairStep $name $false}'
 if(!$scriptText.Contains($loop)){throw 'Replacement loop missing'}
 $late=[pscustomobject]@{Handle=$null}
 $lateLoop='foreach($name in $changes){Invoke-RepairStep $name $false;if($name -ceq "Bar.xaml"){$late.Handle=[IO.File]::OpenRead((Join-Path $root "client.js"))}}'
 [IO.File]::WriteAllText($lateScript,$scriptText.Replace($loop,$lateLoop))
 try{
  Assert-SkydiveRepairFailure 'replacement blocked after first write' {& $lateScript @options -Repair}
  if(!$late.Handle){throw 'Late lock was not exercised'}
 }finally{if($late.Handle){$late.Handle.Dispose()}}
 if((Get-SkydiveFixtureState) -cne $broken -or ![IO.File]::Exists($journal) -or
    ![IO.File]::Exists((Join-Path $state '1.new'))){throw 'Partial repair was not reversed and staged'}
 Assert-SkydiveHistoryPreserved 'unfinished repair' $cleanup
 Assert-InspectionMarker 'journal.json'
 $firstStage=Join-Path $state '1.new'
 $bytesNeeded=[IO.FileInfo]::new($firstStage).Length
 if($bytesNeeded -le 0){throw 'Missing staged fixture'}
 [IO.File]::Delete($firstStage)
 $mockFreeBytes=$bytesNeeded-1
 & $expectLowSpace
 $mockFreeBytes=$bytesNeeded
 Assert-SkydiveRepairResult @(& $limited @options -Repair) $changes
 if((Get-SkydiveFixtureState) -cne $healthy){throw 'Resumed repair changed target contents'}
 "PASS resume missingBytes=$bytesNeeded refuses one byte short and reuses other verified stages"
 Assert-SkydiveRepairResult @(& $repairScript @options -Rollback) $changes
 Assert-SkydiveRepairResult @(& $repairScript @options -Repair) $changes
 if((Get-SkydiveFixtureState) -cne $healthy){throw 'Repair retry failed'}
 'PASS replacement lock restores earlier changes and permits retry'

 # Recreate on-disk states left before the last move in each direction.
 [IO.File]::Move($complete,$journal)
 [IO.File]::Move($main,$entryStage)
 Assert-SkydiveRepairResult @(& $repairScript @options -Repair) $changes
 if((Get-SkydiveFixtureState) -cne $healthy){throw 'Interrupted repair failed to resume'}
 [IO.File]::Move($complete,$undo)
 [IO.File]::Move($main,$entryStage)
 Assert-InspectionMarker 'rollback.json'
 $paused=Get-SkydiveFixtureState -Tree
 Assert-SkydiveRepairFailure 'wrong recovery direction' {& $repairScript @options -Repair}
 if((Get-SkydiveFixtureState -Tree) -cne $paused){throw 'Repair silently continued rollback'}
 Assert-SkydiveHistoryPreserved 'unfinished rollback' $cleanup
 $stageStream=$entryStage+':keep'
 [IO.File]::WriteAllText($stageStream,'keep')
 Assert-SkydiveHistoryPreserved 'rollback stage has extra data' {& $repairScript @options -Rollback}
 if([IO.File]::ReadAllText($stageStream) -cne 'keep'){throw 'Lost staged stream'}
 [IO.File]::Delete($stageStream)
 'PASS interrupted rollback protects extra data attached to staged files'
 Assert-SkydiveRepairResult @(& $repairScript @options -Rollback) $changes
 if((Get-SkydiveFixtureState) -cne $broken -or [IO.Directory]::Exists($state)){throw 'Interrupted rollback failed to resume'}
 'PASS simulated repair and rollback interruptions resume only in the requested direction'

 # Simulate a power loss after all previous files were restored, at each
 # possible point while disposing of the three verified staging files.
 foreach($count in 0..3){
  Assert-SkydiveRepairResult @(& $repairScript @options -Repair) $changes
  [IO.File]::Move($complete,$undo)
  $clientStage=Join-Path $state '3.new'
  [IO.File]::Move($main,$entryStage)
  [IO.File]::Replace($savedClient,$client,$clientStage)
  [IO.File]::Move($layout,$firstStage)
  $stages=@($entryStage,$clientStage,$firstStage)
  for($i=0;$i -lt $count;$i++){[IO.File]::Delete($stages[$i])}
  Assert-SkydiveHistoryPreserved 'wrong direction during rollback cleanup' {& $repairScript @options -Repair}
  if($count -lt $stages.Length){
   $occupied=[IO.File]::OpenRead($stages[-1])
   try{Assert-SkydiveHistoryPreserved 'occupied final stage during rollback cleanup' {& $repairScript @options -Rollback}}
   finally{$occupied.Dispose()}
  }
  $mockFreeBytes=0L
  Assert-SkydiveRepairResult @(& $limited @options -Rollback) $changes
  if((Get-SkydiveFixtureState) -cne $broken -or [IO.Directory]::Exists($state)){throw "Cleanup resume failed at $count"}
 }
 'PASS four rollback cleanup boundaries resume at zero simulated space without changing restored bytes'

 Assert-SkydiveRepairResult @(& $repairScript @options -Repair) $changes
 $original=[IO.File]::ReadAllBytes($savedClient)
 [IO.File]::WriteAllText($savedClient,'changed backup')
 $modified=Get-SkydiveFixtureState -Tree
 Assert-SkydiveHistoryPreserved 'edited backup before cleanup' $cleanup
 Assert-SkydiveRepairFailure 'changed backup' {& $repairScript @options -Rollback}
 if((Get-SkydiveFixtureState -Tree) -cne $modified){throw 'Edited backup was restored'}
 [IO.File]::WriteAllBytes($savedClient,$original)
 'PASS rollback refuses modified backup before touching live files'
 $resumeRepair={& $repairScript @options -Repair}
 $reverseRepair={& $repairScript @options -Rollback}
 foreach($extraName in 'keep.txt','1.old','6.new','7.new'){
  $extraPath=Join-Path $state $extraName
  if([IO.Path]::Exists($extraPath)){throw 'Recovery fixture collision'}
  [IO.File]::WriteAllText($extraPath,'unrelated')
  Assert-SkydiveHistoryPreserved "unexpected rollback member $extraName" $reverseRepair
  Assert-SkydiveHistoryPreserved "unexpected repair member $extraName" $resumeRepair
  [IO.File]::Delete($extraPath)
 }
 'PASS unrelated, impossible and out-of-step files refused before repair or rollback'
 $missingMarker=Join-Path $work.FullName 'detached.json'
 Assert-InspectionMarker 'complete.json'
 [IO.File]::Copy($complete,$journal)
 try{Assert-InspectionMarker 'Ambiguous'}finally{[IO.File]::Delete($journal)}
 [IO.File]::Move($complete,$missingMarker)
 Assert-InspectionMarker 'Unknown'
 try{
  Assert-SkydiveHistoryPreserved 'repair without history marker' $resumeRepair
  Assert-SkydiveHistoryPreserved 'rollback without history marker' $reverseRepair
 }finally{[IO.File]::Move($missingMarker,$complete)}
 'PASS orphan backups rejected even when installed bytes match'
 $validRecord=[IO.File]::ReadAllText($complete)
 $dupMember=$validRecord.Replace('"before":{','"before":{"index.js":"-",')
 if($dupMember -ceq $validRecord){throw 'Missing compact recovery object'}
 foreach($bad in $validRecord.Insert(1,'"extra":false,'),$validRecord.Insert(1,'"archive":"bad",'),$dupMember){
  [IO.File]::WriteAllText($complete,$bad)
  foreach($operation in $resumeRepair,$reverseRepair,$cleanup){
   Assert-SkydiveHistoryPreserved 'ambiguous completed record' $operation
  }
 }
 [IO.File]::WriteAllText($complete,$validRecord)
 'PASS duplicate top-level and nested journal keys and unknown fields refused in all three modes'
 foreach($file in $savedClient,$complete){
  $extraPath=$file+':keep'
  [IO.File]::WriteAllText($extraPath,'must stay')
  Assert-SkydiveHistoryPreserved 'extra stream before rollback' $reverseRepair
  if([IO.File]::ReadAllText($extraPath) -cne 'must stay'){throw 'Lost rollback stream'}
  [IO.File]::Delete($extraPath)
  $held=[IO.File]::OpenRead($file)
  try{Assert-SkydiveHistoryPreserved 'read lock before rollback' $reverseRepair}
  finally{$held.Dispose()}
 }
 'PASS occupied or multi-stream recovery files leave completed repair untouched'
 foreach($file in $client,$layout){
  $held=[IO.File]::OpenRead($file)
  try{Assert-SkydiveHistoryPreserved 'live rollback target occupied' $reverseRepair}
  finally{$held.Dispose()}
  $liveStream=$file+':guard'
  [IO.File]::WriteAllText($liveStream,'late content')
  try{
   Assert-SkydiveHistoryPreserved 'live rollback target with extra stream' $reverseRepair
   if([IO.File]::ReadAllText($liveStream) -cne 'late content'){throw 'Lost later live stream'}
  }finally{[IO.File]::Delete($liveStream)}
 }
 'PASS all rollback targets checked before reversing first replacement'
 $cleanClient=[IO.File]::ReadAllBytes($client)
 [IO.File]::WriteAllText($client,'edited after repair')
 $edited=Get-SkydiveFixtureState
 Assert-SkydiveRepairFailure 'changed rollback target' {& $repairScript @options -Rollback}
 if((Get-SkydiveFixtureState) -cne $edited){throw 'Rollback replaced a later edit or partially applied'}
 'PASS rollback refused after the repaired target was edited'
 Assert-SkydiveHistoryPreserved 'changed installed file' $cleanup
 Assert-SkydiveHistoryPreserved 'repeated repair over existing backups' {& $repairScript @options -Repair}
 [IO.File]::WriteAllBytes($client,$cleanClient)

 # Retire rollback data only after explicit confirmation. Inspection and
 # failed attempts must not replace or consume the completed journal.
 Assert-SkydiveHistoryPreserved 'missing cleanup confirmation' {& $repairScript @options -Finalize}
 Assert-SkydiveHistoryPreserved 'confirmation alone' {& $repairScript @options -ConfirmFinalize}
 Assert-SkydiveHistoryPreserved 'wrong package for cleanup' {& $repairScript @wrong -Finalize -ConfirmFinalize}
 Assert-SkydiveFixturePath $state
 foreach($entry in $savedClient,$complete){
  $extra=$entry+':guard'
  [IO.File]::WriteAllText($extra,'preserve')
  Assert-SkydiveHistoryPreserved 'recovery member with an extra stream' $cleanup
  if([IO.File]::ReadAllText($extra) -cne 'preserve'){throw 'Recovery stream changed'}
  [IO.File]::Delete($extra)
 }
 'PASS backup and journal with extra streams remain intact'
 foreach($foreignName in 'keep.txt','7.old','3.new'){
  $foreign=Join-Path $state $foreignName
  if([IO.Path]::Exists($foreign)){throw 'Unexpected cleanup fixture collision'}
  [IO.File]::WriteAllText($foreign,'foreign data')
  Assert-SkydiveHistoryPreserved "unrelated recovery data $foreignName" $cleanup
  [IO.File]::Delete($foreign)
 }
 $foreignDir=New-Item -ItemType Directory -Path (Join-Path $state 'unrelated')
 $nestedFile=Join-Path $foreignDir.FullName 'preserve.txt'
 [IO.File]::WriteAllText($nestedFile,'unrelated nested content')
 Assert-SkydiveHistoryPreserved 'foreign recovery directory' $cleanup
 [IO.File]::Delete($nestedFile)
 [IO.Directory]::Delete($foreignDir.FullName,$false)
 $guardFile=Join-Path $plugin '.skydive-repair.lock'
 $guard=[IO.File]::Open($guardFile,[IO.FileMode]::CreateNew,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
 try{
  if((& $repairScript @options).RecoveryMarker -cne 'Locked'){throw 'Concurrent inspection missed the repair lock'}
  'PASS read-only marker Locked'
  Assert-SkydiveRepairFailure 'concurrent cleanup' $cleanup
 }finally{$guard.Dispose();[IO.File]::Delete($guardFile)}
 if(![IO.File]::Exists($complete) -or ![IO.File]::Exists($savedClient)){throw 'Concurrent cleanup consumed rollback data'}
 [IO.File]::Delete($savedClient)
 Assert-SkydiveHistoryPreserved 'missing backup before cleanup' $cleanup
 [IO.File]::WriteAllBytes($savedClient,$original)
 $readyTree=Get-SkydiveFixtureState -Tree
 Assert-SkydiveRepairResult @(& $repairScript @options) @()
 if((Get-SkydiveFixtureState -Tree) -cne $readyTree){throw 'Inspection consumed a completed repair'}
 Assert-SkydiveFinalize $changes
 Assert-SkydiveHistoryPreserved 'already finalized' $cleanup
 'PASS explicit cleanup verifies the live installation, backups and exact recovery membership without changing unrelated files'

 # Damage the same version again. Rollback must restore only this round,
 # including both distinct damaged files, without reviving missing files
 # from the first round.
 $second=@('Bar.xaml','client.js')
 [IO.File]::WriteAllText($layout,'second damaged layout')
 [IO.File]::WriteAllText($client,'second damaged client')
 $secondBroken=Get-SkydiveFixtureState
 Assert-SkydiveRepairResult @(& $repairScript @options -Repair) $second
 Assert-SkydiveRepairResult @(& $repairScript @options -Rollback) $second
 if((Get-SkydiveFixtureState) -cne $secondBroken -or [IO.Path]::Exists($state)){throw 'Second repair reused earlier backups'}
 Assert-SkydiveRepairResult @(& $repairScript @options -Repair) $second
 if((Get-SkydiveFixtureState) -cne $healthy){throw 'Same-version second repair failed'}
 'PASS same-version second damage, fresh rollback and repair'

 # Reproduce a crash after the journal transition. Only a consecutive
 # prefix of backups can have disappeared under ordered cleanup.
 Assert-SkydiveFixturePath $state
 $savedLayout=Join-Path $state '1.old'
 $secondClient=[IO.File]::ReadAllBytes($savedClient)
 $beforeLock=Get-SkydiveFixtureState -Tree
 $heldBackup=[IO.File]::OpenRead($savedClient)
 try{
  Assert-SkydiveRepairFailure 'second backup held open' $cleanup
 }finally{$heldBackup.Dispose()}
 if((Get-SkydiveFixtureState -Tree) -cne $beforeLock){throw 'Cleanup removed a first backup before securing the second'}
 [IO.File]::Move($complete,$finalizing)
 [IO.File]::Delete($savedClient)
 Assert-SkydiveHistoryPreserved 'non-prefix cleanup gap' $cleanup
 [IO.File]::WriteAllBytes($savedClient,$secondClient)
 [IO.File]::Delete($savedLayout)
 Assert-InspectionMarker 'finalizing.json'
 $cleanupTree=Get-SkydiveFixtureState -Tree
 Assert-SkydiveRepairResult @(& $repairScript @options) @()
 if((Get-SkydiveFixtureState -Tree) -cne $cleanupTree){throw 'Inspection resumed interrupted cleanup'}
 Assert-SkydiveHistoryPreserved 'repair during cleanup' {& $repairScript @options -Repair}
 Assert-SkydiveHistoryPreserved 'rollback during cleanup' {& $repairScript @options -Rollback}
 Assert-SkydiveHistoryPreserved 'resume without confirmation' {& $repairScript @options -Finalize}
 [IO.File]::WriteAllText($savedClient,'edited while stopped')
 Assert-SkydiveHistoryPreserved 'edited remaining backup' $cleanup
 [IO.File]::WriteAllBytes($savedClient,$secondClient)
 Assert-SkydiveFinalize $second
 'PASS interrupted cleanup rejects gaps, altered remaining backups and wrong direction, then resumes without rewriting installed files'
}finally{
 $env:TEMP,$env:TMP,$env:TMPDIR=$previousTemp,$previousTmp,$previousTmpDir
 $created=Get-Item -LiteralPath $work.FullName -Force
 if(!$created.PSIsContainer -or $created.Name -cne $name -or $created.Parent.FullName -cne $scratch.FullName -or
    ($created.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    ((Get-Item -LiteralPath $scratch.FullName -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    (Get-ChildItem -LiteralPath $created.FullName -Recurse -Force -Attributes ReparsePoint)){
  throw 'Unexpected temporary fixture path, refusing recursive cleanup'
 }
 Remove-Item -LiteralPath $created.FullName -Recurse -Force
}
