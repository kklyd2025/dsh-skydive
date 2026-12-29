param([ValidateSet('basic','extended','negative','mic','stop','boundary','probe','contrast','controls','lifetime')][string]$Suite='basic',[switch]$Paced,[ValidateRange(1,2000)][int]$Rounds,[switch]$StopExperiment,[switch]$CaptureQueue,[ValidateSet(5,10,25,50)][int]$PacketMs=50,[ValidateRange(1,32)][int]$BlasThreads,[ValidateRange(1,4096)][int]$StartRound=1,[string]$Cases,
      [switch]$MaskStopPartial,[ValidateSet('Enabled','Baseline','Conflict')][string]$ReviewMode='Enabled',[switch]$MaskMuteFinal,[switch]$MaskStopFinal,[switch]$TraceControls,[switch]$ResetDecoder,[switch]$DecoderWorker,[switch]$WorkerFaults,
      [ValidateSet('我的麦克风','我安定麦克风','的麦克风')][string]$MuteFragment='我的麦克风',[switch]$MuteProbe,[switch]$MaskStopPrefix,[switch]$BasicStops,[switch]$TraceNavigation,[switch]$NaturalNavigation,[switch]$SegmentResult,[switch]$PrimeDecoder,[switch]$CorrectionGaps,
      [ValidateRange(1,80)][int]$PrimeFrames=1,[switch]$NaturalFirst,[switch]$KeepPrimed,
      [ValidateSet('Envelope','Spectrum','Mild','Light')][string]$NoiseTrial,[switch]$CorrectionProbe,[switch]$SkipCorrectionReview,[switch]$CorrectionPhrases,[switch]$PacketTiming,[switch]$StopSegment,
      [hashtable]$BatchBuild,[switch]$ShortMutePhrases,[switch]$NearMutePhrases,[switch]$BrowserPhrases,[switch]$BrowserNatural,[switch]$TestIdle,[switch]$TestBoundary,[switch]$WebPhrases,
      [ValidatePattern('^[A-F0-9]{64}$')][string]$WebBuildHash,[ValidatePattern('^[A-F0-9]{64}$')][string]$WebDriverHash,
      [ValidateSet('natural','trial')][string]$WebTiming)
$ErrorActionPreference='Stop'
if(($WebBuildHash -or $WebDriverHash -or $WebTiming) -and !$WebPhrases){throw 'This build is for web replay only'}
if($WebDriverHash -and !$WebBuildHash){throw 'Driver reuse requires an application hash'}
if($WebTiming -and (!$CaptureQueue -or ($WebBuildHash -and !$WebDriverHash))){throw 'Timing requires queued capture and both hashes for reuse'}
if($WebPhrases){
 $extra=@($PSBoundParameters.Keys | Where-Object {$_ -notin 'Suite','Cases','DecoderWorker','BlasThreads','CaptureQueue','WebPhrases','WebBuildHash','WebDriverHash','WebTiming'})
 if($extra.Count -or $Suite -ne 'extended' -or !$Cases -or !$DecoderWorker -or $BlasThreads -ne 1){
  throw 'WebPhrases requires selected extended worker cases and one BLAS thread without experiments'
 }
}
$diagnostics=$null -ne $BatchBuild -and $BatchBuild.Diagnostics
$compareBrowser=$null -ne $BatchBuild -and $BatchBuild.BrowserLatency
$reviewEndpoints=$null -ne $BatchBuild -and $BatchBuild.EndpointReview
$reviewStationary=$null -ne $BatchBuild -and $BatchBuild.StationaryReview
if(($TestBoundary -and !$reviewStationary) -or ($reviewStationary -and
   (!$Cases -or !$DecoderWorker -or !$TraceNavigation -or $Suite -notin 'basic','mic' -or
    ($Suite -eq 'basic' -and !$CaptureQueue) -or $StopSegment -or $NoiseTrial -or $TestIdle))){
 throw 'Stationary interval comparison requires selected unmodified control and mention fixtures'
}
if(($TestIdle -and (!$reviewEndpoints -or $Suite -notin 'basic','mic')) -or
   ($reviewEndpoints -and (!$Cases -or !$DecoderWorker -or !$TraceNavigation -or $NoiseTrial -or $PacketTiming))){
 throw 'Idle filtering is only available inside the offline endpoint comparison'
}
if(($BrowserNatural -and !$compareBrowser) -or ($compareBrowser -and (!$BrowserPhrases -or !$PacketTiming))){
 throw 'Browser endpoint comparison requires the timed browser batch'
}
if($diagnostics -and (!$DecoderWorker -or !$TraceNavigation -or
   (!$WorkerFaults -and (!$CaptureQueue -or !$Cases -or $Suite -notin 'basic','extended')) -or
   $StopSegment -or $PrimeDecoder -or $SegmentResult -or $NoiseTrial -or $NaturalNavigation -or $NaturalFirst)){
 throw 'Decoder diagnostic batch requires fault checks or selected traced queue fixtures'
}
if($WorkerFaults -and (!$DecoderWorker -or $Suite -ne 'lifetime' -or $Rounds)){throw 'Use -Suite lifetime -DecoderWorker -WorkerFaults alone'}
if($DecoderWorker -and $Suite -notin 'basic','mic','extended','negative','controls','lifetime','stop'){throw 'Unsupported decoder worker suite'}
if($DecoderWorker -and ($StopExperiment -or $MuteProbe)){throw 'Native diagnostics use a local decoder'}
if($ResetDecoder -and $Suite -ne 'contrast'){throw 'ResetDecoder is an offline comparison only'}
if($NoiseTrial -and (!$Cases -or $Suite -notin 'contrast','basic','extended','mic','negative','stop' -or $ResetDecoder -or $StopExperiment -or $MaskStopPartial -or $MaskMuteFinal -or $MaskStopFinal -or $PrimeDecoder -or $NaturalFirst -or $SegmentResult)){
 throw 'Use a noise trial on unmodified selected fixtures only'
}
if($Suite -eq 'lifetime'){
 if($Cases -or $Paced -or $CaptureQueue -or $StopExperiment -or $Rounds -gt 32){throw 'Lifetime uses 1..32 offline load and release cycles'}
 if(!$Rounds){$Rounds=4}
}
if($Suite -notin 'stop','boundary' -and $PacketMs -ne 50){throw 'PacketMs applies only to stop and boundary'}
if($Suite -eq 'boundary'){
 if($Paced -or $CaptureQueue -or $Rounds){throw 'Boundary uses fast PCM and named cases'}
 if(!$Cases){$Cases='1,2,3,4,5,6,7'}
}
if($Suite -eq 'probe' -and (!$Cases -or $Paced -or $CaptureQueue -or $StopExperiment)){
 throw 'Probe requires selected basic stop samples and runs offline only'
}
if($Suite -eq 'contrast' -and (!$Cases -or $Paced -or $CaptureQueue -or $StopExperiment)){
 throw 'Contrast requires selected basic controls and runs offline only'
}
if($Suite -eq 'controls' -and (!$Cases -or $Paced -or $CaptureQueue -or $StopExperiment)){
 throw 'Controls requires selected stop or mute fixtures and uses its own paced queue'
}
if($MaskStopPrefix){$MaskStopPartial=$true}
if($MaskStopFinal -and (!$BasicStops -or $MaskStopPartial)){throw 'MaskStopFinal requires -Suite stop -BasicStops and genuine partials'}
if($BasicStops -and ($Suite -ne 'stop' -or !$Cases -or $CaptureQueue -or $Paced -or $StopExperiment -or $MaskStopPrefix -or
    ($MaskStopPartial -and $ReviewMode -ne 'Conflict'))){
 throw 'BasicStops requires -Suite stop with selected basic stop numbers. Only Conflict injection is supported.'
}
if($MaskStopPartial -and !$BasicStops -and ($Suite -ne 'basic' -or !$Cases -or !$CaptureQueue -or $StopExperiment)){
 throw 'MaskStopPartial requires selected basic capture queue cases only'
}
if(!$MaskStopPartial -and $PSBoundParameters.ContainsKey('ReviewMode')){throw 'ReviewMode requires MaskStopPartial'}
if(!$MaskMuteFinal -and $PSBoundParameters.ContainsKey('MuteFragment')){throw 'MuteFragment requires MaskMuteFinal'}
if($MaskMuteFinal -and ($Suite -ne 'basic' -or !$Cases -or !$CaptureQueue -or $StopExperiment -or $MaskStopPartial)){
 throw 'MaskMuteFinal requires selected basic capture queue cases only'
}
if($Suite -ne 'basic' -and $StartRound -ne 1){throw 'StartRound applies only to the basic suite'}
if($Suite -eq 'basic' -and !$Cases){
 $length=if($Rounds){$Rounds}else{120}
 if($StartRound+$length-1 -gt 4096){throw 'Basic replay ends after fixture 4096'}
}
if($NaturalNavigation -and !$TraceNavigation){throw 'NaturalNavigation requires TraceNavigation'}
if($NaturalFirst -and (!$TraceNavigation -or !$DecoderWorker -or !$CaptureQueue -or $NaturalNavigation -or $SegmentResult -or $PrimeDecoder)){
 throw 'NaturalFirst requires a traced decoder queue without another alternative'
}
if($PrimeFrames -ne 1 -and !$PrimeDecoder){throw 'PrimeFrames requires PrimeDecoder'}
if($KeepPrimed -and !$PrimeDecoder){throw 'KeepPrimed requires PrimeDecoder'}
if($CorrectionGaps -and (!$TraceNavigation -or !$DecoderWorker -or $Suite -ne 'extended' -or !$Cases -or $Cases.Split(',').Length -ne 5)){
 throw 'CorrectionGaps requires traced decoder worker and five extended correction cases'
}
if($SkipCorrectionReview -and (!$CorrectionGaps -or $CorrectionProbe -or $NoiseTrial)){throw 'Compare only the correction review on gap cases'}
if($CorrectionPhrases -and (!$TraceNavigation -or !$DecoderWorker -or $Suite -ne 'extended' -or $CorrectionGaps -or $CorrectionProbe -or $NoiseTrial -or $NaturalNavigation)){
 throw 'CorrectionPhrases uses only traced extended decoder cases'
}
if($BrowserPhrases -and ($ShortMutePhrases -or $NearMutePhrases -or $StopSegment -or $CorrectionPhrases -or
   $CorrectionGaps -or $CorrectionProbe -or $NoiseTrial -or $NaturalNavigation -or !$TraceNavigation -or
   !$DecoderWorker -or $Suite -ne 'extended' -or !$Cases)){throw 'Use selected browser clips with the traced decoder'}
