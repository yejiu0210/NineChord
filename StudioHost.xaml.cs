using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace AIWorkspace;

// 独立窗口只承载工作台。移回主窗口时先卸下内容，再关闭空窗口。
public sealed class CollaborationWindow : Window
{
    public CollaborationWindow() : this(new StudioWorkspace()) { }

    internal CollaborationWindow(StudioWorkspace workspace)
    {
#if AIWORKSPACE_DESKTOP
        Title="协作工作台  ·  AI 工作区";
        Icon=new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/AIWorkspace;component/Assets/Workspace.ico"));
#else
        Title="NineChord · 九弦";
        Icon=new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/NineChord;component/Assets/NineChord.ico"));
#endif
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        MinWidth=940;MinHeight=620;
        var bounds=SystemParameters.WorkArea;
        Width=Math.Clamp(Math.Floor(bounds.Width*.84),MinWidth,1560);
        Height=Math.Clamp(Math.Floor(bounds.Height*.91),MinHeight,930);
        Background=workspace.Background;
        Content=workspace;
        WorkspaceDialogs.EnableDarkTitleBar(this);
        Activated+=(_,_)=>workspace.CurrentPage.OnActive();
        PreviewKeyDown+=workspace.Shortcuts;
        Closing+=(_,e)=>{
            if(Content==workspace&&!workspace.CanClose(BringForward))e.Cancel=true;
        };
        Closed+=(_,_)=>{
            if(Content==workspace)workspace.Shutdown();
        };
    }

    internal void BringForward()
    {
        if(!IsVisible)Show();
        if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
        Activate();
    }
}

public partial class StudioWorkspace : UserControl
{
    private readonly List<StudioChat> chats;
    private readonly Dictionary<string,StudioPage> pages=new();
    private readonly LinkedList<string> recent=new();
    private readonly int readErrors;
    private Popup? menu;
    private bool expanded=true;
    // 鼠标按下或点击后、会话页面还没建好时，先把这一行当作选中项
    private string? pending;
    private readonly Dictionary<string,ChatRow> rows=new();
    private readonly Dictionary<string,TextBlock> headings=new();
    internal StudioPage CurrentPage= null!;
    internal IReadOnlyList<StudioChat> Chats=>chats;
    internal Window HostWindow=>Window.GetWindow(this);
    internal bool IsCurrent(StudioPage p)=>p==CurrentPage&&IsVisible;
    private static SolidColorBrush Tone(string value)=>new((Color)ColorConverter.ConvertFromString(value));
    private static TextBlock Caption(string text,string color="#E8EDFF",double size=13,bool strong=false)=>
        new(){Text=text,FontSize=size,Foreground=Tone(color),FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,
            VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};

