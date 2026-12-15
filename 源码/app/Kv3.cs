using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Ember;

// Text KV3: keep byte-for-byte trivia outside of edited tokens. No global regex substitution.
internal sealed class Kv3(string source)
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const string Overlay = "m_bOnlyRenderInEffecsGameOverlay"; // Valve spells it Effecs.
    const string Self = "m_flSelfIllumAmount", Diffuse = "m_flDiffuseAmount";
    const string Origin = "m_nLightingControlPoint", Shadows = "m_bParticleShadows";
    int pos;
    readonly List<(int Start, int End, string Text)> edits = [];
    readonly string nl = source.Contains("\r\n") ? "\r\n" : "\n";
    sealed class Value(int start, char kind)
    {
        public readonly int Start = start;
        public int End;
        public readonly char Kind = kind;
        public Dictionary<string,Value>? Fields;
        public List<Value>? Array;
        public Value? Get(string key) => Fields?.GetValueOrDefault(key);
    }
    InvalidDataException Error(string why) => new($"{why}（位置 {pos}）");
    bool At(string token) => source.AsSpan(pos).StartsWith(token, StringComparison.Ordinal);
    void Until(string marker)
    {
        int end = source.IndexOf(marker, pos, StringComparison.Ordinal);
        if (end < 0) throw Error("注释或字符串未闭合");
        pos = end + marker.Length;
    }
    char Peek()
    {
        while (pos < source.Length)
        {
            if (char.IsWhiteSpace(source[pos]) || source[pos] == '\uFEFF') { pos++; continue; }
            if (At("//")) { int end=source.IndexOf('\n',pos); pos=end<0 ? source.Length : end+1; continue; }
            if (At("/*")) { pos+=2; Until("*/"); continue; }
            if (At("<!--")) { pos+=4; Until("-->"); continue; }
            return source[pos];
        }
        return '\0';
    }
    void Atom()
    {
        if (At("\"\"\"")) { pos+=3; Until("\"\"\""); return; }
        if (At("\""))
        {
            ++pos;
            while(pos<source.Length)
            {
                char c = source[pos++];
                if (c=='"') return;
                if (c=='\\') ++pos;
            }
            throw Error("引号未闭合");
        }
        int start=pos;
        while (pos<source.Length && !char.IsWhiteSpace(source[pos]) && !"\"=:{}[],/".Contains(source[pos])) ++pos;
        if (pos==start) throw Error("缺少键或值");
    }
    static string Decode(string raw) => raw.StartsWith('"') ? JsonSerializer.Deserialize<string>(raw)! : raw;
    string? Read(Value? v) => v == null ? null : Decode(source[v.Start..v.End]);
    Value Parse(int depth = 0)
    {
        if (depth > 128) throw Error("KV3 嵌套过深");
        char c=Peek();
        var val=new Value(pos,c);
        if (c=='{' || c=='[')
        {
            pos++;
            char close=c=='{'?'}':']';
            if (c=='{') val.Fields=new(StringComparer.Ordinal); else val.Array=[];
            while (Peek()!=close)
            {
                if(c=='{')
                {
                    int start=pos; Atom(); string key=Decode(source[start..pos]);
                    if (Peek()!='=') throw Error("缺少等号");
                    ++pos;
                    if (!val.Fields!.TryAdd(key,Parse(depth+1))) throw Error($"重复的字段 {key}");
                }
                else val.Array!.Add(Parse(depth+1));
                if (Peek()==',') ++pos;
            }
            ++pos;
        }
        else
        {
            Atom(); int end=pos;
            if (Peek()==':') { ++pos; Parse(depth+1); } // resource:"...", other tagged values
            else pos=end;
        }
        val.End=pos;
        return val;
    }
    static string Number(double n) => n.ToString("R",Inv);
    static string Literal(double n) => n==Math.Truncate(n) ? n.ToString("0.0",Inv) : Number(n);
    static string On(bool b) => b ? "开" : "关";
    void Replace(Value v,string text) => edits.Add((v.Start,v.End,text));
    void Insert(Value obj,List<string> add)
    {
        if (add.Count==0) return;
        int close=obj.End-1;
        int start=source.LastIndexOf('\n',close)+1;
        string prefix=source[start..close];
        if (prefix.Trim().Length!=0)
        {
            edits.Add((close,close," " + string.Join(" ",add) + " ")); return;
        }
        string unit=prefix.Contains('\t') || source.Contains("\n\t") ? "\t" : "    ";
        edits.Add((start,start,string.Concat(add.Select(x=>prefix+unit+x+nl))));
    }
    string Flag(Value obj,string key,bool wanted,List<string> add)
    {
        var field=obj.Get(key);
        var current=Read(field) switch { null or "false" or "0" => false, "true" or "1" => true, _ => throw Error($"{key} 不是布尔值") };
        if (current!=wanted)
        {
            string text=wanted ? "true" : "false";
            if (field==null) add.Add($"{key} = {text}"); else Replace(field,text);
        }
        return On(current);
    }
    string Point(Value obj,int target,List<string> add)
    {
        var field=obj.Get(Origin);
        int old=int.Parse(Read(field)??"-1",Inv);
        if(old!=target)
        {
            if(field==null) add.Add($"{Origin} = {target}"); else Replace(field,target.ToString(Inv));
        }
        return old.ToString(Inv);
    }
    string Amount(Value renderer,string key,double target,List<string> add)
    {
        var obj=renderer.Get(key);
        string block=$"{{ m_nType = \"PF_TYPE_LITERAL\" m_flLiteralValue = {Literal(target)} }}";
        if(obj==null)
        {
            // The particle editor omits diffuse amount=1. An unspecified self value is made explicit.
            if (key!=Diffuse || target!=1) add.Add($"{key} = {block}");
            return key==Diffuse ? "1" : "默认";
        }
        if(obj.Kind!='{')
        {
            double old=double.Parse(Read(obj)!, NumberStyles.Float, Inv);
            Replace(obj,block); return Number(old);
        }
        var type=obj.Get("m_nType"); var map=obj.Get("m_nMapType"); var literal=obj.Get("m_flLiteralValue");
        bool dynamic=Read(type) is not (null or "PF_TYPE_LITERAL" or "0");
        bool mapped=Read(map) is not (null or "PF_MAP_TYPE_DIRECT" or "0");
        // Keep inactive ranges, curves and comments intact for later editing in Hammer.
        if (dynamic) Replace(type!,"\"PF_TYPE_LITERAL\"");
        if (mapped) Replace(map!,"\"PF_MAP_TYPE_DIRECT\"");
        string before="默认";
        if(literal==null) Insert(obj,[$"m_flLiteralValue = {Literal(target)}"]);
        else
        {
            double old=double.Parse(Read(literal)!, NumberStyles.Float, Inv);
            before=Number(old);
            if(old!=target) Replace(literal,Literal(target));
        }
        return dynamic || mapped ? "动态" : before;
    }
    public (string Text,int Count,string Before,string Detail) Rewrite(Settings s)
    {
        if (source.Contains('\0')) throw Error("不支持二进制 KV3，请选择 UTF-8 粒子源文件");
        var doc=Parse();
        if(Peek()!='\0' || doc.Kind!='{') throw Error("KV3 根对象不完整");
        if (Read(doc.Get("_class")) is not (null or "CParticleSystemDefinition")) throw Error("不是粒子系统定义");
        var renderers=doc.Get("m_Renderers");
        if (renderers!=null && renderers.Array==null) throw Error("渲染器列表格式错误");
        var values=new List<string>();
        foreach(var r in renderers?.Array ?? [])
        {
            if (Read(r.Get("_class"))!="C_OP_RenderSprites") continue;
            List<string> add=[];
            var a=Flag(r,Overlay,s.Overlay,add); var b=Amount(r,Self,s.SelfIllum,add); var c=Amount(r,Diffuse,s.Diffuse,add);
            var d=Point(r,s.Origin,add); var e=Flag(r,Shadows,s.Shadows,add);
            values.Add($"{a} · {b} / {c} / {d} · {e}");
            Insert(r,add);
        }
        if (values.Count==0) return (source,0,"",renderers==null ? "没有渲染器（可能为父级粒子）" : "不含 Render sprites，保持原样");
        var sb=new StringBuilder(source);
        foreach (var (start,end,text) in edits.OrderByDescending(x=>x.Start)) sb.Remove(start,end-start).Insert(start,text);
        string first=values.Distinct().Count()==1 ? values[0] : "多组数值";
        string tip=string.Join("\n",values.Select((v,i)=>$"精灵 {i+1}：{v}"));
        if (tip.Contains("动态")) tip+="\n应用后，动态或映射输入将改为固定数值。";
        return (sb.ToString(),values.Count,first,tip);
    }
}
