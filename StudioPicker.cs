using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AIWorkspace;

public partial class StudioPage
{
    private string leadAlias="GPT-6.3Astra";
    private string reviewAlias="";
    private bool discuss=true,delegateSmall=true,compact,quotaChoice=StudioPlatform.Quotas;
    private int selectedOption=-1,mentionStart=-1,mentionEnd=-1;
    private bool replacing;
    private readonly List<string> mentionItems=new();
    private Popup? seatPicker;

    private void ShowRoles()
    {
        LeadChoice.Content=leadAlias==""?"指挥  未设置  ▾":"指挥  "+StudioModels.Pretty(leadAlias)+(compact?"":" · High")+"  ▾";
        LeadChoice.ToolTip=(quotaChoice?"多人任务按剩余额度选择具体模型":"多人任务使用设定的型号")+"，手动点名优先。点击切换指挥和选型方式\n协作改动在关键交接时只读核对，每人每轮最多返工一次，会额外使用额度";
        ReviewChoice.Content=reviewAlias==""?"验收 关 ▾":compact?"验收 开 ▾":"验收  "+StudioModels.Pretty(reviewAlias)+"  ▾";
        ReviewChoice.ToolTip=(reviewAlias==""?"选择最终验收模型":"验收模型  "+StudioModels.Pretty(reviewAlias))+"\n只核对你要求的成果，闲聊和签到跳过验收";
        ReviewChoice.Foreground=Tone(reviewAlias==""?"#B6BFD9":"#82E3D0");
        DelegateChoice.Content=delegateSmall?(compact?"子任务 开":"子任务 自动"):"子任务 关";
        DelegateChoice.Foreground=Tone(delegateSmall?"#ACBDFF":"#BCC6DF");
        PeerChoice.Content=discuss?"互聊  1 轮":"互聊  关";
        PeerChoice.Foreground=Tone(discuss?"#9CE9D8":"#BCC6DF");
        RecipientHint();
    }

    private void ToggleDelegation(object sender,RoutedEventArgs e)
    {
        if(busy)return;
        delegateSmall=!delegateSmall;ShowRoles();SaveSelection();
        Tell(delegateSmall?"各成员可自主拆分多项只读任务，结果一次汇总":"本轮不派发子任务");
    }
    private void TogglePeer(object sender,RoutedEventArgs e)
    {
        if(busy)return;
        discuss=!discuss;ShowRoles();SaveSelection();
        Tell(discuss?"有协作依赖时才互问，同一人最多追加一次只读回复":"已关闭自动互聊");
    }
    private void PickLead(object sender,RoutedEventArgs e)=>PickSeat(LeadChoice,true);
    private void PickReview(object sender,RoutedEventArgs e)=>PickSeat(ReviewChoice,false);
    private void PickSeat(Button button,bool leader)
    {
        if(busy)return;
        if(seatPicker!=null)seatPicker.IsOpen=false;
        var stack=new StackPanel();
        var title=LabelText(leader?"先分工，再开始多人任务":"最后一次只读核验",14,"#F8F8FF",true);
        title.Margin=new Thickness(7,4,7,4);stack.Children.Add(title);
        var note=LabelText(leader?StudioPlatform.Quotas?"按候选型号、成员分工和剩余额度分配任务":"按已选型号和成员专长分配任务":"开启后会向验收模型发送任务和团队的回复",12,"#B9C4E4");
        note.Margin=new Thickness(7,0,7,7);stack.Children.Add(note);
        var popup=new Popup{PlacementTarget=button,Placement=leader?PlacementMode.Bottom:PlacementMode.Top,StaysOpen=false,
            AllowsTransparency=true,VerticalOffset=leader?7:-7,Child=new Border{
                Padding=new Thickness(10),Background=Tone("#FE161D31"),BorderBrush=Tone("#505F8B"),BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(12),Child=stack}};
        seatPicker=popup;
        void Option(string alias)
        {
            var selected=(leader?leadAlias:reviewAlias)==alias;
            var m=alias==""?null:Named(alias,leader);
            var line=new DockPanel();
            if(m!=null){
                var face=Portrait(m,26,photos.GetValueOrDefault(m.Key));
                face.Margin=new Thickness(0,0,10,0);line.Children.Add(face);
            }
            var tail=LabelText(selected?"✓":"",14,"#82E3D0");DockPanel.SetDock(tail,Dock.Right);line.Children.Add(tail);
            line.Children.Add(LabelText(m==null?"关闭验收":StudioModels.Show(m),13));
            var item=new Button{Content=line,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Background=selected?Tone("#333C60"):Brushes.Transparent,Padding=new Thickness(8,5,8,5),
                Margin=new Thickness(0,1,0,1),BorderBrush=Brushes.Transparent};
            item.Click+=(_,_)=>{
                if(leader)leadAlias=alias;else reviewAlias=alias;
                popup.IsOpen=false;ShowRoles();SaveSelection();
                Prompt.Focus();
            };
            stack.Children.Add(item);
        }
        if(leader&&StudioPlatform.Quotas){
            var mode=new Button{Margin=new Thickness(0,0,0,6),HorizontalContentAlignment=HorizontalAlignment.Left,
                Content=quotaChoice?"✓  按额度自动选模型":"按默认型号分工",ToolTip="在当前成员和账号范围内选择型号。手动点名不变更。"};
            mode.Click+=(_,_)=>{quotaChoice=!quotaChoice;popup.IsOpen=false;RenderMembers();ShowRoles();ShowMode();SaveSelection();
                Tell(quotaChoice?"已开启按额度选型，手动点名优先":"已锁定默认型号");};
            stack.Children.Add(mode);
        }else if(!leader)Option("");
        foreach(var profile in VisibleModels().Where(p=>!leader||StudioModels.CanLead(p.Alias)))Option(profile.Alias);
        if(leader&&leadAlias=="")stack.Children.Add(LabelText("请在外观与分工中启用一种指挥型号",12,"#FFC08C"));
        popup.IsOpen=true;
    }
    private Member Named(string alias,bool leader=false)
    {
        var spec=VisibleModels().Single(s=>s.Alias==alias);
        if(leader&&!StudioModels.CanLead(alias))throw new InvalidOperationException("该型号未列入指挥候选");
        return spec.Apply(roster.Single(x=>x.Key==spec.Key),leader?StudioModels.LeadLevel:null);
    }

