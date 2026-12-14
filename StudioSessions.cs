using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AIWorkspace;

public partial class StudioPage
{
    private static readonly SemaphoreSlim HelperSlots=new(3,3);
    private const string LanguageRule="所有给用户和团队成员看的内容始终使用简体中文，包含分工、进度、解释、提问、回复与验收结论。中途不得改用英语。保留命令、代码、文件路径、标识符、模型名称、档位和必要的英文报错原文，英文报错后立即给一句中文解释。结构化返回格式中的字段名、枚举值和点名标记不翻译。";
    private static string InChinese(string body)=>LanguageRule+"\n"+body+"\n请遵守上述输出格式，所有自然语言内容用简体中文。";
    private void LockTask(bool value)
    {
        busy=value;
        foreach(var c in new Control[]{Preferences,FolderButton,Mode,Access,AccessChoices,Attach,Mention,Send,Protection,ReviewChoice,LeadChoice,PeerChoice,DelegateChoice})
            c.IsEnabled=!value;
        Chips.IsEnabled=Members.IsEnabled=Attachment.IsEnabled=!value;
        Stop.IsEnabled=value;
        Prompt.IsReadOnly=false;
        Send.IsEnabled=Attach.IsEnabled=Attachment.IsEnabled=true;
        RefreshQueueUI();
        Host.RefreshRows();
        if(value){
            RosterPopup.IsOpen=false;
            if(seatPicker!=null)seatPicker.IsOpen=false;
            if(accessPopup!=null)accessPopup.IsOpen=false;
            if(projectPopup!=null)projectPopup.IsOpen=false;
        }
    }
    private sealed class EventSink(Action<StudioEvent> report) : IProgress<StudioEvent>
    {
        public void Report(StudioEvent value)=>report(value);
    }
    private static bool IsSilentReadOnlyClaude(StudioRequest req,Turn turn,long quietSeconds)=>
        req.Member.Key=="claude"&&!req.Edit&&quietSeconds>=300&&turn.Operations==0&&
        turn.Answer.Length==0&&turn.Partial.Length==0&&turn.Status.Text!="准备调用工具";
    private async Task InvokeStepAsync(Turn turn,StudioRequest req,CancellationToken ct,string? stopAlias=null)
    {
        turn.Coordinator=req.Coordinator||req.Inspection;turn.ImageSession=req.UseAcp;
        turn.Channel=req.Channel;
        turn.Clock.Start();
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token=deadline.Token;
        string started=DateTime.Now.ToString("HH:mm:ss");
        long lastSecond=-1;
        var alias=stopAlias??req.Member.Alias;
        void Interrupt(object sender,RoutedEventArgs e)
        {
            if(StopOne(alias))turn.StopMemberButton.IsEnabled=false;
        }
        if(!req.Coordinator&&!req.Inspection&&memberStops.ContainsKey(alias)){
            turn.StopMemberButton.Visibility=Visibility.Visible;
            turn.StopMemberButton.Click+=Interrupt;
            if(stopAlias!=null)turn.StopMemberButton.Content="停止所属成员";
        }
        var timer=new DispatcherTimer(DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromMilliseconds(100)};
        timer.Tick+=(_,_)=>{
            if(turn.Done||closed||token.IsCancellationRequested||!turn.Clock.IsRunning)return;
            PaintProgress(turn);
            long seconds=turn.Clock.ElapsedMilliseconds/1000;
            if(seconds==lastSecond)return;
            lastSecond=seconds;
            long quiet=(turn.Clock.ElapsedMilliseconds-turn.LastActivity)/1000;
            turn.Time.Text=started+"   ·   "+seconds+"s"+(quiet>=20?$"   ·   {quiet}s 未收到新事件":"");
            if(IsSilentReadOnlyClaude(req,turn,quiet)){
                turn.Error="Claude 已有 5 分钟没有返回事件，已结束本次等待，没有自动重发";
                deadline.Cancel();
            }
        };
        timer.Start();
        var sink=new EventSink(ev=>{
            if(!token.IsCancellationRequested&&!Dispatcher.HasShutdownStarted)
                Dispatcher.Invoke(()=>{
                    if(token.IsCancellationRequested||turn.Done)return;
                    // Claude 的 result 是完整终稿，不能再接到中途的 assistant 分块后面。
                    if(turn.Coordinator&&req.Member.Key=="claude"&&ev.Type=="final"&&!string.IsNullOrWhiteSpace(ev.Text))
                        turn.Answer.Clear();
                    OnEvent(turn,ev);
                },DispatcherPriority.Background);
        });
        try{
            var prompt=InChinese(turn.Member.Role=="独立回复"||req.Inspection||req.Coordinator?req.Text:req.Text+"\n"+AskRule);
            if(turn.Member.Role=="独立回复")req=req with{Member=turn.Member,Edit=false};
            req=WithAccess(req);
            ShowTurnAccess(turn,req);
            if(req.Channel!=null&&room!=null)prompt=room.Guide(req)+"\n"+prompt;
            if(req.CanInvestigate){
                prompt=StudioLocalAccess.Instructions(req)+"\n"+prompt;
                if(req.UseAcp)
                    req=req with{ConfirmAccess=(operation,cancel)=>Dispatcher.InvokeAsync(
                        ()=>ConfirmToolAsync(turn,req,operation,cancel),DispatcherPriority.Normal,cancel).Task.Unwrap()};
            }
#if AIWORKSPACE_DESKTOP
            if(CollaborationEngine.ReadWorkflow(req))
                prompt="共享工作流仅供读取 Markdown 指引，遵循 SYSTEM.md 的按需加载规则。不得读取、显示或外传 .env、令牌或凭据文件。共享工作流不属于待处理项目。\n"+prompt;
#endif
            await AwaitMemberAsync(req.Member.Key,req.Account,
                Task.Run(()=>execute(req with{Text=prompt},sink,token),token));
            if(!token.IsCancellationRequested&&turn.Answer.Length==0&&turn.Error=="")turn.Error=turn.NoAnswer();
        } catch(OperationCanceledException)when(token.IsCancellationRequested){ }
        catch(Exception ex){
            if(!token.IsCancellationRequested&&turn.Error=="")turn.Error=CollaborationEngine.RuntimeProblem(ex.Message)??CollaborationEngine.Safe(ex.Message);
        }finally{
            timer.Stop();
            turn.StopMemberButton.Click-=Interrupt;
            turn.StopMemberButton.Visibility=Visibility.Collapsed;
            ClearPreview(turn);
        }
    }
    private static string HistoryKey(Member m,string account)=>m.Key+"|"+(m.Alias!=""?m.Alias:m.Model)+"|"+account;
    private string PriorFor(Member member,string account)
    {
        string key=HistoryKey(member,account);
        if(histories.TryGetValue(key,out var text))return text;
        foreach(var model in StudioModels.Allowed(member))
            if(histories.TryGetValue(member.Key+"|"+model.Alias+"|"+account,out var recent))
                return StudioCoordination.TrimForContext(recent,6800);
        return "";
    }
    private void Remember(string key,string task,string answer)
    {
        var before=histories.GetValueOrDefault(key)??"";
        var appended=before+"\n用户\n"+task+"\n回复\n"+answer;
        histories[key]=appended.Length<=14000?appended:appended[^14000..];
    }