    internal StudioWorkspace()
    {
        InitializeComponent();
        chats=StudioStorage.Load(out readErrors);
        var last=StudioStorage.Last();
        var active=chats.FirstOrDefault(m=>m.Id==last);
        if(active==null&&Guid.TryParseExact(last,"N",out _)){
            // 空白对话不写聊天文件。重启时不要落入上一条可能已授予完全访问的会话。
            active=readErrors==0?new StudioChat{Id=last!}:new StudioChat();
            chats.Add(active);
        }
        if(chats.Count==0)chats.Add(new StudioChat());
        Select(active??chats[0]);
        SizeChanged+=(_,_)=>FitRail();
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)DismissPopups();};
    }
    private void DismissPopups()
    {
        if(menu!=null)menu.IsOpen=false;
        CurrentPage.ClosePopups();
    }
    internal bool CanClose(Action reveal)
    {
        if(pages.Values.FirstOrDefault(p=>p.Running) is { } active){
            reveal();Select(active.Document);active.AlertBusy();return false;
        }
        bool ok=true;
        foreach(var page in pages.Values)ok&=page.Commit();
        if(ok)return true;
        reveal();
        return WorkspaceDialogs.Confirm(HostWindow,"部分会话未保存","本机保存失败，继续关闭会丢失尚未保存的内容。仍要关闭吗？","仍然关闭","留在工作台",true);
    }
    internal void Shutdown()
    {
        pending=null;
        DismissPopups();
        foreach(var page in pages.Values)page.Shutdown();
        pages.Clear();
    }
    private void FitRail()
    {
        bool display=expanded&&ActualWidth>=1170;
        Grid.SetColumnSpan(Sidebar,1);Sidebar.Width=double.NaN;Sidebar.HorizontalAlignment=HorizontalAlignment.Stretch;
        Panel.SetZIndex(Sidebar,0);
        Sidebar.Visibility=display?Visibility.Visible:Visibility.Collapsed;
        Rail.Width=new GridLength(display?Math.Min(242,ActualWidth-942):0);
        CurrentPage.SidebarShown(display);
    }
    internal void ToggleRail()
    {
        if(ActualWidth<1170){
            if(HostWindow is CollaborationWindow {WindowState:WindowState.Normal} window && SystemParameters.WorkArea.Width>=1170){
                window.Width=Math.Min(1430,SystemParameters.WorkArea.Width);
                window.Left=Math.Max(0,Math.Min(window.Left,SystemParameters.WorkArea.Right-window.Width));
                expanded=true;FitRail();
            }else if(Sidebar.Visibility==Visibility.Visible){
                // 浮层已展开时再次切换即收起，并恢复顶栏入口
                expanded=false;FitRail();
            }else{
                expanded=true;Rail.Width=new GridLength(0);
                Grid.SetColumnSpan(Sidebar,2);Sidebar.Width=242;
                Sidebar.HorizontalAlignment=HorizontalAlignment.Left;
                Sidebar.Visibility=Visibility.Visible;Panel.SetZIndex(Sidebar,5);
                // 浮层里已有新会话入口，顶栏不再重复显示
                CurrentPage.SidebarShown(true);
            }
        }else{expanded=!expanded;FitRail();}
    }
    private void CollapseRail(object sender,RoutedEventArgs e){expanded=false;FitRail();}
    internal void Shortcuts(object sender,KeyEventArgs e)
    {
        if(Keyboard.Modifiers!=ModifierKeys.Control)return;
        switch(e.Key){
            case Key.N:CreateDocument();break;
            case Key.B:ToggleRail();break;
            case Key.K:
                if(Sidebar.Visibility!=Visibility.Visible)ToggleRail();
                Search.Focus();Search.SelectAll();break;
            default:return;
        }
        e.Handled=true;
    }
    private void FilterChanged(object sender,TextChangedEventArgs e)
    {
        if(FilterHint==null||Search==null||Rows==null||CurrentPage==null)return;
        FilterHint.Visibility=Search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        ClearFilter.Visibility=Search.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        RefreshRows();
    }
    private void ResetFilter(object sender,RoutedEventArgs e){Search.Clear();Search.Focus();}
    private void NewSession(object sender,RoutedEventArgs e)=>CreateDocument();
    internal void CreateDocument(string project="")
    {
        if(CurrentPage!=null)CurrentPage.Commit();
        var doc=new StudioChat{Project=project};
        chats.Add(doc);Search.Clear();Select(doc);
    }
    internal void Select(StudioChat chat)
    {
        if(menu!=null)menu.IsOpen=false;
        pending=null;
        if(CurrentPage!=null && CurrentPage.Document==chat){CurrentPage.FocusInput();return;}
        if(CurrentPage!=null)CurrentPage.OnLeave();
        bool fresh=!pages.TryGetValue(chat.Id,out var page);
        if(fresh){
            page=new StudioPage(this,chat);
            pages.Add(chat.Id,page);
        }
        bool switching=CurrentPage!=null;
        CurrentPage=page!;
        Deck.Content=CurrentPage;
        if(switching)PlayEnter(CurrentPage);
        recent.Remove(chat.Id);recent.AddFirst(chat.Id);
        if(!fresh)CurrentPage.OnReturn();
        FitRail();
        if(ActualWidth>0&&ActualWidth<1170)Sidebar.Visibility=Visibility.Collapsed;
        StudioStorage.Select(chat);
        RefreshRows();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>CurrentPage?.FocusInput()));
        while(pages.Count>5){
            var stale=recent.Reverse().FirstOrDefault(id=>id!=chat.Id&&!pages[id].Running&&!pages[id].Document.ReadError);
            if(stale==null)break;
            var old=pages[stale];
            if(!old.Commit())break;
            old.Shutdown();recent.Remove(stale);pages.Remove(stale);
        }
    }
    // 切换会话时只让消息区淡入并轻微上移；壁纸、顶栏和输入区保持不动，避免整页闪烁。
    // 系统关闭了界面动画时直接显示。
    private static void PlayEnter(StudioPage page)
    {
        foreach(var area in new FrameworkElement[]{page.Timeline,page.Welcome}){
            area.BeginAnimation(OpacityProperty,null);
            if(!SystemParameters.ClientAreaAnimation){area.Opacity=1;area.RenderTransform=Transform.Identity;continue;}
            var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
            var span=TimeSpan.FromMilliseconds(220);
            var shift=new TranslateTransform(0,12);
            area.RenderTransform=shift;
            area.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,span){EasingFunction=ease});
            var slide=new DoubleAnimation(12,0,span){EasingFunction=ease};
            slide.Completed+=(_,_)=>{if(area.RenderTransform==shift)area.RenderTransform=Transform.Identity;};
            shift.BeginAnimation(TranslateTransform.YProperty,slide);
        }
    }
    internal void RefreshRows()
    {
        if(CurrentPage==null)return;
        foreach(var open in pages.Values)open.SyncBusyUI();
        var query=Search.Text.Trim();
        Rows.Children.Clear();
        bool Match(StudioChat m)=>query.Length==0||m.ShortName().Contains(query,StringComparison.OrdinalIgnoreCase)||
            m.Project.Contains(query,StringComparison.OrdinalIgnoreCase);
        var docs=chats.Where(Match).OrderByDescending(m=>m.Updated).ToList();
        ChatCount.Text=chats.Count.ToString();
        int active=pages.Values.Count(p=>p.Running);
        bool issue=chats.Any(x=>x.ReadError)||readErrors>0;
        StorageStatus.Text=issue?"部分会话读写失败，原文件已保留":
            active>0?$"{active} 个会话运行中  ·  本机加密":"本机加密保存";
        StorageStatus.Foreground=Tone(issue?"#FFB491":"#AAB4CF");
        StorageStatus.ToolTip="只保存本工作台的会话，使用当前 Windows 用户加密";
        var target=new List<UIElement>();
        void Section(string name,IEnumerable<StudioChat> group)
        {
            var list=group.ToList();
            if(list.Count==0)return;
            if(!headings.TryGetValue(name,out var heading)){
                heading=Caption(name,"#7D88AC",11.5,true);
                heading.Margin=new Thickness(9,12,0,6);headings.Add(name,heading);
            }
            target.Add(heading);
            foreach(var doc in list)target.Add(ChatButton(doc));
        }
        Section("置顶",docs.Where(d=>d.Pinned));
        Section(query.Length==0?"最近":"搜索结果",docs.Where(d=>!d.Pinned));
        if(docs.Count==0){
            var none=Caption("没有找到匹配的会话","#8E98BA",12.5);none.Margin=new Thickness(9,14,0,0);target.Add(none);
        }
        // 只挪动位置变了的元素：原地不动的行保留过渡动画、焦点和鼠标捕获
        for(int i=0;i<target.Count;i++){
            if(i<Rows.Children.Count&&Rows.Children[i]==target[i])continue;
            Rows.Children.Remove(target[i]);Rows.Children.Insert(i,target[i]);
        }
        while(Rows.Children.Count>target.Count)Rows.Children.RemoveAt(Rows.Children.Count-1);
        foreach(var id in rows.Keys.Where(id=>chats.All(m=>m.Id!=id)).ToList())rows.Remove(id);
    }
    private sealed class ChatRow
    {
        public required Border Root,Accent;
        public required Button Main,More;
        public required TextBlock Name,Detail;
        public required SolidColorBrush Fill,Edge;
        public bool Hover,Selected;
        public Color FillTarget,EdgeTarget;
    }
    private static readonly Color RowClear=Color.FromArgb(0,0x22,0x2B,0x4C),RowHover=Color.FromRgb(0x16,0x1D,0x33),
        RowFill=Color.FromRgb(0x22,0x2B,0x4C),EdgeClear=Color.FromArgb(0,0x34,0x40,0x6E),EdgeFill=Color.FromRgb(0x34,0x40,0x6E);
    private static readonly Duration RowSpan=TimeSpan.FromMilliseconds(170);
    private string SelectedId=>pending??CurrentPage.Document.Id;
    // 按当前状态给一行上色；animate 为假，或系统关闭了界面动画时直接到位
    private void Paint(ChatRow row,bool animate)
    {
        bool selected=row.Root.Tag is string id&&id==SelectedId;
        animate&=SystemParameters.ClientAreaAnimation&&Rows.IsLoaded;
        var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
        void Shade(SolidColorBrush brush,Color to)
        {
            if(animate)brush.BeginAnimation(SolidColorBrush.ColorProperty,new ColorAnimation(to,RowSpan){EasingFunction=ease});
            else{brush.BeginAnimation(SolidColorBrush.ColorProperty,null);brush.Color=to;}
        }
        var fill=selected?RowFill:row.Hover?RowHover:RowClear;
        var edge=selected?EdgeFill:EdgeClear;
        if(fill!=row.FillTarget){row.FillTarget=fill;Shade(row.Fill,fill);}
        if(edge!=row.EdgeTarget){row.EdgeTarget=edge;Shade(row.Edge,edge);}
        if(selected!=row.Selected){
            row.Selected=selected;
            var scale=(ScaleTransform)row.Accent.RenderTransform;
            double to=selected?1:0;
            if(animate){
                row.Accent.BeginAnimation(OpacityProperty,new DoubleAnimation(to,RowSpan){EasingFunction=ease});
                scale.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(to,RowSpan){EasingFunction=ease});
            }else{
                row.Accent.BeginAnimation(OpacityProperty,null);row.Accent.Opacity=to;
                scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);scale.ScaleY=to;
            }
        }
        row.Name.Foreground=Tone(selected?"#FFFFFF":"#D3D9EE");
        row.Name.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
        row.More.Opacity=selected||row.Hover||row.More.IsKeyboardFocused||row.Main.IsKeyboardFocused?1:.45;
    }
    private void Highlight(string? id)
    {
        pending=id;
        foreach(var row in rows.Values)Paint(row,true);
    }
    private ChatRow CreateRow(StudioChat doc)
    {
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(30)});
        var meta=new StackPanel();
        var name=Caption("",size:13.5);
        var detail=Caption("",size:11.5);
        detail.Margin=new Thickness(0,3,0,0);meta.Children.Add(name);meta.Children.Add(detail);
        // 点击区域和焦点框都覆盖整行，“更多”按钮叠在右侧
        var main=new Button{Content=meta,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(10,7,32,8),
            Style=(Style)FindResource("Row")};
        AutomationProperties.SetAutomationId(main,"Chat-"+doc.Id);
        Grid.SetColumnSpan(main,2);grid.Children.Add(main);
        var more=new Button{Content="⋯",ToolTip="置顶、重命名或删除",FontSize=16,Padding=new Thickness(2),Foreground=Tone("#B4C0E2"),
            VerticalAlignment=VerticalAlignment.Center};
        Grid.SetColumn(more,1);grid.Children.Add(more);
        var accent=new Border{Width=3,CornerRadius=new CornerRadius(2),Margin=new Thickness(0,9,0,9),HorizontalAlignment=HorizontalAlignment.Left,
            Background=Tone("#8D97F2"),IsHitTestVisible=false,Opacity=0,RenderTransformOrigin=new Point(.5,.5),RenderTransform=new ScaleTransform(1,0)};
        Grid.SetColumnSpan(accent,2);grid.Children.Add(accent);
        var fill=new SolidColorBrush(RowClear);var edge=new SolidColorBrush(EdgeClear);
        var root=new Border{Tag=doc.Id,Background=fill,BorderBrush=edge,CornerRadius=new CornerRadius(10),
            BorderThickness=new Thickness(1),Child=grid,Margin=new Thickness(0,1,0,1)};
        var row=new ChatRow{Root=root,Accent=accent,Main=main,More=more,Name=name,Detail=detail,Fill=fill,Edge=edge,
            FillTarget=RowClear,EdgeTarget=EdgeClear};
        bool clicked=false;
        main.PreviewMouseLeftButtonDown+=(_,_)=>{clicked=false;Highlight(doc.Id);};
        // 按住后移出行外再松开不算点击，要把选中样式还回去
        main.LostMouseCapture+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
            if(!clicked&&pending==doc.Id)Highlight(null);
        }));
        main.Click+=(_,_)=>{
            clicked=true;Highlight(doc.Id);
            // 优先级低于渲染：先画出选中态，再创建和加载会话页面
            Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{if(pending==doc.Id)Select(doc);}));
        };
        root.MouseEnter+=(_,_)=>{row.Hover=true;Paint(row,true);};
        root.MouseLeave+=(_,_)=>{row.Hover=false;Paint(row,true);};
        main.GotKeyboardFocus+=(_,_)=>Paint(row,true);
        main.LostKeyboardFocus+=(_,_)=>Paint(row,true);
        more.GotKeyboardFocus+=(_,_)=>Paint(row,true);
        more.LostKeyboardFocus+=(_,_)=>Paint(row,true);
        more.Click+=(_,_)=>MenuFor(more,doc);
        main.PreviewMouseRightButtonUp+=(_,e)=>{e.Handled=true;MenuFor(more,doc);};
        return row;
    }
    private FrameworkElement ChatButton(StudioChat doc)
    {
        if(!rows.TryGetValue(doc.Id,out var row))rows.Add(doc.Id,row=CreateRow(doc));
        bool running=pages.TryGetValue(doc.Id,out var page)&&page.Running;
        row.Name.Text=doc.ShortName();
        string when=doc.Updated.LocalDateTime.Date==DateTime.Today?doc.Updated.ToLocalTime().ToString("HH:mm"):doc.Updated.ToLocalTime().ToString("MM/dd");
        bool asking=page?.QuestionCount>0;
        int queued=page?.QueuedCount??0;
        string flag=doc.ReadError?"保存失败":asking?$"● 等你回答 · {page!.QuestionCount}":running?"● 运行中"+(queued>0?$" · 排队 {queued}":""):
            queued>0?$"排队 {queued} · 已暂停":doc.Draft.Length!=0||doc.DraftImage!=null||doc.DraftImages.Length>0?"草稿":when;
        row.Detail.Text=flag+(doc.ProjectTitle==""?"":"  ·  "+doc.ProjectTitle);
        row.Detail.Foreground=Tone(asking?"#FFD58B":running?"#7FE1C9":doc.ReadError?"#FF897D":"#8590B3");
        row.Main.ToolTip=doc.ShortName()+(doc.Project!=""?"\n"+doc.Project:"");
        AutomationProperties.SetName(row.Main,doc.ShortName());
        AutomationProperties.SetName(row.More,"更多操作 "+doc.ShortName());
        // 新建的行先以未选中状态出现，再渐入到选中态
        Paint(row,true);
        return row.Root;
    }
    private void MenuFor(Button source,StudioChat doc)
    {
        if(menu!=null)menu.IsOpen=false;
        var options=new StackPanel{MinWidth=142};
        var pop=new Popup{PlacementTarget=source,StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Bottom,
            Child=new Border{Background=Tone("#161D30"),BorderBrush=Tone("#515F89"),BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(10),Padding=new Thickness(6),Child=options}};
        menu=pop;
        void Add(string label,Action act,bool danger=false)
        {
            var item=new Button{Content=label,Style=(Style)FindResource(typeof(Button)),HorizontalContentAlignment=HorizontalAlignment.Left,
                Foreground=Tone(danger?"#FF999F":"#EBF1FC")};
            item.Click+=(_,_)=>{pop.IsOpen=false;act();};options.Children.Add(item);
        }
        Add(doc.Pinned?"取消置顶":"置顶会话",()=>{doc.Pinned=!doc.Pinned;Persist(doc);});
        Add("重命名",()=>Rename(doc));
        Add("删除会话",()=>ConfirmDelete(doc),true);
        pop.IsOpen=true;
    }
    internal void Persist(StudioChat doc)
    {
        if(pages.TryGetValue(doc.Id,out var page))page.Commit();
        else try{StudioStorage.Save(doc);}catch{doc.ReadError=true;}
        RefreshRows();
    }
    private void Rename(StudioChat doc)
    {
        var (dialog,fields)=WorkspaceDialogs.Create(HostWindow,"重命名会话",400);
        var title=WorkspaceDialogs.TextField(fields,"会话名称",doc.ShortName());title.MaxLength=80;
        var submit=WorkspaceDialogs.Actions(dialog,fields,"保存");
        submit.Click+=(_,_)=>{if(title.Text.Trim()!="")dialog.DialogResult=true;};
        dialog.Loaded+=(_,_)=>{title.Focus();title.SelectAll();};
        if(dialog.ShowDialog()!=true)return;
        doc.Title=title.Text.Trim();doc.Named=true;Persist(doc);
    }
    private void ConfirmDelete(StudioChat doc)
    {
        if(pages.TryGetValue(doc.Id,out var page)&&page.Running){Select(doc);page.AlertBusy();return;}
        if(!WorkspaceDialogs.Confirm(HostWindow,"删除会话","确定删除「"+doc.ShortName()+"」及本工作台保存的对话和草稿吗？不会删除项目或 CLI 自身的记录。","删除","取消",true))return;
        try{StudioStorage.Remove(doc);}catch{WorkspaceDialogs.Alert(HostWindow,"删除失败","无法删除会话文件，已保留会话");return;}
        bool current=CurrentPage.Document==doc;
        if(page!=null){page.Shutdown();pages.Remove(doc.Id);recent.Remove(doc.Id);}
        chats.Remove(doc);
        if(current){
            CurrentPage=null!;
            if(chats.Count==0)CreateDocument();else Select(chats.OrderByDescending(d=>d.Updated).First());
        }
        RefreshRows();
    }
}
