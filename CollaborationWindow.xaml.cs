using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AIWorkspace;

public partial class StudioPage : UserControl
{
    private StudioStyle theme=StudioStyle.Load();
    private Member[] roster=[];
    private readonly Dictionary<string,ImageBrush?> photos=new();
    private readonly HashSet<string> enabled=["codex","claude"];
    private readonly Dictionary<string,string> histories=new();
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? run;
    private string project="";
    private readonly List<StudioPhoto> attachments=new();
    private bool busy,relay,edit,closed,composing;
    private const string SendKeys="Enter 发送 · Shift + Enter 换行";
    private long tokens,cached;
    private readonly Func<CancellationToken,Task<bool>> preflight;
    private readonly Func<StudioRequest,IProgress<StudioEvent>,CancellationToken,Task> execute=CollaborationEngine.RunAsync;

    internal StudioPage(StudioWorkspace host, StudioChat doc)
    {
        Host=host;Document=doc;preflight=CheckAsync;
        InitializeComponent();
        AllowDrop=true;
        PreviewDragOver+=DragPictures;
        PreviewDrop+=DropPictures;
        TextCompositionManager.AddPreviewTextInputStartHandler(Prompt,(_,e)=>composing=e.TextComposition.CompositionText.Length>0);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(Prompt,(_,e)=>composing=e.TextComposition.CompositionText.Length>0);
        Prompt.AddHandler(TextCompositionManager.PreviewTextInputEvent,new TextCompositionEventHandler((_,_)=>composing=false),true);
        Prompt.LostKeyboardFocus+=(_,_)=>composing=false;
        RestoreSelection();
        RestoreChatSelection();
#if !AIWORKSPACE_DESKTOP
        ConfigureDefaults();
#endif
        ReloadStyle();ShowRoles();RefreshUsage();ShowMode();
        RestoreDocument();
        RefreshQueueUI();
        SizeChanged+=(_,_)=>FitComposer();
        Loaded+=async (_,_)=>{
            if(closed)return;
            FocusInput();
            if(!busy&&!checkedOnce){checkedOnce=true;await CheckAsync(lifetime.Token);}
        };
        InitializeQuotaRefresh();
        InitializeQuotaCards();
        saveDelay.Tick+=(_,_)=>{saveDelay.Stop();Commit();Host.RefreshRows();};
    }

    private void Tell(string text,bool error=false)
    {
        Notice.Text=text.ReplaceLineEndings(" ");Notice.ToolTip=text;
        if(pending?.Meta is { } info&&!error)info.Text="待发送   ·   "+Notice.Text+"   ·   "+pending.At;
        Notice.Foreground=Tone(error?"#FFAF97":"#BCC5E3");
    }

    private void ReloadStyle()
    {
        try{roster=CollaborationEngine.Team.Select(theme.Get).ToArray();}
        catch(InvalidOperationException){theme=StudioStyle.Standard();roster=CollaborationEngine.Team.Select(theme.Get).ToArray();}
        accountSignature=AccountsSignature();RecheckSeats();
        foreach(var m in roster)photos[m.Key]=StudioMedia.Portrait(m,theme);
        Backdrop.Source=StudioMedia.Wallpaper(theme);
        RenderOptions.SetBitmapScalingMode(Backdrop,BitmapScalingMode.HighQuality);
        RenderMembers();
    }

    private void RenderMembers()
    {
        Chips.Children.Clear();Members.Children.Clear();
        foreach(var m in roster){
            bool active=enabled.Contains(m.Key);
            foreach(bool small in new[]{true,false}){
                var button=new Button{
                    Padding=small?new Thickness(7,3,9,3):new Thickness(16,16,14,16),
                    Margin=small?new Thickness(0,0,7,0):new Thickness(7),
                    Content=Tile(m,active,small),
                    HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    IsEnabled=!busy,
                    BorderBrush=Tone(active?"#90"+m.Color[1..]:"#2E3756"),
                    Background=Tone(!active?"#E6121729":m.Key switch {
                        "codex"=>"#F01E2747","claude"=>"#F02D2433",_=>"#F0132D38"}),
                    ToolTip=m.Brief+"\n"+(m.Model==""?"跟随 CLI":m.Model)+"  ·  @"+m.Key+
                        (m.Key=="agy"?" 或 @gemini":"")+"\n"+(active?"点击移出本轮":"点击加入本轮")};
                AutomationProperties.SetName(button,m.Title+(active?" 已选择":" 未选择"));
                button.Click+=(_,_)=>{
                    if(busy)return;
                    if(!enabled.Remove(m.Key))enabled.Add(m.Key);
                    RenderMembers();ShowMode();SaveSelection();Prompt.Focus();
                };
                if(small)Chips.Children.Add(MemberChip(m,active,button));else Members.Children.Add(button);
            }
        }
    }

    private void FitComposer()
    {
        bool tight=ActualWidth<1240;
        if(tight==compact)return;
        compact=tight;
        // 窄窗口时顶栏次要按钮只保留图标，避免挤压项目名称
        PreferencesLabel.Visibility=NewChatLabel.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        RenderMembers();RefreshUsage();ShowRoles();
        if(compact)Mode.Content=relay?"接力 ⇄":"并行 ⇄";
        else Mode.Content=relay?"顺序接力  ⇄":"并行分工  ⇄";
    }

