#nullable disable
using System.Text;
using System.Text.Json;

namespace KiTechSoftware.Kivo;

internal static class Engine
{
    private static JsonElement Result(object value)=>JsonSerializer.SerializeToElement(value);
    private static string Text(JsonElement obj,string key,string fallback=null)
        =>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(key,out var x)&&x.ValueKind==JsonValueKind.String?x.GetString():fallback;
    private static JsonElement Get(JsonElement obj,string key)
        =>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(key,out var x)?x:default;
    private static string Resource(JsonElement request,string path)
    {
        var auth=Get(Get(request,"authority"),"schemas");
        if(auth.ValueKind!=JsonValueKind.Array||!auth.EnumerateArray().Any(x=>x.GetString()==path))
            throw new Failure("AUTHORITY","schema","schema access denied");
        var resources=Get(request,"resources");
        if(resources.ValueKind==JsonValueKind.Array)foreach(var r in resources.EnumerateArray())
            if(Text(r,"kind")=="schema"&&Text(r,"identity")==path)return Text(r,"content","");
        throw new Failure("IMPORT","schema","schema unavailable");
    }
    internal static JsonElement Execute(string request)
    {
        JsonDocument input;
        try{input=JsonDocument.Parse(request,new JsonDocumentOptions {MaxDepth=256});}
        catch(JsonException){return Result(new {error="Invalid request JSON"});}
        using(input)
        {
            var r=input.RootElement;string source=Text(r,"source"),op=Text(r,"operation");
            if(source==null||op==null)return Result(new {error="Invalid request"});
            if(op is not ("read" or "canonical" or "format" or "validate" or "schema"))
                return Result(new {error="Unknown operation"});
            try
            {
                var limits=Limits.From(r);var doc=new Resolver(limits,r).Read(source);
                var validation=new Validation(limits);
                if(op is "validate" or "schema")
                {
                    foreach(var a in doc.Schemas)
                    {
                        V schema=a.Schema??new Resolver(limits,r).Read(Resource(r,a.Path)).Root;
                        if(op=="schema")validation.Check(schema);else validation.Native(doc.Root,schema);
                    }
                    var list=Get(r,"schemas");
                    if(list.ValueKind==JsonValueKind.Array)foreach(var a in list.EnumerateArray())
                    {
                        string format=Text(a,"format"),path=Text(a,"resource");
                        string content=path==null?null:Resource(r,path);
                        var inline=Get(a,"inline");
                        if(format=="kivo")
                        {
                            content??=inline.ValueKind==JsonValueKind.String?inline.GetString():null;
                            if(content==null)throw new Failure("SCHEMA","schema","invalid native schema");
                            var schema=new Resolver(limits,r).Read(content).Root;
                            if(op=="schema")validation.Check(schema);else validation.Native(doc.Root,schema);
                        }
                        else if(format=="json")
                        {
                            string profile=Text(Get(r,"mapping"),"profile")??Text(r,"mapping");
                            if(profile!="json-compatible")throw new Failure("REPRESENTATION","validate","JSON mapping required");
                            if(content!=null)
                            {
                                using var schema=JsonDocument.Parse(content,new JsonDocumentOptions{MaxDepth=256});
                                validation.Json(doc.Root,schema.RootElement);
                            }
                            else validation.Json(doc.Root,inline);
                        }
                        else throw new Failure("SCHEMA","schema","unknown schema format");
                    }
                    if(validation.Errors.Count>0){validation.Sort();return Result(new {diagnostics=validation.Errors.Select(d=>new
                        {code=d.Code,phase=d.Phase,path=d.Path,message=d.Message,constraint=d.Constraint})});}
                }
                var native=Writer.Envelope(doc.Root);
                if(op=="canonical")return Result(new {native,text=Writer.Canonical(doc.Root)});
                if(op=="format")
                {
                    string mode=Text(r,"mode","standard");if(mode=="")mode="standard";
                    var ts=Syntax.Scan(source,limits);
                    return Result(new {native,text=Writer.Format(source,ts,mode,limits)});
                }
                return Result(new {native});
            }
            catch(Failure e)
            {
                var d=new Dictionary<string,object>{{"code","KIVO_"+e.Code},{"phase",e.Phase},{"path",Array.Empty<object>()},{"message",e.Message}};
                if(e.Code=="SYNTAX")
                {
                    int Byte(int p)=>Encoding.UTF8.GetByteCount(source.AsSpan(0,Math.Clamp(p,0,source.Length)));
                    int a=e.Start<0?0:e.Phase=="parse"?Byte(e.Start):e.Start;
                    int b=e.End<0?a:e.Phase=="parse"?Byte(e.End):e.End;
                    d["source"]="<input>";d["span"]=new {start=a,end=b};
                }
                return Result(new {diagnostics=new[]{d}});
            }
        }
    }
}
