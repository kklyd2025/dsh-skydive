#Requires -Version 7.3
# Offline, same-version repair only. Never import the package or infer the
# installation from the current user's DSH profile. Close DSH before writing.
# Once rollback is no longer needed, -Finalize -ConfirmFinalize discards
# only the verified backups for this archive. Repeat both flags to resume.
[CmdletBinding(DefaultParameterSetName='Inspect')]
param(
 [Parameter(Mandatory)][string]$PluginRoot,
 [Parameter(Mandatory)][string]$Archive,
 [Parameter(Mandatory)][string]$Sha512,
 [Parameter(ParameterSetName='Repair')][switch]$Repair,
 [Parameter(ParameterSetName='Rollback')][switch]$Rollback,
 [Parameter(ParameterSetName='Finalize')][switch]$Finalize,
 [Parameter(ParameterSetName='Finalize')][switch]$ConfirmFinalize
)
$ErrorActionPreference='Stop'
if(!$IsWindows){throw 'Windows only'}
if($PSCmdlet.ParameterSetName -eq 'Finalize' -and (!$Finalize -or !$ConfirmFinalize)){
 throw 'Discarding rollback backups requires both -Finalize and -ConfirmFinalize.'
}
. "$PSScriptRoot/PlusArchive.ps1"
$package=Read-SkydivePlusArchive -Archive $Archive -Sha512 $Sha512
$root=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PluginRoot)
if($PluginRoot -notmatch '\A[A-Za-z]:[\\/][^:]+\z' -or $root -notmatch '\A[A-Za-z]:\\[^:]+\z' -or
   [IO.DriveInfo]::new([IO.Path]::GetPathRoot($root)).DriveType -ne [IO.DriveType]::Fixed){
 throw 'Specify a local plugin directory'
}
$root=[IO.Path]::TrimEndingDirectorySeparator($root)
$state=Join-Path $root ('.skydive-repair-'+$Sha512.Substring(0,16).ToLowerInvariant())
$journal=Join-Path $state 'journal.json'
$done=Join-Path $state 'complete.json'
$undo=Join-Path $state 'rollback.json'
$finalizing=Join-Path $state 'finalizing.json'
$names=@('voice-on-demand','Bar.xaml','Skydive.exe','client.js','cordis.patch.yml','README.md','package.json','index.js')
$utf8=[Text.UTF8Encoding]::new($false,$true)
function Assert-RepairDirectory([string]$Path){
 for($dir=[IO.DirectoryInfo]::new($Path);$null -ne $dir;$dir=$dir.Parent){
  if(!$dir.Exists -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Missing or linked repair directory'}
 }
}
function Get-RepairDigest([string]$Path){
 $entry=Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
 if(!$entry){
  if([IO.Path]::Exists($Path)){throw "Inaccessible file $Path"}
  return '-'
 }
 if($entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    $entry.Length -gt 32MB){throw "Unexpected file $Path"}
 (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}
function Assert-RepairSpace([long]$Required){
 # A lower bound only. Allocation overhead and competing writers can still
 # exhaust space, so no live file is replaced until staging has succeeded.
 if([IO.DriveInfo]::new([IO.Path]::GetPathRoot($root)).AvailableFreeSpace -lt $Required){
  throw "Insufficient space for repair files (at least $Required bytes required)"
 }
}
function Write-RepairBytes([string]$Path,[byte[]]$Bytes){
 Assert-RepairDirectory $state
 # A power loss must not leave a truncated journal or numbered stage file.
 $part=Join-Path $root ('.skydive-stage-'+[guid]::NewGuid().ToString('N')+'.part')
 $stream=[IO.File]::Open($part,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Delete)
 try{
  $stream.Write($Bytes)
  $stream.Flush($true)
  [IO.File]::Move($part,$Path)
 }catch{
  [IO.File]::Delete($part)
  throw
 }finally{$stream.Dispose()}
}
# This is a read-only marker inventory, not permission to resume. Every
# modifying command still verifies its journal, archive and member bytes.
function Get-RepairMarker {
 if([IO.Path]::Exists((Join-Path $root '.skydive-repair.lock'))){return 'Locked'}
 if(![IO.Path]::Exists($state)){return 'None'}
 Assert-RepairDirectory $state
 $markers=@()
 $any=$false
 foreach($entry in [IO.Directory]::EnumerateFileSystemEntries($state)){
  $any=$true
  if($entry -cin @($journal,$done,$undo,$finalizing)){
   if(([IO.File]::GetAttributes($entry) -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Directory))){return 'Unknown'}
   $markers+=[IO.Path]::GetFileName($entry)
  }
 }
 if($markers.Count -gt 1){return 'Ambiguous'}
 if($markers.Count -eq 1){return $markers[0]}
 if($any){return 'Unknown'}
 return 'None'
}
function Get-RepairReport([string]$Mode,[string[]]$Changed){
 [pscustomobject]@{Mode=$Mode;Version=$package.Version;Changed=[string[]]@($Changed);State=$state}
}
function Get-RepairPaths([string]$Name){
 if($Name -cnotin $names){throw 'Unexpected repair member'}
 if($Name.StartsWith('locale/')){Assert-RepairDirectory (Join-Path $root 'locale')}
 $number=[Array]::IndexOf($names,$Name)
 [pscustomobject]@{Live=Join-Path $root $Name;Old=Join-Path $state "$number.old";New=Join-Path $state "$number.new"}
}
function Test-RepairStep([string]$Name){
 $paths=Get-RepairPaths $Name
 $live=Get-RepairDigest $paths.Live
 $saved=Get-RepairDigest $paths.Old
 $staged=Get-RepairDigest $paths.New
 if($live -ceq $wanted[$Name] -and $saved -ceq $before[$Name] -and $staged -ceq '-'){return $true}
 if($live -ceq $before[$Name] -and $saved -ceq '-' -and $staged -cin '-',$wanted[$Name]){return $false}
 throw "Repair state changed for $Name. Preserve the files and check the installation."
}
function Invoke-RepairStep([string]$Name,[bool]$Reverse){
 Assert-RepairDirectory $state
 if((Test-RepairStep $Name) -ne $Reverse){return}
 $paths=Get-RepairPaths $Name
 if($Reverse){
  if($before[$Name] -ceq '-'){[IO.File]::Move($paths.Live,$paths.New)}
  else{[IO.File]::Replace($paths.Old,$paths.Live,$paths.New)}
 }elseif($before[$Name] -ceq '-'){[IO.File]::Move($paths.New,$paths.Live)}
 else{[IO.File]::Replace($paths.New,$paths.Live,$paths.Old)}
 if((Test-RepairStep $Name) -eq $Reverse){throw "Could not verify $Name"}
}
function Assert-FinalizeContents([string]$Marker,[string[]]$Remaining){
 Assert-RepairDirectory $state
 $expected=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
 [void]$expected.Add([IO.Path]::GetFileName($Marker))
 foreach($name in $Remaining){
  [void]$expected.Add([IO.Path]::GetFileName((Get-RepairPaths $name).Old))
 }
 foreach($path in [IO.Directory]::EnumerateFileSystemEntries($state)){
  if(!$expected.Remove([IO.Path]::GetFileName($path))){throw 'Unexpected recovery content. Preserve the recovery directory.'}
 }
 if($expected.Count){throw 'Incomplete recovery directory'}
}
function Initialize-RepairHandles {
 if('Skydive.RepairBackup' -as [type]){return}
 # Probe replacement rights on live files too. Never close a checked
 # backup, then delete whatever happens to be at the same path.
 Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace Skydive {
 public static class RepairBackup {
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
  static extern SafeFileHandle CreateFile(string path,uint access,int share,IntPtr security,int mode,int flags,IntPtr template);
  [DllImport("kernel32.dll", SetLastError=true)]
  static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,[Out] byte[] data,int length);
  [DllImport("kernel32.dll", SetLastError=true)]
  static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref int value,int length);
  public static void Verify(SafeFileHandle handle) {
   var data=new byte[1024];
   // FileAttributeTagInfo and FileStreamInfo. Refuse links and extra streams.
   if(!GetFileInformationByHandleEx(handle,9,data,8) || (BitConverter.ToInt32(data,0)&0x411)!=0 ||
      !GetFileInformationByHandleEx(handle,7,data,data.Length) || BitConverter.ToInt32(data,0)!=0 ||
      BitConverter.ToInt32(data,4)!=14 || System.Text.Encoding.Unicode.GetString(data,24,14)!="::$DATA")
    throw new IOException("Recovery file attributes or streams cannot be preserved.");
  }
  public static FileStream Open(string path) {
   var handle=CreateFile(path,0x80010000u,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
   try {
    if(handle.IsInvalid)throw new IOException("Cannot lock recovery file.");
    Verify(handle);
    return new FileStream(handle,FileAccess.Read);
   }catch{handle.Dispose();throw;}
  }
  public static void Remove(FileStream stream) {
   int remove=1;
   Verify(stream.SafeFileHandle);
   if(!SetFileInformationByHandle(stream.SafeFileHandle,4,ref remove,4))
    throw new IOException("Cannot remove verified recovery file.");
   stream.Dispose();
  }
 }
}
'@
}
function Assert-RepairSource([string]$Path,[string]$Digest){
 # Hashing alone accepts readers which prevent Replace. Probe delete
 # access without deleting, and bind the checked handle to the old bytes.
 try{$probe=Open-RepairMember $Path $Digest None}
 catch{throw "Cannot replace $Path. Check file use, permissions and content. $($_.Exception.GetBaseException().Message)"}
 $probe.Dispose()
}
function Open-RepairMember([string]$Path,[string]$Digest,[IO.FileShare]$Share){
 $item=Get-Item -LiteralPath $Path -Force
 if($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    ($Share -eq [IO.FileShare]::None -and ($item.Attributes -band [IO.FileAttributes]::ReadOnly))){
  throw "Unexpected recovery member $Path"
 }
 $handle=if($Share -eq [IO.FileShare]::None){[Skydive.RepairBackup]::Open($Path)}
         else{[IO.File]::Open($Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,$Share)}
 try{
  if($handle.Length -gt 32MB -or [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($handle)) -cne $Digest){
   throw "Recovery member changed: $Path"
  }
  return $handle
 }catch{$handle.Dispose();throw}
}
# Check the complete transaction before renaming a marker or changing any
# live file. Only members of this exact repair may exist in its directory.
function Assert-RecoveryLayout([string]$Marker,[string]$Digest,[string[]]$Changed,[switch]$DiscardStages){
 Assert-RepairDirectory $state
 Initialize-RepairHandles
 $expected=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
 $expected.Add($Marker,$Digest)
 foreach($name in $Changed){
  $paths=Get-RepairPaths $name
  $applied=Test-RepairStep $name
  if($Marker -eq $done -and !$applied){throw 'Installed files changed since repair'}
  if($applied){
   if($DiscardStages){throw 'Rollback is incomplete'}
   if($Rollback){
    # A read-only lock on a later live file must not leave earlier files
    # reversed. Probe only the members we actually need to move.
    $probe=Open-RepairMember $paths.Live $wanted[$name] None
    $probe.Dispose()
   }
   if($before[$name] -cne '-'){$expected.Add($paths.Old,$before[$name])}
  }else{
   if(!$Rollback -and $before[$name] -cne '-'){Assert-RepairSource $paths.Live $before[$name]}
   if([IO.File]::Exists($paths.New)){$expected.Add($paths.New,$wanted[$name])}
  }
 }
 $handles=[Collections.Generic.Dictionary[string,IO.FileStream]]::new([StringComparer]::Ordinal)
 try{
  foreach($file in [IO.Directory]::EnumerateFileSystemEntries($state)){
   if(!$expected.ContainsKey($file)){throw 'Unexpected recovery content. Preserve the recovery directory.'}
   $handles.Add($file,(Open-RepairMember $file $expected[$file] None))
  }
  if($handles.Count -ne $expected.Count){throw 'Incomplete recovery directory'}
  if($DiscardStages){
   # Delete by verified handle, never by a path that may have changed.
   # If cleanup stops, keep rollback.json so a retry can finish the rest.
   foreach($file in $handles.Keys){
    if($file -cne $Marker){[Skydive.RepairBackup]::Remove($handles[$file])}
   }
   Assert-FinalizeContents $Marker @()
   [Skydive.RepairBackup]::Remove($handles[$Marker])
  }
 }finally{foreach($handle in $handles.Values){$handle.Dispose()}}
}
function Complete-Repair([string]$Marker,[string]$Digest,[string[]]$Changed){
 if($Marker -ne $done -and $Marker -ne $finalizing){throw 'Only a completed repair can be finalized.'}
 $remaining=[Collections.Generic.List[string]]::new()
 foreach($name in $Changed){
  if($before[$name] -ceq '-'){continue}
  $path=(Get-RepairPaths $name).Old
  if([IO.File]::Exists($path)){$remaining.Add($name)}
  elseif($Marker -ne $finalizing -or $remaining.Count){
   throw 'Missing rollback backup outside the finalized prefix'
  }
 }
 Assert-FinalizeContents $Marker $remaining.ToArray()
 Initialize-RepairHandles
 $held=[Collections.Generic.List[IO.FileStream]]::new()
 $backups=@{}
 try{
  # Hold all eight verified live files against writes or replacement. Open
  # every remaining backup exclusively before touching the first one.
  foreach($name in $names){
   $held.Add((Open-RepairMember (Join-Path $root $name) $wanted[$name] Read))
  }
  foreach($name in $remaining){
   $backups[$name]=Open-RepairMember (Get-RepairPaths $name).Old $before[$name] None
   $held.Add($backups[$name])
  }
  $journalHandle=Open-RepairMember $Marker $Digest None
  $held.Add($journalHandle)
  Assert-FinalizeContents $Marker $remaining.ToArray()
  if($Marker -eq $done){
   # The atomic rename is the irrevocable boundary. A restart must see
   # explicit confirmation again, never resume from Repair or Rollback.
   $journalHandle.Dispose()
   [IO.File]::Move($done,$finalizing)
   $journalHandle=Open-RepairMember $finalizing $Digest None
   $held.Add($journalHandle)
  }
  while($remaining.Count){
   Assert-FinalizeContents $finalizing $remaining.ToArray()
   $name=$remaining[0]
   [Skydive.RepairBackup]::Remove($backups[$name])
   $remaining.RemoveAt(0)
  }
  Assert-FinalizeContents $finalizing $remaining.ToArray()
  [Skydive.RepairBackup]::Remove($journalHandle)
  [IO.Directory]::Delete($state,$false)
 }finally{foreach($handle in $held){$handle.Dispose()}}
}
Assert-RepairDirectory $root
if((Get-RepairDigest (Join-Path $root 'speech-root.txt')) -ne '-'){throw 'Legacy speech path present. Check the selected directory.'}
$lock=$null
try{
 if($Repair -or $Rollback -or $Finalize){
  $lock=[IO.FileStream]::new((Join-Path $root '.skydive-repair.lock'),[IO.FileMode]::CreateNew,
   [IO.FileAccess]::ReadWrite,[IO.FileShare]::None,1,[IO.FileOptions]::DeleteOnClose)
 }
 $wanted=@{};$observed=@{}
 foreach($name in $names){
  $wanted[$name]=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($package.Files[$name]))
  $observed[$name]=Get-RepairDigest (Join-Path $root $name)
 }
 # Never turn a repair into an upgrade, downgrade or first installation.
 $manifest=Join-Path $root 'package.json'
 if($observed['package.json'] -eq '-' -or [IO.FileInfo]::new($manifest).Length -gt 128KB){
  throw 'An installed Plus manifest is required'
 }
 # Use the same duplicate-field and script rules for the installed
 # manifest as for the archive. Never infer identity from the last key.
 $manifestBytes=[IO.File]::ReadAllBytes($manifest)
 if($manifestBytes.Length -gt 128KB -or
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($manifestBytes)) -cne $observed['package.json']){
  throw 'Installed manifest changed during inspection'
 }
 $manifestOptions=[System.Text.Json.JsonDocumentOptions]::new()
 $manifestOptions.MaxDepth=16
 $installed=[System.Text.Json.JsonDocument]::Parse($utf8.GetString($manifestBytes).TrimStart([char]0xFEFF),$manifestOptions)
 try{
  $pkg=$installed.RootElement
  Assert-SkydivePlusFields $pkg
  if(!'dsh-skydive-plus'.Equals($pkg.GetProperty('name').GetString()) -or
     !$package.Version.Equals($pkg.GetProperty('version').GetString())){throw 'Installed package or version mismatch'}
 }finally{$installed.Dispose()}
 # Validate package identity before requiring resources introduced by later versions.
 $missingLocale=$false
 if($package.Files.ContainsKey('icon.png')){
  $localeDir=Join-Path $root 'locale'
  $missingLocale=![IO.Path]::Exists($localeDir)
  if(!$missingLocale){Assert-RepairDirectory $localeDir}
  foreach($name in 'icon.png','locale/en.json','locale/zh.json'){
   $names+=$name
   $wanted[$name]=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($package.Files[$name]))
   $observed[$name]=Get-RepairDigest (Join-Path $root $name)
  }
 }
 $diff=@($names | Where-Object {$observed[$_] -cne $wanted[$_]})
 if(!$Repair -and !$Rollback -and !$Finalize){
  $report=Get-RepairReport 'Inspect' $diff
  $report | Add-Member -NotePropertyName RecoveryMarker -NotePropertyValue (Get-RepairMarker)
  return $report
 }
 if([IO.Path]::Exists($state)){Assert-RepairDirectory $state}
 $records=@($journal,$done,$undo,$finalizing | Where-Object {(Get-RepairDigest $_) -ne '-'})
 if($records.Count -gt 1){throw 'Ambiguous repair journal'}
 if($records -contains $finalizing -and !$Finalize){
  throw 'Finalization interrupted. Resume explicitly with -Finalize -ConfirmFinalize.'
 }
 if(!$records.Count -and [IO.Directory]::Exists($state) -and [IO.Directory]::GetFileSystemEntries($state).Length){
  throw 'Unexpected existing recovery files'
 }
 if($missingLocale -and ($records.Count -or !$Repair)){
  throw 'Missing locale directory during recovery. Preserve the repair state.'
 }
 if($Repair -and $diff.Count -eq 0 -and !$records.Count){
  return Get-RepairReport 'Repair' @()
 }
 if(!$records.Count){
  if($Finalize){throw 'No completed repair to finalize'}
  if($Rollback){throw 'No repair to reverse'}
  $before=@{}
  $required=0L
  foreach($name in $diff){
   $before[$name]=$observed[$name]
   $required+=$package.Files[$name].LongLength
  }
  $json=@{archive=$Sha512;version=$package.Version;before=$before}|ConvertTo-Json -Compress
  $recordBytes=$utf8.GetBytes($json)
  Assert-RepairSpace ($required+$recordBytes.LongLength)
  Initialize-RepairHandles
  foreach($name in $diff){
   if($before[$name] -cne '-'){Assert-RepairSource (Join-Path $root $name) $before[$name]}
  }
  if($missingLocale){
   # This is the only nested package directory. Restore it only for a
   # fresh repair of a verified same-version manifest, never for inspection.
   [void](New-Item -ItemType Directory -Path $localeDir -ErrorAction Stop)
   Assert-RepairDirectory $localeDir
  }
  [void][IO.Directory]::CreateDirectory($state)
  Assert-RepairDirectory $state
  if([IO.Directory]::GetFileSystemEntries($state).Length){throw 'Unexpected existing recovery files'}
  Write-RepairBytes $journal $recordBytes
  $record=$journal
  $recordDigest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($recordBytes))
 }else{
  $record=$records[0]
  if([IO.FileInfo]::new($record).Length -gt 8192){throw 'Invalid repair journal'}
  $recordBytes=[IO.File]::ReadAllBytes($record)
  $recordText=$utf8.GetString($recordBytes).TrimStart([char]0xFEFF)
  $details=$recordText|ConvertFrom-Json -AsHashtable
  $before=$details.before
  if($details -isnot [Collections.IDictionary] -or $details.archive -isnot [string] -or
     $details.version -isnot [string] -or $details.archive -ine $Sha512 -or $details.version -cne $package.Version -or
     $before -isnot [Collections.IDictionary] -or !$before.Count){throw 'Invalid repair journal'}
  foreach($key in $before.Keys){
   if($key -cnotin $names -or $before[$key] -isnot [string] -or
      $before[$key] -cnotmatch '\A(?:-|[0-9A-F]{64})\z' -or $before[$key] -ceq $wanted[$key]){
    throw 'Invalid recovery member'
   }
  }
 }
 $changes=@($names | Where-Object {$before.Contains($_)})
 if($records.Count){
  if($details.Count -ne 3 -or $changes.Count -ne $before.Count){throw 'Unexpected recovery journal contents'}
  # ConvertFrom-Json collapses repeated keys. Validate the original object
  # and bind the locked marker to precisely the bytes we just parsed.
  $document=[System.Text.Json.JsonDocument]::Parse($recordText,[System.Text.Json.JsonDocumentOptions]::new())
  try{
   $fields=$document.RootElement
   $fieldCount=0
   foreach($field in $fields.EnumerateObject()){$fieldCount++}
   $memberCount=0
   foreach($member in $fields.GetProperty('before').EnumerateObject()){$memberCount++}
   if($fieldCount -ne 3 -or $memberCount -ne $changes.Count -or
      !$fields.GetProperty('archive').GetString().Equals($Sha512,[StringComparison]::OrdinalIgnoreCase) -or
      !$fields.GetProperty('version').GetString().Equals($package.Version)){
    throw 'Invalid or repeated recovery journal fields'
   }
  }finally{$document.Dispose()}
  $recordDigest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($recordBytes))
 }
 if($Finalize){
  if($diff.Count){throw 'All installed package files must match the verified archive before finalization.'}
  Complete-Repair $record $recordDigest $changes
  return Get-RepairReport 'Finalize' $changes
 }
 foreach($name in $names){
  if(!$before.Contains($name) -and $observed[$name] -cne $wanted[$name]){throw "Unrelated member changed: $name"}
 }
 Assert-RecoveryLayout $record $recordDigest $changes
 if($Repair -and $record -eq $done){return Get-RepairReport 'Repair' @()}
 if($record -eq $undo -and !$Rollback){throw 'Rollback interrupted. Resume explicitly with -Rollback.'}
 if($Rollback){
  if($record -ne $undo){[IO.File]::Move($record,$undo)}
  [Array]::Reverse($changes)
  foreach($name in $changes){Invoke-RepairStep $name $true}
  Assert-RecoveryLayout $undo $recordDigest $changes -DiscardStages
  [IO.Directory]::Delete($state,$false)
  return Get-RepairReport 'Rollback' $changes
 }
 # Stage every required byte before the first replacement. Existing files
 # become backups on the same volume, without a second full-package copy.
 $required=0L
 foreach($name in $changes){
  if(!(Test-RepairStep $name) -and (Get-RepairDigest (Get-RepairPaths $name).New) -ceq '-'){
   $required+=$package.Files[$name].LongLength
  }
 }
 Assert-RepairSpace $required
 foreach($name in $changes){
  $paths=Get-RepairPaths $name
  if(!(Test-RepairStep $name) -and (Get-RepairDigest $paths.New) -ceq '-'){
   Write-RepairBytes $paths.New $package.Files[$name]
   if((Get-RepairDigest $paths.New) -cne $wanted[$name]){throw "Staged content differs for $name"}
  }
 }
 Assert-RecoveryLayout $record $recordDigest $changes
 try{
  foreach($name in $changes){Invoke-RepairStep $name $false}
  foreach($name in $names){
   if((Get-RepairDigest (Join-Path $root $name)) -cne $wanted[$name]){throw "Installation changed for $name"}
  }
  [IO.File]::Move($journal,$done)
 }catch{
  $failure=$_
  [Array]::Reverse($changes)
  foreach($name in $changes){try{Invoke-RepairStep $name $true}catch{Write-Warning "Check recovery files for $name"}}
  throw $failure
 }
 Get-RepairReport 'Repair' $changes
}finally{if($lock){$lock.Dispose()}}
