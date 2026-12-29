param([switch]$CompileOnly)
$ErrorActionPreference = 'Stop'
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
Push-Location $PSScriptRoot
$oldTemp,$oldTmp,$oldTmpDir=$env:TEMP,$env:TMP,$env:TMPDIR
try {
  $tempDir=[IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '.scratch\build')).FullName
  $env:TEMP=$tempDir
  $env:TMP=$tempDir
  $env:TMPDIR=$tempDir
  $speech=(Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Speech" -Recurse -Filter System.Speech.dll | Select-Object -First 1).FullName
  $sdk="C:\Program Files (x86)\Windows Kits\10\UnionMetadata\10.0.26100.0\Windows.winmd"
  # Use the same .NET Framework WinRT projection assemblies as csc and
  # Windows.winmd. The 4.8 reference facade for System.Runtime is 4.1.2.0.
  $src=if(Test-Path -LiteralPath 'windows/Main.cs'){'windows'}else{'.'}
  $sources=@(Get-ChildItem -LiteralPath $src -File -Filter '*.cs')
  if($src -eq 'windows'){$sources+=@(Get-ChildItem -LiteralPath 'windows/checks' -File -Filter '*.cs')}
  $guide=Join-Path $src 'Guide.xaml'
  & "$framework\csc.exe" /nologo /warnaserror:1701 /target:winexe "/resource:$guide,Guide.xaml" /platform:x64 /codepage:65001 /lib:"$framework\WPF" /r:System.IO.Compression.dll,System.IO.Compression.FileSystem.dll,PresentationFramework.dll,PresentationCore.dll,WindowsBase.dll,System.Xaml.dll,System.Web.Extensions.dll,UIAutomationClient.dll,UIAutomationProvider.dll,UIAutomationTypes.dll /r:"$sdk" /r:"$speech" /r:"$framework\System.Runtime.dll" /r:"$framework\System.Runtime.InteropServices.WindowsRuntime.dll" /r:System.Windows.Forms.dll,System.Drawing.dll /r:"$framework\System.Runtime.WindowsRuntime.dll" /out:Skydive.exe @($sources.FullName)
  if ($LASTEXITCODE) { throw 'Build failed' }
  if ($CompileOnly) { return }
  node -e "const r=require('child_process').spawnSync('./Skydive.exe',['--test']);console.log(String(r.stdout),String(r.stderr));process.exit(r.status===0?0:1)"
  if ($LASTEXITCODE) { throw 'Native tests failed' }
} finally {
  $env:TEMP=$oldTemp
  $env:TMP=$oldTmp
  $env:TMPDIR=$oldTmpDir
  Pop-Location
}
