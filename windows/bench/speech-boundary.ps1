# Pure callback classification. The fixture engine has no recognizer, audio
# device, UI, browser host or dispatcher. Never call Submit or Feed.
param([Parameter(Mandatory=$true)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash,[switch]$Chains)
$ErrorActionPreference='Stop'
$bytes=[IO.File]::ReadAllBytes("$PSScriptRoot/../../.scratch/reference-check/Skydive.exe")
$sha=[Security.Cryptography.SHA256]::Create()
try{
 if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -ne $BuildHash){throw 'Changed assembly'}
}finally{$sha.Dispose()}
"assembly SHA256=$BuildHash"
$asm=[Reflection.Assembly]::Load($bytes)
$instance=[Reflection.BindingFlags]'NonPublic,Instance'
$static=[Reflection.BindingFlags]'NonPublic,Static'
$type=$asm.GetType('Dive+SpeechBoundary',$true)
$offline=$asm.GetType('Offline',$true)
$make=$offline.GetMethod('PreviewOnlyEngine',$static)
$control=$asm.GetType('Dive',$true).GetMethod('SpokenControl',$static)
$observe=$type.GetMethod('Observe',$instance)
$start=$type.GetMethod('Started',$instance)
$constructor=$type.GetConstructors($instance)[0]
$advance=$offline.GetMethod('SimulateBoundary',$instance)
$bad=0
$stats=[ordered]@{}
function Test-VoiceSplit([string]$name,[string]$first,[string]$partial,[string]$last,[string]$expected,[string]$draft=''){
 $script:stats[$name]=1+[int]$script:stats[$name]
 $engine=$make.Invoke($null,$null)
 try{
  $bridge=$constructor.Invoke(@($engine,[Func[int]]{15}))
  $engine.Started=[Delegate]::CreateDelegate([Action[int]],$bridge,$start)
  foreach($piece in $first.Split('|')){
   $stop=$control.Invoke($null,@($piece)) -ne ''
   $null=$observe.Invoke($bridge,@($piece,$false,0,$stop,$null,$false))
  }
  $null=$observe.Invoke($bridge,@('',$true,0,$false,$null,$true))
  $null=$advance.Invoke($engine,$null)
  if($partial){
   foreach($piece in $partial.Split('|')){
    $stop=$control.Invoke($null,@($piece)) -ne ''
    $null=$observe.Invoke($bridge,@($piece,$false,1,$stop,$null,$false))
   }
  }
  $stop=$control.Invoke($null,@($last)) -ne '' -or $last -in '关闭麦克风','静音'
  $arguments=[object[]]@($last,$true,1,$stop,$null,$false)
  $result=$observe.Invoke($bridge,$arguments)
  if($result.ToString() -cne $expected -or [string]$arguments[4] -cne $draft){
   $script:bad++
   "failed=$name first=$first partial=$partial last=$last expected=$expected/$draft actual=$result/$($arguments[4])"
  }
 }finally{$engine.Dispose()}
}
function Test-CorrectionChain([string]$name,[string]$head,[string[]]$parts,[string]$expected,[string]$draft='', [int]$step=250){
 $script:stats[$name]=1+[int]$script:stats[$name]
 $engine=$make.Invoke($null,$null)
 try{
  $script:clockTicks=2147483000
  $bridge=$constructor.Invoke(@($engine,[Func[int]]{$script:clockTicks}))
  $engine.Started=[Delegate]::CreateDelegate([Action[int]],$bridge,$start)
  $null=$observe.Invoke($bridge,@($head,$false,0,$false,$null,$false))
  $null=$observe.Invoke($bridge,@('',$true,0,$false,$null,$true))
  $stamp=0
  foreach($phrase in $parts){
   $value=[long]$script:clockTicks+$step
   if($value -gt 2147483647){$value-=4294967296}
   $script:clockTicks=[int]$value
   $null=$advance.Invoke($engine,$null)
   $stamp++
   $stop=$control.Invoke($null,@($phrase)) -ne '' -or $phrase -in '关闭麦克风','静音'
   $arguments=[object[]]@($phrase,$true,$stamp,$stop,$null,$false)
   $result=$observe.Invoke($bridge,$arguments)
  }
  if($result.ToString() -cne $expected -or [string]$arguments[4] -cne $draft){
   $script:bad++
   "failed=$name first=$head parts=$($parts -join '|') expected=$expected/$draft actual=$result/$($arguments[4])"
  }
 }finally{$engine.Dispose()}
}
if($Chains){
 foreach($provider in '百度','必应'){
  $prefix="用$provider"+"搜索"
  $head=$prefix+'杭州天气'
  $one='不对改成上海天气'
  $two='说错了换成北京天气'
  $three='嗯不对改为武汉天气'
  Test-CorrectionChain 'repeat' $head @($one,$two) 'Reject' ($prefix+'北京天气')
  Test-CorrectionChain 'repeat' $head @($one,$two,$three) 'Reject' ($prefix+'武汉天气')
  Test-CorrectionChain 'repeat' $head @($one,$two,$one,$three) 'Reject' ($prefix+'武汉天气')
  Test-CorrectionChain 'sameSegment' $head @($one+$two) 'Reject' ($prefix+'北京天气')
  Test-CorrectionChain 'sameSegment' $head @('说错了改成青岛不对换成上海天气') 'Reject' ($prefix+'上海天气')
  foreach($tail in '然后付款','点击提交','然后点击允许','继续','确认','改成发送','不对改成打开浏览器','然后打开设置'){
   Test-CorrectionChain 'afterEdit' $head @($one,$tail) 'Reject'
   Test-CorrectionChain 'afterEdit' $head @($one,$two,$tail) 'Reject'
  }
  foreach($tail in '用必应搜索天津','输入然后付款','搜索北京','查找武汉','关闭麦克风','停止','暂停','然后停止'){
   Test-CorrectionChain 'freshOrControl' $head @($one,$tail) 'Pass'
   Test-CorrectionChain 'freshOrControl' $head @($one,$two,$tail) 'Pass'
  }
  foreach($badTerm in '付款','点击确认','删除内容','我的验证码','打开浏览器','不要','发送消息'){
   Test-CorrectionChain 'unsafeCorrection' $head @(('不对改成'+$badTerm+$two)) 'Reject'
  }
  Test-CorrectionChain 'wholeLimit' $head @($one,$one,$one,$one,$one,$two) 'Reject' '' 1400
  Test-CorrectionChain 'wholeLimit' $head @($one,$one,$one,$one,$two) 'Reject' ($prefix+'北京天气') 1400
 }
 foreach($entry in $stats.GetEnumerator()){"$($entry.Key)=$($entry.Value)"}
 "failures=$bad"
 if($bad){exit 1}
 exit 0
}
foreach($provider in '百度','必应'){
 $head="用$provider"+"搜索杭州天气"
 foreach($lead in '不对','说错了','嗯不对','既不对','啊说错了'){
  foreach($verb in '改成','换成','改为'){
   foreach($partial in '',($lead.Substring(0,1)+'|'+$lead+'|'+$lead+$verb)){
    Test-VoiceSplit 'edit' $head $partial ($lead+$verb+'上海天气') 'Reject' ("用$provider"+'搜索上海天气')
   }
  }
 }
 foreach($suspect in '不要','不许','五要','我要','别','禁止','输入','查找','点击','我想要'){
  Test-VoiceSplit 'noSuggestion' "$suspect|$head" '' '不对改成上海天气' 'Reject'
  Test-VoiceSplit 'noSuggestion' $head $suspect '不对改成上海天气' 'Reject'
 }
 foreach($phrase in '停止','暂停','然后停止','然后暂停','关闭麦克风','静音','输入然后付款','搜索然后付款','查找然后付款','用百度搜索明天'){
  Test-VoiceSplit 'newRequestOrControl' $head '' $phrase 'Pass'
 }
}
foreach($head in '用百度搜索天气','搜索杭州天气','输入杭州天气','填写备注','不要','先别'){
 foreach($join in '然后','你然后','接着','之后','并且','不对改成'){
  foreach($action in '付款','发送','提交订单','点击确认','打开浏览器','继续'){
   Test-VoiceSplit 'linked' $head '' ($join+$action) 'Reject'
   Test-VoiceSplit 'lostLink' $head $join $action 'Reject'
  }
 }
}
foreach($entry in $stats.GetEnumerator()){"$($entry.Key)=$($entry.Value)"}
"failures=$bad"
if($bad){exit 1}
