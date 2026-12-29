# Build a decoder-only fixture from current sources without replacing WebReplay.
param([switch]$NativeTiming)
$ErrorActionPreference='Stop'
$project=(Resolve-Path "$PSScriptRoot/../..").Path
$scratch=(Resolve-Path "$project/.scratch").Path
$env:TEMP=$env:TMP=$env:TMPDIR=$scratch
if((Get-Item -LiteralPath $scratch).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected scratch link'}
$name=if($NativeTiming){'timed-decoder'}else{'replay-decoder'}
$work=[IO.Directory]::CreateDirectory("$scratch/$name")
if($work.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected fixture link'}
$inputs=@(Get-ChildItem "$project/windows/*.cs","$project/windows/checks/*.cs","$project/windows/Guide.xaml","$project/build.ps1")
foreach($item in Get-ChildItem -LiteralPath $work.FullName -Force){
 if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected fixture entry'}
 if($item.Name -notin $inputs.Name -and $item.Name -notin '.scratch','Skydive.exe'){throw "Unexpected file $item"}
}
$local=$work.FullName
foreach($file in $inputs){Copy-Item -LiteralPath $file.FullName -Destination $local -Force}
$assets="$local/SpeechAssets.cs"
$src=[IO.File]::ReadAllText($assets)
$start=$src.IndexOf('static string Locate()')
$end=$src.IndexOf('[DllImport',$start)
if($start -lt 0 -or $end -le $start){throw 'Fixture locator changed'}
$locator='static string Locate(){return File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"speech-root.txt")).Trim();} public static bool Portable{get{return true;}}'
[IO.File]::WriteAllText($assets,$src.Substring(0,$start)+$locator+$src.Substring($end))
if($NativeTiming){
 $file="$local/Offline.cs"
 $src=[IO.File]::ReadAllText($file)
 $methods=@'
 readonly long[,] timings=new long[256,3];
 int timedFrames;
 void SaveTimings(){
   if(timedFrames==0)return;
   var path=Environment.GetEnvironmentVariable("SKYDIVE_FIXTURE_TIMING");
   if(String.IsNullOrEmpty(path))return;
   using(var file=new StreamWriter(path,true)){
     file.WriteLine("child="+System.Diagnostics.Process.GetCurrentProcess().Id+" frames="+timedFrames+" unit=us");
     for(int i=0;i<timedFrames;i++)file.WriteLine((i+1)+" "+timings[i,0]+" "+timings[i,1]+" "+timings[i,2]);
   }
 }
 string DecodeNative(byte[] samples,int length,out int state){
   long begin=System.Diagnostics.Stopwatch.GetTimestamp();
'@
 $body=@'
   long accepted=System.Diagnostics.Stopwatch.GetTimestamp();
   var address=state==1?vosk_recognizer_result(rec):vosk_recognizer_partial_result(rec);
   long fetched=System.Diagnostics.Stopwatch.GetTimestamp();
   string answer=Decode(address,state==1);
   long done=System.Diagnostics.Stopwatch.GetTimestamp();
   if(timedFrames<256){
     long hz=System.Diagnostics.Stopwatch.Frequency;
     timings[timedFrames,0]=(accepted-begin)*1000000/hz;
     timings[timedFrames,1]=(fetched-accepted)*1000000/hz;
     timings[timedFrames++,2]=(done-fetched)*1000000/hz;
   }
   return answer;
'@
 $edits=[ordered]@{
   'string DecodeNative(byte[] samples,int length,out int state){'=$methods
   'return Decode(state==1?vosk_recognizer_result(rec):vosk_recognizer_partial_result(rec),state==1);'=$body
   'Stop();ReviewsDone().Wait();'='Stop();ReviewsDone().Wait();SaveTimings();'
 }
 foreach($edit in $edits.GetEnumerator()){
   if($src.IndexOf($edit.Key) -lt 0 -or $src.IndexOf($edit.Key) -ne $src.LastIndexOf($edit.Key)){throw "Timing hook changed $($edit.Key)"}
   $src=$src.Replace($edit.Key,$edit.Value)
 }
 [IO.File]::WriteAllText($file,$src)
 $timedHash=(Get-FileHash $file).Hash
}
& "$local/build.ps1" -CompileOnly
foreach($file in $inputs){
 if($file.Name -eq 'SpeechAssets.cs'){continue}
 if($NativeTiming -and $file.Name -eq 'Offline.cs'){
   if((Get-FileHash "$local/Offline.cs").Hash -ne $timedHash){throw 'Timed source changed'}
   "timingSource=$timedHash"
   continue
 }
 if((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath "$local/$($file.Name)").Hash){throw "Changed input $file"}
}
"verifiedInputs=$($inputs.Count-1-[int]$NativeTiming.IsPresent) locator=fixture-only decoder=$((Get-FileHash -LiteralPath "$local/Skydive.exe").Hash)"
