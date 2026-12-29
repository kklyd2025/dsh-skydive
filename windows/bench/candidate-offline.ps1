# Only the pinned, locally built candidate. Never invoke Main or initialize a device.
param([Parameter(Mandatory)][string]$Binary)
$ErrorActionPreference='Stop'
$bytes=[IO.File]::ReadAllBytes($Binary)
$sha=[Security.Cryptography.SHA256]::Create()
try{$digest=[BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')}finally{$sha.Dispose()}
if($digest -cne '58C9251F4355379D1F5289B30C5ADF7AAD18AC41E1897F23B577B29BC8213360'){throw 'Unexpected candidate binary'}
$asm=[Reflection.Assembly]::Load($bytes)
$dive=$asm.GetType('Dive',$true)
$static=[Reflection.BindingFlags]'NonPublic,Static'
$instance=[Reflection.BindingFlags]'NonPublic,Instance'
"Candidate binary SHA256 $digest"
foreach($name in 'ConfigureSpeechPatterns','CheckCursorMotion','CheckWindowRevision'){
 $dive.GetMethod($name,$static).Invoke($null,$null)
}
$control=$dive.GetMethod('SpokenControl',$static)
$cases=@{
 '暂停然后打开设置改成取消'='stop'
 '打开设置改成先停一下'='pause'
 '向下滚动补电改为等一等，取消'='stop'
 '输入「打开设置然后不要发」'=''
 '打开帮助然后搜索不要发'=''
 '不要，帮我提交'='stop'
 '打开日历然后打开设置改成先停一下，打开帮助'='pause'
}
foreach($text in $cases.Keys){
 if($control.Invoke($null,@($text)) -cne $cases[$text]){throw "Unexpected interrupt classification: $text"}
}
$offline=$asm.GetType('Offline',$true)
$boundary=$asm.GetType('Dive+SpeechBoundary',$true)
$observe=$boundary.GetMethod('Observe',$instance)
$timer=[Func[int]]{100}
$reader=[Activator]::CreateInstance($offline,$true)
try{
 foreach($lead in '打开设置然后','切回上一个窗口之后','向下滚动，'){
  foreach($veto in '不要发','不许删','请先别提','禁止授'){
   $gate=[Activator]::CreateInstance($boundary,$instance,$null,@($reader,$timer),$null)
   $initial=$observe.Invoke($gate,@(($lead+$veto),$false,0,$false,$null,$false))
   $final=$observe.Invoke($gate,@('发送',$true,0,$false,$null,$false))
   if("$initial/$final" -cne 'Wait/Reject'){throw "Lost veto $lead$veto $initial/$final"}
  }
 }
}finally{$reader.Dispose()}
'PASS packaged controls 7 and lost negatives 12, text only'
$reply=$asm.GetType('Dive+Reply',$true)
$check=$dive.GetMethod('CanApprovePreview',$static)
$pointer=$reply.GetField('requiresPointer',$instance)
foreach($action in 'fill','drop','drag','range','key','double','right','switch','click','scroll'){
 $proposal=[Activator]::CreateInstance($reply)
 $proposal.action=$action
 $auto=$action -in 'switch','click','scroll'
 foreach($visible in $true,$false){
  if($check.Invoke($null,@($proposal,$false,$proposal,$visible,$true,$false)) -ne ($auto -and !$visible)){throw "Automatic $action"}
  if($check.Invoke($null,@($proposal,$true,$null,$visible,$true,$false)) -ne $visible){throw "Manual $action"}
 }
 $pointer.SetValue($proposal,$true)
 if($check.Invoke($null,@($proposal,$true,$null,$true,$true,$false)) -or
    $check.Invoke($null,@($proposal,$false,$proposal,$false,$true,$true)) -or
    !$check.Invoke($null,@($proposal,$true,$null,$true,$true,$true))){throw "Pointer consent $action"}
}
'PASS 70 packaged preview decisions, manual visibility and separate pointer consent, no native launch'
$itemType=$asm.GetType('Dive+Item',$true)
$options=[Activator]::CreateInstance([Collections.Generic.List[int]].GetGenericTypeDefinition().MakeGenericType($itemType))
$tab=[Activator]::CreateInstance($itemType)
$tab.kind='TabItem'
$options.Add($tab)
$nav=$dive.GetMethod('Navigation',$static)
$requested=$dive.GetMethod('RequestedNavigation',$static)
$click=[Activator]::CreateInstance($reply)
$click.action='click'
$count=0
foreach($label in '设置','收件箱','帮助','发送','确认提交','删除账户','立即付款','授 权','Send','DELETE','Pay now','Ｓｕｂｍｉｔ','转账','上传文件','发布文章','发-送','確認','刪除','转 账','Send!','Pay_now'){
 $tab.name=$label
 $expected=$label -in '设置','收件箱','帮助'
 foreach($verb in '打开','点击','切换到'){
  $command=$verb+$label.Replace(' ','')
  $direct=$null -ne $nav.Invoke($null,@($command,$options))
  $approved=$requested.Invoke($null,@($click,$tab,$command,$options))
  if($direct -ne $expected -or $approved -ne $expected){throw "Unexpected tab navigation $command direct=$direct requested=$approved"}
  $count+=2
 }
}
"PASS $count packaged tab decisions including sensitive labels"
$tab.name='设置'
$original=$itemType.GetField('originalName',$instance)
$original.SetValue($tab,'设置并发送')
if($nav.Invoke($null,@('打开设置',$options)) -or $requested.Invoke($null,@($click,$tab,'打开设置',$options))){throw 'Truncated title'}
$original.SetValue($tab,'设置')
$other=[Activator]::CreateInstance($itemType)
$other.kind='Button'
$other.name='设 置'
$other.id=1
$options.Add($other)
if($nav.Invoke($null,@('打开设置',$options)) -or $requested.Invoke($null,@($click,$tab,'打开设置',$options))){throw 'Ambiguous title'}
'PASS truncated title and same-name button rejected by both navigation paths'
Add-Type -Path "$PSScriptRoot/CandidateDragProbe.cs"
[CandidateDragProbe]::Check($asm)
$unclear=$dive.GetMethod('UnclearSpeech',$static)
$retry=$dive.GetMethod('RetryNavigation',$static)
$noisy=@{'打开设置'='';'不要发送'='stop';'先停一下'='pause';'取消'='stop';'我要发送'='';'提交订单'='';'打开帮助按钮'=''}
foreach($tail in $noisy.Keys){
 $word='打开主业部队改成'+$tail
 $heard=$control.Invoke($null,@($word))
 $held=$unclear.Invoke($null,@($word,1.0))
 $hint=$retry.Invoke($null,@($word))
 if($heard -cne $noisy[$tail] -or $held -ne ($heard -eq '') -or
    ($tail -eq '打开设置' -and $hint -cne '打开设置') -or ($tail -ne '打开设置' -and $null -ne $hint)){throw "Unexpected noisy result $word"}
 "PASS $word control=$heard unclear=$held retry=$hint"
}
