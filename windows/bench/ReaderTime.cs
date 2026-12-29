using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Xml;
using System.Runtime.Serialization.Json;
using System.Web.Script.Serialization;
using Windows.Data.Json;

// One reader per fresh process, no model, host, microphone or desktop.
static class ReaderTime {
 const string initial="{\"partial\":\"\"}";
 const string final="{\"text\":\"打开 设置\",\"result\":[{\"word\":\"打开\",\"conf\":1.0},{\"word\":\"设置\",\"conf\":0.72}]}";
 static JavaScriptSerializer web;
 static string Web(string json,bool complete){
   if(web==null)web=new JavaScriptSerializer();
   var data=web.Deserialize<Dictionary<string,object>>(json);
   if(complete){
     double min=1;
     foreach(Dictionary<string,object> word in (System.Collections.IEnumerable)data["result"])
       min=Math.Min(min,Convert.ToDouble(word["conf"]));
     if(min!=.72)throw new Exception("score");
   }
   return (string)data[complete?"text":"partial"];
 }
 static string Native(string json,bool complete){
   var data=JsonObject.Parse(json);
   if(complete){
     double min=1;
     IJsonValue words;
     if(!data.TryGetValue("result",out words)||words.ValueType!=JsonValueType.Array)throw new Exception("words");
     foreach(var row in words.GetArray()){
       IJsonValue score;
       if(row.ValueType!=JsonValueType.Object||!row.GetObject().TryGetValue("conf",out score)||
          score.ValueType!=JsonValueType.Number)throw new Exception("score");
       min=Math.Min(min,score.GetNumber());
     }
     if(min!=.72)throw new Exception("score");
   }
   return data.GetNamedString(complete?"text":"partial");
 }
 static string Managed(string json,bool complete){
   byte[] bytes=Encoding.UTF8.GetBytes(json);
   var doc=new XmlDocument{XmlResolver=null};
   using(var reader=JsonReaderWriterFactory.CreateJsonReader(bytes,new XmlDictionaryReaderQuotas{MaxStringContentLength=1048576}))
     doc.Load(reader);
   var data=doc.DocumentElement;
   if(complete){
     double min=1;
     var words=data["result"];
     if(words.GetAttribute("type")!="array")throw new Exception("words");
     foreach(XmlElement row in words.ChildNodes){
       var score=row["conf"];
       if(row.GetAttribute("type")!="object"||score.GetAttribute("type")!="number")throw new Exception("score");
       min=Math.Min(min,XmlConvert.ToDouble(score.InnerText));
     }
     if(min!=.72)throw new Exception("score");
   }
   return data[complete?"text":"partial"].InnerText;
 }
 [STAThread] public static int Main(string[] args){
   if(args.Length!=1||(args[0]!="web"&&args[0]!="native"&&args[0]!="managed"))return 2;
   Func<string,bool,string> read=args[0]=="web"?(Func<string,bool,string>)Web:
     args[0]=="managed"?(Func<string,bool,string>)Managed:Native;
   using(var p=Process.GetCurrentProcess()){
     p.PriorityClass=ProcessPriorityClass.BelowNormal;
     var start=p.TotalProcessorTime;
     var t=Stopwatch.StartNew();
     if(read(initial,false)!="")return 3;
     var setup=t.ElapsedMilliseconds;
     var cost=p.TotalProcessorTime-start;
     t.Restart();
     if(read(final,true)!="打开 设置")return 4;
     var first=t.ElapsedMilliseconds;
     int gc=GC.CollectionCount(2);
     long before=p.PrivateMemorySize64;
     t.Restart();
     for(int i=0;i<1000;i++)if(read(final,true)!="打开 设置")return 5;
     long elapsed=t.ElapsedMilliseconds;
     p.Refresh();
     Console.WriteLine("reader={0} setupMs={1} setupCpuMs={2} firstFinalMs={3} next1000Ms={4} privateDeltaKiB={5} gc2={6}",
       args[0],setup,(long)cost.TotalMilliseconds,first,elapsed,(p.PrivateMemorySize64-before)/1024,GC.CollectionCount(2)-gc);
     return 0;
   }
 }
}
