using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace AIWorkspace;
public partial class StudioPage
{
    private const string ToolSource=StudioPlatform.ToolSource;
    private Popup? projectPopup;
    private static bool ProjectIsValid(string path)
    {
        try{
            return StudioMedia.Local(path)&&Directory.Exists(path)&&
                !String.Equals(Path.GetPathRoot(path),Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase);
        }catch{return false;}
    }
    private static string ProjectName(string path)=>ToolSource!=""&&path.Equals(ToolSource,StringComparison.OrdinalIgnoreCase)?
        "AI 工作区源码":Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
    private void ProjectCaption()
    {
        Project.Text=project==""?"选择项目":ProjectName(project);
        FolderButton.ToolTip=project==""?"选择一个工作目录":project;
        ShowMode();
    }
    private void SetExecution(bool direct)
    {
        ApplyAccess(direct?StudioAccess.Assisted:StudioAccess.ReadOnly);
    }
    private bool SelectProject(string folder)
    {
        if(busy)return false;
        if(projectPopup!=null)projectPopup.IsOpen=false;
        if(folder!=""&&!ProjectIsValid(folder)){Tell("请选择可用的本机文件夹，不能选择整个磁盘",true);return false;}
        var selected=folder==""?"":Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if(string.Equals(project,selected,StringComparison.OrdinalIgnoreCase)){
            if(selected==""&&FullAccess)ApplyAccess(StudioAccess.ReadOnly);
            ProjectNudge.Visibility=Visibility.Collapsed;
            Prompt.Focus();
            return true;
        }else{
            if(project!=""&&(Document.Records.Count>0||Prompt.Text.Length>0||attachments.Count>0)){
                Host.CreateDocument(selected);
                Host.CurrentPage.SetExecution(selected!="");
                Host.CurrentPage.Prompt.Focus();
                return false;
            }
            project=selected;
            Document.Workers.Clear();
            Document.ApprovedOperations.Clear();
        }
        SetExecution(selected!="");
        Tell(edit?"已选择 "+ProjectName(project)+"   ·   可直接执行":"当前不在项目中工作");
        Prompt.Focus();
        return true;
    }
    private bool PickFolder()
    {
        var dialog=new OpenFolderDialog{Title="选择已有文件夹或新建文件夹作为项目",Multiselect=false};
        if(ProjectIsValid(project))dialog.InitialDirectory=project;
        return dialog.ShowDialog(Host.HostWindow)==true&&SelectProject(dialog.FolderName);
    }
    private void ToggleAccess(object sender,RoutedEventArgs e)
    {
        if(busy)return;
        if(!ProjectIsValid(project)&&!FullAccess){ChooseFolder(sender,e);return;}
        SetExecution(!edit);
        Tell(edit?"已允许在选定项目内实际修改和验证":"已切换为只读规划");
    }
    private IEnumerable<string> ProjectChoices(string query)
    {
        return Host.Chats.OrderByDescending(c=>c.Updated).Select(c=>c.Project)
            .Prepend(project).Append(ToolSource).Where(p=>p!="").Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(p=>p.Contains(query,StringComparison.OrdinalIgnoreCase)||ProjectName(p).Contains(query,StringComparison.OrdinalIgnoreCase));
    }
    private void ChooseFolder(object sender,RoutedEventArgs e)
    {
        if(busy)return;
        if(projectPopup!=null)projectPopup.IsOpen=false;
        var pane=new StackPanel{Width=272,Margin=new Thickness(6)};
        var anchor=sender as Button??FolderButton;
        bool below=anchor==FolderButton;
        var panel=new Border{Child=pane,CornerRadius=new CornerRadius(16),Background=Tone("#FC161C30"),
            BorderBrush=Tone("#3A4570"),BorderThickness=new Thickness(1),Padding=new Thickness(1)};
        var menu=new Popup{PlacementTarget=anchor,Child=panel,StaysOpen=false,AllowsTransparency=true,
            Placement=below?PlacementMode.Bottom:PlacementMode.Top,VerticalOffset=below?6:-6};
        projectPopup=menu;
        KeyboardNavigation.SetTabNavigation(panel,KeyboardNavigationMode.Cycle);
        var rowStyle=(Style)FindResource("ProjectMenuItem");
        var searchLine=new DockPanel{Margin=new Thickness(9,6,8,10)};
        searchLine.Children.Add(new TextBlock{Text="\uE721",FontFamily=new FontFamily("Segoe Fluent Icons"),FontSize=13,VerticalAlignment=VerticalAlignment.Center,Foreground=Tone("#8E98BA"),Margin=new Thickness(1,0,7,0)});
        var layer=new Grid();var placeholder=LabelText("搜索项目",13,"#7F89AA");placeholder.IsHitTestVisible=false;
        var search=new TextBox{Background=Brushes.Transparent,Foreground=Brushes.White,BorderThickness=new Thickness(0),Padding=new Thickness(0),CaretBrush=Brushes.White,FontSize=13.5};
        AutomationProperties.SetName(search,"搜索项目");layer.Children.Add(placeholder);layer.Children.Add(search);
        searchLine.Children.Add(layer);pane.Children.Add(searchLine);
        void Line()=>pane.Children.Add(new Border{Background=Tone("#2C3554"),Height=1,Margin=new Thickness(7,2,7,4)});
        Line();
        var list=new StackPanel();
        pane.Children.Add(new ScrollViewer{Content=list,MaxHeight=Math.Max(110,Math.Min(270,Host.ActualHeight*.4)),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        Line();
        Button Row(string icon,string label,string? detail,bool selected,Action action){
            var bar=new DockPanel();
            var glyph=new TextBlock{Text=icon,FontFamily=new FontFamily("Segoe Fluent Icons"),FontSize=13,Margin=new Thickness(0,2,9,0),Foreground=Tone("#B2BCDF"),VerticalAlignment=VerticalAlignment.Center};
            bar.Children.Add(glyph);
            if(selected){var tick=LabelText("✓",14,"#F6F7FF");DockPanel.SetDock(tick,Dock.Right);bar.Children.Add(tick);}
            var title=new StackPanel();
            var text=LabelText(label,13.5,"#F6F7FF",selected);text.TextTrimming=TextTrimming.CharacterEllipsis;title.Children.Add(text);
            if(detail!=null){var note=LabelText(detail,11,"#8F99BA");note.TextTrimming=TextTrimming.CharacterEllipsis;note.Margin=new Thickness(0,2,0,0);title.Children.Add(note);}
            bar.Children.Add(title);
            var button=new Button{Content=bar,Padding=new Thickness(9,6,9,6),BorderThickness=new Thickness(0),
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Style=rowStyle,ToolTip=detail??label};
            if(detail==null)button.ToolTip=label=="新建项目"?"选择已有文件夹，或在窗口中创建文件夹":"不绑定项目，仍可只读排查本机相关文件";
            AutomationProperties.SetName(button,label);button.Click+=(_,_)=>{menu.IsOpen=false;action();};return button;
        }
        void Refresh(){
            var query=search.Text.Trim();
            placeholder.Visibility=query==""?Visibility.Visible:Visibility.Collapsed;
            list.Children.Clear();
            foreach(string path in ProjectChoices(query))list.Children.Add(Row("\uE8B7",ProjectName(path),path,
                path.Equals(project,StringComparison.OrdinalIgnoreCase),()=>SelectProject(path)));
            if(list.Children.Count==0){var empty=LabelText("未找到项目",13,"#8F99BA");empty.Margin=new Thickness(9,10,8,11);list.Children.Add(empty);}
        }
        pane.Children.Add(Row("\uE710","新建项目",null,false,()=>PickFolder()));
        pane.Children.Add(Row("\uE711","不在项目中工作",null,project=="",()=>SelectProject("")));
        search.TextChanged+=(_,_)=>Refresh();
        panel.PreviewKeyDown+=(_,k)=>{
            if(k.Key is Key.ImeProcessed or Key.DeadCharProcessed)return;
            if(k.Key is Key.Down or Key.Up){
                UIElement[] rows=[search,..list.Children.OfType<Button>(),..pane.Children.OfType<Button>()];
                int index=Array.FindIndex(rows,x=>x.IsKeyboardFocused);
                int delta=k.Key==Key.Down?1:-1;
                var next=rows[(Math.Max(0,index)+delta+rows.Length)%rows.Length];
                next.Focus();if(next is FrameworkElement element)element.BringIntoView();
                k.Handled=true;return;
            }
            if(k.Key==Key.Escape){menu.IsOpen=false;k.Handled=true;Prompt.Focus();}
            else if(k.Key==Key.Enter&&search.IsKeyboardFocused&&search.Text.Trim().Length>0&&list.Children.OfType<Button>().FirstOrDefault() is {} first){
                k.Handled=true;first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        };
        Refresh();
        menu.Opened+=(_,_)=>search.Focus();
        menu.IsOpen=true;
    }

    private static bool RequestsChanges(string text)
    {
        if(Regex.IsMatch(text,@"只(?:看|读|需分析|要方案|做规划)|先不(?:动|改)|不要(?:改|动)|怎么|如何|能不能|是否|建议|设计规划|先规划|仅规划|解释|只讨论"))return false;
        return Regex.IsMatch(text,@"(帮我|麻烦|请你|直接|现在|开始|去|把|给我|请|继续|实际|^).{0,32}(修复|修一?下|改一?下|改成|改掉|改好|改完|改代码|改文件|修改|调整|美化|实现|落地|开发|编写|写入|创建|新增|添加|加上|做一个|做成|优化|重构|运行测试|执行|应用到|更新到|打包|编译)|^按.{0,24}(?:方案|计划).{0,12}(做|改|执行|落地)|^(?:fix|implement|edit|build|create|refactor|update)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    }
    private async void PlanOnceClick(object sender,RoutedEventArgs e)
    {
        if(busy)return;
        ProjectNudge.Visibility=Visibility.Collapsed;
        await SubmitAsync(true);
    }
}
