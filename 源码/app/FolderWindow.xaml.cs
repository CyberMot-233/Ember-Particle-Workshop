using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Ember;

internal static class UiFolder
{
    // The full path remains selectable in the text box. Only elide its middle
    // when the edit control does not have focus, keeping drive and leaf visible.
    internal static void ShowPath(TextBox box, TextBlock summary)
    {
        var inputTip = box.ToolTip;
        var measuring = new TextBlock { FontFamily = box.FontFamily, FontSize = box.FontSize };
        void Update()
        {
            double space = box.ActualWidth - summary.Margin.Left - summary.Margin.Right - 4;
            bool Fits(string s)
            {
                measuring.Text = s;
                measuring.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return measuring.DesiredSize.Width < space;
            }
            summary.Text = "";
            box.ClearValue(Control.ForegroundProperty);
            box.ToolTip = inputTip;
            var path = box.Text.Trim();
            if (space <= 30 || box.IsKeyboardFocusWithin || path.Length < 8 || Fits(path)) return;
            var parts = path.Split(new[] {'\\','/'}, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= 2) return;
            string first = path.StartsWith(@"\\") ? @"\\" + parts[0] : parts[0];
            string label = first + @"\…\" + parts[^1];
            for (int i = parts.Length - 2; i > 1; i--)
            {
                string attempt = first + @"\…\" + string.Join("\\",parts,i,parts.Length-i);
                if (!Fits(attempt)) break;
                label = attempt;
            }
            summary.Text = label;
            box.Foreground = Brushes.Transparent;
            box.ToolTip = path + "\n" + inputTip;
        }
        box.SizeChanged += (_,_) => Update();
        box.TextChanged += (_,_) => Update();
        box.IsKeyboardFocusWithinChanged += (_,_) => Update();
    }

    internal static void FitWindow(Window win)
    {
        var area = SystemParameters.WorkArea;
        win.MinHeight = Math.Min(win.MinHeight, Math.Max(390, area.Height - 10));
        win.MinWidth = Math.Min(win.MinWidth, Math.Max(560, area.Width - 10));
        win.Height = Math.Max(win.MinHeight, Math.Min(win.Height, area.Height - 20));
        win.Width = Math.Max(win.MinWidth, Math.Min(win.Width, area.Width - 20));
    }
    internal static string Normalize(string? text) => Environment.ExpandEnvironmentVariables((text ?? "").Trim().Trim('"').Trim());
}

