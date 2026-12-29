# Read only saved 16 kHz mono samples. No decoder, capture device or playback.
param([Parameter(Mandatory=$true)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../../.scratch").Path
$bytes=[IO.File]::ReadAllBytes("$root/reference-check/Skydive.exe")
$sha=[Security.Cryptography.SHA256]::Create()
try{
 if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -ne $BuildHash){throw 'Changed reference assembly'}
}finally{$sha.Dispose()}
$asm=[Reflection.Assembly]::Load($bytes)
$offline=$asm.GetType('Offline',$true)
$activity=$asm.GetType('Offline+Activity',$true)
$rising=$activity.GetProperty('Rising',[Reflection.BindingFlags]'NonPublic,Instance')
$level=$offline.GetMethod('PacketLevel',[Reflection.BindingFlags]'Static,NonPublic')
"assembly SHA256=$BuildHash seed=1729"
# Compare a soft interruption after a fading speaker with a stationary
# background. RMS levels only, without any microphone or recognizer.
foreach($ms in 5,10,20,25,50){
 foreach($follow in 270,1050){
  $detector=[Activator]::CreateInstance($activity,$true)
  $observed=@()
  foreach($phase in @(@(5000,270),@(200,1800),@(300,720),@(200,$follow))){
   $start=-1
   for($at=$ms;$at -le $phase[0];$at+=$ms){
    if($detector.Update($phase[1],16*$ms,$null,$null) -and $start -lt 0){$start=$at}
   }
   $observed+=$start
  }
  "tail packetMs=$ms followRms=$follow onsetMs=$($observed -join ',')"
 }
}
$cases=@('silence','knock','voice-fix/0','voice-fix/1','voice-fix/2','rc-browser/0','rc-browser/4','rc-web-search/0','rc-web-search/4','rc-revision/0','rc-revision/4')
$random=[Random]::new(1729)
$missing=0
$falseOnsets=0
$tests=0
$leads=@()
foreach($file in $cases){
 $control=$file -in 'silence','knock'
 if($control){
  $raw=[byte[]]::new(32000)
  if($file -eq 'knock'){for($i=19201;$i -lt 20480;$i+=2){$raw[$i]=8}}
 }else{
  $raw=[IO.File]::ReadAllBytes("$root/$file.pcm")
  "$file bytes=$($raw.Length) sha256=$((Get-FileHash -LiteralPath "$root/$file.pcm").Hash)"
 }
 foreach($noise in 0,480){
  $pcm=[byte[]]::new([int]([Math]::Ceiling($raw.Length/1600)*1600+102400))
  [Array]::Copy($raw,0,$pcm,38400,$raw.Length)
  if($noise){
   for($k=0;$k -lt $pcm.Length;$k+=2){
    $value=[Math]::Max(-32768,[Math]::Min(32767,[BitConverter]::ToInt16($pcm,$k)+$random.Next(-480,481)))
    $pcm[$k]=$value -band 255
    $pcm[$k+1]=($value -shr 8) -band 255
   }
  }
  # Compare the entire padded waveform with the independent .NET replay,
  # including every random draw consumed by the preceding test cases.
  if($file -eq 'rc-web-search/0'){
   $sha=[Security.Cryptography.SHA256]::Create()
   try{"noise=$noise bytes=$($pcm.Length) sha256=$([BitConverter]::ToString($sha.ComputeHash($pcm)).Replace('-',''))"}
   finally{$sha.Dispose()}
  }
  foreach($ms in 10,20,50){
   $n=$ms*32
   $engine=[Activator]::CreateInstance($activity,$true)
   $argsLevel=[object[]]::new(2)
   $argsLevel[0]=[byte[]]::new($n)
   $first=-1;$possible=-1;$lead=-1;$knocks=0;$longest=0;$events=0
   for($i=0;$i+$n -le $pcm.Length;$i+=$n){
    [Array]::Copy($pcm,$i,$argsLevel[0],0,$n)
    $rms=$level.Invoke($null,$argsLevel)
    $time=$i/32+$ms
    $started=$engine.Update($rms,$n/2,$null,$null)
    if($rising.GetValue($engine)){
     if($possible -eq -1){$possible=$time}
    }else{
     if($started){
      $events++
      if($first -eq -1){
       $first=$time-1200
       $lead=$time-$possible
       if(!$control){$leads+=$lead}
      }
     }elseif($possible -ne -1){$knocks++;$longest=[Math]::Max([int]$longest,[int]($time-$possible))}
     $possible=-1
    }
   }
   $tests++
   if($control -and $events){$falseOnsets++}
   if(!$control -and !$events){$missing++}
   "case=$file noise=$noise packetMs=$ms onsetMs=$first leadMs=$lead onsets=$events shortBursts=$knocks maxShortHoldMs=$longest"
  }
 }
}
$stats=$leads | Measure-Object -Minimum -Maximum
"tests=$tests speech=$($stats.Count) missed=$missing controlOnsets=$falseOnsets minLead=$($stats.Minimum) maxLead=$($stats.Maximum)"
if($falseOnsets -or $missing){exit 1}
