param([int]$NativeId,[string]$Started,[string]$Run)
$ErrorActionPreference='Stop'
if($Run -notmatch '^[a-z0-9-]{1,40}$'){throw 'Bad run name'}
$p=Get-Process -Id $NativeId
if($p.StartTime.ToString('yyyyMMddHHmmss') -ne $Started -or $p.Path -ne (Join-Path $HOME '.dsh/plugins/dsh-skydive-plus/Skydive.exe')){throw 'Different native process'}
$log=Join-Path (Resolve-Path ./test-output) "skydive-exit-$Run.log"
# Keep a handle with only SYNCHRONIZE and PROCESS_QUERY_LIMITED_INFORMATION.
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class NativeExitWatch {
 [DllImport("kernel32.dll",SetLastError=true)] public static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
 [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr handle,uint timeout);
 [DllImport("kernel32.dll")] public static extern bool GetExitCodeProcess(IntPtr handle,out uint code);
 [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
}
"@
$handle=[NativeExitWatch]::OpenProcess(0x101000,$false,$NativeId)
if($handle -eq [IntPtr]::Zero){throw 'Native monitor unavailable'}
try{
 if((Get-Process -Id $NativeId).StartTime.ToString('yyyyMMddHHmmss') -ne $Started){throw 'Instance changed'}
 "WATCH pid=$NativeId time=$(Get-Date -Format o)"|Out-File -LiteralPath $log -NoClobber
 $state=[NativeExitWatch]::WaitForSingleObject($handle,10800000)
 [uint32]$code=0
 if($state -eq 0 -and [NativeExitWatch]::GetExitCodeProcess($handle,[ref]$code)){
  "EXIT code=0x$($code.ToString('X8')) time=$(Get-Date -Format o)"|Add-Content -LiteralPath $log
 }else{"WAIT state=$state time=$(Get-Date -Format o)"|Add-Content -LiteralPath $log}
}finally{[void][NativeExitWatch]::CloseHandle($handle)}
