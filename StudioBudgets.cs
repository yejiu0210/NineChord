using System.Windows.Threading;
namespace AIWorkspace;

internal sealed record UsageWindow(string Scope,string Period,int Left,long? ResetUtc,DateTimeOffset UpdatedAt);
internal sealed record StudioBudget(UsageWindow[] Windows,int? AgeMinutes)
{
    internal static readonly StudioBudget Unknown=new([],null);
#if AIWORKSPACE_DESKTOP
    internal static StudioBudget Read(string key,AccountQuotaInfo? info,DateTimeOffset now)
    {
        if(info is null||info.UpdatedAt>now.AddMinutes(1)||info.UpdatedAt<=now.AddMinutes(-3))return Unknown;
        var items=new List<UsageWindow>();
        void Include(QuotaBar? value,string period,string scope="shared")
        {
            if(value==null||value.RemainingPercent is <0 or >100)return;
            if(value.ResetUnix is >0 && value.ResetUnix<=now.ToUnixTimeSeconds())return;
            items.Add(new(scope,period,value.RemainingPercent,value.ResetUnix is >0?value.ResetUnix:null,info.UpdatedAt));
        }
        foreach(var bar in Relevant(key,info)){
            bool hourly=key=="agy"?bar.Label=="Gemini · 5 小时":key=="claude"&&ReferenceEquals(bar,info.FiveHour);
            Include(bar,hourly?"5h":"week");
        }
        return items.Count==0?Unknown:new(items.ToArray(),Math.Max(0,(int)(now-info.UpdatedAt).TotalMinutes));
    }

    internal static IEnumerable<QuotaBar> Relevant(string key,AccountQuotaInfo data)
    {
        if(key=="agy")return data.AllBars.Where(b=>b.Label is "Gemini · 5 小时" or "Gemini · 周限额");
        if(key=="claude")return new[]{data.FiveHour,data.Weekly}.OfType<QuotaBar>();
        return new[]{data.Weekly}.OfType<QuotaBar>();
    }

#endif
    internal bool Exhausted(Member m) => Windows.Any(w=>w.Left==0);
    internal string Summary()
    {
        if(Windows.Length==0)return "额度未知";
        return string.Join("  ",Windows.Select(b=>(b.Scope=="shared"?"":b.Scope+" ")+(b.Period=="5h"?"5h":"周")+" "+b.Left+"%"));
    }

    internal Member[] Options(Member member,bool autoSelect)
    {
        if(!autoSelect||member.Pinned||member.FixedLevel||member.Alias=="")
            return Exhausted(member)?[]:[member];
        return StudioModels.Allowed(member).Select(model=>model.Apply(member))
            .Where(option=>!Exhausted(option))
            .OrderByDescending(option=>option.Alias==member.Alias).ToArray();
    }
}

internal sealed record PlanSeat(Member Requested,Member[] Available,StudioBudget Budget)
{
    internal static PlanSeat[] Seats(Member[] team,IReadOnlyDictionary<string,StudioBudget> budgets,bool autoSelect)
    {
        var seats=new List<PlanSeat>();
        foreach(var member in team){
            var q=budgets.GetValueOrDefault(member.Key)??StudioBudget.Unknown;
            var options=q.Options(member,autoSelect&&team.Count(m=>m.Key==member.Key)==1);
            if(options.Length==0){
                if(member.Pinned||!autoSelect||member.FixedLevel)throw new InvalidOperationException(StudioCoordination.Name(member)+" 当前额度已用尽，已保留草稿");
                continue;
            }
            seats.Add(new(member,options,q));
        }
        if(seats.Count==0)throw new InvalidOperationException("所选成员都没有剩余额度，请在工作区核对重置时间");
        return seats.ToArray();
    }
}

public partial class StudioPage
{
    partial void InitializeQuotaCards();
    partial void InitializeQuotaRefresh();
    partial void StopQuotaRefresh();
#if AIWORKSPACE_DESKTOP
    private readonly StudioQuotaRefresh quotaSource=AccountQuotaService.LiveQuota;
    private readonly DispatcherTimer quotaTimer=new();
    private readonly Dictionary<string,long> quotaResets=new();
    private DateTimeOffset nextQuotaPoll;
    private event Action? QuotasChanged;

    private StudioQuotaState ReadQuota(string key)=>quotaSource.Read(key,CollaborationEngine.Account(key));
    private static IEnumerable<QuotaBar> Relevant(string key,AccountQuotaInfo data)=>StudioBudget.Relevant(key,data);
    private Dictionary<string,AccountQuotaInfo> Snapshot()
    {
        var entries=new Dictionary<string,AccountQuotaInfo>();
        foreach(var member in roster){
            string account=CollaborationEngine.Account(member.Key);
            if(quotaSource.Snapshot(member.Key,account) is { } data)entries[member.Key+":"+account]=data;
        }
        return entries;
    }

