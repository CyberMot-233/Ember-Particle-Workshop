using System.IO;
using System.Windows;
namespace Ember;
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--check"])
        {
            // Read-only diagnostic: exercise packaged resources and XAML without showing a window.
            try
            {
                var main=new MainWindow(); var folder=new FolderWindow(Batch.DefaultRoot);
                bool ok=main.Icon!=null && folder.Icon!=null && main.Follow.IsChecked==true;
                if (Directory.Exists(Batch.DefaultRoot))
                {
                    var plan=Batch.Scan(Batch.DefaultRoot,new(),true,new Progress<string>(),default);
                    main.Preview(plan);
                    ok &= main.Files.Items.Count==plan.Rows.Count && plan.Rows.All(r=>r.State!="错误");
                }
                Shutdown(ok?0:2);
            }
            catch { Shutdown(3); }
            return;
        }
        MainWindow=new MainWindow();
        MainWindow.Show();
    }
}