    private async Task<Assignment[]> PlanAsync(Member leader,PlanSeat[] seats,string task,string[] files,string account,CancellationToken ct,bool canSelect,bool rollCall,bool planOnce)
    {
        bool withImage=files.Length>0;
        Tell("指挥模型正在分工…");
        var view=StartRow(leader with{Role="指挥 · 分工"},"分配中",true);
        var area=Path.Combine(StudioMedia.Home,"Planning");
        Directory.CreateDirectory(area);
        var briefKey=HistoryKey(leader,account);
        var previous=Document.Briefings.GetValueOrDefault(briefKey)??"";
        var req=new StudioRequest(leader,area,account,StudioCoordination.PlanPrompt(seats,task,edit,relay,withImage,canSelect,previous,project!="",rollCall,FullAccess,leader)+"\n"+StudioHandoff.SourceHint(task,WorkFolder(),edit,FullAccess),false,files,true);
        var before=pending;
        await CallAsync(view,req,ct);
        if(ct.IsCancellationRequested){Finish(view,interrupted:true);ct.ThrowIfCancellationRequested();}
        if(view.Error==""&&before!=pending){
            Post(view,Bubble(leader,"收到补充，已暂停原分工，按最新要求重新安排"));
            Finish(view);return [];
        }
        string code="PLAN_RUNTIME",correction="";
        int initialLength=view.Answer.Length;
        async Task<string> CorrectAsync(string reason,string prompt,string operation)
        {
            correction=operation;
            code="PLAN_RUNTIME";
            Tell(reason+"，指挥正在"+operation+"（仅一次）");

            if(!await ConfirmStageAsync(leader,account,ct))
                throw new InvalidOperationException("指挥已停止、账号或额度变化，或防护复核未通过");
            ct.ThrowIfCancellationRequested();
            if(before!=pending)return "";
            // 沿用只读指挥和原图，清除上次流式响应，禁止进入成员提问或执行循环。
            view.Answer.Clear();view.Partial.Clear();view.CompletedReply="";view.ResponseStep=null;
            view.Session=null;view.Tokens=view.Cached=0;view.Warning="";
            view.Status.Text=operation;view.LastActivity=view.Clock.ElapsedMilliseconds;
            using var step=CancellationTokenSource.CreateLinkedTokenSource(ct);
            step.CancelAfter(TimeSpan.FromMinutes(3));
            await InvokeStepAsync(view,req with{Text=prompt},step.Token);
            ct.ThrowIfCancellationRequested();
            if(step.IsCancellationRequested)throw new InvalidOperationException("指挥纠错超时");
            if(view.Error!="")throw new InvalidOperationException("指挥纠错请求未完成");
            return view.Answer.ToString();
        }
        async Task<string> RetryDependencies(string reason,string prompt)
        {
            var response=await CorrectAsync(reason,prompt,"重新安排交接");
            code="PLAN_DEPENDENCY";
            return response;
        }

        if(view.Error==""){
            try{
                var raw=view.Answer.ToString();
                if(canSelect&&!withImage&&!rollCall&&!(edit&&RequestsChanges(task))&&StudioCoordination.DirectAnswer(raw) is {Length:>0} reply){
                    Post(view,Bubble(leader,reply));
                    Finish(view);
                    Document.Briefings[briefKey]=StudioCoordination.TrimForContext(task+"\n"+reply,4400);
                    Remember(briefKey,task,reply);
                    return [];
                }
                var latest=WithClarifications(before?.Draft.Trim()??task);
                bool subset=canSelect&&!withImage&&!rollCall;
                Assignment[] jobs;
                try{
                    jobs=await StudioCoordination.ResolvePlanAsync(seats,raw,subset,latest,RetryDependencies);
                }catch(StudioCoordination.PlanProblem problem)when(problem.Retry&&correction==""){
                    // 仅在没有可用分工时用原始输入重试一次。不得转发损坏的回包或把纠错变成执行请求。
                    var prompt=StudioCoordination.PlanPrompt(seats,latest,edit,relay,withImage,canSelect,previous,project!="",rollCall,FullAccess,leader)
                        +"\n"+StudioHandoff.SourceHint(latest,WorkFolder(),edit,FullAccess)
                        +"\n只读格式纠错。"+problem.Message+"。请按原任务、原候选和权限返回唯一完整的 assignments 对象，不提问、不调用工具、不输出解释。";
                    var corrected=await CorrectAsync(problem.Message,prompt,"修正分工格式");
                    code="PLAN_DEPENDENCY";
                    jobs=StudioCoordination.ReadPlan(seats,corrected,subset);
                }

                ct.ThrowIfCancellationRequested();
                if(before!=pending)throw new InvalidOperationException("已收到新的补充");
                task=latest;
                var flow=rollCall?StudioFlow.Replies:jobs[0].Flow;
                if(!rollCall&&flow==StudioFlow.Replies&&(edit||withImage||StudioCoordination.NeedsReview(task)))flow=StudioFlow.Work;
                if(flow==StudioFlow.Independent&&StudioCoordination.WantsDiscussion(task))flow=StudioFlow.Work;
                jobs=jobs.Select(job=>job with{Flow=flow}).ToArray();
                code="PLAN_FILES";
                jobs=StudioHandoff.Arrange(jobs,task,WorkFolder(),edit,FullAccess,relay);
                Document.Briefings[briefKey]=StudioCoordination.TrimForContext(task+"\n"+StudioCoordination.Responsibilities(jobs),4400);
                var planText=flow==StudioFlow.Replies?
                    "请 "+string.Join("、",jobs.Select(j=>StudioCoordination.Name(j.Member)))+" 各自回复一次，不互问、不另做验收":
                    StudioCoordination.Responsibilities(jobs,true);
                Post(view,Bubble(leader,(correction==""?"":correction+"已完成\n")+planText));
#if AIWORKSPACE_DESKTOP
                var usage=string.Join("    ·    ",seats.Select(s=>s.Requested.Title+"  "+s.Budget.Summary()).Distinct());
                var details=LabelText("分工参考   "+usage,12,"#CED9F6");
                details.TextWrapping=TextWrapping.Wrap;details.Margin=new Thickness(1,6,0,1);
                view.Output.Children.Add(details);
#endif
                Finish(view);
                return jobs;
            }catch(OperationCanceledException)when(ct.IsCancellationRequested){
                Finish(view,interrupted:true);throw;
            }catch(InvalidOperationException ex){
                if(before!=pending&&view.Error==""){
                    view.Answer.Clear().Append("收到补充，已取消原分工，按最新要求重新安排");
                    Post(view,Bubble(leader,view.Answer.ToString()));
                    Finish(view);return [];
                }
                if(ex is StudioCoordination.PlanProblem problem)code=problem.Code;
                view.Error=(correction==""?"":"自动纠错未完成，")+ex.Message;
            }
        }
        if(code=="PLAN_RUNTIME"){
            view.Error=view.Error.Contains("超时")?"指挥请求超时，未派发成员":
                view.Error.Contains("额度")?"指挥额度或账号复核未通过，未派发成员":
                view.Error.Contains("提问")?"已结束本次提问，未派发成员":
                view.Error.Contains("防护")?"防护或账号复核未通过，未派发成员":
                view.Error.Contains("没有返回")?"指挥未返回有效内容，未派发成员":"指挥调用未完成，请检查连接或客户端状态";
        }
        if(view.Entry is {} entry&&before!=null){
            entry.ErrorCode=code;
            entry.ErrorDetail=$"指挥   {StudioCoordination.Name(leader)}\n候选槽位   {seats.Length}\n首次响应   {initialLength} 字符\n"+
                (correction==""?"未自动重试":$"已尝试{correction} 1 次，末次响应 {view.Answer.Length} 字符")+"\n"+view.Error;
            entry.QueueId=before.Source?.Id??"";
            entry.RetryPlanOnly=planOnce;
            entry.RetryFingerprint=RetryFingerprint(WithClarifications(before.Draft),before.Pictures);
        }
        view.Answer.Clear();view.Partial.Clear();
        Finish(view);

        throw new InvalidOperationException(before?.Source==null?"分工未完成，草稿已保留":"分工未完成，原消息已放回队首");
    }

