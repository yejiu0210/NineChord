namespace AIWorkspace;

public partial class StudioPage
{
    // 队列与草稿分开保存。仅当前页面中亲自发起的任务可以带动后续消息。
    private bool advanceQueue,queuePaused;
    private StudioPhoto[]? activePictures;
    private readonly List<string> immediate=[];
    partial void RefreshQueueUI();

    private void CapturePendingDraft()
    {
        Document.Preparing=pending?.Source is {} source?
            source with{Text=WithClarifications(pending.Draft),Pictures=pending.Pictures}:null;
        var draft=Document.Preparing==null?pending:null;
        Document.Draft=draft==null?Prompt.Text:MergeDraft(WithClarifications(draft.Draft),Prompt.Text);
        Document.DraftImages=draft==null?attachments.ToArray():[..draft.Pictures,..attachments];
    }

    private static bool SameMessage(string a,StudioPhoto[] left,string b,StudioPhoto[] right)=>
        a.Trim()==b.Trim()&&left.Length==right.Length&&left.Zip(right).All(p=>p.First.Png.AsSpan().SequenceEqual(p.Second.Png));

    private bool ValidMessage(string text,StudioPhoto[] pictures,string? except=null)
    {
        if(StudioModels.AtPattern.Replace(text,"").Trim().Length==0){Tell("写下想发送的内容吧");return false;}
        if(accountSignature!=AccountsSignature()){Tell("账号已切换，本条未发送",true);return false;}
        try{
            StudioMedia.ValidatePictures(pictures.Length,pictures.Sum(p=>(long)p.Png.Length));
            if(StudioModels.Recipients(text,roster,enabled).Length>6)throw new InvalidOperationException("一轮最多点名 6 个模型");
        }catch(Exception ex){Tell(ex.Message,true);return false;}
        if(Document.Queue.Any(q=>q.Id!=except&&SameMessage(text,pictures,q.Text,q.Pictures))||
            activePictures is {} current&&SameMessage(text,pictures,runningRequest,current)||
            messages.Any(m=>m.Record.PendingPictures is {} pics&&SameMessage(text,pictures,m.Record.Text,pics))||
            pending is {} draft&&SameMessage(text,pictures,draft.Draft,draft.Pictures)){
            Tell("相同消息已在队列或处理中，未重复发送");return false;
        }
        return true;
    }
    private bool SaveQueue()
    {
        Changed();
        bool saved=Commit();
        if(!saved)queuePaused=true;
        RefreshQueueUI();Host.RefreshRows();
        return saved;
    }
    private void EnqueueDraft()
    {
        string text=Prompt.Text.Trim();
        if(IsStopRequest(text)){
            if(!acceptingQuestions||briefing)Tell("还没有正在执行的成员");
            else QueueDirect(null);
            return;
        }
        var pictures=attachments.ToArray();
        if(!ValidMessage(text,pictures))return;
        Document.Queue.Add(new(Guid.NewGuid().ToString("N"),text,DateTime.Now.ToString("HH:mm:ss"),
            pictures,project,accessMode,accountSignature));
        Prompt.Clear();ClearImage();
        Tell(queuePaused||run?.IsCancellationRequested!=false?"已加入队列，点「直接发送」继续":"已加入待发送队列，当前任务完成后自动发送");
        SaveQueue();
    }
    private bool EditQueued(string id,string text)
    {
        int index=Document.Queue.FindIndex(q=>q.Id==id);
        if(closed||index<0||immediate.Contains(id))return false;
        var item=Document.Queue[index];
        text=text.Trim();
        if(IsStopRequest(text)){Tell("停止指令请直接在输入框发送");return false;}
        if(!ValidMessage(text,item.Pictures,id))return false;
        Document.Queue[index]=item with{Text=text};
        Tell("已更新排队消息");SaveQueue();return true;
    }
    private bool WithdrawQueued(string id)
    {
        if(closed||Document.Queue.RemoveAll(q=>q.Id==id)==0)return false;
        immediate.Remove(id);
        if(Document.Queue.Count==0)queuePaused=false;
        Tell("已撤回排队消息");SaveQueue();return true;
    }
    private bool SameQueueScope(StudioQueued item)
    {
        if(item.Project==project&&item.Access==accessMode&&item.Accounts==accountSignature&&accountSignature==AccountsSignature())return true;
        Tell("项目、权限或账号已变化，队列暂停。请恢复原设置，或撤回后重新发送",true);
        return false;
    }
    private Task SendQueuedNowAsync(string id)
    {
        if(closed||Document.Queue.Find(q=>q.Id==id) is not {} item||!SameQueueScope(item))return Task.CompletedTask;
        if(!busy)return RunSeriesAsync(false,item);
        if(run?.IsCancellationRequested!=false){Tell("本轮正在中断，消息仍在队列中");return Task.CompletedTask;}
        if(!acceptingQuestions||briefing&&ExplicitTarget(item.Text)){
            if(!immediate.Contains(id))immediate.Add(id);
            Tell(briefing?"正在分工，确认点名成员后立即转交":"正在核对防护，通过后立即转交");
        }else TransferQueued(item);
        return Task.CompletedTask;
    }
    private void TransferQueued(StudioQueued item)
    {
        if(SameQueueScope(item))QueueDirect(item);
        // 点名不匹配等情形不能在本轮结束后变成新的独立写入请求。
        if(Document.Queue.Contains(item)){
            queuePaused=true;RefreshQueueUI();
        }
    }
    private void DeliverImmediate()
    {
        foreach(var id in immediate.ToArray()){
            if(Document.Queue.Find(q=>q.Id==id) is not {} item)continue;
            if(briefing&&ExplicitTarget(item.Text))continue;
            immediate.Remove(id);
            TransferQueued(item);
        }
    }
    private string RetryFingerprint(string text,StudioPhoto[] pictures)
    {
        using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        hash.AppendData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{project,accessMode,accountSignature,text}));
        foreach(var p in pictures)hash.AppendData(System.Security.Cryptography.SHA256.HashData(p.Png));
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    private Task RetryPlanAsync(StudioRecord record)
    {
        if(closed||busy)return Task.CompletedTask;
        if(Document.Records.LastOrDefault()!=record||!record.Failed||record.ErrorCode==""){
            Tell("这次分工已过期，请核对当前消息");return Task.CompletedTask;
        }
        if(!string.IsNullOrEmpty(record.QueueId)){
            if(Document.Queue.All(q=>q.Id!=record.QueueId)){Tell("这条消息已撤回或已发送");return Task.CompletedTask;}
            return SendQueuedNowAsync(record.QueueId);
        }
        if(record.RetryFingerprint!=RetryFingerprint(Prompt.Text,attachments.ToArray())){
            Tell("草稿、项目、账号或权限已变化，请核对后从输入框发送");return Task.CompletedTask;
        }
        return SubmitAsync(record.RetryPlanOnly);
    }
    private Task SubmitAsync(bool planOnce=false)
    {
        if(closed)return Task.CompletedTask;
        if(busy){EnqueueDraft();return Task.CompletedTask;}
        if(Document.Queue.Any(q=>SameMessage(Prompt.Text,attachments.ToArray(),q.Text,q.Pictures))){
            Tell("相同消息已排队，请在队列中直接发送");return Task.CompletedTask;
        }
        return RunSeriesAsync(planOnce,null);
    }
    private async Task RunSeriesAsync(bool planOnce,StudioQueued? next)
    {
        // 启动后恢复的队列和已取消的队列都必须手动继续，避免重放写操作。
        queuePaused=next==null&&Document.Queue.Count!=0;
        do{
            if(next!=null&&(!Document.Queue.Contains(next)||!SameQueueScope(next)))break;
            advanceQueue=false;
            await SubmitRoundAsync(planOnce,next);
            if(closed||!advanceQueue||queuePaused||Document.ReadError)break;
            next=Document.Queue.FirstOrDefault();
            planOnce=false;
        }while(next!=null);
        queuePaused=Document.Queue.Count!=0;
        if(!closed)RefreshQueueUI();
    }
}
