using System;

sealed partial class Offline {
 // Only consider the uninterrupted blank interval immediately after a
 // natural final. Inspect raw samples before filtering. Never drop a packet.
 internal sealed class StationaryGap {
   int count=-1,epoch,lastArrival;
   double level;
   public void Reset(){count=-1;}
   static bool Background(double rms,int peak){
     return rms>=205&&rms<320&&peak<600;
   }
   public void Arm(bool eligible,double rms,int peak,int backlog,int arrival){
     count=eligible&&Background(rms,peak)?0:-1;
     level=rms;epoch=backlog;lastArrival=arrival;
   }
   static bool Unvoiced(byte[] pcm,double rms){
     // Reject correlated sounds (including tones) and short bursts inside
     // a low-average buffer. No FFT, extra buffer or capture-thread work.
     long lag1=0,lag2=0,block=0;
     int prior=0,older=0;
     double power=rms*rms;
     for(int i=0;i<1600;i+=2){
       int v=BitConverter.ToInt16(pcm,i);
       lag1+=v*prior;lag2+=v*older;
       older=prior;prior=v;
       block+=v*v;
       if((i+2)%400==0){
         if(block<power*200*.70||block>power*200*1.30)return false;
         block=0;
       }
     }
     return Math.Abs(lag1)<=power*800*.16&&Math.Abs(lag2)<=power*800*.16;
   }
   public bool Due(byte[] pcm,double rms,int peak,bool blank,int backlog,int arrival){
     if(count<0)return false;
     if(!blank||backlog!=epoch||unchecked((uint)(arrival-lastArrival))>150||
        pcm.Length!=1600||!Background(rms,peak)||Math.Abs(rms-level)>level*.12||!Unvoiced(pcm,rms)){
       Reset();return false;
     }
     lastArrival=arrival;
     level+=(rms-level)/Math.Min(20,++count);
     if(count<30)return false;
     Reset();return true;
   }
 }
 readonly StationaryGap stationary=new StationaryGap();
 bool CheckStationary(byte[] pcm,double rms,int peak,int stamp,int generation,CaptureQueue queue,int arrival){
   if(!stationary.Due(pcm,rms,peak,atBoundary&&!activity.Talking&&previous.Length==0&&!CatchingUp,BacklogEpoch,arrival)||
      stopped||stamp!=Revision||queue!=null&&!queue.ReadyForEndpoint(arrival))return true;
   // The 30th background packet is still delivered to the fresh segment.
   var noiseResult=FinishPacket();
   if(stopped||stamp!=Revision)return false;
   if(queue!=null)queue.CheckDecodedAge(generation,arrival);
   if(stopped||stamp!=Revision)return false;
   if(noiseResult.Length==0)return true;
   // An unexpected word without any onset or partial cannot start a task.
   // Keep explicit stops and pauses available. Do not infer a mute.
   if(Dive.EndpointInterrupt(noiseResult)&&noiseResult!="静音"&&noiseResult!="关闭麦克风")Publish(noiseResult,true,stamp);
   else if(Uncertain!=null)Uncertain("",stamp);
   return !stopped&&stamp==Revision;
 }
}
