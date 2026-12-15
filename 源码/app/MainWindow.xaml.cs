using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ember;

public sealed class UiDataGrid : DataGrid
{
    protected override Size MeasureOverride(Size bounds)
    {
        if (Columns.Count == 5 && double.IsFinite(bounds.Width))
        {
            int width = Math.Max(125,(int)bounds.Width - 42 - 65 - 164 - 93 - 12);
            if (Columns[1].Width.Value != width) Columns[1].Width = new DataGridLength(width);
        }
        return base.MeasureOverride(bounds);
    }
}

public sealed class UiNumber : Grid
{
    private readonly TextBox field = new() { TextAlignment = TextAlignment.Center, Padding = new Thickness(20,0,20,0), Height = 32, FontSize = 13 };
    public bool Integer { get; set; }
    public event EventHandler? Changed;
    public UiNumber()
    {
        Width = 101;
        Height = 32;
        VerticalAlignment = VerticalAlignment.Center;
        field.SetResourceReference(Control.FontFamilyProperty, "MonoFont");
        Children.Add(field);
        foreach (int sign in new[] { -1, 1 })
        {
            var button = new Button
            {
                Content = sign < 0 ? "−" : "+", Width = 22, Height = 26,
                HorizontalAlignment = sign < 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                FontSize = 15, FontFamily = new FontFamily("Segoe UI"), Padding = new Thickness(0,0,0,2),
                Margin = new Thickness(3,0,3,0), ToolTip = sign < 0 ? "减小" : "增大", IsTabStop = false
            };
            button.SetResourceReference(StyleProperty, "QuietButton");
            button.Click += (_,_) => Step(sign);
            Children.Add(button);
        }
        field.PreviewKeyDown += (_,e) =>
        {
            if (e.Key is not (Key.Up or Key.Down)) return;
            Step(e.Key == Key.Up ? 1 : -1);
            e.Handled = true;
        };
        field.TextChanged += (_,_) => Changed?.Invoke(this, EventArgs.Empty);
        field.GotKeyboardFocus += (_,_) => field.SelectAll();
    }

    public void Set(double value) => field.Text = value.ToString("G", CultureInfo.InvariantCulture);
    public bool Read(out double value)
    {
        var ok = double.TryParse(field.Text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                                 CultureInfo.InvariantCulture, out value) && double.IsFinite(value)
                 && (Integer ? value >= -1 && value <= 63 && value == Math.Truncate(value) : value >= 0 && value <= 100);
        if (!ok) field.SetResourceReference(Control.BorderBrushProperty, "Rose");
        else field.ClearValue(Control.BorderBrushProperty);
        return ok;
    }
    private void Step(int sign)
    {
        if (!Read(out var value)) value = 0;
        double step = !Integer && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? .1 : 1;
        Set(Math.Round(Math.Clamp(value + sign * step, Integer ? -1 : 0, Integer ? 63 : 100), 8));
    }
}

public partial class MainWindow : Window
{
    private sealed class Entry : INotifyPropertyChanged
    {
        public Row Source { get; }
        public string File { get; }
        public string Folder { get; }
        public string Tip { get; }
        public bool Editable => Source.State == "待修改";
        public Brush Ink { get; }
        public string Before => string.IsNullOrWhiteSpace(Source.Before) ? "—" : Source.Before;
        private bool selected;
        private readonly Action changed;
        public Entry(Row row, Brush ink, Action selectionChanged)
        {
            Source = row; Ink = ink; changed = selectionChanged;
            selected = Editable;
            File = Path.GetFileName(row.Relative);
            var dir = Path.GetDirectoryName(row.Relative);
            Folder = string.IsNullOrEmpty(dir) ? "当前目录" : dir.Replace('\\','/');
            Tip = row.Relative + (string.IsNullOrWhiteSpace(row.Detail) ? "" : "\n" + row.Detail);
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public bool Selected
        {
            get => selected;
            set
            {
                if (selected == value || !Editable) return;
                selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
                changed();
            }
        }
    }

    private sealed record LogLine(string Stamp, string Level, string Text, Brush Ink)
    {
        public string Line => $"{Stamp}  [{Level}]  {Text}";
        public override string ToString() => Line;
    }

