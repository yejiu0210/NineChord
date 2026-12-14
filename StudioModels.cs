using System.Text.RegularExpressions;

namespace AIWorkspace;

internal sealed record StudioModel(string Key,string Alias,string Id,string DefaultLevel,string[] Levels,bool Encoded=false)
{
    public Member Apply(Member member,string? requested=null)
    {
        var level=requested??DefaultLevel;
        if((level!=""||Levels.Length>0)&&!Levels.Contains(level))
            throw new InvalidOperationException(Alias+" 不支持该档位，请从点名菜单选择");
        return member with {Model=Encoded?Id+"-"+level:Id,Effort=level,Alias=Alias,FixedLevel=false};
    }
}

internal static class StudioModels
{
    private static readonly string[] CodexLevels=["low","medium","high","xhigh","max","ultra","persistent"];
    private static readonly string[] ClaudeLevels=["low","medium","high","xhigh","max"];
    internal static readonly StudioModel[] All=[
        new("codex","GPT-6.3Astra","gpt-6.3-astra","medium",CodexLevels),
        new("codex","GPT-6.2Sol","gpt-6.2-sol","low",CodexLevels[..^1]),
        new("claude","Claude-Opus5.5","claude-opus-5-5","medium",ClaudeLevels),
        new("claude","Claude-Sonnet5.5","claude-sonnet-5-5","medium",ClaudeLevels),
        new("claude","Claude-Haiku5.5","claude-haiku-5-5","medium",ClaudeLevels),
        new("agy","Gemini-Hydrogen","gemini-4-hydrogen","medium",["low","medium","high","xhigh"],true),
        new("agy","Gemini-Neon","gemini-4-neon","high",["low","medium","high","xhigh"],true)
    ];
    internal const string LeadLevel="high";
    internal static bool CanLead(string alias)=>alias is "GPT-6.3Astra" or "Claude-Opus5.5" or "Gemini-Neon";
    internal static IEnumerable<StudioModel> Allowed(Member m) =>
        All.Where(x=>x.Key==m.Key && (m.AvailableAliases==null||m.AvailableAliases.Contains(x.Alias)));
    internal static void Validate(Member m)
    {
        var known=Allowed(m).SingleOrDefault(x=>x.Alias==m.Alias);
        if(known==null || !known.Levels.Contains(m.Effort) || m.Model!=(known.Encoded?known.Id+"-"+m.Effort:known.Id))
            throw new InvalidOperationException("当前账号没有启用该型号或思考档位，已停止调用");
    }
    internal static string Level(string level) => level==""?"Auto":LevelToken(level);
    internal static string LevelToken(string level) => level switch{
        "xhigh"=>"XHigh",""=> "",_=>char.ToUpperInvariant(level[0])+level[1..]
    };
    internal static string Pretty(string name) => name switch {
        "GPT-6.3Astra"=>"GPT-6.3 Astra","GPT-6.2Sol"=>"GPT-6.2 Sol",
        "Claude-Opus5.5"=>"Claude-Opus 5.5","Claude-Sonnet5.5"=>"Claude-Sonnet 5.5","Claude-Haiku5.5"=>"Claude-Haiku 5.5",
        _=>name
    };
    internal static string Reported(string id)
    {
        var match=All.FirstOrDefault(x=>id.Equals(x.Id,StringComparison.OrdinalIgnoreCase)||
            id.StartsWith(x.Id+"-",StringComparison.OrdinalIgnoreCase));
        return match==null?Pretty(id):Pretty(match.Alias);
    }
    internal static string Show(Member m) => Pretty(m.Alias!=""?m.Alias:m.Model!=""?m.Model:"默认模型")+" · "+Level(m.Effort);
    internal static string AutoDisplay(Member m) => Pretty(m.Alias!=""?m.Alias:m.Model!=""?m.Model:"默认模型")+" · "+(m.FixedLevel?Level(m.Effort):"Auto");
    internal static string Identifier(Member m) => m.Key+"|"+m.Model+"|"+m.Effort;
    internal static Member ResolveDefault(Member m,string? setting)
    {
        if(setting==null)setting=m.Model;
        if(string.IsNullOrWhiteSpace(setting))setting=CollaborationEngine.Team.Single(x=>x.Key==m.Key).Model;
        var resolved=FromAlias(m,setting);
        if(resolved!=null)return resolved;
        throw new InvalidOperationException(m.Title+" 未启用此型号，请从可用模型中选择");
    }
    internal static string Normalize(string s)=>s.ToLowerInvariant().Replace("-","").Replace("_","").Replace(".","").Replace(" ","");
    private static Member? FromAlias(Member m,string raw)
    {
        var id=Normalize(raw);
        foreach(var model in Allowed(m)){
            var prefix=Normalize(model.Alias);
            var slug=Normalize(model.Id);
            if(id==prefix||id==slug){
                if(m.Alias==model.Alias&&model.Levels.Contains(m.Effort))return model.Apply(m,m.Effort);
                return model.Apply(m);
            }
            foreach(var level in model.Levels)
                if(id==prefix+level||id==slug+level)return model.Apply(m,level) with {FixedLevel=true};
        }
        return null;
    }

    internal static readonly Regex AtPattern=new(@"(?<![A-Za-z0-9_./])@(?<name>(?:GPT-6\.[23][ ]+(?:Astra|Sol)|Claude-(?:Opus|Sonnet|Haiku)[ ]+5\.5)(?:-[a-zA-Z]+)?|[a-zA-Z][a-zA-Z0-9._-]*)",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    internal static Member[] Recipients(string message,Member[] roster,IEnumerable<string> enabled)
    {
        var result=new List<Member>();
        foreach(Match hit in AtPattern.Matches(message)){
            string name=hit.Groups["name"].Value.TrimEnd('.');
            string lower=name.ToLowerInvariant();
            string key=lower switch{
                "ag" or "antigravity" or "gemini"=>"agy",
                "gpt"=>"codex","opus"=>"claude",_=>lower};
            if(key=="all"){result.AddRange(roster);continue;}
            var exact=roster.FirstOrDefault(m=>m.Key==key);
            if(exact!=null){result.Add(exact with{Pinned=true});continue;}
            var preset=roster.Select(m=>FromAlias(m,name)).FirstOrDefault(m=>m!=null);
            if(preset!=null){result.Add(preset with{Pinned=true});continue;}
            if(lower.Contains("carbon")||lower.Contains("argon"))throw new InvalidOperationException("该 Gemini 型号不可用，请选择 Neon 或 Hydrogen");
            if(hit.Index==0||lower=="dot"||Regex.IsMatch(lower,@"^(gpt|claude|gemini|agy|codex|antigravity)"))
                throw new InvalidOperationException($"未识别 @{name}，请点「@」选择模型与思考档位");
        }
        if(result.Count==0)result.AddRange(roster.Where(m=>enabled.Contains(m.Key)));
        if(result.Count==0)throw new InvalidOperationException("选择成员或输入 @ 点名");
        return result.GroupBy(Identifier).Select(g=>g.OrderByDescending(m=>m.FixedLevel).ThenByDescending(m=>m.Pinned).First()).ToArray();
    }
}
