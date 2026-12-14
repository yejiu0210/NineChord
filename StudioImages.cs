using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace AIWorkspace;
public partial class StudioPage
{
    private static bool IsPicturePath(string path)=>Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp";
    private static string[] PictureDrop(DragEventArgs e)=>
        e.Data.GetDataPresent(DataFormats.FileDrop)&&e.Data.GetData(DataFormats.FileDrop) is string[] paths?
        paths.Where(IsPicturePath).ToArray():[];
    private void DragPictures(object sender,DragEventArgs e)
    {
        if(PictureDrop(e).Length==0)return;
        e.Effects=Prompt.IsReadOnly?DragDropEffects.None:DragDropEffects.Copy;e.Handled=true;
    }
    private void DropPictures(object sender,DragEventArgs e)
    {
        var paths=PictureDrop(e);if(paths.Length==0)return;
        e.Handled=true;
        if(!Prompt.IsReadOnly)AppendFiles(paths);
    }

    private void AppendFiles(string[] paths)
    {
        try{
            var incoming=new List<StudioPhoto>();
            long total=attachments.Sum(p=>(long)p.Png.Length);
            StudioMedia.ValidatePictures(attachments.Count+paths.Length,total);
            foreach(string path in paths){
                var name=Path.GetFileName(path);
                var src=StudioMedia.Bitmap(path,3000)??throw new InvalidOperationException("无法读取图片 "+name);
                var png=StudioMedia.ToPng(src);
                total+=png.Length;StudioMedia.ValidatePictures(attachments.Count+paths.Length,total);
                incoming.Add(new(name,png));
            }
            attachments.AddRange(incoming);ShowPictures();Changed();Prompt.Focus();
        }catch(Exception ex){Tell(ex.Message,true);}
    }
    private void SetImage(BitmapSource bmp,string name)
    {
        var bytes=StudioMedia.ToPng(bmp);
        StudioMedia.ValidatePictures(attachments.Count+1,attachments.Sum(p=>(long)p.Png.Length)+bytes.Length);
        attachments.Add(new(name,bytes));
        ShowPictures();Changed();
    }
    private void PickImage(object sender,RoutedEventArgs e)
    {
        if(Prompt.IsReadOnly)return;
        var dialog=new OpenFileDialog{Title="选择一张或多张图片",Filter="图片|*.jpg;*.jpeg;*.png;*.bmp;*.webp",Multiselect=true,CheckFileExists=true};
        if(dialog.ShowDialog(Host.HostWindow)==true)AppendFiles(dialog.FileNames);
    }
    private void ClearImage(){attachments.Clear();ShowPictures();Changed();}
    private void RemoveImage(object sender,RoutedEventArgs e){if(!Prompt.IsReadOnly)ClearImage();}
    private void RemovePicture(int i)
    {
        if(Prompt.IsReadOnly||i<0||i>=attachments.Count)return;
        attachments.RemoveAt(i);ShowPictures();Changed();Prompt.Focus();
    }
    private static Border NumberTag(int n)
    {
        var label=LabelText(n.ToString(),11,"#F5F7FF",true);
        return new Border{Background=Tone("#ED141C32"),Padding=new Thickness(6,1,6,2),
            Margin=new Thickness(3),CornerRadius=new CornerRadius(5),Child=label,
            HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Bottom};
    }
    private void ShowPictures()
    {
        ImageStrip.Children.Clear();
        Attachment.Visibility=attachments.Count==0?Visibility.Collapsed:Visibility.Visible;
        long total=attachments.Sum(p=>(long)p.Png.Length);
        ImageInfo.Text=attachments.Count==0?"":$"{attachments.Count} 张  ·  "+(total<1048576?$"{Math.Max(1,total/1024)} KB":$"{total/1048576d:0.0} MB");
        for(int i=0;i<attachments.Count;i++){
            var photo=attachments[i];var index=i;
            var grid=new Grid{Width=78,Height=59,Background=Tone("#111525"),ToolTip=photo.Name};
            grid.Children.Add(new Image{Source=StudioMedia.Thumbnail(photo.Png),Stretch=Stretch.Uniform});
            grid.Children.Add(NumberTag(i+1));
            var remove=new Button{Content="×",Width=21,Height=21,Padding=new Thickness(0),FontSize=14,
                Margin=new Thickness(2),Background=Tone("#EC1A253E"),VerticalAlignment=VerticalAlignment.Top,
                HorizontalAlignment=HorizontalAlignment.Right,ToolTip="移除第 "+(i+1)+" 张"};
            AutomationProperties.SetName(remove,"移除图片 "+(i+1));
            remove.Click+=(_,_)=>RemovePicture(index);grid.Children.Add(remove);
            ImageStrip.Children.Add(new Border{Child=grid,BorderBrush=Tone("#505A80"),BorderThickness=new Thickness(1),Margin=new Thickness(0,0,7,0)});
        }
        ImageScroll.ScrollToRightEnd();
    }
    private static BitmapSource[] Previews(IEnumerable<StudioPhoto> images)=>images.Select(p=>StudioMedia.Thumbnail(p.Png)).ToArray();
    private readonly List<string> turnFiles=new();
    private async Task<string[]> StorePictures(StudioPhoto[] pictures,CancellationToken ct)
    {
        if(pictures.Length==0)return [];
        var folder=Path.Combine(StudioMedia.Home,"Attachments");Directory.CreateDirectory(folder);
        if(File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))throw new IOException("临时图片目录异常");
        var paths=new List<string>();
        foreach(var p in pictures){
            ct.ThrowIfCancellationRequested();
            string path=Path.Combine(folder,Guid.NewGuid().ToString("N")+".png");
            await using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
            turnFiles.Add(path);
            await stream.WriteAsync(p.Png.AsMemory(),ct);paths.Add(path);
        }
        return paths.ToArray();
    }
    private void CleanPictures()
    {
        foreach(var path in turnFiles){
            try{File.Delete(path);}catch(Exception){Tell("未能清除本轮的临时图片，请检查工作台 Attachments 目录",true);}
        }
        turnFiles.Clear();
    }
}
