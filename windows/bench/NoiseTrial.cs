using System;

// Only compiled into a disposable comparison. The production filter
// supplies the same learning and expiry rules to all variants.
sealed partial class Offline {
 int changedSamples;
 byte[] TrialInput(byte[] data,double rms,int peak){
   var filtered=speechFilter.Apply(data,rms,peak,LearnBackground());
   if(!Object.ReferenceEquals(filtered,data))changedSamples+=data.Length/2;
   return filtered;
 }
}

internal sealed partial class SpeechFloorFilter {
   double gain=1;
   void FilterEnvelope(byte[] data,byte[] result,int count){
     for(int at=0;at<count;at+=160){
       int len=Math.Min(160,count-at);
       double energy=0;
       for(int j=at;j<at+len;j++){
         double v=BitConverter.ToInt16(data,2*j);
         energy+=v*v;
       }
       double target=Math.Max(.24,1-noise*len/Math.Max(1,energy));
       for(int j=at;j<at+len;j++){
         gain+=(target-gain)*(target>gain?.15:.045);
         int v=(int)(BitConverter.ToInt16(data,2*j)*gain);
         result[2*j]=(byte)v;result[2*j+1]=(byte)(v>>8);
       }
     }
   }
}
