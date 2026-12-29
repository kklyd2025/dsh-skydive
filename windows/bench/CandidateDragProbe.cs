// Reflection only. All pointer and display callbacks are in-memory counters.
using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

public sealed class CandidateDragProbe {
    int moves, paints, pressed, released, restored, notices, at;
    string fault;
    bool owned=true, held;
    CancellationTokenSource stop;
    FieldInfo x,y;
    int lastX, lastY;
    void Require(bool ok, string detail) {
        if(!ok) throw new Exception(fault+" at "+at+" move "+moves+" "+detail);
    }
    public bool Ready<T>(T p) { return true; }
    public bool Current(bool expected) {
        Require(expected==held,"button state");
        return owned;
    }
    public Task<bool> Verify(bool drop, CancellationToken expiry) {
        Require(drop==held && !expiry.IsCancellationRequested,"verification");
        if(fault==(drop?"drop":"contact")) stop.Cancel();
        return Task.FromResult(true);
    }
    public void Move<T>(T p) {
        Require(owned && !stop.IsCancellationRequested && held==(moves>0),"move after stop");
        int a=(int)x.GetValue(p), b=(int)y.GetValue(p);
        Require(moves==0 ? a==-1750 && b==1200 : a>lastX && b<lastY,"trajectory");
        lastX=a; lastY=b; moves++;
        if(moves==at) {
            if(fault=="move") stop.Cancel();
            if(fault=="takeover") owned=false;
        }
    }
    public Task Display<T>(T p,CancellationToken expiry) {
        Require(!expiry.IsCancellationRequested && owned && held && !stop.IsCancellationRequested,"late frame");
        Require((int)x.GetValue(p)==lastX && (int)y.GetValue(p)==lastY,"wrong frame");
        paints++;
        if(fault=="paint" && paints==at) stop.Cancel();
        return Task.FromResult(true);
    }
    public void Press() {
        Require(owned && !held && !stop.IsCancellationRequested && moves==1,"late press");
        held=true; pressed++;
        if(fault=="press") stop.Cancel();
    }
    public void Release() {
        Require(held,"duplicate release");
        held=false; released++;
        if(fault=="release") stop.Cancel();
    }
    public void Sent() { notices++; }
    public void Restore() {
        Require(!held && owned && !stop.IsCancellationRequested,"restore after takeover");
        restored++;
    }
    void Exercise(Assembly asm,string mode,int step) {
        fault=mode; at=step;
        Type drag=asm.GetType("Dive+SystemDrag",true), point=asm.GetType("Dive+POINT",true);
        object gesture=Activator.CreateInstance(drag,true);
        object a=Activator.CreateInstance(point), b=Activator.CreateInstance(point);
        x=point.GetField("x"); y=point.GetField("y");
        x.SetValue(a,-1750); y.SetValue(a,1200); x.SetValue(b,1680); y.SetValue(b,-900);
        foreach(string name in new[]{"Ready","Current","Verify","Move","Display","Press","Release","Sent","Restore"}) {
            FieldInfo field=drag.GetField(name.ToLowerInvariant());
            MethodInfo m=GetType().GetMethod(name);
            if(m.IsGenericMethodDefinition) m=m.MakeGenericMethod(point);
            field.SetValue(gesture,Delegate.CreateDelegate(field.FieldType,this,m));
        }
        using(stop=new CancellationTokenSource()) {
            Task run=(Task)drag.GetMethod("Run").Invoke(gesture,new object[]{a,b,0,stop.Token});
            bool cancelled=false;
            try { run.GetAwaiter().GetResult(); } catch(OperationCanceledException) { cancelled=true; }
            bool success=mode=="normal";
            int down=mode=="contact" || ((mode=="move"||mode=="takeover") && step==1) ? 0 : 1;
            Require(cancelled!=success && !held && pressed==down && released==down,"release count");
            Require(restored==(success?1:0),"restore count");
            if(success) Require(moves==23 && paints==23 && notices==2 && lastX==1680 && lastY==-900,"recovery");
            if(mode=="move"||mode=="takeover"||mode=="paint") Require(moves==step,"extra move");
        }
    }
    public static void Check(Assembly asm) {
        int count=0;
        foreach(string mode in new[]{"move","paint","takeover","press","release","contact","drop"}) {
            int steps=mode=="move"||mode=="paint"||mode=="takeover" ? 23 : 1;
            for(int i=1;i<=steps;i++) {
                new CandidateDragProbe().Exercise(asm,mode,i);
                new CandidateDragProbe().Exercise(asm,"normal",0);
                count++;
            }
        }
        Console.WriteLine("PASS packaged SystemDrag {0} interruptions and {0} fresh gestures, simulated callbacks only",count);
    }
}
