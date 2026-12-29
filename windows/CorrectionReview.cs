using System;
using Windows.Data.Json;

sealed partial class Offline {
 // Keep the unrestricted decoder's score intact. Only one weak connector
 // or discarded page name can be checked. Never rescore a weak destination.
 bool correctionEligible;
 // A long quiet endpoint can push 不对 out of the three-second window.
 // Save only the overwritten prefix while a complete correction
 // stays unchanged and quiet. The normal control ring must
 // keep receiving every sample, including a new interrupt.
 const int maxCorrectionShift=32000;
 byte[] correctionPrefix;
 int prefixBytes;
 int backgroundSamples;
 double backgroundRms;
 string quietCorrection;
 void ForgetCorrection(){
   if(correctionPrefix!=null)Array.Clear(correctionPrefix,0,prefixBytes);
   prefixBytes=0;quietCorrection=null;
   backgroundSamples=0;backgroundRms=0;
 }
 void TrackCorrectionTail(int frameBytes,double rms=0,int peak=0){
   int count=frameBytes/2;
   // Steady noise above the normal silence threshold can also push 不对
   // out of the ring. This only selects review audio after a natural final.
   // It never shortens an endpoint or supplies a missing word.
   if(count<80||count>800||rms<205||rms>=320||peak>=600||CatchingUp||stopped||
      backgroundSamples!=0&&Math.Abs(rms-backgroundRms)>backgroundRms*.12){
     backgroundSamples=0;backgroundRms=0;
   }else{
     backgroundSamples=Math.Min(32000,backgroundSamples+count);
     backgroundRms+=(rms-backgroundRms)*count/backgroundSamples;
   }
   bool noise=backgroundSamples>0;
   int tail=noise?backgroundSamples:silentSamples;
   if(quietCorrection!=null&&(previous!=quietCorrection||tail<=count||CatchingUp||
      stopped||prefixBytes+frameBytes>maxCorrectionShift)){
     ForgetCorrection();return;
   }
   // Leave at least 550 ms quiet at the end of the reviewed clip.
   if(quietCorrection==null){
     if(tail-count<8800||tail-count>=9600||
        frameBytes>maxCorrectionShift||recentSize!=recent.Length||CatchingUp||stopped||
        !CorrectionShape(previous)||!noise&&!AbandonedHome(previous))return;
     quietCorrection=previous;
     if(correctionPrefix==null)correctionPrefix=new byte[maxCorrectionShift];
   }
   int first=Math.Min(frameBytes,recent.Length-recentPos);
   Buffer.BlockCopy(recent,recentPos,correctionPrefix,prefixBytes,first);
   if(first<frameBytes)Buffer.BlockCopy(recent,0,correctionPrefix,prefixBytes+first,frameBytes-first);
   prefixBytes+=frameBytes;
 }
 int ReviewPrefix(bool correction){
   return correction&&prefixBytes>0&&previous==quietCorrection&&recentSize==recent.Length?prefixBytes:0;
 }
 // The decoder pipe is synchronous. Write the three ordered slices directly
 // while Feed still owns the ring, without allocating a three-second copy.
 void WriteReview(System.IO.BinaryWriter writer,bool correction){
   int prefix=ReviewPrefix(correction);
   int start=recentSize==recent.Length?recentPos:0;
   int count=recentSize-prefix;
   int first=Math.Min(count,recent.Length-start);
   writer.Write(recentSize);
   if(prefix!=0)writer.Write(correctionPrefix,0,prefix);
   if(first!=0)writer.Write(recent,start,first);
   if(first<count)writer.Write(recent,0,count-first);
 }
 byte[] ReviewAudio(bool correction){
   var audio=RecentAudio();
   if(ReviewPrefix(correction)!=0){
     Buffer.BlockCopy(audio,0,audio,prefixBytes,audio.Length-prefixBytes);
     Buffer.BlockCopy(correctionPrefix,0,audio,0,prefixBytes);
   }
   return audio;
 }
 const string correctionWords="[\"不 对 改 成\",\"不 对 改为\",\"不 对 换 成\",\"说 错 了\",\"不要\",\"别\",\"停止\",\"取消\",\"点击\",\"输入\",\"搜索\",\"删除\",\"保存\",\"发送\",\"打开 设置\",\"打开 帮助\",\"打开 主页\",\"打开 首页\",\"向上 滚动\",\"向下 滚动\",\"[unk]\"]";
 static bool CorrectionPage(string text){
   return text=="打开帮助"||text=="打开设置"||text=="打开主页"||text=="打开首页";
 }
 // 主业 is a plausible mishearing of 主页 only on the abandoned side.
 // Never reinterpret it as a destination or inside an input/search value.
 static bool AbandonedHome(string text){
   return text!=null&&text.Length==12&&text.StartsWith("打开主业",StringComparison.Ordinal);
 }
 static bool CorrectionShape(string text){
   return text!=null&&text.Length==12&&text.Substring(6,2)=="改成"&&
     (text.Substring(4,2)=="不对"||text.Substring(4,2)=="部队")&&
     (AbandonedHome(text)||CorrectionPage(text.Substring(0,4)))&&CorrectionPage(text.Substring(8))&&
     (AbandonedHome(text)?"打开主页":text.Substring(0,4))!=text.Substring(8);
 }
 static bool CheckCorrectionScores(string text,JsonArray rows){
   if(rows.Count!=7||!CorrectionShape(text))return false;
   int index=0,offset=0,weak=AbandonedHome(text)?1:2;
   foreach(var row in rows){
     if(row.ValueType!=JsonValueType.Object)return false;
     var word=row.GetObject();
     IJsonValue token,score;
     if(!word.TryGetValue("word",out token)||token.ValueType!=JsonValueType.String||
        !word.TryGetValue("conf",out score)||score.ValueType!=JsonValueType.Number)return false;
     int length=index==3||index==4?1:2;
     if(token.GetString()!=text.Substring(offset,length))return false;
     double value=score.GetNumber();
     if(index==weak?!(value>0&&value<.70):!(value>=.90&&value<=1))return false;
     offset+=length;index++;
   }
   return true;
 }
 bool AgreesWithCorrection(string text,int stamp,int epoch,ShortReview review){
   return !stopped&&stamp==Revision&&!CatchingUp&&epoch==BacklogEpoch&&
     text==previous&&CorrectionShape(text)&&(AbandonedHome(text)||text.Substring(4,2)=="不对")&&
     review.Words==6&&review.Score>=.95&&review.Score<=1&&review.Text=="不对"+text.Substring(6);
 }
 bool TryCorrection(string text,int stamp,CaptureQueue queue,int arrival){
   if(text!=previous||!CorrectionShape(text)||scoredWords!=7||recentSize!=recent.Length||
      stopped||stamp!=Revision||CatchingUp||queue!=null&&!queue.TimelyForReview(arrival))return false;
   int epoch=BacklogEpoch;
   var review=ReviewShortAudio(false,true);
   return AgreesWithCorrection(text,stamp,epoch,review);
 }
}
