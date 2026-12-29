param(
 [Parameter(Mandatory=$true)][ValidatePattern('^[a-z0-9][a-z0-9-]{0,60}$')][string]$Run,
 [Parameter(Mandatory=$true)][ValidatePattern('^[A-F0-9]{64}$')][string]$BuildHash,
 [switch]$Detail
)
# Isolated STA, reference assembly only. No entry point, audio or native model.
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$env:TEMP=$env:TMP=$env:TMPDIR="$root/.scratch"
$bytes=[IO.File]::ReadAllBytes("$root/.scratch/reference-check/Skydive.exe")
$sha=[Security.Cryptography.SHA256]::Create()
try{if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -ne $BuildHash){throw 'Changed reference build'}}
finally{$sha.Dispose()}
$assembly=[Reflection.Assembly]::Load($bytes)
$offline=$assembly.GetType('Offline',$true)
$session=$offline.GetMethod('PreviewOnlyEngine',[Reflection.BindingFlags]'Static,NonPublic')
$queue=$assembly.GetType('Offline+CaptureQueue',$true).GetConstructors()[0]
$ready=$queue.DeclaringType.GetMethod('PrepareDevice',[Reflection.BindingFlags]'Instance,NonPublic')
$sample=$offline.GetMethod('SampleSoak',[Reflection.BindingFlags]'Static,NonPublic')
$parse=$offline.GetMethod('PrepareResults',[Reflection.BindingFlags]'Instance,NonPublic')
$deadline=$assembly.GetType('Offline+PipeDeadline',$true).GetConstructors([Reflection.BindingFlags]'Instance,NonPublic')[0]
$noop=[Delegate]::CreateDelegate([Action],[Threading.Thread].GetMethod('MemoryBarrier'))
$process=[Diagnostics.Process]::GetCurrentProcess()
$counts=[object[]]@($process.Handle,[uint32]0)
$engine=$session.Invoke($null,$null)
$stop=[Delegate]::CreateDelegate([Action],$engine,$offline.GetMethod('Stop'))
$skip=$offline.GetMethod('SkipLiveDecoder',[Reflection.BindingFlags]'Instance,NonPublic')
$pcm=[byte[]]::new(640)
$parts='Meter','Parser','Timer','Owner','Thread','Queue','Queue','Thread','Owner','Timer','Parser','Meter'
if($Detail){
 $parts='Process','Stream','StoppedQueue','Drain','Drain','StoppedQueue','Stream','Process'
}
$path="$root/test-output/windows-$Run.log"
$log=[IO.StreamWriter]::new([IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read))
$log.AutoFlush=$true
try{
 $log.WriteLine("assembly=$BuildHash pid=$PID forcedGC=false")
 foreach($kind in $parts){
  for($i=0;$i -le 48;$i++){
   switch($kind){
    Process {
     $item=[Diagnostics.Process]::GetCurrentProcess()
     try{$null=$item.Handle;$null=$item.TotalProcessorTime}
     finally{$item.Dispose()}
    }
    Stream {
     $req=[IO.MemoryStream]::new(1024)
     $res=[IO.MemoryStream]::new(256)
     $reader=[IO.BinaryReader]::new($res)
     $writer=[IO.BinaryWriter]::new($req)
     $writer.Dispose();$reader.Dispose();$req.Dispose();$res.Dispose()
    }
    {$_ -in 'StoppedQueue','Drain'} {
     $owner=$session.Invoke($null,$null)
     $drain=[Delegate]::CreateDelegate([Action],$owner,$skip)
     $item=$queue.Invoke(@($owner,$drain))
     try{
      if(!$ready.Invoke($item,$null)){throw 'consumer stopped'}
      if($kind -eq 'Drain'){
       $item.Accept($pcm)
       $limit=[Diagnostics.Stopwatch]::StartNew()
       while($item.ProcessedFrames -ne 1){
        $item.CheckWorker()
        if($limit.ElapsedMilliseconds -gt 2000){throw 'packet timeout'}
        [Threading.Thread]::Sleep(1)
       }
      }
      $owner.Stop()
     }finally{$item.Dispose();$owner.Dispose()}
    }
    Meter { $null=$sample.Invoke($null,$counts) }
    Parser { $null=$parse.Invoke($engine,$null) }
    Timer { $item=$deadline.Invoke(@($engine,$stop,$true));$item.Dispose() }
    Owner { $item=$session.Invoke($null,$null);$item.Dispose() }
    Thread {
     $item=[Threading.Tasks.Task]::Factory.StartNew($noop,[Threading.CancellationToken]::None,
       [Threading.Tasks.TaskCreationOptions]::LongRunning,[Threading.Tasks.TaskScheduler]::Default)
     $item.Wait();$item.Dispose()
    }
    Queue {
     $item=$queue.Invoke(@($engine,$null))
     try{if(!$ready.Invoke($item,$null)){throw 'consumer stopped'}}
     finally{$item.Dispose()}
    }
   }
   if($i -eq 0){
    [Threading.Thread]::Sleep(25)
    $null=$sample.Invoke($null,$counts)
    $base=[int]$counts[1]
    $full=[GC]::CollectionCount(2)
    $young=[GC]::CollectionCount(0)
   }
  }
  [Threading.Thread]::Sleep(50)
  $null=$sample.Invoke($null,$counts)
  $line="part=$kind rounds=48 handles=$($counts[1]) delta=$([int]$counts[1]-$base) gen0=$([GC]::CollectionCount(0)-$young) gen2=$([GC]::CollectionCount(2)-$full)"
  $log.WriteLine($line)
  $line
 }
 $log.WriteLine('PASS isolated resource probes')
}finally{
 $engine.Dispose()
 $process.Dispose()
 $log.Dispose()
}
