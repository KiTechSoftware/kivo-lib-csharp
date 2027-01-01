#nullable disable
using System.Text;
using System.Text.Json.Nodes;

namespace KiTechSoftware.Kivo;

internal static class Writer
{
    internal static string Quote(string s)
    {
        var b=new StringBuilder("\"");
        foreach(char c in s)b.Append(c switch {'"'=>"\\\"",'\\'=>"\\\\",'\b'=>"\\b",'\f'=>"\\f",
            '\n'=>"\\n",'\r'=>"\\r",'\t'=>"\\t",< ' '=>"\\u"+((int)c).ToString("x4"),_=>c.ToString()});
        return b.Append('"').ToString();
    }
    internal static readonly IComparer<string> Unicode=Comparer<string>.Create((a,b)=>
    {
        int i=0,j=0;while(i<a.Length&&j<b.Length)
        {
            int x=Syntax.Cp(a,i,out int p),y=Syntax.Cp(b,j,out int q);
            if(x!=y)return x.CompareTo(y);i+=p;j+=q;
        }
        return (a.Length-i).CompareTo(b.Length-j);
    });
    private static Dictionary<string,string> Ns(V v)
    {
        var set=new SortedSet<string>(Unicode);
        void Walk(V x)
        {
            foreach(var (n,a) in x.Attrs){if(!string.IsNullOrEmpty(n.Uri))set.Add(n.Uri);Walk(a);}
            foreach(var (n,a) in x.Props){if(!string.IsNullOrEmpty(n.Uri))set.Add(n.Uri);Walk(a);}
            foreach(var (n,a) in x.Items){if(n is Name k&&!string.IsNullOrEmpty(k.Uri))set.Add(k.Uri);Walk(a);}
        }
        Walk(v);return set.Select((x,i)=>(x,p:"ns"+(i+1))).ToDictionary(x=>x.x,x=>x.p);
    }
    private static string NameText(Name n,Dictionary<string,string> ns)=>
        (string.IsNullOrEmpty(n.Uri)?"":ns[n.Uri]+":")+(Syntax.Name(n.Local)?n.Local:Quote(n.Local));
    private static string Indent(int d)=>new(' ',4*d);
    internal static string Canonical(V root)
    {
        var ns=Ns(root);var b=new StringBuilder();
        foreach(var (uri,prefix) in ns)b.Append("namespace ").Append(prefix).Append(" = ").Append(Quote(uri)).Append('\n');
        string Attrs(V v,int d)
        {
            if(v.Attrs.Count==0)return "";
            var rows=v.Attrs.OrderBy(x=>x.Key).Select(x=>Indent(d+1)+"@"+NameText(x.Key,ns)+
                (x.Value.Attrs.Count>0?" "+Attrs(x.Value,d+1):"")+" = "+Value(x.Value,d+1,true));
            return "(\n"+string.Join(",\n",rows)+"\n"+Indent(d)+")";
        }
        string Named(Name n,V v,int d,bool top)
        {
            string a=v.Attrs.Count==0?"":" "+Attrs(v,d);
            return NameText(n,ns)+a+(v.Kind=="object"&&!(top&&string.IsNullOrEmpty(n.Uri)&&n.Local=="schema")?" ":" = ")+Value(v,d,true);
        }
        string Value(V v,int d,bool omit)
        {
            string prefix=!omit&&v.Attrs.Count>0?Attrs(v,d)+" ":"";
            string body;
            if(v.Kind=="object")
            {
                var rows=v.Props.OrderBy(x=>x.Key).Select(x=>Indent(d+1)+Named(x.Key,x.Value,d+1,false)).ToArray();
                body=rows.Length==0?"{}":"{\n"+string.Join(",\n",rows)+"\n"+Indent(d)+"}";
            }
            else if(v.Kind=="array")
            {
                var rows=v.Items.Select(x=>Indent(d+1)+(x.Name is Name n?Named(n,x.Value,d+1,false):Value(x.Value,d+1,false))).ToArray();
                body=rows.Length==0?"[]":"[\n"+string.Join(",\n",rows)+"\n"+Indent(d)+"]";
            }
            else body=v.Kind=="string"?Quote(v.Text):v.Text;
            return prefix+body;
        }
        if(root.Kind=="object"&&root.Attrs.Count==0&&root.Props.Count>0)
            foreach(var (n,v) in root.Props.OrderBy(x=>x.Key))b.Append(Named(n,v,0,true)).Append('\n');
        else b.Append(Value(root,0,false)).Append('\n');
        return b.ToString();
    }
    internal static JsonObject Envelope(V root)
    {
        var ns=Ns(root);var names=new JsonObject();foreach(var (uri,p) in ns)names[p]=uri;
        JsonObject N(Name n)
        {
            var o=new JsonObject {["local"]=n.Local};if(!string.IsNullOrEmpty(n.Uri))o["namespace"]=ns[n.Uri];return o;
        }
        JsonObject Entry(Name n,V v)=>new() {["@name"]=N(n),["@value"]=Node(v)};
        JsonObject Node(V v)
        {
            var o=new JsonObject {["@type"]=v.Kind};
            if(v.Kind=="object")
            {
                var a=new JsonArray();foreach(var (n,x) in v.Props.OrderBy(x=>x.Key))a.Add(Entry(n,x));o["@value"]=a;
            }
            else if(v.Kind=="array")
            {
                var a=new JsonArray();foreach(var (n,x) in v.Items)a.Add(n is Name k?Entry(k,x):Node(x));o["@value"]=a;
            }
            else if(v.Kind=="boolean")o["@value"]=v.Text=="true";
            else if(v.Kind!="null")o["@value"]=v.Text;
            if(v.Attrs.Count>0)
            {
                var a=new JsonArray();foreach(var (n,x) in v.Attrs.OrderBy(x=>x.Key))a.Add(Entry(n,x));o["@attributes"]=a;
            }
            return o;
        }
        return new() {["@namespaces"]=names,["@value"]=Node(root)};
    }
    internal static string Format(string source,List<Token> ts,string mode,Limits limits)
    {
        if(mode is not ("standard" or "inline" or "compact"))throw new Failure("SYNTAX","format","unknown mode");
        bool Open(string k)=>k is "{" or "[" or "(";
        bool Close(string k)=>k is "}" or "]" or ")";
        bool Line(Token t)=>t.Kind=="comment"&&(t.Raw.StartsWith('#')||t.Raw.StartsWith("//"));
        var sig=Enumerable.Range(0,ts.Count).Where(i=>ts[i].Kind is not ("nl" or "end" or "comment" or "," or ";")).ToList();
        var selector=new HashSet<int>();bool path=false;
        for(int j=0;j<sig.Count;j++)
        {
            var t=ts[sig[j]];if(j>0&&ts[sig[j-1]].End!=t.Start)path=false;
            if(t.Kind is "$" or "..."){path=true;continue;}
            if(path){if(t.Kind=="[")selector.Add(j);else if(t.Kind is not ("]" or "." or "@" or ":" or "id" or "str" or "num"))path=false;}
        }
        var multi=new Dictionary<int,bool>();var opens=new Stack<int>();
        for(int j=0;j<sig.Count;j++)
        {
            var t=ts[sig[j]];if(Open(t.Kind))opens.Push(j);
            else if(Close(t.Kind)&&opens.Count>0)
            {
                int k=opens.Pop();bool hard=ts.Skip(sig[k]+1).Take(sig[j]-sig[k]-1)
                    .Any(x=>x.Kind=="multi"||Line(x)||x.Kind=="comment"&&x.Raw.Contains('\n'));
                multi[k]=!selector.Contains(k)&&(mode=="standard"||mode=="inline"&&hard);
            }
        }
        var b=new StringBuilder();var stack=new Stack<bool>();
        void Newline(int d,int n=1)=>b.Append('\n',n).Append(Indent(d));
        int Lines(int a,int z)=>source.AsSpan(a,z-a).Count('\n');
        void Comments(int a,int z,int first,int last,int d,bool force)
        {
            int cursor=a;bool wrote=false;
            foreach(var c in ts.GetRange(first,last-first))
            {
                if(c.Kind!="comment")continue;int n=Lines(cursor,c.Start);
                if(n>0){if(cursor!=a||b.Length>0)Newline(d,n);}
                else if(b.Length>0&&(c.Start>cursor||mode!="compact"))b.Append(' ');
                b.Append(c.Raw);cursor=c.End;wrote=true;
            }
            if(wrote){int n=Lines(cursor,z);if(n>0||force)Newline(d,n>0?n:1);else if(z<source.Length)b.Append(' ');}
        }
        if(sig.Count==0)Comments(0,source.Length,0,ts.Count,0,false);
        else
        {
            Comments(0,ts[sig[0]].Start,0,sig[0],0,false);
            for(int j=0;j<sig.Count;j++)
            {
                int index=sig[j];var t=ts[index];
                if(j>0)
                {
                    int pi=sig[j-1];var p=ts[pi];var gap=ts.GetRange(pi+1,index-pi-1);
                    bool boundary=gap.Any(x=>x.Kind is "nl" or "," or ";"),comment=gap.Any(x=>x.Kind=="comment");
                    int depth=stack.Count-(Close(t.Kind)&&stack.Count>0?1:0);bool m=stack.Count>0&&stack.Peek(),items=!Open(p.Kind)&&!Close(t.Kind);
                    if(comment)
                    {
                        if(boundary&&items){if(stack.Count>0)b.Append(',');else if(mode=="compact"&&!gap.Any(Line))b.Append(';');}
                        Comments(p.End,t.Start,pi+1,index,depth,m&&(Open(p.Kind)||Close(t.Kind)||boundary)||stack.Count==0&&boundary&&mode!="compact");
                    }
                    else if(Close(t.Kind)){if(!Open(p.Kind)&&m)Newline(depth);}
                    else if(Open(p.Kind)){if(m)Newline(depth);}
                    else if(boundary)
                    {
                        if(depth==0){if(mode=="compact")b.Append(';');else Newline(0);}
                        else if(m){b.Append(',');Newline(depth);}else{b.Append(',');if(mode!="compact")b.Append(' ');}
                    }
                    else
                    {
                        bool space=true;
                        if(t.Kind=="["&&selector.Contains(j))space=false;
                        else if(t.Kind is "=" or ":=" or "(" or "{" or "["||p.Kind is "=" or ":=")space=mode!="compact";
                        else if(t.Kind is ":" or "."||p.Kind is ":" or "." or "@" or "$" or "...")space=false;
                        if(space)b.Append(' ');
                    }
                }
                if(Close(t.Kind)&&stack.Count>0)stack.Pop();b.Append(t.Raw);
                if(Open(t.Kind))stack.Push(multi.GetValueOrDefault(j));
            }
            int last=sig[^1];Comments(ts[last].End,source.Length,last+1,ts.Count,0,false);
        }
        if(b.Length==0||b[^1]!='\n')b.Append('\n');
        if(Encoding.UTF8.GetByteCount(b.ToString())>limits.ExpansionBytes)throw new Failure("RESOURCE","format","output budget exceeded");
        return b.ToString();
    }
}
