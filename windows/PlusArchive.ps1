#Requires -Version 7.3

function Assert-SkydivePlusFields([System.Text.Json.JsonElement]$Object){
 # JSON may contain object-valued metadata inside arrays. Property names
 # are compared after unescaping, with a separate set for each object.
 if($Object.ValueKind -eq 'Array'){
  foreach($child in $Object.EnumerateArray()){
   if($child.ValueKind -eq 'Object' -or $child.ValueKind -eq 'Array'){Assert-SkydivePlusFields $child}
  }
  return
 }
 $keys=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
 foreach($property in $Object.EnumerateObject()){
  if(!$keys.Add($property.Name)){throw 'Duplicate Plus manifest property'}
  if($property.Value.ValueKind -eq 'Object' -or $property.Value.ValueKind -eq 'Array'){Assert-SkydivePlusFields $property.Value}
 }
 if($keys.Contains('scripts')){throw 'Plus repair does not accept package scripts'}
}

function Read-SkydivePlusArchive {
 [CmdletBinding()]
 param(
  [Parameter(Mandatory)][string]$Archive,
  [Parameter(Mandatory)][string]$Sha512
 )
 $ErrorActionPreference='Stop'
 if($Sha512 -cnotmatch '\A[0-9A-Fa-f]{128}\z'){throw 'Expected an external SHA512 hex digest'}
 if($Archive -match '^[\\/]{2}' -or $Archive -notmatch '\.tgz\z'){throw 'Expected a local .tgz file'}
 $path=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Archive)
 if($IsWindows -and ($path -notmatch '\A[A-Za-z]:\\[^:]+\z' -or
    [IO.DriveInfo]::new([IO.Path]::GetPathRoot($path)).DriveType -eq [IO.DriveType]::Network)){
  throw 'Expected a local Plus archive'
 }
 $item=[IO.FileInfo]::new($path)
 if(!$item.Exists -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){
  throw 'Missing or linked Plus archive'
 }
 for($dir=$item.Directory;$null -ne $dir;$dir=$dir.Parent){
  if($dir.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked archive directory'}
 }

 # npm pack emits short USTAR names. Check the raw 512-byte headers before
 # allocating a body so even extension records cannot request extra memory.
 function Read-PlusOctal([byte[]]$Block,[int]$Offset,[int]$Width){
  $field=[Text.Encoding]::ASCII.GetString($Block,$Offset,$Width)
  if($field -cnotmatch '\A *([0-7]+)[ \x00]*\z'){throw 'Invalid tar numeric field'}
  [Convert]::ToInt64($Matches[1],8)
 }
 $expected=@('index.js','client.js','cordis.patch.yml','Bar.xaml','Skydive.exe','voice-on-demand')
 $pending=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
 foreach($file in $expected+@('package.json','README.md')){$pending.Add("package/$file",$file)}
 $files=@{}
 $utf8=[Text.UTF8Encoding]::new($false,$true)
 $stream=[IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
 try{
  if($stream.Length -lt 18 -or $stream.Length -gt 16MB){throw 'Unexpected Plus archive size'}
  $actual=[Convert]::ToHexString([Security.Cryptography.SHA512]::HashData($stream))
  if($actual -ine $Sha512){throw 'Plus archive SHA512 mismatch'}
  $stream.Position=$stream.Length-4
  $trailer=[byte[]]::new(4)
  $stream.ReadExactly($trailer,0,4)
  $size=[BitConverter]::ToUInt32($trailer,0)
  if($size -gt 16MB){throw 'Oversized Plus archive payload'}
  # Every required file needs one header and at least one data block.
  # Account for the two end records before allocating even the first body.
  if($size%512 -or $size -lt 1024*($pending.Count+1)){throw 'Invalid Plus archive block count'}
  $stream.Position=0
  $gzip=[IO.Compression.GZipStream]::new($stream,[IO.Compression.CompressionMode]::Decompress,$true)
  try{
   $block=[byte[]]::new(512)
   $used=0
   $branding=@('icon.png','locale/en.json','locale/zh.json')
   $branded=$false
   while($pending.Count -or !$branded){
    $gzip.ReadExactly($block,0,512)
    if(!$pending.Count -and $block[0] -eq 0){
     if($utf8.GetString($block) -match '[^\x00]'){throw 'Invalid tar end record'}
     break
    }
    $used+=512
    if($block[156] -ne 48 -or $utf8.GetString($block,257,8) -cnotmatch '\Austar\x00[0]{2}\z' -or
       $utf8.GetString($block,157,100) -match '[^\x00]' -or $utf8.GetString($block,345,167) -match '[^\x00]'){
     throw 'Expected a plain USTAR file without links or path prefixes'
    }
    $sum=8*32
    for($i=0;$i -lt 512;$i++){if($i -lt 148 -or $i -ge 156){$sum+=$block[$i]}}
    if((Read-PlusOctal $block 148 8) -ne $sum){throw 'Invalid tar header checksum'}
    $name=$utf8.GetString($block,0,100).TrimEnd([char]0)
    if(!$branded -and $name -cin @($branding|ForEach-Object {"package/$_"})){
     $branded=$true
     $expected+=$branding
     foreach($asset in $branding){$pending.Add("package/$asset",$asset)}
    }
    if(!$pending.ContainsKey($name)){throw 'Unexpected or duplicate Plus archive entry'}
    $file=$pending[$name]
    [void]$pending.Remove($name)
    $limit=switch($file){
     'Skydive.exe' {8MB}
     'package.json' {64KB}
     'voice-on-demand' {128}
     default {1MB}
    }
    $length=Read-PlusOctal $block 124 12
    if($length -le 0 -or $length -gt $limit){throw "Unexpected Plus entry size for $file"}
    $pad=(512-($length%512))%512
    $used+=$length+$pad
    if($used+1024*($pending.Count+1) -gt $size){throw 'Truncated Plus archive'}
    $bytes=[byte[]]::new($length)
    $gzip.ReadExactly($bytes,0,$bytes.Length)
    $gzip.ReadExactly($block,0,$pad)
    if($utf8.GetString($block,0,$pad) -match '[^\x00]'){throw 'Invalid tar padding'}
    $files.Add($file,$bytes)
   }
   # Require the two end records and allow only zero block padding to EOF.
   $tail=$size-$used
   if($tail -lt 1024 -or $tail -gt 12KB -or $tail%512){throw 'Invalid Plus archive trailer size'}
   for($i=$(if($branded){0}else{512});$i -lt $tail;$i+=512){
    $gzip.ReadExactly($block,0,512)
    if($utf8.GetString($block) -match '[^\x00]'){throw 'Unexpected additional tar entry'}
   }
   if($gzip.ReadByte() -ne -1){throw 'Unexpected data after Plus archive'}
  }finally{$gzip.Dispose()}
 }finally{$stream.Dispose()}

 function Assert-PlusList([System.Text.Json.JsonElement]$List,[string[]]$Values){
  if($List.GetArrayLength() -ne $Values.Length){throw 'Unexpected Plus manifest list size'}
  $i=0
  foreach($entry in $List.EnumerateArray()){
   if(!$Values[$i].Equals($entry.GetString())){throw 'Unexpected Plus manifest list entry'}
   $i++
  }
 }
 $options=[System.Text.Json.JsonDocumentOptions]::new()
 $options.MaxDepth=16
 $doc=[System.Text.Json.JsonDocument]::Parse($utf8.GetString($files['package.json']),$options)
 try{
  $pkg=$doc.RootElement
  Assert-SkydivePlusFields $pkg
  $version=$pkg.GetProperty('version').GetString()
  if(!$version -or $version.Length -gt 96 -or !($version -as [semver]) -or
     !$version.Equals(([semver]$version).ToString()) -or
     !'dsh-skydive-plus'.Equals($pkg.GetProperty('name').GetString()) -or
     !'./index.js'.Equals($pkg.GetProperty('main').GetString()) -or
     !'./index.js'.Equals($pkg.GetProperty('exports').GetProperty('.').GetString()) -or
     !'./client.js'.Equals($pkg.GetProperty('exports').GetProperty('./client').GetString()) -or
     !'./cordis.patch.yml'.Equals($pkg.GetProperty('dsh').GetProperty('bundle').GetProperty('patch').GetString())){
   throw 'Unexpected Windows Plus manifest'
  }
  Assert-PlusList $pkg.GetProperty('os') @('win32')
  Assert-PlusList $pkg.GetProperty('cpu') @('x64')
  Assert-PlusList $pkg.GetProperty('files') $expected
 }finally{$doc.Dispose()}
 $patch=$utf8.GetString($files['cordis.patch.yml'])
 if($patch -cnotmatch '(?m)^[ \t]*- id: dsh-skydive-plus[ \t]*\r?$' -or
    $patch -cnotmatch '(?m)^[ \t]*name: dsh-skydive-plus[ \t]*\r?$' -or
    $utf8.GetString($files['voice-on-demand']) -cnotmatch '\AVosk 0\.3\.45 / cn-0\.22(?:\r?\n)?\z'){
  throw 'Unexpected Plus plugin identity or voice marker'
 }
 foreach($file in 'index.js','client.js'){
  $js=$utf8.GetString($files[$file])
  if(!$js.Contains('/dsh-skydive-plus.json') -or $js -match 'dsh-skydive(?!-plus)|dsh-skydive-plus-plus'){
   throw "Unexpected Plus route in $file"
  }
  if($file -eq 'index.js'){$index=$js}
 }
 # The package builder emits this literal as one line. Parse only the JSON
 # data and never evaluate the surrounding JavaScript.
 # The original RC in ACCEPTANCE.md predates embedded payload digests.
 # Limit that exception to the exact archived bytes, never the version alone.
 if($version -ceq '0.8.35-rc.1' -and
    $actual -ceq '83D334172ADB230F8D4B4194911982D4E6619EA11A74A1F0A64FD345FC5FCF1728E535DADF68911930BF3178FFC6808194272BB1D961F240B5B0A599EE3CF200'){
  return [pscustomobject]@{Version=$version;Files=$files}
 }
 $anchor='const windowsPayload='
 $declaration=[regex]::Match($index,'(?m)^const windowsPayload=(\{[^\r\n]{1,4096}\})\r?$')
 if(!$declaration.Success -or $index.IndexOf($anchor,[StringComparison]::Ordinal) -ne
    $index.LastIndexOf($anchor,[StringComparison]::Ordinal)){throw 'Missing or duplicate Windows payload declaration'}
 $doc=[System.Text.Json.JsonDocument]::Parse($declaration.Groups[1].Value,$options)
 try{
  $payload=$doc.RootElement
  Assert-SkydivePlusFields $payload
  $count=0
  foreach($field in $payload.EnumerateObject()){$count++}
  $protected=@('voice-on-demand','Bar.xaml','Skydive.exe')
  # Earlier packages bind five files. Current packages also bind the
  # installed manifest so mixed-version upgrades fail before startup.
  if($branded){
   if($count -ne 9){throw 'Unexpected branded payload list'}
   $protected+=@('client.js','cordis.patch.yml','package.json')+$branding
  }
  elseif($count -eq 6){$protected+=@('client.js','cordis.patch.yml','package.json')}
  elseif($count -eq 5){$protected+=@('client.js','cordis.patch.yml')}
  elseif($count -ne 3 -or $version -cne '0.8.35-rc.1'){throw 'Unexpected Windows payload list'}
  foreach($file in $protected){
   $entry=$payload.GetProperty($file)
   $count=0
   foreach($field in $entry.EnumerateObject()){$count++}
   $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($files[$file])).ToLowerInvariant()
   if($count -ne 2 -or $entry.GetProperty('size').GetInt64() -ne $files[$file].Length -or
      !$hash.Equals($entry.GetProperty('sha256').GetString())){
    throw "Windows payload mismatch for $file"
   }
  }
 }finally{$doc.Dispose()}
 [pscustomobject]@{Version=$version;Files=$files}
}
