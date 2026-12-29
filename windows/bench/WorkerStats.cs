using System;
using System.Diagnostics;
sealed partial class Offline {
 public string WorkerMeasurements(){
   if(workerDecoder==null)return " workerPid=0 workerPrivateMiB=0 workerWorkingMiB=0 workerHandles=0 workerCpuMs=0 workerExit="+(DecoderExitCode.HasValue?DecoderExitCode.Value.ToString():"-");
   var p=workerDecoder.Child;
   if(p.HasExited)return " workerPid="+p.Id+" workerExit="+p.ExitCode;
   p.Refresh();
   return " workerPid="+p.Id+" workerPrivateMiB="+p.PrivateMemorySize64/1048576+
     " workerWorkingMiB="+p.WorkingSet64/1048576+" workerHandles="+p.HandleCount+
     " workerCpuMs="+(long)p.TotalProcessorTime.TotalMilliseconds+" workerExit=-";
 }
}
