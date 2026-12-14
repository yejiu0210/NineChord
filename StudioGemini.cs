using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AIWorkspace;

internal static partial class CollaborationEngine
{
    // 带图用受保护的 AGY 进程。通过同一条标准输入传递图片，不共享临时文件夹。
    internal static object[] ImageBlocks(StudioRequest request)
    {
        var blocks=new List<object>(request.Pictures.Length+1);
        ReadOnlySpan<byte> pngHeader=[0x89,0x50,0x4e,0x47,0x0d,0x0a,0x1a,0x0a];
        long total=0;
        foreach(var path in request.Pictures){
            byte[] bytes;
            try{bytes=File.ReadAllBytes(path);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){
                throw new InvalidOperationException($"Gemini 无法读取第 {blocks.Count+1} 张图片，本次请求未发送，请重新附图",ex);
            }
            if(bytes.Length>StudioMedia.ImageLimit||!bytes.AsSpan().StartsWith(pngHeader)||
                bytes.Length<45||!bytes.AsSpan(bytes.Length-8,4).SequenceEqual("IEND"u8))
                throw new InvalidOperationException($"Gemini 第 {blocks.Count+1} 张图片格式异常或过大，本次请求未发送，请重新附图");
            total+=bytes.Length;
            StudioMedia.ValidatePictures(blocks.Count+1,total);
            blocks.Add(new{type="image",mimeType="image/png",data=Convert.ToBase64String(bytes)});
        }
        blocks.Add(new{type="text",text=request.Text});
        return blocks.ToArray();
    }

    internal sealed class AgUpdate(string sessionId,Action<StudioEvent> publish)
    {
        private readonly StringBuilder response=new();
        private bool processing;
        private readonly HashSet<string> ended=new();
        private readonly Dictionary<string,JsonElement> running=new();
        internal JsonElement RequestTool(JsonElement param){
            var tool=Get(param,"toolCall");
            var id=Str(tool,"toolCallId");
            if(Str(param,"sessionId")!=sessionId||id==""||ended.Contains(id))return default;
            if(!running.TryGetValue(id,out var initial))return tool;
            if(Get(tool,"rawInput").ValueKind==JsonValueKind.Undefined){
                if(Str(tool,"kind")!=""&&Str(tool,"kind")!=Str(initial,"kind"))return default;
                if(Str(tool,"name")!=""&&Str(tool,"name")!=Str(initial,"name"))return default;
                return initial;
            }
            return tool;
        }

