using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Xml.Linq;

partial class Dive {
 // Flat OPC and synthetic states only. Never acquire an Office object.
 public static void CheckWordGuard(){
   const string word="http://schemas.openxmlformats.org/wordprocessingml/2006/main";
   const string rel="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
   const string frame="<pkg:package xmlns:pkg='http://schemas.microsoft.com/office/2006/xmlPackage' "+
     "xmlns:w='"+word+"' xmlns:r='"+rel+"'>"+
     "<pkg:part pkg:name='/word/_rels/document.xml.rels'><pkg:xmlData>"+
     "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'>"+
     "<Relationship Id='web' Type='"+rel+"/hyperlink' TargetMode='External' Target='https://example.org/path#section'/>"+
     "</Relationships></pkg:xmlData></pkg:part>"+
     "<pkg:part pkg:name='/word/document.xml'><pkg:xmlData><w:document><w:body><w:p>{runs}</w:p>"+
     "</w:body></w:document></pkg:xmlData></pkg:part></pkg:package>";
   const string first="<w:r><w:t>资料甲</w:t></w:r>";
   const string second="<w:r><w:t>资料乙</w:t></w:r>";
   const string bold="<w:r><w:rPr><w:b/><w:color w:val='112233'/></w:rPr><w:t>资料乙</w:t></w:r>";
   const string both="资料甲资料乙";
   Func<string,string> link=content=>"<w:hyperlink r:id='web' w:history='1'>"+content+"</w:hyperlink>";
   Func<string,string,WordFragment> read=(content,text)=>WordFragment.Read(frame.Replace("{runs}",content),text);
   var mixed=read(link("<w:r><w:t/></w:r>"+first+bold),both);
   var split=read(link(first)+link(bold),both);
   var joined=read(link(first+second),both);
   var adjacent=read(link(first)+link(second),both);
   var original=read(link(first),"资料甲");
   var extra=read(link(second),"资料乙");
   XName tag=XName.Get("hyperlink",word);
   if(mixed.Same(split)||joined.Same(adjacent)||!original.Append(extra).Same(adjacent)||
      !mixed.Description.Contains("链接「"+both+"」")||!mixed.Description.Contains("加粗")||
      !adjacent.Description.Contains("链接「资料乙」")||
      XElement.Parse(mixed.Package()).Descendants(tag).Count()!=1||
      XElement.Parse(adjacent.Package()).Descendants(tag).Count()!=2)
     throw new Exception("Word hyperlink boundaries changed during rebuild");
   var alternating=String.Concat(Enumerable.Repeat(first+bold,9));
   var longLabel=String.Concat(Enumerable.Repeat(both,9));
   if(XElement.Parse(read(link(alternating),longLabel).Package()).Descendants(tag).Count()!=1)
     throw new Exception("Word counted styled runs as separate links");
   foreach(var content in new[]{
     first+link(""),first+link("<w:r><w:t/></w:r>"),
     link(first).Replace("w:history","w:docLocation"),
     link(first).Replace("w:history","w:tgtFrame"),
     link(first).Replace("w:history","w:tooltip"),
     first.Replace("<w:t>","<w:rPr><w:b/><w:b w:val='0'/></w:rPr><w:t>"),
     first.Replace("<w:t>","<w:rPr><w:i w:val='single'/></w:rPr><w:t>"),
     first.Replace("<w:t>","<w:rPr><w:strike w:val='none'/></w:rPr><w:t>")}){
     try{read(content,"资料甲");throw new Exception("ambiguous Word run accepted");}
     catch(InvalidDataException){}
   }
   string sixteen=String.Concat(Enumerable.Repeat(link(first),16));
   string labels=String.Concat(Enumerable.Repeat("资料甲",16));
   var full=read(sixteen,labels);
   try{full.Append(extra);throw new Exception("adjacent links bypassed append limit");}
   catch(InvalidDataException){}
   try{read(sixteen+link(first),labels+"资料甲");throw new Exception("adjacent links bypassed read limit");}
   catch(InvalidDataException){}
   Console.WriteLine("PASS Word mixed-run links, adjacent equal URLs, 16-link limit, ambiguous styles and link metadata");

   var area=new Rect(0,0,300,200);
   var from=new Shared{handle=new IntPtr(61),process=71,name="来源"};
   var to=new Shared{handle=new IntPtr(62),process=71,name="收件"};
   var source=new WordCopy.State(new IntPtr(81),area,"source.docx",4,16,extra);
   var target=new WordCopy.State(new IntPtr(82),area,"target.docx",0,21,original);
   foreach(var mode in new[]{"ok","merged","sameEnd","shifted"}){
     var plan=WordCopy.Plan(from,to,"",source,target);
     PrepareOutput(plan);
     int sent=0;
     var result=new WordCopy.State(target.pane,area,target.document,mode=="shifted"?1:0,
       mode=="sameEnd"?21:48,mode=="merged"?joined:adjacent);
     bool ok=plan.rich.Apply(plan,()=>true,()=>source,()=>sent==0?target:result,
       (before,xml,valid,dispatch)=>{if(!valid())throw new OperationCanceledException();dispatch();sent++;});
     if(ok!=(mode=="ok")||sent!=1||!plan.dispatched)
       throw new Exception("Word append readback accepted changed story or links "+mode);
   }
   Console.WriteLine("PASS Word append readback preserves link boundaries and checks story growth without literal field lengths");
 }
}
