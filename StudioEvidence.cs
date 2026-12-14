using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AIWorkspace;

// 每轮只在内存中保存已登记的普通源码文件指纹。不给模型传递原始内容或整棵目录。
internal sealed class StudioEvidence
{
    private sealed record Stamp(string Kind,long Size=0,string Digest="");
    private readonly ConcurrentDictionary<string,Lazy<Stamp>> originals=new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string,Stamp> lastCheck=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex Source=new(@"\.(cs|xaml|csproj|props|targets|slnx?|tsx?|jsx?|mjs|vue|svelte|py|java|kt|go|rs|c|cpp|h|hpp|swift|html?|css|scss|jsonc?|ya?ml|toml|xml|resx|po|pot|md|txt|sql|gd|lua|ps1|sh|bat|dart|arb|strings|properties|ftl|xlf|xliff|tsx|php|rb|rsx|proto|graphql)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex Reserved=new(@"(?i)(^|[\\/])(\.ssh|\.aws|\.gnupg|\.git|\.codex|\.claude|\.gemini|appdata|windows|node_modules|\.env[^\\]*|credentials?|auth|secrets?|cookies|tokens?|api[._-]?keys?|login data|local state)([.\\/]|$)|[\\/](?:con|prn|aux|nul|com\d|lpt\d)(\.|\\|$)",RegexOptions.CultureInvariant);
    private static Stamp Measure(string path)
    {
        if(!Source.IsMatch(path)||Reserved.IsMatch(path)||!StudioMedia.Local(path))return new("excluded");
        string normalized=path.Replace('/','\\');
        if(normalized.StartsWith(Path.TrimEndingDirectorySeparator(StudioMedia.Home)+"\\",StringComparison.OrdinalIgnoreCase)
            ||StudioPlatform.Reserved(normalized))return new("excluded");
        try{
            var root=Path.GetPathRoot(path)!;
            string next=root;
            foreach(string part in path[root.Length..].Split('\\')){
                next=Path.Combine(next,part);
                var attributes=File.GetAttributes(next);
                if((attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device))!=0)return new("excluded");
            }
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,16384,FileOptions.SequentialScan);
            if(stream.Length>2*1024*1024)return new("excluded");
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var block=new byte[16384];
            int total=0;
            int count;
            while((count=stream.Read(block))>0){
                total+=count;
                if(total>2*1024*1024)return new("excluded");
                hash.AppendData(block,0,count);
            }
            return new("file",total,Convert.ToHexString(hash.GetHashAndReset()));
        }catch(FileNotFoundException){return new("missing");}
        catch(DirectoryNotFoundException){return new("missing");}
        catch{return new("unknown");}
    }
    internal void Note(string path)
    {
        _=originals.GetOrAdd(path,p=>new Lazy<Stamp>(()=>Measure(p))).Value;
    }
    internal string Report(IEnumerable<(int Owner,string Path)> files,CancellationToken ct,bool checkpoint=false)
    {
        var report=new StringBuilder();
        foreach(var (owner,path) in files){
            ct.ThrowIfCancellationRequested();
            if(report.Length>=12500){report.AppendLine("其余文件请按分工核实");break;}
            var old=originals.TryGetValue(path,out var before)?before.Value:new Stamp("unknown");
            var now=Measure(path);
            string status=(old.Kind,now.Kind) switch {
                ("file","file") when old.Digest==now.Digest=>"内容未变",
                ("file","file")=>$"内容已变 {old.Size} → {now.Size} 字节",
                ("missing","file")=>"新增",
                ("file","missing")=>"已删除",
                ("missing","missing")=>"仍不存在",
                _=>"未比对"
            };
            if(checkpoint){
                if(lastCheck.TryGetValue(path,out var previous)&&previous.Kind is "file" or "missing"&&
                    now.Kind is "file" or "missing"&&(previous.Digest!=now.Digest||previous.Kind!=now.Kind))
                    status+="（上次核对后有变化）";
                lastCheck[path]=now;
            }
            report.AppendLine($"{owner+1} 号   {status}   {path}");
        }
        return report.ToString();
    }
}
