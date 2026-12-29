param([ValidateSet('unfixed','release','hidden')][string]$Suite='unfixed')
$projectRoot=(Resolve-Path -LiteralPath "$PSScriptRoot/../..").Path
# Launch a real, temporary DSH Web process without restarting the user's desktop.
# This uses test windows and invokes the configured model for a read-only query.
$ErrorActionPreference='Stop'
$root=Join-Path $HOME '.dsh\plugins\dsh-skydive'
if($Suite -eq 'hidden'){$root=Join-Path $projectRoot '.scratch\update-test-0831'}
$app=Join-Path $env:LOCALAPPDATA 'Programs\DeepSeek Harness'
$exe=Join-Path $app 'DeepSeek Harness.exe'
$cli=Join-Path $app 'resources\app.asar\dsh\node_modules\@deepseek-ai\dsh-desktop-host\lib\cli.js'
$entry=(Resolve-Path -LiteralPath (Join-Path $root 'index.js')).Path.Replace('\','/')
$source=Get-Content -LiteralPath $entry -Raw -Encoding UTF8
if($source -notmatch '\./(native-[ab])/Skydive\.exe'){throw 'No installed native entry'}
$slot=$Matches[1]
$bin=Join-Path $root "$slot\Skydive.exe"
$version=(Get-Content -LiteralPath "$root\package.json" -Raw|ConvertFrom-Json).version
if($version -notmatch '^\d+\.\d+\.\d+$'){throw 'Invalid installed version'}
foreach($name in 'Skydive.exe','Bar.xaml','package.json','cordis.patch.yml','client.js'){
  $folder=if($name -in 'Skydive.exe','Bar.xaml'){Join-Path $root $slot}else{$root}
  if((Get-FileHash -LiteralPath (Join-Path $folder $name)).Hash -ne
     (Get-FileHash -LiteralPath (Join-Path $projectRoot $name)).Hash){throw "Build mismatch: $name"}
}
$expected=(Get-Content -LiteralPath "$projectRoot\index.js" -Raw -Encoding UTF8).Replace('./Skydive.exe',"./$slot/Skydive.exe")
if($source -cne $expected){throw 'Installed plugin entry changed'}
if(Get-Process Skydive -ErrorAction SilentlyContinue | Where-Object {$_.Path -eq $bin}){throw 'Selected build already running'}
$temp=[IO.Directory]::CreateDirectory("$projectRoot\.scratch\dsh-web").FullName
$out=[IO.Directory]::CreateDirectory("$projectRoot\test-output").FullName
$log=Join-Path $out "$slot\diagnostic.log"
$offset=if(Test-Path -LiteralPath $log){(Get-Item -LiteralPath $log).Length}else{0}
$patch=Join-Path $temp 'skydive-web.yml'
$module=$entry
if($Suite -eq 'hidden'){
  $module=(Join-Path $PSScriptRoot 'hidden-host.mjs').Replace('\','/')
  $patch=Join-Path $temp 'skydive-hidden-web.yml'
  $report=Join-Path $out "hidden-host-$version-$([DateTimeOffset]::Now.ToUnixTimeMilliseconds()).json"
}
$yaml=@"
- id: llm-pi-ai
  config:
    providers:
      opencode:
        apiKeyEnv: OPENCODE_API_KEY
        api: openai-completions
        baseURL: https://opencode.ai/inference/go/openai/v1
        headers:
          x-opencode-session: dsh-skydive-test
- insert:
    - id: skydive-acceptance
      name: '$($module.Replace("'","''"))'
      config:
        provider: opencode
        model: deepseek-v4.1-flash
        tray: true
"@
[IO.File]::WriteAllText($patch,$yaml,[Text.UTF8Encoding]::new($false))
$info=[Diagnostics.ProcessStartInfo]::new()
$info.FileName=$exe
$info.WorkingDirectory=$projectRoot
$info.UseShellExecute=$false
$info.CreateNoWindow=$true
# The startup banner contains a private local URL. Drain it without logging it.
$info.RedirectStandardOutput=$true
$info.RedirectStandardError=$true
$info.Arguments='--expose-internals "'+$cli+'" web --patch "'+$patch+'" --no-open --host 127.0.0.1 --port 0'
$info.EnvironmentVariables['ELECTRON_RUN_AS_NODE']='1'
$info.EnvironmentVariables['DSH_SKYDIVE_CHECK_ON_START']=$Suite
if($Suite -eq 'hidden'){
  $info.EnvironmentVariables['SKYDIVE_CHECK_ENTRY']=$entry
  $info.EnvironmentVariables['SKYDIVE_CHECK_OUTPUT']=$report
}
foreach($key in 'TEMP','TMP','TMPDIR'){$info.EnvironmentVariables[$key]=$temp}
$web=[Diagnostics.Process]::Start($info)
$stdout=$web.StandardOutput.BaseStream.CopyToAsync([IO.Stream]::Null)
$stderr=$web.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
$child=$null
try{
  Write-Output "DSH Web PID $($web.Id)"
  $timeout=if($Suite -eq 'release'){750}else{180}
  $watch=[Diagnostics.Stopwatch]::StartNew()
  $printed=0
  while($watch.Elapsed.TotalSeconds -lt $timeout){
    Start-Sleep -Seconds 1
    if($web.HasExited){throw "Web exited $($web.ExitCode)"}
    if(!$child){
      $record=Get-CimInstance Win32_Process -Filter "ParentProcessId=$($web.Id) AND Name='Skydive.exe'" |
        Where-Object {$_.ExecutablePath -eq $bin} | Select-Object -First 1 ProcessId,ParentProcessId,Name,CreationDate
      if(!$record){if($watch.Elapsed.TotalSeconds -gt 80){throw 'Skydive did not start'};continue}
      $child=Get-Process -Id $record.ProcessId
      if($child.Path -ne $bin){$child=$null;throw 'Unexpected child'}
      $record|ConvertTo-Json|Set-Content -Encoding utf8 -LiteralPath "$out\web-$($version.Replace('.',''))-$($child.Id)-parent.json"
    }
    if($Suite -eq 'hidden'){
      if(!(Test-Path -LiteralPath $report)){continue}
      $result=Get-Content -LiteralPath $report -Raw -Encoding UTF8|ConvertFrom-Json
      Write-Output "$report stage=$($result.stage) passed=$($result.passed) code=$($result.expected)"
      if($result.host -ne $web.Id -or $result.native -ne $child.Id -or !$result.passed){throw 'Hidden integration failed'}
      return
    }
    if($child.HasExited){throw 'Plugin exited'}
    if(!(Test-Path -LiteralPath $log)){continue}
    $stream=[IO.File]::Open($log,'Open','Read','ReadWrite')
    try{
      $stream.Position=$offset
      $reader=[IO.StreamReader]::new($stream)
      $lines=$reader.ReadToEnd().TrimEnd() -split '\r?\n'
    }finally{$stream.Dispose()}
    if(!($lines -match " BEGIN $($child.Id)$")){continue}
    $lines | Select-Object -Skip $printed | Where-Object {$_ -match 'case (start|error|finished)|chain (verified|started|error|model request)'}
    $printed=$lines.Count
    if($lines[-1] -match ' END$'){
      node "$PSScriptRoot\verify-host.mjs" $child.Id $Suite --archive
      if($LASTEXITCODE){throw 'Host checks failed, see archived evidence'}
      return
    }
  }
  throw 'Host verification timed out'
}finally{
  if(!$web.HasExited){Stop-Process -InputObject $web}
  if($child -and !$child.WaitForExit(7000) -and !$child.HasExited){Stop-Process -InputObject $child}
}
