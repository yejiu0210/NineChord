using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace AIWorkspace;

internal partial class StudioPreferences : Window
{
    internal readonly List<(Grid Row,TextBox Role,WrapPanel Options)> MemberRows=new();

    internal StudioPreferences(Window owner)
    {
        InitializeComponent();
        Owner=owner;
        Resources.MergedDictionaries.Add(owner.Resources);
        WorkspaceDialogs.EnableDarkTitleBar(this);
        MaxHeight=SystemParameters.WorkArea.Height-20;
        MaxWidth=SystemParameters.WorkArea.Width-20;
        Width=Math.Min(Width,Math.Max(MinWidth,owner.ActualWidth-24));
    }

    private void Reflow(object sender,SizeChangedEventArgs e)
    {
        double width=e.NewSize.Width;
        bool narrow=width<665;
        Columns.Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
        Preview.Width=Math.Clamp(width-278,155,550);
        Preview.Opacity=width<470?.42:1;
        foreach(var (row,role,options) in MemberRows){
            row.ColumnDefinitions[0].Width=narrow?new GridLength(154):HeaderGrid.ColumnDefinitions[0].Width;
            row.ColumnDefinitions[2].Width=narrow?new GridLength(0):HeaderGrid.ColumnDefinitions[2].Width;
            role.Margin=new Thickness(0,0,narrow?0:18,0);
            Grid.SetColumn(options,narrow?0:2);
            Grid.SetColumnSpan(options,narrow?3:1);
            Grid.SetRow(options,narrow?1:0);
            options.Margin=new Thickness(0,narrow?8:0,0,0);
        }
    }
}

public partial class StudioPage
{
    private void Customize(object sender,RoutedEventArgs e)
    {
        if(busy)return;
        var dialog=CreatePreferences(Host.HostWindow,theme,leadAlias,reviewAlias,draft=>{
            draft.Save();
            theme=draft;
        });
        if(dialog.ShowDialog()==true){
            ReloadStyle();ShowRoles();Changed();
            Tell("已保存，新消息使用更新后的设置");
        }
    }

    private static StudioPreferences CreatePreferences(Window owner,StudioStyle theme,string leader,string reviewer,Action<StudioStyle> save)
    {
        var dialog=new StudioPreferences(owner);
        var draft=theme.Copy();
        var error=dialog.Error;
        void DrawBackground()
        {
            var bg=StudioMedia.Wallpaper(draft);
            dialog.Preview.Background=bg is null?Tone("#1E2539"):new ImageBrush(bg){
                Stretch=Stretch.UniformToFill,
                Viewbox=draft.Wallpaper.Length==0&&bg.PixelWidth>bg.PixelHeight?new Rect(0,.2,1,.8):new Rect(0,0,1,1)
            };
            dialog.Current.Text=bg==null?"暂无可用壁纸":StudioPlatform.UseWallpaper(draft.Wallpaper)&&draft.Wallpaper is "" or ":system"?"跟随 Windows 壁纸":"使用自选图片";
        }
        string? PickImage(string title)
        {
            var path=StudioMedia.Pick(dialog,title);
            if(path==null)return null;
            if(StudioMedia.Bitmap(path,80)==null){error.Text="请选择可读取的本机图片";return null;}
            error.Text="";
            return path;
        }
        DrawBackground();
        dialog.Choose.Click+=(_,_)=>{
            if(PickImage("选择工作台背景") is not { } path)return;
            draft=draft with{Wallpaper=path};DrawBackground();
        };
        dialog.SystemWallpaper.Click+=(_,_)=>{
            draft=draft with{Wallpaper=StudioPlatform.UseWallpaper("")?"":":system"};DrawBackground();error.Text="";
        };

        var entries=new List<(Member Member,TextBox Role,Dictionary<string,CheckBox> Options)>();
        foreach(var m in CollaborationEngine.Team){
            var item=draft.Get(m);
            var line=new Grid();
            line.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            line.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            foreach(var column in dialog.HeaderGrid.ColumnDefinitions)
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=column.Width});
            var identity=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            var avatar=new Button{Padding=new Thickness(0),Height=50,Width=50,Background=Brushes.Transparent,
                BorderBrush=Brushes.Transparent,ToolTip="更换 "+m.Title+" 头像"};
            AutomationProperties.SetName(avatar,"更换 "+m.Title+" 头像");
            void DrawAvatar()=>avatar.Content=Portrait(m,48,StudioMedia.Portrait(m,draft));
            DrawAvatar();
            avatar.Click+=(_,_)=>{
                if(PickImage("更换 "+m.Title+" 头像") is not { } path)return;
                draft.Avatars[m.Key]=path;
                DrawAvatar();
            };
            identity.Children.Add(avatar);
            var left=new StackPanel{Margin=new Thickness(11,0,0,0),VerticalAlignment=VerticalAlignment.Center};
            left.Children.Add(LabelText(m.Title,14.5,m.Color,true));
            var reset=new Button{Height=23,Padding=new Thickness(4,0,4,0),FontSize=12,Margin=new Thickness(-4,2,0,0),
                Background=Brushes.Transparent,BorderBrush=Brushes.Transparent,Foreground=Tone("#AAB7D4"),
                HorizontalAlignment=HorizontalAlignment.Left,Content="还原头像"};
            AutomationProperties.SetName(reset,"还原 "+m.Title+" 头像");
            reset.Click+=(_,_)=>{draft.Avatars.Remove(m.Key);DrawAvatar();error.Text="";};
            left.Children.Add(reset);
            identity.Children.Add(left);
            line.Children.Add(identity);