    private sealed record PendingSend(string Draft,int Selection,int Selected,StudioPhoto[] Pictures,BitmapSource[] Previews,
        string At,Border Row,TextBlock? Meta,StudioQueued? Source,StudioRecord? PreviewRecord=null);
    private PendingSend? pending;

    private void PreviewSend(string text,StudioQueued? source)
    {
        var at=DateTime.Now.ToString("HH:mm:ss");
        var pics=source?.Pictures??attachments.ToArray();
        var previews=Previews(pics);
        var view=ShowUserRow(text,previews,"待发送",at);
        pending=new(source?.Text??Prompt.Text,Prompt.SelectionStart,Prompt.SelectionLength,pics,previews,at,view.Row,view.Meta,source);
        if(source==null){
            Document.Draft=pending.Draft;
            Prompt.Clear();ClearImage();
        }else{
            Document.Queue.Remove(source);
            RefreshQueueUI();
        }
        Hint.Text="正在准备本轮消息…";
        Host.RefreshRows();
    }
    private void RecordSend(string label)
    {
        if(pending is not {Meta: { } meta} draft)return;
        var summary=UserLabel(label);
        meta.Text=summary+"   ·   "+draft.At;
        LogMessage(draft.Draft.Trim(),draft.Previews,summary,draft.At);
        var record=Document.Records[^1];
        record.QueueId=draft.Source?.Id??"";
        pending=draft with{Meta=null,PreviewRecord=record};
    }
    private void AcceptSend()
    {
        var draft=pending;
        pending=null;
        Changed();
        if(!Commit()){
            pending=draft;
            throw new InvalidOperationException("未能保存发送状态，本条没有派发，请检查会话存储");
        }
        activePictures=draft?.Pictures;
    }
    private static string MergeDraft(string earlier,string later)=>later.Length==0?earlier:earlier+Environment.NewLine+later;
    private void RestorePending()
    {
        if(pending is not { } draft)return;
        pending=null;
        if(draft.Meta!=null||draft.Source!=null){
            // 这条队列项尚未派发，失败卡照常保留，重试时只记录实际发出的那一条。
            if(draft.PreviewRecord!=null)Document.Records.Remove(draft.PreviewRecord);
            Feed.Children.Remove(draft.Row);
            if(Feed.Children.Count==0)Welcome.Visibility=Visibility.Visible;
        }
        if(draft.Source is {} queued){
            Document.Queue.Insert(0,queued with{Text=WithClarifications(draft.Draft),Pictures=draft.Pictures});
            return;
        }
        Prompt.Text=MergeDraft(WithClarifications(draft.Draft),Prompt.Text);
        Prompt.Select(draft.Selection,draft.Selected);
        attachments.InsertRange(0,draft.Pictures);ShowPictures();
    }

