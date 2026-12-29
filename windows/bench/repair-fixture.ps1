#Requires -Version 7.3

function New-SkydiveRepairFixture {
 [CmdletBinding()]
 param(
  [Parameter(Mandatory)][string]$Root,
  [ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z')]
  [string]$Version='0.8.35-rc.1'
 )
 $ErrorActionPreference='Stop'
 $scratch=Get-Item -LiteralPath (Join-Path $PSScriptRoot '../../.scratch') -Force
 $directory=Get-Item -LiteralPath $Root -Force
 if($directory -isnot [IO.DirectoryInfo] -or $scratch -isnot [IO.DirectoryInfo] -or
    ($scratch.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    !$directory.FullName.StartsWith($scratch.FullName+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){
  throw 'Use an existing child directory under the project .scratch folder.'
 }
 for($current=$directory;$current.FullName -ine $scratch.FullName;$current=$current.Parent){
  if(!$current -or ($current.Attributes -band [IO.FileAttributes]::ReparsePoint)){
   throw 'Unexpected link in repair fixture path.'
  }
 }
 $plugin=Join-Path $directory.FullName 'plugin'
 $archive=Join-Path $directory.FullName 'sample.tgz'
 if((Test-Path -LiteralPath $plugin) -or (Test-Path -LiteralPath $archive)){
  throw 'Repair fixture already exists.'
 }

 # Keep the public package layout without importing any plugin or voice files.
 $listed=@('index.js','client.js','cordis.patch.yml','Bar.xaml','Skydive.exe','voice-on-demand')
 $manifest=[ordered]@{
  name='dsh-skydive-plus'
  version=$Version
  description='Synthetic Windows Plus repair fixture'
  type='module'
  main='./index.js'
  exports=[ordered]@{'.'='./index.js';'./client'='./client.js';'./package.json'='./package.json'}
  dsh=[ordered]@{
   bundle=@{patch='./cordis.patch.yml'}
   client=[ordered]@{platform='web';immediately=$true;inject=@('@deepseek-ai/dsh-client-ui-workspace')}
  }
  os=@('win32')
  cpu=@('x64')
  keywords=@('dsh','deepseek-harness','skydive','windows')
  files=$listed
 }
 $content=@{
  'voice-on-demand'="Vosk 0.3.45 / cn-0.22`r`n"
  'Bar.xaml'="<!-- Synthetic repair fixture $Version -->`n"
  'Skydive.exe'="INERT TEXT - Windows Plus fixture $Version`n"
  'README.md'="Synthetic Windows Plus repair fixture $Version`n"
  'client.js'="// '/dsh-skydive-plus.json'`n"
  'cordis.patch.yml'="- insert:`n    - id: dsh-skydive-plus`n      name: dsh-skydive-plus`n"
  'package.json'=(ConvertTo-Json -InputObject $manifest -Depth 10)+"`n"
 }
 $utf8=[Text.UTF8Encoding]::new($false)
 $payload=[ordered]@{}
 foreach($name in 'voice-on-demand','Bar.xaml','Skydive.exe','client.js','cordis.patch.yml'){
  $bytes=$utf8.GetBytes($content[$name])
  $payload[$name]=[ordered]@{
   size=$bytes.Length
   sha256=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
  }
 }
 $encoded=ConvertTo-Json -InputObject $payload -Depth 4 -Compress
 # Keep the exact payload declaration on its own line inside an inert comment.
 $content['index.js']="/* '/dsh-skydive-plus.json'`nconst windowsPayload=$encoded`n*/`n"

 $created=New-Item -ItemType Directory -Path $plugin
 if($created.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected fixture directory link.'}
 $file=[IO.File]::Open($archive,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
 try{
  $gzip=[IO.Compression.GZipStream]::new($file,[IO.Compression.CompressionLevel]::Fastest,$true)
  try{
   $writer=[System.Formats.Tar.TarWriter]::new($gzip,[System.Formats.Tar.TarEntryFormat]::Ustar,$true)
   try{
    foreach($name in $listed+@('README.md','package.json')){
     $bytes=$utf8.GetBytes($content[$name])
     $copy=[IO.File]::Open((Join-Path $plugin $name),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
     try{$copy.Write($bytes,0,$bytes.Length)}finally{$copy.Dispose()}
     $entry=[System.Formats.Tar.UstarTarEntry]::new([System.Formats.Tar.TarEntryType]::RegularFile,"package/$name")
     $entry.ModificationTime=[DateTimeOffset]::UnixEpoch
     $entry.Mode=[IO.UnixFileMode]420
     $stream=[IO.MemoryStream]::new($bytes,$false)
     try{
      $entry.DataStream=$stream
      $writer.WriteEntry($entry)
     }finally{$stream.Dispose()}
    }
   }finally{$writer.Dispose()}
  }finally{$gzip.Dispose()}
 }finally{$file.Dispose()}
 [pscustomobject]@{
  Archive=$archive
  Sha512=(Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash.ToLowerInvariant()
  PluginRoot=$plugin
  Version=$Version
 }
}
