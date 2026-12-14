using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace AIWorkspace;

internal sealed record StudioBinding(string Alias,string Level,string Account,string Folder,bool Edit,string? Session,bool ImageSession=false,bool FullAccess=false);

public partial class StudioPage
{
    private readonly Dictionary<string,TaskCompletionSource> workerSlots=new();
    private readonly Dictionary<string,Task> directTails=new();
    private readonly List<Task> directRuns=new();
    private readonly HashSet<string> failedDirect=new();
    private bool acceptingQuestions,briefing;
    private readonly List<string> amendments=new(),amendmentReports=new(),briefReplies=new();
    private readonly List<string> sharedPhotos=new();
    private string WithClarifications(string prompt)=>briefReplies.Count==0?prompt:prompt+"\n"+string.Join("\n",briefReplies);
    private readonly Dictionary<string,CancellationTokenSource> memberStops=new();
    private readonly HashSet<string> busyResponders=new();
    private CancellationToken MemberToken(string alias,CancellationToken parent)
    {
        if(!memberStops.TryGetValue(alias,out var source))
            memberStops[alias]=source=CancellationTokenSource.CreateLinkedTokenSource(parent);
        return source.Token;
    }
    private bool WasStopped(string alias)=>memberStops.TryGetValue(alias,out var s)&&s.IsCancellationRequested;
    private bool StopOne(string alias)
    {
        if(!memberStops.TryGetValue(alias,out var source)||source.IsCancellationRequested)return false;
        room?.Revoke(alias);
        source.Cancel();
        if(!executing.ContainsKey(alias)&&!busyResponders.Contains(alias))room?.Release(alias);
        if(room?.Client(alias) is { } target)MarkTeam(target.Slot,"已停止",stop:true);
        if(workerSlots.TryGetValue(alias,out var gate))gate.TrySetCanceled();
        Tell("已请求停止 "+StudioModels.Pretty(alias)+" 和它的排队追问");
        return true;
    }
    private static bool IsStopRequest(string user)
    {
        var match=StudioModels.AtPattern.Match(user);
        if(!match.Success||match.Index!=0)return false;
        string body=user[match.Length..].TrimStart(' ', '　','，',',','：',':','\t');
        return Regex.IsMatch(body,@"^(?:(?:请|麻烦|你|先|现在|马上|立刻|赶紧)*(?:停下来|停一下|停止当前任务|停止本轮任务|停下|停止|中断当前任务|取消当前任务|停止工作|停一停|停|/stop|stop)(?:吧|啦|呀|哦|了)?)[（()\s）~～！!。.…，,]*$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    }
    private string WorkFolder()
    {
        if(project!="")return project;
        var path=Path.Combine(StudioMedia.Home,"Discussions",Document.Id);
        Directory.CreateDirectory(path);
        return path;
    }
    private static bool ExplicitTarget(string text) =>
        StudioModels.AtPattern.Matches(text).Cast<Match>().Any(m=>Regex.IsMatch(m.Groups["name"].Value,@"^(gpt|codex|ag$|agy|antigravity|claude|opus|gemini|all$)",RegexOptions.IgnoreCase));
    private static bool FamilyName(string text) =>
        StudioModels.AtPattern.Matches(text).Cast<Match>().Any(m=>Regex.IsMatch(m.Groups["name"].Value,@"^(gpt|codex|ag|agy|antigravity|claude|opus|gemini)$",RegexOptions.IgnoreCase));
    private static bool OneTarget(string text,Member[] members) =>
        members.Length==1&&ExplicitTarget(text)&&!Regex.IsMatch(text,@"(?i)@all\b");

    private StudioBinding? BindingFor(Member member,string text,string account,bool strict=false)
    {
        var models=StudioModels.Allowed(member).ToArray();
        var eligible=Document.Workers.Where(w=>w.Account==account&&w.Folder==project&&models.Any(m=>m.Alias==w.Alias)
            &&(!acceptingQuestions||workerSlots.ContainsKey(w.Alias))).ToArray();
        if(FamilyName(text)&&eligible.Length==1)return eligible[0];
        if(FamilyName(text)&&eligible.Length>1&&strict)
            throw new InvalidOperationException("同一个工具本轮有多位成员，请点名具体型号");
        return eligible.FirstOrDefault(w=>w.Alias==member.Alias);
    }
    private Member ActualMember(Member member,StudioBinding? link)
    {
        if(link==null||member.FixedLevel)return member;
        var choice=StudioModels.Allowed(member).FirstOrDefault(m=>m.Alias==link.Alias);
        return choice!=null && choice.Levels.Contains(link.Level)?choice.Apply(member,link.Level):member;
    }

    private void Bind(Turn turn,string account)
    {
        if(turn.Error!=""||turn.Answer.Length==0)return;
        var m=turn.Member;
        bool canWrite=MemberCanEdit(m.Alias);
        var link=new StudioBinding(m.Alias,m.Effort,account,project,canWrite,turn.Session,turn.ImageSession,canWrite&&FullAccess);
        int at=Document.Workers.FindIndex(w=>w.Alias==m.Alias);
        if(at<0)Document.Workers.Add(link);else Document.Workers[at]=link;
        Changed();
    }
    private void BeginAssignments(Assignment[] jobs,Dictionary<string,string> accounts)
    {
        Document.Workers=jobs.Select(job=>new StudioBinding(job.Member.Alias,job.Member.Effort,
            accounts[job.Member.Key],project,MemberCanEdit(job.Member.Alias),null)).ToList();
        workerSlots.Clear();directTails.Clear();
        foreach(var job in jobs){
            var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            workerSlots[job.Member.Alias]=gate;
            MemberToken(job.Member.Alias,run!.Token);
            directTails[job.Member.Alias]=gate.Task;
        }
        EnableQuestions();
    }
    private void EnableQuestions()
    {
        acceptingQuestions=true;
        Prompt.IsReadOnly=false;Send.IsEnabled=Attach.IsEnabled=Attachment.IsEnabled=true;Mention.IsEnabled=!briefing;
        Hint.Text="发送后排队，点「直接发送」立即交给指挥…";
        Send.ToolTip="Enter 加入队列 · Shift + Enter 换行\n点排队消息的「直接发送」立即交给指挥";
        DeliverImmediate();
        RefreshQueueUI();
        if(Host.IsCurrent(this))Prompt.Focus();
    }
    private void EndQuestions()
    {
        ResetRouting();CloseTeam();
        foreach(var source in memberStops.Values)source.Dispose();
        memberStops.Clear();busyResponders.Clear();
        acceptingQuestions=briefing=false;sharedPhotos.Clear();amendments.Clear();amendmentReports.Clear();workerSlots.Clear();directTails.Clear();directRuns.Clear();failedDirect.Clear();
        Hint.Text="输入消息先交给指挥，或用 @ 直接找模型聊…";
        Send.ToolTip=SendKeys;
    }
    private async Task CompleteQuestions()
    {
        foreach(var gate in workerSlots.Values)gate.TrySetCanceled();
        await DrainFollowups();
        EndQuestions();
    }
    private async Task DrainFollowups()
    {
        int seen=0;
        while(directRuns.Count>seen){
            var slice=directRuns.Skip(seen).ToArray();seen+=slice.Length;
            try{await Task.WhenAll(slice);}catch(OperationCanceledException){ }
        }
    }
    private void QueueDirect(StudioQueued? queued)
    {
        if(!acceptingQuestions||run==null||run.IsCancellationRequested)return;
        var user=queued?.Text??Prompt.Text.Trim();
        try{
            if(StudioModels.AtPattern.Replace(user,"").Trim().Length==0){Tell("写下想补充的内容再发送吧");return;}
            if(accountSignature!=AccountsSignature()){Tell("账号已切换，本条未发送",true);return;}
            var pics=queued?.Pictures??attachments.ToArray();
            var chosen=StudioModels.Recipients(user,roster,roster.Select(m=>m.Key));
            bool directed=ExplicitTarget(user)&&!Regex.IsMatch(user,@"(?i)@all\b");
            if(briefing){
                if(directed||IsStopRequest(user)){
                    Tell("尚未分工，请直接补充给指挥。分工后可 @ 指定成员");return;
                }
                if(pending==null)return;
                StudioPhoto[] combined=[..pending.Pictures,..pics];
                StudioMedia.ValidatePictures(combined.Length,combined.Sum(p=>(long)p.Png.Length));
                UserRow(user,Previews(pics),"分工前补充   ·   交给指挥");
                pending=pending with{Draft=pending.Draft+"\n用户补充，后来的要求优先\n"+user,Pictures=combined};
                Document.Queue.Remove(queued!);
                if(!SaveQueue()){
                    run.Cancel();Tell("保存补充失败，分工已暂停，原消息和补充已保留",true);return;
                }
                planning?.Cancel();
                Tell("已交给指挥，正在按新要求分工");return;
            }
            var targets=new List<(Member Model,StudioBinding Link)>();
            if(directed){
                foreach(var person in chosen){
                    var link=BindingFor(person,user,CollaborationEngine.Account(person.Key),true);
                    if(link==null){Tell("本轮没有这位成员。用 @ 菜单选一位正在工作的模型",true);return;}
                    if(person.FixedLevel&&(link.Level!=person.Effort||person.Alias!=link.Alias)){Tell("工作中沿用当前档位，请直接点名型号",true);return;}
                    if(targets.All(t=>t.Link.Alias!=link.Alias))targets.Add((ActualMember(person,link),link));
                }
            }else{
                foreach(var link in Document.Workers.Where(w=>workerSlots.ContainsKey(w.Alias)&&!WasStopped(w.Alias)&&w.Folder==project)){
                    var person=roster.FirstOrDefault(m=>StudioModels.Allowed(m).Any(s=>s.Alias==link.Alias));
                    if(person==null||CollaborationEngine.Account(person.Key)!=link.Account)
                        throw new InvalidOperationException("账号或型号不再匹配，本条未发送");
                    targets.Add((ActualMember(person with {FixedLevel=false},link),link));
                }
            }
            if(targets.Count==0){Tell("本轮已没有可以接收补充的成员，消息已保留");return;}
            if(IsStopRequest(user)){
                if(targets.Count!=1||!directed||pics.Length!=0){Tell("单独停止请用 @ 成员名 加「停一下」，不附图");return;}
                var (person,link)=targets.Single();
                if(WasStopped(link.Alias))Tell("这位成员已经停止");
                else if(directTails[link.Alias].IsCompleted&&!busyResponders.Contains(link.Alias))Tell("这位成员已结束，没有需要停止的任务");
                else if(StopOne(link.Alias))UserRow(user,null,"本机停止指令   ·   "+StudioCoordination.Name(person));
                Prompt.Clear();return;
            }
            if(targets.Any(t=>WasStopped(t.Link.Alias))){Tell("这位成员已停止，本轮结束后可以重新点名",true);return;}
            targets.RemoveAll(t=>failedDirect.Contains(t.Link.Alias)||workerSlots[t.Link.Alias].Task.IsCanceled);
            if(queued!=null)Route(queued,directed,targets.Select(t=>t.Link.Alias).ToArray());
        }catch(Exception error){Tell(error.Message,true);}
    }
    private async Task FollowWorkerAsync(Task before,Member target,Interjection msg,string account,CancellationToken ct)
    {
        string alias=target.Alias;
        bool success=false;
        Turn? turn=null;
        try{
            await before.WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            if(failedDirect.Contains(alias))throw new InvalidOperationException("上一条追问未成功，已暂停这个成员的队列");
            if(!await ConfirmStageAsync(target,account,ct))throw new InvalidOperationException("防护、额度或账号复核未通过，补充未发出");
            ct.ThrowIfCancellationRequested();
            var binding=Document.Workers.FirstOrDefault(w=>w.Alias==alias&&w.Account==account&&w.Folder==project&&w.Edit==MemberCanEdit(alias));
            if(binding==null||!workerSlots.ContainsKey(alias))throw new InvalidOperationException("成员或项目已改变，追问未发送");
            SetDelivery(msg,alias,"执行中");
            await AdjustableAsync(target,account,ct,async (item,token)=>{
                var files=item.Images(msg.Files);
                turn=StartRow(target with{Role=item.Changes.Count>0?"调整后重派":msg.Directed?"直接追问":"本轮补充"},"正在续聊");
                var prompt=msg.Instruction+item.Instruction;
                await DirectCall(turn,target,prompt,account,files,item.Changes.Count==0?binding:null,token,!msg.Directed);
            });
            success=turn?.Error==""&&!ct.IsCancellationRequested;
            if(!msg.Directed&&success)
                amendmentReports.Add(StudioCoordination.Name(target)+" 补充结果\n"+StudioCoordination.TrimForContext(turn!.Answer.ToString(),3200));
        }catch(OperationCanceledException){if(turn!=null)Finish(turn,interrupted:true);}
        catch(Exception ex){Finish(turn is {Done:false}?turn:StartRow(target,"未派发"),CollaborationEngine.Safe(ex.Message));}
        finally{
            SetDelivery(msg,alias,success?"已完成":"未完成");
            FinishChanges(alias,success);
            if(!success){
                failedDirect.Add(alias);
                if(!msg.Directed)amendmentReports.Add(StudioCoordination.Name(target)+" 未完成补充要求");
            }
        }
    }

    private async Task DirectCall(Turn turn,Member target,string text,string account,string[]? files,StudioBinding? prior,CancellationToken ct,bool shared=false)
    {
        bool canWrite=MemberCanEdit(target.Alias);
        var existing=prior!=null&&prior.Edit==canWrite&&prior.FullAccess==(canWrite&&FullAccess)&&prior.Account==account&&prior.Folder==project&&prior.Alias==target.Alias?prior.Session:null;
        if(files is {Length:>0}&&(target.Key=="codex"||target.Key=="agy"&&prior?.ImageSession!=true))existing=null;
        var message=StudioModels.AtPattern.Replace(text,m=>ExplicitTarget(m.Value)?"":m.Value).Trim();
        var snapshot=PriorFor(target,account);
        var prompt=CollaborationEngine.Prompt(message,target,[target],existing==null?snapshot:"","",canWrite,shared,canWrite&&FullAccess)+
            (shared?"\n这是用户发给本轮在岗成员的补充，后来的要求优先。接续原有分工，只处理与你有关的变化，勿重做已完成的操作或改动他人负责的部分。简要说明结果，不要再分工或转发。":
                "\n本条是用户给你的单独消息，接续刚才的工作直接用中文回复，不要产生任何分工、委派或转发标记。");
        if(shared&&runningPlan.Length!=0)prompt+="\n本轮原始请求与分工，当前补充优先\n"+runningRequest+"\n"+StudioCoordination.Responsibilities(runningPlan);
        if(project==""&&!FullAccess)prompt+="\n当前未选主项目，允许按用户要求在本机只读查找相关文件，不能修改文件。";
        if(existing!=null){
            turn.Status.Text="接续原会话";
            turn.Status.ToolTip="匹配本工作台保存的原 CLI 会话";
        }else if(snapshot.Length>0){
            turn.Status.Text="接续文字上下文";
            turn.Status.ToolTip="当前没有可复用的同权限会话，使用本工作台保留的近期文字";
        }
        prompt+="\n"+StudioHandoff.SourceHint(message,WorkFolder(),canWrite,canWrite&&FullAccess);
        var endpoint=room?.Client(target.Alias);
        if(endpoint!=null){
            MarkTeam(endpoint.Slot,shared?"处理补充":"处理追问");
            prompt+=(canWrite?"\n只修改自己负责的原件，不得覆盖其他成员改动。\n":"\n本次只读核对，不能修改文件。\n")+room!.Claims();
        }
        await CallAsync(turn,new StudioRequest(target,WorkFolder(),account,prompt,canWrite,files,false,existing,existing!=null&&prior?.ImageSession==true)
            {Channel=shared?endpoint:null},ct);
        if(endpoint!=null&&!ct.IsCancellationRequested)
            MarkTeam(endpoint.Slot,turn.Error==""?"已回复":"追问未完成",shared?turn.Answer.ToString():null);
        Finish(turn,interrupted:ct.IsCancellationRequested);
        if(!ct.IsCancellationRequested&&turn.Error==""){
            turn.Session??=existing;
            Bind(turn,account);Remember(HistoryKey(target,account),message+string.Concat(turn.Notes.Select(n=>"\n"+n)),turn.Answer.ToString());
        }
    }

    private void Prefill(Member m)
    {
        if(Prompt.IsReadOnly)return;
        if(acceptingQuestions&&(briefing||!workerSlots.ContainsKey(m.Alias)||WasStopped(m.Alias))){
            Tell("这位成员不在本轮任务里，请用 @ 选择正在工作的成员");return;
        }
        var name="@"+StudioModels.Pretty(m.Alias)+" ";
        Prompt.Text=name+Prompt.Text.TrimStart();
        Prompt.CaretIndex=Prompt.Text.Length;Prompt.Focus();
    }
}
