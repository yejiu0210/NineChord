using Microsoft.Win32;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace AIWorkspace;

internal sealed record StudioStyle(string Wallpaper, Dictionary<string, string> Avatars,
    Dictionary<string, string> Roles, Dictionary<string,string> Models)
{
    public Dictionary<string,string[]> Availability {get;init;}=new();
    public StudioStyle Copy() => new(Wallpaper,new(Avatars),new(Roles),new(Models)){Availability=new(Availability)};
    public static string Profile(Member m)=>m.Key+":"+CollaborationEngine.Account(m.Key);
    public static StudioStyle Standard() => new("",new(),new(),new());

    public static StudioStyle Load()
    {
        try
        {
            var file=Path.Combine(StudioMedia.Home,"appearance.json");
            if (File.Exists(file) && new FileInfo(file).Length<64000 &&
                JsonSerializer.Deserialize<StudioStyle>(File.ReadAllText(file)) is
                    { Wallpaper:not null, Avatars:not null, Roles:not null, Models:not null, Availability:not null } theme)
                return theme;
        }
        catch (Exception) { }
        return Standard();
    }
    public void Save()
    {
        Directory.CreateDirectory(StudioMedia.Home);
        var file=Path.Combine(StudioMedia.Home,"appearance.json");
        var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllText(tmp,JsonSerializer.Serialize(this,new JsonSerializerOptions{WriteIndented=true}));
            File.Move(tmp,file,true);
        } finally { if(File.Exists(tmp))File.Delete(tmp); }
    }
    public Member Get(Member m)
    {
        var role=Roles.GetValueOrDefault(m.Key)?.Trim();
        var index=Profile(m);
        var chosen=Models.GetValueOrDefault(index)?.Trim();
        var checkedNames=Availability.GetValueOrDefault(index);
        var allowed=StudioModels.All.Where(x=>x.Key==m.Key&&(checkedNames==null||checkedNames.Contains(x.Alias))).ToArray();
        if(allowed.Length==0)throw new InvalidOperationException("请给 "+m.Title+" 勾选至少一种可用型号");
        var selected=allowed.FirstOrDefault(x=>x.Alias==chosen);
        var active=selected??allowed.FirstOrDefault(x=>x.Alias==m.Model)??allowed[0];
        return active.Apply(m with {
            Role=string.IsNullOrEmpty(role)?m.Role:role,
            Brief=string.IsNullOrEmpty(role)||role==m.Role?m.Brief:"负责"+role+"。",
            AvailableAliases=allowed.Select(x=>x.Alias).ToArray()
        }) with{Pinned=selected!=null};
    }
}

