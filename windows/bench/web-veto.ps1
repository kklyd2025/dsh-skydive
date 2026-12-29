# Check spoken and typed vetoes without submitting a request or initializing a window.
param([Parameter(Mandatory=$true)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash,[switch]$WebReplay)
$ErrorActionPreference='Stop'
$file=if($WebReplay){'WebReplay.exe'}else{'Skydive.exe'}
$bytes=[IO.File]::ReadAllBytes("$PSScriptRoot/../../.scratch/reference-check/$file")
$sha=[Security.Cryptography.SHA256]::Create()
try{
 if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -ne $BuildHash){throw 'Unexpected assembly'}
}finally{$sha.Dispose()}
$asm=[Reflection.Assembly]::Load($bytes)
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$control=$asm.GetType('Dive',$true).GetMethod('SpokenControl',$flags)
$veto=$asm.GetType('Dive+WebSearch',$true).GetMethod('Veto',$flags)
"assembly SHA256=$BuildHash"
$count=0
$failed=0
$positive=0
foreach($head in '用必应搜索','用碧莹搜索','用 碧莹 搜索','请帮我用碧莹搜索','用百度搜索','用浏览器搜索','打开浏览器搜索','上网搜一下','搜索','搜一下'){
 foreach($prefix in '不要','别','不许','禁止','请暂时不要再','请先别','五要','服药'){
  $word=$prefix+$head+'北京天气'
  $count++
  $voice=$control.Invoke($null,@($word))
  $typed=$veto.Invoke($null,@($word))
  if($voice -ne 'stop' -or !$typed){
   $failed++
   "missing=$word stop=$voice veto=$typed"
  }
 }
 foreach($word in ($head+'北京天气'),('输入不要'+$head+'北京天气'),('搜索别'+$head+'北京天气'),('用百度搜索“不要'+$head+'北京天气”')){
  $positive++
  if($control.Invoke($null,@($word)) -ne '' -or $veto.Invoke($null,@($word))){
   $failed++
   "false stop=$word"
  }
 }
}
"negatives=$count other=$positive failures=$failed"
if($failed){exit 1}