    partial void InitializeQuotaRefresh()
    {
        QuotasChanged+=RefreshUsage;
        quotaTimer.Tick+=(_,_)=>CheckQuotaDeadlines();
        IsVisibleChanged+=(_,_)=>{
            if(closed)return;
            if(!IsVisible){StopQuotaRefresh();return;}
            quotaSource.Changed+=QueueQuotaUpdate;
            nextQuotaPoll=DateTimeOffset.UtcNow.AddSeconds(60);
            CheckQuotaDeadlines();
            _=RequestQuotaRefreshAsync();
        };
    }
    partial void StopQuotaRefresh()
    {
        quotaTimer.Stop();
        quotaResets.Clear();
        quotaSource.Changed-=QueueQuotaUpdate;
    }
    private void QueueQuotaUpdate()
    {
        if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(DispatcherPriority.DataBind,new Action(CheckQuotaDeadlines));
    }
    private void CheckQuotaDeadlines()
    {
        if(closed||!IsVisible)return;
        quotaTimer.Stop();
        var now=DateTimeOffset.UtcNow;
        bool poll=now>=nextQuotaPoll;
        if(poll)nextQuotaPoll=now.AddSeconds(60);
        var deadline=nextQuotaPoll;
        foreach(var member in roster){
            string key=member.Key,account=CollaborationEngine.Account(key);
            bool reset=quotaResets.TryGetValue(key,out var due)&&due<=now.ToUnixTimeSeconds();
            if(reset||poll)_=quotaSource.RefreshAsync(key,account,reset?"重置":"定时");
            var next=quotaSource.Read(key,account).Budget.Windows.Select(w=>w.ResetUtc).Min();
            if(next is >0 and <253402300800){
                quotaResets[key]=next.Value;
                var at=DateTimeOffset.FromUnixTimeSeconds(next.Value);
                if(at<deadline)deadline=at;
            }else quotaResets.Remove(key);
        }
        quotaTimer.Interval=TimeSpan.FromMilliseconds(Math.Clamp((deadline-DateTimeOffset.UtcNow).TotalMilliseconds,10,60000));
        quotaTimer.Start();
        QuotasChanged?.Invoke();
    }
    private Task RequestQuotaRefreshAsync(bool manual=false)=>closed?Task.CompletedTask:
        Task.WhenAll(roster.Select(m=>quotaSource.RefreshAsync(m.Key,CollaborationEngine.Account(m.Key),manual?"手动":"激活")));
    private async Task AwaitMemberAsync(string key,string account,Task memberTask)
    {
        try{await memberTask;}
        finally{
            // 成员被中断前也可能已消耗额度，补查独立于本轮的取消信号。
            if(!closed)_=quotaSource.RefreshAsync(key,account,"成员结束");
        }
    }
    private async Task<Dictionary<string,StudioBudget>> ReadBudgetAsync(IEnumerable<string> keys,
        IReadOnlyDictionary<string,string> accounts,CancellationToken token)
    {
        var selected=keys.Distinct().ToArray();
        var waitFor=new List<Task>();
        var now=DateTimeOffset.UtcNow;
        foreach(string key in selected){
            token.ThrowIfCancellationRequested();
            var state=quotaSource.Read(key,accounts[key]);
            if(!state.IsRefreshing&&state.Status=="ok"&&state.UpdatedAt>=now.AddMinutes(-1))continue;
            waitFor.Add(quotaSource.RefreshAsync(key,accounts[key],"派发"));
        }
        if(waitFor.Count>0){
            Tell("正在更新额度…");
            try{await Task.WhenAll(waitFor).WaitAsync(TimeSpan.FromSeconds(3),token);}
            catch(TimeoutException){ /* 迟到的结果留给额度卡和后续派发 */ }
        }
        token.ThrowIfCancellationRequested();
        return CurrentBudgets(selected,accounts);
    }
    private Dictionary<string,StudioBudget> CurrentBudgets(IEnumerable<string> keys,IReadOnlyDictionary<string,string> accounts)
    {
        return keys.ToDictionary(key=>key,key=>quotaSource.Read(key,accounts[key]).Budget);
    }
#else
    private static Task AwaitMemberAsync(string key,string account,Task memberTask)=>memberTask;
    private static Task<Dictionary<string,StudioBudget>> ReadBudgetAsync(IEnumerable<string> keys,
        IReadOnlyDictionary<string,string> accounts,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(CurrentBudgets(keys,accounts));
    }
    private static Dictionary<string,StudioBudget> CurrentBudgets(IEnumerable<string> keys,IReadOnlyDictionary<string,string> accounts)=>
        keys.Distinct().ToDictionary(key=>key,_=>StudioBudget.Unknown);
#endif
}
