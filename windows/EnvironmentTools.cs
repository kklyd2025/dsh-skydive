using System;
using System.IO;
using System.IO.Compression;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Geolocation;
using Windows.Security.Authorization.AppCapabilityAccess;

partial class Dive {
 // The broker returns a coarse place only. No raw coordinates, OS identifiers,
 // page names or user text cross this interface.
 internal sealed class EnvironmentFact {
   internal readonly string field,value,source;
   internal EnvironmentFact(string key,string text,string origin){field=key;value=text;source=origin;}
   internal string Prefix(){
     return value==null?"":(source=="device"?"按设备附近城市「":"按上次查询地区「")+value+"」查询。";
   }
 }
 static class EnvironmentTools {
   internal static bool PublicField(string field){
     return Array.IndexOf(publicFields,field)>=0;
   }
   static readonly string[] publicFields={"location","origin","destination","date","subject","constraint"};
   // A field is not a capability. Only explicitly registered providers
   // may use an OS sensor and an operation cannot invent a provider.
   static readonly System.Collections.Generic.Dictionary<string,Func<CancellationToken,Task<EnvironmentFact>>> providers=
     new System.Collections.Generic.Dictionary<string,Func<CancellationToken,Task<EnvironmentFact>>>{{"location",Device}};
   internal static bool Available(string key){return PublicField(key)&&providers.ContainsKey(key);}
   static int resolving;
   internal static string Nearest(double lat,double lon,double accuracy){
     if(!(Math.Abs(lat)<=90&&Math.Abs(lon)<=180&&accuracy>=0&&accuracy<=5000))return null;
     double scale=Math.Cos(lat*Math.PI/180),best=Double.MaxValue,closest=Double.MaxValue;
     double other=Double.MaxValue;
     string result=null,country=null;
     using(var bytes=new MemoryStream(Convert.FromBase64String(String.Concat(cityIndex))))
     using(var zip=new GZipStream(bytes,CompressionMode.Decompress))
     using(var reader=new StreamReader(zip)){
       string line;
       while((line=reader.ReadLine())!=null){
         var p=line.Split('\t');
         double dy=Int32.Parse(p[0],CultureInfo.InvariantCulture)/1000.0-lat;
         if(Math.Abs(dy)>0.4)continue;
         double dx=Math.Abs(Int32.Parse(p[1],CultureInfo.InvariantCulture)/1000.0-lon);
         dx=Math.Min(dx,360-dx)*scale;
         double km=Math.Sqrt(dx*dx+dy*dy)*111.2;
         if(km+accuracy/1000.0>35)continue;
         if(km<closest){
           if(country!=p[2])other=closest;
           closest=km;country=p[2];
         }else if(country!=p[2])other=Math.Min(other,km);
         // Prefer a major nearby centre over a suburb at comparable distance.
         double score=km-Math.Min(12,Math.Log10(Math.Max(1,Int32.Parse(p[3],CultureInfo.InvariantCulture)/15000.0))*4);
         if(score<best){best=score;result=p[4];}
       }
     }
     return result!=null&&other-closest>Math.Max(12,accuracy/500.0)&&RecentArea.Eligible(result)?result:null;
   }
   static bool Allowed(){
     // Never request access, enable the service or use the default position.
     return AppCapability.Create("location").CheckAccess()==AppCapabilityAccessStatus.Allowed;
   }
   static async Task<EnvironmentFact> Device(CancellationToken stop){
     try{
       stop.ThrowIfCancellationRequested();
       if(!Allowed())return new EnvironmentFact("location",null,"denied");
       var locator=new Geolocator{DesiredAccuracy=PositionAccuracy.Default};
       var fix=await locator.GetGeopositionAsync(TimeSpan.FromMinutes(5),TimeSpan.FromSeconds(2)).AsTask(stop).ConfigureAwait(false);
       stop.ThrowIfCancellationRequested();
       var coord=fix.Coordinate;
       var age=DateTimeOffset.UtcNow-coord.Timestamp;
       if(age<TimeSpan.Zero||age>TimeSpan.FromMinutes(5)||coord.PositionSource==PositionSource.Default||
          coord.PositionSource==PositionSource.IPAddress||coord.PositionSource==PositionSource.Unknown||!Allowed())
         return new EnvironmentFact("location",null,"unreliable");
       var point=coord.Point.Position;
       var city=Nearest(point.Latitude,point.Longitude,coord.Accuracy);
       return new EnvironmentFact("location",city,city==null?"uncertain":"device");
     }catch(UnauthorizedAccessException){return new EnvironmentFact("location",null,"denied");}
     catch(OperationCanceledException){return new EnvironmentFact("location",null,"timeout");}
     catch(Exception){return new EnvironmentFact("location",null,"unavailable");}
   }
   internal static async Task<EnvironmentFact> Resolve(string field,Func<bool> current,Func<CancellationToken,Task<EnvironmentFact>> provider=null){
     if(!Available(field)||!current())return null;
     if(Interlocked.CompareExchange(ref resolving,1,0)!=0)return null;
     using(var limit=new CancellationTokenSource(2300)){
       var token=limit.Token;
       var work=Task.Run(async ()=>{
         try{return await (provider??providers[field])(token).ConfigureAwait(false);}
         finally{Interlocked.Exchange(ref resolving,0);}
       });
       while(!work.IsCompleted){
         await Task.WhenAny(work,Task.Delay(60));
         if(!current()||token.IsCancellationRequested){
           limit.Cancel();ObserveLateProvider(work);
           return current()?new EnvironmentFact(field,null,"timeout"):null;
         }
       }
       if(!current()){ObserveLateProvider(work);return null;}
       try{return await work;}catch(Exception){return new EnvironmentFact(field,null,"unavailable");}
     }
   }
 }
}
