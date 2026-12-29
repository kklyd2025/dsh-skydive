# Pure string properties for the exact assembly used by references.ps1.
# No app entry point, provider, user input, or model invocation.
param([Parameter(Mandatory=$true)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash)
$ErrorActionPreference='Stop'
$bytes=[IO.File]::ReadAllBytes("$PSScriptRoot/../../.scratch/reference-check/Skydive.exe")
$sha=[Security.Cryptography.SHA256]::Create()
try{
 if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -ne $BuildHash){throw 'Changed reference assembly'}
}finally{$sha.Dispose()}
$asm=[Reflection.Assembly]::Load($bytes)
$edit=$asm.GetType('Dive+TextEdit',$true)
$planType=$asm.GetType('Dive+SelectionPlan',$true)
$parse=$edit.GetMethod('Parse',[Reflection.BindingFlags]'NonPublic,Static')
$intent=$edit.GetMethod('Intent',[Reflection.BindingFlags]'NonPublic,Static')
$prepare=$edit.GetMethod('Prepare',[Reflection.BindingFlags]'NonPublic,Instance')
function Get-LocalEditPlan([string]$request,[string]$original,[int]$offset,[int]$size){
 if(!$intent.Invoke($null,@($request))){throw 'Missed intent'}
 $query=$parse.Invoke($null,@($request))
 if(!$query){throw 'Missed parse'}
 $plan=[Activator]::CreateInstance($planType,$true)
 $plan.old=$original
 $plan.offset=$offset
 $plan.length=$size
 $null=$prepare.Invoke($query,@($plan))
 return $plan
}
$passed=0
$random=[Random]::new(835)
$atoms='abc','标点，。','大小写A1','a  b','项目 A','🎯','é','á','👩‍💻','1.2+3','x[y]','先暂停然后提交'
$replacements='晴天','周五  见','等待，然后返回','a.b+$1','💡','原样保留！','登录后点击提交'
$quotePairs='“”','「」','『』',([string][char]0x2018+[char]0x2019),'""'
"assembly SHA256=$BuildHash seed=835"
for($i=0;$i -lt 100;$i++){
 $word=$atoms[$random.Next($atoms.Length)]
 $replacement=$replacements[$random.Next($replacements.Length)]
 $quotes=$quotePairs[$i%$quotePairs.Length]
 $copies=$random.Next(2,10)
 $row=(@($word)*$copies) -join ' / '
 $open=[string]$quotes[0]
 $close=[string]$quotes[1]
 $literal=$open+$replacement+$close
 $single='把选中的文字改为'+$literal
 for($j=0;$j -lt $copies;$j++){
   $at=$j*($word.Length+3)
   $expected=$row.Substring(0,$at)+$replacement+$row.Substring($at+$word.Length)
   $one=Get-LocalEditPlan $single $row $at $word.Length
   if($one.output -cne $expected -or $one.matches -ne 1 -or $one.offset -ne $at){throw "Wrong selection $i $j"}
   $passed++
 }
 $plural='在“备注”里把 '+$open+$word+$close+' 全部替换为 '+$literal
 $many=Get-LocalEditPlan $plural $row 0 0
 if($many.output -cne ((@($replacement)*$copies) -join ' / ') -or $many.matches -ne $copies){throw "Wrong replacement $i"}
}
"PASS selected=$passed all=100 quotedStyles=5 repeatedText=2..9"
$limit=Get-LocalEditPlan '把选区改成周五' ('a'*4096) 4094 2
if($limit.output.Length -ne 4096 -or !$limit.output.EndsWith('周五')){throw 'End of field'}
$all=Get-LocalEditPlan '把「a」全部替换为「b」' ('a'*4096) 0 0
if($all.output -cne ('b'*4096) -or $all.matches -ne 4096){throw 'Maximum matches'}
'PASS exact 4096-unit boundary and 4096 replacements'