        internal string Result=>Safe(response.ToString().Trim());
        internal void Receive(JsonElement p)
        {
            if(Str(p,"sessionId")!=sessionId)return;
            var u=Get(p,"update");var kind=Str(u,"sessionUpdate");
            if(kind=="agent_message_chunk"){
                var block=Get(u,"content");
                if(Str(block,"type")!="text")return;
                var t=Str(block,"text");
                if(t.Length==0)return;
                if(response.Length+t.Length>120000)throw new InvalidOperationException("Gemini 回复过长，已保留接收部分");
                response.Append(t);publish(new("delta",t,"acp"));
            }else if(kind=="agent_thought_chunk"){
                if(!processing&&response.Length==0&&running.Count==0){
                    processing=true;
                    publish(new("progress","Gemini 正在思考"));
                }else publish(new("pulse",""));
            }else if(kind is "tool_call" or "tool_call_update"){
                string title=Clip(Safe(Str(u,"title")),320);
                if(title=="")title="Gemini 工具";
                var state=Str(u,"status");
                if(state is "completed" or "failed"){
                    var id=Str(u,"toolCallId");
                    running.Remove(id);
                    if(id==""||ended.Add(id))publish(new(state=="failed"?"stepFailed":"step",title));
                }else{
                    string id=Str(u,"toolCallId");
                    if(id!=""&&running.Count<64&&(kind=="tool_call"||Get(u,"rawInput").ValueKind==JsonValueKind.Object)){
                        running[id]=u.Clone();
                    }
                    if(kind=="tool_call")publish(new("progress","正在执行",title));
                    else publish(new("pulse",""));
                }
            }else if(kind=="usage_update"){
                var usage=Get(u,"usage");
                long total=Num(usage,"totalTokens");
                if(total>0)publish(new("usage","","result",total,Num(usage,"cachedReadTokens")));
            }
        }
    }
    internal static async Task<object> DecideAgyAccess(StudioRequest req,AgUpdate? active,JsonElement param,IProgress<StudioEvent> sink,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var opts=Get(param,"options");
        var tool=active?.RequestTool(param)??default;
        string? Choice(string type){
            if(opts.ValueKind!=JsonValueKind.Array)return null;
            var matches=opts.EnumerateArray().Where(o=>Str(o,"kind")==type).ToArray();
            if(matches.Length!=1)return null;
            string id=Str(matches[0],"optionId");
            return id.Length is >0 and <=200&&opts.EnumerateArray().Count(o=>Str(o,"optionId")==id)==1?id:null;
        }
        object Decline(string why){
            sink.Report(new("toolIssue",why));
            return Choice("reject_once") is { } reject?new{outcome="selected",optionId=reject}:new{outcome="cancelled"};
        }
        if(active==null||tool.ValueKind!=JsonValueKind.Object||!req.CanInvestigate)
            return Decline("Gemini 当前会话无法核对该操作，未授权");
        if(Choice("allow_once") is not { } allow)
            return Decline("本次请求未提供单次授权选项，未修改长期权限");
        var raw=Get(tool,"rawInput");
        var kind=Str(tool,"kind");
        var name=Str(tool,"name").ToLowerInvariant();
        bool full=req.FullAccess&&req.Edit&&!req.Inspection;
        string Field(params string[] keys){
            if(raw.ValueKind!=JsonValueKind.Object)return "";
            var values=raw.EnumerateObject().Where(x=>keys.Contains(x.Name,StringComparer.OrdinalIgnoreCase))
                .Select(x=>x.Value.ValueKind==JsonValueKind.String?x.Value.GetString()??"":"").ToArray();
            return values.Length==1?values[0]:"";
        }
        bool approved=false;
        StudioToolAccess? prompt=null;
        if(kind is "read" or "search"){
            string target=Field("path","file","file_path","filePath","absolutePath","directory","dir_path","directoryPath","searchPath","search_path","searchDirectory","root");
            var normalized=StudioLocalAccess.OrdinaryLocalPath(target,req.Project);
            if(raw.ValueKind==JsonValueKind.Object&&raw.EnumerateObject().Any(p=>
                p.Name.ToLowerInvariant() is "command" or "commandline" or "command_line" or "shell" or "content" or "env" or "environment"))
                return Decline("Gemini 的文件请求附带其他操作，未按纯读取放行");
            if(normalized!=null&&(name is "read_file" or "view_file" or "list_dir" or "list_directory" or "find_by_name" or "grep_search" or "search_files" or "view_file_outline" or "")){
                approved=true;
            }else if(normalized!=null)prompt=new("只读检查",normalized,
                JsonSerializer.Serialize(new{kind,name,path=normalized,raw}),"相同成员、读取操作和本机路径");
            else return Decline("Gemini 未能确认可读的本机路径，请使用实际的本地文件路径");
        }else if(full&&kind=="edit"&&name is ("" or "write_to_file" or "replace_file_content" or "multi_replace_file_content" or "write_file" or "edit_file")){
            var target=Field("targetFile","path","file_path","filePath","absolutePath");
            var path=StudioLocalAccess.OrdinaryLocalPath(target,req.Project,allowNewFile:true);
            if(path==null||Directory.Exists(path)||raw.EnumerateObject().Any(p=>p.Name.ToLowerInvariant() is
                "command" or "commandline" or "command_line" or "shell" or "env" or "environment" or "script" or "stdin"))
                return Decline("Gemini 无法确认本次编辑的本机目标文件，未授权");
            approved=true;
        }else if(kind=="execute"){
            string cmd=Field("command","commandLine","command_line");
            if(raw.ValueKind!=JsonValueKind.Object||raw.EnumerateObject().Any(p=>
                p.Name.ToLowerInvariant() is "env" or "environment" or "input" or "stdin" or "script" or "commands"))
                return Decline("Gemini 的命令含有无法完整展示的其他输入，未执行");
            if(!req.Edit&&raw.EnumerateObject().Any(p=>p.Name.Equals("BypassSandbox",StringComparison.OrdinalIgnoreCase)&&p.Value.ValueKind==JsonValueKind.True))
                return Decline("Gemini 本次只读，已拒绝在沙箱外执行命令。请让 Gemini 用内置文件工具按绝对路径读取项目外文件");
            var extra=raw.EnumerateObject().Any(p=>p.Name.ToLowerInvariant() is not
                ("command" or "commandline" or "command_line" or "cwd" or "workingdirectory" or "working_directory" or "waitmsbeforeasync" or "toolsummary"));
            var cwd=Field("cwd","workingDirectory","working_directory");
            var hasCwd=raw.EnumerateObject().Any(p=>p.Name.ToLowerInvariant() is "cwd" or "workingdirectory" or "working_directory");
            var dir=hasCwd?StudioLocalAccess.OrdinaryLocalPath(cwd,req.Project):req.Project;
            bool terminal=name is "" or "run_command" or "execute_command";
            bool valid=Directory.Exists(dir)&&!string.IsNullOrWhiteSpace(cmd)&&Safe(cmd)==cmd&&
                !cmd.Any(c=>char.IsControl(c)&&c!='\n'&&c!='\r'&&c!='\t');
            if(!extra&&terminal&&dir!=null&&valid&&
                (full||StudioLocalAccess.SafeListing(cmd,dir)||StudioLocalAccess.SafeSourceSearch(cmd,dir)))
                approved=true;
            else if(!req.Edit)
                return Decline("Gemini 本次只读，终端仅允许受限的目录查询和单文件关键词检索。若需执行测试，请在本轮结束后授权执行并单独点名 Gemini");
            else if(valid&&cmd.Length<=3000)
            {
                var context=raw.EnumerateObject().Where(p=>p.Name is not ("toolSummary" or "WaitMsBeforeAsync"))
                    .OrderBy(p=>p.Name,StringComparer.Ordinal).Select(p=>new{key=p.Name,value=p.Value}).ToArray();
                var signature=JsonSerializer.Serialize(new{kind,name,directory=dir,context});
                prompt=new("额外命令（可能在沙箱外运行）",dir+"\n"+cmd,signature,"相同成员、目录、命令及参数");
            }
            else return Decline("Gemini 无法核实命令或工作目录，未执行");
        }else return Decline("Gemini 本次请求超出了当前文件权限，未修改外部文件或放宽网络限制");
        if(!approved&&prompt!=null&&req.ConfirmAccess!=null)
            approved=await req.ConfirmAccess(prompt,ct);
        ct.ThrowIfCancellationRequested();
        if(!approved)return Decline("Gemini 未获得本次操作的单次授权");
        return new{outcome="selected",optionId=allow};
    }