            var role=new TextBox{Text=item.Role,MaxLength=40,VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(0,0,18,0),ToolTip="并行分工，留空使用默认分工"};
            AutomationProperties.SetName(role,m.Title+" 并行分工");
            Grid.SetColumn(role,1);line.Children.Add(role);
            var options=new Dictionary<string,CheckBox>();
            var optionPanel=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
            foreach(var model in StudioModels.All.Where(s=>s.Key==m.Key)){
                var name=StudioModels.Pretty(model.Alias);
                var box=new CheckBox{Content=name.Split('-',2)[1],Foreground=Tone(m.Color),ToolTip=name,
                    IsChecked=StudioModels.Allowed(item).Any(x=>x.Alias==model.Alias)};
                AutomationProperties.SetName(box,name+" 可用");
                box.Click+=(_,_)=>error.Text="";
                options[model.Alias]=box;optionPanel.Children.Add(box);
            }
            Grid.SetColumn(optionPanel,2);line.Children.Add(optionPanel);
            dialog.MemberRows.Add((line,role,optionPanel));
            dialog.Rows.Children.Add(new Border{Child=line,Padding=new Thickness(16,11,16,11),
                BorderBrush=Tone("#29334C"),BorderThickness=new Thickness(0,entries.Count==0?0:1,0,0)});
            entries.Add((m,role,options));
        }
        dialog.Save.Click+=(_,_)=>{
            var choices=entries.SelectMany(e=>e.Options.Where(p=>p.Value.IsChecked==true).Select(p=>p.Key)).ToHashSet();
            foreach(var entry in entries){
                if(!entry.Options.Keys.Any(choices.Contains)){
                    error.Text="请为 "+entry.Member.Title+" 至少保留一个模型";
                    entry.Options.Values.First().Focus();return;
                }
            }
            if(!choices.Any(StudioModels.CanLead)){error.Text="请至少启用一个可担任指挥的模型";return;}
            if((leader!=""&&!choices.Contains(leader))||(reviewer!=""&&!choices.Contains(reviewer))){
                error.Text="请先切换当前指挥或验收模型，再取消勾选";return;
            }
            // 所有选项通过校验后再更新草稿，避免一次失败的保存清除原来的固定型号。
            foreach(var entry in entries){
                var models=entry.Options.Keys.Where(choices.Contains).ToArray();
                string profile=StudioStyle.Profile(entry.Member);
                draft.Availability[profile]=models;
                if(draft.Models.TryGetValue(profile,out var pin)&&!models.Contains(pin))draft.Models.Remove(profile);
                draft.Roles[entry.Member.Key]=entry.Role.Text.Trim();
            }
            try{save(draft);}
            catch(Exception ex){error.Text=ex.Message;return;}
            dialog.DialogResult=true;
        };
        return dialog;
    }
}
