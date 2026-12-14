using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AIWorkspace;

public partial class StudioPage
{
    internal sealed class Turn
    {
        internal required Member Member;
        internal required DockPanel Row;
        internal string LastPost="";
        internal required TextBlock Status, Model, RoleLabel, Counts, Summary, Action, Time;
        internal required StackPanel Output, Steps;
        internal required Border ToolGroup;
        internal required Button StopMemberButton;
        internal readonly Stopwatch Clock=new();
        internal readonly StringBuilder Answer=new();
        internal readonly List<string> Notes=new();
        internal readonly StringBuilder Partial=new();
        internal Border? Preview;
        internal bool PreviewDirty,Coordinator,ImageSession;
        internal TeamEndpoint? Channel;
        internal long Tokens,Cached,LastActivity;
        internal int Operations,FailedOperations;
        internal string Error="",Warning="",LastTool="",CompletedReply="";
        internal string NoAnswer()=>Warning!=""?Warning:Member.Key=="agy"&&LastTool!=""?
            "AGY 执行到 "+LastTool+" 后没有返回正文，请展开操作记录查看":
            Member.Title+" 没有返回正文，请展开操作记录查看";
        internal string? Session,ResponseStep;
        internal bool Done,CollectOnly;
        internal StudioRecord? Entry;
    }