    private async Task SubmitRoundAsync(bool planOnce,StudioQueued? source)
    {
        if(closed)return;
        if(accountSignature!=AccountsSignature()){RefreshActiveProfiles();return;}
        string text=(source?.Text??Prompt.Text).Trim();
        if(text.Length==0 || StudioModels.AtPattern.Replace(text,"").Trim().Length==0)
        {Tell("写一句要做的事再发送吧",true);Prompt.Focus();return;}
        Member[] team;
        try { team=StudioModels.Recipients(text,roster,enabled); }
        catch(Exception ex){Tell(ex.Message,true);return;}
        if(team.Length>6){Tell("一轮最多点名 6 个模型",true);return;}
        var direct=OneTarget(text,team);
        var canSelect=!ExplicitTarget(text);
        if(!planOnce&&!FullAccess&&project==""&&RequestsChanges(text)){
            ProjectNudge.Visibility=Visibility.Visible;Tell("先选择工作目录，或仅本轮规划");return;
        }
        if((edit&&!FullAccess||project!="")&&!ProjectIsValid(project)){
            Tell("原项目目录已不可用，请重新选择",true);return;
        }
        ProjectNudge.Visibility=Visibility.Collapsed;
        string folderForWork;
        try{folderForWork=WorkFolder();}catch(Exception){Tell("无法打开本地对话目录",true);return;}
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        run=cancel;
        var ct=cancel.Token;
        if(!direct&&leadAlias==""){
            run=null;Tell("当前没有已启用的指挥型号，请在外观与分工中启用 GPT-6.3 Astra、Claude-Opus 5.5 或 Gemini-Neon",true);return;
        }
        var leader=direct?team[0]:Named(leadAlias,true);
        var rollCall=!direct&&(source?.Pictures.Length??attachments.Count)==0&&!edit&&StudioCoordination.RollCall(text,
            Document.Records.LastOrDefault(r=>r.Key=="user")?.Text??"");
        var reviewer=!direct&&!rollCall&&reviewAlias!=""?Named(reviewAlias):null;
        LockTask(true);
        try {
            PreviewSend(text,source);
            Tell(StudioPlatform.PreflightLabel);
            await Dispatcher.Yield(DispatcherPriority.Background);
            ct.ThrowIfCancellationRequested();
            if(!await preflight(ct))return;
            ct.ThrowIfCancellationRequested();
            var files=await StorePictures(pending!.Pictures,ct);
            var accounts=roster.ToDictionary(m=>m.Key,m=>CollaborationEngine.Account(m.Key));
            if(string.Join(";",roster.Select(m=>m.Key+":"+accounts[m.Key]))!=accountSignature)
                throw new InvalidOperationException("CLI 账号已切换，请核对当前成员和型号后重试");
            runningRequest=text;
            if(direct){
                var one=team[0];
                var account=accounts[one.Key];
                var previous=BindingFor(one,text,account,true);
                var chosen=ActualMember(one,previous);
                CollaborationEngine.Build(WithAccess(new(chosen,folderForWork,account,"",edit,files)));
                RecordSend("直接点名   ·   "+StudioCoordination.Name(chosen));
                Turn? turn=null;
                runningPlan=[new(chosen,text)];
                AcceptSend();
                if(previous==null)
                    Document.Workers.Add(new(chosen.Alias,chosen.Effort,account,project,edit,null));
                else if(previous.Level!=chosen.Effort)
                    Document.Workers[Document.Workers.IndexOf(previous)]=previous with{Level=chosen.Effort};
                var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                workerSlots[chosen.Alias]=gate;directTails[chosen.Alias]=gate.Task;
                var soloToken=MemberToken(chosen.Alias,ct);
                waitingToStart.Add(chosen.Alias);
                EnableQuestions();
                waitingToStart.Remove(chosen.Alias);
                Tell("单独对话   ·   "+StudioCoordination.Name(chosen));
                try{
                    await AdjustableAsync(chosen,account,soloToken,async (item,token)=>{
                        var images=item.Images(files);
                        turn=StartRow(chosen with{Role=item.Changes.Count>0?"调整后重派":previous==null?"单独对话":"直接追问"},"启动中");
                        await DirectCall(turn,chosen,text+item.Instruction,account,images,item.Changes.Count==0?previous:null,token);
                    });
                }catch(OperationCanceledException)when(soloToken.IsCancellationRequested){}
                finally{
                    bool ok=turn is {Done:true,Error:""}&&!soloToken.IsCancellationRequested&&turn.Status.Text!="已中断";
                    FinishChanges(chosen.Alias,ok);
                    if(!ok)gate.TrySetCanceled();else gate.TrySetResult();
                }
                await DrainFollowups();
                ct.ThrowIfCancellationRequested();
                if(soloToken.IsCancellationRequested){Tell("已停止 "+StudioCoordination.Name(chosen));return;}
                bool success=turn?.Error==""&&failedDirect.Count==0;
                advanceQueue=success;
                Tell(success?"已直接回复，可继续 @ 追问":"未能继续对话，请查看回复",!success);
                return;
            }
            var requested=team;
            var budgets=new Dictionary<string,StudioBudget>();
            {
                var involved=team.Select(m=>m.Key).Append(leader.Key);
                if(reviewer!=null)involved=involved.Append(reviewer.Key);
                budgets=await ReadBudgetAsync(involved,accounts,ct);
            }
            var seats=PlanSeat.Seats(team,budgets,quotaChoice&&team.Length>1);
            team=seats.Select(s=>s.Available[0]).ToArray();
            var excluded=requested.Where(r=>!seats.Any(s=>s.Requested==r)).Select(m=>m.Title).Distinct().ToArray();
            if(budgets.TryGetValue(leader.Key,out var budget)&&budget.Exhausted(leader))
                throw new InvalidOperationException("当前指挥额度已用尽，请更换指挥模型");
            bool skipReview=reviewer!=null&&budgets.TryGetValue(reviewer.Key,out var reviewBudget)&&reviewBudget.Exhausted(reviewer);
            if(skipReview)reviewer=null;
            if(accountSignature!=AccountsSignature())throw new InvalidOperationException("账号已切换，请确认后重新发送");
            foreach(var m in team)CollaborationEngine.Build(WithAccess(new(m,folderForWork,accounts[m.Key],"",edit,files)));
            CollaborationEngine.Build(new(leader,folderForWork,accounts[leader.Key],"",false,files,true));
            if(reviewer!=null)CollaborationEngine.Build(new(reviewer,folderForWork,accounts[reviewer.Key],"",false,files));
            var label="先交给 "+StudioCoordination.Name(leader)+(rollCall?" · 各自回复":relay?" · 接力":" · 分工");
            if(team.Length>1&&quotaChoice)label+=" · 额度优选";
            if(skipReview)label+=" · 验收额度用尽，本轮跳过";
            if(excluded.Length>0)label+=" · 跳过额度已用尽的 "+string.Join("、",excluded);
            RecordSend(label+"   ·   "+string.Join(" / ",team.Select(m=>team.Length==1||m.Pinned||!quotaChoice?StudioCoordination.Name(m):m.Title)));
            briefing=true;
            EnableQuestions();
            Assignment[] jobs;
            var initialPacket=pending;
            do{
                var packet=pending!;
                text=WithClarifications(packet.Draft.Trim());
                if(packet.Pictures.Length>files.Length){
                    var extra=await StorePictures(packet.Pictures[files.Length..],ct);
                    files=[..files,..extra];
                }
                if(packet!=pending)continue;
                if(packet!=initialPacket&&!await VerifyContinuation())throw new InvalidOperationException("防护复核未通过，已保留草稿");
                ct.ThrowIfCancellationRequested();
                if(packet!=pending)continue;
                if(accountSignature!=AccountsSignature())throw new InvalidOperationException("分工期间账号已切换，未再发送消息");
                using var plan=CancellationTokenSource.CreateLinkedTokenSource(ct);
                planning=plan;
                try{jobs=await PlanAsync(leader,seats,text,files,accounts[leader.Key],plan.Token,canSelect,rollCall,planOnce);}
                catch(OperationCanceledException)when(!ct.IsCancellationRequested&&packet!=pending){rollCall=false;continue;}
                finally{planning=null;}
                ct.ThrowIfCancellationRequested();
                if(packet==pending){text=WithClarifications(packet.Draft.Trim());break;}
                rollCall=false;
            }while(true);
            briefing=false;
            if(jobs.Length==0){AcceptSend();advanceQueue=true;Tell("指挥已直接答复，本轮没有额外派发");return;}
            if(accountSignature!=AccountsSignature())throw new InvalidOperationException("分工期间账号已切换，已停止派发并保留草稿");
            budgets=CurrentBudgets(budgets.Keys,accounts);
            if(jobs.FirstOrDefault(j=>budgets[j.Member.Key].Exhausted(j.Member)) is { } unavailable)
                throw new InvalidOperationException(StudioCoordination.Name(unavailable.Member)+" 的最新额度已用尽，未派发，草稿已保留");
            AcceptSend();
            bool replies=jobs[0].Flow==StudioFlow.Replies;
            bool work=jobs[0].Flow==StudioFlow.Work;
            bool peer=work&&discuss&&jobs.Length>1;
            if(replies)reviewer=null;
            bool sequential=relay&&!replies;
            runningPlan=jobs;runningRequest=text;
            BeginTeam(jobs,folderForWork,peer,ct);
            BeginAssignments(jobs,accounts);
            var answers=new string[jobs.Length];
            var ready=new bool[jobs.Length];
            var qa=new string[jobs.Length];
            var answeredBefore=new HashSet<int>();
            int completed=0,failures=0,successes=0,stopped=0;
            var inspections=new List<string>();
            var retried=new HashSet<int>();
            var failedHandoffs=new HashSet<int>();
            var all=Enumerable.Range(0,jobs.Length).ToArray();
            var dependents=jobs.SelectMany(j=>j.After??[]).ToHashSet();
            string LatestTask()=>text+(amendments.Count==0?"":"\n用户后续补充，后来的要求优先\n"+string.Join("\n",amendments));
            string Report(int n)=>StudioCoordination.Name(jobs[n].Member)+"\n"+answers[n];
            string Reports()=>string.Join("\n\n",Enumerable.Range(0,jobs.Length).Select(Report));
            void Count()=>Tell($"本轮已返回 {completed}/{jobs.Length}   ·   "+(replies?"各自回复":sequential?"接力中":"并行中"));
            async Task Work(int n,string handoff)
            {
                var alias=jobs[n].Member.Alias;
                waitingToStart.Remove(alias);
                var gate=workerSlots[alias];
                var memberToken=MemberToken(alias,ct);
                try{
                    var model=jobs[n].Member;
                    await AdjustableAsync(model,accounts[model.Key],memberToken,async (item,token)=>{
                        MarkTeam(n,"执行中");
                        await RunMember(n,handoff,item,token);
                    });
                    MarkTeam(n,ready[n]?"已交付":"未完成",answers[n]);
                    if(memberToken.IsCancellationRequested||!ready[n])gate.TrySetCanceled();
                    else gate.TrySetResult();
                }catch(OperationCanceledException)when(!ct.IsCancellationRequested&&memberToken.IsCancellationRequested){
                    stopped++;completed++;
                    answers[n]="用户已单独停止此成员，不再派发";
                    MarkTeam(n,"已停止",answers[n],true);
                    Count();
                }catch(Exception ex)when(ex is not OperationCanceledException){
                    completed++;failures++;
                    answers[n]=CollaborationEngine.Safe(ex.Message);
                    Finish(StartRow(jobs[n].Member,"未完成"),answers[n]);
                    MarkTeam(n,"未完成",answers[n]);Count();
                }finally{
                    gate.TrySetCanceled();
                    FinishChanges(alias,ready[n]&&!memberToken.IsCancellationRequested);
                }
            }
            async Task RunMember(int n,string handoff,Execution item,CancellationToken memberToken)
            {
                memberToken.ThrowIfCancellationRequested();
                var member=jobs[n].Member;
                bool canWrite=MemberCanEdit(member.Alias);
                var helperModel=StudioCoordination.HelperFor(member,"low");
                bool allowHelper=work&&delegateSmall&&helperModel!=null&&
                    (!budgets.TryGetValue(member.Key,out var ownerBudget)||!ownerBudget.Exhausted(helperModel));
                var images=item.Images(files);
                var actor=replies?member with{Role="独立回复"}:item.Changes.Count==0?member:member with{Role="按新要求执行"};
                var turn=StartRow(actor,"启动中",!work||peer||allowHelper);
                string key=HistoryKey(member,accounts[member.Key]);
                string instruction=text+item.Instruction;
                string task=replies?StudioCoordination.ReplyPrompt(jobs[n],instruction):
                    StudioCoordination.WorkPrompt(jobs,n,instruction,PriorFor(member,accounts[member.Key]),handoff,canWrite,peer,canWrite&&FullAccess)+
                    AssignmentGuide(jobs,n,instruction,folderForWork,canWrite,FullAccess);
                if(item.Changes.Count>0)task+="\n原分工中与用户最新要求冲突的部分已失效，请按最新要求执行。";
                if(!replies&&!FullAccess&&project=="")task+="\n未选主项目，本轮只读。可以根据用户排查要求定位本机文件，不得修改或冒充检查结论。";
                var request=new StudioRequest(member,folderForWork,accounts[member.Key],task,canWrite,images)
                    {Channel=replies?null:room?.Client(member.Alias)};
                await CallAsync(turn,request with {Text=task+(allowHelper?StudioCoordination.DelegationHint:"")},memberToken);
                if(memberToken.IsCancellationRequested){Finish(turn,interrupted:true);memberToken.ThrowIfCancellationRequested();}
                string answer=turn.Answer.ToString();
                if(allowHelper&&turn.Error==""&&StudioCoordination.Delegations(answer,member) is {Tasks.Count:>0} sub)
                {
                    if(sub.Earlier!="")Post(turn,Bubble(member,sub.Earlier));
                    var queue=string.Join("\n",sub.Tasks.Select((item,i)=>$"{i+1}. {StudioModels.Show(item.Helper)}    {item.Job}"));
                    Post(turn,Bubble(member,"分配 "+sub.Tasks.Count+" 项只读任务\n"+queue));
                    Finish(turn);
                    int finishedHelpers=0;
                    async Task<string> CheckPart((Member Helper,string Job) part,int index)
                    {
                        await HelperSlots.WaitAsync(memberToken);
                        try{
                            memberToken.ThrowIfCancellationRequested();
                            var helper=part.Helper with{Role=$"子任务 {index+1}/{sub.Tasks.Count} · "+StudioCoordination.Name(member)};
                            var child=StartRow(helper,"只读核对");
                            await CallAsync(child,new(helper,folderForWork,accounts[member.Key],StudioCoordination.HelperPrompt(part.Job),false,null),memberToken,member.Alias);
                            Finish(child,interrupted:memberToken.IsCancellationRequested);
                            memberToken.ThrowIfCancellationRequested();
                            finishedHelpers++;
                            Tell($"{member.Title}   ·   子任务已返回 {finishedHelpers}/{sub.Tasks.Count}");
                            if(child.Error!=""){failures++;return $"第 {index+1} 项未完成，缺少有效证据";}
                            return $"第 {index+1} 项\n"+StudioCoordination.TrimForContext(child.Answer.ToString(),5800);
                        }finally{HelperSlots.Release();}
                    }
                    var parts=await Task.WhenAll(sub.Tasks.Select(CheckPart));
                    memberToken.ThrowIfCancellationRequested();
                    if(parts.All(x=>x.Contains("项未完成，缺少有效证据"))){
                        completed++;Count();
                        answers[n]=StudioCoordination.TrimForContext(sub.Earlier,4000)+"\n全部子任务未完成，等待确认";
                        return;
                    }
                    var resume=StudioCoordination.HandBack(task,sub.Earlier,string.Join("\n\n",parts),queue);
                    turn=StartRow(member with{Role=$"汇总 {sub.Tasks.Count} 项子任务"},"核实中",true);
                    await CallAsync(turn,request with{Text=resume},memberToken);
                    if(memberToken.IsCancellationRequested){Finish(turn,interrupted:true);memberToken.ThrowIfCancellationRequested();}
                    answer=turn.Answer.ToString();
                }
                if(dependents.Contains(n))await WaitToPublishAsync(turn,memberToken);
                if(turn.CollectOnly&&answer.Length>0){
                    if(!work){
                        answer=StudioCoordination.WithoutRequests(answer);
                        turn.Answer.Clear().Append(answer);
                        if(answer.Length==0&&turn.Error=="")turn.Error="未收到独立答复，本轮没有转发其他请求";
                    }
                    var parsed=StudioCoordination.SplitQuestions(answer,n,peer?jobs.Length:0);
                    if(parsed.Text.Length>0)Post(turn,Bubble(member,parsed.Text));
                    answer=parsed.Text;
                    if(turn.Error=="")foreach(var ask in parsed.Questions){
                        string askText="问 @"+StudioCoordination.Name(jobs[ask.To].Member)+"    "+ask.Question;
                        if(room==null||room.WasAsked(n,ask.To,ask.Question))continue;
                        room.Handle(n,["ask",(ask.To+1).ToString(),ask.Question]);
                        if(!room.WasAsked(n,ask.To,ask.Question))continue;
                        answer+="\n"+askText;
                    }
                }
                Finish(turn);
                if(turn.Error==""){
                    Bind(turn,accounts[member.Key]);ready[n]=true;successes++;
                    Remember(key,instruction+string.Concat(turn.Notes.Select(n=>"\n"+n)),answer);
                    answers[n]=StudioCoordination.TrimForContext(answer,8500);
                }else{
                    failures++;
                    answers[n]="未完成，缺少该成员的有效结果";
                }
                completed++;Count();
            }
            bool Eligible(int i)=>ready[i]&&!WasStopped(jobs[i].Member.Alias)&&!failedDirect.Contains(jobs[i].Member.Alias);
            async Task ResolvePeersAsync()
            {
                if(!peer||room==null)return;
                var pendingByMember=room.Open().Where(q=>Eligible(q.To)&&Eligible(q.From)&&!answeredBefore.Contains(q.To))
                    .GroupBy(q=>q.To).Select(list=>(n:list.Key,batch:list.ToArray())).ToArray();
                if(pendingByMember.Length==0)return;
                Tell("交接前，成员正在答复彼此的问题…");
                await WaitForWorkers(pendingByMember.Select(g=>jobs[g.n].Member.Alias),ct);
                await Task.WhenAll(pendingByMember.Select(async group=>{
                    var (n,batch)=group;
                    var m=jobs[n].Member;
                    if(!Eligible(n)||!answeredBefore.Add(n))return;
                    var questions=batch.Select(q=>new ReviewQuestion(q.From,n,q.Text)).ToList();
                    string targets=string.Join("、",questions.Select(q=>StudioCoordination.Name(jobs[q.From].Member)).Distinct());
                    var turn=StartRow(m with{Role="答复 "+targets},"答疑中");
                    var prompt=StudioCoordination.PeerPrompt(jobs,n,questions,LatestTask(),answers[n]);
                    // 答疑是独立请求，只随附本轮原图和已共享的补图，不转发私下点名的附件。
                    var peerImages=ReviewImages(turn);
                    MarkTeam(n,"答疑中");
                    using var response=CancellationTokenSource.CreateLinkedTokenSource(MemberToken(m.Alias,ct));
                    answering[m.Alias]=response;
                    var memberToken=response.Token;
                    var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    directTails[m.Alias]=gate.Task;
                    busyResponders.Add(m.Alias);
                    try{
                        if(!await ConfirmStageAsync(m,accounts[m.Key],ct))turn.Error="账号、额度或防护状态变化，未追加答疑";
                        else await CallAsync(turn,new(m,folderForWork,accounts[m.Key],prompt,false,peerImages),memberToken);
                    }finally{
                        answering.Remove(m.Alias);busyResponders.Remove(m.Alias);gate.TrySetResult();
                        if(WasStopped(m.Alias))room?.Release(m.Alias);
                    }
                    Finish(turn,interrupted:memberToken.IsCancellationRequested);
                    if(memberToken.IsCancellationRequested){if(WasStopped(m.Alias))stopped++;return;}
                    if(turn.Error!=""){MarkTeam(n,"答疑未完成");failures++;return;}
                    var content=StudioCoordination.TrimForContext(turn.Answer.ToString(),4500);
                    qa[n]=StudioCoordination.Name(m)+" 答复 "+targets+"\n"+content;
                    foreach(var q in batch)room.ReceiveAnswer(q.Number,content);
                    MarkTeam(n,"已答复");
                    Remember(HistoryKey(m,accounts[m.Key]),string.Join("\n",questions.Select(x=>x.Question)),content);
                    foreach(int from in questions.Select(q=>q.From).Distinct()){
                        var asker=jobs[from].Member;
                        Remember(HistoryKey(asker,accounts[asker.Key]),"同事已回答你的问题",qa[n]);
                    }
                }));
                ct.ThrowIfCancellationRequested();
                await WaitForWorkers(pendingByMember.Select(g=>jobs[g.n].Member.Alias),ct);
            }
            async Task<string> Packet(int[] sources,bool withEvidence=true)
            {
                if(sources.Length==0)return "";
                string info=string.Join("\n\n",sources.Select(i=>$"{i+1} 号   "+Report(i)));
                if(amendmentReports.Count>0)info+="\n已处理的用户补充\n"+string.Join("\n",amendmentReports);
                if(room!=null){
                    info+="\n本轮原件负责人与进度\n"+room.Claims()+"\n讨论\n"+room.Thread();
                    if(edit&&withEvidence)info+="\n原件变化，不能只凭文件变化判定完成\n"+await room.EvidenceAsync(sources,ct);
                }
                if(inspections.Count!=0)info+="\n已完成的交接核查\n"+string.Join("\n",inspections);
                return StudioCoordination.TrimForContext(info,26000);
            }
            void Hold(int n,string reason,bool skipped)
            {
                if(!failedHandoffs.Add(n))return;
                ready[n]=false;failures++;
                var member=jobs[n].Member;
                if(skipped){
                    completed++;
                    waitingToStart.Remove(member.Alias);
                    room?.Release(member.Alias);FinishChanges(member.Alias,false);
                    workerSlots[member.Alias].TrySetCanceled();
                    var row=StartRow(member with{Role="等待交接"},"未执行",true);
                    Finish(row,reason);
                }
                answers[n]=(skipped?"":answers[n]+"\n")+reason;
                MarkTeam(n,skipped?"未派发":"交接受阻",answers[n],true);
            }
            string[] ReviewImages(Turn? peerTurn=null){
                var allImages=files.Concat(sharedPhotos).ToArray();
                if(allImages.Length<=StudioMedia.MaxImages&&allImages.Sum(p=>new FileInfo(p).Length)<=StudioMedia.TotalImageLimit)return allImages;
                if(peerTurn!=null)Post(peerTurn,Bubble(peerTurn.Member,"图片合计超过单次上限，本次答疑未附补图"));
                return files;
            }
            async Task Checkpoint(int[] targets,string phase)
            {
                if(!edit||!work||room==null||targets.Length==0)return;
                var before=all.Where(i=>Eligible(i)&&targets.Any(t=>StudioHandoff.DependsOn(jobs,t,i))).ToArray();
                var names=before.Select(i=>jobs[i].Member.Alias).ToArray();
                await WaitForWorkers(names,ct);
                targets=targets.Where(i=>Eligible(i)&&!jobs[i].CheckOnly).ToArray();
                if(targets.Length==0)return;
                // 用户插话会使正在生成的检查结论失效。只按已完成的最新要求派发返工。
                int pass=0;
                while(pass<2){
                    ct.ThrowIfCancellationRequested();
                    await WaitForWorkers(names,ct);
                    if(targets.Any(i=>!Eligible(i))){
                        foreach(int i in targets)Hold(i,"交接所需的工作已停止或未完成",false);
                        return;
                    }
                    foreach(int i in targets)MarkTeam(i,"指挥检查中");
                    int version=Version(before);
                    var allowed=pass==0?(phase=="联调核对"?before:targets).Where(i=>Eligible(i)&&!jobs[i].CheckOnly&&!retried.Contains(i)).ToArray():[];
                    string packet=await Packet(before,false);
                    if(version!=Version(before))continue;
                    string step=pass==0?phase:"返工复核";
                    using var check=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    inspecting.Add(check,names);
                    StudioInspection verdict;
                    try{
                        verdict=await InspectAsync(leader,folderForWork,accounts[leader.Key],LatestTask(),jobs,targets,allowed,packet,ReviewImages(),step,()=>version==Version(before),check.Token);
                    }catch(OperationCanceledException)when(!ct.IsCancellationRequested&&version!=Version(before)){continue;}
                    finally{inspecting.Remove(check);}
                    await WaitForWorkers(names,ct);
                    ct.ThrowIfCancellationRequested();
                    if(version!=Version(before))continue;
                    if(targets.Any(i=>!Eligible(i)))verdict=new("检查期间成员停止或有追问未完成，暂缓交接",new(),true);
                    inspections.Add(step+"   "+verdict.Summary);
                    if(verdict.Blocked){
                        foreach(int i in targets)Hold(i,verdict.Summary,false);
                        return;
                    }
                    if(verdict.Fixes.Count==0){
                        foreach(int i in targets)MarkTeam(i,"交接通过");
                        return;
                    }
                    pass++;
                    targets=targets.Concat(verdict.Fixes.Keys).Distinct().ToArray();
                    foreach(var (i,reason) in verdict.Fixes){
                        retried.Add(i);
                        inspections.Add($"{i+1} 号原成员返工一次   "+reason);
                    }
                    var repairs=await Task.WhenAll(verdict.Fixes.Select(async pair=>{
                        int i=pair.Key;
                        string? response=await CorrectOriginalAsync(jobs,i,pair.Value,LatestTask(),folderForWork,accounts[jobs[i].Member.Key],answers[i],packet,ReviewImages(),ct);
                        return (i,response);
                    }));
                    foreach(var (i,response) in repairs){
                        if(response==null)Hold(i,"原成员返工未完成，依赖任务暂停",false);
                        else answers[i]+="\n指挥退回后的修正结果，以此为准\n"+response;
                    }
                    await WaitForWorkers(names,ct);
                    if(repairs.Any(x=>x.response==null)){
                        foreach(int i in targets.Where(i=>!failedHandoffs.Contains(i)))Hold(i,"关联原件的返工未完成，联调仍待确认",false);
                        return;
                    }
                }
            }
            Count();
            async Task Dispatch(int n)
            {
                var upstream=jobs[n].After??[];
                var names=upstream.Select(i=>jobs[i].Member.Alias).ToArray();
                if(room!=null){
                    if(upstream.Length>0)MarkTeam(n,"前置已返回，复核交接");
                    if(jobs[n].Files is {Length:>0})MarkTeam(n,"核对负责的原件");
                    await room.PrimeAsync(n,ct);
                }
                string packet="";
                while(upstream.Length>0){
                    int version=Version(upstream);
                    await WaitForWorkers(names,ct);
                    if(upstream.Any(i=>!Eligible(i))){
                        Hold(n,"前置任务未完成或未通过交接检查，未启动此项",true);return;
                    }
                    if(!await VerifyContinuation()||accountSignature!=AccountsSignature()){
                        ct.ThrowIfCancellationRequested();
                        Hold(n,"交接前防护或账号复核未通过，未继续派发",true);return;
                    }
                    packet=await Packet(sequential?all.Where(Eligible).ToArray():upstream);
                    // 防护复核和原件取证期间也可收到点名消息。放行前等决定落定，再核对交付版本。
                    await WaitForWorkers(names,ct);
                    if(version==Version(upstream)&&upstream.All(Eligible))break;
                }
                ct.ThrowIfCancellationRequested();
                await Work(n,packet);
                ct.ThrowIfCancellationRequested();
                if(edit&&work&&room!=null&&dependents.Contains(n)&&Eligible(n)&&!jobs[n].CheckOnly)
                    await Checkpoint([n],"交接检查");
            }
            await StudioDispatch.RunAsync(jobs,Dispatch,ct);
            await DrainFollowups();
            await ResolvePeersAsync();
            if(edit&&work&&room!=null){
                var leaves=all.Where(i=>!dependents.Contains(i)&&Eligible(i)&&!jobs[i].CheckOnly).ToArray();
                if(leaves.Any(i=>jobs[i].After is {Length:>0}||jobs[i].Stage=="localization")||room.HasFiles(leaves))
                    await Checkpoint(leaves,"联调核对");
            }
            await DrainFollowups();
            ct.ThrowIfCancellationRequested();

            if(replies){
                var missing=jobs.Where((_,i)=>!ready[i]).Select(j=>StudioCoordination.Name(j.Member)).ToArray();
                var outcome=$"已回复 {successes}/{jobs.Length}"+(missing.Length==0?"":"   ·   未回复 "+string.Join("、",missing));
                advanceQueue=missing.Length==0&&failedDirect.Count==0;
                Tell(outcome,missing.Length!=0);
                return;
            }
            var usefulWork=successes>0;
            while(reviewer!=null&&usefulWork&&!WasStopped(reviewer.Alias)){
                int version=amendments.Count;
                if(budgets[reviewer.Key].Exhausted(reviewer)){
                    Tell("成员已返回，验收模型额度刚用尽，本轮未验收",true);return;
                }
                if(!await ConfirmStageAsync(reviewer,accounts[reviewer.Key],ct)){
                    Tell("账号、额度或防护状态变化，本次未启动最终验收",true);return;
                }
                await DrainFollowups();
                if(version!=amendments.Count)continue;
                Tell("最终验收中…");
                var turn=StartRow(reviewer with{Role="只读 · 最终验收"},"核对中");
                var reports=Reports()+"\n"+string.Join("\n",qa.Where(t=>!string.IsNullOrWhiteSpace(t)));
                if(amendmentReports.Count>0)reports+="\n补充处理记录\n"+string.Join("\n",amendmentReports);
                var reviewFiles=files.Concat(sharedPhotos).ToArray();
                if(reviewFiles.Length>StudioMedia.MaxImages||reviewFiles.Sum(p=>new FileInfo(p).Length)>StudioMedia.TotalImageLimit){
                    reviewFiles=files;
                    reports+="\n本轮补充的图片合计超出单次限制，验收只附原始图片，补图以成员工作记录为准。";
                    Post(turn,Bubble(reviewer,"图片合计超过单次上限，补图部分将根据成员的处理记录核对"));
                }
                if(room!=null&&!edit&&room.Chat)reports+="\n成员讨论\n"+room.Thread();
                if(room!=null&&edit)reports+="\n本轮协作及文件核对\n"+room.Claims()+"\n"+room.Thread()+
                    "\n登记后原件变化，不直接证明作者和正确性\n"+await room.EvidenceAsync(null,ct);
                if(inspections.Count>0)reports+="\n指挥检查和返工记录\n"+string.Join("\n",inspections);
                if(failedHandoffs.Count>0)reports+="\n交接受阻，以下成员未通过或没有开工，不可宣称全部完成\n"+string.Join("、",failedHandoffs.Select(n=>StudioCoordination.Name(jobs[n].Member)));
                var prompt=StudioCoordination.ReviewPrompt(LatestTask(),reports,edit,project!=""||FullAccess);
                await DrainFollowups();
                if(version!=amendments.Count){Finish(turn,interrupted:true);continue;}
                using var review=CancellationTokenSource.CreateLinkedTokenSource(MemberToken(reviewer.Alias,ct));
                reviewing=review;
                var reviewToken=review.Token;
                var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                directTails[reviewer.Alias]=gate.Task;
                busyResponders.Add(reviewer.Alias);
                try{await CallAsync(turn,new(turn.Member,folderForWork,accounts[reviewer.Key],prompt,false,reviewFiles),reviewToken);}
                finally{
                    reviewing=null;busyResponders.Remove(reviewer.Alias);gate.TrySetResult();
                    if(WasStopped(reviewer.Alias))room?.Release(reviewer.Alias);
                }
                if(version!=amendments.Count&&!reviewToken.IsCancellationRequested)
                    Post(turn,Bubble(reviewer,"这次验收未包含刚才的补充，等成员处理后再核对"));
                Finish(turn,interrupted:reviewToken.IsCancellationRequested);
                await DrainFollowups();
                if(version!=amendments.Count&&!ct.IsCancellationRequested)continue;
                if(reviewToken.IsCancellationRequested){stopped++;break;}
                if(turn.Error!=""){failures++;break;}
                if(version==amendments.Count)break;
            }
            if(usefulWork)Document.Briefings[HistoryKey(leader,accounts[leader.Key])]=StudioCoordination.TrimForContext(LatestTask()+"\n"+StudioCoordination.Responsibilities(jobs),4000);
            ct.ThrowIfCancellationRequested();
            failures+=failedDirect.Count(a=>!WasStopped(a));
            advanceQueue=failures==0&&stopped==0;
            Tell(failures>0?$"本轮有 {failures} 项未完成，请查看对应回复":
                stopped>0?$"本轮结束   ·   已单独停止 {stopped} 项":"本轮结束   ·   Enter 继续",failures>0);
        }catch(OperationCanceledException){Tell("已中断，已完成的文件改动不会回滚");}
        catch(Exception ex){Tell(CollaborationEngine.Safe(ex.Message),true);}
        finally{
            await CompleteQuestions();
            if(ct.IsCancellationRequested||pending!=null||immediate.Count!=0)advanceQueue=false;
            immediate.Clear();activePictures=null;
            run=null;
            RestorePending();
            briefReplies.Clear();
            LockTask(false);
            RefreshUsage();
            if(Host.IsCurrent(this))Prompt.Focus();
            Changed();Commit();Host.RefreshRows();
            CleanPictures();
        }
    }
}