    private readonly DispatcherTimer filterDelay = new() { Interval = TimeSpan.FromMilliseconds(130) };
    private readonly DispatcherTimer backupDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private Plan? plan;
    private List<Entry> entries = [], visible = [];
    private CancellationTokenSource? work;
    private bool controlsChanging, massChange, loadedOnce, manualPreview, followPending;
    private string task = "";
    private Func<Task>? pending;
    private int backupVersion;
    private string state = "";
    private Settings? ValidSettings()
    {
        bool valid = SelfLight.Read(out var self) & DiffuseLight.Read(out var diffuse) & Point.Read(out var origin);
        Problem.Text = valid ? "" : "强度范围为 0–100，控制点须为 -1 至 63 的整数。";
        return valid ? new Settings(Overlay.IsChecked == true, self, diffuse, (int)origin, Shadows.IsChecked == true) : null;
    }
    private string Root => UiFolder.Normalize(RootPath.Text);
    private Brush ColorOf(string key) => (Brush)FindResource(key);
    private bool Busy => work != null;
    private bool Modal => Confirm.Visibility == Visibility.Visible;
    private void SetValues(Settings s)
    {
        Overlay.IsChecked = s.Overlay; Shadows.IsChecked = s.Shadows;
        SelfLight.Set(s.SelfIllum); DiffuseLight.Set(s.Diffuse); Point.Set(s.Origin);
    }

    public MainWindow()
    {
        InitializeComponent();
        UiFolder.FitWindow(this);
        UiFolder.ShowPath(RootPath, RootSummary);
        Point.Integer = true;
        SetValues(new Settings());
        RootPath.Text = Batch.DefaultRoot;
        RootPath.CaretIndex = RootPath.Text.Length;
        RootPath.TextChanged += (_,_) => { Changed(); QueueBackupCheck(); };
        foreach (var box in new[] { Overlay, Shadows, Recursive })
        {
            box.Checked += (_,_) => Changed(); box.Unchecked += (_,_) => Changed();
        }
        foreach (var box in new[] { SelfLight, DiffuseLight, Point }) box.Changed += (_,_) => Changed();
        foreach (var tab in new[] { AllTab, ChangeTab, SameTab, SkipTab, ErrorTab }) tab.Checked += (_,_) => { if (!controlsChanging) Filter(); };
        Search.TextChanged += (_,_) =>
        {
            if (controlsChanging) return;
            ClearSearch.Visibility = Search.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            filterDelay.Stop(); filterDelay.Start();
            ApplyButton.IsEnabled = false;
        };
        filterDelay.Tick += (_,_) => Filter();
        backupDelay.Tick += async (_,_) => { backupDelay.Stop(); await CheckBackup(); };
        Follow.Checked += (_,_) => FollowEnd();
        StateChanged += (_,_) => MaxGlyph.Data = (Geometry)FindResource(WindowState == WindowState.Maximized ? "iNormal" : "iMax");

        UndoButton.IsEnabled = false;
        Log("就绪", "参数已载入。扫描预览不会写入文件。", "Mint");
        RefreshPick();
    }

    private void LayoutChanged(object sender, SizeChangedEventArgs e)
    {
        double maxLog = Math.Max(81, e.NewSize.Height - 415);
        LogHeight.MaxHeight = maxLog;
        SafetyNote.Visibility = e.NewSize.Height < 654 ? Visibility.Collapsed : Visibility.Visible;
        if (LogHeight.Height.Value > maxLog) LogHeight.Height = new GridLength(maxLog);
        RootPath.ScrollToHorizontalOffset(double.MaxValue);
    }
    private async void OnLoad(object sender, RoutedEventArgs e)
    {
        if (loadedOnce) return;
        loadedOnce = true;
        RootPath.ScrollToHorizontalOffset(double.MaxValue);
        if (!manualPreview && Directory.Exists(Root)) await Scan();
        else QueueBackupCheck();
    }

    private void Log(string kind, string message, string ink = "Accent")
    {
        if (LogLines.Items.Count > 5000) LogLines.Items.RemoveAt(0);
        LogLines.Items.Add(new LogLine(DateTime.Now.ToString("HH:mm:ss"), kind, message, ColorOf(ink)));
        if (Follow.IsChecked == true) FollowEnd();
    }
    private void FollowEnd()
    {
        if (followPending) return;
        followPending = true;
        Dispatcher.InvokeAsync(() => {
            followPending = false;
            if (Follow.IsChecked == true && LogLines.Items.Count > 0 &&
                LogLines.Template?.FindName("LogScroll", LogLines) is ScrollViewer viewer)
                viewer.ScrollToEnd();
        }, DispatcherPriority.Background);
    }
    private void Status(string text, string ink = "Mint")
    {
        StatusText.Text = text; StatusText.ToolTip = text; StatusDot.Fill = ColorOf(ink);
    }
    private void Error(string message)
    {
        Status(message, "Rose"); Log("错误", message, "Rose");
    }
    private void QueueBackupCheck()
    {
        backupVersion++; UndoButton.IsEnabled = false;
        backupDelay.Stop(); backupDelay.Start();
    }
    private async Task CheckBackup()
    {
        int version = ++backupVersion;
        string directory = Root;
        bool available;
        try { available = await Task.Run(() => Directory.Exists(directory) && Batch.HasBackup(directory)); }
        catch { available = false; }
        if (version == backupVersion && !Busy)
        {
            UndoButton.IsEnabled = available;
            UndoButton.ToolTip = available ? "恢复所选目录上一次修改前的源文件" : "当前目录暂无可撤销的批次";
        }
    }

