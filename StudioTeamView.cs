using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;

namespace AIWorkspace;

public partial class StudioPage
{
    private StudioTeam? room;
    private readonly HashSet<string> waitingToStart=new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> readOnlyMembers=new(StringComparer.OrdinalIgnoreCase);
    private bool MemberCanEdit(string alias)=>edit&&!readOnlyMembers.Contains(alias);

    private void BeginTeam(Assignment[] jobs,string folder,bool chat,CancellationToken ct)
    {
        CloseTeam();
        readOnlyMembers.UnionWith(jobs.Where(job=>job.CheckOnly||job.Flow==StudioFlow.Replies).Select(job=>job.Member.Alias));
        waitingToStart.UnionWith(jobs.Select(j=>j.Member.Alias));
        if(jobs.Length<2)return;
        StudioTeam? current=null;
        current=new StudioTeam(jobs,folder,edit,FullAccess,chat,ct,entry=>{
            if(Dispatcher.HasShutdownStarted)return;
            void Apply(){
                if(closed||ct.IsCancellationRequested||room!=current||entry.Source is {} from&&room?.Current(from)!=true)return;
                RefreshTeam();
                if(entry.Kind=="claim")return;
                var name=StudioCoordination.Name(jobs[entry.To].Member);
                string role=entry.Kind switch{"ask"=>"提问 @"+name,"reply"=>"答复 @"+name,_=>"进度同步"};
                var note=StartRow(jobs[entry.From].Member with{Role=role},"已同步",true);
                note.Answer.Append(entry.Body);
                Post(note,Bubble(note.Member,entry.Body));
                Finish(note);
            }
            if(Dispatcher.CheckAccess())Apply();
            else _=Dispatcher.InvokeAsync(Apply);
        });
        room=current;
        TeamPanel.Visibility=Visibility.Visible;
        RefreshTeam();
    }
    private void CloseTeam()
    {
        room?.Dispose();room=null;readOnlyMembers.Clear();waitingToStart.Clear();
        TeamPanel.Visibility=TeamDetails.Visibility=Visibility.Collapsed;
        TeamRows.Text=TeamSummary.Text="";TeamRows.ToolTip=null;TeamChips.Children.Clear();
        TeamArrow.Text="展开  ▾";
    }
    private void TeamToggleClick(object sender,RoutedEventArgs e)
    {
        bool expand=TeamDetails.Visibility!=Visibility.Visible;
        TeamDetails.Visibility=expand?Visibility.Visible:Visibility.Collapsed;
        TeamArrow.Text=expand?"收起  ▴":"展开  ▾";
        RefreshTeam();
    }
    private void MarkTeam(int n,string phase,string? result=null,bool stop=false)
    {
        room?.Mark(n,phase,result,stop);RefreshTeam();
    }
    // 成员阶段分类：决定胶囊颜色和汇总计数。等待类细分原因，便于区分“在等谁”。
    internal enum TeamKind{Running,Adjusting,WaitPrereq,WaitAnswer,WaitLeader,Queued,Done,Failed}
    internal static TeamKind Classify(string phase)
    {
        if(phase.StartsWith("等待回答")||phase.StartsWith("等待授权"))return TeamKind.WaitAnswer;
        // “指挥检查中”是成员交付后等指挥做交接检查，本人并未在执行
        if(phase.StartsWith("等待指挥")||phase.StartsWith("指挥检查"))return TeamKind.WaitLeader;
        if(phase.StartsWith("等待"))return TeamKind.WaitPrereq;
        if(phase.StartsWith("中断调整")||phase.StartsWith("调整后")||phase.StartsWith("返工"))return TeamKind.Adjusting;
        // “准备启动”是 StudioTeam 的初始阶段，成员还没开工，不能算进并行人数
        if(phase is "排队中" or "准备启动")return TeamKind.Queued;
        if(phase is "已交付" or "已回复" or "已答复" or "交接通过"||phase.StartsWith("已返工"))return TeamKind.Done;
        if(phase is "未完成" or "已停止" or "未派发" or "交接受阻" or "追问未完成" or "答疑未完成")return TeamKind.Failed;
        return TeamKind.Running;
    }
    private static (string Dot,string Text,string Back) Palette(TeamKind kind)=>kind switch{
        TeamKind.Running=>("#5FE0B5","#CFF5E8","#1A3A36"),
        TeamKind.Adjusting=>("#F2A65A","#FFE2C4","#3D2C1E"),
        TeamKind.WaitPrereq=>("#E8C483","#F6E6C6","#35301F"),
        TeamKind.WaitAnswer=>("#C49BFF","#E8DBFF","#2F2547"),
        TeamKind.WaitLeader=>("#7CCBEA","#D6EEF8","#1E3242"),
        TeamKind.Queued=>("#8E98BA","#C9D0E8","#222A42"),
        TeamKind.Done=>("#7FA7FF","#D3E0FF","#1E2A48"),
        _=>("#FF8E8E","#FFD6D3","#3E2128")};
    private static string Reason(TeamKind kind,string phase)=>kind switch{
        TeamKind.WaitPrereq=>"等待前置任务交付："+phase["等待".Length..].Trim(),
        TeamKind.WaitAnswer=>phase.StartsWith("等待授权")?"等待你授权后继续":"等待提问得到回答",
        TeamKind.WaitLeader=>phase.StartsWith("指挥检查")?"已交付，等待指挥检查交接":"等待指挥决定下一步",
        TeamKind.Queued=>phase=="准备启动"?"正在做启动前的防护和额度核对":"尚未开工，等待派发",
        TeamKind.Adjusting=>"按最新要求中断并调整",
        _=>""};
    private Border TeamChip(int n,string title,string phase,bool readOnly)
    {
        var kind=Classify(phase);
        var (dot,text,back)=Palette(kind);
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        row.Children.Add(new Ellipse{Width=7,Height=7,Fill=Tone(dot),Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center});
        row.Children.Add(LabelText(n+"  "+title,12,"#E6EAFA",true));
        var state=LabelText("  "+phase,12,text);
        state.MaxWidth=180;state.TextTrimming=TextTrimming.CharacterEllipsis;
        row.Children.Add(state);
        var reason=Reason(kind,phase);
        return new Border{Child=row,Background=Tone(back),CornerRadius=new CornerRadius(9),Padding=new Thickness(8,2,9,2),Margin=new Thickness(0,0,6,0),
            ToolTip=title+(readOnly?"   ·   只读":"")+"\n"+phase+(reason==""?"":"\n"+reason)};
    }
    private void RefreshTeam()
    {
        if(room==null||closed)return;
        var questions=room.Open();
        var lines=room.Rows();
        // Rows 的格式为 “型号   ·   [只读 · ]阶段   ·   …”，只取前两段
        var parsed=lines.Select(line=>{
            var parts=line.Split("   ·   ");
            var phase=parts.Length>1?parts[1]:"";
            bool ro=phase.StartsWith("只读 · ");
            return (Title:parts[0],Phase:ro?phase["只读 · ".Length..]:phase,ReadOnly:ro);
        }).ToArray();
        var kinds=parsed.Select(p=>Classify(p.Phase)).ToArray();
        int running=kinds.Count(k=>k is TeamKind.Running or TeamKind.Adjusting);
        int prereq=kinds.Count(k=>k==TeamKind.WaitPrereq);
        int answer=kinds.Count(k=>k==TeamKind.WaitAnswer);
        int leader=kinds.Count(k=>k==TeamKind.WaitLeader);
        int starting=kinds.Count(k=>k==TeamKind.Queued);
        int done=kinds.Count(k=>k==TeamKind.Done);
        var counts=new List<string>();
        if(running>0)counts.Add(running>1?$"{running} 人并行":"1 人执行");
        if(starting>0)counts.Add($"{starting} 准备中");
        if(prereq>0)counts.Add($"{prereq} 等前置");
        if(leader>0)counts.Add($"{leader} 等指挥");
        if(answer>0||questions.Length>0)counts.Add($"{Math.Max(answer,questions.Length)} 待答");
        if(done>0)counts.Add($"{done}/{parsed.Length} 完成");
        TeamSummary.Text=string.Join("  ·  ",counts);
        TeamSummary.Visibility=counts.Count==0?Visibility.Collapsed:Visibility.Visible;
        TeamChips.Children.Clear();
        for(int i=0;i<parsed.Length;i++)TeamChips.Children.Add(TeamChip(i+1,parsed[i].Title,parsed[i].Phase,parsed[i].ReadOnly));
        TeamSummary.ToolTip=room.ProgressText();
        if(TeamDetails.Visibility!=Visibility.Visible)return;
        TeamRows.ToolTip=room.Claims();
        TeamRows.Text=room.ProgressText()+
            string.Concat(questions.Select(q=>$"\n#{q.Number}   {q.From+1} → {q.To+1}   {q.Text}"));
        TeamRows.Text=TeamRows.Text.TrimEnd();
    }
}
