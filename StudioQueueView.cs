using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace AIWorkspace;

// 工作期间的待发送消息界面：查看、编辑、撤回和直接发送。
// 队列数据、自动续发与中断调度由 StudioQueue.cs 负责，这里只读 Document.Queue 并调用其公开操作。
public partial class StudioPage
{
    private readonly HashSet<string> sendingNow=new();
    private string? editingQueued;
    private string editingText="",editingOriginal="";
    private bool sendModeBusy;

    partial void RefreshQueueUI()
    {
        if(closed)return;
        var items=Document.Queue;
        sendingNow.RemoveWhere(id=>items.All(q=>q.Id!=id));
        if(editingQueued!=null&&items.All(q=>q.Id!=editingQueued)){
            // 编辑途中这条已被发出：保留改动，放回输入框，避免内容丢失
            if(editingText.Trim()!=editingOriginal.Trim()&&editingText.Trim()!=""&&!Prompt.IsReadOnly){
                Prompt.Text=MergeDraft(Prompt.Text,editingText.Trim());Prompt.CaretIndex=Prompt.Text.Length;
                Tell("正在编辑的消息已按原文发出，修改内容已放回输入框");
            }
            editingQueued=null;
        }
        QueueRows.Children.Clear();
        UpdateSendMode();
        if(items.Count==0){QueuePanel.Visibility=Visibility.Collapsed;return;}
        QueuePanel.Visibility=Visibility.Visible;
        // 是否自动续发以 StudioQueue.cs 的 queuePaused 为准，不能只看忙闲：
        // 恢复的暂停队列再另发独立任务、插话未能确认接收成员而回队、保存失败时，工作中也处于暂停；
        // 本轮正在中断时同样不会续发。空闲时队列仍有内容，一律需要手动继续。
        bool paused=!busy||queuePaused||run?.IsCancellationRequested!=false;
        QueueTitle.Text=$"待发送  {items.Count}";
        QueueHint.Text=!paused?"当前任务结束后按顺序发出   ·   「直接发送」立即交给指挥":
            busy?"队列已暂停   ·   本轮结束后不会自动发出，点「直接发送」交给指挥":"队列已暂停   ·   点「直接发送」继续";
        QueueHint.Foreground=Tone(paused?"#E8C483":"#8E98BA");
        for(int i=0;i<items.Count;i++)QueueRows.Children.Add(QueueRow(items[i],i));
    }

    private Border QueueRow(StudioQueued item,int index)
    {
        // immediate 为后端登记的“已点直接发送、等防护或分工确认后转交”的条目
        bool waiting=immediate.Contains(item.Id);
        bool sending=sendingNow.Contains(item.Id)||waiting;
        bool editing=editingQueued==item.Id&&!sending;
        var dock=new DockPanel();
        var order=LabelText((index+1).ToString(),12,"#8E98BA",true);
        order.Width=18;order.TextAlignment=TextAlignment.Center;order.VerticalAlignment=VerticalAlignment.Top;order.Margin=new Thickness(0,3,8,0);
        DockPanel.SetDock(order,Dock.Left);dock.Children.Add(order);

        var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(10,0,0,0)};
        DockPanel.SetDock(actions,Dock.Right);dock.Children.Add(actions);
        var body=new StackPanel();dock.Children.Add(body);

