using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ember;

var work=Path.GetFullPath(args.Length==0 ? @"D:\ChatGPT\hammer\hirata_torch" : args[0]);
var dir=Path.Combine(work,"batcheval","副本_"+Guid.NewGuid().ToString("N")[..8]);
var plan=JsonDocument.Parse(File.ReadAllText(Path.Combine(work,"changes.json"))).RootElement;
var log=new SyncProgress(_=>{});
void Check(bool ok,string text) { if(!ok) throw new Exception(text); }
string Hash(string path)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
Plan Scan(string root,Settings? s=null,bool recursive=true)=>Batch.Scan(root,s??new(),recursive,log,default);
const string prefix="particles/sekiro/hirata/";
var from=plan.GetProperty("files").EnumerateObject().Where(x=>x.Name.StartsWith(prefix)&&x.Value[0].ValueKind==JsonValueKind.String).ToArray();
foreach(var entry in from)
{
 var relative=entry.Name[prefix.Length..]; string dest=Path.Combine(dir,relative);
 Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
 var live=Path.Combine(Batch.DefaultRoot,relative);
 var backup=Path.Combine(work,"backup","content",entry.Name);
 File.Copy(File.Exists(backup)?backup:live,dest);
}
void Compare(int i)
{
 foreach(var entry in from) Check(Hash(Path.Combine(dir,entry.Name[prefix.Length..]))==entry.Value[i].GetString(),entry.Name);
}
Compare(0);
Plan orig=Scan(dir);
Check(orig.Rows.Count==327 && orig.Rows.Count(r=>r.State=="已跳过")==54 && orig.Rows.Count(r=>r.State=="已一致")==10 && orig.Rows.Count(r=>r.State=="待修改")==263,"scan");
Console.WriteLine("327 scan: 263 changes, 10 unchanged, 54 skipped.");
var backupDir=Batch.Apply(orig,log,default);
Compare(2);
Check(Batch.HasBackup(dir) && Scan(dir).Rows.Count(r=>r.State=="已一致")==273,"apply");
Console.WriteLine("263 writes exactly match approved bytes + identical rescan");
var edited=Path.Combine(dir,orig.Rows.Last(r=>r.State=="待修改").Relative);
var bytes=File.ReadAllBytes(edited);
File.AppendAllText(edited,"// edited");
try { Batch.Restore(dir,log,default); throw new Exception("overwrote later edit"); } catch(IOException){}
Check(File.ReadAllText(edited).EndsWith("// edited"),"manual"); File.WriteAllBytes(edited,bytes); Compare(2);
Batch.Restore(dir,log,default); Compare(0);
Check(!Batch.HasBackup(dir),"undo");
Console.WriteLine("Undo protected later edit and then restored every original SHA256.");
bytes=File.ReadAllBytes(edited); File.AppendAllText(edited,"// newer");
try { Batch.Apply(orig,log,default); throw new Exception("stale"); } catch(IOException){}
File.WriteAllBytes(edited,bytes); Compare(0);
using(var cts=new CancellationTokenSource())
{
 try { Batch.Apply(orig,new SyncProgress(message=>{if(message.StartsWith("写入 6/")) cts.Cancel();}),cts.Token);throw new Exception("cancel"); } catch(OperationCanceledException){}
 Compare(0);
}
Console.WriteLine("Stale scan blocked, cancelled write rolled back.");
var tiny=Path.Combine(dir,"特殊 格式");Directory.CreateDirectory(tiny);
string raw=""""
<!-- kv3 encoding:text:version{e21c7f3c-8a33-41c5-9977-a76d3a32aa0d} format:vpcf66:version{dd571be4-586e-4f41-8b2d-5bbc969e1c53} -->
{
 _class = "CParticleSystemDefinition"
 // _class = "C_OP_RenderSprites"
 m_Renderers = [
 { _class = "C_OP_RenderSprites" },
 { _class = "C_OP_RenderDeferredLight" m_bParticleShadows = false },
 { "_class" = "C_OP_RenderSprites" note = "\\\" ] } /* " /* other } */
   m_flSelfIllumAmount = { m_nType = "PF_TYPE_RANDOM_UNIFORM" m_nMapType = "PF_MAP_TYPE_MULT" m_flLiteralValue = 2.0 }
   m_flDiffuseAmount = {} nested = { m_nLightingControlPoint = 44 }
 }, ]
}
"""";
raw=raw.ReplaceLineEndings("\r\n");
var sample=Path.Combine(tiny,"中文名.vpcf");File.WriteAllText(sample,raw,new UTF8Encoding(true));
var initial=Hash(sample);
File.WriteAllText(sample+"_c","binary");File.WriteAllText(Path.Combine(tiny,"wrong.vpcf"),"{ m_Renderers = [ ");
var settings=new Settings(true,2.25,0.5,4,true);
var spec=Scan(tiny,settings,false);
Check(spec.Rows.Count==2 && spec.Rows.Sum(x=>x.Count)==2 && spec.Rows.Count(x=>x.State=="错误")==1, "parse");
Batch.Apply(spec,log,default); var output=File.ReadAllText(sample);
Check(output.Contains("nested = { m_nLightingControlPoint = 44 }") && output.Contains("\"C_OP_RenderDeferredLight\" m_bParticleShadows = false") && output.Contains("PF_MAP_TYPE_DIRECT") && !output.Contains("PF_TYPE_RANDOM") && output.Contains("2.25") && output.Contains("0.5") && output.Contains("m_nLightingControlPoint = 4 ") && output.Contains("\r\n") && File.ReadAllBytes(sample)[0]==239,"preservation");
Check(Scan(tiny,settings,false).Rows.Count(x=>x.State=="已一致")==1,"rescan");
var change=Scan(tiny,new Settings(false,0,0,-1,false),false);Batch.Apply(change,log,default);
Batch.Restore(tiny,log,default);Check(File.ReadAllText(sample)==output,"stacked undo");Batch.Restore(tiny,log,default);
Check(Hash(sample)==initial,"undo all");
Console.WriteLine("BOM, CRLF, quoted keys, comments, nested values, multi-renderer, dynamic input, non-default values, invalid file and stacked undo: PASS");
Console.WriteLine("BATCH PASS");
sealed class SyncProgress(Action<string> report):IProgress<string>{public void Report(string s)=>report(s);}