public partial class FolderWindow : Window
{
    public string SelectedPath { get; private set; } = "";
    private readonly Stack<string> history = new();
    private string current = "";
    private int request;
    private readonly string initial;
    private bool updating;
    private const string DefaultNote = "粘贴路径或单击选择，双击打开文件夹。";
    public FolderWindow(string initialPath)
    {
        InitializeComponent();
        UiFolder.FitWindow(this);
        UiFolder.ShowPath(Address, AddressSummary);
        initial = UiFolder.Normalize(initialPath);
        var desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrWhiteSpace(initial)) AddLink(Links, "初始目录", initial, "iFolder");
        if (!string.Equals(initial,Batch.DefaultRoot,StringComparison.OrdinalIgnoreCase)) AddLink(Links,"平田特效",Batch.DefaultRoot,"iSpark");
        AddLink(Links,"桌面",desk,"iDesktop"); AddLink(Links,"文档",docs,"iFolder");
        foreach (var drive in Environment.GetLogicalDrives()) AddLink(Drives, drive, drive, "iDrive");
        Address.TextChanged += (_,_) =>
        {
            if (!updating) { ++request; Folders.SelectedItem = null; Report(DefaultNote); }
        };
        StateChanged += (_,_) => MaxGlyph.Data = (Geometry)FindResource(WindowState == WindowState.Maximized ? "iNormal" : "iMax");
        SetAddress(initial); BackBtn.IsEnabled = UpBtn.IsEnabled = false;
    }
    private void AddLink(Panel target, string text, string path, string icon)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new System.Windows.Shapes.Path { Style = (Style)FindResource("Glyph"), Data = (Geometry)FindResource(icon), Width = 15, Height = 15 });
        content.Children.Add(new TextBlock { Text = text, Margin = new Thickness(10,0,0,0), VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Content = content, HorizontalContentAlignment = HorizontalAlignment.Left, Height = 33, FontSize = 13, ToolTip = path, Style = (Style)FindResource("QuietButton") };
        button.Click += async (_,_) => await Navigate(path);
        target.Children.Add(button);
    }
    private void SetAddress(string path)
    {
        updating = true; Address.Text = path; Address.CaretIndex = path.Length; Address.ScrollToEnd(); updating = false;
    }
    private void Report(string text, bool error = false)
    {
        Note.Text = text; Note.ToolTip = text; Note.Foreground = (Brush)FindResource(error ? "Rose" : "Quiet");
    }
    private static string Resolve(string value)
    {
        string p = UiFolder.Normalize(value);
        if (p.Length == 2 && char.IsLetter(p[0]) && p[1] == ':') p += "\\";
        if (!Path.IsPathFullyQualified(p)) throw new ArgumentException("请输入完整的文件夹路径，如 D:\\资源\\particles。");
        p = Path.GetFullPath(p);
        if (!Directory.Exists(p)) throw new DirectoryNotFoundException("目录不存在或无法访问：" + p);
        return Path.TrimEndingDirectorySeparator(p);
    }
    private async Task Navigate(string input, bool back = false)
    {
        int id = ++request;
        Report("正在读取目录…");
        try
        {
            var (path, children) = await Task.Run(() => {
                string path = Resolve(input);
                var children = new DirectoryInfo(path).EnumerateDirectories().OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                return (path, children);
            });
            if (request != id) return;
            if (back && history.Count > 0) history.Pop();
            else if (current != "" && !current.Equals(path, StringComparison.OrdinalIgnoreCase)) history.Push(current);
            current = path; Folders.ItemsSource = children; SetAddress(path);
            CountLabel.Text = $"{children.Count:N0} 个子文件夹";
            NoFolders.Text = "此目录下没有子文件夹，可直接选择当前目录。";
            NoFolders.Visibility = children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            BackBtn.IsEnabled = history.Count > 0;
            UpBtn.IsEnabled = Directory.GetParent(path) != null;
            Report(DefaultNote);
        }
        catch (Exception ex)
        {
            if (request != id) return;
            if (current.Length == 0) NoFolders.Text = "请选择左侧磁盘，或粘贴文件夹路径。";
            Report(ex.Message, true);
        }
    }
    private async void Init(object sender, RoutedEventArgs e)
    {
        await Navigate(initial.Length == 0 ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : initial);
        Address.Focus(); Address.SelectAll();
    }
    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (Folders.SelectedItem is DirectoryInfo d) { request++; SetAddress(d.FullName); Report("已选中：" + d.Name); }
    }
    private async void ItemActivated(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem item && item.Content is DirectoryInfo d && e.ChangedButton == MouseButton.Left) { e.Handled = true; await Navigate(d.FullName); }
    }
    private async void FolderKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Folders.SelectedItem is DirectoryInfo d) { e.Handled = true; await Navigate(d.FullName); }
        else if (e.Key == Key.Back) { e.Handled = true; Up(this,e); }
    }
    private async void Go(object sender, RoutedEventArgs e) => await Navigate(Address.Text);
    private async void GoKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; await Navigate(Address.Text); } }
    private async void Back(object sender, RoutedEventArgs e) { if (history.Count > 0) await Navigate(history.Peek(),true); }
    private async void Up(object sender, RoutedEventArgs e) { if (current != "" && Directory.GetParent(current) is DirectoryInfo d) await Navigate(d.FullName); }
    private void Shortcuts(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; DialogResult = false; }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.L) { e.Handled = true; Address.Focus(); Address.SelectAll(); }
        else if (e.SystemKey == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt) { e.Handled = true; Up(sender,e); }
        else if (e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt) { e.Handled = true; Back(sender,e); }
    }
    private async void Accept(object sender, RoutedEventArgs e)
    {
        string input = Address.Text;
        int id = ++request;
        AcceptButton.IsEnabled = false;
        try
        {
            string value = await Task.Run(() => Resolve(input));
            if (id != request || !IsVisible) return;
            SelectedPath = value; DialogResult = true;
        }
        catch (Exception ex) { if (id == request) Report(ex.Message,true); }
        finally { AcceptButton.IsEnabled = true; }
    }
    private void Cancel(object sender, RoutedEventArgs e) => DialogResult = false;
    private void Maximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
}
