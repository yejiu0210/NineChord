namespace AIWorkspace;

// 在界面线程上创建每个成员唯一的任务。拓扑顺序只用于取得前置任务引用，不用于整批等待。
internal static class StudioDispatch
{
    internal static Task RunAsync(Assignment[] jobs,Func<int,Task> execute,CancellationToken ct)
    {
        var tasks=new Task[jobs.Length];
        async Task Start(int index,Task[] required)
        {
            // 让所有成员先取得自己的前置引用，再进入各自的启动与检查流程。
            await Task.Yield();
            await Task.WhenAll(required);
            ct.ThrowIfCancellationRequested();
            await execute(index);
        }
        foreach(var layer in StudioHandoff.Layers(jobs))
            foreach(var index in layer)
                tasks[index]=Start(index,(jobs[index].After??[]).Select(i=>tasks[i]).ToArray());
        return Task.WhenAll(tasks);
    }
}

public partial class StudioPage
{
    // 成员停止贯穿本轮。一次调整只取消当前执行，排队追问、下游和其他成员不共用这个信号。
    private sealed class Execution
    {
        internal CancellationTokenSource? Attempt;
        internal List<Interjection> Changes=[];
        internal Turn? Current;
        internal string Context="";
        internal string Instruction=>Changes.Count==0?"":"\n用户最新要求，冲突时以后发为准，原权限和原件归属不变\n"+
            string.Join("\n",Changes.Select(x=>x.Instruction))+
            (Context==""?"":"\n上次已中断，以下进展只供参考，先核实原件现状，保留已完成操作，勿重复执行\n"+Context);
        internal string[] Images(string[]? original)
        {
            var files=(original??[]).Concat(Changes.SelectMany(x=>x.Files)).Distinct().ToArray();
            StudioMedia.ValidatePictures(files.Length,files.Sum(p=>new System.IO.FileInfo(p).Length));
            return files;
        }
    }
    private readonly Dictionary<string,Execution> executing=new();
    private readonly Dictionary<string,List<Interjection>> onStart=new();

    private void CaptureInterruption(string alias,Execution item)
    {
        if(item.Current is not { } turn)return;
        string steps=string.Join("\n",turn.Entry?.Steps.TakeLast(10)??[]);
        var details=string.Join("\n",turn.Notes.Append(steps).Append(turn.Entry?.Text??"").Append(DraftResponse(turn)));
        item.Context=StudioCoordination.TrimForContext(item.Context+"\n"+CollaborationEngine.Safe(details)+"\n"+room?.Claims(),6200);
        turn.Status.Text="中断调整中";
        item.Current=null;
    }

    private async Task AdjustableAsync(Member member,string account,CancellationToken ct,Func<Execution,CancellationToken,Task> action)
    {
        var alias=member.Alias;
        var item=new Execution();
        if(onStart.Remove(alias,out var queued))item.Changes.AddRange(queued);
        executing.Add(alias,item);
        try{
            while(true){
                ct.ThrowIfCancellationRequested();
                using var attempt=CancellationTokenSource.CreateLinkedTokenSource(ct);
                item.Attempt=attempt;
                foreach(var change in item.Changes)SetDelivery(change,alias,"执行中");
                try{
                    await action(item,attempt.Token);
                }catch(OperationCanceledException)when(attempt.IsCancellationRequested){}
                finally{item.Attempt=null;}
                ct.ThrowIfCancellationRequested();
                if(!attempt.IsCancellationRequested)return;
                // 先等旧调用及其子任务全部退出，再换团队地址并释放旧调用临时登记的文件。
                room?.Renew(alias);
                RefreshTeam();
                if(!await ConfirmStageAsync(member,account,ct))
                    throw new InvalidOperationException("重派前防护、账号或额度复核未通过，已停止该项");
                ct.ThrowIfCancellationRequested();
                Tell(StudioCoordination.Name(member)+" 已按最新要求重新执行");
            }
        }finally{
            executing.Remove(alias);
            if(ct.IsCancellationRequested)room?.Release(alias);
            RefreshTeam();
        }
    }
    private void FinishChanges(string alias,bool success)
    {
        foreach(var change in messages.Where(x=>x.States.ContainsKey(alias)&&x.States[alias] is "执行中" or "中断调整中" or "等待前置"))
            SetDelivery(change,alias,success?"已完成":"未完成");
    }
}
