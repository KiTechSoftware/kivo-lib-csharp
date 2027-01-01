#nullable disable
using System.Text;
using System.Text.Json;

namespace KiTechSoftware.Kivo;

internal sealed class V(string kind,string text="")
{
    internal string Kind=kind, Text=text;
    internal Dictionary<Name,V> Props=new(), Attrs=new();
    internal List<(Name? Name,V Value)> Items=[];
    internal Dictionary<string,string> Namespaces=new();
    internal V WithAttrs(Dictionary<Name,V> attrs)=>new(Kind,Text){Props=Props,Items=Items,Attrs=attrs,Namespaces=Namespaces};
}
internal sealed class Binding(Node node,Scope scope)
{
    internal Node Node=node;internal Scope Scope=scope;internal int State;internal V Value;
}
internal sealed class Scope(Scope parent,string identity,int depth)
{
    internal Scope Parent=parent;internal string Identity=identity;internal int Depth=depth;
    internal Dictionary<string,Binding> Definitions=new();
    internal Dictionary<string,string> Namespaces=new();
    internal Dictionary<string,Dictionary<string,Binding>> Aliases=new();
    internal T Find<T>(string key,Func<Scope,Dictionary<string,T>> select) where T:class
    {
        for(Scope s=this;s!=null;s=s.Parent)if(select(s).TryGetValue(key,out var x))return x;
        return null;
    }
    internal Name Expand(Name n)
    {
        if(string.IsNullOrEmpty(n.Uri))return new(n.Local);
        string uri=Find(n.Uri,s=>s.Namespaces);
        if(uri==null)throw new Failure("NAMESPACE","resolve","unknown namespace");
        return new(uri,n.Local);
    }
}
internal sealed record Association(V Schema,string Path);
internal sealed record Doc(V Root,List<Association> Schemas);
internal sealed class Resolver(Limits limits,JsonElement request)
{
    private int visits,bytes,tokens,imports,evalDepth,expanded;
    private readonly HashSet<string> active=["<input>"];
    private readonly Dictionary<string,(Dictionary<string,Binding> Exports,int Height)> cache=new();
    private readonly Dictionary<string,int> heights=new();
    private readonly List<Association> schemas=[];
    private static void Error(string code,string message)=>throw new Failure(code,"resolve",message);
    private void Charge(int n=1){if(n>limits.Visits-visits)Error("RESOURCE","visit budget exceeded");visits+=n;}
    private List<Stmt> Parse(string source)
    {
        var ts=Syntax.Scan(source,limits);int size=Encoding.UTF8.GetByteCount(source);
        int count=ts.Count(t=>t.Kind is not ("nl" or "comment" or "end"));
        if(size>limits.AggregateBytes-bytes||count>limits.AggregateTokens-tokens)Error("RESOURCE","aggregate source budget exceeded");
        bytes+=size;tokens+=count;return new Parser(ts,limits).Statements();
    }
    private static string Text(JsonElement obj,string key,string fallback="")
        =>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(key,out var x)&&x.ValueKind==JsonValueKind.String?x.GetString():fallback;
    private bool Allowed(string key,string id)
        =>request.ValueKind==JsonValueKind.Object&&request.TryGetProperty("authority",out var a)&&
          a.TryGetProperty(key,out var list)&&list.ValueKind==JsonValueKind.Array&&list.EnumerateArray().Any(x=>x.GetString()==id);
    private Dictionary<string,Binding> Import(Scope s,string raw)
    {
        if(raw.Length==0)Error("AUTHORITY","empty import path");
        string path=raw.EndsWith(".kivo",StringComparison.Ordinal)?raw:raw+".kivo";
        if(!Allowed("imports",path))Error("AUTHORITY","resource access denied");
        if(active.Contains(path))Error("CYCLE","circular import");
        if(cache.TryGetValue(path,out var cached))
        {
            if(s.Depth+1+cached.Height>limits.ImportDepth)Error("RESOURCE","import depth exceeded");
            heights[s.Identity]=Math.Max(heights.GetValueOrDefault(s.Identity),1+cached.Height);return cached.Exports;
        }
        if(++imports>limits.ImportedDocuments||s.Depth+1>limits.ImportDepth)Error("RESOURCE","import limit exceeded");
        string content=null;
        if(request.ValueKind==JsonValueKind.Object&&request.TryGetProperty("resources",out var resources))
            foreach(var r in resources.EnumerateArray())if(Text(r,"kind")=="import"&&Text(r,"identity")==path){content=Text(r,"content");break;}
        if(content==null)Error("IMPORT","resource unavailable");
        active.Add(path);int count=schemas.Count;
        var statements=Parse(content);var child=new Scope(null,path,s.Depth+1);
        Collect(statements,child);Members(statements,child,false);
        var exports=Exports(statements,child);active.Remove(path);schemas.RemoveRange(count,schemas.Count-count);
        int height=heights.GetValueOrDefault(path);
        heights[s.Identity]=Math.Max(heights.GetValueOrDefault(s.Identity),1+height);
        cache[path]=(exports,height);return exports;
    }
    private static Dictionary<string,Binding> Exports(List<Stmt> statements,Scope s)
    {
        var result=new Dictionary<string,Binding>();
        foreach(var t in statements.Where(x=>x.Public))
        {
            if(t.Kind=="define")result[t.Name.Local]=s.Definitions[t.Name.Local];
            if(t.Kind=="import")foreach(var n in t.Names)result[n]=s.Definitions[n];
        }
        return result;
    }
    private void Collect(List<Stmt> statements,Scope s)
    {
        foreach(var t in statements)
        {
            if(t.Kind=="define"&&!s.Definitions.TryAdd(t.Name.Local,new(t.Value,s)))Error("DUPLICATE","duplicate definition");
            if(t.Kind=="namespace")
            {
                if(s.Namespaces.ContainsKey(t.Name.Local))Error("DUPLICATE","duplicate namespace");
                if(!Uri.TryCreate(t.Path,UriKind.Absolute,out _)||t.Path.Any(c=>c>127)||System.Text.RegularExpressions.Regex.IsMatch(t.Path,"%(?![0-9a-fA-F]{2})"))
                    Error("NAMESPACE","namespace must be an absolute URI");
                s.Namespaces[t.Name.Local]=t.Path;
            }
        }
        foreach(var t in statements.Where(x=>x.Kind=="import"))
        {
            var pub=Import(s,t.Path);
            if(t.Alias.Length>0&&!s.Aliases.TryAdd(t.Alias,pub))Error("DUPLICATE","duplicate alias");
            foreach(var n in t.Names){if(!pub.TryGetValue(n,out var b))Error("IMPORT","definition is not public");
                if(!s.Definitions.TryAdd(n,b))Error("DUPLICATE","import collision");}
        }
    }
    private V Bind(Binding b)
    {
        if(b==null)Error("REFERENCE","missing definition");
        if(b.State==1)Error("CYCLE","circular reference");
        if(b.State==0){b.State=1;b.Value=Eval(b.Node,b.Scope);b.State=2;}return b.Value;
    }
    private void Copy(V v,int depth=0)
    {
        if(depth>limits.Nesting)Error("RESOURCE","value nesting exceeded");Charge();
        foreach(var x in v.Attrs.Values)Copy(x,depth+1);
        foreach(var x in v.Props.Values)Copy(x,depth+1);
        foreach(var x in v.Items)Copy(x.Value,depth+1);
    }
    private void CopyCharge(V v)
    {
        Copy(v);int size=Encoding.UTF8.GetByteCount(Writer.Canonical(v));
        if(size>limits.ExpansionBytes-expanded)Error("RESOURCE","expansion budget exceeded");expanded+=size;
    }
    private V Reference(Ref r,Scope s,bool spread)
    {
        Binding b;
        if(r.Alias.Length>0)
        {
            var alias=s.Find(r.Alias,x=>x.Aliases);b=alias?.GetValueOrDefault(r.Name);
        }
        else b=s.Find(r.Name,x=>x.Definitions);
        V v=Bind(b);
        foreach(var step in r.Steps)
        {
            if(step.Kind=="index")
            {
                if(v.Kind!="array"||step.Index>=v.Items.Count)Error("REFERENCE","invalid index");v=v.Items[step.Index].Value;
            }
            else
            {
                var table=step.Kind=="attribute"?v.Attrs:v.Kind=="object"?v.Props:null;
                if(table==null||!table.TryGetValue(s.Expand(step.Name),out var x))Error("REFERENCE","missing selector");
                else v=x;
            }
        }
        if(!spread)CopyCharge(v);
        else if(v.Kind=="object")foreach(var x in v.Props.Values)CopyCharge(x);
        else if(v.Kind=="array")foreach(var x in v.Items)CopyCharge(x.Value);
        return v;
    }
    private static void Put(Dictionary<Name,V> map,Name n,V v,bool replace=false)
    {
        bool exists=map.ContainsKey(n);
        if(exists&&!replace)Error("DUPLICATE","duplicate name");
        if(!exists&&replace)Error("REFERENCE","override target missing");map[n]=v;
    }
    private V Eval(Node n,Scope s)
    {
        if(++evalDepth>256)Error("RESOURCE","evaluation depth exceeded");Charge();V v;
        try
        {
            switch(n.Kind)
            {
                case "scalar":
                    var t=(Token)n.Data;
                    v=t.Kind switch {"str" or "multi"=>new("string",t.Text),"num"=>new("number",Syntax.NumberText(t.Text)),
                        _=>new(t.Text=="null"?"null":"boolean",t.Text)};break;
                case "ref":v=Reference((Ref)n.Data,s,false);break;
                case "object":
                    var st=(List<Stmt>)n.Data;var child=new Scope(s,s.Identity,s.Depth);Collect(st,child);v=Members(st,child,false);break;
                case "array":
                    v=new("array");
                    foreach(var e in (List<Element>)n.Data)
                    {
                        if(e.Value.Kind=="spread")
                        {
                            var a=Reference((Ref)e.Value.Data,s,true);if(a.Kind!="array")Error("REFERENCE","spread requires array");
                            v.Items.AddRange(a.Items);
                        }
                        else v.Items.Add((e.Name is Name name?s.Expand(name):null,Eval(e.Value,s)));
                    }
                    break;
                default:throw new Failure("REFERENCE","resolve","invalid expression");
            }
            if(n.Attributes.Count>0)
            {
                var attrs=new Dictionary<Name,V>(v.Attrs);
                foreach(var a in n.Attributes)Put(attrs,s.Expand(a.Name),Eval(a.Value,s));
                v=v.WithAttrs(attrs);
            }
            return v;
        }
        finally{evalDepth--;}
    }
    private V Members(List<Stmt> statements,Scope s,bool root)
    {
        var v=new V("object");
        foreach(var t in statements)
        {
            switch(t.Kind)
            {
                case "define":Bind(s.Definitions[t.Name.Local]);break;
                case "root":return Eval(t.Value,s);
                case "schema":if(root)schemas.Add(t.Value!=null?new(Eval(t.Value,s),null):new(null,t.Path));break;
                case "property":case "attribute":case "override":
                    Put(t.Kind=="attribute"?v.Attrs:v.Props,s.Expand(t.Name),Eval(t.Value,s),t.Kind=="override");break;
                case "spread":
                    var x=Reference(t.Ref,s,true);if(x.Kind!="object")Error("REFERENCE","spread requires object");
                    foreach(var (n,a) in x.Props)Put(v.Props,n,a);break;
            }
        }
        for(var cur=s;cur!=null;cur=cur.Parent)foreach(var (k,u) in cur.Namespaces)v.Namespaces.TryAdd(k,u);
        return v;
    }
    internal Doc Read(string source)
    {
        if(request.ValueKind==JsonValueKind.Object&&request.TryGetProperty("specVersion",out var ver)&&ver.GetString()!="1.0")
            Error("VERSION","unsupported specification version");
        var st=Parse(source);var s=new Scope(null,"<input>",0);Collect(st,s);var root=Members(st,s,true);
        if(Encoding.UTF8.GetByteCount(Writer.Canonical(root))>limits.ExpansionBytes-expanded)Error("RESOURCE","expansion budget exceeded");
        return new(root,schemas);
    }
}
