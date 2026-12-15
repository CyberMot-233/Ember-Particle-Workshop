using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Ember;

// Offscreen only. Never show windows, access the clipboard, apply changes or restore backups.
internal static class UiTest
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Dispatcher Ui = Dispatcher.CurrentDispatcher;

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            string output = Path.GetFullPath(args.Length == 0 ? "." : args.Single());
            Directory.CreateDirectory(output);
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary {
                Source = new Uri("/UiTest;component/Styles.xaml", UriKind.Relative)
            });
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Ui));
            Check(Directory.Exists(Batch.DefaultRoot), $"Directory not found: {Batch.DefaultRoot}");
            var settings = new Settings();
            var plan = Scan(settings);
            Check(plan.Rows.Count > 0, $"Empty scan: {plan.Root}");
            Console.WriteLine($"{plan.Root} : {string.Join(", ", plan.Rows.GroupBy(r => r.State).Select(g => $"{g.Key}={g.Count()}"))}");

            var main = new MainWindow();
            main.Preview(plan);
            Check(main.Files.Items.Count == plan.Rows.Count, "File count");
            Check(main.Follow.IsChecked == true, "Log auto-scroll not enabled by default");
            Screenshot(main, Path.Combine(output, "main.png"), 1220, 802);
            var folder = new FolderWindow(plan.Root);
            Check(main.Icon != null && folder.Icon != null, "Missing window icon");
            Navigate(folder, plan.Root);
            Check(folder.Folders.Items.Count == Directory.GetDirectories(plan.Root).Length, "Folder count");
            Console.WriteLine($"Folder: {folder.Address.Text}, children={folder.Folders.Items.Count}");
            Screenshot(folder, Path.Combine(output, "folder.png"), 770, 528);
            if (folder.Folders.Items.Count > 0)
            {
                folder.Folders.SelectedIndex = 0;
                Check(folder.Address.Text == ((DirectoryInfo)folder.Folders.SelectedItem).FullName, "Folder selection");
                folder.Address.Text = $"\"{plan.Root}\"";
                Navigate(folder, folder.Address.Text);
                Check(folder.Folders.SelectedItem == null, "Pasted path kept stale selection");
            }

            Layout(main, 930, 610);
            Check(main.ApplyButton.ActualHeight > 0 && main.Files.ActualHeight > 0 && main.LogLines.ActualHeight > 0, "Small window collapsed");
            Layout(main, 1220, 802);
            CheckLogs(main, plan);
            CheckControls(main, plan);
            Check(!main.IsVisible && !folder.IsVisible, "Window became visible");
            Console.WriteLine("UI PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static Plan Scan(Settings settings) => Batch.Scan(Batch.DefaultRoot, settings, true,
        new Progress<string>(line => Console.WriteLine("Scan: " + line)), CancellationToken.None);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Navigate(FolderWindow folder, string path)
    {
        var task = (Task)typeof(FolderWindow).GetMethod("Navigate", Private)!.Invoke(folder, [path, false])!;
        var frame = new DispatcherFrame();
        _ = task.ContinueWith(_ => { Ui.InvokeAsync(() => frame.Continue = false); }, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
        Check(Path.TrimEndingDirectorySeparator(Path.GetFullPath(UiFolder.Normalize(path))) == folder.Address.Text, folder.Note.Text);
        Check(folder.CountLabel.Text.Length > 0, folder.Note.Text);
    }

    private static void CheckControls(MainWindow main, Plan plan)
    {
        foreach (var (tab, key) in new[] { (main.SameTab, "已一致"), (main.SkipTab, "已跳过"), (main.ChangeTab, "待修改") })
        {
            tab.IsChecked = true;
            Check(main.Files.Items.Count == plan.Rows.Count(r => r.State == key), "Filter: " + key);
        }

        // If the real files are already consistent, preview a different target
        // using another real scan. Never invoke the confirmation action.
        if (main.Files.Items.Count == 0)
        {
            Check(!main.ApplyButton.IsEnabled, "Empty change list must disable Apply");
            plan = Scan(plan.Settings with { Overlay = !plan.Settings.Overlay });
            main.Preview(plan);
            main.ChangeTab.IsChecked = true;
        }
        if (main.Files.Items.Count > 0)
        {
            Check(main.ApplyButton.IsEnabled, "Apply disabled");
            main.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(main.Confirm.Visibility == Visibility.Visible, "Missing confirmation");
            main.Nevermind.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(main.Confirm.Visibility == Visibility.Collapsed, "Confirmation did not cancel");
            foreach (bool value in new[] { false, true })
            {
                main.ChooseAll.IsChecked = value;
                main.ChooseAll.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Check(main.ApplyButton.IsEnabled == value, "Select all: " + value);
            }
        }
        main.Point.Set(64);
        Check(!main.ApplyButton.IsEnabled && !main.ScanButton.IsEnabled, "Invalid control point accepted");
        main.Point.Set(-1);
        Check(!main.ApplyButton.IsEnabled && main.ScanButton.IsEnabled, "Stale preview");
    }

    private static void CheckLogs(MainWindow main, Plan plan)
    {
        // Exercise the real log handler after taking both screenshots.
        // Replay only paths from the actual scan, including repeated messages.
        var log = typeof(MainWindow).GetMethod("Log", Private)!.CreateDelegate<Action<string, string, string>>(main);
        var viewer = (ScrollViewer)main.LogLines.Template.FindName("LogScroll", main.LogLines);
        int next = 0;
        void Replay(int count, bool repeat = false)
        {
            for (int i = 0; i < count; i++)
                log("扫描", plan.Rows[repeat ? 0 : next++ % plan.Rows.Count].Relative, "Accent");
            Pump(main.LogLines);
        }
        void Verify(string mode, double expected)
        {
            Console.WriteLine($"{mode}: {viewer.VerticalOffset}/{viewer.ScrollableHeight}");
            Check(viewer.ScrollableHeight > 5 && Math.Abs(viewer.VerticalOffset - expected) < 0.01, "Log scrolling: " + mode);
        }
        main.Follow.IsChecked = false;
        Pump(main.LogLines);
        viewer.ScrollToTop();
        Pump(main.LogLines);
        Replay(60);
        Verify("OFF", 0);
        main.Follow.IsChecked = true;
        Pump(main.LogLines);
        Verify("ON", viewer.ScrollableHeight);
        Replay(40);
        Verify("NEW", viewer.ScrollableHeight);
        main.Follow.IsChecked = false;
        viewer.ScrollToVerticalOffset(5);
        Pump(main.LogLines);
        Replay(40);
        Verify("HOLD", 5);
        main.Follow.IsChecked = true;
        Pump(main.LogLines);
        Replay(50, repeat: true);
        Verify("DUP", viewer.ScrollableHeight);
    }

    private static void Pump(FrameworkElement view)
    {
        for (int i = 0; i < 3; i++)
        {
            view.UpdateLayout();
            var frame = new DispatcherFrame();
            Ui.InvokeAsync(() => frame.Continue = false, DispatcherPriority.ApplicationIdle);
            Dispatcher.PushFrame(frame);
        }
    }

    private static FrameworkElement Layout(Window window, int width, int height)
    {
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        Pump(root);
        return root;
    }

    private static void Screenshot(Window window, string path, int width, int height)
    {
        var root = Layout(window, width, height);
        var image = new RenderTargetBitmap(width * 2, height * 2, 192, 192, PixelFormats.Pbgra32);
        image.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(path);
        encoder.Save(output);
        Console.WriteLine($"PNG {image.PixelWidth}x{image.PixelHeight}: {path}");
    }
}
