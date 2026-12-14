using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIWorkspace;

internal sealed record StudioPhoto(string Name,byte[] Png);
internal sealed record StudioQueued(string Id,string Text,string Time,StudioPhoto[] Pictures,string Project,StudioAccess Access,string Accounts);
internal sealed class StudioRecord
{
    public string Key {get;set;}="user";
    public string Model {get;set;}="";
    public string Alias {get;set;}="";
    public string Role {get;set;}="";
    public string Text {get;set;}="";
    public string Status {get;set;}="";
    public string Count {get;set;}="";
    public string Time {get;set;}="";
    public bool Failed {get;set;}
    public string ErrorCode {get;set;}="";
    public string ErrorDetail {get;set;}="";
    public string QueueId {get;set;}="";
    public string RetryFingerprint {get;set;}="";
    public bool RetryPlanOnly {get;set;}
    public List<string> Steps {get;set;}=[];
    public byte[]? Thumb {get;set;}
    public StudioPhoto[]? PendingPictures {get;set;}
    public List<byte[]> Thumbs {get;set;}=[];
}

internal sealed class StudioChat : IJsonOnDeserialized
{
    public string Id {get;init;}=Guid.NewGuid().ToString("N");
    public string Title {get;set;}="新会话";
    public bool Named {get;set;}
    public bool Pinned {get;set;}
    public DateTimeOffset Updated {get;set;}=DateTimeOffset.Now;
    public string Project {get;set;}="";
    public string Draft {get;set;}="";
    public byte[]? DraftImage {get;set;}
    public string ImageLabel {get;set;}="";
    public StudioPhoto[] DraftImages {get;set;}=[];
    public string? EditForProject {get;set;}
    public StudioAccessSetting? Permission {get;set;}
    public HashSet<string> ApprovedOperations {get;set;}=new();
    public StudioSelection? Selection {get;set;}
    public Dictionary<string,string>? ModelPicks {get;set;}
    public Dictionary<string,string> Histories {get;set;}=new();
    public List<StudioRecord> Records {get;set;}=[];
    public List<StudioQueued> Queue {get;set;}=[];
    public StudioQueued? Preparing {get;set;}
    void IJsonOnDeserialized.OnDeserialized()
    {
        Queue??=[];
        // 只有出队已持久化才允许派发。中途退出时恢复到队首，仍须手动继续。
        if(Preparing is {} item){
            if(Queue.All(q=>q.Id!=item.Id))Queue.Insert(0,item);
            Records?.RemoveAll(r=>r.Key=="user"&&r.QueueId==item.Id);
        }
        Preparing=null;
        if(Queue.Any(q=>q==null||string.IsNullOrWhiteSpace(q.Id)||string.IsNullOrWhiteSpace(q.Text)||q.Pictures==null||
            q.Pictures.Any(p=>p?.Png==null))||Queue.Select(q=>q.Id).Distinct().Count()!=Queue.Count)
            throw new InvalidDataException("队列内容无效，保留原会话");
    }
    public List<StudioBinding> Workers {get;set;}=[];
    public Dictionary<string,string> Briefings {get;set;}=new();
    public long Tokens {get;set;}
    public long Cached {get;set;}
    [JsonIgnore]public bool Empty=>Preparing==null&&Queue.Count==0&&Records.Count==0&&Draft.Length==0&&DraftImage==null&&DraftImages.Length==0&&Project==""&&!Named&&!Pinned&&Permission==null&&ApprovedOperations.Count==0;
    [JsonIgnore]public bool ReadError {get;set;}
    [JsonIgnore]public string ProjectTitle=>string.IsNullOrEmpty(Project)?"":Path.GetFileName(Path.TrimEndingDirectorySeparator(Project));
    public string ShortName()
    {
        if(Named||Records.Count>0)return Title;
        return Draft.Trim().Length>0?Extract(Draft):"新会话";
    }
    public static string Extract(string message)
    {
        var text=StudioModels.AtPattern.Replace(message,"").Trim().ReplaceLineEndings(" ");
        if(text=="")return "新会话";
        if(text.Length<=42)return text;
        return text[..(char.IsHighSurrogate(text[41])?41:42)]+"…";
    }
}

internal static class StudioStorage
{
    internal static readonly string Root=Path.Combine(StudioMedia.Home,"Sessions");
    private static string FileFor(StudioChat chat)
    {
        if(!Guid.TryParseExact(chat.Id,"N",out _))throw new InvalidDataException("会话标识无效");
        return Path.Combine(Root,chat.Id+".chat");
    }
#if AIWORKSPACE_DESKTOP
    private static readonly byte[] Purpose="AIWorkspace.Studio.CN.v1"u8.ToArray();
#else
    private static readonly byte[] Purpose="NineChord.Studio.v1"u8.ToArray();
#endif
    internal static List<StudioChat> Load(out int errors)
    {
        errors=0;
        var saved=new List<StudioChat>();
        if(!Directory.Exists(Root))return saved;
        try{
            foreach(string path in Directory.GetFiles(Root,"*.chat",SearchOption.TopDirectoryOnly)){
                try{
                    if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out _))continue;
                    var raw=ProtectedData.Unprotect(File.ReadAllBytes(path),Purpose,DataProtectionScope.CurrentUser);
                    try{
                        var chat=JsonSerializer.Deserialize<StudioChat>(raw);
                        if(chat==null||!string.Equals(FileFor(chat),path,StringComparison.OrdinalIgnoreCase)||
                           chat.Records==null||chat.Histories==null||chat.Title==null||chat.Draft==null||chat.Project==null)
                            throw new InvalidDataException();
                        chat.ApprovedOperations??=new();
                        saved.Add(chat);
                    }finally{CryptographicOperations.ZeroMemory(raw);}
                }catch(Exception){errors++;}
            }
        }catch(Exception){errors++;}
        return saved.OrderByDescending(m=>m.Updated).ToList();
    }
    internal static string? Last()
    {
        try{return File.ReadAllText(Path.Combine(Root,"last")).Trim();}catch{return null;}
    }
    internal static void Select(StudioChat chat)
    {
        try{
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root,"last"),chat.Id);
        }catch{ }
    }
    internal static void Save(StudioChat chat)
    {
        Directory.CreateDirectory(Root);
        string dest=FileFor(chat);
        string temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
        byte[] source=JsonSerializer.SerializeToUtf8Bytes(chat);
        try{
            var protectedBytes=ProtectedData.Protect(source,Purpose,DataProtectionScope.CurrentUser);
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                stream.Write(protectedBytes);stream.Flush(true);
            }
            File.Move(temp,dest,true);
            chat.ReadError=false;
        }finally{
            CryptographicOperations.ZeroMemory(source);
            if(File.Exists(temp))File.Delete(temp);
        }
    }
    internal static void Remove(StudioChat chat)
    {
        var path=FileFor(chat);
        if(File.Exists(path))File.Delete(path);
    }
}
