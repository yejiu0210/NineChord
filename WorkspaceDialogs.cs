using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace AIWorkspace;

internal static class WorkspaceDialogs
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);

    internal static void EnableDarkTitleBar(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            var enabled = 1;
            DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 20, ref enabled, sizeof(int));
        };
    }

    internal static (Window Window, StackPanel Fields) Create(Window owner, string title, double width)
    {
        var fields = new StackPanel { Margin = new Thickness(22, 20, 22, 20) };
        var dialog = new Window
        {
            Owner = owner, Title = title, Width = width, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = owner.Background, Foreground = owner.Foreground, FontFamily = owner.FontFamily,
            FontSize = owner.FontSize, Content = fields,
        };
        dialog.Resources.MergedDictionaries.Add(owner.Resources);
        EnableDarkTitleBar(dialog);
        return (dialog, fields);
    }

    private static void Label(Panel fields, string label) =>
        fields.Children.Add(new TextBlock
        {
            Text = label, Foreground = new SolidColorBrush(Color.FromRgb(201, 204, 212)), Margin = new Thickness(0, 0, 0, 6),
            FontSize = 13, TextWrapping = TextWrapping.Wrap
        });

    internal static TextBox TextField(Panel fields, string label, string value = "")
    {
        Label(fields, label);
        var field = new TextBox { Text = value, Margin = new Thickness(0, 0, 0, 12) };
        System.Windows.Automation.AutomationProperties.SetName(field, label);
        fields.Children.Add(field);
        return field;
    }

    internal static PasswordBox PasswordField(Panel fields, string label)
    {
        Label(fields, label);
        var field = new PasswordBox
        {
            Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(10, 6, 10, 6),
            Background = new SolidColorBrush(Color.FromRgb(17, 18, 21)), Foreground = Brushes.WhiteSmoke,
            BorderBrush = new SolidColorBrush(Color.FromRgb(51, 54, 62)), MaxLength = 512,
        };
        System.Windows.Automation.AutomationProperties.SetName(field, label);
        fields.Children.Add(field);
        return field;
    }

    internal static TextBlock Status(Panel fields)
    {
        var status = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(144, 149, 161)), FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        };
        fields.Children.Add(status);
        return status;
    }

    internal static Button Actions(Window dialog, Panel fields, string submit)
    {
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var cancel = new Button { Content = "返回", IsCancel = true, Margin = new Thickness(0, 0, 8, 0), MinWidth = 80 };
        var save = new Button { Content = submit, IsDefault = true, MinWidth = 96, Style = (Style)dialog.FindResource("Primary") };
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        fields.Children.Add(actions);
        return save;
    }

    internal static bool Confirm(Window owner, string title, string message, string confirmText = "确定",
        string cancelText = "取消", bool danger = false, double width = 420)
    {
        var (dialog, fields) = Create(owner, title, width);
        fields.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = new SolidColorBrush(Color.FromRgb(218, 221, 228)),
            FontSize = 13.5,
            LineHeight = 22,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 14)
        });

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 0, 0),
        };
        var cancel = new Button
        {
            Content = cancelText,
            IsCancel = true,
            Margin = new Thickness(0, 0, 10, 0),
            MinWidth = 84
        };
        var styleKey = danger ? "Danger" : "Primary";
        var okStyle = (dialog.TryFindResource(styleKey) ?? Application.Current?.MainWindow?.TryFindResource(styleKey)) as Style;
        var ok = new Button
        {
            Content = confirmText,
            IsDefault = true,
            MinWidth = 96,
            Style = okStyle
        };
        ok.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(cancel);
        actions.Children.Add(ok);
        fields.Children.Add(actions);
        return dialog.ShowDialog() == true;
    }

    internal static void Alert(Window owner, string title, string message, string okText = "知道了", double width = 440)
    {
        var (dialog, fields) = Create(owner, title, width);
        fields.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = new SolidColorBrush(Color.FromRgb(218, 221, 228)),
            FontSize = 13.5,
            LineHeight = 22,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 14)
        });

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 0, 0),
        };
        var okStyle = (dialog.TryFindResource("Primary") ?? Application.Current?.MainWindow?.TryFindResource("Primary")) as Style;
        var ok = new Button
        {
            Content = okText,
            IsDefault = true,
            IsCancel = true,
            MinWidth = 96,
            Style = okStyle
        };
        ok.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(ok);
        fields.Children.Add(actions);
        dialog.ShowDialog();
    }
}