        if(editing){
            var box=new TextBox{Text=editingText,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=34,MaxHeight=130,
                FontSize=13.5,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxLength=Prompt.MaxLength};
            AutomationProperties.SetName(box,"编辑第 "+(index+1)+" 条待发送消息");
            box.TextChanged+=(_,_)=>editingText=box.Text;
            box.PreviewKeyDown+=(_,e)=>{
                if(e.Key==Key.Escape){e.Handled=true;CancelQueuedEdit();}
                else if(e.Key==Key.Enter&&Keyboard.Modifiers==ModifierKeys.None&&!e.IsRepeat){e.Handled=true;SaveQueuedEdit(item.Id);}
            };
            body.Children.Add(box);
            body.Children.Add(Meta("Enter 保存   ·   Shift + Enter 换行   ·   Esc 取消"));
            actions.Children.Add(QueueButton("保存",accent:true,()=>SaveQueuedEdit(item.Id)));
            actions.Children.Add(QueueButton("取消",accent:false,CancelQueuedEdit));
            Dispatcher.BeginInvoke(new Action(()=>{box.Focus();box.CaretIndex=box.Text.Length;}),System.Windows.Threading.DispatcherPriority.Input);
        }else{
            var text=LabelText(item.Text.ReplaceLineEndings(" ⏎ "),13.5,"#E4E8FA");
            text.TextWrapping=TextWrapping.Wrap;text.TextTrimming=TextTrimming.CharacterEllipsis;
            text.MaxHeight=42;text.LineHeight=21;
            text.ToolTip=item.Text.Length>1600?item.Text[..1600]+"…":item.Text;
            body.Children.Add(text);
            int pictures=item.Pictures?.Length??0;
            body.Children.Add(Meta((waiting?"已直接发送，等待转交给指挥…":sending?"正在交给指挥…":"排队中")+"   ·   "+item.Time+(pictures>0?$"   ·   {pictures} 张图片":""),sending));
            var now=QueueButton(sending?"发送中…":"直接发送",accent:true,()=>SendQueuedClick(item.Id));
            now.IsEnabled=!sending;
            now.ToolTip="立即交给指挥。指挥会按这条消息中断并调整相关成员，其他成员继续工作";
            AutomationProperties.SetName(now,"直接发送第 "+(index+1)+" 条");
            actions.Children.Add(now);
            var change=QueueButton("编辑",accent:false,()=>BeginQueuedEdit(item));
            change.IsEnabled=!sending;AutomationProperties.SetName(change,"编辑第 "+(index+1)+" 条");
            actions.Children.Add(change);
            var back=QueueButton("撤回",accent:false,()=>WithdrawQueuedClick(item));
            // 等待转交期间消息还没交给指挥，仍允许撤回；正在提交的那一刻不允许
            back.IsEnabled=!sendingNow.Contains(item.Id);
            back.ToolTip=waiting?"还没转交给指挥，撤回后内容放回输入框":"从队列移除，内容放回输入框";
            AutomationProperties.SetName(back,"撤回第 "+(index+1)+" 条");
            actions.Children.Add(back);
        }
        var row=new Border{Child=dock,Padding=new Thickness(8,7,6,7),Margin=new Thickness(0,1,0,1),CornerRadius=new CornerRadius(9),
            Background=Tone(editing?"#26324F":sending?"#1F2D45":"#00000000")};
        if(!editing&&!sending){
            row.MouseEnter+=(_,_)=>row.Background=Tone("#1A2340");
            row.MouseLeave+=(_,_)=>row.Background=Tone("#00000000");
        }
        return row;
    }
    private static TextBlock Meta(string text,bool active=false)
    {
        var meta=LabelText(text,12,active?"#8CE6DB":"#8792B5");
        meta.Margin=new Thickness(0,3,0,0);meta.TextTrimming=TextTrimming.CharacterEllipsis;
        return meta;
    }
    private Button QueueButton(string text,bool accent,Action click)
    {
        var button=new Button{Content=text,FontSize=12.5,Padding=new Thickness(10,4,10,4),Margin=new Thickness(4,0,0,0),
            Style=(Style)FindResource(accent?"Pill":"Ghost")};
        if(accent){button.Foreground=Tone("#FFFFFF");button.Background=Tone("#3A4596");button.BorderBrush=Tone("#5D6BCB");button.FontWeight=FontWeights.SemiBold;}
        else button.Foreground=Tone("#BFC8E6");
        button.Click+=(_,_)=>click();
        return button;
    }

    private async void SendQueuedClick(string id)
    {
        // 同一条只提交一次；按钮立即变为“发送中”，输入框保持可用
        if(closed||!sendingNow.Add(id))return;
        if(editingQueued==id)editingQueued=null;
        RefreshQueueUI();
        Tell(busy?"已直接发送，正在交给指挥判断是否中断调整…":"已直接发送，开始处理");
        try{await SendQueuedNowAsync(id);}
        catch(Exception ex){Tell(CollaborationEngine.Safe(ex.Message),true);}
        finally{
            sendingNow.Remove(id);
            if(!closed)RefreshQueueUI();
        }
    }
    private void BeginQueuedEdit(StudioQueued item)
    {
        editingQueued=item.Id;editingText=editingOriginal=item.Text;
        RefreshQueueUI();
    }
    private void CancelQueuedEdit()
    {
        editingQueued=null;RefreshQueueUI();
        if(!Prompt.IsReadOnly)Prompt.Focus();
    }
    private void SaveQueuedEdit(string id)
    {
        var text=editingText.Trim();
        if(text.Length==0){Tell("内容为空，不需要的话点撤回",true);return;}
        // 校验未通过时 EditQueued 自己会给出原因，保留编辑框让用户继续改
        if(text!=editingOriginal.Trim()&&!EditQueued(id,text)){
            if(Document.Queue.Any(q=>q.Id==id))return;
            Tell("这条消息已发出或已撤回，未能修改",true);
        }
        editingQueued=null;RefreshQueueUI();
        if(!Prompt.IsReadOnly)Prompt.Focus();
    }
    private void WithdrawQueuedClick(StudioQueued item)
    {
        var text=item.Text;var pictures=item.Pictures??[];
        if(!WithdrawQueued(item.Id)){Tell("这条消息已发出，无法撤回",true);RefreshQueueUI();return;}
        if(!Prompt.IsReadOnly){
            Prompt.Text=MergeDraft(text,Prompt.Text);Prompt.CaretIndex=text.Length;
            if(pictures.Length>0){attachments.InsertRange(0,pictures);ShowPictures();}
            Prompt.Focus();
            Tell("已撤回，内容放回输入框");
        }else Tell("已撤回");
        RefreshQueueUI();
    }

    // 工作中发送键改为“排队”，空闲时恢复“发送”；Ctrl + Enter 直接发送
    private void UpdateSendMode()
    {
        if(closed)return;
        bool working=busy;
        if(working!=sendModeBusy){
            sendModeBusy=working;
            SendLabel.Text=working?"排队":"发送";
            SendIcon.Text=working?"":"";
            AutomationProperties.SetName(Send,working?"加入队列":"发送");
        }
        Send.ToolTip=working?QueueKeys+"\n工作中发出的消息先排队，可在队列里直接发送、编辑或撤回":SendKeys;
    }
    private const string QueueKeys="Enter 排队 · Ctrl + Enter 直接发送 · Shift + Enter 换行";
    // 由侧栏刷新触发（LockTask 每次切换忙闲都会刷新侧栏），忙闲变化时同步发送键和队列提示
    internal void SyncBusyUI()
    {
        if(!closed&&busy!=sendModeBusy)RefreshQueueUI();
    }
    internal int QueuedCount=>Document.Queue.Count;

    // 工作中按 Ctrl + Enter：先排队，再把这条直接交给指挥
    private async Task SubmitNowAsync()
    {
        if(!busy){await SubmitAsync();return;}
        var before=Document.Queue.Select(q=>q.Id).ToHashSet();
        await SubmitAsync();
        var added=Document.Queue.FirstOrDefault(q=>!before.Contains(q.Id));
        if(added!=null)SendQueuedClick(added.Id);
    }
}
