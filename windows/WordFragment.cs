using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

partial class Dive {
 // Word exports a package even for a selection. Rebuild a fresh package
 // from visible runs only. Never replay the source XML, files or fields.
 sealed class WordFragment {
   static readonly XNamespace pkg="http://schemas.microsoft.com/office/2006/xmlPackage";
   static readonly XNamespace w="http://schemas.openxmlformats.org/wordprocessingml/2006/main";
   static readonly XNamespace r="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
   static readonly XNamespace rel="http://schemas.openxmlformats.org/package/2006/relationships";
   sealed class Run {
     internal string value,link;
     internal int flags;
     internal bool startsLink;
   }
   readonly List<Run> runs=new List<Run>();
   int length;
   internal string Text{get{return String.Concat(runs.Select(x=>x.value));}}
   internal string Description{
     get{
       var labels=new[]{"加粗","斜体","下划线","删除线"};
       var lines=new List<string>();
       for(int i=0;i<4;i++)
         if(runs.Any(x=>(x.flags&(1<<i))!=0))lines.Add(labels[i]+" "+runs.Where(x=>(x.flags&(1<<i))!=0).Sum(x=>x.value.Length)+" 字");
       for(int i=0;i<runs.Count;i++){
         var span=runs[i];
         if(!span.startsLink)continue;
         var label=new StringBuilder(span.value);
         while(i+1<runs.Count&&runs[i+1].link!=null&&!runs[i+1].startsLink)
           label.Append(runs[++i].value);
         lines.Add("链接「"+label+"」 → "+span.link);
       }
       return String.Join("\n",lines);
     }
   }
   static InvalidDataException Unsupported(){
     return new InvalidDataException("仅支持 Word 普通正文、基本字符格式和完整网页链接，未转为纯文本");
   }
   static string Address(XElement links,string id){
     if(links==null||String.IsNullOrEmpty(id))throw Unsupported();
     var matches=links.Elements(rel+"Relationship").Where(x=>(string)x.Attribute("Id")==id).ToArray();
     if(matches.Length!=1||(string)matches[0].Attribute("Type")!=r.NamespaceName+"/hyperlink"||
        (string)matches[0].Attribute("TargetMode")!="External")throw Unsupported();
     var value=(string)matches[0].Attribute("Target");Uri uri;
     if(String.IsNullOrEmpty(value)||value.Length>512||Regex.IsMatch(value,@"[^\x21-\x7E]|\\|%(?:0a|0d|00)",RegexOptions.IgnoreCase)||
        !Regex.IsMatch(value,@"\Ahttps?://",RegexOptions.IgnoreCase)||!Uri.TryCreate(value,UriKind.Absolute,out uri)||
        uri.UserInfo!=""||uri.Host==""||uri.IsUnc||!uri.IsWellFormedOriginalString())throw Unsupported();
     return value;
   }
   // Link boundaries are independent of run formatting. A single link can
   // contain several styles, and adjacent links can have the same target.
   void Add(string text,int flags,string link,bool startsLink=false){
     if(text.Length==0)return;
     length+=text.Length;
     if(length>8192)throw Unsupported();
     var last=runs.LastOrDefault();
     if(!startsLink&&last!=null&&last.flags==flags&&last.link==link)last.value+=text;
     else runs.Add(new Run{value=text,flags=flags,link=link,startsLink=startsLink});
     if(runs.Count>256)throw Unsupported();
   }
   static readonly string[] styles={"b","i","u","strike"};
   void ReadRun(XElement run,string link,bool startsLink=false){
     if(run.Name!=w+"r"||run.Elements().Any(e=>e.Name!=w+"t"&&e.Name!=w+"rPr")||
        run.Elements(w+"rPr").Count()>1)throw Unsupported();
     int flags=0,seen=0;
     foreach(var p in run.Elements(w+"rPr").Elements()){
       if(p.Name.Namespace!=w||p.HasElements)throw Unsupported();
       string key=p.Name.LocalName,val=(string)p.Attribute(w+"val");
       int bit=Array.IndexOf(styles,key);
       if(bit>=0){
         if((seen&(1<<bit))!=0)throw Unsupported();
         seen|=1<<bit;
         if(key=="u"){
           if(val=="single")flags|=1<<bit;
           else if(val!="none")throw Unsupported();
         }else if(val==null||val=="1"||val=="true"||val=="on")flags|=1<<bit;
         else if(val!="0"&&val!="false"&&val!="off")throw Unsupported();
       }else if(key=="rStyle"&&link!=null&&(val=="Hyperlink"||val=="FollowedHyperlink"))continue;
       else if(!Regex.IsMatch(key,@"\A(?:rFonts|sz|szCs|color|lang|noProof|kern|spacing|bCs|iCs|snapToGrid|hint)\z"))throw Unsupported();
     }
     foreach(var node in run.Elements(w+"t")){
       if(node.HasElements||Regex.IsMatch(node.Value,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]"))throw Unsupported();
       if(node.Value.Length==0)continue;
       Add(node.Value,flags,link,startsLink);
       startsLink=false;
     }
   }
   internal static WordFragment Read(string xml,string visible){
     if(String.IsNullOrEmpty(xml)||xml.Length>4194304||visible==null||visible.Length>8192)throw Unsupported();
     XElement package;
     var settings=new XmlReaderSettings{XmlResolver=null,DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=4194304};
     using(var reader=XmlReader.Create(new StringReader(xml),settings))package=XElement.Load(reader,System.Xml.Linq.LoadOptions.PreserveWhitespace);
     if(package.Name!=pkg+"package")throw Unsupported();
     Func<string,XElement> part=path=>package.Elements(pkg+"part").Where(e=>(string)e.Attribute(pkg+"name")==path)
       .Elements(pkg+"xmlData").Elements().SingleOrDefault();
     var doc=part("/word/document.xml");var links=part("/word/_rels/document.xml.rels");
     if(doc==null||doc.Name!=w+"document"||links!=null&&links.Name!=rel+"Relationships")throw Unsupported();
     var body=doc.Elements(w+"body").SingleOrDefault();
     if(body==null||body.Elements().Any(x=>x.Name!=w+"p"&&x.Name!=w+"sectPr"))throw Unsupported();
     var result=new WordFragment();
     int count=0;
     foreach(var p in body.Elements(w+"p")){
       if(count++>0)result.Add("\r",0,null);
       foreach(var child in p.Elements()){
         if(child.Name==w+"pPr"||child.Name==w+"proofErr"||child.Name==w+"bookmarkStart"||child.Name==w+"bookmarkEnd")continue;
         if(child.Name==w+"hyperlink"){
           // An external relationship plus a separate subaddress is not
           // equivalent to the relationship alone. Never drop a fragment.
           if(child.Attribute(w+"anchor")!=null||child.Attribute(w+"docLocation")!=null||
              child.Attribute(w+"tgtFrame")!=null||child.Attribute(w+"tooltip")!=null)throw Unsupported();
           var url=Address(links,(string)child.Attribute(r+"id"));
           int before=result.length;
           foreach(var run in child.Elements())result.ReadRun(run,url,result.length==before);
           if(result.length==before)throw Unsupported();
         }else result.ReadRun(child,null);
       }
     }
     if(count==0||result.Text!=visible||result.runs.Count(x=>x.startsLink)>16)throw Unsupported();
     return result;
   }
   internal bool Same(WordFragment other){
     return other!=null&&runs.Count==other.runs.Count&&runs.Zip(other.runs,
       (a,b)=>a.value==b.value&&a.flags==b.flags&&a.link==b.link&&a.startsLink==b.startsLink).All(ok=>ok);
   }
   internal WordFragment Append(WordFragment extra){
     var result=new WordFragment();
     foreach(var run in runs.Concat(extra.runs))result.Add(run.value,run.flags,run.link,run.startsLink);
     if(result.Text.Length>8192||result.runs.Count(x=>x.startsLink)>16)throw Unsupported();
     return result;
   }
   internal string Package(){
     if(!ReviewableSelection(Text)||Text.Contains("\r"))throw Unsupported();
     var links=new XElement(rel+"Relationships");
     var p=new XElement(w+"p");
     int id=0;
     XElement hyperlink=null;
     foreach(var span in runs){
       var props=new XElement(w+"rPr");
       for(int i=0;i<styles.Length;i++)if((span.flags&(1<<i))!=0)
         props.Add(new XElement(w+styles[i],new XAttribute(w+"val",i==2?"single":"1")));
       var run=new XElement(w+"r",props,new XElement(w+"t",new XAttribute(XNamespace.Xml+"space","preserve"),span.value));
       if(span.link==null){hyperlink=null;p.Add(run);}
       else{
         if(span.startsLink){
           string key="rId"+(++id);
           links.Add(Relationship(key,"hyperlink",span.link,true));
           hyperlink=new XElement(w+"hyperlink",new XAttribute(r+"id",key));
           p.Add(hyperlink);
         }
         if(hyperlink==null)throw Unsupported();
         hyperlink.Add(run);
       }
     }
     var package=new XElement(pkg+"package",new XAttribute(XNamespace.Xmlns+"pkg",pkg),
       Part("/_rels/.rels","application/vnd.openxmlformats-package.relationships+xml",
         new XElement(rel+"Relationships",Relationship("rId1","officeDocument","word/document.xml",false))),
       Part("/word/document.xml","application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml",
         new XElement(w+"document",new XAttribute(XNamespace.Xmlns+"w",w),new XAttribute(XNamespace.Xmlns+"r",r),new XElement(w+"body",p))));
     if(id>0)package.Add(Part("/word/_rels/document.xml.rels","application/vnd.openxmlformats-package.relationships+xml",links));
     string xml=package.ToString(SaveOptions.DisableFormatting);
     if(!Same(Read(xml,Text)))throw Unsupported();
     return xml;
   }
   static XElement Part(string path,string type,XElement data){
     return new XElement(pkg+"part",new XAttribute(pkg+"name",path),new XAttribute(pkg+"contentType",type),new XElement(pkg+"xmlData",data));
   }
   static XElement Relationship(string id,string kind,string path,bool external){
     var item=new XElement(rel+"Relationship",new XAttribute("Id",id),new XAttribute("Type",r.NamespaceName+"/"+kind),new XAttribute("Target",path));
     if(external)item.Add(new XAttribute("TargetMode","External"));
     return item;
   }
 }
}
