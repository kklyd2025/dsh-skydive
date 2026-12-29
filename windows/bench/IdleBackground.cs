using System;

// Instrumented PCM replays only. Test whether an already completed phrase
// followed by long periods of noise affects the next word. Do not enable
// during capture without evaluating soft and distant speakers separately.
sealed partial class Offline {
 readonly bool testIdle=Environment.GetEnvironmentVariable("SKYDIVE_BENCH_IDLE")=="1";
 bool waitingIdle;
 int idleCount;
 double idleLevel;
 void TestIdleStart(bool natural,string text,double rms,int peak){
   idleCount=0;
   idleLevel=rms;
   waitingIdle=testIdle&&natural&&text.Length>0&&!CatchingUp&&!activity.Talking&&
     rms>=205&&rms<320&&peak<600;
 }
 bool TestBackground(byte[] data,double rms,int peak){
   if(!waitingIdle)return false;
   if(data.Length!=1600||previous.Length!=0||CatchingUp||activity.Talking||
      rms<205||rms>=320||peak>=600||Math.Abs(rms-idleLevel)>idleLevel*.12)
     return waitingIdle=false;
   // A sustained voiced sound can have a low peak. Keep correlated
   // or tonal frames and all following audio until another natural final.
   long lag=0;
   int last=BitConverter.ToInt16(data,0);
   for(int i=2;i<data.Length;i+=2){
     int v=BitConverter.ToInt16(data,i);
     lag+=last*v;last=v;
   }
   if(Math.Abs(lag)>rms*rms*800*.16)return waitingIdle=false;
   idleCount=Math.Min(20,idleCount+1);
   idleLevel+=(rms-idleLevel)/idleCount;
   if(idleCount<=9)return false;
   TraceControl("idle","ms",50,rms);
   return true;
 }
}