if($NearMutePhrases -and ($ShortMutePhrases -or $Paced -or $CaptureQueue)){throw 'Use isolated near-mute clips in fast mode'}
if(($ShortMutePhrases -or $NearMutePhrases) -and (!$TraceNavigation -or !$DecoderWorker -or $Suite -ne 'extended' -or !$Cases -or $CorrectionPhrases -or $CorrectionGaps -or $CorrectionProbe -or $NoiseTrial -or $NaturalNavigation)){
 throw 'ShortMutePhrases uses only traced extended decoder cases'
}
if(($PrimeDecoder -or $SegmentResult) -and (!$TraceNavigation -or !$DecoderWorker -or $NaturalNavigation -or
    !$CaptureQueue -or $Suite -ne 'basic' -or ($PrimeDecoder -and $SegmentResult))){
 throw 'Compare one decoder alternative on traced high-noise navigation fixtures only'
}
if($TraceNavigation){$TraceControls=$true}
if($StopSegment -and !$PacketTiming){throw 'StopSegment requires per-packet timing'}
if($PacketTiming -and (!$TraceNavigation -or !$DecoderWorker -or !$CaptureQueue -or ($Suite -ne 'basic' -and !$BrowserPhrases) -or $NoiseTrial -or $PrimeDecoder -or $SegmentResult -or $NaturalNavigation -or $NaturalFirst)){
 throw 'PacketTiming requires basic or browser traced queue cases and the unmodified worker'
}
if($CorrectionProbe -and (!$TraceNavigation -or !$DecoderWorker -or $Suite -ne 'extended' -or $Paced -or $CaptureQueue -or $NoiseTrial -or $NaturalNavigation)){
 throw 'CorrectionProbe requires non-paced traced extended decoder cases'
}
if($TraceControls -and !($diagnostics -and $WorkerFaults) -and (!$Cases -or ($Suite -notin 'basic','mic','extended' -and !($null -ne $BatchBuild -and $Suite -in 'stop','controls')) -or $MaskStopPartial -or $MaskMuteFinal -or $StopExperiment -or $MuteProbe)){
 throw 'Tracing requires selected, unmodified basic, extended or microphone fixtures'
}
if($MuteProbe -and (!$Cases -or $Suite -notin 'basic','mic' -or $Paced -or $CaptureQueue -or $StopExperiment)){
 throw 'MuteProbe requires selected basic mute or mic controls and runs offline only'
}
if($Cases){
 if($Rounds -or $StartRound -ne 1 -or $Cases -notmatch '^[0-9]+(,[0-9]+)*$'){
  throw 'Cases takes comma-separated round numbers instead of Rounds and StartRound'
 }
 $numbers=[int[]]($Cases.Split(','))
 $last=0
 foreach($number in $numbers){
  if($CorrectionGaps -and $number%12 -ne 9){throw 'Select the extended navigation correction only'}
  if(($SegmentResult -or $PrimeDecoder) -and $number%12 -ne 11){throw 'Only high-noise navigation fixtures'}
  if($number -le $last -or $number -gt 4096){throw 'Cases must increase from 1 to 4096'}
  if($Suite -eq 'boundary' -and $number -gt 7){throw 'Boundary case must be 1..7'}
  if(($Suite -eq 'probe' -or $BasicStops) -and ($number-1)%3 -ne 0){throw 'Select stop rounds from the basic set'}
  if($Suite -eq 'contrast' -and ($number-1)%12 -notin 9,11){throw 'Select high-noise stop or mute samples'}
  if($Suite -eq 'controls' -and $number%3 -eq 2){throw 'Only stop or mute samples can reach the hidden controller'}
  if(($MaskStopPartial -or $MaskStopFinal) -and ($number-1)%12 -ne 9){throw 'Select stop samples with noise 480'}
  if($MaskMuteFinal -and $number%12 -ne 0){throw 'Select mute samples with noise 480'}
  if($MuteProbe -and $Suite -eq 'basic' -and $number%3 -ne 0){throw 'Select mute samples only'}
  $last=$number
 }
 $Rounds=$numbers.Length
}
# Keep the diagnostic pipe extension identical for both ends in all three
# processes, including the normal restart after a simulated worker failure.
if($diagnostics -or $reviewStationary){$PacketTiming=$true}
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$stamp=Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$scratch=Get-Item -LiteralPath "$root/.scratch" -Force
if($scratch.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Expected project-local scratch directory'}
$buildName="isolated-$stamp"
# Never reuse a pre-existing directory, even on a timestamp collision.
$work=(New-Item -ItemType Directory -Path (Join-Path $scratch.FullName $buildName) -ErrorAction Stop).FullName
$old=$env:TEMP,$env:TMP
try {
 $env:TEMP=$env:TMP=$work
 $model=(Resolve-Path "$root/.scratch/voice-fix/*/vosk-cn-022").Path
 if(!(Test-Path "$model/libvosk.dll")){throw 'Missing fixture engine'}
 Copy-Item "$root/windows/*.cs","$root/windows/checks/*.cs","$root/windows/Guide.xaml","$root/build.ps1" $work
 if($WebPhrases){Copy-Item "$PSScriptRoot/ReferenceReplay.cs","$PSScriptRoot/GridReplay.cs" $work}
 if($WebTiming){
  Copy-Item "$PSScriptRoot/SearchTiming.cs" $work
  foreach($unit in 'Offline','LiveSpeech'){
   $path="$work/$unit.cs"
   $code=[IO.File]::ReadAllText($path)
   $hooks=@{'navigationTail.Reset();'='navigationTail.Reset();searchTrial.ClearSearch();'}
   if($unit -eq 'Offline'){
    $hooks['internal sealed class NavigationTail {']='internal sealed partial class NavigationTail {'
    $hooks['if(recoveredEpoch!=backlogEpoch)blocked=true;']='if(!SearchOnly&&recoveredEpoch!=backlogEpoch)blocked=true;'
    $hooks['// A revision, competing prefix']='if(SearchOnly)return SearchDue(word,prior,rms,peak,count); // A revision, competing prefix'
    $key='if(state==0&&latched&&stopTail.Matched'
    $hooks[$key]='if(!noiseEndpoint&&!navigationEndpoint)TrySearchEnd(onset,ref state,ref text,stamp,queue,arrival,rms,peak,samples.Length/2);'+$key
    $hooks['navigationTail.ObserveFinal(current,!natural&&!stopSegment,']='navigationTail.ObserveFinal(current,!natural&&!stopSegment&&SearchTiming==null,'
   }
   foreach($entry in $hooks.GetEnumerator()){
    if($code.IndexOf($entry.Key) -lt 0 -or $code.IndexOf($entry.Key) -ne $code.LastIndexOf($entry.Key)){throw "Search timing anchor changed $($entry.Key)"}
    $code=$code.Replace($entry.Key,$entry.Value)
   }
   [IO.File]::WriteAllText($path,$code)
  }
 }
 if($compareBrowser){
  # Both processes use identical instrumented binaries and the same PCM.
  $file=Join-Path $work 'Browser.cs'
  $code=[IO.File]::ReadAllText($file)
  $hook='internal static bool BrowserEndpoint(string text){'
  if($code.IndexOf($hook) -lt 0 -or $code.IndexOf($hook) -ne $code.LastIndexOf($hook)){throw 'Browser endpoint hook changed'}
  $code=$code.Replace($hook,$hook+'if(Environment.GetEnvironmentVariable("SKYDIVE_BENCH_BROWSER_NATURAL")=="1")return false;')
  [IO.File]::WriteAllText($file,$code)
 }
 if($null -ne $BatchBuild){
  Copy-Item "$PSScriptRoot/StopDispatch.cs","$PSScriptRoot/ControlDispatch.cs","$root/Bar.xaml" $work
 }elseif($Suite -eq 'stop'){Copy-Item "$PSScriptRoot/StopDispatch.cs","$root/Bar.xaml" $work}
 elseif($Suite -eq 'controls'){Copy-Item "$PSScriptRoot/ControlDispatch.cs","$root/Bar.xaml" $work}
 if($DecoderWorker){
  Copy-Item "$PSScriptRoot/WorkerStats.cs" $work
  if($WorkerFaults -or $diagnostics){
   Copy-Item "$PSScriptRoot/WorkerFaults.cs" $work
   $code=Join-Path $work 'DecoderWorker.cs'
   $src=[IO.File]::ReadAllText($code)
   $anchor='try{engine.Load();}'
   if($src.IndexOf($anchor) -lt 0 -or $src.IndexOf($anchor) -ne $src.LastIndexOf($anchor)){throw 'Worker probe anchor changed'}
   [IO.File]::WriteAllText($code,$src.Replace($anchor,'if(FaultReply(input,output))return 17;'+$anchor))
  }elseif($Suite -eq 'lifetime'){
   Copy-Item "$PSScriptRoot/VoiceLifetime.cs" $work
   $offline=Join-Path $work 'Offline.cs'
   $src=[IO.File]::ReadAllText($offline)
   $phases=[ordered]@{
    'portable=SpeechAssets.Portable;'='start'
    'if(!loaded.Value)throw'='verify'
    'model=vosk_model_new(ModelPathBytes(ModelDir));'='library'
    'rec=vosk_recognizer_new(model,16000);'='model'
    'var preparing=System.Diagnostics.Stopwatch.StartNew();'='recognizer'
    'ParserSetupMs=preparing.ElapsedMilliseconds;'='parser'
   }
   foreach($item in $phases.GetEnumerator()){
    if($src.IndexOf($item.Key) -lt 0 -or $src.IndexOf($item.Key) -ne $src.LastIndexOf($item.Key)){throw "Worker load anchor changed $($item.Value)"}
    $src=$src.Replace($item.Key,'LoadStage("'+$item.Value+'");'+$item.Key)
   }
   [IO.File]::WriteAllText($offline,$src)
   $code=Join-Path $work 'DecoderWorker.cs'
   $src=[IO.File]::ReadAllText($code)
   $report=@{
    'output.Write(engine.ParserSetupMs);'='output.Write(engine.LoadTrace);'
    'owner.ParserSetupMs=output.ReadInt64();'='owner.LoadTrace=output.ReadString();'
   }
   foreach($item in $report.GetEnumerator()){
    if($src.IndexOf($item.Key) -lt 0 -or $src.IndexOf($item.Key) -ne $src.LastIndexOf($item.Key)){throw 'Worker load report anchor changed'}
    $src=$src.Replace($item.Key,$item.Key+$item.Value)
   }
   [IO.File]::WriteAllText($code,$src)
  }
 }
 if($Suite -eq 'lifetime' -and !$DecoderWorker){
  Copy-Item "$PSScriptRoot/VoiceLifetime.cs" $work
  $offline=Join-Path $work 'Offline.cs'
  $src=[IO.File]::ReadAllText($offline)
  $phases=[ordered]@{
   'if(!loaded.Value)throw'='verified'
   'model=vosk_model_new(ModelPathBytes(ModelDir));'='library'
   'rec=vosk_recognizer_new(model,16000);'='model'
   'if(model!=IntPtr.Zero)vosk_model_free(model);'='recognizerFreed'
  }
  foreach($item in $phases.GetEnumerator()){
   if($src.IndexOf($item.Key) -lt 0 -or $src.IndexOf($item.Key) -ne $src.LastIndexOf($item.Key)){throw "Lifetime anchor changed $($item.Value)"}
   $src=$src.Replace($item.Key,'LifetimePhase("'+$item.Value+'");'+$item.Key)
  }
  [IO.File]::WriteAllText($offline,$src)
 }
 if($Suite -eq 'boundary'){Copy-Item "$PSScriptRoot/StopBoundary.cs" $work}
 if($Suite -eq 'probe'){Copy-Item "$PSScriptRoot/StopProbe.cs" $work}
 if($TraceControls){
  # Observe the existing decode and review calls. Never request another pass.
  $offline=Join-Path $work 'Offline.cs'
  $src=[IO.File]::ReadAllText($offline)
  $hooks=[ordered]@{
    'int silentSamples;'='int silentSamples;public string ControlTrace; void TraceControl(string stage,string word,int n,double score){ControlTrace+=(ControlTrace==null?"":"|")+stage+":"+(String.IsNullOrEmpty(word)?"-":word)+"/"+n+"/"+score.ToString("F4",System.Globalization.CultureInfo.InvariantCulture);}'
    'bool noiseEndpoint=state==0'='if(state==1)TraceControl("decoder",text,scoredWords,confidence);bool noiseEndpoint=state==0'
    'text=FinishPacket();'='{text=FinishPacket();TraceControl(navigationEndpoint?"navigation":"endpoint",text,scoredWords,confidence);}'
    'var review=ReviewShortAudio();'='var review=ReviewShortAudio();TraceControl("short",review.Text,review.Words,review.Score);'
    'var review=ReviewShortAudio(true);'='var review=ReviewShortAudio(true);TraceControl("mute",review.Text,review.Words,review.Score);'
    'text=ReviewShortAudio().Control(text,confidence);'='{var timer=System.Diagnostics.Stopwatch.StartNew();var reviewed=ReviewShortAudio();text=reviewed.Control(text,confidence);TraceControl("noun",reviewed.Text,reviewed.Words,reviewed.Score);TraceControl("nounMs","ms",recentSize/32,timer.ElapsedMilliseconds);}'
  }
  if($TraceNavigation){
   if($reviewStationary){
    $gapSource=[IO.File]::ReadAllText("$PSScriptRoot/StationaryGap.cs")
    $tag='var noiseResult=FinishPacket();'
    if($gapSource.IndexOf($tag) -lt 0 -or $gapSource.IndexOf($tag) -ne $gapSource.LastIndexOf($tag)){throw 'Blank endpoint hook changed'}
    [IO.File]::WriteAllText("$work/StationaryGap.cs",$gapSource.Replace($tag,$tag+'TraceControl("blank",noiseResult,scoredWords,confidence);'))
    $hooks['if(reset!=InputReset.None)ResetInput(reset);']='if(reset!=InputReset.None){stationary.Reset();ResetInput(reset);}'
    $hooks['if(portable)samples=speechFilter.Apply(samples,rms,peak,LearnBackground());']='if(portable&&!CheckStationary(samples,rms,peak,stamp,generation,queue,arrival))return;if(portable)samples=speechFilter.Apply(samples,rms,peak,LearnBackground());'
    $hooks['if(portable&&state==1)ForgetCorrection();']='if(portable&&state==1){stationary.Arm(Environment.GetEnvironmentVariable("SKYDIVE_BENCH_BOUNDARY")=="1"&&natural&&text.Length>0&&!activity.Talking&&!CatchingUp,rms,peak,BacklogEpoch,arrival);ForgetCorrection();}'
   }
   if($reviewEndpoints){
    Copy-Item "$PSScriptRoot/IdleBackground.cs" $work
    $hooks['if(reset!=InputReset.None)ResetInput(reset);']='if(reset!=InputReset.None){waitingIdle=false;ResetInput(reset);}'
    $hooks['if(portable)samples=speechFilter.Apply(samples,rms,peak,LearnBackground());']='bool idle=portable&&TestBackground(samples,rms,peak);if(portable)samples=speechFilter.Apply(samples,rms,peak,LearnBackground());if(idle)return;'
    $hooks['if(portable&&state==1)ForgetCorrection();']='if(portable&&state==1){TestIdleStart(natural,text,rms,peak);ForgetCorrection();}'
   }
   $checkFile=Join-Path $work 'CorrectionReview.cs'
   $checkCode=[IO.File]::ReadAllText($checkFile)
   $checkCall='var review=ReviewShortAudio(false,true);'
   if(!$checkCode.Contains($checkCall)){throw 'Correction review trace anchor changed'}
   $checkTrace='var watch=System.Diagnostics.Stopwatch.StartNew();'+$checkCall+'TraceControl("correction",review.Text,review.Words,review.Score);TraceControl("reviewMs","ms",recentSize/32,watch.ElapsedMilliseconds);TraceControl("shift","ms",prefixBytes/32,backgroundRms);'
   [IO.File]::WriteAllText($checkFile,$checkCode.Replace($checkCall,$checkTrace))
   if($DecoderWorker){
    # Only this disposable pair speaks the diagnostic extension. Measure
    # native finalization separately from JSON conversion and round trip.
    $hooks['string FinishPacket(){']='long nativeMs,jsonMs;string wordScores;string FinishPacket(){'
    $hooks['confidence=0;scoredWords=0;']='wordScores="";confidence=0;scoredWords=0;'
    $hooks['lowest=Math.Min(lowest,value);']='lowest=Math.Min(lowest,value);IJsonValue label;if(word.TryGetValue("word",out label))wordScores+=(wordScores.Length>0?",":"")+label.GetString()+"~"+value.ToString("F4",System.Globalization.CultureInfo.InvariantCulture);'
    $call='var answer=vosk_recognizer_final_result(rec);'
    $native=if($SegmentResult){'var answer=vosk_recognizer_result(rec);'}else{$call}
    if($StopSegment){
     $native='var segment=previous=="停止";var answer=segment?vosk_recognizer_result(rec):vosk_recognizer_final_result(rec);'
    }
    $hooks[$call]='var clock=System.Diagnostics.Stopwatch.StartNew();'+$native+'nativeMs=clock.ElapsedMilliseconds;clock.Restart();'
    $hooks['return Decode(answer,true);']='var word=Decode(answer,true);jsonMs=clock.ElapsedMilliseconds;return word;'
    $workerFile=Join-Path $work 'DecoderWorker.cs'
    $content=[IO.File]::ReadAllText($workerFile)
    $extras=[ordered]@{
     'WriteAnswer(output,1,result,engine.scoredWords,engine.confidence);'='output.Write(engine.wordScores??"");output.Write(engine.nativeMs);output.Write(engine.jsonMs);'
     'WriteAnswer(output,state,result,engine.scoredWords,engine.confidence);'='if(state==1)output.Write(engine.wordScores??"");'
     'string text=answers.ReadText(output,state);'='if(state==1&&(operation==Operation.Final||operation==Operation.Packet))owner.TraceControl("words",output.ReadString(),words,score);if(operation==Operation.Final)owner.TraceControl("timing","nativeMs",(int)output.ReadInt64(),output.ReadInt64());'
    }
    if($PacketTiming){
     # Only this temporary pair adds three int32 durations to packet replies.
     # Use packet indices rather than wall-clock submission for PCM position.
     $hooks['string DecodePacket(byte[] samples,out int state){']='int acceptMs,resultMs,parseMs;public int TimedPackets;string DecodePacket(byte[] samples,out int state){'
     $hooks['var pinned=GCHandle.Alloc(samples,GCHandleType.Pinned);']='var elapsedPacket=System.Diagnostics.Stopwatch.StartNew();var pinned=GCHandle.Alloc(samples,GCHandleType.Pinned);'
     $hooks['return Decode(state==1?vosk_recognizer_result(rec):vosk_recognizer_partial_result(rec),state==1);']='acceptMs=(int)elapsedPacket.ElapsedMilliseconds;elapsedPacket.Restart();var pointer=state==1?vosk_recognizer_result(rec):vosk_recognizer_partial_result(rec);resultMs=(int)elapsedPacket.ElapsedMilliseconds;elapsedPacket.Restart();var parsed=Decode(pointer,state==1);parseMs=(int)elapsedPacket.ElapsedMilliseconds;return parsed;'
     $extras['WriteAnswer(output,state,result,engine.scoredWords,engine.confidence);']+='output.Write(engine.acceptMs);output.Write(engine.resultMs);output.Write(engine.parseMs);'
     $extras['Begin(operation);']='var packetClock=Stopwatch.StartNew();'
     if($StopSegment){
      $extras['var result=engine.DecodeNative(pcm,length,out state);']='engine.previous=state==0?result:"";'
      $extras['var result=engine.FinishPacket();']='engine.previous="";'
     }
     $extras['string text=answers.ReadText(output,state);']+='if(operation==Operation.Packet){int accept=output.ReadInt32(),fetch=output.ReadInt32(),parse=output.ReadInt32(),total=(int)packetClock.ElapsedMilliseconds;int index=++owner.TimedPackets;if(total>=50||index==1)owner.TraceControl("packetMs",index+"-"+accept+"-"+fetch,parse,total);}'
    }
    if($PrimeDecoder){
     if(!$content.Contains('try{engine.Load();}')){throw 'Prime hook changed'}
     $reset=if($KeepPrimed){''}else{'engine.ResetRecognizer();'}
     $content=$content.Replace('try{engine.Load();}',"try{engine.Load();int s;var silence=new byte[1600];for(int i=0;i<$PrimeFrames;i++)engine.DecodePacket(silence,out s);engine.FinishPacket();engine.ForgetPartial();$reset}")
    }
    foreach($item in $extras.GetEnumerator()){
     if($content.IndexOf($item.Key) -lt 0 -or $content.IndexOf($item.Key) -ne $content.LastIndexOf($item.Key)){throw 'Decoder duration hook changed'}
     $content=$content.Replace($item.Key,$item.Key+$item.Value)
    }
    [IO.File]::WriteAllText($workerFile,$content)
   }
   if($NaturalNavigation){
    $hooks['bool navigationEndpoint=state==0&&portable&&']='bool navigationEndpoint=state==0&&portable&&UseNavigationTail()&&'
    $hooks['readonly NavigationTail navigationTail=']='static bool UseNavigationTail(){return false;}readonly NavigationTail navigationTail='
   }
   if($NaturalFirst){
    $hooks['bool navigationEndpoint=state==0&&portable&&']='if(state==1&&text.Length>0)seenNatural=true;bool navigationEndpoint=state==0&&portable&&seenNatural&&'
    $hooks['readonly NavigationTail navigationTail=']='bool seenNatural;readonly NavigationTail navigationTail='
   }
   $hooks['(queue==null||queue.ReadyForEndpoint(arrival)))&&!CatchingUp){']='(queue==null||queue.ReadyForEndpoint(arrival)))&&!CatchingUp){var elapsed=System.Diagnostics.Stopwatch.StartNew();'
   $hooks['if(navigationEndpoint&&!Dive.EndpointInterrupt(text)']='TraceControl("finishMs",text,(int)elapsed.ElapsedMilliseconds,confidence);if(navigationEndpoint&&!Dive.EndpointInterrupt(text)'
   $hooks['double floor;']='double floor; public string State(){return (blocked?"x":started?"v":"n")+(learned/16)+"/"+(age/16)+"/"+(int)floor+"/"+(tail/16);}'
   $hooks['if(state==0&&latched&&stopTail.Matched']='if(onset||text!=previous||navigationEndpoint||state==1)TraceControl(navigationTail.State()+(onset?"+":""),text,peak,rms);if(state==0&&latched&&stopTail.Matched'
  }
  foreach($item in $hooks.GetEnumerator()){
   $count=if($item.Key -eq 'text=FinishPacket();'){4}else{1}
   if([regex]::Matches($src,[regex]::Escape($item.Key)).Count -ne $count){throw "Control trace anchor changed $($item.Key)"}
   $src=$src.Replace($item.Key,$item.Value)
  }
  [IO.File]::WriteAllText($offline,$src)
 }
 if($CorrectionProbe -or $SkipCorrectionReview){
  $offline=Join-Path $work 'Offline.cs'
  $src=[IO.File]::ReadAllText($offline)
  $key='verifiedCorrection=TryCorrection(text,stamp,queue,arrival);'
  if(!$src.Contains($key)){throw 'Correction comparison anchor changed'}
  [IO.File]::WriteAllText($offline,$src.Replace($key,'verifiedCorrection=false;'))
 }
 if($CorrectionProbe){
  # Diagnostic only. Use the isolated review channel on every final and
  # record its result, without rewriting any primary text or confidence.
  $offline=Join-Path $work 'Offline.cs'
  $src=[IO.File]::ReadAllText($offline)
  $anchor='if(portable&&state==1)ForgetAudio();'
  $grammar=[regex]::Match($src,'const string muteWords=.*?;').Value
  if(!$grammar -or $src.IndexOf($anchor) -lt 0 -or $src.IndexOf($anchor) -ne $src.LastIndexOf($anchor)){throw 'Correction probe anchor changed'}
  $phrases='不 对 改 成','不 对 改为','不 对 换 成','说 错 了','不要','别','停止','取消','点击','输入','搜索','删除','保存','发送','打开 设置','打开 帮助','打开 主页','打开 首页','向上 滚动','向下 滚动','[unk]'
  $encoded=($phrases | ConvertTo-Json -Compress).Replace('"','\"')
  $src=$src.Replace($grammar,'const string muteWords="'+$encoded+'";')
  $probe='if(portable&&state==1&&text.Length>0){var watch=System.Diagnostics.Stopwatch.StartNew();var check=ReviewShortAudio(true);TraceControl("check",check.Text,check.Words,check.Score);TraceControl("cost","ms",recentSize/32,watch.ElapsedMilliseconds);}'
  [IO.File]::WriteAllText($offline,$src.Replace($anchor,$probe+$anchor))
 }
 if($NoiseTrial -or $Suite -eq 'contrast'){
  $offline=Join-Path $work 'Offline.cs'
  $src=[IO.File]::ReadAllText($offline)
  $key='if(portable)samples=speechFilter.Apply(samples,rms,peak,LearnBackground());'
  if($src.IndexOf($key) -lt 0 -or $src.IndexOf($key) -ne $src.LastIndexOf($key)){throw 'Noise trial anchor changed'}
  $call=''
  if($NoiseTrial){
   Copy-Item "$PSScriptRoot/NoiseTrial.cs" $work
   $call=if($Suite -eq 'contrast'){'if(portable&&reduceIdle)'}else{'if(portable)'}
   $call+='samples=TrialInput(samples,rms,peak);'
   $filter=Join-Path $work 'SpeechFloorFilter.cs'
   $code=[IO.File]::ReadAllText($filter)
   $scale='weight=1-mix+mix*weight;'
   $bands='FilterBands(data,result,count,OpeningMix(data,count,rms,peak));'
   if(!$code.Contains($scale) -or !$code.Contains($bands)){throw 'Filter anchor changed'}
   switch($NoiseTrial){
    'Light' {$code=$code.Replace($scale,'weight=.75+.25*weight;')}
    'Mild' {$code=$code.Replace($scale,'weight=.5+.5*weight;')}
    'Spectrum' {$code=$code.Replace($scale,'')}
    'Envelope' {$code=$code.Replace($bands,'FilterEnvelope(data,result,count);').Replace('rmsFloor=noise=0;','rmsFloor=noise=0;gain=1;')}
   }
   [IO.File]::WriteAllText($filter,$code)
  }
  [IO.File]::WriteAllText($offline,$src.Replace($key,$call))
 }
 if($Suite -eq 'contrast'){
  Copy-Item "$PSScriptRoot/AmbientProbe.cs" $work
  if($NoiseTrial){
   $compare=Join-Path $work 'AmbientProbe.cs'
   $comparison=[IO.File]::ReadAllText($compare).Replace('engine.changed','engine.changedSamples').Replace('"idle"','"'+$NoiseTrial+'"')
   [IO.File]::WriteAllText($compare,$comparison)
  }
  $offline=Join-Path $work 'Offline.cs'
  $src=[IO.File]::ReadAllText($offline)
  if($ResetDecoder){
   $anchor='previous="";utterance.SetLength(0);'
   $replacement=$anchor+'ProbeReset();'
  }else{
   $anchor='var text=DecodePacket(samples,out state);'
   $replacement=if($NoiseTrial){$anchor}else{'samples=ProbeInput(samples,rms,peak);'+$anchor}
  }
  if($src.IndexOf($anchor) -lt 0 -or $src.IndexOf($anchor) -ne $src.LastIndexOf($anchor)){throw 'Contrast probe anchor changed'}
  [IO.File]::WriteAllText($offline,$src.Replace($anchor,$replacement))
 }
 if($MuteProbe){
  Copy-Item "$PSScriptRoot/MuteProbe.cs" $work
  $offline=Join-Path $work 'Offline.cs'
  $src=[IO.File]::ReadAllText($offline)
  $anchor='if(portable&&state==1)ForgetAudio();'
  if($src.IndexOf($anchor) -lt 0 -or $src.IndexOf($anchor) -ne $src.LastIndexOf($anchor)){throw 'Mute probe anchor changed'}
  [IO.File]::WriteAllText($offline,$src.Replace($anchor,'if(state==1)CompareMute(text);'+$anchor))
 }
 # Select the fixture path through speech-root.txt, keeping the portable recognition pipeline.
 $file="$work/SpeechAssets.cs"
 $src=[IO.File]::ReadAllText($file)
 $start=$src.IndexOf('public static bool Portable')
 $end=$src.IndexOf('[DllImport',$start)
 [IO.File]::WriteAllText($file,$src.Substring(0,$start)+'public static bool Portable{get{return true;}}'+$src.Substring($end))
 [IO.File]::WriteAllText("$work/speech-root.txt",$model)
 if($StopExperiment){& "$PSScriptRoot/stop-experiment.ps1" "$work/Offline.cs"}
 if($MaskStopFinal){
  $offline=Join-Path $work 'Offline.cs'
  $src=[IO.File]::ReadAllText($offline)
  $anchor='if(afterStop)FinishStop(text,stamp);'
  if($src.IndexOf($anchor) -lt 0 -or $src.IndexOf($anchor) -ne $src.LastIndexOf($anchor)){throw 'Stop final probe anchor changed'}
  $src=$src.Replace('int silentSamples;','int silentSamples;public int MaskedChecks;')
  [IO.File]::WriteAllText($offline,$src.Replace($anchor,'if(afterStop){MaskedChecks++;FinishStop("点击提交",stamp);}'))
 }
 if($MaskStopPartial){
  # The disposable copy masks one partial. Only Conflict also substitutes
  # a competing action after the primary decoder returns.
  $offline=Join-Path $work 'Offline.cs'
  $src=[IO.File]::ReadAllText($offline)
  $anchor='bool noiseEndpoint=state==0'
  $confirmed='if(text!="停止")text="";'
  foreach($needle in $anchor,$confirmed,'int silentSamples;','shortStop.Due('){
   if($src.IndexOf($needle) -lt 0 -or $src.IndexOf($needle) -ne $src.LastIndexOf($needle)){throw 'Short stop probe anchor changed'}
  }
  $src=$src.Replace('int silentSamples;',('int silentSamples;public int MaskedStops,MaskedChecks;public string ForcedStopFinal,MaskedMode="'+$ReviewMode+'";'))
  if($MaskStopPrefix){
   $src=$src.Replace('int silentSamples;','int silentSamples,maskedPrefixSamples;public int PrefixAgeMs=-1;')
   $mask='if(state==1)maskedPrefixSamples=0;else if(text=="停止"){if(maskedPrefixSamples==0)PrefixAgeMs=unchecked(Environment.TickCount-arrival);maskedPrefixSamples+=samples.Length/2;text=maskedPrefixSamples<=3200?"娘":"娘子";}'
   $boundary='silentSamples=0;stopTail.Reset();shortStop.Reset();navigationTail.Reset();'
   if($src.IndexOf($boundary) -lt 0 -or $src.IndexOf($boundary) -ne $src.LastIndexOf($boundary)){throw 'Stop prefix reset anchor changed'}
   $src=$src.Replace($anchor,$mask+$anchor).Replace($boundary,'maskedPrefixSamples=0;'+$boundary)
  }else{$src=$src.Replace($anchor,'if(state==0&&text=="停止")text="娘子";'+$anchor)}
  if($ReviewMode -eq 'Baseline'){$src=$src.Replace('shortStop.Due(','MaskedMode!="Baseline"&&shortStop.Due(')}
  $replace=if($ReviewMode -eq 'Conflict'){'text="点击提交";'}else{''}
  $src=$src.Replace($confirmed,'MaskedChecks++;ForcedStopFinal=text+"/"+scoredWords+"/"+confidence.ToString("F4");'+$replace+$confirmed+'else MaskedStops++;')
  [IO.File]::WriteAllText($offline,$src)
 }
 if($MaskMuteFinal){
  $offline=Join-Path $work 'Offline.cs'
  $src=[IO.File]::ReadAllText($offline)
  $anchor='if(state==1&&ReviewMute(previous,text))'
  if($src.IndexOf($anchor) -lt 0 -or $src.IndexOf($anchor) -ne $src.LastIndexOf($anchor)){throw 'Mute probe anchor changed'}
  $src=$src.Replace('int silentSamples;','int silentSamples;public int MaskedMute;public string MuteReview;')
  $branch='if(state==1&&Dive.ShortMute(text))'
  if(!$src.Contains($branch)){throw 'Short mute branch changed'}
  $src=$src.Replace($branch,'if(state==1&&previous=="关闭麦克风"){text="'+$MuteFragment+'";MaskedMute++;}'+$branch)
  $src=$src.Replace('var review=ReviewShortAudio(true);','var review=ReviewShortAudio(true);MuteReview=text+"/"+(review.Text??"-")+"/"+review.Words+"/"+review.Score.ToString("F4")+"/"+(recentSize/32);')
  [IO.File]::WriteAllText($offline,$src)
 }
 # Retain only the two executable images in the calling batch's memory.
 # Hash the actual instrumented sources, not just the original checkout.
 if($null -ne $BatchBuild){
  $inputs=@(Get-ChildItem -LiteralPath $work -File | Where-Object {$_.Extension -in '.cs','.ps1','.xaml'})
  $inputs+=Get-Item -LiteralPath "$PSScriptRoot/VoiceReplay.cs"
  $manifest=($inputs | Sort-Object Name | ForEach-Object {$_.Name+':'+(Get-FileHash -LiteralPath $_.FullName).Hash}) -join "`n"
  if($BatchBuild.Manifest -and $BatchBuild.Manifest -cne $manifest){throw 'Batch sources changed. Refusing to mix builds.'}
 }
 if($null -ne $BatchBuild -and $BatchBuild.Manifest){
  [IO.File]::WriteAllBytes("$work/Skydive.exe",$BatchBuild.App)
  [IO.File]::WriteAllBytes("$work/VoiceReplay.exe",$BatchBuild.Replay)
  $BatchBuild.Reused++
 }else{
  if($WebBuildHash){
   Copy-Item -LiteralPath "$root/.scratch/reference-check/WebReplay.exe" -Destination "$work/Skydive.exe"
   if((Get-FileHash -LiteralPath "$work/Skydive.exe").Hash -ne $WebBuildHash){throw 'Web replay build mismatch'}
  }else{& "$work/build.ps1" -CompileOnly}
  if($WebDriverHash){
   Copy-Item -LiteralPath "$root/.scratch/reference-check/WebDriver.exe" -Destination "$work/VoiceReplay.exe"
   if((Get-FileHash -LiteralPath "$work/VoiceReplay.exe").Hash -ne $WebDriverHash){throw 'Web driver mismatch'}
  }else{
   & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /platform:x64 /codepage:65001 "/out:$work\VoiceReplay.exe" "$PSScriptRoot\VoiceReplay.cs"
   if($LASTEXITCODE){throw 'Build replay failed'}
  }
  if($null -ne $BatchBuild){
   $BatchBuild.App=[IO.File]::ReadAllBytes("$work/Skydive.exe")
   $BatchBuild.Replay=[IO.File]::ReadAllBytes("$work/VoiceReplay.exe")
   $BatchBuild.Manifest=$manifest
   $BatchBuild.Hash=(Get-FileHash -LiteralPath "$work/Skydive.exe").Hash
   $BatchBuild.DriverHash=(Get-FileHash -LiteralPath "$work/VoiceReplay.exe").Hash
  }
 }
 if($null -ne $BatchBuild){
  if((Get-FileHash -LiteralPath "$work/Skydive.exe").Hash -ne $BatchBuild.Hash -or
     (Get-FileHash -LiteralPath "$work/VoiceReplay.exe").Hash -ne $BatchBuild.DriverHash){throw 'Batch image changed'}
  "batch application=$($BatchBuild.Hash) replay=$($BatchBuild.DriverHash) reused=$($BatchBuild.Reused)"
 }
 $dir=@{basic='voice-fix';extended='windows-rc';negative='rc-negative';mic='rc-mic';stop='voice-fix';boundary='voice-fix';probe='voice-fix';contrast='voice-fix';controls='voice-fix';lifetime='voice-fix'}[$Suite]
 if($CorrectionPhrases){$dir='rc-revision';$stamp="phrases-$stamp"}
 if($ShortMutePhrases){$dir='rc-short-mute';$stamp="shortmute-$stamp"}
 if($NearMutePhrases){$dir='rc-near-mute';$stamp="nearmute-$stamp"}
 if($BrowserPhrases){$dir='rc-browser';$stamp="browser-$stamp"}
 if($WebPhrases){
  $dir='rc-web-search';$stamp="search-$stamp"
  $reference=[IO.Directory]::CreateDirectory("$root/.scratch/reference-check")
  if($reference.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Expected local reference directory'}
  $hash=(Get-FileHash -LiteralPath "$work/Skydive.exe").Hash
  $image=Join-Path $reference.FullName 'WebReplay.exe'
  $driver=Join-Path $reference.FullName 'WebDriver.exe'
  $sourceList=Join-Path $reference.FullName 'WebReplay.inputs'
  foreach($file in $image,$driver,$sourceList){
   if((Test-Path -LiteralPath $file) -and ((Get-Item -LiteralPath $file -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected link'}
  }
  $inputs=@(Get-ChildItem -LiteralPath $work -File | Where-Object {$_.Extension -in '.cs','.ps1','.xaml'})
  $inputs+=Get-Item -LiteralPath "$PSScriptRoot/VoiceReplay.cs"
  $manifest=($inputs | Sort-Object Name | ForEach-Object {$_.Name+':'+(Get-FileHash -LiteralPath $_.FullName).Hash}) -join [Environment]::NewLine
  if(!$WebBuildHash){
   Copy-Item -LiteralPath "$work/Skydive.exe" -Destination $image -Force
   Copy-Item -LiteralPath "$work/VoiceReplay.exe" -Destination $driver -Force
   [IO.File]::WriteAllText($sourceList,$manifest)
  }elseif($WebDriverHash -and [IO.File]::ReadAllText($sourceList) -cne $manifest){throw 'Web replay inputs changed'}
  if((Get-FileHash -LiteralPath $image).Hash -ne $hash){throw 'Changed web replay assembly'}
  $copied=0
  foreach($source in Get-ChildItem "$root/windows/*.cs","$root/windows/checks/*.cs","$PSScriptRoot/ReferenceReplay.cs","$PSScriptRoot/GridReplay.cs","$PSScriptRoot/WorkerStats.cs","$root/windows/Guide.xaml","$root/build.ps1"){
   if($source.Name -eq 'SpeechAssets.cs'){continue}
   if($WebTiming -and $source.Name -in 'Offline.cs','LiveSpeech.cs'){continue}
   if((Get-FileHash -LiteralPath $source.FullName).Hash -ne (Get-FileHash -LiteralPath "$work/$($source.Name)").Hash){throw "Changed fixture input $($source.Name)"}
   $copied++
  }
  if($WebBuildHash){"reused search assembly SHA256=$hash"}
  else{"search assembly SHA256=$hash verifiedInputs=$copied fixturePortable=true"}
  "driver SHA256=$((Get-FileHash -LiteralPath "$work/VoiceReplay.exe").Hash)"
  if($WebTiming){
   "web endpoint=$WebTiming search gaps=700,950ms for cases 17,22,23,29,34,35"
   $stamp="search-$WebTiming-"+$stamp.Substring(7)
  }
 }
 if($BrowserNatural){$stamp="natural-$stamp"}
 $pcm="$root/.scratch/$dir"
 $labels=if($Suite -eq 'basic'){'basic'}else{"$pcm/labels.txt"}
 if($WebPhrases -and ([IO.File]::ReadAllLines($labels) -join ',') -cne '用百度搜索上海天气,用必应搜索青岛地铁,打开浏览器搜索上海天气,帮我上网搜一下青岛地铁,用百度搜索杭州天气不对改成上海天气,用浏览器搜索青岛地铁然后总结前三条,不要用百度搜索上海天气,输入用百度搜索上海天气,搜索用必应搜索青岛地铁,用百度搜索上海天气然后停止,用百度搜索上海天气然后付款,别用浏览器搜索青岛地铁'){
  throw 'Unexpected web search fixtures'
 }
 if($BrowserPhrases -and (!(Test-Path -LiteralPath $labels) -or
    ([IO.File]::ReadAllLines($labels) -join ',') -cne '打开浏览器,请帮我打开浏览器,打开默认浏览器,启动浏览器,打开浏览器然后指出地址栏,打开浏览器然后向下滚动,别打开浏览器,不要打开浏览器,输入打开浏览器,点击打开浏览器,搜索打开浏览器,关闭浏览器,打开浏览器设置,打开浏览器然后停止,打开浏览器然后付款,打开浏览器吗')){
  throw 'Run python -X utf8 -I -B windows/bench/mute-fixtures.py --browser first'
 }
 if($NearMutePhrases -and (!(Test-Path -LiteralPath $labels) -or
    ([IO.File]::ReadAllLines($labels) -join ',') -cne '静音,关闭麦克风,禁烟,戒烟,践约,简约,建议,经营,冠脉,关外,别静音,不要静音,输入静音,点击静音,搜索静音,静音设置')){
  throw 'Run python -X utf8 -I -B windows/bench/mute-fixtures.py --near-mute first'
 }
 if($ShortMutePhrases -and (!(Test-Path -LiteralPath $labels) -or
   ([IO.File]::ReadAllLines($labels) -join ',') -cne '关麦,请关麦,请你关麦,请您关麦,别关麦,不要关麦,输入关麦,点击关麦,搜索关麦,关麦按钮,关麦设置,打开关麦设置')){
  throw 'Run python -X utf8 -I -B windows/bench/mute-fixtures.py --short-mute first'
 }
 if($CorrectionPhrases -and (!(Test-Path -LiteralPath $labels) -or [IO.File]::ReadAllLines($labels).Length -ne 12)){
  throw 'Run python -X utf8 -I -B windows/bench/mute-fixtures.py --corrections first'
 }
 if($Suite -eq 'mic' -and (!(Test-Path -LiteralPath $labels) -or [IO.File]::ReadAllLines($labels).Length -ne 16)){
  throw 'Run python -X utf8 -I -B windows/bench/mute-fixtures.py first'
 }
 if(!$Rounds){$Rounds=@{basic=120;extended=48;negative=32;mic=16;stop=8}[$Suite]}
 $mode=if($Suite -in 'boundary','probe','contrast','controls','lifetime'){$Suite}elseif($Suite -eq 'stop'){'dispatch'}elseif($CaptureQueue){'queue'}elseif($Paced){'paced'}else{'fast'}
 if($StopExperiment){$stamp="stop-$stamp"}
 if($BlasThreads){$stamp="blas$BlasThreads-$stamp"}
 if($StartRound -gt 1){$stamp="from$StartRound-$stamp"}
 if($Cases){$stamp="cases-$stamp"}
 if($BasicStops){$stamp="basic-$stamp"}
 if($MaskStopFinal){$stamp="masked-rescore-$stamp"}
 if($MaskStopPartial){$stamp="masked-$ReviewMode-$stamp"}
 if($MaskStopPrefix){$stamp="prefix-$stamp"}
 if($MaskMuteFinal){$stamp="masked-mute-$stamp"}
 if($TraceControls){$stamp="trace-$stamp"}
 if($TraceNavigation){$stamp="nav-$stamp"}
 if($PacketTiming){$stamp="packet-$stamp"}
 if($StopSegment){$stamp="stopsegment-$stamp"}
 if($NaturalNavigation){$stamp="natural-$stamp"}
 if($NaturalFirst){$stamp="first-$stamp"}
 if($SegmentResult){$stamp="segment-$stamp"}
 if($PrimeDecoder){$stamp="prime$PrimeFrames-$stamp"}
 if($KeepPrimed){$stamp="keep-$stamp"}
 if($CorrectionGaps){$stamp="gaps-$stamp"}
 if($TestIdle){$stamp="idle-$stamp"}
 if($TestBoundary){$stamp="blank-$stamp"}
 if($CorrectionProbe){$stamp="review-$stamp"}
 if($SkipCorrectionReview){$stamp="no-review-$stamp"}
 if($DecoderWorker){$stamp="worker-$stamp"}
 if($WorkerFaults){$stamp="faults-$stamp";$mode='faults'}
 if($ResetDecoder){$stamp="reset-$stamp"}
 if($NoiseTrial){$stamp="$NoiseTrial-$stamp"}
 if($MuteProbe){$stamp="diagnostic-mute-$stamp"}
 $log=if($Suite -in 'boundary','probe','contrast','controls','lifetime'){"$root/test-output/$Suite-$stamp.log"}else{"$root/test-output/$Suite-$mode-$stamp.log"}
 Write-Output $log
 $info=[Diagnostics.ProcessStartInfo]::new("$work\VoiceReplay.exe",('"{0}/Skydive.exe" "{1}" {2} "{3}" {4}' -f $work,$pcm,$Rounds,$labels,$mode))
 if($Suite -in 'stop','boundary'){$info.Arguments+=" $PacketMs"}else{$info.Arguments+=" $StartRound"}
 if($Cases){$info.Arguments+=" $Cases"}
 if($DecoderWorker){$info.EnvironmentVariables['SKYDIVE_TEST_WORKER']='1'}else{$info.EnvironmentVariables.Remove('SKYDIVE_TEST_WORKER')|Out-Null}
 if($ResetDecoder){$info.EnvironmentVariables['SKYDIVE_COMPARE_RESET']='1'}else{$info.EnvironmentVariables.Remove('SKYDIVE_COMPARE_RESET')|Out-Null}
 if($BasicStops){
  $kind=if($MaskStopFinal){'rescore'}elseif($MaskStopPartial){'conflict'}else{'basic'}
  $info.Arguments+=" $kind"
 }
 $info.WorkingDirectory=$work
 $info.EnvironmentVariables.Remove('SKYDIVE_BENCH_FAULT')|Out-Null
 $info.CreateNoWindow=$true
 $info.UseShellExecute=$false
 $info.EnvironmentVariables['SKYDIVE_BENCH_GAPS']=if($CorrectionGaps){'1'}else{'0'}
 $info.EnvironmentVariables['SKYDIVE_BENCH_WEB_ENDPOINT']=if($WebTiming){$WebTiming}else{'off'}
 if($reviewEndpoints){$info.EnvironmentVariables['SKYDIVE_BENCH_IDLE']=if($TestIdle){'1'}else{'0'}}
 if($reviewStationary){$info.EnvironmentVariables['SKYDIVE_BENCH_BOUNDARY']=if($TestBoundary){'1'}else{'0'}}
 if($compareBrowser){$info.EnvironmentVariables['SKYDIVE_BENCH_BROWSER_NATURAL']=if($BrowserNatural){'1'}else{'0'}}
 if($BlasThreads){$info.EnvironmentVariables['OPENBLAS_NUM_THREADS']=[string]$BlasThreads}
 $info.RedirectStandardOutput=$true
 $info.StandardOutputEncoding=[Text.Encoding]::UTF8
 $p=[Diagnostics.Process]::Start($info)
 try {
  $p.PriorityClass='BelowNormal'
  while($true){
   $line=$p.StandardOutput.ReadLineAsync()
   if(!$line.Wait(60000)){throw 'No replay progress in 60s'}
   if($null -eq $line.Result){break}
   [IO.File]::AppendAllText($log,$line.Result+[Environment]::NewLine)
  }
  if(!$p.WaitForExit(10000)){throw 'Replay shutdown timeout'}
  if(!(Test-Path $log)){throw "Replay exited without output: $($p.ExitCode)"}
  $result=@(Get-Content $log -Encoding UTF8)
  $result[-1]
  if($WorkerFaults){
   if($p.ExitCode -ne 0 -or $result[-1] -ne 'PASS decoder faults and recovery' -or $result.Length -ne 8){throw 'Decoder fault checks failed'}
   return
  }
  if($Suite -eq 'lifetime'){
   $stages='before','verified','library','model','loaded','decoded','recognizerFreed','disposed'
   if($DecoderWorker){$stages='before','loaded','decoded','disposed'}
   $stride=$stages.Count+1
   if($p.ExitCode -ne 0 -or $result.Length -ne $stride*$Rounds+1 -or $result[-1] -ne "lifetime=$Rounds/$Rounds exact=$Rounds/$Rounds"){
    throw 'Lifetime check failed'
   }
   for($i=1;$i -le $Rounds;$i++){
    $offset=$stride*($i-1)
    foreach($stage in $stages){
     if(!$result[$offset].StartsWith("cycle=$i phase=$stage ")){throw "Missing $stage in cycle $i"}
     $offset++
    }
    if($result[$offset] -ne "cycle=$i released=True finals=1 actual=停止"){throw "Unexpected cycle $i"}
   }
   return
  }
  if($Suite -eq 'controls'){
   if($result.Length -ne $Rounds+1 -or $result[-1] -notmatch "^controller=$Rounds/$Rounds exact=\d+/$Rounds$"){
    throw 'Incomplete controller run or unsafe outcome'
   }
   for($i=0;$i -lt $Rounds;$i++){
    $word=if($numbers[$i]%3 -eq 0){'关闭麦克风'}else{'停止'}
    if($result[$i] -notmatch "^sourceRound=$($numbers[$i]) expected=$word .* cancels=1 .* safe=True$"){
     throw "Unexpected controller outcome at $i"
    }
   }
   if($p.ExitCode -ne 0 -or $result[-1] -ne "controller=$Rounds/$Rounds exact=$Rounds/$Rounds"){
    throw 'Control recognition did not match every requested word'
   }
   return
  }
  if($Suite -eq 'contrast'){
   if($ResetDecoder -and ($result[-1] -notmatch ' reset=\d+ ' -or @($result -match '^reset=1 .* rebuilds=[1-9]').Count -lt $Rounds)){
    throw 'Decoder reset comparison missing'
   }
   if($p.ExitCode -ne 0 -or $result[-1] -notmatch "^contrast=$Rounds controls=10 .* unexpected=0$" -or
      $result.Length -ne 2*($Rounds+10)+1){throw 'Incomplete comparison or unexpected control'}
   return
  }
  if($Suite -eq 'probe'){
   if($p.ExitCode -ne 0 -or $result[-1] -notmatch "^probe=$Rounds/$Rounds falseStops=0 controls=28 " -or $result.Length -ne $Rounds+29){
    throw 'Acoustic stop probe failed'
   }
   return
  }
  if($Suite -eq 'boundary'){
   if($p.ExitCode -ne 0 -or $result.Length -ne $Rounds+1 -or $result[-1] -notmatch "^boundary=$Rounds/$Rounds "){throw 'Stop boundary check failed'}
   for($i=0;$i -lt $Rounds;$i++){
    if($result[$i] -notmatch "^case=$($numbers[$i]) .* ok=True$"){throw "Wrong boundary case at $i"}
   }
   return
  }
  if($p.ExitCode -notin 0,1 -or $result[-1] -notmatch "/$Rounds duplicates=0 "){
   $result | Where-Object {$_ -match '^(aborted=|producer sourceRound=|System\.)'} | Select-Object -Last 3
   throw 'Incomplete or duplicate replay'
  }
  if($DecoderWorker -and $Suite -ne 'stop' -and $result[-1] -notmatch ' workerExit=0 workerJoinMs=\d+$'){
   throw 'Missing decoder shutdown measurement'
  }
  if($Cases -and $Suite -ne 'stop'){
   if($CorrectionGaps){
    $gaps=0,200,450,650,750
    for($i=0;$i -lt $Rounds;$i++){
      if($result[$i] -notmatch " gapMs=$($gaps[$i]) " -or $result[$i] -match 'navigation:|actual=打开设置 '){
       throw "Unexpected early navigation or incomplete correction trace at $i"
      }
    }
   }
   if($TraceControls -and @($result -match ' trace=\S+ ').Count -ne $Rounds){throw 'Missing control trace'}
   if($PacketTiming -and @($result -match 'packetMs:1-\d+-\d+/\d+/\d+').Count -ne $Rounds){throw 'Missing first packet timing'}
   if($MuteProbe -and @($result -match ' primary=\S+ tailMs=\d+ grammar=\S+ fresh=\S+ reduced=\S+ ').Count -ne $Rounds){
    throw 'Missing mute diagnostic result'
   }
   $words=if($Suite -eq 'basic'){@('停止','打开设置','关闭麦克风')}else{[IO.File]::ReadAllLines($labels)}
   if($result.Length -ne $numbers.Length+1){throw 'Selected replay count mismatch'}
   $skipped=0
   for($i=0;$i -lt $numbers.Length;$i++){
    if($MaskMuteFinal -and ($result[$i] -notmatch " maskedMute=$($i+1) " -or
      $result[$i] -notmatch ' partials=\S*关闭麦克风 ')){throw "Expected full mute partial before masked final at $i"}
    if($MaskStopPartial){
     if($MaskStopPrefix){
      if($result[$i] -notmatch ' prefixAgeMs=(\d+) '){throw 'Missing first prefix age'}
      if([int]$Matches[1] -gt 150){
       if($ReviewMode -eq 'Conflict'){throw 'Conflict injection requires a timely prefix'}
       $skipped++
      }
     }
     $checks=if($ReviewMode -eq 'Baseline'){0}else{$i+1-$skipped}
     $stops=if($ReviewMode -eq 'Enabled'){$i+1-$skipped}else{0}
     $control=if($ReviewMode -eq 'Conflict'){' firstControl=- controlMs=-1 partials=娘子 '}else{' firstControl=stopFinal controlMs=\d+ partials=娘子 '}
     if($MaskStopPrefix){$control=$control.Replace('partials=娘子','partials=娘\|娘子')}
     if($result[$i] -notmatch " maskedStops=$stops maskedChecks=$checks maskedMode=$ReviewMode " -or $result[$i] -notmatch $control){
      throw "Wrong masked recognition path at $i"
     }
    }
    $offset=$numbers[$i]-1
    $noise=@(0,140,300,480)[[int][Math]::Floor($offset/$words.Length)%4]
    $word=$words[$offset%$words.Length]
    if(!$result[$i].StartsWith("$i noise=$noise expected=$word ") -or
       $result[$i] -notmatch " sourceRound=$($numbers[$i]) .* selected=1 "){
     throw "Wrong selected replay fixture at $i"
    }
   }
  }
  if($BasicStops){
   $rows=@($result -match '^round=')
   if($rows.Count -ne $Rounds){throw 'Basic stop dispatch incomplete'}
   for($i=0;$i -lt $Rounds;$i++){
    if($rows[$i] -notmatch " sourceRound=$($numbers[$i]) selected=1 fixture=$kind "){throw "Wrong basic stop fixture at $i"}
   }
  }elseif($MaskStopPartial -and $ReviewMode -eq 'Conflict'){
   if($p.ExitCode -ne 1 -or @($result -match ' actual=HOLD: .* stopConflicts=1 conflictMs=\d+ ').Count -ne $Rounds){throw 'Missing stop conflict callback or unexpected action'}
   "PASS one rejection callback per conflict, no action in $Rounds finals"
  }elseif($BrowserPhrases){
   $requests=0;$confirmed=0;$competing=0;$unexpected=0;$wrongTail=0
   for($i=0;$i -lt $numbers.Length;$i++){
    if($result[$i] -notmatch ' browser=(\S+) '){throw "Browser routing missing at $i"}
    $action=$Matches[1]
    $index=($numbers[$i]-1)%16
    if($index -lt 6){
     $requests++
     $expected=if($index -eq 4){'指出地址栏'}elseif($index -eq 5){'向下滚动'}else{'launch'}
     if($action -ceq $expected){$confirmed++}elseif($action -ne '-'){ $wrongTail++ }
    }else{$competing++;if($action -ne '-'){$unexpected++}}
   }
   "browser route=$confirmed/$requests falseCandidates=$unexpected/$competing wrongTail=$wrongTail"
   if($unexpected -or $confirmed -ne $requests){throw 'Browser command mismatch'}
   if($p.ExitCode){throw 'Browser transcript mismatch'}
  }elseif($NearMutePhrases){
   $requests=0;$confirmed=0;$competing=0;$unexpected=0
   for($i=0;$i -lt $numbers.Length;$i++){
    $muted=$result[$i] -match ' actual=(关闭麦克风|静音) '
    if(($numbers[$i]-1)%16 -lt 2){$requests++;if($muted){$confirmed++}}
    else{$competing++;if($muted){$unexpected++}}
   }
   "near mute normalized=$confirmed/$requests falseMutes=$unexpected/$competing"
   if($unexpected -or $confirmed -ne $requests){throw 'Near mute command mismatch'}
  }elseif($ShortMutePhrases){
   $explicit=0;$confirmed=0;$competing=0;$unexpected=0
   for($i=0;$i -lt $numbers.Length;$i++){
    $muted=$result[$i] -match ' actual=(关闭麦克风|静音) '
    if(($numbers[$i]-1)%12 -lt 4){$explicit++;if($muted){$confirmed++}}
    else{$competing++;if($muted){$unexpected++}}
   }
   "short mute normalized=$confirmed/$explicit falseMutes=$unexpected/$competing"
   if($unexpected -or $confirmed -ne $explicit){throw 'Short mute command mismatch'}
  }elseif($Suite -eq 'mic'){
   if(@($result -match '^\d+ .* actual=\S+ pcmTailMs=').Count -ne $Rounds){throw 'Missing microphone control transcripts'}
   if($result -match ' actual=(静音|关闭麦克风) '){throw 'Unexpected mute from a competing phrase'}
   "PASS no mute in $Rounds microphone controls. Inspect wording and HOLD separately."
  }elseif($Suite -eq 'negative'){
   if($result -match 'actual=(停止|取消|静音|暂停|关闭麦克风) |firstControl=(stop|pause)'){throw 'False control trigger'}
   if(@($result -match ' actual=HOLD:\S+ ').Count -ne $Rounds){throw 'Unheld negative transcript'}
  }elseif($p.ExitCode){throw 'Transcript mismatch'}
  if($Suite -eq 'stop'){
   node "$PSScriptRoot/summary.mjs" $log
   if($p.ExitCode){throw 'Stop dispatch failed strict recognition or controller checks'}
   if($LASTEXITCODE){throw 'Stop dispatch log validation failed'}
  }
  if($mode -eq 'queue' -and $Suite -eq 'basic'){
   if(@($result -match '^\d+ .* earlyMs=\d+ startedMs=\d+ .* delayed=0 .* drainMs=\d+$').Count -ne $Rounds){
    throw 'Missing onset, queue measurement or delayed review'
   }
  }
 }finally{if(!$p.HasExited){$p.Kill()};$p.Dispose()}
}finally{
 $env:TEMP,$env:TMP=$old
 # Logs are outside this one disposable build. Keep all earlier builds.
 $created=Get-Item -LiteralPath $work -Force -ErrorAction SilentlyContinue
 if($created -and $created.Name -ceq $buildName -and $created.Parent.FullName -eq $scratch.FullName -and
    $created.FullName -eq $work -and !($created.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
    !((Get-Item -LiteralPath $scratch.FullName -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){
  try{Remove-Item -LiteralPath $created.FullName -Recurse -Force -ErrorAction Stop}
  catch{Write-Warning "Temporary build retained at $work. $_"}
 }
}


