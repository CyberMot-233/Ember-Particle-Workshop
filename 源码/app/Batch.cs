using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ember;

public sealed record Settings(bool Overlay=true, double SelfIllum=2, double Diffuse=1, int Origin=-1, bool Shadows=false);
public sealed record Row(string Relative,string State,int Count,string Before,string Detail,string Hash);
public sealed record Plan(string Root,Settings Settings,List<Row> Rows);

public static class Batch
{
    public static string DefaultRoot => @"D:\steam\steamapps\common\Counter-Strike Global Offensive\content\csgo_addons\sekiro_shadows_die_twice\particles\sekiro\hirata";
    public static string BackupRoot => Path.Combine(AppContext.BaseDirectory,"Backups");
    static readonly UTF8Encoding Utf8=new(false,true);
    const StringComparison CI=StringComparison.OrdinalIgnoreCase;
    sealed record Item(string Relative,string Old,string New);
    sealed record Manifest(string Root,Settings Settings,List<Item> Items);
    static string Sha(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    static string RootPath(string root)
    {
        root=Environment.ExpandEnvironmentVariables(root.Trim().Trim('"').Trim());
        if(!Path.IsPathFullyQualified(root)) throw new ArgumentException("请填写完整的绝对路径。");
        root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if(!Directory.Exists(root)) throw new DirectoryNotFoundException("找不到目录："+root);
        if (root.Equals(BackupRoot,CI) || root.StartsWith(BackupRoot+"\\",CI)) throw new IOException("请选择粒子源目录，不要选择备份目录。");
        NoLink(root);
        return root;
    }
    static void NoLink(string path)
    {
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("已拒绝处理链接："+path);
    }
    static string Target(string root,string relative)
    {
        if(!relative.EndsWith(".vpcf",CI) || Path.IsPathRooted(relative) || relative.Contains(':') || relative.Split('\\','/').Any(s=>s is "." or ".." or ""))
            throw new IOException("无效的相对资源路径："+relative);
        string path=Path.GetFullPath(Path.Combine(root,relative));
        if(!path.StartsWith(Path.TrimEndingDirectorySeparator(root).TrimEnd('\\')+"\\",CI)) throw new IOException("文件超出目录范围。");
        string current=path;
        while(!current.Equals(root,CI)) { NoLink(current); current=Path.GetDirectoryName(current) ?? throw new IOException("资源路径异常。"); }
        NoLink(root);
        return path;
    }
    static void Validate(Settings s)
    {
        if(!double.IsFinite(s.SelfIllum) || !double.IsFinite(s.Diffuse) || s.SelfIllum is <0 or >100 || s.Diffuse is <0 or >100 || s.Origin is <-1 or >63)
            throw new ArgumentOutOfRangeException(nameof(s),"强度须为 0–100，原点控制点须为 -1 至 63。");
    }
    static IEnumerable<string> Files(string root,bool recursive,CancellationToken token)
    {
        // Do not traverse junctions or include the application's own backup storage.
        var dirs=new Stack<string>(); dirs.Push(root);
        while(dirs.TryPop(out var here))
        {
            token.ThrowIfCancellationRequested();
            foreach(var f in new DirectoryInfo(here).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (f.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if(f is DirectoryInfo) { if(recursive && !f.FullName.Equals(BackupRoot,CI)) dirs.Push(f.FullName); }
                else if(f.Extension.Equals(".vpcf",CI)) yield return f.FullName;
            }
        }
    }
    static void Report(IProgress<string> log,string op,int index,int total,string name)
    {
        if (index==1 || index==total || index%Math.Max(1,total/80)==0) log.Report($"{op} {index:N0}/{total:N0}  ·  {name}");
    }
    static byte[] ReadFile(string path)
    {
        if(new FileInfo(path).Length>64*1024*1024) throw new IOException("单个源文件超过 64 MiB，跳过处理。");
        return File.ReadAllBytes(path);
    }
    public static Plan Scan(string root,Settings settings,bool recursive,IProgress<string> log,CancellationToken token)
    {
        Validate(settings); root=RootPath(root);
        var files=Files(root,recursive,token).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var result=new Plan(root,settings,[]);
        foreach(string path in files)
        {
            token.ThrowIfCancellationRequested();
            string rel=Path.GetRelativePath(root,path);
            try
            {
                var bytes=ReadFile(Target(root,rel));
                string source=Utf8.GetString(bytes); // BOM decoded as U+FEFF and retained.
                var edit=new Kv3(source).Rewrite(settings);
                string state=edit.Count==0 ? "已跳过" : edit.Text==source ? "已一致" : "待修改";
                result.Rows.Add(new(rel,state,edit.Count,edit.Before,edit.Detail,Sha(bytes)));
            }
            catch(Exception ex) when(ex is not OperationCanceledException)
            {
                result.Rows.Add(new(rel,"错误",0,"",ex.Message,"")); log.Report($"无法读取 {rel}：{ex.Message}");
            }
            Report(log,"扫描",result.Rows.Count,files.Count,rel);
        }
        return result;
    }
    static string Bucket(string root)=>Path.Combine(BackupRoot,Sha(Utf8.GetBytes(root.ToUpperInvariant()))[..24]);
    static string? Latest(string root)
    {
        var dir=Bucket(root);
        if (!Directory.Exists(dir)) return null;
        NoLink(dir);
        foreach (var batch in Directory.EnumerateDirectories(dir).OrderDescending(StringComparer.Ordinal))
        {
            NoLink(batch);
            if (File.Exists(Path.Combine(batch,"done.json"))) return batch;
        }
        return null;
    }
    public static bool HasBackup(string root)=>Latest(RootPath(root))!=null;
    static FileStream Lock()
    {
        Directory.CreateDirectory(BackupRoot); NoLink(BackupRoot);
        return new FileStream(Path.Combine(BackupRoot,".writing"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
    }
    static byte[] Verified(string path,string expected)
    {
        var bytes=ReadFile(path);
        if(Sha(bytes)!=expected) throw new IOException($"文件有后续改动，未覆盖，请重新扫描：{path}");
        return bytes;
    }
    static string Snapshot(string dir,string version,Item item)=>Path.Combine(dir,version,item.Relative+".bak");
    static void Store(string path,byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        stream.Write(bytes); stream.Flush(true);
    }
    static void Swap(string path,string expected,byte[] next)
    {
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            Store(tmp,next);
            using var guard=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if(Convert.ToHexString(SHA256.HashData(guard))!=expected) throw new IOException("文件已改变，写入已停止："+path);
            File.Replace(tmp,path,null);
        }
        finally { if(File.Exists(tmp)) File.Delete(tmp); }
    }
    static void Commit(string dir,Manifest manifest,bool restore,IProgress<string> log,CancellationToken token)
    {
        var done=new Stack<Item>();
        string From(Item r)=>restore ? r.New : r.Old;
        string To(Item r)=>restore ? r.Old : r.New;
        string src=restore ? "after" : "before", dst=restore ? "before" : "after";
        try
        {
            foreach(var item in manifest.Items)
            {
                token.ThrowIfCancellationRequested();
                var path=Target(manifest.Root,item.Relative);
                Swap(path,From(item),Verified(Snapshot(dir,dst,item),To(item)));
                done.Push(item); Verified(path,To(item));
                Report(log,restore?"恢复":"写入",done.Count,manifest.Items.Count,item.Relative);
            }
            token.ThrowIfCancellationRequested();
            File.Move(Path.Combine(dir,restore?"done.json":"pending.json"),Path.Combine(dir,restore?"restored.json":"done.json"));
        }
        catch(Exception original)
        {
            var errors=new List<string>();
            while(done.TryPop(out var item))
            {
                try
                {
                    var path=Target(manifest.Root,item.Relative);
                    Swap(path,To(item),Verified(Snapshot(dir,src,item),From(item)));
                }
                catch(Exception e){ errors.Add(e.Message); }
            }
            if(errors.Count>0) throw new IOException($"回退时有 {errors.Count} 项冲突，原件保留在 {dir}。{errors[0]}",original);
            log.Report("操作中断，本次已写入的文件已回退。");
            throw;
        }
    }
    public static string Apply(Plan plan,IProgress<string> log,CancellationToken token)
    {
        using var guard=Lock();
        string root=RootPath(plan.Root); Validate(plan.Settings);
        var rows=plan.Rows.Where(x=>x.State=="待修改").ToList();
        if(rows.Count==0) throw new InvalidOperationException("没有需要修改的文件。");
        string dir=Path.Combine(Bucket(root),$"{DateTime.UtcNow:yyyyMMdd_HHmmss_fffffff}_{Guid.NewGuid():N}");
        var manifest=new Manifest(root,plan.Settings,[]);
        foreach(var row in rows)
        {
            token.ThrowIfCancellationRequested();
            string path=Target(root,row.Relative);
            byte[] old=Verified(path,row.Hash);
            var edit=new Kv3(Utf8.GetString(old)).Rewrite(plan.Settings);
            if (edit.Count!=row.Count || new Kv3(edit.Text).Rewrite(plan.Settings).Text!=edit.Text) throw new IOException("参数复核失败："+row.Relative);
            byte[] next=Utf8.GetBytes(edit.Text);
            var item=new Item(row.Relative,row.Hash,Sha(next));
            if(item.Old==item.New) throw new IOException("扫描结果已失效，请重新扫描。");
            Store(Snapshot(dir,"before",item),old); Store(Snapshot(dir,"after",item),next);
            manifest.Items.Add(item);
            Report(log,"备份",manifest.Items.Count,rows.Count,item.Relative);
        }
        Store(Path.Combine(dir,"pending.json"),JsonSerializer.SerializeToUtf8Bytes(manifest,new JsonSerializerOptions { WriteIndented=true }));
        Commit(dir,manifest,false,log,token);
        return dir;
    }
    public static string Restore(string root,IProgress<string> log,CancellationToken token)
    {
        using var guard=Lock();
        root=RootPath(root);
        var dir=Latest(root) ?? throw new IOException("此目录没有可撤销的批次。");
        var m=JsonSerializer.Deserialize<Manifest>(File.ReadAllBytes(Path.Combine(dir,"done.json")));
        if(m==null || !root.Equals(m.Root,CI) || m.Items.Count==0) throw new IOException("备份清单与目录不符。");
        foreach(var item in m.Items)
        {
            token.ThrowIfCancellationRequested();
            Verified(Target(root,item.Relative),item.New);
            Verified(Snapshot(dir,"before",item),item.Old); Verified(Snapshot(dir,"after",item),item.New);
        }
        Commit(dir,m,true,log,token);
        return $"已恢复 {m.Items.Count:N0} 个粒子源文件：{root}";
    }
}