    private static TextBox Selectable(string value,bool code=false)
    {
        var box=new TextBox{
            IsReadOnly=true,Text=value,BorderThickness=new Thickness(0),Padding=new Thickness(0),
            VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,
            TextWrapping=TextWrapping.Wrap,FontSize=code?13:14.5,
            Foreground=Tone(code?"#D8DEF4":"#EEF1FF"),Background=Brushes.Transparent,
            FontFamily=new FontFamily(code?"Cascadia Mono, Consolas, Microsoft YaHei UI":"Segoe UI Variable Text, Microsoft YaHei UI"),
            IsUndoEnabled=false,IsTabStop=false,AcceptsReturn=true
        };
        TextBlock.SetLineHeight(box,code?20:24);
        return box;
    }
    private bool scrollingToLatest;
    private void Follow(bool force=false)
    {
        if(closed||restoring||scrollingToLatest||(!force&&Timeline.ScrollableHeight-Timeline.VerticalOffset>=70))return;
        scrollingToLatest=true;
        _=Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
            scrollingToLatest=false;
            if(!closed)Timeline.ScrollToBottom();
        }));
    }

    // 已发出的内容留在原位。只有同一成员隔着他人新消息发言时才分段。
    private void Post(Turn turn,Border bubble,bool preview=false)
    {
        int index=Feed.Children.IndexOf(turn.Row);
        if(!restoring&&index>=0&&index<Feed.Children.Count-1&&turn.Entry is {} record){
            int position=Document.Records.IndexOf(record);
            if(position>=0){
                Feed.Children.RemoveAt(index);
                if(turn.Output.Children.OfType<Border>().Any(b=>b!=turn.Preview)){
                    var earlier=StartRow(turn.Member with{Role=record.Role},"前文",attach:false);
                    earlier.Done=true;
                    earlier.Model.Text=turn.Model.Text;
                    earlier.Time.Text=turn.LastPost.Length>0?turn.LastPost:record.Time;
                    earlier.Entry=new StudioRecord{Key=record.Key,Alias=record.Alias,Role=record.Role};
                    foreach(var view in turn.Output.Children.Cast<UIElement>().Where(v=>v!=turn.Preview).ToArray()){
                        turn.Output.Children.Remove(view);
                        earlier.Output.Children.Add(view);
                    }
                    Feed.Children.Insert(index,earlier.Row);
                    Document.Records.Insert(position,earlier.Entry);
                    LogAnswer(earlier);
                }
                Document.Records.Remove(record);
                record.Text="";
                Document.Records.Add(record);
                Feed.Children.Add(turn.Row);
                Changed();
            }
        }
        turn.Output.Children.Add(bubble);
        if(!preview){
            turn.LastPost=DateTime.Now.ToString("HH:mm:ss");
            LogAnswer(turn);
        }
        Follow(true);
    }
    private static Border Bubble(Member m,string message,bool error=false,string? savedTime=null)
    {
        var inner=new StackPanel();
        inner.Children.Add(Selectable(message));
        var at=LabelText(savedTime??DateTime.Now.ToString("HH:mm:ss"),11,"#7F89AA");
        at.Margin=new Thickness(0,4,0,0);at.HorizontalAlignment=HorizontalAlignment.Right;inner.Children.Add(at);
        // 只保留左侧成员色强调条，四周不再描亮边，降低长文阅读时的视觉噪音
        return new Border{
            CornerRadius=new CornerRadius(4,12,12,4),BorderThickness=new Thickness(3,0,0,0),
            Background=Tone(error?"#F23A2232":m.Key switch{"codex"=>"#F21A2240","claude"=>"#F2231D30",_=>"#F2132631"}),
            BorderBrush=Tone(error?"#FF8395":m.Color),Child=inner,Margin=new Thickness(0,6,0,0),Padding=new Thickness(15,10,14,7)
        };
    }
    // 分工失败卡片：可理解的原因、重试入口和可展开的脱敏详情。
    // 第一个文本框保存原因，LogAnswer 会把它写进记录；详情来自 StudioRecord.ErrorCode / ErrorDetail。
    // 与 1 号的错误码、3 号的统一文案对应：说明“这意味着什么”，原因本身由后端错误文本给出
    private static string FailureExplain(string code)=>code switch{
        "PLAN_JSON"=>"指挥的回复无法解析成分工。",
        "PLAN_SHAPE"=>"指挥的分工缺少必要字段或成员数量不对。",
        "PLAN_JOB_LENGTH"=>"某位成员的分工说明为空或超出长度上限。",
        "PLAN_MODEL"=>"指挥选了本轮候选范围以外的模型。",
        "PLAN_EFFORT"=>"指挥为成员选了该型号不支持的思考档位。",
        "PLAN_SLOT"=>"分工里的成员编号无效或重复。",
        "PLAN_FILES"=>"分工里的文件归属有冲突或路径无效。",
        "PLAN_PERMISSION"=>"分工里的只读或写入标记无效。",
        "PLAN_DEPENDENCY"=>"成员之间的前置依赖无效或形成了循环。",
        "PLAN_RUNTIME"=>"指挥调用中断或运行异常。",
        _=>""}+"为避免派错人、越权或漏掉文件归属，本轮没有派发给任何成员。";
    private Border FailureCard(Member m,string error,StudioRecord record,bool retry)
    {
        string code=record.ErrorCode,detail=record.ErrorDetail??"";
        // 队列来源的消息失败后由后端放回待发送队列第一条，输入框来源的放回输入框
        bool queued=!string.IsNullOrEmpty(record.QueueId);
        var inner=new StackPanel();
        var head=new DockPanel{Margin=new Thickness(0,0,0,4)};
        var icon=new TextBlock{Text="",FontFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=14,
            Foreground=Tone("#FF9C9C"),Margin=new Thickness(0,1,8,0),VerticalAlignment=VerticalAlignment.Top};
        head.Children.Add(icon);
        head.Children.Add(LabelText("分工未完成，没有派发",14,"#FFD3D3",true));
        inner.Children.Add(head);
        var reason=Selectable(error);
        reason.Foreground=Tone("#F1E3E8");reason.FontSize=13.5;
        inner.Children.Add(reason);
        var explain=LabelText(FailureExplain(code)+(queued?"这条消息已放回待发送队列第一条，可以直接重试，也可以在队列里编辑或撤回。":
            "草稿已放回输入框，可以直接重试，或用 @ 单独点名成员。"),12.5,"#B9AFC6");
        explain.TextWrapping=TextWrapping.Wrap;explain.Margin=new Thickness(0,6,0,0);
        inner.Children.Add(explain);
        var actions=new WrapPanel{Margin=new Thickness(0,10,0,0)};
        var details=new Border{Visibility=Visibility.Collapsed,Margin=new Thickness(0,8,0,0),Padding=new Thickness(10,8,10,8),
            CornerRadius=new CornerRadius(8),Background=Tone("#E5090B13"),BorderBrush=Tone("#3A2A3A"),BorderThickness=new Thickness(1)};
        var safe=CollaborationEngine.Safe(detail.Trim());
        var body=Selectable((code==""?"":"错误代码   "+code+"\n")+(safe==""?"没有更多详情":safe),true);
        body.MaxHeight=240;body.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        details.Child=body;
        if(retry){
            var again=new Button{FontSize=12.5,Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,8,0),FontWeight=FontWeights.SemiBold,
                Foreground=Tone("#FFFFFF"),Background=Tone("#3A4596"),BorderBrush=Tone("#5D6BCB"),
                Content="重试分工",ToolTip=queued?"把队列里的这条消息重新交给指挥分工":"用输入框里的草稿重新交给指挥分工"};
            // 卡片在本轮收尾前生成，此时 busy 仍为 true。按钮保持可点，运行中点击由下方判断给出提示，
            // 否则按钮会一直是灰的，只有重开会话才能重试
            System.Windows.Automation.AutomationProperties.SetName(again,"重试分工");
            again.Click+=async (_,_)=>{
                if(busy){Tell("当前还有任务在运行，结束后再重试");return;}
                // 单次入口：重试再失败会产生新的失败卡片，旧卡片不再重复派发
                again.IsEnabled=false;again.Content="已重新交给指挥";
                // 后端会拒绝过期记录、已撤回的队列条目和已改动的草稿，此时只给提示，卡片恢复可点
                int before=Document.Records.Count;
                try{
                    await RetryPlanAsync(record);
                    if(Document.Records.Count==before&&!busy){again.Content="重试分工";again.IsEnabled=!closed;}
                }
                catch(Exception ex){Tell(CollaborationEngine.Safe(ex.Message),true);again.Content="重试分工";again.IsEnabled=!closed;}
            };
            actions.Children.Add(again);
        }
        var toggle=new Button{FontSize=12.5,Padding=new Thickness(10,5,10,5),Content="查看详情  ▸",Foreground=Tone("#C9C2DA"),
            Style=(Style)FindResource("Ghost"),ToolTip="已脱敏的错误代码与指挥原始返回摘要"};
        toggle.Click+=(_,_)=>{
            bool open=details.Visibility!=Visibility.Visible;
            details.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            toggle.Content=open?"收起详情  ▾":"查看详情  ▸";
        };
        actions.Children.Add(toggle);
        inner.Children.Add(actions);
        inner.Children.Add(details);
        return new Border{CornerRadius=new CornerRadius(4,12,12,4),BorderThickness=new Thickness(3,0,0,0),
            Background=Tone("#F2301E2B"),BorderBrush=Tone("#FF8395"),Child=inner,Margin=new Thickness(0,6,0,0),Padding=new Thickness(15,11,14,11)};
    }
    internal void UserRow(string message,BitmapSource[]? thumbs,string team,string? savedTime=null)
    {
        var at=savedTime??DateTime.Now.ToString("HH:mm:ss");
        var summary=savedTime==null?UserLabel(team):team;
        LogMessage(message,thumbs,summary,at);
        ShowUserRow(message,thumbs,summary,at);
    }
    private string UserLabel(string team)=>team+"   ·   "+AccessCaption;
    private (Border Row,TextBlock Meta) ShowUserRow(string message,BitmapSource[]? thumbs,string summary,string at)
    {
        Welcome.Visibility=Visibility.Collapsed;
        var panel=new StackPanel();
        var meta=LabelText(summary+"   ·   "+at,11.5,"#8F99BB");
        meta.TextWrapping=TextWrapping.Wrap;
        meta.Margin=new Thickness(0,0,0,6);
        meta.HorizontalAlignment=HorizontalAlignment.Right;panel.Children.Add(meta);
        if(thumbs is {Length:>0}){
            var strip=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,MaxWidth=Math.Min(815,Math.Max(380,ActualWidth*.65))};
            for(int i=0;i<thumbs.Length;i++){
                var card=new Grid{MaxWidth=166,MaxHeight=94,Margin=new Thickness(6,2,0,7)};
                card.Children.Add(new Image{Source=thumbs[i],Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly});
                if(thumbs.Length>1)card.Children.Add(NumberTag(i+1));
                strip.Children.Add(card);
            }
            panel.Children.Add(strip);
        }
        panel.Children.Add(Selectable(message));
        var row=new Border{
            HorizontalAlignment=HorizontalAlignment.Right,MaxWidth=Math.Min(900,Math.Max(540,ActualWidth*.76)),
            Margin=new Thickness(68,6,0,10),Padding=new Thickness(16,10,16,11),Child=panel,
            Background=Tone("#F02A2F5E"),BorderBrush=Tone("#454F91"),BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(14,14,4,14)};
        Feed.Children.Add(row);
        Follow(true);
        return (row,meta);
    }

    private static void ShowTurnAccess(Turn turn,StudioRequest request)
    {
        // 只更新显示文本和历史记录，成员角色仍用于识别独立回复等请求。
        string role=turn.Member.Role;
        if(!request.Edit&&!role.StartsWith("只读",StringComparison.Ordinal))role="只读 · "+role;
        else if(request.FullAccess)role="完全访问 · "+role;
        turn.RoleLabel.Text=role;
        turn.RoleLabel.ToolTip=role;
        if(turn.Entry!=null)turn.Entry.Role=role;
    }

    internal Turn StartRow(Member member,string initial,bool collect=false,bool attach=true)
    {
        Welcome.Visibility=Visibility.Collapsed;
        var row=new DockPanel{Margin=new Thickness(0,8,0,10)};
        var face=Portrait(member,38,photos.GetValueOrDefault(member.Key));
        face.VerticalAlignment=VerticalAlignment.Top;
        face.Margin=new Thickness(0,0,12,0);row.Children.Add(face);
        var body=new StackPanel();
        var header=new WrapPanel{Margin=new Thickness(0,0,0,1),MinHeight=26};
        var author=LabelText(member.Title+"  CLI",14.5,"#FFFFFF",true);
        author.Cursor=System.Windows.Input.Cursors.Hand;author.ToolTip="在输入框中点名 "+StudioCoordination.Name(member);
        author.MouseLeftButtonUp+=(_,_)=>Prefill(member);
        header.Children.Add(author);
        var model=Badge(StudioModels.Show(member),member.Color,"#E9192039");
        header.Children.Add(model);
        var role=Badge(member.Role,"#D4D9F5","#E9192039");
        var roleText=(TextBlock)role.Child;
        roleText.MaxWidth=190;roleText.TextTrimming=TextTrimming.CharacterEllipsis;
        header.Children.Add(role);
        var status=LabelText(initial,12.5,member.Color,true);status.Margin=new Thickness(10,0,0,0);header.Children.Add(status);
        var time=LabelText(DateTime.Now.ToString("HH:mm:ss"),12,"#8E98B9");
        time.Margin=new Thickness(10,0,0,0);header.Children.Add(time);
        var counts=LabelText("",12,"#8E98B9");counts.Margin=new Thickness(10,0,0,0);header.Children.Add(counts);
        var stop=new Button{Content="停止此成员",FontSize=12,Padding=new Thickness(9,3,9,3),Margin=new Thickness(12,0,0,0),
            Foreground=Tone("#FFAF9F"),BorderBrush=Tone("#8159434B"),Background=Tone("#6E432331"),
            ToolTip="停止这位成员及其排队中的追问，其他成员继续工作",Visibility=Visibility.Collapsed};
        header.Children.Add(stop);
        body.Children.Add(header);
        var stack=new StackPanel();
        var output=new StackPanel();
        var log=new StackPanel{Visibility=Visibility.Collapsed};
        var summaryLine=new DockPanel();
        var action=LabelText("展开   ▸",12,"#9DA9D2");action.Margin=new Thickness(10,0,0,0);
        DockPanel.SetDock(action,Dock.Right);summaryLine.Children.Add(action);
        var summary=LabelText("等待操作记录",13,"#C9D0EA");
        summary.TextTrimming=TextTrimming.CharacterEllipsis;
        summaryLine.Children.Add(summary);
        var toggle=new Button{Content=summaryLine,HorizontalContentAlignment=HorizontalAlignment.Stretch,
            Padding=new Thickness(12,7,12,7),BorderBrush=Brushes.Transparent,Background=Brushes.Transparent};
        toggle.Click+=(_,_)=>{
            bool open=log.Visibility==Visibility.Collapsed;
            log.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            action.Text=open?"收起   ▾":"展开   ▸";
        };
        stack.Children.Add(toggle);stack.Children.Add(log);
        var tools=new Border{Child=stack,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Visibility=Visibility.Collapsed,
            Background=Tone("#F00E1324"),BorderBrush=Tone("#28304C"),Margin=new Thickness(0,6,0,0)};
        body.Children.Add(tools);body.Children.Add(output);row.Children.Add(body);
        if(attach){Feed.Children.Add(row);Follow();}
        return new Turn{Member=member,Row=row,Entry=attach?LogActor(member):null,CollectOnly=collect,Status=status,Model=(TextBlock)model.Child,Counts=counts,Summary=summary,Action=action,Time=time,
            RoleLabel=roleText,Output=output,Steps=log,ToolGroup=tools,StopMemberButton=stop};
    }

    private void RecordStep(Turn turn,string title,string detail,bool operation)
    {
        if(operation){
            turn.Operations++;
            if(turn.Entry!=null){
                if(turn.Entry.Steps.Count>=60)turn.Entry.Steps.RemoveAt(0);
                turn.Entry.Steps.Add(title);
            }
        }
        var caption=title.ReplaceLineEndings(" ");
        var line=detail.Split('\n',2)[0].Trim();
        turn.ToolGroup.Visibility=Visibility.Visible;
        turn.Summary.Text=(turn.Operations>0?$"{turn.Operations} 项操作   ·   ":"")+caption+
            (line.Length>0?"    "+line[..Math.Min(line.Length,160)]:"");
        var entry=new StackPanel{Margin=new Thickness(12,9,12,10)};
        var label=LabelText(title+"   ·   "+DateTime.Now.ToString("HH:mm:ss"),12,turn.Member.Color,true);
        label.TextWrapping=TextWrapping.Wrap;entry.Children.Add(label);
        if(detail.Trim().Length>0){
            var code=Selectable(detail.Trim(),true);code.Margin=new Thickness(0,6,0,0);
            code.MaxHeight=310;code.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            entry.Children.Add(code);
        }
        if(turn.Steps.Children.Count>=60)turn.Steps.Children.RemoveAt(0);
        turn.Steps.Children.Add(new Border{Child=entry,Background=Tone("#E5090B13"),BorderBrush=Tone("#262D47"),BorderThickness=new Thickness(0,1,0,0)});
        if(turn.Steps.Children.Count==60)turn.Summary.ToolTip="保留最近 60 条操作记录";
    }

    private static string ShortCount(long amount)=>amount>=1000000?$"{amount/1000000d:0.##}M":amount>=1000?$"{amount/1000d:0.#}k":amount.ToString();
    private void TotalsText()
    {
        Totals.Text=tokens>0?ShortCount(tokens)+" tok"+(cached>0?$" · 缓存 {Math.Min(100,100d*cached/tokens):0}%":""):"";
        Totals.ToolTip=$"本次对话已报告 {tokens:N0} tokens，缓存命中 {cached:N0} tokens";
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(FitTotals));
    }
    private static string DraftResponse(Turn turn)
    {
        if(turn.Coordinator)return "";
        var tail=turn.Partial.ToString();
        var text=turn.CollectOnly?turn.Answer.ToString()+(tail.Length!=0&&turn.Answer.Length!=0?"\n":"")+tail:tail;
        if(turn.CollectOnly||text.Contains("[[",StringComparison.Ordinal)){
            int first=text.IndexOf("[[",StringComparison.Ordinal);
            if(first>=0){
                var lines=text.ReplaceLineEndings("\n").Split('\n');
                int count=lines.Length;
                while(count>0){
                    var s=lines[count-1].Trim();
                    if(s.Length!=0&&!s.StartsWith("[[ask:",StringComparison.Ordinal)&&!s.StartsWith("[[delegate:",StringComparison.Ordinal)&&
                        !"[[ask:".StartsWith(s,StringComparison.Ordinal)&&!"[[delegate:".StartsWith(s,StringComparison.Ordinal))break;
                    count--;
                }
                text=string.Join('\n',lines.Take(count));
            }
        }
        return CollaborationEngine.Safe(text.Trim());
    }
    private static void ClearPreview(Turn turn)
    {
        if(turn.Preview==null)return;
        turn.Output.Children.Remove(turn.Preview);turn.Preview=null;
    }
    private void PaintProgress(Turn turn)
    {
        if(!turn.PreviewDirty||turn.Done||turn.Coordinator)return;
        turn.PreviewDirty=false;
        var text=DraftResponse(turn);
        if(text.Length==0){ClearPreview(turn);return;}
        if(turn.Preview==null){
            turn.Preview=Bubble(turn.Member,text,false,"正在接收…");
            Post(turn,turn.Preview,true);
        }else if(turn.Preview.Child is StackPanel body&&body.Children[0] is TextBox content)
            content.Text=text;
        Follow();
    }
    private static void ResetResponseStep(Turn turn,string? step)
    {
        if(turn.Member.Key!="agy"||step!=null&&turn.ResponseStep==step)return;
        turn.ResponseStep=step;
        turn.Partial.Clear();
        turn.CompletedReply="";
        turn.PreviewDirty=false;
        ClearPreview(turn);
    }
    internal void OnEvent(Turn turn,StudioEvent ev)
    {
        if(closed||turn.Done)return;
        turn.LastActivity=turn.Clock.ElapsedMilliseconds;
        switch(ev.Type)
        {
            case "pulse":return;
            case "delta":
                ResetResponseStep(turn,ev.Detail);
                if(ev.Text.Length==0){
                    if(turn.Partial.Length==0&&turn.Status.Text!="正在生成")turn.Status.Text="正在生成";
                    return;
                }
                if(turn.Partial.Length<120000&&(!turn.Coordinator||turn.Member.Key=="agy")){
                    turn.Partial.Append(ev.Text,0,Math.Min(120000-turn.Partial.Length,ev.Text.Length));
                    turn.PreviewDirty=!turn.Coordinator;
                    if(turn.Member.Key=="agy"&&turn.Preview==null)PaintProgress(turn);
                }
                if(turn.Status.Text!="回复中")turn.Status.Text="回复中";
                return;
            case "session": turn.Session??=ev.Text;break;
            case "model":
                if(!ev.Text.Equals(turn.Member.Model,StringComparison.OrdinalIgnoreCase))
                    turn.Model.Text=StudioModels.Reported(ev.Text)+" · "+StudioModels.Level(turn.Member.Effort);
                turn.Model.MaxWidth=210;turn.Model.TextTrimming=TextTrimming.CharacterEllipsis;
                turn.Model.ToolTip="客户端报告的模型  "+ev.Text;
                break;
            case "usage":
                long total=ev.Detail=="result"?ev.Tokens:turn.Tokens+ev.Tokens;
                long fromCache=ev.Detail=="result"?ev.Cached:turn.Cached+ev.Cached;
                tokens+=total-turn.Tokens;cached+=fromCache-turn.Cached;turn.Tokens=total;turn.Cached=fromCache;
                turn.Counts.Text=ShortCount(total)+" tok";TotalsText();break;
            case "progress":
                turn.Status.Text=ev.Text;
                if(ev.Detail!=""){
                    turn.ToolGroup.Visibility=Visibility.Visible;
                    turn.Summary.Text="正在执行    "+ev.Detail.ReplaceLineEndings(" ");
                }
                break;
            case "stepFailed":
                turn.FailedOperations++;goto case "step";
            case "step":
                ResetResponseStep(turn,null);
                if(turn.Channel!=null&&room!=null){room.Step(turn.Channel.Slot);RefreshTeam();}
                turn.LastTool=ev.Text;turn.CompletedReply="";
                turn.Status.Text="处理中";RecordStep(turn,ev.Text,ev.Detail,true);break;
            case "toolIssue":
                ResetResponseStep(turn,null);
                turn.Warning=ev.Text;turn.CompletedReply="";
                RecordStep(turn,"操作未完成",ev.Text,false);break;
            case "completedReply":
                ResetResponseStep(turn,ev.Detail);
                if(!string.IsNullOrWhiteSpace(ev.Text))turn.Partial.Clear().Append(ev.Text);
                turn.CompletedReply=CollaborationEngine.Safe(turn.Partial.ToString().Trim());
                turn.PreviewDirty=!turn.Coordinator;
                PaintProgress(turn);
                break;
            case "emptyResult":
                if(turn.CompletedReply!=""&&turn.Answer.Length==0&&turn.Error=="")
                    OnEvent(turn,new("final",turn.CompletedReply));
                break;
            case "log":
                RecordStep(turn,ev.Text,ev.Detail,false);break;
            case "text":
            case "final":
                turn.Partial.Clear();
                if(!turn.CollectOnly)ClearPreview(turn);
                else turn.PreviewDirty=true;
                var answer=ev.Text.Trim();
                if(answer.Length==0 || (ev.Type=="final" && turn.Answer.ToString().TrimEnd().EndsWith(answer,StringComparison.Ordinal)))break;
                turn.Status.Text="回复中";
                if(turn.Answer.Length!=0)turn.Answer.AppendLine();
                turn.Answer.Append(answer);
                if(!turn.CollectOnly){
                    string visible=answer;
                    if(ReadQuestion(answer,turn.Coordinator)!=null)
                        visible=answer.LastIndexOf('\n') is >0?answer[..answer.LastIndexOf('\n')].Trim():"";
                    if(visible.Length>0)Post(turn,Bubble(turn.Member,visible));
                }
                break;
            case "warning":
                turn.Warning=ev.Text;RecordStep(turn,"客户端提示",ev.Text,false);break;
            case "error":
                turn.Error=ev.Text;turn.Status.Text="客户端报错";break;
        }
        Follow();
    }
    internal void Finish(Turn turn,string error="",bool interrupted=false)
    {
        if(turn.Done)return;
        turn.Clock.Stop();turn.Done=true;
        ClearPreview(turn);
        turn.StopMemberButton.Visibility=Visibility.Collapsed;
        if(error.Length>0&&turn.Error=="")turn.Error=error;
        if(!interrupted&&turn.Error==""&&turn.Answer.Length==0)
            turn.Error=turn.NoAnswer();
        bool ok=!interrupted&&turn.Error=="";
        if(turn.Operations>0)
            turn.Summary.Text=(ok&&turn.FailedOperations==0?"已完成 ":"已记录 ")+turn.Operations+" 项操作"+
                (turn.FailedOperations>0?$"   ·   {turn.FailedOperations} 项未完成":"")+(turn.Operations>60?"   ·   显示最近 60 条":"");
        else if(turn.Steps.Children.Count==0)turn.ToolGroup.Visibility=Visibility.Collapsed;
        bool limited=ok&&turn.FailedOperations>0;
        turn.Status.Text=interrupted?(turn.Clock.ElapsedTicks==0?"未执行":"已中断"):limited?"已回复 · 操作受限":ok?"已完成":"未完成";
        turn.Status.Foreground=Tone(interrupted||limited?"#E8C483":ok?"#74EDC0":"#FF9B9A");
        turn.Time.Text=DateTime.Now.ToString("HH:mm:ss")+"   ·   "+turn.Clock.Elapsed.TotalSeconds.ToString("0.0")+"s";
        if(!ok&&(!turn.CollectOnly||turn.Output.Children.Count==0)&&DraftResponse(turn) is {Length:>0} partial)
            Post(turn,Bubble(turn.Member,partial,false,"未完成的回复"));
        if(!ok&&!interrupted){
            // 后端在 Finish 前写入 ErrorCode 时改用失败卡片，其余错误保持原气泡
            if(turn.Entry is {ErrorCode.Length:>0} record)Post(turn,FailureCard(turn.Member,turn.Error,record,true));
            else Post(turn,Bubble(turn.Member,turn.Error,true));
        }
        LogAnswer(turn);Follow();
    }
}