    private void Changed()
    {
        if (controlsChanging) return;
        bool hadPlan = plan != null;
        if (hadPlan)
        {
            ClearPlan();
            Status("目录或参数已变更，请重新扫描。", "Gold");
        }
        ScanButton.IsEnabled = ValidSettings() != null && !string.IsNullOrWhiteSpace(Root);
    }
    private void ClearPlan()
    {
        plan = null; entries = []; visible = []; FillTabs(); Filter();
    }
    private void FillTabs()
    {
        controlsChanging = true;
        AllTab.IsChecked = true;
        Search.Clear(); ClearSearch.Visibility = Visibility.Collapsed;
        AllTab.Content = $"全部  {entries.Count:N0}";
        foreach (var (tab, title, value) in new[] { (ChangeTab,"待修改","待修改"), (SameTab,"已一致","已一致"), (SkipTab,"跳过","已跳过"), (ErrorTab,"错误","错误") })
        {
            int n = entries.Count(x => x.Source.State == value);
            tab.Content = $"{title}  {n:N0}";
            if (tab == ErrorTab) tab.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        controlsChanging = false;
    }
    private void Filter()
    {
        filterDelay.Stop();
        state = ChangeTab.IsChecked == true ? "待修改" : SameTab.IsChecked == true ? "已一致" : SkipTab.IsChecked == true ? "已跳过" : ErrorTab.IsChecked == true ? "错误" : "";
        string q = Search.Text.Trim().Replace('\\','/');
        visible = string.IsNullOrEmpty(state) && q.Length == 0 ? entries : entries.Where(x =>
                 (state == "" || x.Source.State == state) && (q.Length == 0 || x.Source.Relative.Replace('\\','/').Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
        Files.ItemsSource = visible;
        Empty.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (plan == null && Busy)
        {
            EmptyTitle.Text = $"正在{task}…"; EmptyHint.Text = "可在下方查看运行日志";
        }
        else if (plan == null)
        {
            EmptyTitle.Text = "尚未扫描"; EmptyHint.Text = "选择粒子目录，点击扫描预览查看更改";
        }
        else if (entries.Count == 0)
        {
            EmptyTitle.Text = "未发现粒子源文件"; EmptyHint.Text = "请检查目录或勾选「包含子文件夹」";
        }
        else
        {
            EmptyTitle.Text = "没有符合条件的文件"; EmptyHint.Text = "切换状态筛选或清空搜索词";
        }
        RefreshPick();
    }
    private void RefreshPick()
    {
        if (massChange) return;
        int count = visible.Count(x => x.Editable), selected = visible.Count(x => x.Selected);
        ChooseAll.IsEnabled = count > 0 && !Busy;
        ChooseAll.IsChecked = selected == 0 ? false : selected == count ? true : null;
        FileCount.Text = plan == null ? "仅处理可编辑的 .vpcf 源文件" : $"显示 {visible.Count:N0} / {entries.Count:N0} 个文件   ·   {visible.Sum(x => (long)x.Source.Count):N0} 个渲染器";
        PickedCount.Text = $"当前列表已勾选 {selected:N0} 项";
        ApplyLabel.Text = selected > 0 ? $"应用至 {selected:N0} 个文件" : "应用更改";
        ApplyButton.IsEnabled = plan != null && selected > 0 && !Busy && !filterDelay.IsEnabled;
    }
    private void ToggleAll(object sender, RoutedEventArgs e)
    {
        bool value = ChooseAll.IsChecked == true;
        massChange = true;
        foreach (var x in visible) x.Selected = value;
        massChange = false; RefreshPick();
    }
    private void TableKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Files.SelectedItem is Entry item && !Busy)
        {
            item.Selected = !item.Selected; e.Handled = true;
        }
    }
    private void SetPreview(Plan result)
    {
        controlsChanging = true;
        RootPath.Text = result.Root; RootPath.CaretIndex = RootPath.Text.Length; RootPath.ScrollToHorizontalOffset(double.MaxValue);
        SetValues(result.Settings); controlsChanging = false;
        plan = result;
        var changed = ColorOf("Gold"); var equal = ColorOf("Mint"); var error = ColorOf("Rose"); var skip = ColorOf("Quiet");
        entries = result.Rows.Select(r => new Entry(r, r.State switch { "待修改" => changed, "已一致" => equal, "错误" => error, _ => skip }, RefreshPick))
                      .OrderBy(x => x.Source.State switch { "待修改" => 0, "错误" => 1, "已一致" => 2, _ => 3 }).ToList();
        FillTabs(); Filter();
        var n = entries.Count(x => x.Editable);
        var errors = entries.Count(x => x.Source.State == "错误");
        string summary = $"已扫描 {entries.Count:N0} 个文件，{n:N0} 个待修改" + (errors > 0 ? $"，{errors} 个出错" : "");
        Log("完成", summary + "。", errors > 0 ? "Gold" : "Mint");
        Status(summary, errors > 0 ? "Gold" : "Mint");
    }
    public void Preview(Plan result)
    {
        manualPreview = true;
        SetPreview(result);
    }

    private void SetBusy(bool busy)
    {
        Parameters.IsEnabled = DirectoryBlock.IsEnabled = Files.IsEnabled = !busy;
        ApplyButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        StopButton.IsEnabled = true; StopButton.Content = "停止当前任务";
        if (busy) { backupVersion++; UndoButton.IsEnabled = false; }
        else QueueBackupCheck();
        RefreshPick();
    }
    private async Task Execute(string name, Func<IProgress<string>,CancellationToken,Task> operation)
    {
        if (Busy) return;
        using var cancel = new CancellationTokenSource();
        work = cancel; task = name;
        SetBusy(true); Status("正在" + name + "…", "Accent");
        var progress = new Progress<string>(text => { if (work == cancel) { Log(name, text); Status(text,"Accent"); } });
        try { await operation(progress, cancel.Token); }
        catch (OperationCanceledException) { ClearPlan(); Status("任务已停止，请重新扫描。", "Gold"); Log("停止", "已停止任务，请重新扫描确认文件状态。", "Gold"); }
        catch (Exception ex) { ClearPlan(); Error(ex.Message); }
        finally { work = null; SetBusy(false); if (plan == null) Filter(); }
    }
    private async Task Scan()
    {
        if (Busy || Modal) return;
        string root = Root;
        if (string.IsNullOrEmpty(root)) { Error("请输入粒子目录。"); return; }
        if (ValidSettings() is not Settings settings) return;
        bool recursive = Recursive.IsChecked == true;
        await Execute("扫描", async (progress,token) => {
            ClearPlan(); Log("扫描", root);
            var result = await Task.Run(() => Batch.Scan(root, settings, recursive, progress, token), token);
            SetPreview(result);
        });
    }
    private void Ask(string title, string text, string path, string hint, string action, Func<Task> callback)
    {
        ConfirmTitle.Text = title; ConfirmText.Text = text; ConfirmPath.Text = path; ConfirmPath.ToolTip = path;
        ConfirmHint.Text = hint; Proceed.Content = action;
        pending = callback;
        Workspace.IsEnabled = false; Confirm.Visibility = Visibility.Visible; Nevermind.Focus();
    }
    private void HideConfirm()
    {
        Confirm.Visibility = Visibility.Collapsed; Workspace.IsEnabled = true; pending = null; ApplyButton.Focus();
    }
    private void Dismiss(object sender, RoutedEventArgs e) => HideConfirm();
    private async void Confirmed(object sender, RoutedEventArgs e)
    {
        var callback = pending; HideConfirm(); if (callback != null) await callback();
    }
    private void ApplyRequested(object sender, RoutedEventArgs e)
    {
        if (Busy || Modal || plan == null || filterDelay.IsEnabled || ValidSettings() != plan.Settings) return;
        var selected = plan with { Rows = visible.Where(x => x.Selected).Select(x => x.Source).ToList() };
        int n = selected.Rows.Count;
        if (n == 0) return;
        var s = selected.Settings;
        static string On(bool b) => b ? "开" : "关";
        int dynamicCount = selected.Rows.Count(row => row.Detail.Contains("动态"));
        string hint = dynamicCount > 0 ? $"其中 {dynamicCount} 个文件使用动态或映射输入，应用后将改为固定值。" : "仅处理当前列表中已勾选的文件。";
        Ask($"将修改 {n:N0} 个粒子文件", $"叠加层 {On(s.Overlay)}　·　自发光 {s.SelfIllum}　·　漫反射 {s.Diffuse}\n原点控制点 {s.Origin}　·　粒子阴影 {On(s.Shadows)}", selected.Root,
            hint + "请先保存并关闭正在编辑的粒子。修改前会自动创建备份。", "确认修改", async () =>
            {
                bool success = false;
                await Execute("修改", async (progress,token) => {
                    Log("修改", $"准备写入 {n:N0} 个文件。");
                    string backup = await Task.Run(() => Batch.Apply(selected, progress, token),token);
                    Log("备份", backup); Log("完成", "源文件已写入，请在 CS2 创意工坊工具中重新编译。", "Mint"); success = true;
                });
                if (success) await Scan();
            });
    }
    private void UndoRequested(object sender, RoutedEventArgs e)
    {
        if (Busy || Modal || !UndoButton.IsEnabled) return;
        string path = Root;
        Ask("撤销上次修改？", "恢复此目录最近一批修改前的粒子源文件。", path,
            "恢复范围以该批次的备份记录为准，不受搜索或勾选结果影响。请先保存并关闭正在编辑的粒子。", "确认撤销", async () =>
            {
                bool success = false;
                await Execute("撤销", async (progress,token) => {
                    string message = await Task.Run(() => Batch.Restore(path, progress, token), token);
                    Log("完成", message, "Mint"); success = true; ClearPlan();
                });
                if (success) await Scan();
            });
    }
    private void ShowBackup(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = Batch.BackupRoot;
            if (!Directory.Exists(path)) { Log("提示", "暂时没有备份。完成第一次批量修改后将自动创建备份目录。", "Gold"); return; }
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { Error(ex.Message); }
    }
    private void Reset(object sender, RoutedEventArgs e)
    {
        controlsChanging = true; SetValues(new Settings()); controlsChanging = false;
        if (plan?.Settings != ValidSettings()) Changed();
    }
    private void CancelJob(object sender, RoutedEventArgs e)
    {
        work?.Cancel(); StopButton.IsEnabled = false; StopButton.Content = "正在停止…";
    }
    private void Browse(object sender, RoutedEventArgs e)
    {
        var folder = new FolderWindow(Root) { Owner = this };
        if (folder.ShowDialog() == true) SelectDirectory(folder.SelectedPath);
    }
    private void SelectDirectory(string path)
    {
        RootPath.Text = path; RootPath.CaretIndex = path.Length; RootPath.ScrollToHorizontalOffset(double.MaxValue); RootPath.Focus();
    }
    private static string? Dropped(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length == 1 && Directory.Exists(paths[0]) ? paths[0] : null;
    private void DragFiles(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true; e.Effects = Dropped(e) == null ? DragDropEffects.None : DragDropEffects.Copy;
    }
    private void DropFiles(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true; if (Dropped(e) is string path) SelectDirectory(path);
    }
    private void CopyLog(object sender, RoutedEventArgs e)
    {
        try
        {
            var lines = LogLines.Items.Cast<LogLine>().Select(x => x.Line);
            if (LogLines.Items.Count > 0) { Clipboard.SetText(string.Join(Environment.NewLine,lines)); Status("日志已复制"); }
        }
        catch (Exception ex) { Error(ex.Message); }
    }
    private void ClearLog(object sender, RoutedEventArgs e) => LogLines.Items.Clear();
    private void ClearQuery(object sender, RoutedEventArgs e) { Search.Clear(); Search.Focus(); }
    private async void ScanClick(object sender, RoutedEventArgs e) => await Scan();
    private async void PathEnter(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; await Scan(); } }
    private async void Keys(object sender, KeyEventArgs e)
    {
        if (Modal) { if (e.Key == Key.Escape) { e.Handled = true; HideConfirm(); } return; }
        if (e.Key == Key.F5 && !Busy) { e.Handled = true; await Scan(); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F) { Search.Focus(); Search.SelectAll(); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.L && !Busy) { RootPath.Focus(); RootPath.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape && Search.IsKeyboardFocusWithin) { Search.Clear(); e.Handled = true; }
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (Busy) { e.Cancel = true; Status("任务进行中，请先停止或等待完成。", "Gold"); }
        else if (Modal) { HideConfirm(); e.Cancel = true; }
        else { backupDelay.Stop(); filterDelay.Stop(); }
    }
    private void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Quit(object sender, RoutedEventArgs e) => Close();
}


