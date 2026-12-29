#Requires -Version 7.3
using namespace System.Formats.Tar
using namespace System.IO
using namespace System.IO.Compression
using namespace System.Text

$ErrorActionPreference='Stop'
. "$PSScriptRoot/../PlusArchive.ps1"
. "$PSScriptRoot/repair-fixture.ps1"

# Construct each variant in memory from inert fixture bytes. Only the compressed
# input crosses the path-based reader boundary. Never extract or load a member.
function Write-RepairArchiveVariant {
 param([string]$Target,[string]$Rename,[byte[]]$Replacement,
       [ValidateSet('version','padding','size')][string]$HeaderChange,
       [switch]$Duplicate,[switch]$Append,[switch]$Missing,[switch]$Link)
 if($Target -and $members -cnotcontains $Target){throw "Unknown fixture member $Target"}
 $buffer=[MemoryStream]::new()
 try{
  $gzip=[GZipStream]::new($buffer,[CompressionLevel]::Fastest,$true)
  try{
   $writer=[TarWriter]::new($gzip,[TarEntryFormat]::Ustar,$true)
   try{
    $names=$members
    if($Duplicate){$names=@($Target)+$members}
    if($Append){$names=$members+@($Target)}
    foreach($member in $names){
     $change=$member -ceq $Target
     if($change -and $Missing){continue}
     $name="package/$member"
     if($change -and $Rename){$name=$Rename}
     if($change -and $Link){
      $entry=[UstarTarEntry]::new([TarEntryType]::SymbolicLink,$name)
      $entry.LinkName='index.js'
      $writer.WriteEntry($entry)
      continue
     }
     $bytes=$original[$member]
     if($change -and $PSBoundParameters.ContainsKey('Replacement')){$bytes=$Replacement}
     $stream=[MemoryStream]::new($bytes,$false)
     try{
      $entry=[UstarTarEntry]::new([TarEntryType]::RegularFile,$name)
      $entry.ModificationTime=[DateTimeOffset]::UnixEpoch
      $entry.DataStream=$stream
      $writer.WriteEntry($entry)
     }finally{$stream.Dispose()}
    }
   }finally{$writer.Dispose()}
  }finally{$gzip.Dispose()}
  if($HeaderChange){
   # TarWriter always emits a canonical header. Change just the first
   # header of the small fixture and recompute both enclosing checksums.
   $buffer.Position=0
   $plain=[MemoryStream]::new()
   try{
    $reader=[GZipStream]::new($buffer,[CompressionMode]::Decompress,$true)
    try{$reader.CopyTo($plain)}finally{$reader.Dispose()}
    $tar=$plain.ToArray()
   }finally{$plain.Dispose()}
   switch($HeaderChange){
    'version' {$tar[264]=49}
    'padding' {$tar[511]=1}
    'size' {
     # The advertised body fits by itself but leaves no room for the
     # remaining seven headers and their data, or both end records.
     $octal=[Convert]::ToString(($tar.Length-1024),8).PadLeft(11,'0')
     [Encoding]::ASCII.GetBytes($octal).CopyTo($tar,124)
     $tar[135]=0
    }
   }
   $sum=0
   for($i=0;$i -lt 512;$i++){
    if($i -ge 148 -and $i -lt 156){$tar[$i]=32}
    $sum+=$tar[$i]
   }
   [Encoding]::ASCII.GetBytes([Convert]::ToString($sum,8).PadLeft(6,'0')).CopyTo($tar,148)
   $tar[154]=0
   $buffer.SetLength(0)
   $gzip=[GZipStream]::new($buffer,[CompressionLevel]::Fastest,$true)
   try{$gzip.Write($tar,0,$tar.Length)}finally{$gzip.Dispose()}
  }
  [File]::WriteAllBytes($variant,$buffer.ToArray())
 }finally{$buffer.Dispose()}
 return (Get-FileHash -LiteralPath $variant -Algorithm SHA512).Hash.ToLowerInvariant()
}

