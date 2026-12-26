using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;

partial class Dive {
 const string engineUrl="https://files.pythonhosted.org/packages/c0/4c/deb0861f7da9696f8a255f1731bb73e9412cca29c4b3888a3fcb2a930a59/vosk-0.3.45-py3-none-win_amd64.whl";
 const string modelUrl="https://alphacephei.com/vosk/models/vosk-model-small-cn-0.22.zip";
 static WebClient downloading;
 static void CheckVoiceFile(string path,string expected){
   using(var sha=SHA256.Create())
   using(var file=File.OpenRead(path))
     if(BitConverter.ToString(sha.ComputeHash(file)).Replace("-","")!=expected)
       throw new InvalidDataException("语音文件校验失败");
 }
 static void InstallVoice(string temp,string dest){
   string engine=Path.Combine(temp,"vosk.zip"),model=Path.Combine(temp,"cn.zip");
   CheckVoiceFile(engine,"6994DDC68556C7E5730C3B6F6BAD13320E3519B13CE3ED2AA25A86724E7C10AC");
   CheckVoiceFile(model,"3AF8B0E7E0F835AE9D414CE5DF580237A3CFB08D586C9FBBB0F7FF29AD5B14BA");
   string stage=Path.Combine(temp,"stage");
   Directory.CreateDirectory(stage);
   using(var zip=ZipFile.OpenRead(engine))
     foreach(var dll in new[]{"libvosk.dll","libwinpthread-1.dll","libstdc++-6.dll","libgcc_s_seh-1.dll"})
       zip.GetEntry("vosk/"+dll).ExtractToFile(Path.Combine(stage,dll));
   ZipFile.ExtractToDirectory(model,stage);
   if(!File.Exists(Path.Combine(stage,"vosk-model-small-cn-0.22","am","final.mdl")))throw new InvalidDataException();
   Directory.Move(stage,dest);
 }
 static async void OfferVoiceDownload(){
   if(downloading!=null){downloading.CancelAsync();return;}
   if(busy||MessageBox.Show(bar,"从 PyPI 和 Vosk 官网下载中文离线识别组件（约 55 MB）？下载时再点麦克风可取消。完成后不会自动开麦。","安装中文语音",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
   string temp=Path.Combine(SpeechAssets.Output,"download-"+Guid.NewGuid().ToString("N"));
   using(var client=new WebClient()){
     downloading=client;
     string result;
     try{
       Directory.CreateDirectory(temp);
       client.DownloadProgressChanged+=(s,e)=>Btn("mic").ToolTip="正在下载 · "+e.ProgressPercentage+"% · 点击取消";
       status.Text="正在安装中文语音，点击麦克风取消下载";resultVisible=true;
       await client.DownloadFileTaskAsync(new Uri(engineUrl),Path.Combine(temp,"vosk.zip"));
       await client.DownloadFileTaskAsync(new Uri(modelUrl),Path.Combine(temp,"cn.zip"));
       await Task.Run(()=>InstallVoice(temp,SpeechAssets.Root));
       result="中文语音已安装，再点麦克风确认开启。";
     }catch(OperationCanceledException){result="已取消语音下载";}
     catch(Exception e){result="语音安装失败 · "+e.Message+"。仍可输入文字。";}
     finally{
       downloading=null;
       Btn("mic").ToolTip="连续语音 · Ctrl + D";
       try{if(Directory.Exists(temp))Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}
     }
     if(!busy&&input.Text.Length==0){status.Text=result;resultVisible=true;SyncDisplay();}
   }
 }
}
