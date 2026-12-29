param([string]$Log='controls-0835.log',[switch]$Repair,[switch]$Dispatch,[switch]$Stress,[switch]$CheckSeek,
      [ValidateSet('Preferences','Download','Dispatch','Repair','Stress','VoiceSoak','VoiceSoakRaw','VoiceSoakParsed','VoiceSoakPacedRaw','VoiceSoakMeter','VoiceStartup','VoiceStartupCold','VoiceRestart','VoiceThreads','PrivateDesktop','NativeTransfer','AudioBuffers','CheckSeek','Routes','WindowBinding','WindowFocus','WindowSpeech','SpeechBoundary','SpeechCost','Drag','PixelTravel','DragTiming','Slider','ControlActions','Drop','FileOrder','Interrupt','Hints','StopTail','Onset','Writes','Confidence','MicFragments','MicResults','ControlTrace','RevisionTrace','RejectedStop','CaptureGap','ArchiveRecovery','Grid','Regression','Browser','WebSearch','Applications','Handoff','ActionReview','LiveObservation','Draft','Editing','TableWrite','TableQuery','QuoteParse','QuoteFlow','StopQueue','DecoderGuard','HostGuard','ReadGuard','StreamGuard','LocalSpeech','CaptureGuard','WindowRecovery','DragGuard','OrderRecovery','SearchFollow','SpokenRepair','VoiceCache','SettingsGuard','VoicePublish','WordGuard','DisplayPath','CursorGuard')][string]$Only,
      [ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash,[switch]$WebReplay)
$ErrorActionPreference='Stop'
if($WebReplay -and !$BuildHash){throw 'Web replay requires its assembly hash'}
if($Only -and ($Repair -or $Dispatch -or $Stress -or $CheckSeek)){throw 'Use -Only with a single check name'}
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$fixtures=@{ControlTrace='basic-queue-trace-cases-blas1-20261228-111904-230.log';MicResults='mic-fast-cases-blas1-20261228-095554-278.log';MicMid='mic-fast-worker-trace-cases-blas1-20261228-123230-571.log'}
$fixtures.RevisionTrace='extended-fast-worker-nav-trace-cases-blas1-phrases-20261228-140233-682.log'
$fixtures.SpeechCost=$fixtures.RevisionTrace
if($Only -and $fixtures.ContainsKey($Only) -and !$PSBoundParameters.ContainsKey('Log')){
 $Log=$fixtures[$Only]
 "fixture=$Log"
}
$work=[IO.Directory]::CreateDirectory("$root/.scratch/reference-check").FullName
if($BuildHash){
 if(!$Only -or $Only -in 'CheckSeek','Regression'){throw 'Expected an individual assembly check'}
 $file=if($WebReplay){'WebReplay.exe'}else{'Skydive.exe'}
 $bytes=[IO.File]::ReadAllBytes("$work/$file")
 $sha=[Security.Cryptography.SHA256]::Create()
 try{if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -ne $BuildHash){throw 'Changed reference build'}}
 finally{$sha.Dispose()}
 $asm=[Reflection.Assembly]::Load($bytes)
}elseif($Only -ne 'CheckSeek'){
 Copy-Item "$root/windows/*.cs","$root/windows/checks/*.cs","$PSScriptRoot/checks/*.cs","$root/windows/Guide.xaml","$root/build.ps1","$PSScriptRoot/ReferenceReplay.cs","$PSScriptRoot/GridReplay.cs","$PSScriptRoot/DesktopProbe.cs" $work -Force
 & "$work/build.ps1" -CompileOnly
 $asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$work/Skydive.exe"))
}
if($Only -eq 'Regression'){
 # One assembly, fresh STA and static state per group. Never run the native
 # application entry point. All acoustic evidence here comes from old logs.
 $hash=(Get-FileHash -LiteralPath "$work/Skydive.exe" -Algorithm SHA256).Hash
 $groups='Confidence','ControlTrace','RevisionTrace','MicFragments','MicResults','MicMid','StopTail','Interrupt','Dispatch','RejectedStop',
   'WindowSpeech','SpeechBoundary','WindowBinding','Routes','WindowFocus','Writes','Drag','DragTiming','Slider','Drop','Grid',
   'Download','Repair','ArchiveRecovery','CaptureGap','Stress','AudioBuffers','Browser','WebSearch','Applications','Handoff','ActionReview','LiveObservation','Draft','Editing'
 "reference assembly SHA256=$hash groups=$($groups.Count)"
 $failed=@()
 foreach($group in $groups){
  $fixture=if($fixtures.ContainsKey($group)){$fixtures[$group]}else{$Log}
  "BEGIN $group"
  $check=if($group -eq 'MicMid'){'MicResults'}else{$group}
  & powershell.exe -NonInteractive -STA -NoProfile -File $PSCommandPath -Only $check -Log $fixture -BuildHash $hash
  $rc=$LASTEXITCODE
  "END $group exit=$rc"
  if($rc -ne 0){$failed+=$group}
 }
 if($failed.Count){throw "Failed groups $($failed -join ', ')"}
 "PASS $($groups.Count) isolated groups"
 return
}
if($Only -in 'TableWrite','QuoteParse','DecoderGuard','HostGuard','ReadGuard','StreamGuard','LocalSpeech','CaptureGuard','DragGuard','SearchFollow','SpokenRepair','VoiceCache','OrderRecovery','SettingsGuard','VoicePublish','WordGuard','DisplayPath','CursorGuard'){
 $arguments=if($Only -in 'VoiceCache','OrderRecovery','SettingsGuard','VoicePublish'){,$work}
 $type=if($Only -eq 'DecoderGuard'){'Offline'}else{'Dive'}
 try{$asm.GetType($type).GetMethod("Check$Only").Invoke($null,[object[]]$arguments)}
 catch{Write-Output ($_.Exception.GetBaseException().ToString());throw}
 return
}
if($Only -in 'Draft','Editing','WebSearch','LiveObservation','TableQuery','QuoteFlow','StopQueue','WindowRecovery'){
 # The interactive app delivers responses inside the WPF dispatcher.
 # STA alone does not marshal a Task.Run continuation back to this thread.
 Add-Type -AssemblyName WindowsBase
 $previous=[System.Threading.SynchronizationContext]::Current
 try{
  [System.Threading.SynchronizationContext]::SetSynchronizationContext([System.Windows.Threading.DispatcherSynchronizationContext]::new())
  $asm.GetType('Dive').GetMethod("Check$Only").Invoke($null,@("$root/Bar.xaml"))
 }catch{
  Write-Output ($_.Exception.GetBaseException().StackTrace)
  throw
 }finally{[System.Threading.SynchronizationContext]::SetSynchronizationContext($previous)}
 return
}
if($Only -eq 'Preferences'){
 $asm.GetType('Dive').GetMethod('CheckPreferences').Invoke($null,@("$root/Bar.xaml",$work))
 return
}
if($Only -eq 'ActionReview'){
 $asm.GetType('Dive').GetMethod('CheckActionReview').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -eq 'Handoff'){
 $asm.GetType('Dive').GetMethod('CheckAppHandoff').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -eq 'Applications'){
 $asm.GetType('Dive').GetMethod('CheckApplications').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -eq 'Browser'){
 $asm.GetType('Dive').GetMethod('CheckLocalBrowser').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -eq 'Grid'){
 $asm.GetType('Dive').GetMethod('CheckGrid').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -eq 'SpeechCost'){
 $asm.GetType('Dive').GetMethod('CheckSpeechCost').Invoke($null,@("$root/test-output/$Log"))
 return
}
if($Only -eq 'RevisionTrace'){
 $asm.GetType('Dive').GetMethod('CheckRevisionTrace').Invoke($null,@("$root/test-output/$Log","$root/Bar.xaml"))
 return
}
if($Only -eq 'ControlTrace'){
 $asm.GetType('Dive').GetMethod('CheckControlTrace').Invoke($null,@("$root/test-output/$Log","$root/Bar.xaml"))
 return
}
if($Only -eq 'MicResults'){
 $asm.GetType('Dive').GetMethod('CheckMicResults').Invoke($null,@("$root/test-output/$Log","$root/Bar.xaml"))
 return
}
if($Only -eq 'SpeechBoundary'){
 $asm.GetType('Dive').GetMethod('CheckSpeechBoundary').Invoke($null,@("$root/Bar.xaml","$root/test-output"))
 return
}
if($Only -eq 'MicFragments'){
 $asm.GetType('Dive').GetMethod('CheckMicFragments').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -eq 'Confidence'){
 $asm.GetType('Offline').GetMethod('CheckVoiceConfidence').Invoke($null,@())
 $asm.GetType('Dive').GetMethod('CheckVoiceNegatives').Invoke($null,@())
 return
}
if($Only -eq 'Writes'){
 $asm.GetType('Dive').GetMethod('CheckFieldWrites').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -eq 'Onset'){
 $asm.GetType('Dive').GetMethod('CheckOnset').Invoke($null,@("$root/.scratch/voice-fix"))
 return
}
if($Only -eq 'StopTail'){
 $asm.GetType('Dive').GetMethod('CheckStopTail').Invoke($null,@())
 return
}
if($Only -eq 'Hints'){
 $asm.GetType('Dive').GetMethod('CheckHintSamples').Invoke($null,@("$root/test-output/$Log"))
 return
}
if($Only -eq 'NativeTransfer'){
 if(!$BuildHash){$BuildHash=(Get-FileHash -LiteralPath "$work/Skydive.exe").Hash}
 try{$asm.GetType('Dive').GetMethod('CheckNativeTransfer').Invoke($null,@("$PSScriptRoot/desktop-peer.ps1",$BuildHash))}
 catch{Write-Output ($_.Exception.ToString());throw}
 return
}
if($Only -eq 'PrivateDesktop'){
 try{$asm.GetType('Dive').GetMethod('CheckPrivateDesktop').Invoke($null,@("$root/Bar.xaml"))}
 catch{Write-Output ($_.Exception.GetBaseException().ToString());throw}
 return
}
if($Only -eq 'CaptureGap'){
 $asm.GetType('Dive').GetMethod('CheckCaptureGap').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -eq 'RejectedStop'){
 $asm.GetType('Dive').GetMethod('CheckRejectedStop').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -eq 'Interrupt'){
 $asm.GetType('Dive').GetMethod('CheckQueuedControls').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -eq 'FileOrder'){
 try{$asm.GetType('Dive').GetMethod('CheckFileOrder').Invoke($null,@($work,"$root/Bar.xaml"))}
 catch{Write-Output ($_.Exception.GetBaseException().ToString());throw}
 return
}
if($Only -eq 'Drop'){
 $asm.GetType('Dive').GetMethod('CheckFileIdentity').Invoke($null,@($work))
 $asm.GetType('Dive').GetMethod('CheckFileQueries').Invoke($null,@($work,"$root/Bar.xaml"))
 return
}
if($Only -eq 'ControlActions'){
 $asm.GetType('Dive').GetMethod('CheckControlActions').Invoke($null,@())
 return
}
if($Only -eq 'Slider'){
 $asm.GetType('Dive').GetMethod('CheckSlider').Invoke($null,@())
 return
}
if($Only -eq 'DragTiming'){
 $asm.GetType('Dive').GetMethod('CheckDragTiming').Invoke($null,@())
 return
}
if($Only -eq 'PixelTravel'){
 $asm.GetType('Dive').GetMethod('CheckPixelTravel').Invoke($null,@())
 return
}
if($Only -eq 'Drag'){
 $asm.GetType('Dive').GetMethod('CheckPixelTravel').Invoke($null,@())
 $asm.GetType('Dive').GetMethod('CheckIndependentDrag').Invoke($null,@())
 return
}
if($Only -eq 'WindowBinding'){
 $asm.GetType('Dive').GetMethod('CheckWindowBinding').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -eq 'WindowFocus'){
 $asm.GetType('Dive').GetMethod('CheckProviderReads').Invoke($null,@())
 $asm.GetType('Dive').GetMethod('CheckFocusRequests').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -eq 'WindowSpeech'){
 $asm.GetType('Dive').GetMethod('CheckChoiceSpeech').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -eq 'Routes'){
 $asm.GetType('Dive').GetMethod('CheckReferenceRoutes').Invoke($null,@("$root/Bar.xaml"))
 return
}
if($Only -in 'VoiceSoak','VoiceSoakRaw','VoiceSoakParsed','VoiceSoakPacedRaw','VoiceSoakMeter','VoiceStartup','VoiceStartupCold','VoiceRestart'){
 $asm.GetType('Offline').GetMethod('CheckVoiceSoak').Invoke($null,@($Only))
 return
}
if($Only -eq 'VoiceThreads'){
 try{$asm.GetType('Offline').GetMethod('CheckVoiceThreads').Invoke($null,@())}
 catch{Write-Output ($_.Exception.GetBaseException().ToString());throw}
 return
}
if($Only -eq 'AudioBuffers'){
 $asm.GetType('Offline').GetMethod('CheckAudioBuffers').Invoke($null,@())
 return
}
if($Only -eq 'Download'){
 $asm.GetType('Dive').GetMethod('CheckVoiceDownloads').Invoke($null,@())
 return
}
if(!$Only){$asm.GetType('Dive').GetMethod('CheckVoiceReferences').Invoke($null,@("$root/test-output/$Log"))}
if($Dispatch -or $Only -eq 'Dispatch'){
 $asm.GetType('Dive').GetMethod('CheckRejectedFinals').Invoke($null,@("$root/Bar.xaml"))
}
if($Stress -or $Only -eq 'Stress'){
 $asm.GetType('Dive').GetMethod('CheckCaptureStress').Invoke($null,@())
}
if($CheckSeek -or $Only -eq 'CheckSeek'){
 $old=$env:TEMP,$env:TMP
 try{
  $env:TEMP=$env:TMP=$work
  & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /target:library /platform:x64 /codepage:65001 "/out:$work\ReplayCheck.dll" "$PSScriptRoot\VoiceReplay.cs"
  if($LASTEXITCODE){throw 'Build seek check failed'}
  $bench=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$work/ReplayCheck.dll"))
  $bench.GetType('VoiceReplay').GetMethod('CheckSeek').Invoke($null,@("$root/.scratch/voice-fix"))
 }finally{$env:TEMP,$env:TMP=$old}
}
if($Only -eq 'ArchiveRecovery'){
 $asm.GetType('Dive').GetMethod('CheckArchiveRecovery').Invoke($null,@("$root/.scratch/voice-fix/download",$work))
 $asm.GetType('Dive').GetMethod('CheckComponentRepair').Invoke($null,@("$root/.scratch/voice-fix/download",$work))
 return
}
if($Repair -or $Only -eq 'Repair'){
 $asm.GetType('Dive').GetMethod('CheckIsolatedRepair').Invoke($null,@("$root/.scratch/voice-fix/download",$work))
}