function Assert-RepairArchiveRejected([string]$Reason,[hashtable]$Change,[switch]$WrongHash,[string]$ExpectedError){
 $digest=Write-RepairArchiveVariant @Change
 if($WrongHash){$digest='0'*128}
 try{
  $null=Read-SkydivePlusArchive -Archive $variant -Sha512 $digest
 }catch{
  if($ExpectedError -and $_.Exception.Message -cne $ExpectedError){throw}
  "PASS rejected $Reason"
  return
 }
 throw "Accepted invalid repair archive ($Reason)"
}

function Assert-RepairArchiveBytes([string]$Path,[string]$Digest){
 $read=Read-SkydivePlusArchive -Archive $Path -Sha512 $Digest
 if($read.Version -cne $version -or $read.Files.Count -ne $members.Count){throw 'Wrong repair version or member count'}
 foreach($member in $members){
  $value=$read.Files[$member]
  if($value -isnot [byte[]] -or [Convert]::ToBase64String($value) -cne [Convert]::ToBase64String($original[$member])){
   throw "Changed repair member $member"
  }
 }
}

$scratch=Get-Item -LiteralPath "$PSScriptRoot/../../.scratch" -Force
if(!$scratch.PSIsContainer -or ($scratch.Attributes -band [FileAttributes]::ReparsePoint)){throw 'Expected ordinary project scratch directory'}
$leaf='repair-archive-'+[guid]::NewGuid().ToString('N')
$work=(New-Item -ItemType Directory -Path (Join-Path $scratch.FullName $leaf)).FullName
$priorTemp,$priorTmp,$priorDir=$env:TEMP,$env:TMP,$env:TMPDIR
try{
 $env:TEMP=$env:TMP=$env:TMPDIR=$scratch.FullName
 $version='0.8.35-rc.1'
 $fixture=New-SkydiveRepairFixture -Root $work -Version $version
 $variant=Join-Path $work 'variant.tgz'
 $members=@('index.js','client.js','cordis.patch.yml','Bar.xaml','Skydive.exe','voice-on-demand','README.md','package.json')
 $original=@{}
 foreach($member in $members){
  $original[$member]=[File]::ReadAllBytes((Join-Path $fixture.PluginRoot $member))
 }
 Assert-RepairArchiveBytes $fixture.Archive $fixture.Sha512
 Assert-RepairArchiveBytes $variant (Write-RepairArchiveVariant)
 'PASS original and in-memory rebuilt repair archives return the same eight byte arrays'
 Assert-RepairArchiveRejected 'wrong SHA512' @{} -WrongHash
 foreach($field in 'version','padding'){
  Assert-RepairArchiveRejected "noncanonical USTAR $field" @{HeaderChange=$field} -ExpectedError 'Expected a plain USTAR file without links or path prefixes'
 }
 Assert-RepairArchiveRejected 'body consumes reserved tar blocks' @{HeaderChange='size'} -ExpectedError 'Truncated Plus archive'
 Assert-RepairArchiveRejected 'unrecognized RC without payload declaration' @{Target='index.js';Replacement=[Encoding]::UTF8.GetBytes('/* /dsh-skydive-plus.json */')}
 Assert-RepairArchiveRejected 'duplicate entry' @{Target='index.js';Duplicate=$true}
 Assert-RepairArchiveRejected 'entry after required members' @{Target='README.md';Append=$true}
 Assert-RepairArchiveRejected 'missing member' @{Target='Bar.xaml';Missing=$true}
 Assert-RepairArchiveRejected 'empty member' @{Target='README.md';Replacement=[byte[]]::new(0)}
 Assert-RepairArchiveRejected 'symbolic link' @{Target='README.md';Link=$true}
 foreach($name in 'package/../README.md','package/sub/README.md','README.md','package/readme.md'){
  Assert-RepairArchiveRejected "wrong path $name" @{Target='README.md';Rename=$name}
 }
 Assert-RepairArchiveRejected 'oversized document' @{Target='README.md';Replacement=[byte[]]::new(1MB+1)}
 Assert-RepairArchiveRejected 'oversized executable' @{Target='Skydive.exe';Replacement=[byte[]]::new(8MB+1)}
 Assert-RepairArchiveRejected 'oversized voice marker' @{Target='voice-on-demand';Replacement=[Encoding]::UTF8.GetBytes('Vosk 0.3.45 / cn-0.22'.PadRight(129))}
 Assert-RepairArchiveRejected 'unknown voice marker' @{Target='voice-on-demand';Replacement=[Encoding]::UTF8.GetBytes('unknown')}
 Assert-RepairArchiveRejected 'wrong plugin declaration' @{Target='cordis.patch.yml';Replacement=[Encoding]::UTF8.GetBytes('- id: other')}
 Assert-RepairArchiveRejected 'wrong client route' @{Target='client.js';Replacement=[Encoding]::UTF8.GetBytes('/other.json')}
 foreach($item in 'client.js','cordis.patch.yml','Bar.xaml','Skydive.exe'){
  $changed=[byte[]]($original[$item]+[byte]32)
  Assert-RepairArchiveRejected "payload digest mismatch $item" @{Target=$item;Replacement=$changed}
 }
 $source=[Encoding]::UTF8.GetString($original['index.js'])
 $line=($source -split "`n")[1]
 $legacy=$line.Substring('const windowsPayload='.Length) | ConvertFrom-Json -AsHashtable
 # The fixture reproduces the previous five-file layout. Add the
 # installed manifest binding without changing the source archive.
 $manifestHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($original['package.json'])).ToLowerInvariant()
 $legacy['package.json']=[ordered]@{size=$original['package.json'].Length;sha256=$manifestHash}
 $boundLine='const windowsPayload='+($legacy|ConvertTo-Json -Depth 4 -Compress)
 $boundIndex=$source.Replace($line,$boundLine)
 $boundDigest=Write-RepairArchiveVariant -Target 'index.js' -Replacement ([Encoding]::UTF8.GetBytes($boundIndex))
 $bound=Read-SkydivePlusArchive -Archive $variant -Sha512 $boundDigest
 if($bound.Version -cne $version -or $bound.Files.Count -ne 8){throw 'Wrong manifest-bound archive'}
 'PASS Windows Plus six-file payload including package.json'
 $mismatch=$boundIndex.Replace($manifestHash,('0'*64))
 Assert-RepairArchiveRejected 'mismatched installed manifest binding' @{Target='index.js';Replacement=[Encoding]::UTF8.GetBytes($mismatch)} -ExpectedError 'Windows payload mismatch for package.json'
 $legacy.Remove('package.json')
 $legacy.Remove('client.js')
 $legacy.Remove('cordis.patch.yml')
 $oldLine='const windowsPayload='+($legacy|ConvertTo-Json -Depth 4 -Compress)
 $oldDigest=Write-RepairArchiveVariant -Target 'index.js' -Replacement ([Encoding]::UTF8.GetBytes($source.Replace($line,$oldLine)))
 $older=Read-SkydivePlusArchive -Archive $variant -Sha512 $oldDigest
 if($older.Version -cne $version -or $older.Files.Count -ne 8){throw 'Unexpected prior RC archive'}
 'PASS earlier RC three-file payload declaration'
 $json=[Encoding]::UTF8.GetString($original['package.json'])
 $atLimit=[Encoding]::UTF8.GetBytes($json.PadRight(64KB))
 $limitDigest=Write-RepairArchiveVariant -Target 'package.json' -Replacement $atLimit
 $limitRead=Read-SkydivePlusArchive -Archive $variant -Sha512 $limitDigest
 if($limitRead.Version -cne $version -or $limitRead.Files['package.json'].Length -ne 64KB){
  throw 'Failed to preserve allowed manifest size'
 }
 'PASS exact 64 KiB package manifest retained'
 Assert-RepairArchiveRejected 'oversized manifest' @{Target='package.json';Replacement=[Encoding]::UTF8.GetBytes($json.PadRight(64KB+1))}
 Assert-RepairArchiveRejected 'malformed manifest' @{Target='package.json';Replacement=[Encoding]::UTF8.GetBytes('{')}
 $duplicate='{"name":"other",'+$json.TrimStart().Substring(1)
 Assert-RepairArchiveRejected 'duplicate manifest property' @{Target='package.json';Replacement=[Encoding]::UTF8.GetBytes($duplicate)}
 $duplicate='{"contributors":[[{"name":"a","n\u0061me":"b"}]],'+$json.TrimStart().Substring(1)
 Assert-RepairArchiveRejected 'escaped duplicate inside nested arrays' @{Target='package.json';Replacement=[Encoding]::UTF8.GetBytes($duplicate)} -ExpectedError 'Duplicate Plus manifest property'
 $distinct='{"contributors":[{"name":"a"},{"name":"b"}],'+$json.TrimStart().Substring(1)
 $bytes=[Encoding]::UTF8.GetBytes($distinct)
 $distinctDigest=Write-RepairArchiveVariant -Target 'package.json' -Replacement $bytes
 $result=Read-SkydivePlusArchive -Archive $variant -Sha512 $distinctDigest
 if([Convert]::ToBase64String($result.Files['package.json']) -cne [Convert]::ToBase64String($bytes)){
  throw 'Separate objects with matching field names lost manifest bytes'
 }
 'PASS same property in separate metadata objects retained'
 foreach($field in 'name','version','cpu','os','scripts','exports','patch','files'){
  $pkg=ConvertFrom-Json -InputObject $json -AsHashtable
  switch($field){
   'name'    {$pkg.name='other'}
   'version' {$pkg.version='../other'}
   'cpu'     {$pkg.cpu=@('arm64')}
   'os'      {$pkg.os=@('linux')}
   'scripts' {$pkg['scripts']=@{}}
   'exports' {$pkg.exports['./client']='./index.js'}
   'patch'   {$pkg.dsh.bundle.patch='./other.yml'}
   'files'   {$pkg.files=@('index.js')}
  }
  $bad=ConvertTo-Json -InputObject $pkg -Compress -Depth 16
  Assert-RepairArchiveRejected "invalid manifest $field" @{Target='package.json';Replacement=[Encoding]::UTF8.GetBytes($bad)}
 }
 Assert-RepairArchiveBytes $variant (Write-RepairArchiveVariant)
 if((Get-ChildItem -LiteralPath $work -Force).Count -ne 3 -or
    (Get-ChildItem -LiteralPath $fixture.PluginRoot -Force).Count -ne $members.Count){
  throw 'Unexpected extracted repair members'
 }
 'PASS clean repair read after rejection sequence'
}finally{
 $env:TEMP,$env:TMP,$env:TMPDIR=$priorTemp,$priorTmp,$priorDir
 $created=Get-Item -LiteralPath $work -Force
 if($created.Name -cne $leaf -or $created.Parent.FullName -cne $scratch.FullName -or
    ($created.Attributes -band [FileAttributes]::ReparsePoint) -or
    ((Get-Item -LiteralPath $scratch.FullName -Force).Attributes -band [FileAttributes]::ReparsePoint)){
  throw 'Unexpected repair fixture path, cleanup skipped'
 }
 if(Get-ChildItem -LiteralPath $created.FullName -Recurse -Force -Attributes ReparsePoint){
  throw 'Unexpected repair fixture link, cleanup skipped'
 }
 Remove-Item -LiteralPath $created.FullName -Recurse -Force
}
