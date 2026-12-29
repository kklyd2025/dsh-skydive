using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

// Only linked into a diagnostic copy. Each full-vocabulary comparison
// starts with no preceding command history. Never publish its output.
sealed partial class Offline {
 public string MuteProbe;
 string CompareVocabulary(byte[] audio){
   var t=Stopwatch.StartNew();
   var reader=vosk_recognizer_new(model,16000);
   if(reader==IntPtr.Zero)throw new Exception("No diagnostic recognizer");
   var pin=GCHandle.Alloc(audio,GCHandleType.Pinned);
   try{
     vosk_recognizer_set_words(reader,1);
     if(vosk_recognizer_accept_waveform(reader,pin.AddrOfPinnedObject(),audio.Length)<0)
       throw new Exception("Mute diagnostic decode failed");
     string text=Decode(vosk_recognizer_final_result(reader),true);
     return text+"/"+scoredWords+"/"+confidence.ToString("F4")+"/"+t.ElapsedMilliseconds;
   }finally{pin.Free();vosk_recognizer_free(reader);}
 }
 void CompareMute(string text){
   if(String.IsNullOrEmpty(text))return;
   int words=scoredWords;
   double score=confidence;
   var audio=new byte[recentSize];
   int start=recentSize==recent.Length?recentPos:0;
   Buffer.BlockCopy(recent,start,audio,0,recentSize-start);
   if(start>0)Buffer.BlockCopy(recent,0,audio,recentSize-start,start);
   try{
     var elapsed=Stopwatch.StartNew();
     var review=ReviewShortAudio(true);
     MuteProbe=" primary="+text+"/"+words+"/"+score.ToString("F4")+" tailMs="+recentSize/32+
       " grammar="+review.Text+"/"+review.Words+"/"+review.Score.ToString("F4")+"/"+elapsed.ElapsedMilliseconds+
       " fresh="+CompareVocabulary(audio);
     // Compare a copy with reduced stationary background. No time trimming.
     for(int i=0;i<audio.Length;i+=320){
       int end=Math.Min(audio.Length,i+320),peak=0;
       for(int p=i;p<end;p+=2)peak=Math.Max(peak,Math.Abs((int)BitConverter.ToInt16(audio,p)));
       if(peak>650)continue;
       for(int p=i;p<end;p+=2){
         int sample=BitConverter.ToInt16(audio,p)/4;
         audio[p]=(byte)sample;audio[p+1]=(byte)(sample>>8);
       }
     }
     MuteProbe+=" reduced="+CompareVocabulary(audio);
   }finally{confidence=score;scoredWords=words;}
 }
}
