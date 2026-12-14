using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace AIWorkspace;

internal enum StudioAccess { ReadOnly, Ask, Assisted, Full }
internal sealed record StudioAccessSetting(string Conversation,string Project,StudioAccess Mode);

public partial class StudioPage
{
    private Popup? accessPopup;
    private StudioAccess accessMode;
    private bool FullAccess=>edit&&accessMode==StudioAccess.Full;
    private string AccessCaption=>!edit?"只读规划":accessMode switch{
        StudioAccess.Full=>"完全访问权限",StudioAccess.Ask=>"请求批准",_=>"直接执行"
    };

    private void RestoreAccess()
    {
        var saved=Document.Permission;
        bool hasProject=ProjectIsValid(project);
        edit=hasProject&&string.Equals(Document.EditForProject,project,StringComparison.OrdinalIgnoreCase);
        accessMode=edit?StudioAccess.Assisted:StudioAccess.ReadOnly;
        if(saved==null)return;
        if(saved.Conversation!=Document.Id||!string.Equals(saved.Project,project,StringComparison.OrdinalIgnoreCase)||
            !Enum.IsDefined(saved.Mode)||(!hasProject&&(project!=""||saved.Mode!=StudioAccess.Full))){
            edit=false;accessMode=StudioAccess.ReadOnly;
            return;
        }
        accessMode=saved.Mode;
        edit=accessMode!=StudioAccess.ReadOnly;
    }
    private void ApplyAccess(StudioAccess mode)
    {
        if(busy||!Enum.IsDefined(mode))return;
        if(mode!=StudioAccess.ReadOnly&&!(project==""&&mode==StudioAccess.Full)&&!ProjectIsValid(project)){
            Tell("请先选择一个有效的项目文件夹",true);return;
        }
        if(accessMode!=mode){
            // 切换权限后只沿用文字，不复用在不同权限下打开的进程会话。
            for(int i=0;i<Document.Workers.Count;i++)Document.Workers[i]=Document.Workers[i] with{Session=null,ImageSession=false};
        }
        accessMode=mode;
        edit=mode!=StudioAccess.ReadOnly;
        Document.EditForProject=edit&&project!=""?project:null;
        Document.Permission=mode is StudioAccess.Ask or StudioAccess.Full?new(Document.Id,project,mode):null;
        ProjectNudge.Visibility=Visibility.Collapsed;
        ProjectCaption();Changed();
        if(!Commit())Tell("本次权限已切换，但会话未能保存，请检查磁盘",true);
        Host.RefreshRows();
    }
    private void ShowAccess()
    {
        // 顶栏已有“选择项目”入口，这里只显示当前权限；未选项目时点击仍会打开项目选择
        Access.Content=AccessCaption;
        AutomationProperties.SetName(Access,AccessCaption);
        Access.ToolTip=FullAccess?"执行成员可跨项目修改和运行命令。指挥分工、只读核查和验收仍只读。点击切回只读":
            edit?"可跨目录排查，改动限所选项目。点击切回只读，右侧锁形菜单可选权限":
            project==""?"可只读排查本机文件，选项目后可直接修改":"当前只读，点击允许在此项目执行";
        Access.Foreground=Tone(FullAccess?"#FFAD66":edit?"#FFCA9D":"#C3CEF2");
        Access.BorderBrush=Tone(FullAccess?"#A85A2A":edit?"#5A4636":"#2A3352");
        Access.Background=Tone(FullAccess?"#3D2618":edit?"#261F22":"#141A2E");
        AccessChoices.BorderBrush=Access.BorderBrush;AccessChoices.Background=Access.Background;
        AccessChoices.Foreground=Access.Foreground;
        AccessChoices.ToolTip="设置访问权限   ·   "+AccessCaption+"\n此会话已记住 "+Document.ApprovedOperations.Count+" 条授权";
    }
    private void PickAccess(object sender,RoutedEventArgs e)
    {
        if(busy)return;
        if(accessPopup!=null)accessPopup.IsOpen=false;
        var list=new StackPanel{Width=342,Margin=new Thickness(6)};
        var panel=new Border{Child=list,Background=Tone("#FC161C30"),BorderBrush=Tone("#3A4570"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(15)};
        var popup=new Popup{Child=panel,PlacementTarget=AccessChoices,Placement=PlacementMode.Top,VerticalOffset=-6,StaysOpen=false,AllowsTransparency=true};
        accessPopup=popup;
        KeyboardNavigation.SetTabNavigation(panel,KeyboardNavigationMode.Cycle);
        void Option(string icon,string label,string hint,StudioAccess? value,Action activate){
            bool selected=value==accessMode;
            bool full=value==StudioAccess.Full;
            var primary=full?"#FF9949":"#F4F4FA";
            var horizontal=new DockPanel{LastChildFill=true};
            var symbol=new TextBlock{Text=icon,FontSize=16,FontFamily=new FontFamily("Segoe Fluent Icons"),Foreground=Tone(primary),
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)};
            horizontal.Children.Add(symbol);
            var tick=LabelText(selected?"✓":"",16,primary,true);tick.Width=17;DockPanel.SetDock(tick,Dock.Right);
            horizontal.Children.Add(tick);
            var stack=new StackPanel{Margin=new Thickness(0,0,7,0)};
            var heading=LabelText(label,14,primary,true);stack.Children.Add(heading);
            if(hint!=""){
                var subtitle=LabelText(hint,12,full?"#FFAB6A":"#98A2C4");
                subtitle.Margin=new Thickness(0,3,0,0);subtitle.TextWrapping=TextWrapping.Wrap;stack.Children.Add(subtitle);
            }
            horizontal.Children.Add(stack);
            var button=new Button{Content=horizontal,Style=(Style)FindResource("ProjectMenuItem"),Padding=new Thickness(10,8,6,8),Tag=value};
            AutomationProperties.SetName(button,label);AutomationProperties.SetHelpText(button,hint);
            button.Click+=(_,_)=>{popup.IsOpen=false;if(!busy)activate();};list.Children.Add(button);
        }
        void Change(StudioAccess mode){
            if(mode==accessMode)return;
            if(project==""&&mode is StudioAccess.Ask or StudioAccess.Assisted){
                if(!PickFolder())return;
            }
            if(mode==StudioAccess.Full&&!WorkspaceDialogs.Confirm(Host.HostWindow,"为本会话开启完全访问权限？",
                "执行成员可以用当前 Windows 账号读写项目外文件、运行命令，常规操作不再逐项确认。重开此会话仍然生效。\n\n"+StudioPlatform.AccessNotice+"\n\n仅对你信任的任务开启，可在权限菜单中随时切回。",
                "开启完全访问","取消",true,475))return;
            ApplyAccess(mode);
            if(!Document.ReadError)Tell("本会话   ·   "+AccessCaption+"   ·   已保存");
            Prompt.Focus();
        }
        Option("\uE890","只读规划","可跨项目排查，不改文件",StudioAccess.ReadOnly,()=>Change(StudioAccess.ReadOnly));
        Option("\uE7BA","请求批准","每位成员执行项目前先向你申请",StudioAccess.Ask,()=>Change(StudioAccess.Ask));
        Option("\uE9D9","帮我批准","直接执行项目任务，额外权限按需确认",StudioAccess.Assisted,()=>Change(StudioAccess.Assisted));
        Option("\uE785","完全访问权限",StudioPlatform.FullAccessHint,StudioAccess.Full,()=>Change(StudioAccess.Full));
        if(Document.ApprovedOperations.Count>0){
            list.Children.Add(new Border{Background=Tone("#2C3554"),Height=1,Margin=new Thickness(9,4,9,4)});
            Option("\uE74D","清除已记住的授权（"+Document.ApprovedOperations.Count+"）","只清除此会话，下次重新询问",null,ForgetApprovals);
        }
        panel.PreviewKeyDown+=(_,k)=>{
            if(k.Key==Key.Escape){k.Handled=true;popup.IsOpen=false;Prompt.Focus();return;}
            if(k.Key is not (Key.Up or Key.Down))return;
            var buttons=list.Children.OfType<Button>().ToArray();
            int index=Array.FindIndex(buttons,b=>b.IsKeyboardFocused);
            buttons[(Math.Max(index,0)+(k.Key==Key.Down?1:-1)+buttons.Length)%buttons.Length].Focus();k.Handled=true;
        };
        popup.Opened+=(_,_)=>list.Children.OfType<Button>().FirstOrDefault(b=>Equals(b.Tag,accessMode))?.Focus();
        popup.IsOpen=true;
    }
    private void ForgetApprovals()
    {
        if(busy)return;
        Document.ApprovedOperations.Clear();
        ShowAccess();Changed();
        if(Commit())Tell("已清除本会话记住的授权");
    }
    private StudioRequest WithAccess(StudioRequest req)
    {
        bool writable=req.Edit&&req.CanInvestigate&&!req.Inspection&&MemberCanEdit(req.Member.Alias);
        return req with{Edit=writable,FullAccess=writable&&FullAccess};
    }
    private string? OperationKey(StudioRequest req,StudioToolAccess tool)
    {
        if(string.IsNullOrWhiteSpace(tool.Match))return null;
        var identity=JsonSerializer.SerializeToUtf8Bytes(new{
            domain="workspace-approval-v1",Document.Id,req.Member.Key,req.Member.Alias,req.Account,
            cwd=Path.TrimEndingDirectorySeparator(Path.GetFullPath(req.Project)),req.Edit,mode=accessMode,action=tool.Match
        });
        return Convert.ToHexString(SHA256.HashData(identity));
    }
}
