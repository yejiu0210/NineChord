using System.IO;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIWorkspace;

internal sealed record ClientOptions
{
    public string Path {get;init;}="";
    public Dictionary<string,string> Models {get;init;}=new();
}

// 路径只能来自当前用户明确保存的配置。禁止在项目目录或 PATH 中猜测要执行的命令。
internal static class Clients
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){WriteIndented=true};
    private static string FileName=>Path.Combine(StudioPlatform.Home,"clients.json");
    private static Dictionary<string,ClientOptions> Defaults()=>CollaborationEngine.Team.ToDictionary(m=>m.Key,_=>new ClientOptions());
    private static Dictionary<string,ClientOptions> current=Defaults();
    internal static string Problem {get;private set;}="";
    internal static ClientOptions Get(string key)=>current[key];
    internal static string[] Ready=>current.Keys.Where(key=>Valid(current[key].Path)).ToArray();
    private static bool Valid(string path)
    {
        try
        {
            return StudioMedia.Local(path)&&Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)&&
                File.Exists(path)&&!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)&&
                !string.Equals(Path.GetFullPath(path),Environment.ProcessPath,StringComparison.OrdinalIgnoreCase);
        }
        catch{return false;}
    }

    private static bool IsProgram(string path)
    {
        if(!Valid(path))return false;
        try
        {
            using var file=File.OpenRead(path);
            using var image=new PEReader(file);
            return image.PEHeaders.PEHeader!=null&&image.PEHeaders.IsExe&&!image.PEHeaders.IsDll;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or BadImageFormatException){return false;}
    }

    internal static void Load()
    {
        Directory.CreateDirectory(StudioPlatform.Home);
        if(!File.Exists(FileName)){Save(Defaults());return;}
        try
        {
            if(new FileInfo(FileName).Length>65536)throw new InvalidDataException();
            var data=JsonSerializer.Deserialize<Dictionary<string,ClientOptions>>(File.ReadAllBytes(FileName),Json)
                ??throw new InvalidDataException();
            var loaded=Defaults();
            foreach(var (key,option) in data)
            {
                if(!loaded.ContainsKey(key)||option?.Path==null||option.Models==null)throw new InvalidDataException();
                foreach(var (alias,id) in option.Models)
                {
                    if(!StudioModels.All.Any(m=>m.Key==key&&(m.Alias==alias||StudioModels.Pretty(m.Alias)==alias))||
                       id is null||!Regex.IsMatch(id,@"\A[A-Za-z0-9][A-Za-z0-9_.:/-]{0,99}\z"))
                        throw new InvalidDataException();
                }
                loaded[key]=option;
            }
            current=loaded;
            Problem="";
        }
        catch(Exception e) when(e is InvalidDataException or IOException or UnauthorizedAccessException or JsonException)
        {
            current=Defaults();
            Problem="无法读取 clients.json。已保留原文件，请检查配置格式和型号映射，再重启 NineChord。";
        }
    }

    internal static void Save(Dictionary<string,ClientOptions> options)
    {
        if(Problem!="")throw new InvalidOperationException(Problem);
        foreach(var (key,item) in options)
            if(item.Path!=""&&!IsProgram(item.Path))
                throw new InvalidDataException(key+" 需要有效的本机 .exe 完整路径，请重新选择或留空");
        var tmp=FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(options,Json));
            File.Move(tmp,FileName,true);
            current=options;
        }
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }

    internal static string Resolve(string key)
    {
        if(Problem!="")throw new InvalidOperationException(Problem);
        var path=Get(key).Path;
        if(!IsProgram(path))throw new InvalidOperationException("请在右上角「配置 CLI」选择可用的 "+key+".exe");
        return Path.GetFullPath(path);
    }
    internal static string ResolveModel(Member member)
    {
        var models=Get(member.Key).Models;
        var configured=models.GetValueOrDefault(member.Alias)??models.GetValueOrDefault(StudioModels.Pretty(member.Alias));
        if(configured==null)return member.Model;
        return member.Key=="agy"?configured+"-"+member.Effort:configured;
    }
}
