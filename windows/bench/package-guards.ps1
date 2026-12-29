#Requires -Version 7.3
# Generate local tar fixtures from the current build. Never run the executable.
param([Parameter(Mandatory)][string]$Staging)
$ErrorActionPreference='Stop'
$root=(Get-Item -LiteralPath "$PSScriptRoot/../..").FullName
$scratch=Get-Item -LiteralPath "$root/.scratch"
if($scratch.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected scratch link'}
$version=(Get-Content -LiteralPath "$Staging/package.json" -Raw|ConvertFrom-Json).version
$script=Get-Content -LiteralPath "$root/package-plus.ps1" -Raw
if($script -cnotmatch "(?m)^\`$version='([0-9a-z.\-]+)'"){throw 'Unknown package version'}
$buildVersion=$Matches[1]
if($version -isnot [string] -or $version -cne $buildVersion){
 throw "Expected staging for Windows Plus $buildVersion"
}
$name='plus-guards-'+[guid]::NewGuid().ToString('N')
$work=New-Item -ItemType Directory -Path (Join-Path $scratch.FullName $name)
$archive=Join-Path $work.FullName 'fixture.tgz'
$files='package.json','index.js','client.js','cordis.patch.yml','README.md','Bar.xaml','Skydive.exe','voice-on-demand','icon.png','locale/en.json','locale/zh.json'
function Write-Fixture([string[]]$Entries){
 $stream=[IO.File]::Create($archive)
 try{
  $gzip=[IO.Compression.GZipStream]::new($stream,[IO.Compression.CompressionLevel]::Fastest)
  $writer=[System.Formats.Tar.TarWriter]::new($gzip,[System.Formats.Tar.TarEntryFormat]::Ustar,$false)
  try{
   foreach($entry in $Entries){
    $source=if($files -ccontains $entry){$entry}else{'README.md'}
    $writer.WriteEntry((Join-Path $work.FullName $source),"package/$entry")
   }
  }finally{$writer.Dispose()}
 }finally{$stream.Dispose()}
}
function Test-Fixture([string]$Reason){
 try{
  $result=& "$root/windows/check-plus-package.ps1" -Archive $archive -Staging $work.FullName -Version $buildVersion
 }catch{
  if(!$Reason -or !$_.Exception.Message.Contains($Reason)){throw}
  "PASS rejected $($_.Exception.Message)"
  return
 }
 if($Reason){throw "Should reject: $Reason"}
 "PASS $result"
}
try{
 [void](New-Item -ItemType Directory -Path "$work/locale")
 foreach($file in $files){Copy-Item -LiteralPath "$Staging/$file" -Destination "$work/$file"}
 Write-Fixture $files
 Test-Fixture
 # Always rebuild after changing fixture contents so USTAR entry lengths
 # and hashes match staging. Only the intended guard should reject them.
 $manifest=Join-Path $work.FullName 'package.json'
 foreach($case in 'version','os','cpu','files','merged'){
  $bad=Get-Content -LiteralPath "$Staging/package.json" -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
  switch($case){
   'version' {$bad.version="$buildVersion-stale"}
   'os'      {$bad.os='win32'}
   'cpu'     {$bad.cpu='x64'}
   'files'   {$bad.files=$bad.files -join ','}
   'merged'  {$bad.files=@('index.js,client.js')+$bad.files[2..5]}
  }
  $bad | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
  Write-Fixture $files
  Test-Fixture 'Unexpected Windows Plus package manifest'
  "PASS Windows Plus manifest guard $case"
 }
 Copy-Item -LiteralPath "$Staging/package.json" -Destination $manifest -Force
 foreach($asset in 'package.json','client.js','cordis.patch.yml'){
  $path=Join-Path $work.FullName $asset
  [IO.File]::AppendAllText($path,[Environment]::NewLine)
  Write-Fixture $files
  Test-Fixture "Windows Plus payload mismatch: $asset"
  Copy-Item -LiteralPath "$Staging/$asset" -Destination $path -Force
 }
 # Keep the asset size constant. Changing only its recorded digest must
 # fail even if the cold-start checks have not been executed.
 $index=Join-Path $work.FullName 'index.js'
 $text=[IO.File]::ReadAllText($index)
 if($text -cnotmatch '(?m)^[ \t]*const windowsPayload=(\{[^\r\n]*\})[ \t]*;?[ \t]*\r?$'){
  throw 'Missing payload in staging'
 }
 $json=$Matches[1]
 $incomplete=ConvertFrom-Json -InputObject $json -AsHashtable
 [void]$incomplete.Remove('client.js')
 [IO.File]::WriteAllText($index,$text.Replace($json,(ConvertTo-Json -InputObject $incomplete -Compress -Depth 5)))
 Write-Fixture $files
 Test-Fixture 'Unexpected Windows Plus payload manifest'
 $digest=(Get-FileHash -LiteralPath "$work/client.js" -Algorithm SHA256).Hash.ToLowerInvariant()
 if(!$text.Contains($digest)){throw 'Missing client.js digest in staging'}
 $first=if($digest[0] -ceq '0'){'1'}else{'0'}
 [IO.File]::WriteAllText($index,$text.Replace($digest,$first+$digest.Substring(1)))
 Write-Fixture $files
 Test-Fixture 'Windows Plus payload mismatch: client.js'
 Copy-Item -LiteralPath "$Staging/index.js" -Destination $index -Force
 Write-Fixture $files
 $readme=Join-Path $work.FullName 'README.md'
 $bytes=[IO.File]::ReadAllBytes($readme)
 $bytes[0]=$bytes[0] -bxor 1
 [IO.File]::WriteAllBytes($readme,$bytes)
 Test-Fixture 'Archive content mismatch: package/README.md'
 Copy-Item -LiteralPath "$Staging/README.md" -Destination $readme -Force
 Write-Fixture ($files + 'index.js')
 Test-Fixture 'duplicate entry: package/index.js'
 Write-Fixture ($files + 'LICENSE')
 Test-Fixture 'duplicate entry: package/LICENSE'
 Write-Fixture ($files + '../outside')
 Test-Fixture 'duplicate entry: package/../outside'
 Write-Fixture ($files -cne 'voice-on-demand')
 Test-Fixture 'Missing entries: package/voice-on-demand'
 Set-Content -LiteralPath "$work/voice-on-demand" -Value 'unexpected'
 Test-Fixture 'Unexpected Plus plugin ID or voice marker'
 Copy-Item -LiteralPath "$root/package-plus.ps1" -Destination $work.FullName
 $output=New-Item -ItemType Directory -Path "$work/test-output"
 $sentinel=Join-Path $output.FullName "dsh-skydive-plus-$buildVersion.tgz"
 [IO.File]::WriteAllText($sentinel,'preserve')
 try{
  & "$work/package-plus.ps1"
  throw 'Overwrite guard failed'
 }catch{
  if(!$_.Exception.Message.StartsWith('Refusing to overwrite ')){throw}
 }
 if([IO.File]::ReadAllText($sentinel) -cne 'preserve' -or (Test-Path -LiteralPath "$work/.scratch")){
  throw 'Overwrite guard did not stop before building'
 }
 'PASS duplicate version refused before build, sentinel unchanged'
}finally{
 $created=Get-Item -LiteralPath $work.FullName -Force
 if($created.Parent.FullName -ceq $scratch.FullName -and $created.Name -ceq $name -and
    !($created.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
    !((Get-Item -LiteralPath $scratch.FullName).Attributes -band [IO.FileAttributes]::ReparsePoint)){
  Remove-Item -LiteralPath $created.FullName -Recurse -Force
 }
}
