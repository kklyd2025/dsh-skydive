# Pure launch-tail classification in the isolated assembly. No UI or app calls.
param([Parameter(Mandatory=$true)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash)
$ErrorActionPreference='Stop'
$bytes=[IO.File]::ReadAllBytes("$PSScriptRoot/../../.scratch/reference-check/Skydive.exe")
$sha=[Security.Cryptography.SHA256]::Create()
try{
 if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -ne $BuildHash){throw 'Changed reference assembly'}
}finally{$sha.Dispose()}
$asm=[Reflection.Assembly]::Load($bytes)
$parse=$asm.GetType('Dive',$true).GetMethod('BrowserTail',[Reflection.BindingFlags]'NonPublic,Static')
"assembly SHA256=$BuildHash"
$missing=0
$unexpected=0
$checks=0
foreach($head in '打开浏览器然后','先打开浏览器，接着','帮我启动默认浏览器再'){
 foreach($label in '地址栏','搜索框','设置','新建标签页','收藏夹','历史记录','开发者工具','下载内容','打印预览','扩展程序','Reading List','标签组 37'){
  foreach($style in '指出@','标出@','圈出@','指向@','箭头指向@','帮我指出@','把@圈出来','@在哪里','@在哪儿'){
   $text=$head+$style.Replace('@',$label)
   $prefix=if($style.Contains('圈') -or $style.Contains('标')){'圈出'}elseif($style.Contains('箭头')){'箭头指向'}else{'指出'}
   $expected=$prefix+$label.Replace(' ','')
   $actual=$parse.Invoke($null,@($text))
   $checks++
   if($actual -and $actual.StartsWith('标出')){$actual='圈出'+$actual.Substring(2)}
   if($actual -and $actual.StartsWith('指向')){$actual='指出'+$actual.Substring(2)}
   if($actual -cne $expected){
    $missing++
    if($missing -le 4 -or $text -ceq '打开浏览器然后指出收藏夹'){"miss $text expected=$expected got=$actual"}
   }
  }
 }
 foreach($word in '点它','点击提交','付款','指出地址栏然后付款','指出密码','指出验证码','标出它','指出这个','指出https://example.invalid','标出--flag','指出C:\test','把搜索框圈出来再点它','指出地址栏再点击提交','指出设置不对改成帮助','指出设置并删除','指向音量滑块调至80%','停止在哪','输入密码在哪里','不要打开设置在哪儿','指出“未闭合','指出地址栏，点击确认','确认支付在哪','把它圈出来','指出搜索框再打开设置'){
  $text=$head+$word
  $actual=$parse.Invoke($null,@($text))
  $checks++
  if($null -ne $actual){$unexpected++;"unexpected $text got=$actual"}
 }
}
"checks=$checks missing=$missing unexpected=$unexpected"
if($missing -or $unexpected){exit 1}
