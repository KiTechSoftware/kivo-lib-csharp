#nullable disable
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KiTechSoftware.Kivo;

internal sealed class JsonSchemaValidation(Limits limits,List<Diagnostic> errors)
{
    private int applications;private long work;private JsonElement root;
    private static void Bad()=>throw new Failure("SCHEMA","schema","invalid JSON schema");
    private static JsonElement Get(JsonElement x,string key)=>x.ValueKind==JsonValueKind.Object&&x.TryGetProperty(key,out var v)?v:default;
    private static IEnumerable<JsonElement> Array(JsonElement x)=>x.ValueKind==JsonValueKind.Array?x.EnumerateArray().ToArray():[];
    private static bool Type(string t,V v)=>t=="integer"?v.Kind=="number"&&!v.Text.Contains('.')&&
        (!v.Text.Contains('e')||int.Parse(v.Text.Split('e')[1],CultureInfo.InvariantCulture)>=0):t==v.Kind;
    private static readonly HashSet<string> Types=["object","array","string","number","integer","boolean","null"];
    private void Check(JsonElement s,int depth)
    {
        if(depth>limits.Nesting)throw new Failure("RESOURCE","schema","schema nesting exceeded");
        if(s.ValueKind is JsonValueKind.True or JsonValueKind.False)return;
        if(s.ValueKind!=JsonValueKind.Object){Bad();return;}
        var t=Get(s,"type");
        if(t.ValueKind!=JsonValueKind.Undefined)
        {
            var types=t.ValueKind==JsonValueKind.Array?Array(t).ToArray():[t];
            if(types.Length==0||types.Any(x=>x.ValueKind!=JsonValueKind.String||!Types.Contains(x.GetString()))||
                types.Select(x=>x.GetString()).Distinct().Count()!=types.Length)Bad();
        }
        foreach(string key in new[]{"$defs","properties","patternProperties","dependentSchemas"})
        {
            var a=Get(s,key);if(a.ValueKind==JsonValueKind.Undefined)continue;
            if(a.ValueKind!=JsonValueKind.Object)Bad();
            foreach(var x in a.EnumerateObject())Check(x.Value,depth+1);
        }
        foreach(string key in new[]{"allOf","anyOf","oneOf","prefixItems"})
        {
            var a=Get(s,key);if(a.ValueKind==JsonValueKind.Undefined)continue;
            if(a.ValueKind!=JsonValueKind.Array||a.GetArrayLength()==0)Bad();
            foreach(var x in Array(a))Check(x,depth+1);
        }
        foreach(string key in new[]{"items","contains","additionalProperties","unevaluatedProperties","unevaluatedItems",
            "propertyNames","not","if","then","else","contentSchema"})
        {var a=Get(s,key);if(a.ValueKind!=JsonValueKind.Undefined)Check(a,depth+1);}
        var r=Get(s,"required");if(r.ValueKind!=JsonValueKind.Undefined&&
            (r.ValueKind!=JsonValueKind.Array||Array(r).Any(x=>x.ValueKind!=JsonValueKind.String)))Bad();
    }
    private static List<object> Path(List<object> p,string key=null,int? index=null)
    {
        var q=new List<object>(p);if(index.HasValue)q.Add(new {kind="index",index=index.Value});
        else q.Add(new {kind="property",name=new {local=key}});return q;
    }
    private void Invalid(string k,List<object> p)=>errors.Add(new("KIVO_VALIDATION","validate",p,"constraint failed: "+k,k));
    private static void Represent(V v)
    {
        if(v.Attrs.Count>0||v.Props.Keys.Any(x=>!string.IsNullOrEmpty(x.Uri))||v.Items.Any(x=>x.Name!=null))
            throw new Failure("REPRESENTATION","validate","value cannot map to JSON");
        foreach(var x in v.Props.Values)Represent(x);foreach(var x in v.Items)Represent(x.Value);
    }
    private static bool Equal(V v,JsonElement j)
    {
        return j.ValueKind switch
        {
            JsonValueKind.Null=>v.Kind=="null",
            JsonValueKind.True=>v.Kind=="boolean"&&v.Text=="true",
            JsonValueKind.False=>v.Kind=="boolean"&&v.Text=="false",
            JsonValueKind.String=>v.Kind=="string"&&v.Text==j.GetString(),
            JsonValueKind.Number=>v.Kind=="number"&&v.Text==Syntax.NumberText(j.GetRawText()),
            JsonValueKind.Array=>v.Kind=="array"&&v.Items.Count==j.GetArrayLength()&&
                v.Items.Select((x,i)=>Equal(x.Value,j[i])).All(x=>x),
            JsonValueKind.Object=>v.Kind=="object"&&v.Props.Count==j.EnumerateObject().Count()&&
                j.EnumerateObject().All(x=>v.Props.TryGetValue(new(x.Name),out var a)&&Equal(a,x.Value)),
            _=>false
        };
    }
    private bool Trial(V v,JsonElement s,List<object> p,int depth)
    {
        int n=errors.Count;Walk(v,s,p,depth);bool ok=errors.Count==n;errors.RemoveRange(n,errors.Count-n);return ok;
    }
    private JsonElement Ref(string r)
    {
        if(!r.StartsWith('#'))throw new Failure("AUTHORITY","schema","external schema access denied");
        if(r=="#")return root;
        if(r.StartsWith("#/"))
        {
            var x=root;foreach(string part in r[2..].Split('/'))
            {
                string k=part.Replace("~1","/").Replace("~0","~");x=Get(x,k);if(x.ValueKind==JsonValueKind.Undefined)Bad();
            }return x;
        }
        string anchor=r[1..];
        if(Get(root,"$dynamicAnchor").ValueKind==JsonValueKind.String&&Get(root,"$dynamicAnchor").GetString()==anchor)return root;
        Bad();return default;
    }
    private void Walk(V v,JsonElement s,List<object> p,int depth)
    {
        if(++applications>limits.SchemaApplications||depth>limits.Nesting*2)
            throw new Failure("RESOURCE","validate","schema application budget exceeded");
        if(s.ValueKind==JsonValueKind.True)return;if(s.ValueKind==JsonValueKind.False){Invalid("schema",p);return;}
        foreach(string key in new[]{"$ref","$dynamicRef"})
        {
            var r=Get(s,key);if(r.ValueKind==JsonValueKind.String)Walk(v,Ref(r.GetString()),p,depth+1);
        }
        var t=Get(s,"type");
        if(t.ValueKind!=JsonValueKind.Undefined&&!(t.ValueKind==JsonValueKind.Array?Array(t):new[]{t}).Any(x=>Type(x.GetString(),v)))Invalid("type",p);
        var cn=Get(s,"const");if(cn.ValueKind!=JsonValueKind.Undefined&&!Equal(v,cn))Invalid("const",p);
        var en=Get(s,"enum");if(en.ValueKind==JsonValueKind.Array&&!Array(en).Any(x=>Equal(v,x)))Invalid("enum",p);
        foreach(string key in new[]{"allOf","anyOf","oneOf"})
        {
            var a=Get(s,key);if(a.ValueKind!=JsonValueKind.Array)continue;
            if(key=="allOf")foreach(var x in Array(a))Walk(v,x,p,depth+1);
            else {int n=Array(a).Count(x=>Trial(v,x,p,depth+1));if(n==0||key=="oneOf"&&n!=1)Invalid(key,p);}
        }
        var not=Get(s,"not");if(not.ValueKind!=JsonValueKind.Undefined&&Trial(v,not,p,depth+1))Invalid("not",p);
        var cond=Get(s,"if");if(cond.ValueKind!=JsonValueKind.Undefined)
        {
            var branch=Get(s,Trial(v,cond,p,depth+1)?"then":"else");
            if(branch.ValueKind!=JsonValueKind.Undefined)Walk(v,branch,p,depth+1);
        }
        if(v.Kind=="number"&&double.TryParse(v.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double number))
            foreach(string key in new[]{"minimum","maximum","exclusiveMinimum","exclusiveMaximum"})
            {
                var b=Get(s,key);if(b.ValueKind!=JsonValueKind.Number)continue;double z=b.GetDouble();
                if(key=="minimum"&&number<z||key=="maximum"&&number>z||key=="exclusiveMinimum"&&number<=z||key=="exclusiveMaximum"&&number>=z)Invalid(key,p);
            }
        if(v.Kind=="string")
        {
            int n=v.Text.EnumerateRunes().Count();
            var lo=Get(s,"minLength");var hi=Get(s,"maxLength");
            if(lo.ValueKind==JsonValueKind.Number&&n<lo.GetInt32())Invalid("minLength",p);
            if(hi.ValueKind==JsonValueKind.Number&&n>hi.GetInt32())Invalid("maxLength",p);
            var pat=Get(s,"pattern");if(pat.ValueKind==JsonValueKind.String)
            {
                string pattern=pat.GetString();work+=(long)(pattern.Length+1)*(n+1);
                if(work>limits.PatternWork)throw new Failure("RESOURCE","validate","pattern work exceeded");
                try {if(!Regex.IsMatch(v.Text,pattern.Replace("\\d","[0-9]"),RegexOptions.CultureInvariant|RegexOptions.NonBacktracking,TimeSpan.FromSeconds(2)))Invalid("pattern",p);}
                catch(ArgumentException){Bad();}
            }
        }
        if(v.Kind=="object")
        {
            foreach(var r in Array(Get(s,"required")))if(!v.Props.ContainsKey(new Name(r.GetString())))Invalid("required",Path(p,r.GetString()));
            var props=Get(s,"properties");
            foreach(var (name,x) in v.Props)
            {
                var sub=Get(props,name.Local);
                if(sub.ValueKind!=JsonValueKind.Undefined)Walk(x,sub,Path(p,name.Local),depth+1);
                else
                {
                    var extra=Get(s,"additionalProperties");
                    if(extra.ValueKind==JsonValueKind.False)Invalid("additionalProperties",p);
                    else if(extra.ValueKind==JsonValueKind.Object)Walk(x,extra,Path(p,name.Local),depth+1);
                    var uneval=Get(s,"unevaluatedProperties");
                    if(uneval.ValueKind==JsonValueKind.False)
                    {
                        bool seen=Array(Get(s,"allOf")).Any(a=>Get(Get(a,"properties"),name.Local).ValueKind!=JsonValueKind.Undefined);
                        if(!seen)Invalid("unevaluatedProperties",p);
                    }
                }
            }
        }
        if(v.Kind=="array")
        {
            var prefix=Get(s,"prefixItems");int i=0;
            foreach(var x in v.Items)
            {
                var sub=prefix.ValueKind==JsonValueKind.Array&&i<prefix.GetArrayLength()?prefix[i]:Get(s,"items");
                if(sub.ValueKind!=JsonValueKind.Undefined)Walk(x.Value,sub,Path(p,index:i),depth+1);i++;
            }
            var contains=Get(s,"contains");if(contains.ValueKind!=JsonValueKind.Undefined&&
                !v.Items.Any(x=>Trial(x.Value,contains,p,depth+1)))Invalid("contains",p);
            var lo=Get(s,"minItems");var hi=Get(s,"maxItems");
            if(lo.ValueKind==JsonValueKind.Number&&v.Items.Count<lo.GetInt32())Invalid("minItems",p);
            if(hi.ValueKind==JsonValueKind.Number&&v.Items.Count>hi.GetInt32())Invalid("maxItems",p);
        }
    }
    internal void Run(V v,JsonElement schema)
    {
        root=schema;Check(schema,0);Represent(v);Walk(v,schema,[],0);
    }
}
