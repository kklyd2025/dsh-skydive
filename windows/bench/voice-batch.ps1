# One disposable application and replay build for the outstanding voice cases.
# Run each group in a fresh process. Keep strict failures and continue the list.
param([switch]$PlanOnly,[switch]$FollowUp,[switch]$Diagnostics,[switch]$SpeechReview,[switch]$Browser,[switch]$BrowserRetry,[switch]$BrowserLatency,[switch]$EndpointReview,[switch]$StationaryReview)
$ErrorActionPreference='Stop'
if(@($FollowUp,$Diagnostics,$SpeechReview,$Browser,$BrowserRetry,$BrowserLatency,$EndpointReview,$StationaryReview | Where-Object {$_}).Count -gt 1){throw 'Choose a single batch'}
$groups=[ordered]@{
 Controls=@{Suite='basic';Cases='1056,1092,1260,1428,1762,1834,1870,1872';CaptureQueue=$true;BlasThreads=1}
 Stops=@{Suite='stop';Cases='1762,1834,1870,1882';BasicStops=$true}
 Gaps=@{Suite='extended';Cases='45,93,141,189,237';CorrectionGaps=$true;CaptureQueue=$true;BlasThreads=1}
 Corrections=@{Suite='extended';Cases='1,2,3,4,5,6,7,8,9,10,11,12,37,38,39,40,41,42,43,44,45,46,47,48';CorrectionPhrases=$true;BlasThreads=1}
 Navigation=@{Suite='extended';Cases='4,5,6,7,8,9,10,11,40,41,42,43,44,45,46,47';BlasThreads=1}
 Microphone=@{Suite='mic';Cases='49,50,51,52,53,54,55,56,57,58,59,60,61,62,63,64';BlasThreads=1}
}
if($FollowUp){
 $groups=[ordered]@{
  Controls=$groups.Controls
  Corrections=$groups.Corrections
  ShortMute=@{Suite='extended';Cases=$groups.Corrections.Cases;ShortMutePhrases=$true;BlasThreads=1}
 }
}
if($Diagnostics){
 $groups=[ordered]@{
  Faults=@{Suite='lifetime';WorkerFaults=$true;BlasThreads=1}
  Controls=$groups.Controls
  QuietCommand=@{Suite='extended';Cases='3,15,27,39';CaptureQueue=$true;BlasThreads=1}
 }
}
if($SpeechReview){
 $groups=[ordered]@{
  QuietCommand=@{Suite='extended';Cases='3,15,27,39';CaptureQueue=$true;BlasThreads=1}
  NearMute=@{Suite='extended';Cases=((1..16)+(49..64) -join ',');NearMutePhrases=$true;BlasThreads=1}
  Gaps=$groups.Gaps
  GapsRepeat=@{Suite='extended';Cases='285,333,381,429,477';CorrectionGaps=$true;CaptureQueue=$true;BlasThreads=1}
  Corrections=$groups.Corrections
 }
}
if($Browser){
 $groups=[ordered]@{
  BrowserCommand=@{Suite='extended';Cases='1,17,33,49';BrowserPhrases=$true;CaptureQueue=$true;BlasThreads=1}
  BrowserPhrases=@{Suite='extended';Cases=((2..16)+(50..64) -join ',');BrowserPhrases=$true;BlasThreads=1}
 }
}
if($BrowserRetry){
 $groups=[ordered]@{
  BrowserRetry=@{Suite='extended';Cases='1,6,49,51,52,54,56,57,59';BrowserPhrases=$true;CaptureQueue=$true;PacketTiming=$true;BlasThreads=1}
 }
}
if($BrowserLatency){
 $comparison=@{Suite='extended';Cases='1,5,14,15,17,33,49,65';BrowserPhrases=$true;CaptureQueue=$true;PacketTiming=$true;BlasThreads=1}
 $groups=[ordered]@{
  BrowserNatural=$comparison+@{BrowserNatural=$true}
  BrowserEndpoint=$comparison
 }
}
if($EndpointReview){
 $groups=[ordered]@{
  GapsQuiet=@{Suite='extended';Cases='9,57,105,153,201';CorrectionGaps=$true;CaptureQueue=$true;BlasThreads=1}
  QuietNavigation=@{Suite='extended';Cases='4,5,6,8,16,17,18,20';BlasThreads=1}
  Controls=$groups.Controls
  IdleControls=$groups.Controls+@{TestIdle=$true}
  IdleMentions=$groups.Microphone+@{TestIdle=$true}
 }
}
if($StationaryReview){
 $fresh=@{Suite='basic';Cases='10,11,12,22,23,24,34,36';CaptureQueue=$true;BlasThreads=1}
 $groups=[ordered]@{
  FloorNatural=$groups.Controls
  FloorBoundary=$groups.Controls+@{TestBoundary=$true}
  FreshNatural=$fresh
  FreshBoundary=$fresh+@{TestBoundary=$true}
  FloorMentions=$groups.Microphone+@{TestBoundary=$true}
 }
}
$build=@{Reused=0;Diagnostics=[bool]$Diagnostics;BrowserLatency=[bool]$BrowserLatency;EndpointReview=[bool]$EndpointReview;StationaryReview=[bool]$StationaryReview}
$failed=@()
try{
 foreach($entry in $groups.GetEnumerator()){
  $options=$entry.Value
  $ids=if($options.WorkerFaults){'1,2,3,4,5,6'}else{$options.Cases}
  "group=$($entry.Key) cases=$ids"
  if($PlanOnly){continue}
  try{
   & "$PSScriptRoot/isolated.ps1" @options -DecoderWorker -TraceNavigation -BatchBuild $build
  }catch{
   # A failed build must not trigger another compilation for each group.
   if(!$build.Manifest -or $_.Exception.Message -like 'Batch *'){throw}
   $failed+=$entry.Key
   "FAILED $($entry.Key) $($_.Exception.Message)"
  }
 }
 if(!$PlanOnly){
  "groups=$($groups.Count) builds=1 reused=$($build.Reused) failed=$($failed.Count)"
  if($build.Reused -ne $groups.Count-1){throw 'Incomplete build reuse'}
  if($failed.Count){throw "Failed groups $($failed -join ', ')"}
 }
}finally{$build.Clear()}
