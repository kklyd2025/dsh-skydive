# Test process only. The peer creates its controls after verifying that
# its worker thread is bound to the parent's unique non-input desktop.
param(
 [Parameter(Mandatory)][ValidatePattern('^SkydiveBench[0-9a-f]{32}$')][string]$Desktop,
 [Parameter(Mandatory)][ValidateSet('Source','Target')][string]$Role,
 [Parameter(Mandatory)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash
)
$ErrorActionPreference='Stop'
$scratch=Get-Item -LiteralPath "$PSScriptRoot/../../.scratch" -Force
$work=Get-Item -LiteralPath "$scratch/reference-check" -Force
$file=Get-Item -LiteralPath "$work/Skydive.exe" -Force
foreach($item in $scratch,$work,$file){
 if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked reference input'}
}
$env:TEMP=$env:TMP=$env:TMPDIR=$scratch.FullName
$bytes=[IO.File]::ReadAllBytes($file.FullName)
$sha=[Security.Cryptography.SHA256]::Create()
try{
 if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -cne $BuildHash){throw 'Changed reference build'}
}finally{$sha.Dispose()}
$type=[Reflection.Assembly]::Load($bytes).GetType('Dive',$true)
try{$type.GetMethod('RunDesktopPeer').Invoke($null,@($Desktop,$Role))}
catch{[Console]::Error.WriteLine($_.Exception.GetBaseException().ToString());exit 1}
