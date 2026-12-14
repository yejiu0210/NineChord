using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Linq;
using System.Text.Json;

// 仅用于本地回归。外部测试进程等待标准输入，测试线程决定完成顺序。
public sealed class StudioDispatchFixture
{
    public readonly ConcurrentDictionary<string,int> Calls=new();
    public readonly ConcurrentDictionary<string,string> Inputs=new();
    public readonly ConcurrentDictionary<string,TaskCompletionSource<string>> Gates=new();
    public readonly ConcurrentDictionary<string,DateTimeOffset> Times=new();
    public readonly ConcurrentDictionary<string,object> Channels=new();
    private readonly string folder;
    private readonly object sync=new();
    private const BindingFlags F=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    public StudioDispatchFixture(string path){folder=path;}
#if !NINECHORD
    public Func<string,string,CancellationToken,Task<AIWorkspace.AccountQuotaInfo>> Quota=>(key,id,ct)=>{
        var hourly=new AIWorkspace.QuotaBar("Gemini · 5 小时",68,"","");
        var weekly=new AIWorkspace.QuotaBar("Gemini · 周限额",74,"","");
        var data=new AIWorkspace.AccountQuotaInfo("模拟",null,hourly,weekly,DateTimeOffset.UtcNow);
        return Task.FromResult(data);
    };
#endif
    public string Plan="";
    public string FirstPlan="";
    public bool FailSave,FailPlan,ClaudeFrames,HoldCorrection;
    public bool Processes;
    public bool HoldPlan;
    public bool HoldDecision;
    public bool HoldInspection;
    public bool HoldReview;
    public int Preflights,Commits;
    public string Backup="";
    public Func<CancellationToken,Task<bool>> Check=>ct=>{Preflights++;return Task.FromResult(!ct.IsCancellationRequested);};
    public Action<object> Save=>doc=>{
        Commits++;
        if(FailSave)throw new IOException("模拟会话写入失败");
        Backup=JsonSerializer.Serialize(doc,doc.GetType());
    };
    void Stamp(string key,string detail=""){
        lock(sync){
            var now=DateTimeOffset.Now;
            Times[key]=now;
            File.AppendAllText(Path.Combine(folder,"dispatch.log"),now.ToString("HH:mm:ss.fff")+"  "+key+"  "+detail+Environment.NewLine);
        }
    }
    public void Attach(object page)
    {
        // 接入正式 DLL 的成员调用边界，生产进程不读取测试参数。
        var field=page.GetType().GetField("execute",F);
        var type=field.FieldType;
        var p=type.GetMethod("Invoke").GetParameters().Select(x=>Expression.Parameter(x.ParameterType)).ToArray();
        field.SetValue(page,Expression.Lambda(type,Expression.Call(Expression.Constant(this),
            GetType().GetMethod("Respond"),p[0],p[1],p[2]),p).Compile());
        page.GetType().GetField("preflight",F).SetValue(page,Check);
        page.GetType().GetField("saveChat",F).SetValue(page,Save);
    }
    static object Prop(object o,string name)=>o.GetType().GetProperty(name,F).GetValue(o);
    public async Task Respond(object request,object progress,CancellationToken ct)
    {
        var report=progress.GetType().GetMethod("Report");
        var ev=report.GetParameters()[0].ParameterType;
        void Emit(string type,string text)=>report.Invoke(progress,new[]{Activator.CreateInstance(ev,type,text,"",0L,0L)});
        var member=Prop(request,"Member");
        var text=(string)Prop(request,"Text");
        var role=(string)Prop(member,"Role");
        bool lead=(bool)Prop(request,"Coordinator"), inspection=(bool)Prop(request,"Inspection");
        bool route=lead&&text.Contains("独立处理刚到");
        string key=route?"指挥":lead?"分工":inspection?"检查":role.Contains("最终验收")?"验收":(string)Prop(member,"Key");
        var id=key+Calls.AddOrUpdate(key,1,(_,n)=>n+1);
        Inputs[id]=text;
        if(Prop(request,"Channel") is {} channel)Channels[id]=channel;
        Stamp(id+" 收到",lead?(string)Prop(member,"Alias"):"");
        if(lead&&((bool)Prop(request,"Edit")||(bool)Prop(request,"FullAccess")))throw new Exception("指挥发生越权");
        if(lead&&FailPlan){Emit("error","模拟网络错误，原始回包不得写入详情");return;}
        bool wait=lead?(route?HoldDecision:HoldPlan&&id=="分工1"||HoldCorrection&&id=="分工2"):inspection?HoldInspection:key!="验收"||HoldReview;
        if(!wait){
            var reply=route?Decision(text):lead?(id=="分工1"&&FirstPlan!=""?FirstPlan:Plan):inspection?"{\"decision\":\"pass\",\"summary\":\"已核对\",\"fixes\":[]}":"验收通过";
            if(ClaudeFrames&&lead){
                // 让生产解析器实际处理 Claude 的 assistant 和结构化 result 两种帧。
                var parse=member.GetType().Assembly.GetType("AIWorkspace.CollaborationEngine").GetMethod("Parse",F|BindingFlags.Static);
                var callback=report.CreateDelegate(parse.GetParameters()[1].ParameterType,progress);
                var part=JsonSerializer.Serialize(new{type="assistant",message=new{content="前一段说明 {上下文} 和未完成的 {"}});
                parse.Invoke(null,new object[]{part,callback});
                var last=JsonSerializer.Serialize(new{type="result",subtype="success",structured_output=JsonDocument.Parse(reply).RootElement});
                parse.Invoke(null,new object[]{last,callback});
            }else Emit("final",reply);
            Stamp(id+" 已答复");return;
        }
        var gate=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var child=Processes&&!lead&&!inspection&&key!="验收"?new Process{
            StartInfo=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"))
            {UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,CreateNoWindow=true,
             Arguments="-NoLogo -NoProfile -NonInteractive -Command \"[Console]::WriteLine('READY'); [void][Console]::ReadLine()\""}}:null;
        try{
            if(child!=null){
                child.Start();
                if(await child.StandardOutput.ReadLineAsync(ct)!="READY")throw new Exception("测试子进程未就绪");
            }
            Emit("step","已查样例文件");
            Stamp(id+" 启动",child==null?"本地响应":"进程 "+child.Id);
            Gates[id]=gate;
            string answer=await gate.Task.WaitAsync(ct);
            if(child!=null){child.StandardInput.WriteLine("完成");await child.WaitForExitAsync(ct);}
            Emit("final",answer);
        }catch(OperationCanceledException){
            Stamp(id+" 取消");
            if(child!=null&&!child.HasExited)child.Kill(true);
            await Task.Delay(80);
            Emit("final","旧结果禁止进入上下文");
            throw;
        }finally{
            if(child!=null&&!child.HasExited){child.Kill(true);await child.WaitForExitAsync();}
            Stamp(id+" 退出");
        }
    }
    static string Decision(string text){
        var payload=text.Split('\n').Single(row=>row.StartsWith("{\"task\""));
        using var doc=JsonDocument.Parse(payload);
        string msg=doc.RootElement.GetProperty("message").GetString();
        if(msg.Contains("进度"))return "{\"action\":\"reply\",\"targets\":[],\"detail\":\"正在并行执行\"}";
        if(msg.Contains("改为"))return "{\"action\":\"restart\",\"targets\":[1],\"detail\":\"改用新规则\"}";
        if(msg.Contains("第三"))return "{\"action\":\"supplement\",\"targets\":[3],\"detail\":\"仅补充样例\"}";
        if(msg.Contains("转给"))return "{\"action\":\"forward\",\"targets\":[2],\"detail\":\"请查证\"}";
        if(msg.Contains("非法"))return "{\"action\":\"restart\",\"targets\":[8],\"detail\":\"不可执行\"}";
        return "{\"action\":\"queue\",\"targets\":[1],\"detail\":\"\"}";
    }
}
