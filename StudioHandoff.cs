using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIWorkspace;

internal static class StudioHandoff
{
    private static bool Match(string value,string pattern)=>Regex.IsMatch(value,pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static string? Original(string input,string cwd)
    {
        if(string.IsNullOrWhiteSpace(input)||input.Length>1024||input.Any(char.IsControl))return null;
        string raw=input.Trim().Replace('/','\\');
        if(System.Text.RegularExpressions.Regex.IsMatch(raw,@"(^|\\)(con|aux|prn|nul|com\d|lpt\d)(\.|\\|$)",RegexOptions.IgnoreCase))return null;
        if(raw.StartsWith('\\')||raw.IndexOfAny(['*','?','"','<','>','|'])>=0||raw.IndexOf(':',Math.Min(2,raw.Length))>=0)return null;
        if(raw.Contains(':')&&(raw.Length<3||!char.IsAsciiLetter(raw[0])||raw[1]!=':'||raw[2]!='\\'))return null;
        try{
            var path=Path.GetFullPath(raw,cwd);
            if(!StudioMedia.Local(path)||Path.GetPathRoot(path)==path)return null;
            string key=Path.TrimEndingDirectorySeparator(path);
            if(key.Split('\\').Any(x=>x.EndsWith('.')||x.EndsWith(' ')))return null;
            return key;
        }catch{return null;}
    }

    internal static bool Within(string path,string root)=>path.StartsWith(Path.TrimEndingDirectorySeparator(root)+"\\",StringComparison.OrdinalIgnoreCase);

    // 沿前置关系查找，识别环内的边和必须保留的交接。
    internal static bool DependsOn(Assignment[] jobs,int from,int target)
    {
        var seen=new HashSet<int>();
        bool Visit(int i)=>i==target||seen.Add(i)&&(jobs[i].After??[]).Any(Visit);
        return Visit(from);
    }

    internal static Assignment[] Arrange(Assignment[] input,string task,string cwd,bool edit,bool full,bool relay)
    {
        if(input.Length==0)return input;
        if(input[0].Flow==StudioFlow.Replies)return input.Select(a=>a with{After=[],CheckOnly=true}).ToArray();
        var jobs=input.ToArray();
        var indices=Enumerable.Range(0,jobs.Length).ToArray();
        const string l10n=@"本地化|多语言|国际化|翻译|汉化|i18n|l10n|locale|locali[sz]";
        bool layered=Match(task,@"前后端|后端.{0,20}前端|前端.{0,20}后端|接口.{0,10}(对齐|联调|字段|变更)|api.contract|联调|"+l10n);
        string Role(Assignment a){
            if(a.Stage is "localization" or "frontend" or "backend")return a.Stage;
            if(a.Stage=="other"&&!Match(a.Job,l10n))return "other";
            if(Match(a.Job,l10n)||(a.Member.Key=="agy"&&Match(task,l10n)))return "localization";
            if(Match(a.Job,@"后端|服务端|backend|server.side")||layered&&a.Member.Key=="codex")return "backend";
            if(Match(a.Job,@"前端|客户端|frontend|client.side")||layered&&a.Member.Key=="claude")return "frontend";
            return "other";
        }
        var roles=jobs.Select(Role).ToArray();
        var owners=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach(int i in indices){
            var a=jobs[i];
            var needs=new SortedSet<int>(a.After??[]);
            if(needs.Any(n=>n<0||n>=jobs.Length||n==i))throw new InvalidOperationException("分工引用了无效的前置成员");
            var files=new List<string>();
            bool overlap=false;
            foreach(var given in a.Files??[]){
                var path=Original(given,cwd);
                if(!edit||a.CheckOnly)continue;
                if(path==null)throw new InvalidOperationException("文件分工中有无效路径，请指挥改用本机原件路径");
                if(!full&&!Within(path,cwd))throw new InvalidOperationException("分工需要修改项目外原件，请选对应项目或为本会话开启完全访问权限。未创建副本");
                if(!owners.TryAdd(path,i)){
                    if(owners[path]!=i)overlap=true;
                    continue;
                }
                files.Add(path);
            }
            jobs[i]=a with{Stage=roles[i],After=needs.ToArray(),Files=files.ToArray(),CheckOnly=a.CheckOnly||(overlap&&files.Count==0)};
        }
        if(jobs.Any(a=>a.After is {Length:>0})&&jobs[0].Flow==StudioFlow.Independent)
            jobs=jobs.Select(j=>j with{Flow=StudioFlow.Work}).ToArray();
        // 阶段仅用于分工提示。并行模式下由指挥明确给出实际前置，空数组就是可以立即开工。
        // 先按依赖拓扑排序。接力模式只再增加顺序约束，不改变成员编号。
        var order=Layers(jobs).SelectMany(group=>group).ToArray();
        if(relay)for(int n=1;n<order.Length;n++){
            int i=order[n];
            jobs[i]=jobs[i] with{After=(jobs[i].After??[]).Append(order[n-1]).Distinct().ToArray()};
        }
        return jobs;
    }

    internal static List<int[]> Layers(Assignment[] jobs)
    {
        if(jobs.Any(a=>(a.After??[]).Any(i=>i<0||i>=jobs.Length)))
            throw new InvalidOperationException("前置成员编号超出本轮分工范围，请重新分工");
        var done=new HashSet<int>();
        var waves=new List<int[]>();
        while(done.Count!=jobs.Length){
            var batch=Enumerable.Range(0,jobs.Length).Where(n=>!done.Contains(n)&&(jobs[n].After??[]).All(done.Contains)).ToArray();
            if(batch.Length==0)throw new InvalidOperationException("成员之间仍有循环依赖");
            done.UnionWith(batch);waves.Add(batch);
        }
        return waves;
    }

    internal static string SourceHint(string text,string project,bool edit,bool full)
    {
        var hint=StudioPlatform.Hint(text);
        return "本轮共同起点为 "+project+"。"+hint+(edit&&full?"工作区不限制用户指定目标的位置。修改指向的原件；如目标在工作区外，直接使用原路径，不要复制。":"");
    }
}

internal sealed record StudioInspection(string Summary,Dictionary<int,string> Fixes,bool Blocked)
{
    internal static StudioInspection Read(string raw,int[] allowed)
    {
        if(raw.Length<=12000){
            try{
                using var doc=JsonDocument.Parse(StudioCoordination.ResponseObject(raw,12000));

                var root=doc.RootElement;
                string Field(JsonElement e,string k)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!.Trim():"";
                var summary=Field(root,"summary");
                var decision=Field(root,"decision");
                if(summary.Length is >0 and <=2600&&decision is "pass" or "fix" or "blocked"){
                    if(root.EnumerateObject().GroupBy(item=>item.Name).Any(g=>g.Count()>1)||
                        root.TryGetProperty("fixes",out var pending)&&pending.ValueKind!=JsonValueKind.Array)return Bad();
                    Dictionary<int,string> fixes=new();
                    if(root.TryGetProperty("fixes",out var list)&&list.ValueKind==JsonValueKind.Array){
                        foreach(var x in list.EnumerateArray()){
                            var detail=Field(x,"instruction");
                            if(x.ValueKind!=JsonValueKind.Object||x.EnumerateObject().GroupBy(item=>item.Name).Any(g=>g.Count()>1)||
                                !x.TryGetProperty("member",out var v)||v.ValueKind!=JsonValueKind.Number||
                                !v.TryGetInt32(out int slot)||!allowed.Contains(slot-1)||detail.Length is 0 or >1200||
                                detail.Contains("[[")||!fixes.TryAdd(slot-1,detail))return Bad();
                        }
                    }
                    if(decision=="fix"&&fixes.Count==0||decision!="fix"&&fixes.Count>0)return Bad();
                    return new(summary,fixes,decision=="blocked");
                }
            }catch(JsonException){}
        }
        return Bad();
        static StudioInspection Bad()=>new("指挥没有返回可验证的交接结论，未自动启动返工或依赖这一步的任务",new(),true);
    }
}
