using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AIWorkspace;

public partial class StudioPage
{
    internal StudioWorkspace Host{get;}
    internal StudioChat Document{get;}
    internal bool Running=>busy;
    private bool checkedOnce,restoring=true,dirty;
    private readonly DispatcherTimer saveDelay=new(){Interval=TimeSpan.FromMilliseconds(750)};
    // 侧栏可见时由侧栏提供“新会话”，顶栏不再重复该入口
    internal void SidebarShown(bool visible)
    {
        OpenRail.Visibility=visible?Visibility.Collapsed:Visibility.Visible;
        NewChat.Visibility=visible?Visibility.Collapsed:Visibility.Visible;
    }
    private void RevealChats(object sender,RoutedEventArgs e)=>Host.ToggleRail();
    internal void FocusInput(){if(!closed&&IsVisible&&!busy)Prompt.Focus();}
    internal void AlertBusy()=>Tell("请在当前会话中断任务后再关闭或删除");
    internal void OnActive()
    {
        if(closed||busy)return;
        RefreshActiveProfiles();RefreshUsage();
    }
    internal void OnLeave()
    {
        ClosePopups();
        Commit();
    }
    internal void ClosePopups()
    {
        if(seatPicker!=null)seatPicker.IsOpen=false;
        RosterPopup.IsOpen=false;
        if(projectPopup!=null)projectPopup.IsOpen=false;
        if(accessPopup!=null)accessPopup.IsOpen=false;
    }
    internal void OnReturn()
    {
        if(closed)return;
        if(!busy){
            var fresh=StudioStyle.Load();
            theme=fresh with{Models=new(theme.Models)};
            ReloadStyle();ShowRoles();RefreshUsage();
        }
        if(dirty)saveDelay.Start();
    }
    internal void Shutdown()
    {
        if(closed)return;
        closed=true;
        saveDelay.Stop();StopQuotaRefresh();
        ClosePopups();
        run?.Cancel();CloseTeam();lifetime.Cancel();lifetime.Dispose();
        histories.Clear();attachments.Clear();
    }
    private StudioSelection CaptureSelection()=>new(enabled.ToArray(),leadAlias,reviewAlias,delegateSmall,discuss,quotaChoice,relay);
    private void RestoreChatSelection()
    {
        if(Document.ModelPicks!=null)theme=theme with {Models=new(Document.ModelPicks)};
        if(Document.Selection is not {Team:not null} pref)return;
        enabled.Clear();
        foreach(var name in pref.Team.Where(k=>CollaborationEngine.Team.Any(m=>m.Key==k)))enabled.Add(name);
        leadAlias=pref.Leader;reviewAlias=pref.Reviewer;
        delegateSmall=pref.DelegateSmall;discuss=pref.Discuss;quotaChoice=pref.AutoModels;relay=pref.Relay;
    }
    private void RestoreDocument()
    {
        project=Document.Project;
        RestoreAccess();
        ProjectCaption();
        foreach(var p in Document.Histories)histories[p.Key]=p.Value;
        // 恢复到草稿供用户核对，绝不在重启后自动重放可能已经写过文件的操作。
        var unfinished=Document.Records.Where(e=>e.Key=="user"&&e.PendingPictures!=null).ToArray();
        foreach(var entry in unfinished.Reverse()){
            entry.Role="上次插话未完成，已恢复到草稿";
            Document.Draft=MergeDraft(entry.Text,Document.Draft);
            Document.DraftImages=[..entry.PendingPictures!,..Document.DraftImages];
            entry.PendingPictures=null;
        }
        foreach(var entry in Document.Records)
        {
            if(entry.Key=="user"){
                var previews=new List<BitmapSource>();
                IEnumerable<byte[]> saved=entry.Thumbs.Count>0?entry.Thumbs:entry.Thumb!=null?[entry.Thumb]:[];
                foreach(var bytes in saved)try{previews.Add(StudioMedia.Thumbnail(bytes));}catch{ }
                UserRow(entry.Text,previews.ToArray(),entry.Role,entry.Time);
                continue;
            }
            var member=roster.FirstOrDefault(m=>m.Key==entry.Key);
            if(member==null)continue;
            var spec=StudioModels.Allowed(member).FirstOrDefault(s=>s.Alias==entry.Alias||entry.Model.StartsWith(StudioModels.Pretty(s.Alias)+" · ",StringComparison.Ordinal));
            if(spec!=null)member=spec.Apply(member);
            var row=StartRow(member with{Role=entry.Role},entry.Status==""?"上次未完成":entry.Status);
            row.Done=true;
            row.Model.Text=entry.Model;
            row.Counts.Text=entry.Count;row.Time.Text=entry.Time;
            row.Status.Foreground=Tone(entry.Status is "已中断" or "未执行" or "已回复 · 操作受限"?"#E8C483":entry.Failed||entry.Status==""?"#FF9899":"#84E6C7");
            foreach(var step in entry.Steps)RecordStep(row,step,"",true);
            if(row.Operations>0)row.Summary.Text="已记录 "+row.Operations+" 项操作   ·   摘要";
            if(entry.ErrorCode is {Length:>0})
                // 只有最后一条记录是失败分工时才给重试入口，避免对早已处理过的旧失败重复派发
                row.Output.Children.Add(FailureCard(member,entry.Text,entry,entry==Document.Records[^1]));
            else if(entry.Text!="")row.Output.Children.Add(Bubble(member,entry.Text,entry.Failed,entry.Time.Split(' ')[0]));
        }
        tokens=Document.Tokens;cached=Document.Cached;TotalsText();
        var drafts=Document.DraftImages.Length==0&&Document.DraftImage is {Length:>0} image?
            new[]{new StudioPhoto(Document.ImageLabel,image)}:Document.DraftImages;
        foreach(var img in drafts){
            try{
                if(img.Png.Length>StudioMedia.ImageLimit)throw new InvalidDataException();
                _=StudioMedia.Thumbnail(img.Png);
                attachments.Add(img);
            }catch{Tell("有草稿图片已损坏，其他图片仍可用",true);}
        }
        ShowPictures();
        Prompt.Text=Document.Draft;Prompt.CaretIndex=Prompt.Text.Length;
        restoring=false;
        if(Document.Records.Count>0)Follow(true);
        if(unfinished.Length>0){Tell("上次未完成的插话已恢复到草稿，请核对后发送");Changed();}
        if(Document.Project!=""&&Document.Selection==null)Changed();
    }
    private void Changed()
    {
        if(restoring||closed)return;
        dirty=true;Document.Updated=DateTimeOffset.Now;
        saveDelay.Stop();saveDelay.Start();
    }
    private readonly Action<StudioChat> saveChat=StudioStorage.Save;
    internal bool Commit()
    {
        if(closed||restoring)return true;
        saveDelay.Stop();
        Document.Project=project;
        // 队列来源的待发消息存入 Preparing，异常退出后回到队首，不混进用户草稿（StudioQueue.cs）
        CapturePendingDraft();
        Document.DraftImage=null;Document.ImageLabel="";
        Document.ModelPicks=new(theme.Models);
        Document.Selection=CaptureSelection();
        Document.Histories=new(histories);
        Document.Tokens=tokens;Document.Cached=cached;
        try{
            if(Document.Empty){
                StudioStorage.Remove(Document);
            }else saveChat(Document);
            dirty=false;Document.ReadError=false;
            return true;
        }catch{
            dirty=true;Document.ReadError=true;
            Tell("会话写入失败，当前对话还在窗口里",true);
            return false;
        }
    }
    private void LogMessage(string message,BitmapSource[]? thumbs,string meta,string at)
    {
        if(restoring)return;
        var entry=new StudioRecord{Key="user",Text=message,Role=meta,Time=at};
        if(thumbs!=null)foreach(var thumb in thumbs)try{entry.Thumbs.Add(StudioMedia.ToPng(thumb));}catch{ }
        if(Document.Records.Count==0&&!Document.Named)Document.Title=StudioChat.Extract(message);
        Document.Records.Add(entry);Changed();Host.RefreshRows();
    }
    private StudioRecord? LogActor(Member member)
    {
        if(restoring)return null;
        var entry=new StudioRecord{Key=member.Key,Role=member.Role,Alias=member.Alias,Model=StudioModels.Show(member),Time=DateTime.Now.ToString("HH:mm:ss")};
        Document.Records.Add(entry);Changed();
        return entry;
    }
    private void LogAnswer(Turn turn)
    {
        if(restoring||turn.Entry==null)return;
        var entry=turn.Entry;
        var chunks=new List<string>();
        foreach(var part in turn.Output.Children.OfType<Border>())
            if(part!=turn.Preview&&part.Child is StackPanel block && block.Children.OfType<TextBox>().FirstOrDefault() is { } message)chunks.Add(message.Text);
        entry.Text=string.Join("\n\n",chunks);
        entry.Model=turn.Model.Text;entry.Time=turn.Time.Text;entry.Failed=turn.Error!=""||turn.Status.Text is "已中断" or "未执行";
        entry.Status=turn.Status.Text;entry.Count=turn.Counts.Text;
        Changed();
    }
}
