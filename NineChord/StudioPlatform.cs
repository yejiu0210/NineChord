using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;

namespace AIWorkspace;

internal static class StudioPlatform
{
    internal const string ClientName="NineChord", ClientVersion="0.1.0";
    internal const string ToolSource="";
    internal static bool Reserved(string path)=>path.Split('\\').Any(p=>p.StartsWith('.'));
    internal const string SessionMask="NineChord/Sessions/**";
    internal const string EnvironmentMask="*.env";
    internal const string PreflightLabel="正在检查本机 CLI…";
    internal const string AccessNotice="NineChord 使用所选 CLI 的本机权限和网络环境。";
    internal const string FullAccessHint="允许执行成员跨项目读写和运行命令";
    internal static string Home {get;}=DataFolder();
    private static string DataFolder()
    {
        var path=Environment.GetEnvironmentVariable("NINECHORD_HOME")??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NineChord");
        if(!StudioMedia.Local(path)||Path.GetPathRoot(path)==Path.GetFullPath(path))
            throw new InvalidDataException("数据目录不可用");
        return Path.GetFullPath(path);
    }
    internal static bool UseWallpaper(string path)=>path==":system"||
        (path==""&&Environment.GetEnvironmentVariable("NINECHORD_HOME")==null);
    internal static bool Quotas=>false;
    internal static string Account(string key)=>"main";
    internal static string Executable(string key)=>Clients.Resolve(key);
    internal static string Model(Member m)=>Clients.ResolveModel(m);
    internal static string Hint(string text)=>"";
    internal static void Configure(ProcessStartInfo start,StudioRequest req)
    {
        start.Environment.Remove("NINECHORD_HOME");
    }
}

public partial class StudioPage
{
    private void ConfigureDefaults()
    {
        quotaChoice=false;
        Network.Text="配置 CLI";
        AutomationProperties.SetName(Protection,"配置 CLI");
        if(!File.Exists(SelectionPath)&&Document.Selection==null)PickConfigured();
    }

    private void PickConfigured()
    {
        var ready=Clients.Ready;
        enabled.Clear();
        enabled.UnionWith(ready);
        if(ready.Length>0)
            leadAlias=StudioModels.All.First(m=>m.Key==ready[0]&&StudioModels.CanLead(m.Alias)).Alias;
    }

    private void RefreshUsage()
    {
        Totals.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        int count=Clients.Ready.Length;
        Network.Foreground=Tone(count==0?"#FFCC93":"#86E5C7");
        Protection.ToolTip=Clients.Problem!=""?Clients.Problem:$"已配置 {count} 个可用入口，点击选择或更换本机 CLI";
    }

    private Task<bool> CheckAsync(CancellationToken ct)
    {
        if(ct.IsCancellationRequested||closed)return Task.FromResult(false);
        RefreshUsage();
        if(Clients.Problem!=""){Tell(Clients.Problem,true);return Task.FromResult(false);}
        if(Clients.Ready.Length==0)
        {
            Tell("请点右上角「配置 CLI」，选择至少一个已登录的命令行程序");
            return Task.FromResult(false);
        }
        return Task.FromResult(true);
    }

    private void VerifyClick(object sender,RoutedEventArgs e)
    {
        if(busy||Host.HasRunningPage){Tell("请等所有会话结束后再更换 CLI",true);return;}
        if(Clients.Problem!=""){Tell(Clients.Problem,true);return;}
        if(!SetupWindow.Edit(Host.HostWindow))return;
        PickConfigured();
        ReloadStyle();ShowRoles();ShowMode();RefreshUsage();SaveSelection();
        Tell("已保存 CLI 路径。可直接点名成员，或选择多人协作。");
    }
}
public partial class StudioWorkspace
{
    internal bool HasRunningPage=>pages.Values.Any(page=>page.Running);
}