    private void MentionClick(object sender,RoutedEventArgs e)
    {
        if(busy&&!acceptingQuestions)return;
        Prompt.Focus();
        int at=Prompt.SelectionStart;
        var value=(at!=0&&!char.IsWhiteSpace(Prompt.Text[at-1])?" ":"")+"@";
        Prompt.SelectedText=value;
        Prompt.CaretIndex=at+value.Length;
        UpdatePicker();
    }
    private void CaretMoved(object sender,RoutedEventArgs e)=>UpdatePicker();
    private void UpdatePicker()
    {
        if(replacing||RosterPopup==null||Prompt==null||!IsLoaded||(busy&&!acceptingQuestions))return;
        int pos=Prompt.CaretIndex;
        if(Prompt.SelectionLength>0||pos<1||pos>Prompt.Text.Length){RosterPopup.IsOpen=false;return;}
        var match=Regex.Match(Prompt.Text[..pos],@"(?<![A-Za-z0-9_./])@([a-zA-Z0-9._-]*)$");
        if(!match.Success){RosterPopup.IsOpen=false;return;}
        string word=StudioModels.Normalize(match.Groups[1].Value);
        mentionStart=match.Index;mentionEnd=pos;
        Choices.Children.Clear();mentionItems.Clear();
        var assigned=Document.Workers.Where(t=>t.Folder==project).Select(t=>t.Alias).ToHashSet();
        foreach(var model in VisibleModels().OrderByDescending(m=>assigned.Contains(m.Alias)))
        {
            var link=Document.Workers.FirstOrDefault(w=>w.Alias==model.Alias&&w.Folder==project&&w.Account==CollaborationEngine.Account(model.Key));
            if(acceptingQuestions&&(briefing||link==null||!workerSlots.ContainsKey(model.Alias)||WasStopped(model.Alias)))continue;
            string id=StudioModels.Normalize(model.Alias);
            if(!id.Contains(word)&&!model.Key.StartsWith(word,StringComparison.Ordinal))continue;
            var member=roster.Single(x=>x.Key==model.Key);
            var content=new DockPanel();
            var face=Portrait(member,26,photos.GetValueOrDefault(member.Key));
            face.Margin=new Thickness(0,0,10,0);content.Children.Add(face);
            string flag=link==null?"Auto":(directTails.TryGetValue(model.Alias,out var tail)&&!tail.IsCompleted?"工作中":"可追问")+" · "+StudioModels.Level(link.Level);
            var level=LabelText(flag,12,link==null?"#B8C4DF":"#80E9C9");
            DockPanel.SetDock(level,Dock.Right);content.Children.Add(level);
            content.Children.Add(LabelText("@"+StudioModels.Pretty(model.Alias),14,member.Color,true));
            var option=new Button{Content=content,Padding=new Thickness(8,4,9,4),BorderBrush=Brushes.Transparent,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Focusable=false,Background=Brushes.Transparent,
                ToolTip=model.Id+(model.Levels.Length>0?"  ·  "+string.Join(" / ",model.Levels.Select(StudioModels.Level)):"  ·  Orchestrator")};
            int n=mentionItems.Count;mentionItems.Add(model.Alias);
            option.Click+=(_,_)=>InsertMention(n);
            Choices.Children.Add(option);
        }
        RosterPopup.IsOpen=mentionItems.Count!=0;
        if(RosterPopup.IsOpen){SelectOption(0);ChoicesView.ScrollToTop();}
    }
    private void SelectOption(int n)
    {
        selectedOption=(n+mentionItems.Count)%mentionItems.Count;
        for(int i=0;i<Choices.Children.Count;i++)
            ((Button)Choices.Children[i]).Background=i==selectedOption?Tone("#343F64"):Brushes.Transparent;
        ((Button)Choices.Children[selectedOption]).BringIntoView();
    }
    private void InsertMention(int n)
    {
        if(n<0||n>=mentionItems.Count||mentionEnd>Prompt.Text.Length||mentionStart<0)return;
        replacing=true;RosterPopup.IsOpen=false;
        try{
            string insert="@"+StudioModels.Pretty(mentionItems[n])+" ";
            Prompt.Select(mentionStart,mentionEnd-mentionStart);
            Prompt.SelectedText=insert;Prompt.CaretIndex=mentionStart+insert.Length;Prompt.Focus();
        }finally{replacing=false;}
    }
    private bool HandlePicker(KeyEventArgs e,ModifierKeys modifiers)
    {
        if(!RosterPopup.IsOpen||modifiers!=ModifierKeys.None)return false;
        switch(e.Key)
        {
            case Key.Up:SelectOption(selectedOption-1);break;
            case Key.Down:SelectOption(selectedOption+1);break;
            case Key.Enter:case Key.Tab:InsertMention(selectedOption);break;
            case Key.Escape:RosterPopup.IsOpen=false;break;
            default:return false;
        }
        e.Handled=true;return true;
    }
}
