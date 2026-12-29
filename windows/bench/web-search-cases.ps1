# Pure parsing and round trips in a verified test assembly. No application,
# system association, network request or audio endpoint is invoked.
param([Parameter(Mandatory=$true)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash,[switch]$ShortCommands,
      [switch]$WebReplay,[switch]$DraftCommands,[switch]$EditCommands,[switch]$RevisionCommands,[ValidatePattern('^extended-(queue|fast)-worker-cases-blas1-search-((natural|trial)-)?[0-9-]+\.log$')][string]$TranscriptLog)
$ErrorActionPreference='Stop'
if($RevisionCommands -and ($TranscriptLog -or $ShortCommands -or $DraftCommands -or $EditCommands)){throw 'Use one replay mode at a time'}
if($EditCommands -and ($TranscriptLog -or $ShortCommands)){throw 'EditCommands requires the ordinary or draft query set'}
$image=if($WebReplay){'WebReplay.exe'}else{'Skydive.exe'}
$bytes=[IO.File]::ReadAllBytes("$PSScriptRoot/../../.scratch/reference-check/$image")
$sha=[Security.Cryptography.SHA256]::Create()
try{
 if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -ne $BuildHash){throw 'Changed reference assembly'}
}finally{$sha.Dispose()}
$asm=[Reflection.Assembly]::Load($bytes)
if($TranscriptLog){
 if($ShortCommands){throw 'Use one replay mode at a time'}
 $path=(Resolve-Path -LiteralPath "$PSScriptRoot/../../test-output/$TranscriptLog").Path
 "assembly SHA256=$BuildHash log=$TranscriptLog"
 $asm.GetType('Dive').GetMethod('CheckSearchTranscripts').Invoke($null,@("$PSScriptRoot/../../Bar.xaml",$path))
 return
}
$search=$asm.GetType('Dive+WebSearch',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$parse=$search.GetMethod('Parse',$flags)
$intent=$asm.GetType('Dive').GetMethod('BrowserIntent',$flags)
$fields=[Reflection.BindingFlags]'NonPublic,Instance'
$url=$search.GetField('url',$fields)
$question=$search.GetField('question',$fields)
if($RevisionCommands){
 "assembly SHA256=$BuildHash"
 $word=$search.GetField('query',$fields)
 $provider=$search.GetField('providerName',$fields)
 $changed=$search.GetField('corrected',$fields)
 $reword=$asm.GetType('Dive+SpeechBoundary',$true).GetMethod('ChangeTerm',$flags)
 $failures=0
 $count=0
 function Test-SearchSentence([string]$text,[string]$engine,[string]$expected,[string]$tail=''){
  $script:count++
  $plan=$parse.Invoke($null,@($text))
  if(!$expected){$ok=$null -eq $plan}
  else{$ok=$null -ne $plan -and $word.GetValue($plan) -ceq $expected -and $provider.GetValue($plan) -ceq $engine -and
     $question.GetValue($plan) -ceq $tail -and $changed.GetValue($plan)}
  if(!$ok -or $script:count -eq 1){
   $got=if($plan){$word.GetValue($plan)}else{'<no plan>'}
   "case=$script:count ok=$ok command=$text expected=$expected got=$got"
  }
  if(!$ok){$script:failures++}
 }
 Test-SearchSentence '用百度搜索杭州天气，不对，改成上海天气，再改成北京天气' '百度' '北京天气'
 foreach($engine in '百度','必应'){
  $head='用'+$engine+'搜索'
  foreach($first in '不对改成','，不对，换成','说错了改为'){
   foreach($second in '再改成','，再改成','再换成','再改为','不对，再改成'){
    foreach($follow in '','然后总结前三条'){
     Test-SearchSentence ($head+'杭州天气'+$first+'上海天气'+$second+'北京天气'+$follow) $engine '北京天气' ($follow -replace '^然后','')
    }
    $raw=$first.TrimStart('，')+'上海天气'+$second+'北京天气'
    $script:count++
    $got=$reword.Invoke($null,@($raw,$false))
    if($got -cne '北京天气'){$script:failures++;"bad edit=$raw got=$got"}
   }
  }
  foreach($unsafe in '付款','点击提交','打开浏览器','发送消息','我的验证码','输入文档','支付','删除内容','换成','停止','别操作','用必应搜索武汉','然后付款',''){
   Test-SearchSentence ($head+'杭州天气不对改成'+$unsafe+'再改成北京天气') $engine ''
   Test-SearchSentence ($head+'杭州天气不对改成上海天气再改成'+$unsafe) $engine ''
   Test-SearchSentence ($head+'杭州天气不对改成'+$unsafe+'说错了换成北京天气') $engine ''
  }
  foreach($literal in '“不对，改成上海天气，再改成北京天气”','「再改成北京天气」'){
   $script:count++
   $plan=$parse.Invoke($null,@($head+$literal))
   if(!$plan -or $word.GetValue($plan) -cne $literal -or $changed.GetValue($plan)){$script:failures++;"lost quoted=$literal"}
  }
 }
 foreach($phrase in '再改成北京天气','再换成北京天气','再改为北京天气','不对，再改成北京天气'){
  $count++
  $got=$reword.Invoke($null,@($phrase,$true))
  if($got -cne '北京天气'){$failures++;"preview=$phrase got=$got"}
 }
 "revisionCases=$count failures=$failures"
 if($failures){exit 1}
 return
}
if($EditCommands){
 $modify=$search.GetMethod('Change',$fields)
 $corrected=$search.GetField('corrected',$fields)
 $destination=$search.GetField('transfer',$fields)
 $newTerm=$asm.GetType('Dive+SpeechBoundary',$true).GetMethod('ChangeTerm',$flags)
 $countEdit=0
}
function Test-SearchReplacement($source,[string]$expectedBase){
 $old=$url.GetValue($source)
 $term=@('C++ 参考','C# 12','Project A #3','上海天气','北京  地铁')[$script:countEdit%5]
 $parsed=$newTerm.Invoke($null,@(('不对改成南京说错了换成'+$term),$true))
 if($parsed -cne $term){throw "Missing replacement $term"}
 $params=[object[]]@($parsed,$null)
 $changed=$modify.Invoke($source,$params)
 if(!$changed -or !$corrected.GetValue($changed) -or $corrected.GetValue($source) -or $url.GetValue($source) -cne $old -or
    $url.GetValue($changed) -cne ($expectedBase+[Uri]::EscapeDataString($term)) -or
    $question.GetValue($changed) -cne $question.GetValue($source) -or $destination.GetValue($changed) -cne $destination.GetValue($source) -or
    !$intent.Invoke($null,@($params[1]))){throw "Wrong edited search $term for $old"}
 $script:countEdit++
}
if($ShortCommands){
 "assembly SHA256=$BuildHash"
 $cases=@(
  @('打开浏览器，然后搜索 Windows 11','Windows 11','bing',''),
  @('用百度搜索 C++ 教程','C++ 教程','baidu',''),
  @('用浏览器搜索 Windows 11，然后总结前三条结果','Windows 11','bing','总结前三条结果'),
  @('请帮我用百度搜一下 C# 入门','C# 入门','baidu',''),
  @('在必应上搜索 青岛 地铁','青岛 地铁','bing',''),
  @('使用 Bing 搜索 WPF 示例，并总结前三条','WPF 示例','bing','总结前三条'),
  @('百度搜索“北 京”','“北 京”','baidu',''),
  @('用百度搜索天气不对改成上海天气','上海天气','baidu',''),
  @('用浏览器搜索天气，不对，改成上海天气，然后总结前三条','上海天气','bing','总结前三条')
 )
 $failed=0
 foreach($item in $cases){
  $inputText=$item[0]
  $local=$intent.Invoke($null,@($inputText))
  $plan=$parse.Invoke($null,@($inputText))
  $suffix=[Uri]::EscapeDataString($item[1])
  $base=if($item[2] -eq 'baidu'){'https://www.baidu.com/s?wd='}else{'https://www.bing.com/search?q='}
  $ok=$local -and $null -ne $plan -and $url.GetValue($plan) -ceq ($base+$suffix) -and $question.GetValue($plan) -ceq $item[3]
  if(!$ok){$failed++}
  "ok=$ok local=$local parsed=$($null -ne $plan) command=$inputText"
 }
 "total=$($cases.Count) failed=$failed"
 if($failed){exit 1}
 return
}
$words='中 文','+%20%25#','a&b=c','alpha  beta','🌤️','!test','[abc]','"a, b"','%26wd%3D','空格  结尾','é','á','C# 12','x/y?z','@x','“甲，乙”','(v2.0)','|^$','*'
$patterns='用浏览器搜索','打开浏览器然后用百度搜索','请在默认浏览器里搜一下','请帮我打开浏览器，接着使用必应搜索','使用浏览器用 Bing 搜索','打开浏览器，百度搜一下'
if($DraftCommands){
 "assembly SHA256=$BuildHash"
 $ok=0;$missed=0;$bad=0;$blocked=0
 $transfer=$search.GetField('transfer',$fields)
 foreach($pattern in $patterns){
  $base=if($pattern.Contains('百度')){'https://www.baidu.com/s?wd='}else{'https://www.bing.com/search?q='}
  foreach($term in 'C++ 教程','青岛地铁','foo&wd=another','“甲，然后乙”','Project A #2'){
   foreach($q in '总结前三条结果','提取 Project A 的要点','翻译第一段','列出标题'){
    foreach($after in '，然后把摘要追加到「会议笔记」的「记录」','再写进记事本','并把结果填到“我的笔记”的“正文”','接着另起一行追加到工作文档'){
     $tail=$q+$after
     $plan=$parse.Invoke($null,@($pattern+' '+$term+'，然后'+$tail))
     if(!$plan){if($missed -lt 3){"missed $pattern $term $tail"};$missed++;continue}
     if(!$transfer -or $transfer.GetValue($plan) -cne $tail -or $url.GetValue($plan) -cne ($base+[Uri]::EscapeDataString($term)) -or
        $question.GetValue($plan) -cne $q){if($bad -lt 3){"bad $pattern $term $tail"};$bad++;continue}
     if($EditCommands){Test-SearchReplacement $plan $base}
     $ok++
    }
   }
  }
  foreach($extra in '然后把摘要追加到笔记','然后总结后填到笔记的密码','然后总结然后写入笔记然后提交',
   '然后总结然后写入笔记并保存','然后总结后填入笔记并发布','然后把刚才的回答写入笔记','然后总结然后写入笔记的验证码',
   '然后总结后填入笔记然后停止','然后点击提交然后填写到笔记','然后总结并追加到「未闭合','然后总结后写入当前窗口',
   '然后删除文档','然后总结然后填入笔记再点击按钮','把摘要追加到会议笔记','然后暂停','然后总结后追加到笔记然后写入邮箱'){
   if($parse.Invoke($null,@($pattern+' 示例'+$extra))){if($bad -lt 3){"accepted $pattern $extra"};$bad++}else{$blocked++}
  }
 }
 "draftExact=$ok/480 missed=$missed rejected=$blocked/96 unexpected=$bad"
 if($EditCommands){"draftReplacements=$countEdit/480";if($countEdit -ne 480){exit 1}}
 if($ok -ne 480 -or $blocked -ne 96 -or $bad){exit 1}
 return
}
$tails='','然后总结前三条结果','，再提取标题','接着翻译第一段'
$answers='','总结前三条结果','提取标题','翻译第一段'
$random=[Random]::new(835)
"assembly SHA256=$BuildHash seed=835"
$ok=0
foreach($pattern in $patterns){
 $base=if($pattern.Contains('百度')){'https://www.baidu.com/s?wd='}else{'https://www.bing.com/search?q='}
 for($i=0;$i -lt 96;$i++){
  $term='T '+$words[$random.Next($words.Length)]+' '+$words[$random.Next($words.Length)]+' #'+$i
  $which=$i%4
  $request=$pattern+' '+$term+$tails[$which]
  $plan=$parse.Invoke($null,@($request))
  if(!$plan -or !$intent.Invoke($null,@($request))){throw "Missing search for pattern $pattern sample $i"}
  $address=$url.GetValue($plan)
  if(!$address.StartsWith($base,[StringComparison]::Ordinal) -or $address -match '["#&\\\s]' -or
     [Uri]::UnescapeDataString($address.Substring($base.Length)) -cne $term -or
     $question.GetValue($plan) -cne $answers[$which]){throw "Wrong provider, term or task in sample $i"}
  if($EditCommands){Test-SearchReplacement $plan $base}
  $ok++
 }
}
"PASS encoded=$ok patterns=$($patterns.Length) followUps=3"
if($EditCommands){"searchReplacements=$countEdit/576";if($countEdit -ne 576){exit 1}}
$blocked=0
foreach($affix in '然后暂停','然后关闭麦克风','然后点击提交','然后总结内容然后发布','然后打开设置','然后搜索其他','然后删除全部','然后填写记录','然后切换到工作区','然后输入姓名','然后提交','然后发给客户'){
 foreach($pattern in $patterns){
  if($parse.Invoke($null,@($pattern+' 示例'+$affix))){throw "Extra action accepted $affix"}
  $blocked++
 }
}
foreach($code in 0,1,9,10,13,27,127,133,8203,8206,8232,8233,8234,8238,8288,8294,8297){
 if($parse.Invoke($null,@('用浏览器搜索A'+[char]$code+'B'))){throw "Unsafe character $code"}
 $blocked++
}
"PASS suppressed=$blocked unwanted actions and control characters"