internal static class StudioMedia
{
    internal static string Home=>StudioPlatform.Home;
    internal const int ImageLimit=5*1024*1024;
    internal const int MaxImages=20,TotalImageLimit=20*1024*1024;
    internal static void ValidatePictures(int count,long bytes)
    {
        if(count>MaxImages||bytes>TotalImageLimit)
            throw new InvalidOperationException($"每条最多 {MaxImages} 张图片，处理后合计不超过 {TotalImageLimit/1024/1024} MB，已保留原有附件");
    }
    public static bool Local(string? name)
    {
        try {
            if(string.IsNullOrWhiteSpace(name) || !Path.IsPathFullyQualified(name) ||
                !char.IsAsciiLetter(name[0]) || name[1]!=':' || name[2]!='\\')return false;
            var root=Path.GetPathRoot(name);
            return !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType is DriveType.Fixed or DriveType.Removable;
        }catch{return false;}
    }
    public static string CurrentWallpaper()
    {
        try {
            using var key=Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            if(key?.GetValue("Wallpaper") is string wall && Local(wall) && File.Exists(wall))return wall;
        } catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft","Windows","Themes","TranscodedWallpaper");
    }
    private static readonly Dictionary<(string Path,int Width,long Stamp),WeakReference<BitmapSource>> Bitmaps=new();
    public static BitmapSource? Bitmap(string? path,int maximum)
    {
        try {
            if(!Local(path)||!File.Exists(path)||new FileInfo(path!).Length>64*1024*1024)return null;
            var key=(path!,maximum,File.GetLastWriteTimeUtc(path!).Ticks);
            if(Bitmaps.TryGetValue(key,out var value)&&value.TryGetTarget(out var previous))return previous;
            using var file=File.Open(path!,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var decoder=BitmapDecoder.Create(file,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
            var frame=decoder.Frames[0];
            int w=frame.PixelWidth,h=frame.PixelHeight;
            if((long)w*h>90000000 || Math.Min(w,h)<1)return null;
            file.Position=0;
            var image=new BitmapImage();
            image.BeginInit();
            image.CacheOption=BitmapCacheOption.OnLoad;
            image.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
            image.StreamSource=file;
            if (w>=h && w>maximum) image.DecodePixelWidth=maximum;
            else if (h>maximum)image.DecodePixelHeight=maximum;
            image.EndInit();image.Freeze();
            if(Bitmaps.Count>40)Bitmaps.Clear();
            Bitmaps[key]=new WeakReference<BitmapSource>(image);
            return image;
        } catch { return null; }
    }

    public static BitmapSource? Wallpaper(StudioStyle style) =>
        Bitmap(style.Wallpaper,2560)??(StudioPlatform.UseWallpaper(style.Wallpaper)?Bitmap(CurrentWallpaper(),2560):null);

    public static ImageBrush? Portrait(Member m,StudioStyle style)
    {
        var bitmap=Bitmap(style.Avatars.GetValueOrDefault(m.Key),900);
        bool original=bitmap is null;
        if (original) bitmap=Bitmap(Path.Combine(Home,"Portraits",m.Portrait+"-1024.png"),1024)
            ??Bitmap(Path.Combine(Home,"Portraits",m.Portrait+".png"),512);
        if(bitmap is null)return null;
        var brush=new ImageBrush(bitmap){Stretch=Stretch.UniformToFill,AlignmentX=AlignmentX.Center,AlignmentY=AlignmentY.Center};
        if(original){
            brush.ViewboxUnits=BrushMappingMode.RelativeToBoundingBox;
            brush.Viewbox=m.Key switch
            {
                "codex"=>new Rect(.352,.004,.276,.276),
                "claude"=>new Rect(.396,.002,.225,.225),
                _=>new Rect(.374,.035,.245,.245)
            };
        }
        brush.Freeze();
        return brush;
    }

    public static string? Pick(Window window,string title)
    {
        var dialog=new OpenFileDialog{Title=title,Filter="图片|*.jpg;*.jpeg;*.png;*.bmp;*.webp",CheckFileExists=true,Multiselect=false};
        return dialog.ShowDialog(window)==true?dialog.FileName:null;
    }

    public static byte[] ToPng(BitmapSource bitmap)
    {
        if((long)bitmap.PixelWidth*bitmap.PixelHeight>90000000)throw new InvalidOperationException("图片分辨率太高，请缩小后再试");
        double zoom=Math.Min(1d,Math.Min(2400d/Math.Max(bitmap.PixelHeight,bitmap.PixelWidth),
            Math.Sqrt(4200000d/bitmap.PixelWidth/bitmap.PixelHeight)));
        for(int pass=0;pass<4;pass++){
            BitmapSource scaled=zoom>=1?bitmap:new TransformedBitmap(bitmap,new ScaleTransform(zoom,zoom));
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(scaled));
            using var stream=new MemoryStream();
            png.Save(stream);
            if(stream.Length<=ImageLimit)return stream.ToArray();
            zoom*=.76;
        }
        throw new InvalidOperationException("图片过大，请换一张更小的图片");
    }

    internal static BitmapSource Thumbnail(byte[] data)
    {
        using var stream=new MemoryStream(data);
        var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
        int w=frame.PixelWidth,h=frame.PixelHeight;
        stream.Position=0;
        var bmp=new BitmapImage();
        bmp.BeginInit();bmp.CacheOption=BitmapCacheOption.OnLoad;bmp.StreamSource=stream;
        if(w>=h)bmp.DecodePixelWidth=Math.Min(w,260);else bmp.DecodePixelHeight=Math.Min(h,260);
        bmp.EndInit();bmp.Freeze();
        return bmp;
    }
}

public partial class StudioPage
{
    static SolidColorBrush Tone(string code)
    {
        var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(code));
        brush.Freeze();
        return brush;
    }
    static TextBlock LabelText(string s,double size=14,string color="#F5F6FF",bool bold=false) =>
        new(){Text=s,FontSize=size,Foreground=Tone(color),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
            VerticalAlignment=VerticalAlignment.Center};
    static Border Badge(string text,string fg,string bg)
    {
        return new Border {Child=LabelText(text,11.5,fg),Background=Tone(bg),BorderBrush=Tone("#2C3554"),
            BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(8,1,8,2),
            Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center};
    }
    static FrameworkElement Portrait(Member member,double size,ImageBrush? photo)
    {
        var ring=new Grid{Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center};
        ring.Children.Add(new Ellipse {Fill=Tone("#261B2140"),Stroke=Tone(member.Color),StrokeThickness=size>50?1.6:1});
        if(photo!=null)ring.Children.Add(new Ellipse{Fill=photo,Margin=new Thickness(size>50?3:2)});
        else {
            var initial=LabelText(member.Title[..1],size*.47,member.Color,true);
            initial.HorizontalAlignment=HorizontalAlignment.Center;
            ring.Children.Add(initial);
        }
        RenderOptions.SetBitmapScalingMode(ring,BitmapScalingMode.HighQuality);
        return ring;
    }
    Grid Tile(Member m,bool active,bool small)
    {
        var g=new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var face=Portrait(m,small?22:60,photos.GetValueOrDefault(m.Key));
        face.Opacity=active?1:.7;
        g.Children.Add(face);
        var details=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(small?(compact?3:7):14,0,small?(compact?0:4):6,0)};
        var title=LabelText(small&&compact?"":m.Title,small?13:16,active?"#FFFFFF":"#AEB6D2",true);
        if(!small||!compact)details.Children.Add(title);
        if(!small){
            var role=LabelText(m.Role,13,m.Color);
            role.TextTrimming=TextTrimming.CharacterEllipsis;
            role.Margin=new Thickness(0,4,0,0);
            details.Children.Add(role);
            string variantText=(m.Pinned?"固定  ":"默认  ")+StudioModels.AutoDisplay(m);
            var variant=LabelText(compact?StudioCoordination.Name(m):variantText,11.5,"#9CA6C8");
            variant.ToolTip=variantText;
            variant.TextTrimming=TextTrimming.CharacterEllipsis;
            variant.Margin=new Thickness(0,3,0,0);
            details.Children.Add(variant);
        }
        Grid.SetColumn(details,1);g.Children.Add(details);
        var indicator=LabelText(active?"\uE73E":"\uE710",small?10:13,active?m.Color:"#7F89AA",true);
        indicator.FontFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        Grid.SetColumn(indicator,2);g.Children.Add(indicator);
        return g;
    }
}
