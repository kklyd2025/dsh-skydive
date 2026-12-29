using System;
using System.IO;

sealed partial class Offline {
 sealed partial class DecoderClient {
   internal void BindGuardPipes(BinaryWriter requests,BinaryReader replies){
     input=requests;
     output=replies;
     deadline=new PipeDeadline(owner,()=>{},false);
   }
 }
 sealed class GuardReplies : MemoryStream {
   internal Action onRead;
   public override int Read(byte[] bytes,int offset,int count){
     int n=base.Read(bytes,offset,count);
     if(onRead!=null&&Position==Length)onRead();
     return n;
   }
 }
 sealed class GuardOpcode : MemoryStream {
   public override int ReadByte(){throw new Exception("per-operation ReadByte fallback");}
 }
 static void CheckDecoderStorage(){
   using(var pipe=new GuardOpcode())
   using(var input=new BinaryReader(pipe))
   using(var output=new BinaryWriter(pipe)){
     var opcode=new byte[1];
     for(int i=0;i<4096;i++){output.Write((byte)Operation.Packet);output.Write(i);}
     pipe.Position=0;
     for(int i=0;i<4096;i++){
       if(ReadDecoderOpcode(input,opcode)!=(byte)Operation.Packet||input.ReadInt32()!=i)
         throw new Exception("opcode read consumed adjacent bytes");
     }
     if(ReadDecoderOpcode(input,opcode)!=-1)throw new Exception("last opcode replayed at EOF");
   }
   using(var pipe=new MemoryStream(16384))
   using(var input=new BinaryReader(pipe))
   using(var output=new BinaryWriter(pipe))
   using(var send=new ReplyBuffer())
   using(var receive=new ReplyBuffer()){
     foreach(int length in new[]{12,2048,2049,8192,8193,2049,12}){
       string text=new string('词',length/3)+new string('x',length%3);
       string prior=null;
       foreach(int state in new[]{0,0,1,0}){
         pipe.SetLength(0);
         send.WriteAnswer(output,state,text,2,.9);
         pipe.Position=0;
         int actual;
         var answer=receive.ReadAnswer(input,Operation.Packet,out actual);
         bool reuse=prior!=null&&state==0&&length<=8192;
         if(actual!=state||answer.Text!=text||answer.Words!=2||answer.Score!=.9||
            pipe.Position!=pipe.Length||Object.ReferenceEquals(prior,answer.Text)!=reuse)
           throw new Exception("long decoder reply reuse "+length);
         prior=state==0?answer.Text:null;
       }
     }
     // Warm both sides before measuring. Vary scores on every partial
     // so reuse cannot silently return stale confidence metadata.
     var repeated=new string('字',2048);
     long start=0;
     for(int i=-8;i<512;i++){
       if(i==0)start=GC.GetAllocatedBytesForCurrentThread();
       pipe.SetLength(0);
       double score=(i+8)/520.0;
       send.WriteAnswer(output,0,repeated,i+8,score);
       pipe.Position=0;
       int state;
       var answer=receive.ReadAnswer(input,Operation.Packet,out state);
       if(state!=0||answer.Text!=repeated||answer.Score!=score||answer.Words!=i+8)
         throw new Exception("long decoder partial metadata changed");
     }
     long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
     if(allocated>=262144)throw new Exception("repeated long reply allocations "+allocated);
     Console.WriteLine("PASS decoder opcodes=4096 EOF, bounded UTF8 reuse, longPartials=512 threadBytes="+allocated);
   }
 }
 public static void CheckDecoderGuard(){
   CheckDecoderStorage();
   foreach(string mode in new[]{"badHeader","shortBody","badReset","stopped","disposed","ok"}){
     using(var engine=new Offline{portable=true})
     using(var outgoing=new MemoryStream())
     using(var requests=new BinaryWriter(outgoing))
     using(var incoming=new GuardReplies())
     using(var replies=new BinaryReader(incoming))
     using(var source=new BinaryWriter(incoming))
     using(var wire=new ReplyBuffer())
     using(var client=new DecoderClient(engine)){
       client.BindGuardPipes(requests,replies);
       if(mode=="badReset")source.Write((byte)0);
       else wire.WriteAnswer(source,mode=="badHeader"?7:1,"first",1,.7);
       if(mode=="shortBody")incoming.SetLength(incoming.Length-1);
       if(mode=="stopped")incoming.onRead=engine.Stop;
       if(mode=="badReset"||mode=="badHeader"||mode=="ok")
         wire.WriteAnswer(source,1,"second",2,.9);
       incoming.Position=0;
       engine.scoredWords=0;engine.confidence=0;
       if(mode=="ok"){
         if(client.Finish()!="first"||client.Finish()!="second"||engine.scoredWords!=2||engine.confidence!=.9)
           throw new Exception("decoder sequential replies changed");
       }else{
         if(mode=="disposed")client.Dispose();
         else{
           try{
             if(mode=="badReset")client.Reset();else client.Finish();
             throw new Exception("decoder accepted failed exchange "+mode);
           }catch(InvalidDataException){if(mode!="badReset"&&mode!="badHeader")throw;}
           catch(IOException){if(mode!="shortBody")throw;}
           catch(OperationCanceledException){if(mode!="stopped")throw;}
         }
         long sent=outgoing.Length,read=incoming.Position;
         try{client.Finish();throw new Exception("decoder reused invalid pipe "+mode);}
         catch(IOException){if(mode=="stopped")throw;}
         catch(OperationCanceledException){if(mode!="stopped")throw;}
         if(sent!=outgoing.Length||read!=incoming.Position||engine.scoredWords!=0||engine.confidence!=0)
           throw new Exception("decoder advanced after failure "+mode);
       }
       Console.WriteLine("PASS decoder exchange guard "+mode);
     }
   }
 }
}
