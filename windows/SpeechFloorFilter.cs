using System;

// 16 kHz, signed 16-bit mono. Used only by the synchronous main decoder.
// Leave the original packet intact for endpoint detection and control review.
internal sealed partial class SpeechFloorFilter {
   const int maxSamples=800;
   readonly double[] sum=new double[maxSamples];
   // Keep common durations independent of variable length driver reads.
   // Four rotating extra slots bound the cache even for arbitrary lengths.
   const int common=5;
   readonly byte[][] outputs=new byte[common+4][];
   int nextExtra=common;
   byte[] activeOutput;
   internal void ReleaseOutput(){
     if(activeOutput==null)return;
     Array.Clear(activeOutput,0,activeOutput.Length);
     activeOutput=null;
   }
   byte[] Output(int count){
     int slot=count==80?0:count==160?1:count==320?2:count==400?3:count==800?4:common;
     if(slot==common){
       while(slot<outputs.Length&&(outputs[slot]==null||outputs[slot].Length!=count*2))slot++;
       if(slot==outputs.Length){
         slot=nextExtra++;
         if(nextExtra==outputs.Length)nextExtra=common;
         outputs[slot]=new byte[count*2];
       }
     }
     if(outputs[slot]==null)outputs[slot]=new byte[count*2];
     return activeOutput=outputs[slot];
   }
   double rmsFloor,noise;
   int learned,remaining;
   int onsetBudget,unvoiced,enhanced;

   public void Reset(){
     learned=remaining=0;
     onsetBudget=unvoiced=enhanced=0;
     rmsFloor=noise=0;
     Array.Clear(real,0,n);Array.Clear(imag,0,n);
     Array.Clear(power,0,power.Length);Array.Clear(sum,0,sum.Length);
     ReleaseOutput();
   }

   // Returned scratch space is valid until the next call. Learn only a
   // stationary floor for 400 ms. Expire after 3 s without a fresh estimate.
   public byte[] Apply(byte[] data,double rms,int peak,bool idle=true){
     ReleaseOutput();
     int count=data.Length/2;
     if(count<80||count>maxSamples||(data.Length&1)!=0||rms<150&&peak<450){
       if(remaining>0)Reset();
       learned=0;
       return data;
     }
     if(remaining>0&&(remaining-=count)<=0)Reset();
     if(rms>=205&&rms<320&&peak<600){
       if(Math.Abs(rms-rmsFloor)>rmsFloor*.12){
         if(remaining>0)Reset();
         learned=0;
       }
       // Never renew the estimate from a pause within a decoded sentence.
       if(idle){
         learned=Math.Min(16000,learned+count);
         rmsFloor+=(rms-rmsFloor)*count/learned;
         if(learned>=6400){
           noise=rmsFloor*rmsFloor;
           remaining=48000;
           onsetBudget=4000;unvoiced=enhanced=0;
         }
       }else learned=0;
     }else learned=0;
     if(remaining==0)return data;
     var result=Output(count);
     FilterBands(data,result,count,OpeningMix(data,count,rms,peak));
     return result;
   }

   // A weak unvoiced onset can overlap the stationary floor long before
   // the activity detector sees a vowel. Use only the first 250 ms after
   // learning. Require 80 ms of sustained crossings above that floor.
   double OpeningMix(byte[] data,int count,double rms,int peak){
     if(onsetBudget>0){
       onsetBudget=Math.Max(0,onsetBudget-count);
       if(peak>=rmsFloor*2.5&&rms>=rmsFloor*1.15&&rms<=rmsFloor*3){
         int changes=0;
         for(int i=3;i<data.Length;i+=2)
           if(((data[i]^data[i-2])&128)!=0)changes++;
         unvoiced=changes>=count*.45?unvoiced+count:0;
         if(unvoiced>=1280){enhanced=9600;onsetBudget=0;}
       }else{
         unvoiced=0;
         if(rms>rmsFloor*3)onsetBudget=0;
       }
     }
     if(enhanced<=0)return .25;
     enhanced=Math.Max(0,enhanced-count);
     return 1;
   }

   // A sine window with 50% overlap adds to unity after synthesis.
   // Mirror at packet edges to avoid waiting for the following packet.
   const int n=256,hop=n/2;
   static readonly double[] win=new double[n],cos=new double[hop],sin=new double[hop];
   readonly double[] real=new double[n],imag=new double[n],power=new double[hop+1];
   static SpeechFloorFilter(){
     for(int i=0;i<n;i++)win[i]=Math.Sin((i+.5)*Math.PI/n);
     for(int i=0;i<hop;i++){cos[i]=Math.Cos(2*i*Math.PI/n);sin[i]=Math.Sin(2*i*Math.PI/n);}
   }
   void Transform(bool inverse){
     int j=0;
     for(int i=1;i<n;i++){
       int bit=hop;
       while((j&bit)!=0){j^=bit;bit>>=1;}
       j^=bit;
       if(i<=j)continue;
       double v=real[i];real[i]=real[j];real[j]=v;
       v=imag[i];imag[i]=imag[j];imag[j]=v;
     }
     for(int half=1;half<n;half*=2)
       for(int start=0;start<n;start+=half*2)
         for(int k=0;k<half;k++){
           int a=start+k,b=a+half,idx=k*hop/half;
           double c=cos[idx],s=inverse?sin[idx]:-sin[idx];
           double x=real[b]*c-imag[b]*s,y=real[b]*s+imag[b]*c;
           real[b]=real[a]-x;imag[b]=imag[a]-y;
           real[a]+=x;imag[a]+=y;
         }
   }
   void FilterBands(byte[] input,byte[] output,int count,double mix){
     Array.Clear(sum,0,count);
     for(int at=-hop;at<count;at+=hop){
       for(int i=0;i<n;i++){
         int pos=at+i;
         if(pos<0)pos=-pos-1;
         pos%=count*2;
         if(pos>=count)pos=count*2-1-pos;
         real[i]=win[i]*BitConverter.ToInt16(input,2*pos);
         imag[i]=0;
       }
       Transform(false);
       for(int i=0;i<=hop;i++)power[i]=real[i]*real[i]+imag[i]*imag[i];
       for(int i=0;i<n;i++){
         int b=Math.Min(i,n-i);
         double energy=power[b]+power[Math.Max(0,b-1)]+power[Math.Min(hop,b+1)];
         double weight=Math.Max(.2,1-3*noise*hop/Math.Max(1,energy));
         weight=1-mix+mix*weight;
         real[i]*=weight;imag[i]*=weight;
       }
       Transform(true);
       for(int i=Math.Max(0,-at);i<n&&at+i<count;i++)sum[at+i]+=win[i]*real[i]/n;
     }
     for(int i=0;i<count;i++){
       int v=(int)Math.Max(-32768,Math.Min(32767,sum[i]));
       output[2*i]=(byte)v;output[2*i+1]=(byte)(v>>8);
     }
   }
}