    private static async Task RunAcpAsync(StudioRequest req,ProcessStartInfo start,IProgress<StudioEvent> sink,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var blocks=ImageBlocks(req);
        using var child=new Process{StartInfo=start};
        ct.ThrowIfCancellationRequested();
        if(!child.Start())throw new InvalidOperationException("无法启动 Gemini 图片入口");
        void Stop(){try{if(!child.HasExited)child.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}}
        using var onStop=ct.Register(Stop);
        var stderr=child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        int seq=0;
        AgUpdate? active=null;
        async Task Write(object msg,CancellationToken cancel)
        {
            var line=JsonSerializer.Serialize(msg,StudioCoordination.JsonOptions);
            await child.StandardInput.WriteLineAsync(line.AsMemory(),cancel);
            await child.StandardInput.FlushAsync(cancel);
        }
        async Task<JsonElement> Rpc(string method,object args,CancellationToken cancel)
        {
            int id=++seq;
            await Write(new{jsonrpc="2.0",id,method,@params=args},cancel);
            // 写入完成只说明请求已交给 CLI，不能据此断言模型已识别图片。
            if(method=="session/prompt"&&req.Pictures.Length>0)
                sink.Report(new("progress",$"已发送 {req.Pictures.Length} 张图，等待 Gemini 回复"));
            while(await child.StandardOutput.ReadLineAsync(cancel) is { } line){
                if(string.IsNullOrWhiteSpace(line)||!line.TrimStart().StartsWith('{'))continue;
                using var doc=JsonDocument.Parse(line);var msg=doc.RootElement;
                var notification=Str(msg,"method");
                if(notification!=""){
                    if(notification=="session/update")active?.Receive(Get(msg,"params"));
                    if(msg.TryGetProperty("id",out var call)){
                        if(notification=="session/request_permission"){
                            var choice=await DecideAgyAccess(req,active,Get(msg,"params"),sink,cancel);
                            await Write(new{jsonrpc="2.0",id=call,result=new{outcome=choice}},cancel);
                        }else await Write(new{jsonrpc="2.0",id=call,error=new{code=-32601,message="Unsupported client operation"}},cancel);
                    }
                    continue;
                }
                if(Num(msg,"id")!=id)continue;
                if(Get(msg,"error").ValueKind==JsonValueKind.Object){
                    var detail=ErrorMessage(msg);
                    string stage=method=="session/prompt"?"请求失败":"会话准备失败，尚未发送";
                    if(Num(Get(msg,"error"),"code")==429||System.Text.RegularExpressions.Regex.IsMatch(detail,@"\b429\b")||
                        detail.Contains("RESOURCE_EXHAUSTED",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Gemini 图片{stage}（{method}），服务限流或额度不足，请稍后重试");
                    throw new InvalidOperationException($"Gemini 图片{stage}（{method}） "+Safe(Clip(detail,260)));
                }
                if(!msg.TryGetProperty("result",out var result))
                    throw new InvalidOperationException($"Gemini 图片入口返回不完整，未完成 {method}");
                return result.Clone();
            }
            throw new InvalidOperationException("Gemini 图片入口提前退出，未完成 "+method);
        }
        try{
            using var setup=CancellationTokenSource.CreateLinkedTokenSource(ct);
            setup.CancelAfter(TimeSpan.FromSeconds(70));
            var boot=setup.Token;
            sink.Report(new("progress","准备 Gemini 图片会话"));
            var init=await Rpc("initialize",new{protocolVersion=1,clientCapabilities=new{},clientInfo=new{name=StudioPlatform.ClientName,version=StudioPlatform.ClientVersion}},boot);
            var caps=Get(init,"agentCapabilities");
            if(Get(Get(caps,"promptCapabilities"),"image").ValueKind!=JsonValueKind.True)
                throw new InvalidOperationException("当前 AGY 版本未提供原生图片输入，已停止发送");
            var created=req.Session==null
                ?await Rpc("session/new",new{cwd=req.Project,mcpServers=Array.Empty<object>()},boot)
                :await Rpc("session/load",new{sessionId=req.Session,cwd=req.Project,mcpServers=Array.Empty<object>()},boot);
            string sid=req.Session??Str(created,"sessionId");
            if(!Guid.TryParseExact(sid,"D",out _))throw new InvalidOperationException("Gemini 图片会话标识无效");
            var modes=Get(Get(created,"modes"),"availableModes");
            var mode=req.AgyMode;
            if(req.Edit&&modes.ValueKind==JsonValueKind.Array&&!modes.EnumerateArray().Any(m=>Str(m,"id")=="auto"))
                mode="accept-edits";
            await Rpc("session/set_mode",new{sessionId=sid,modeId=mode},boot);
            var selectedModel=StudioPlatform.Model(req.Member);
            await Rpc("session/set_model",new{sessionId=sid,modelId=selectedModel},boot);
            sink.Report(new("session",sid));sink.Report(new("model",selectedModel));
            sink.Report(new("progress",req.Pictures.Length==0?"接续 Gemini 会话":$"正在发送 {req.Pictures.Length} 张图片"));
            active=new AgUpdate(sid,sink.Report);
            var result=await Rpc("session/prompt",new{sessionId=sid,prompt=blocks},ct);
            var stop=Str(result,"stopReason");
            var usage=Get(result,"usage");
            if(Num(usage,"totalTokens")>0)sink.Report(new("usage","","result",Num(usage,"totalTokens"),Num(usage,"cachedReadTokens")));
            if(stop!="end_turn")throw new InvalidOperationException("Gemini 本次未完成，停止原因 "+Safe(Clip(stop,64)));
            if(active.Result.Length>0)sink.Report(new("final",active.Result));
        }catch(OperationCanceledException)when(!ct.IsCancellationRequested){
            throw new InvalidOperationException("Gemini 图片入口准备超时，未自动重发");
        }catch(IOException ex)when(!ct.IsCancellationRequested){
            throw new InvalidOperationException("Gemini 图片通道中断，未收到完整结果，未自动重发",ex);
        }catch(JsonException ex){
            throw new InvalidOperationException("Gemini 图片入口返回格式异常，未收到完整结果",ex);
        }finally{
            try{child.StandardInput.Close();}catch(IOException){}
            if(!child.HasExited)await Task.WhenAny(child.WaitForExitAsync(),Task.Delay(1250));
            if(!child.HasExited){Stop();await child.WaitForExitAsync();}
            try{await stderr.WaitAsync(TimeSpan.FromSeconds(2));}catch(IOException){}catch(TimeoutException){}
        }
    }
}
