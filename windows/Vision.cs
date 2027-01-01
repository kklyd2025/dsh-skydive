using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using D=System.Drawing;
using A=System.Windows.Automation.AutomationElement;

partial class Dive {
 [StructLayout(LayoutKind.Sequential)] struct Box {
   public int left,top,right,bottom;
   public Rect Bounds {get{return new Rect(left,top,right-left,bottom-top);}}
 }
 [DllImport("user32")] static extern bool GetWindowRect(IntPtr hwnd,out Box rect);
 [DllImport("user32")] static extern bool PrintWindow(IntPtr hwnd,IntPtr dc,uint flags);
 static Rect Bounds(IntPtr h){
   Box b;
   if(!GetWindowRect(h,out b)||b.right<=b.left||b.bottom<=b.top||IsIconic(h))throw new Exception("请恢复并重新选择目标窗口");
   return b.Bounds;
 }
 // A probe never enters Encode, OCR, attachments or the model payload.
 const int LocalVisualProbe=3;
 static byte[] VisualDigest(D.Bitmap source){
   using(var small=new D.Bitmap(source,96,54))
   using(var hash=System.Security.Cryptography.SHA256.Create()){
     var bytes=new byte[96*54*3];int pos=0;
     for(int y=0;y<54;y++)for(int x=0;x<96;x++){
       var c=small.GetPixel(x,y);
       bytes[pos++]=c.R;bytes[pos++]=c.G;bytes[pos++]=c.B;
     }
     try{return hash.ComputeHash(bytes);}
     finally{Array.Clear(bytes,0,bytes.Length);}
   }
 }
 class View {
   internal byte[] localDigest;
   internal bool unstable,limited;
   public Rect area;
   public List<Item> controls;
   public string image;
   public string warning="";
 }
 static View view;
 static D.Bitmap Capture(IntPtr h,Rect r){
   if(r.Width*r.Height>26000000)throw new Exception("请缩小目标窗口后重试");
   var bmp=new D.Bitmap((int)r.Width,(int)r.Height,System.Drawing.Imaging.PixelFormat.Format24bppRgb);
   try {
     using(var g=D.Graphics.FromImage(bmp)){
       var dc=g.GetHdc();
       try{if(!PrintWindow(h,dc,2))throw new Exception("该窗口不支持截图，请切换到控件模式");}
       finally{g.ReleaseHdc(dc);}
     }
     return bmp;
   }catch{bmp.Dispose();throw;}
 }
 static byte[] Encode(D.Bitmap bmp){
   using(var stream=new MemoryStream()){
     double s=Math.Min(1,1800d/Math.Max(bmp.Width,bmp.Height));
     using(var small=new D.Bitmap(bmp,Math.Max(1,(int)(bmp.Width*s)),Math.Max(1,(int)(bmp.Height*s))))small.Save(stream,System.Drawing.Imaging.ImageFormat.Png);
     return stream.ToArray();
   }
 }
 static async Task ReadText(View v,byte[] png){
   var ocr=OcrEngine.TryCreateFromUserProfileLanguages();
   if(ocr==null){v.warning="Windows 未安装 OCR 语言包，当前只读控件";return;}
   using(var mem=new InMemoryRandomAccessStream()){
     using(var writer=new DataWriter(mem)){
       writer.WriteBytes(png);await writer.StoreAsync();writer.DetachStream();
     }
     mem.Seek(0);
     var decoder=await BitmapDecoder.CreateAsync(mem);
     using(var pixels=await decoder.GetSoftwareBitmapAsync()){
       var results=await ocr.RecognizeAsync(pixels);
       double sx=v.area.Width/pixels.PixelWidth,sy=v.area.Height/pixels.PixelHeight;
       foreach(var line in results.Lines){
         if(v.controls.Count>=300||line.Words.Count==0)break;
         Rect r=Rect.Empty;
         foreach(var word in line.Words){
           var b=word.BoundingRect;
           r.Union(new Rect(v.area.Left+sx*b.X,v.area.Top+sy*b.Y,b.Width*sx,b.Height*sy));
         }
         if(!v.controls.Any(x=>x.name==line.Text&&x.rect.IntersectsWith(r)))
           v.controls.Add(new Item{id=v.controls.Count,kind="OCR",rect=r,name=line.Text.Substring(0,Math.Min(160,line.Text.Length))});
       }
     }
   }
 }
 static async Task<View> Observe(IntPtr handle,int process,int mode,int? ticket=null,bool watch=false,bool documentOnly=false,string expectedUrl=null,string excerpt=null){
   var v=new View{area=Bounds(handle)};
   v.controls=Scan(handle,process,expectedUrl:expectedUrl,documentOnly:documentOnly,incomplete:lost=>{if(lost)v.unstable=true;else v.limited=true;});
   if(ticket.HasValue&&ticket.Value!=seq)throw new OperationCanceledException();
   if(expectedUrl!=null){
     v.controls.RemoveAll(x=>!PublicOverlap(x,excerpt));
     v.limited=true;
   }
   if(mode==0)return v;
   if(A.FromHandle(handle).Current.ProcessId!=process)throw new Exception("窗口已更换");
   if(ticket.HasValue&&ticket.Value!=seq)throw new OperationCanceledException();
   using(var bmp=Capture(handle,v.area)){
     if(ticket.HasValue&&ticket.Value!=seq)throw new OperationCanceledException();
     if(watch||mode==LocalVisualProbe)v.localDigest=VisualDigest(bmp);
     if(mode==LocalVisualProbe){
       if(Bounds(handle)!=v.area||A.FromHandle(handle).Current.ProcessId!=process)throw new OperationCanceledException();
       return v;
     }
     byte[] png=Encode(bmp);
     if(mode==2)v.image=Convert.ToBase64String(png);
     else await ReadText(v,png);
   }
   if(Bounds(handle)!=v.area)throw new Exception("窗口已移动，请重新发送");
   return v;
 }
 static int Norm(double value,double total){return (int)Math.Round(Math.Max(0,Math.Min(1000,value/total*1000)));}
 static int[] Region(Rect r,Rect area){
   return new[]{Norm(r.Left-area.Left,area.Width),Norm(r.Top-area.Top,area.Height),Norm(r.Right-area.Left,area.Width),Norm(r.Bottom-area.Top,area.Height)};
 }
 static Rect PixelRegion(int[] box,Rect area){
   if(box==null||box.Length!=4||box.Any(i=>i<0||i>1000)||box[2]<=box[0]||box[3]<=box[1])throw new Exception("无效的屏幕位置");
   return new Rect(area.X+area.Width*box[0]/1000,area.Y+area.Height*box[1]/1000,area.Width*(box[2]-box[0])/1000,area.Height*(box[3]-box[1])/1000);
 }
}
