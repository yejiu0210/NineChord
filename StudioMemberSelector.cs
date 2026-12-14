using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace AIWorkspace;

internal sealed record StudioSelection(string[] Team,string Leader,string Reviewer,bool DelegateSmall,bool Discuss,bool AutoModels,bool Relay);

public partial class StudioPage
{
    private static readonly string SelectionPath=Path.Combine(StudioMedia.Home,"selection.json");
    private string accountSignature="";
    private string AccountsSignature() => string.Join(";",CollaborationEngine.Team.Select(StudioStyle.Profile));

    private void RestoreSelection()
    {
        try{
            var path=SelectionPath;
            if(!File.Exists(path)||new FileInfo(path).Length>32000)return;
            var state=JsonSerializer.Deserialize<StudioSelection>(File.ReadAllText(path));
            if(state==null||state.Team==null)return;
            enabled.Clear();
            foreach(var key in state.Team.Where(k=>CollaborationEngine.Team.Any(m=>m.Key==k)))enabled.Add(key);
            leadAlias=state.Leader??"";reviewAlias=state.Reviewer??"";
            discuss=state.Discuss;delegateSmall=state.DelegateSmall;relay=state.Relay;quotaChoice=state.AutoModels;
        }catch(Exception){ }
    }
    private void SaveSelection()
    {
        var temporary=SelectionPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            var state=CaptureSelection();Changed();
            Directory.CreateDirectory(StudioMedia.Home);
            File.WriteAllText(temporary,JsonSerializer.Serialize(state));
            File.Move(temporary,SelectionPath,true);
        }catch(Exception){Tell("本次选择仅在当前窗口生效，未能保存到磁盘",true);}
        finally{try{if(File.Exists(temporary))File.Delete(temporary);}catch{ }}
    }
    private IEnumerable<StudioModel> VisibleModels() => roster.SelectMany(StudioModels.Allowed);
    private void RecheckSeats()
    {
        var available=VisibleModels().ToArray();
        var leaders=available.Where(x=>StudioModels.CanLead(x.Alias)).ToArray();
        if(!leaders.Any(model=>model.Alias==leadAlias)){
            var prior=StudioModels.All.FirstOrDefault(x=>x.Alias==leadAlias);
            leadAlias=(leaders.FirstOrDefault(x=>x.Key==prior?.Key)??leaders.FirstOrDefault())?.Alias??"";
        }
        if(!available.Any(model=>model.Alias==reviewAlias))reviewAlias="";
    }
    private void RefreshActiveProfiles()
    {
        if(busy||closed||accountSignature==AccountsSignature())return;
        if(seatPicker!=null)seatPicker.IsOpen=false;
        RosterPopup.IsOpen=false;
        ReloadStyle();ShowRoles();RefreshUsage();
        Tell("当前 CLI 账号有变更，已读取对应型号。请核对后再发送");
    }

    private Border MemberChip(Member m,bool active,Button toggle)
    {
        var border=new Border{Margin=new Thickness(0,0,6,0),CornerRadius=new CornerRadius(10),
            BorderBrush=toggle.BorderBrush,Background=toggle.Background,BorderThickness=new Thickness(1),
            VerticalAlignment=VerticalAlignment.Center};
        var strip=new StackPanel{Orientation=Orientation.Horizontal};
        toggle.Background=Brushes.Transparent;toggle.BorderBrush=Brushes.Transparent;
        toggle.Margin=new Thickness(0);toggle.Padding=new Thickness(5,2,5,2);
        AutomationProperties.SetAutomationId(toggle,"Toggle-"+m.Key);
        strip.Children.Add(toggle);
        strip.Children.Add(new Border{Width=1,Height=14,Background=Tone("#3A4466"),VerticalAlignment=VerticalAlignment.Center});
        string name=m.Pinned||!quotaChoice?StudioModels.Pretty(m.Alias).Split('-',2).Last():"自动";
        var options=new Button{Background=Brushes.Transparent,BorderBrush=Brushes.Transparent,
            Padding=new Thickness(6,2,7,2),FontSize=12,Foreground=Tone(m.Color),VerticalAlignment=VerticalAlignment.Stretch,
            Content=name+"  ▾",ToolTip="为 "+m.Title+" 选择型号，保留参与状态"};
        AutomationProperties.SetName(options,m.Title+" 选择模型 "+name);
        AutomationProperties.SetAutomationId(options,"SelectModel-"+m.Key);
        options.Click+=(_,_)=>SelectMemberModel(options,m);
        strip.Children.Add(options);border.Child=strip;
        return border;
    }
    private void SelectMemberModel(Button source,Member m)
    {
        if(busy)return;
        if(seatPicker!=null)seatPicker.IsOpen=false;
        RosterPopup.IsOpen=false;
        var stack=new StackPanel{MinWidth=270};
        var heading=LabelText(m.Title+"  ·  选择模型",14,"#F5F5FF",true);
        heading.Margin=new Thickness(7,5,0,6);stack.Children.Add(heading);
        var popup=new Popup{PlacementTarget=source,Placement=PlacementMode.Top,StaysOpen=false,AllowsTransparency=true,
            VerticalOffset=-8,Child=new Border{CornerRadius=new CornerRadius(12),BorderThickness=new Thickness(1),
                BorderBrush=Tone("#596488"),Background=Tone("#FE151D30"),Padding=new Thickness(9),Child=stack}};
        seatPicker=popup;
        void Option(StudioModel? model)
        {
            bool selected=model==null?!m.Pinned:model.Alias==m.Alias&&m.Pinned;
            string text=model==null?quotaChoice?"自动 · 按额度分配":"使用默认型号":StudioModels.Pretty(model.Alias);
            var line=new DockPanel();
            var mark=LabelText(selected?"✓":"",15,"#7EE9C3",true);DockPanel.SetDock(mark,Dock.Right);line.Children.Add(mark);
            var icon=Portrait(m,24,photos.GetValueOrDefault(m.Key));icon.Margin=new Thickness(0,0,10,0);line.Children.Add(icon);
            line.Children.Add(LabelText(text,13,selected?m.Color:"#E9EEFA",selected));
            var option=new Button{Content=line,Background=selected?Tone("#334061"):Brushes.Transparent,BorderBrush=Brushes.Transparent,
                Padding=new Thickness(7,5,7,5),HorizontalContentAlignment=HorizontalAlignment.Stretch,Tag=model?.Alias??"",
                ToolTip=model==null?"多人任务时由指挥选型，单独调用使用本组默认型号":"固定使用 "+StudioModels.Pretty(model.Alias)+"，思考档位仍按任务分配"};
            AutomationProperties.SetName(option,text);
            option.Click+=(_,_)=>{
                popup.IsOpen=false;
                if(accountSignature!=AccountsSignature()){RefreshActiveProfiles();return;}
                var draft=theme.Copy();
                var key=StudioStyle.Profile(m);
                if(model==null)draft.Models.Remove(key);else draft.Models[key]=model.Alias;
                try{draft.Save();}
                catch(IOException){Tell("型号未保存，请检查工作台目录",true);return;}
                catch(UnauthorizedAccessException){Tell("未能写入型号设置",true);return;}
                theme=draft;
                roster=CollaborationEngine.Team.Select(theme.Get).ToArray();
                RenderMembers();ShowRoles();Changed();
                Tell(m.Title+(model==null?" 已解除固定":" 已固定为 "+StudioModels.Pretty(model.Alias))+(enabled.Contains(m.Key)?"":"，当前未参与"));
                Prompt.Focus();
            };
            stack.Children.Add(option);
        }
        Option(null);
        foreach(var model in StudioModels.Allowed(m))Option(model);
        var note=LabelText("手动 @ 点名仅覆盖当前一轮",12,"#AEBBDA");
        note.Margin=new Thickness(8,7,8,4);stack.Children.Add(note);
        popup.IsOpen=true;
    }
}
