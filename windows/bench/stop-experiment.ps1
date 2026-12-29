# Build-only experiment. Never inject into the packaged app.
param([string]$Source)
$src=[IO.File]::ReadAllText($Source)
$anchor='if(portable)RememberAudio(samples);'
$endpoint='if(state==0&&portable&&!CatchingUp&&silentSamples>=4800'
if(!$src.Contains($anchor) -or !$src.Contains($endpoint)){throw 'Offline source changed'}
$src=$src.Replace('int silentSamples;', 'int silentSamples,stopQuiet;')
$src=$src.Replace($anchor,@"
       // Count moderate stationary background only after an exact stop partial.
       stopQuiet=previous=="停止"&&rms<320&&peak<650?Math.Min(16000,stopQuiet+samples.Length/2):0;
       if(portable)RememberAudio(samples);
"@)
$src=$src.Replace($endpoint,@"
       if(state==0&&portable&&!CatchingUp&&silentSamples<4800&&stopQuiet>=6400&&text=="停止"){
         text=Decode(vosk_recognizer_final_result(rec),true);
         // Never pass an unrelated rescored action through the fast path.
         if(text!="停止")text="";
         state=1;
       }
       if(state==0&&portable&&!CatchingUp&&silentSamples>=4800
"@)
[IO.File]::WriteAllText($Source,$src)