    // 用量统计放不下完整文字时整体隐藏，避免只剩一个省略号；完整数字仍在悬停提示里
    private void TotalsResized(object sender,SizeChangedEventArgs e)=>FitTotals();
    private void FitTotals()
    {
        if(Totals.Text.Length==0){Totals.Opacity=1;return;}
        var full=new FormattedText(Totals.Text,System.Globalization.CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,
            new Typeface(Totals.FontFamily,Totals.FontStyle,Totals.FontWeight,Totals.FontStretch),Totals.FontSize,Brushes.White,
            VisualTreeHelper.GetDpi(Totals).PixelsPerDip).WidthIncludingTrailingWhitespace;
        bool fits=Totals.ActualWidth+0.5>=Math.Min(full,Totals.MaxWidth);
        Totals.Opacity=fits?1:0;Totals.IsHitTestVisible=fits;
    }

    private void ToggleMode(object sender,RoutedEventArgs e)
    {
        if(busy)return;
        relay=!relay;ShowMode();SaveSelection();
    }
    private void ShowMode()
    {
        Mode.Content=compact?(relay?"接力 ⇄":"并行 ⇄"):(relay?"顺序接力  ⇄":"并行分工  ⇄");
        Mode.ToolTip=relay?"按交接顺序依次执行，点击切回并行":"没有依赖的任务并行执行，有依赖的任务等前置任务完成后再开始。点击切换为顺序接力";
        ShowAccess();
    }
    private void RecipientHint()
    {
        if(!IsInitialized || busy || Notice==null)return;
        try {
            var keys=StudioModels.Recipients(Prompt.Text,roster,enabled);
            if(OneTarget(Prompt.Text,keys)){
                var member=keys[0];
                var link=BindingFor(member,Prompt.Text,CollaborationEngine.Account(member.Key),true);
                var name=StudioCoordination.Name(ActualMember(member,link));
                Tell((link==null?"直发 ":"追问 ")+name+"   ·   Enter 发送");
                Send.ToolTip=SendKeys+"\n仅发给 "+name+"，跳过指挥分工、互聊与验收";
            }else{
                Tell(Prompt.Text.Length==0?SendKeys:"先交给指挥   ·   Enter 发送");
                Send.ToolTip=SendKeys+"\n先由 "+StudioModels.Pretty(leadAlias)+" 判断是否需要分工。\n"+(quotaChoice?"在可用型号中按任务与额度选型。":"按已设定的型号分工。")+
                    (discuss?"成员有问题时会额外答疑。":"")+(delegateSmall?"\n按需增加只读子任务，结果由原成员一次汇总。":"");
            }
        }catch(Exception ex){Tell(ex.Message,true);}
    }
    private void NewClick(object sender,RoutedEventArgs e)=>Host.CreateDocument();
    private void PromptChanged(object sender,TextChangedEventArgs e)
    {
        if(Hint==null||Prompt==null)return;
        Hint.Visibility=Prompt.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        if(!busy&&ProjectNudge!=null)ProjectNudge.Visibility=Visibility.Collapsed;
        RecipientHint();
        if(!restoring){Changed();UpdatePicker();}
    }
    private async void InputKey(object sender,KeyEventArgs e)=>await ProcessKeyAsync(e,Keyboard.Modifiers);
    private async Task ProcessKeyAsync(KeyEventArgs e,ModifierKeys modifiers)
    {
        if(e.Handled||composing||e.Key is Key.ImeProcessed or Key.DeadCharProcessed)return;
        if(e.Key==Key.Enter&&e.IsRepeat&&modifiers is ModifierKeys.None or ModifierKeys.Control){
            e.Handled=true;return;
        }
        if(HandlePicker(e,modifiers))return;
        if(e.Key==Key.Enter){
            if(modifiers==ModifierKeys.Shift){
                e.Handled=true;
                if(Prompt.IsReadOnly)return;
                var start=Prompt.SelectionStart;
                if(Prompt.MaxLength>0&&Prompt.Text.Length-Prompt.SelectionLength+Environment.NewLine.Length>Prompt.MaxLength)return;
                Prompt.SelectedText=Environment.NewLine;
                Prompt.Select(start+Environment.NewLine.Length,0);
                return;
            }
            if(modifiers is ModifierKeys.None or ModifierKeys.Control){
                e.Handled=true;
                if(Prompt.IsReadOnly)return;
                // 工作中 Enter 加入队列，Ctrl + Enter 排队后立即直接发送；空闲时两者都是正常发送
                if(modifiers==ModifierKeys.Control&&busy)await SubmitNowAsync();
                else await SubmitAsync();
            }
            return;
        }
        if(modifiers!=ModifierKeys.Control)return;
        if(e.Key==Key.V&&!Prompt.IsReadOnly){
            try{
                if(Clipboard.ContainsFileDropList()&&Clipboard.GetFileDropList().Cast<string>().Where(IsPicturePath).ToArray() is {Length:>0} files){
                    e.Handled=true;AppendFiles(files);
                }else if(Clipboard.ContainsImage()&&Clipboard.GetImage() is BitmapSource img){
                    e.Handled=true;SetImage(img,"粘贴的图片");
                }
            }catch(Exception ex){Tell("无法粘贴图片，"+ex.Message,true);}
        }
    }

    private void StopClick(object sender,RoutedEventArgs e)
    {
        Stop.IsEnabled=false;Tell("正在中断本轮任务…");run?.Cancel();
        RefreshQueueUI();
    }
    private async void SendClick(object sender,RoutedEventArgs e)=>await SubmitAsync();
}
