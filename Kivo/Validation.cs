#nullable disable
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KiTechSoftware.Kivo;

internal sealed record Diagnostic(string Code,string Phase,List<object> Path,string Message,string Constraint);
internal sealed class Validation(Limits limits)
{
    internal readonly List<Diagnostic> Errors=[];
    private int applications;private long work;
    private static void Bad()=>throw new Failure("SCHEMA","schema","invalid schema");
    private static V Get(V v,string key)=>v?.Kind=="object"?v.Props.GetValueOrDefault(new Name(key)):null;
    private static decimal? Small(V v)=>v?.Kind=="number"&&decimal.TryParse(v.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:null;
    private static bool Bool(V v)=>v?.Kind=="boolean"&&v.Text=="true";
    private static bool Integer(V v)
    {
        if(v?.Kind!="number")return false;string s=v.Text.TrimStart('-');if(s.StartsWith("0x"))return true;
        int e=s.IndexOf('e'),power=e<0?0:int.Parse(s[(e+1)..],CultureInfo.InvariantCulture);
        string m=e<0?s:s[..e];int dot=m.IndexOf('.');return dot<0?power>=0:power>=m.Length-dot-1;
    }
    private static bool Type(string t,V v)=>t switch {"integer"=>Integer(v),"decimal"=>v.Kind=="number"&&!Integer(v),_=>v.Kind==t};
    private static readonly HashSet<string> Types=["object","array","string","number","integer","decimal","boolean","null"];
    private static readonly HashSet<string> Keys=["type","attributes","additionalAttributes","required","enum","default",
        "properties","additionalProperties","dependentRequired","minimum","maximum","exclusiveMinimum","exclusiveMaximum",
        "minLength","maxLength","pattern","minItems","maxItems","uniqueItems","items","elementNames","additionalElementNames"];
    private static int Scalars(string s)=>s.EnumerateRunes().Count();
    private Regex Pattern(string p)
    {
        if(p==null)Bad();
        if(Scalars(p)>limits.PatternLength)throw new Failure("RESOURCE","schema","pattern length exceeded");
        bool escaped=false,inClass=false,previous=false,branch=false;
        for(int i=0;i<p.Length;i++)
        {
            char c=p[i];
            if(escaped){if(!@"\.[](){}?*+|^$-".Contains(c))Bad();escaped=false;previous=true;branch=true;continue;}
            if(c=='\\'){escaped=true;continue;}
            if(inClass){if(c==']')inClass=false;continue;}
            if(c=='['){inClass=true;previous=true;branch=true;continue;}
            if(c=='('){if(i+1<p.Length&&p[i+1]=='?')Bad();previous=false;continue;}
            if(c=='|'){if(!branch||i+1==p.Length||p[i+1] is ')' or '|')Bad();branch=false;previous=false;continue;}
            if(c is '^' or '$'){if(i+1<p.Length&&p[i+1] is '?' or '*' or '+' or '{')Bad();previous=false;branch=true;continue;}
            if(c is '*' or '+' or '?' or '{')
            {
                if(!previous)Bad();
                if(c=='{')
                {
                    int close=p.IndexOf('}',i+1);if(close<0)Bad();string[] parts=p[(i+1)..close].Split(',');
                    int lo=0;if(parts.Length>2||!int.TryParse(parts[0],out lo)||lo<0)Bad();
                    if(lo>limits.PatternRepetition)throw new Failure("RESOURCE","schema","pattern repetition exceeded");
                    if(parts.Length==2&&parts[1].Length>0)
                    {
                        if(!int.TryParse(parts[1],out int hi)||hi<lo)Bad();
                        if(hi>limits.PatternRepetition)throw new Failure("RESOURCE","schema","pattern repetition exceeded");
                    }
                    i=close;
                }
                previous=false;continue;
            }
            if(c==')'){previous=true;branch=true;continue;}
            previous=true;branch=true;
        }
        if(escaped||inClass)Bad();
        try{return new Regex(p,RegexOptions.CultureInvariant|RegexOptions.NonBacktracking,TimeSpan.FromSeconds(2));}
        catch(ArgumentException){Bad();return null;}
        catch(NotSupportedException)
        {
            // Large bounded repetitions can exceed the non-backtracking
            // engine's automaton size limit.
            try{return new Regex(p,RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2));}
            catch(ArgumentException){Bad();return null;}
        }
    }
    private static Name Dependency(string s,V schema)
    {
        int colon=s.IndexOf(':');if(colon<0)return new(s);
        if(!schema.Namespaces.TryGetValue(s[..colon],out string uri))Bad();
        return new(uri,s[(colon+1)..]);
    }
    internal void Check(V s,bool child=false,int depth=0)
    {
        if(depth>limits.Nesting)throw new Failure("RESOURCE","schema","schema nesting exceeded");
        if(s?.Kind!="object")Bad();
        var t=Get(s,"type");var types=new HashSet<string>();
        if(t!=null)
        {
            var a=t.Kind=="array"?t.Items.Select(x=>x.Value).ToList():[t];
            if(a.Count==0)Bad();
            foreach(var x in a)if(x.Kind!="string"||!Types.Contains(x.Text)||!types.Add(x.Text))Bad();
        }
        bool Group(params string[] names)=>types.Count==0||names.Any(types.Contains);
        foreach(var (name,v) in s.Props)
        {
            string k=name.Local;if(!string.IsNullOrEmpty(name.Uri)||!Keys.Contains(k))Bad();
            if(k is "minimum" or "maximum" or "exclusiveMinimum" or "exclusiveMaximum")
                if(!Group("number","integer","decimal")||v.Kind!="number")Bad();
            if(k is "minLength" or "maxLength" or "minItems" or "maxItems")
                if(!Integer(v)||Small(v)<0)Bad();
            if(k is "minLength" or "maxLength" or "pattern")if(!Group("string"))Bad();
            if(k is "minItems" or "maxItems" or "uniqueItems" or "items" or "elementNames" or "additionalElementNames")
                if(!Group("array"))Bad();
            if(k is "properties" or "additionalProperties" or "dependentRequired")if(!Group("object"))Bad();
            if(k=="required"&&!child)Bad();
            if(k is "required" or "additionalProperties" or "additionalAttributes" or "additionalElementNames" or "uniqueItems")
                if(v.Kind!="boolean")Bad();
            if(k=="pattern"){if(v.Kind!="string")Bad();Pattern(v.Text);}
            if(k is "properties" or "attributes" or "elementNames")
            {
                if(v.Kind!="object")Bad();foreach(var x in v.Props.Values)Check(x,k!="elementNames",depth+1);
            }
            if(k=="items")Check(v,false,depth+1);
            if(k=="enum")
            {
                if(v.Kind!="array"||v.Items.Count==0)Bad();var seen=new HashSet<string>();
                foreach(var x in v.Items)if(x.Name!=null||!seen.Add(Writer.Canonical(x.Value)))Bad();
            }
            if(k=="dependentRequired")
            {
                if(v.Kind!="object")Bad();
                foreach(var x in v.Props.Values)
                {
                    if(x.Kind!="array")Bad();var seen=new HashSet<Name>();
                    foreach(var a in x.Items)if(a.Name!=null||a.Value.Kind!="string"||!seen.Add(Dependency(a.Value.Text,s)))Bad();
                }
            }
        }
        foreach(var (lo,hi) in new[]{("minLength","maxLength"),("minItems","maxItems"),("minimum","maximum"),
            ("exclusiveMinimum","maximum"),("minimum","exclusiveMaximum"),("exclusiveMinimum","exclusiveMaximum")})
        {
            var a=Small(Get(s,lo));var b=Small(Get(s,hi));
            if(a>b||a!=null&&a==b&&(lo.StartsWith("exclusive")||hi.StartsWith("exclusive")))Bad();
        }
        var def=Get(s,"default");if(def!=null&&types.Count>0&&!types.Any(x=>Type(x,def)))Bad();
    }
    private static List<object> Path(List<object> p,string kind,Name n=default,int index=0)
    {
        var q=new List<object>(p);
        if(kind=="index")q.Add(new {kind,index});
        else
        {
            var name=new Dictionary<string,string>{{"local",n.Local}};
            if(!string.IsNullOrEmpty(n.Uri))name["namespace"]=n.Uri;
            q.Add(new {kind,name});
        }
        return q;
    }
    private void Invalid(string k,List<object> p)=>Errors.Add(new("KIVO_VALIDATION","validate",p,"constraint failed: "+k,k));
    internal void Native(V v,V s)
    {
        Check(s);Walk(v,s,[],0);
    }
    private void Walk(V v,V s,List<object> p,int depth)
    {
        if(depth>limits.Nesting||++applications>limits.SchemaApplications)throw new Failure("RESOURCE","validate","schema application budget exceeded");
        var t=Get(s,"type");
        if(t!=null&&!(t.Kind=="array"?t.Items.Select(x=>x.Value.Text):new[]{t.Text}).Any(x=>Type(x,v)))Invalid("type",p);
        var en=Get(s,"enum");if(en!=null&&!en.Items.Any(x=>Writer.Canonical(x.Value)==Writer.Canonical(v)))Invalid("enum",p);
        if(v.Kind=="number")foreach(string k in new[]{"minimum","maximum","exclusiveMinimum","exclusiveMaximum"})
        {
            var a=Small(v);var b=Small(Get(s,k));
            if(a!=null&&b!=null&&(k=="minimum"&&a<b||k=="maximum"&&a>b||k=="exclusiveMinimum"&&a<=b||k=="exclusiveMaximum"&&a>=b))Invalid(k,p);
        }
        if(v.Kind is "string" or "array")
        {
            bool arr=v.Kind=="array";int n=arr?v.Items.Count:Scalars(v.Text);
            string lo=arr?"minItems":"minLength",hi=arr?"maxItems":"maxLength";
            if(n<Small(Get(s,lo)))Invalid(lo,p);if(n>Small(Get(s,hi)))Invalid(hi,p);
        }
        var pat=Get(s,"pattern");
        if(pat!=null&&v.Kind=="string")
        {
            work+=(long)(Scalars(pat.Text)+1)*(Scalars(v.Text)+1);
            if(work>limits.PatternWork)throw new Failure("RESOURCE","schema","pattern work exceeded");
            try {if(!Pattern(pat.Text).IsMatch(v.Text))Invalid("pattern",p);}
            catch(RegexMatchTimeoutException){throw new Failure("RESOURCE","schema","pattern work exceeded");}
        }
        void Members(string key,string extra,string kind,Dictionary<Name,V> actual)
        {
            var map=Get(s,key);
            if(map!=null)foreach(var (n,sub) in map.Props)
            {
                var q=Path(p,kind,n);
                if(actual.TryGetValue(n,out var a))Walk(a,sub,q,depth+1);
                else if(Bool(Get(sub,"required")))Invalid("required",q);
            }
            var allow=Get(s,extra);
            if(allow!=null&&!Bool(allow))foreach(var n in actual.Keys)
                if(map==null||!map.Props.ContainsKey(n))Invalid(extra,Path(p,kind,n));
        }
        if(v.Kind=="object")Members("properties","additionalProperties","property",v.Props);
        Members("attributes","additionalAttributes","attribute",v.Attrs);
        if(v.Kind=="object"&&Get(s,"dependentRequired") is V deps)
            foreach(var (n,a) in deps.Props)if(v.Props.ContainsKey(n))
                foreach(var x in a.Items){var name=Dependency(x.Value.Text,s);if(!v.Props.ContainsKey(name))Invalid("dependentRequired",Path(p,"property",name));}
        if(v.Kind=="array")
        {
            if(Bool(Get(s,"uniqueItems")))
            {
                var seen=new HashSet<(Name?,string)>();
                foreach(var x in v.Items)if(!seen.Add((x.Name,Writer.Canonical(x.Value)))){Invalid("uniqueItems",p);break;}
            }
            var items=Get(s,"items");var names=Get(s,"elementNames");
            for(int i=0;i<v.Items.Count;i++)
            {
                var x=v.Items[i];var q=Path(p,"index",index:i);
                if(items!=null)Walk(x.Value,items,q,depth+1);
                if(x.Name is Name n)
                {
                    var sub=names?.Props.GetValueOrDefault(n);
                    if(sub!=null)Walk(x.Value,sub,q,depth+1);
                    else if(Get(s,"additionalElementNames") is V extra&&!Bool(extra))Invalid("additionalElementNames",q);
                }
            }
        }
    }
    private static List<object> SortKey(Diagnostic d)=>d.Path;
    internal void Sort()
    {
        string Key(Diagnostic d)=>string.Join("/",d.Path.Select(x=>JsonSerializer.Serialize(x)))+"\0"+d.Constraint;
        Errors.Sort((a,b)=>string.CompareOrdinal(Key(a),Key(b)));
    }
    internal void Json(V value,JsonElement schema)=>new JsonSchemaValidation(limits,Errors).Run(value,schema);
}
