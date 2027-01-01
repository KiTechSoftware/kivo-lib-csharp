#nullable disable
namespace KiTechSoftware.Kivo;

internal readonly record struct Name(string Uri,string Local) : IComparable<Name>
{
    internal Name(string local):this("",local){}
    public int CompareTo(Name other)
    {
        static int Compare(string a,string b)=>Writer.Unicode.Compare(a??"",b??"");
        int c=Compare(Uri,other.Uri);return c!=0?c:Compare(Local,other.Local);
    }
}
internal sealed record Ref(string Alias,string Name,List<(string Kind,Name Name,int Index)> Steps);
internal sealed record Attr(Name Name,Node Value);
internal sealed record Element(Name? Name,Node Value);
internal sealed record Node(string Kind,Token Token,object Data,List<Attr> Attributes)
{
    internal Node With(List<Attr> a)=>a.Count==0?this:this with {Attributes=[..a,..Attributes]};
}
internal sealed record Stmt(string Kind,Token Token,Name Name=default,Node Value=null,Ref Ref=null,
    string Path="",string Alias="",List<string> Names=null,bool Public=false);

internal sealed class Parser(List<Token> tokens,Limits limits)
{
    private readonly List<Token> ts=tokens.Where(t=>t.Kind!="comment").ToList();
    private int i,depth;
    private Token Peek(int n=0)=>ts[Math.Min(i+n,ts.Count-1)];
    private Token Take(){var t=Peek();if(t.Kind!="end")i++;return t;}
    private bool Is(string k)=>Peek().Kind==k;
    private bool Accept(string k){if(!Is(k))return false;Take();return true;}
    private bool Word(string w,int n=0)=>Peek(n).Kind=="id"&&Peek(n).Text==w;
    private void Bad(string msg){var t=Peek();throw new Failure("SYNTAX","parse",msg,Byte(t.Start),Byte(t.End));}
    private int Byte(int pos)
    {
        // Token positions are UTF-16 offsets. Syntax diagnostics only require a valid byte span.
        return pos;
    }
    private void Need(string k){if(!Accept(k))Bad("expected "+k);}
    private void Enter(){if(++depth>limits.Nesting)throw new Failure("RESOURCE","parse","nesting exceeded");}
    private void Lines(){while(Accept("nl")){}}
    private void Boundary(string punct)
    {
        bool found=false;while(Accept("nl"))found=true;
        if(Peek().Kind.Length==1&&punct.Contains(Peek().Kind)){Take();Lines();found=true;}
        if(!found)Bad("expected separator");
    }
    private Name Name()
    {
        var t=Take();if(t.Kind is not ("id" or "str"))Bad("expected name");
        if(t.Kind=="id"&&Accept(":")){var u=Take();if(u.Kind is not ("id" or "str"))Bad("expected name");return new(t.Text,u.Text);}
        return new(t.Text);
    }
    private Ref Reference(Token start)
    {
        var t=Take();if(t.Kind!="id"||t.Start!=start.End)Bad("reference must be contiguous");
        string alias="",n=t.Text;int end=t.End;var steps=new List<(string,Name,int)>();
        if(Is(":")&&Peek().Start==end)
        {
            Take();var u=Take();if(u.Kind!="id"||u.Start!=end+1)Bad("invalid imported reference");
            alias=n;n=u.Text;end=u.End;
        }
        while(Is(".")||Is("["))
        {
            if(Peek().Start!=end)break;
            var mark=Take();bool attr=Accept("@");var u=Take();
            if(u.Start!=mark.End+(attr?1:0))Bad("selector must be contiguous");
            if(mark.Kind==".")
            {
                if(u.Kind!="id")Bad("invalid selector");Name key=new(u.Text);end=u.End;
                if(Is(":")&&Peek().Start==end){Take();var v=Take();if(v.Kind is not ("id" or "str")||v.Start!=end+1)Bad("invalid selector");
                    key=new(u.Text,v.Text);end=v.End;}
                steps.Add((attr?"attribute":"property",key,0));
            }
            else
            {
                if(u.Kind=="str")steps.Add((attr?"attribute":"property",new(u.Text),0));
                else if(!attr&&u.Kind=="num"&&int.TryParse(u.Raw,out int ix)&&ix>=0&&u.Raw.All(char.IsAsciiDigit))
                    steps.Add(("index",default,ix));
                else Bad("invalid selector");
                var close=Take();if(close.Kind!="]"||close.Start!=u.End)Bad("invalid selector closing");end=close.End;
            }
        }
        return new(alias,n,steps);
    }
    private List<Attr> Attributes()
    {
        Need("(");Enter();Lines();var a=new List<Attr>();
        while(!Is(")"))
        {
            Need("@");var n=Name();var nested=Is("(")?Attributes():[];Need("=");var v=Value().With(nested);
            a.Add(new(n,v));if(!Is(")"))Boundary(",");
        }
        if(a.Count==0)Bad("empty attributes");Take();depth--;return a;
    }
    private bool Replacement()
    {
        int n=0;var t=Peek(n++);if(t.Kind is not ("id" or "str"))return false;
        if(t.Kind=="id"&&Peek(n).Kind==":")
        {n++;if(Peek(n++).Kind is not ("id" or "str"))return false;}
        return Peek(n).Kind==":=";
    }
    private bool Named()
    {
        int n=0;var t=Peek(n++);if(t.Kind is not ("id" or "str"))return false;
        if(Peek(n).Kind==":"){n++;if(Peek(n++).Kind is not ("id" or "str"))return false;}
        if(Peek(n).Kind=="(")
        {
            int d=0;do{string k=Peek(n++).Kind;if(k=="end")return false;if(k=="(")d++;if(k==")")d--;}while(d!=0);
        }
        return Peek(n).Kind is "=" or "{";
    }
    private bool Selective()
    {
        if(Peek(1).Kind!="{")return false;int n=1,d=0;
        do{var k=Peek(n++).Kind;if(k=="end")return false;if(k=="{")d++;if(k=="}")d--;}while(d!=0);
        return Word("from",n);
    }
    private Node Value()
    {
        var attrs=Is("(")?Attributes():[];var t=Peek();
        if(Accept("{")){Enter();var st=Statements("}",false);Need("}");depth--;return new("object",t,st,attrs);}
        if(Accept("["))
        {
            Enter();Lines();var items=new List<Element>();
            while(!Is("]"))
            {
                if(Is("...")){var p=Take();items.Add(new(null,new("spread",p,Reference(p),[])));}
                else if(Named()){var n=Name();var a=Is("(")?Attributes():[];Accept("=");items.Add(new(n,Value().With(a)));}
                else items.Add(new(null,Value()));
                if(!Is("]"))Boundary(",");
            }
            Take();depth--;return new("array",t,items,attrs);
        }
        if(Accept("$"))return new("ref",t,Reference(t),attrs);
        if(t.Kind is "str" or "multi" or "num" || t.Kind=="id"&&t.Text is "true" or "false" or "null")
        {Take();return new("scalar",t,t,attrs);}
        Bad("expected value");return null;
    }
    internal List<Stmt> Statements(string end="end",bool root=true)
    {
        var output=new List<Stmt>();Lines();bool content=false;
        while(!Is(end))
        {
            var t=Peek();bool pub=false;
            if(root&&Word("pub")&&(Word("define",1)||Word("import",1)))
            {Take();pub=true;if(Word("import")&&!Selective())Bad("only selective imports may be exported");}
            t=Peek();Stmt st;
            if(t.Kind=="end")Bad("unexpected end");
            if(Word("define")&&Peek(1).Kind=="id")
            {
                Take();var n=new Name(Take().Text);if(!Accept("=")&&!Is("{"))Bad("expected definition");
                st=new("define",t,n,Value(),Public:pub);
            }
            else if(Word("namespace")&&Peek(1).Kind=="id")
            {
                Take();var n=new Name(Take().Text);Need("=");var uri=Take();if(uri.Kind!="str")Bad("expected URI");
                st=new("namespace",t,n,Path:uri.Text);
            }
            else if(Word("import")&&(Peek(1).Kind=="str"||Selective()))
            {
                Take();var names=new List<string>();string alias="";
                if(Accept("{"))
                {
                    do{var u=Take();if(u.Kind!="id")Bad("expected imported name");names.Add(u.Text);}while(Accept(","));
                    Need("}");if(!Word("from"))Bad("expected from");Take();
                }
                var path=Take();if(path.Kind!="str")Bad("expected import path");
                if(names.Count==0){if(!Word("as"))Bad("expected as");Take();var a=Take();if(a.Kind!="id")Bad("expected alias");alias=a.Text;}
                st=new("import",t,Path:path.Text,Alias:alias,Names:names,Public:pub);
            }
            else if(root&&Word("schema")&&Peek(1).Kind is "{" or "str")
            {Take();st=Is("str")?new("schema",t,Path:Take().Text):new("schema",t,Value:Value());}
            else if(Accept("...")){st=new("spread",t,Ref:Reference(t));content=true;}
            else if(!root&&Accept("@"))
            {var n=Name();var a=Is("(")?Attributes():[];Need("=");st=new("attribute",t,n,Value().With(a));}
            else if(Word("override")&&Peek(1).Kind is "id" or "str")
            {Take();var n=Name();Need("=");st=new("override",t,n,Value());content=true;}
            else if(Replacement())
            {var n=Name();Need(":=");st=new("override",t,n,Value());content=true;}
            else if(Named())
            {
                var n=Name();var a=Is("(")?Attributes():[];Accept("=");
                st=new("property",t,n,Value().With(a));content=true;
            }
            else if(root&&!content)st=new("root",t,Value:Value());
            else {Bad("expected declaration");return null;}
            output.Add(st);
            if(st.Kind=="root"){Lines();if(!Is(end))Bad("unexpected root content");break;}
            if(!Is(end))Boundary(root?";":",;");
        }
        return output;
    }
}
