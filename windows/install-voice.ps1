param([string]$OfflineFolder,[switch]$CheckOnly)
$ErrorActionPreference='Stop'
$root=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'DSH-Skydive-Plus'
$target=Join-Path $root 'vosk-cn-022'
$files=@(
  @{name='vosk.zip';sha='6994DDC68556C7E5730C3B6F6BAD13320E3519B13CE3ED2AA25A86724E7C10AC';url='https://files.pythonhosted.org/packages/c0/4c/deb0861f7da9696f8a255f1731bb73e9412cca29c4b3888a3fcb2a930a59/vosk-0.3.45-py3-none-win_amd64.whl'},
  @{name='cn.zip';sha='3AF8B0E7E0F835AE9D414CE5DF580237A3CFB08D586C9FBBB0F7FF29AD5B14BA';url='https://alphacephei.com/vosk/models/vosk-model-small-cn-0.22.zip'}
)
if(!$CheckOnly -and (Test-Path -LiteralPath $target)){throw "Existing speech folder preserved: $target"}
if($CheckOnly){$root=[IO.Path]::GetTempPath()}
$work=Join-Path $root ('voice-install-'+[guid]::NewGuid().ToString('N'))
$stage=Join-Path $work 'stage'
$previous=[Net.ServicePointManager]::SecurityProtocol
try{
  [Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
  [void][IO.Directory]::CreateDirectory($stage)
  foreach($f in $files){
    if($OfflineFolder){$path=Join-Path $OfflineFolder $f.name}
    else{
      $path=Join-Path $work $f.name
      Write-Output "Downloading $($f.name)"
      Invoke-WebRequest -UseBasicParsing -Uri $f.url -OutFile $path -TimeoutSec 600
    }
    if((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $f.sha){throw "SHA256 mismatch: $($f.name)"}
    $f.path=$path
  }
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  $zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $files[0].path).Path)
  try{
    foreach($dll in 'libvosk.dll','libwinpthread-1.dll','libstdc++-6.dll','libgcc_s_seh-1.dll'){
      [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('vosk/'+$dll),(Join-Path $stage $dll))
    }
  }finally{$zip.Dispose()}
  [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $files[1].path).Path,$stage)
  if(!(Test-Path -LiteralPath (Join-Path $stage 'vosk-model-small-cn-0.22/am/final.mdl') -PathType Leaf)){throw 'Missing model'}
  if($CheckOnly){Write-Output 'PASS SHA256 and extraction. Nothing installed.';return}
  [IO.Directory]::Move($stage,$target)
  Write-Output "Installed offline speech in $target. Microphone remains off."
}finally{
  [Net.ServicePointManager]::SecurityProtocol=$previous
  if(Test-Path -LiteralPath $work){
    $resolved=(Resolve-Path -LiteralPath $work).Path
    if([IO.Path]::GetDirectoryName($resolved) -eq [IO.Path]::GetFullPath($root).TrimEnd('\') -and
       [IO.Path]::GetFileName($resolved) -match '^voice-install-[a-f0-9]{32}$' -and
       !((Get-Item -LiteralPath $resolved).Attributes -band [IO.FileAttributes]::ReparsePoint)){
      Remove-Item -LiteralPath $resolved -Recurse -Force
    }
  }
}
