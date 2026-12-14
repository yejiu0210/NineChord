using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace AIWorkspace;

internal static class SetupWindow
{
    internal static bool Edit(Window owner)
    {
        var (window,fields)=WorkspaceDialogs.Create(owner,"NineChord · 配置 CLI",620);
        if(owner.Content is StudioWorkspace host)window.Resources.MergedDictionaries.Add(host.Resources);
        window.Background=new SolidColorBrush(Color.FromRgb(19,25,44));
        var intro=WorkspaceDialogs.Status(fields);
        intro.FontSize=14;
        intro.Foreground=Brushes.AliceBlue;
        intro.Text="选择已安装并登录的命令行程序。只需配置要用的成员，无需在此填写账号或密钥。请确认程序来源可信。";
        intro.Margin=new Thickness(0,0,0,12);
        var inputs=new Dictionary<string,TextBox>();
        foreach(var member in CollaborationEngine.Team)
        {
            var key=member.Key;
            var path=Clients.Get(key).Path;
            var line=new DockPanel{Margin=new Thickness(0,5,0,9)};
            var pick=new Button{Content="浏览…",Margin=new Thickness(10,0,0,0),MinWidth=76};
            AutomationProperties.SetName(pick,"选择 "+key+".exe");
            DockPanel.SetDock(pick,Dock.Right);
            line.Children.Add(pick);
            var input=new TextBox{Text=path,VerticalContentAlignment=VerticalAlignment.Center,MaxLength=2048};
            AutomationProperties.SetName(input,key+".exe 路径");
            inputs[key]=input;
            pick.Click+=(_,_)=>{
                var dialog=new OpenFileDialog{Title="选择 "+key+".exe",Filter="程序文件|*.exe",CheckFileExists=true};
                if(dialog.ShowDialog(window)==true)input.Text=dialog.FileName;
            };
            fields.Children.Add(new TextBlock{Text=member.Title+"   ·   "+key+".exe",Foreground=Brushes.LightSteelBlue});
            line.Children.Add(input);
            fields.Children.Add(line);
        }
        var error=WorkspaceDialogs.Status(fields);
        error.Foreground=Brushes.LightSalmon;
        var confirm=WorkspaceDialogs.Actions(window,fields,"保存");
        confirm.Click+=(_,_)=>{
            var options=inputs.ToDictionary(pair=>pair.Key,pair=>Clients.Get(pair.Key) with{Path=pair.Value.Text.Trim().Trim('"')});
            if(options.Values.All(o=>o.Path=="")){error.Text="请至少选择一个 CLI";return;}
            try{Clients.Save(options);window.DialogResult=true;}
            catch(InvalidDataException ex){error.Text=ex.Message;}
            catch(Exception){error.Text="保存失败，请检查本机数据目录的写入权限";}
        };
        return window.ShowDialog()==true;
    }
}
