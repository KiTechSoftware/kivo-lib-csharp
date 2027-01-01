#nullable disable
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KiTechSoftware.Kivo;

internal sealed class Failure(string code, string phase, string message, int start = -1, int end = -1) : Exception(message)
{
    internal string Code => code;
    internal string Phase => phase;
    internal int Start => start;
    internal int End => end;
}
internal sealed record Token(string Kind, string Raw, string Text, int Start, int End);
internal sealed class Limits
{
    internal int SourceBytes=1048576, Nesting=128, Tokens=100000, Visits=100000, ExpansionBytes=8388608,
        NumericDigits=4096, DecimalExponent=10000, CommentDepth=64, ImportedDocuments=256,
        ImportDepth=32, AggregateBytes=8388608, AggregateTokens=800000, PatternLength=4096,
        PatternRepetition=1000, PatternWork=1000000, SchemaApplications=100000;
    internal static Limits From(JsonElement request)
    {
        var l=new Limits();
        if(request.ValueKind!=JsonValueKind.Object || !request.TryGetProperty("limits",out var obj)) return l;
        string[] keys=["sourceBytes","nesting","tokens","visits","expansionBytes","numericDigits","decimalExponent",
            "commentDepth","importedDocuments","importDepth","aggregateBytes","aggregateTokens","patternLength",
            "patternRepetition","patternWork","schemaApplications"];
        int[] max=[16777216,128,1000000,1000000,67108864,4096,10000,256,1024,64,134217728,8000000,16384,1000,100000000,1000000];
        var fields=typeof(Limits).GetFields(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
        for(int i=0;i<keys.Length;i++) if(obj.TryGetProperty(keys[i],out var value))
        {
            if(!value.TryGetInt32(out int n)||n<1||n>max[i]) throw new Failure("RESOURCE","resolve","invalid resource limit");
            fields.Single(f=>string.Equals(f.Name,keys[i],StringComparison.OrdinalIgnoreCase)).SetValue(l,n);
        }
        return l;
    }
}
internal static class Syntax
{
    private static readonly int[][] Starts, Continues;
    static Syntax()
    {
        using var stream=typeof(Syntax).Assembly.GetManifestResourceStream("Kivo.xid-ranges.json")
            ?? typeof(Syntax).Assembly.GetManifestResourceNames().Where(x=>x.EndsWith("xid-ranges.json")).Select(x=>typeof(Syntax).Assembly.GetManifestResourceStream(x)).First();
        using var doc=JsonDocument.Parse(stream);
        static int[][] R(JsonElement a)=>a.EnumerateArray().Select(x=>x.EnumerateArray().Select(y=>y.GetInt32()).ToArray()).ToArray();
        Starts=R(doc.RootElement.GetProperty("XID_Start")); Continues=R(doc.RootElement.GetProperty("XID_Continue"));
    }
    private static bool In(int cp,int[][] ranges)
    {
        int lo=0,hi=ranges.Length;
        while(lo<hi){int m=(lo+hi)/2;if(ranges[m][1]<cp)lo=m+1;else hi=m;}
        return lo<ranges.Length && ranges[lo][0]<=cp;
    }
    internal static int Cp(string s,int i,out int width)
    {
        width=1;if(i>=s.Length)return -1;
        if(char.IsHighSurrogate(s[i]) && i+1<s.Length && char.IsLowSurrogate(s[i+1]))
        {width=2;return char.ConvertToUtf32(s[i],s[i+1]);}
        if(char.IsSurrogate(s[i]))return -1;
        return s[i];
    }
    internal static bool Start(int cp)=>cp=='_'||In(cp,Starts);
    internal static bool More(int cp)=>cp=='_'||cp=='-'||In(cp,Continues);
    internal static bool Name(string s)
    {
        if(s.Length==0)return false;int cp=Cp(s,0,out int w);if(!Start(cp))return false;
        for(int i=w;i<s.Length;i+=w){cp=Cp(s,i,out w);if(!More(cp))return false;}return true;
    }
    private static readonly Regex Number=new(@"^[+-]?(?:0[xX][0-9a-fA-F](?:_?[0-9a-fA-F])*|0[bB][01](?:_?[01])*|0[oO][0-7](?:_?[0-7])*|(?:0|[1-9](?:_?[0-9])*)(?:\.[0-9](?:_?[0-9])*)?(?:[eE][+-]?[0-9](?:_?[0-9])*)?)$",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    internal static string NumberText(string raw)
    {
        string s=raw.Replace("_","").ToLowerInvariant().TrimStart('+');bool neg=s.StartsWith('-');if(neg)s=s[1..];
        string digits;int power;
        if(s.StartsWith("0x")||s.StartsWith("0o")||s.StartsWith("0b"))
        {
            int radix=s[1]=='x'?16:s[1]=='o'?8:2;BigInteger n=0;
            foreach(char c in s[2..])n=n*radix+(c<='9'?c-'0':c-'a'+10);
            digits=n.ToString(CultureInfo.InvariantCulture);power=0;
        }
        else
        {
            int e=s.IndexOf('e');string mant=e<0?s:s[..e],exp=e<0?"0":s[(e+1)..];
            int dot=mant.IndexOf('.');int fraction=dot<0?0:mant.Length-dot-1;
            digits=mant.Replace(".","");power=int.Parse(exp,CultureInfo.InvariantCulture)-fraction;
        }
        digits=digits.TrimStart('0');if(digits.Length==0)return "0";
        string trimmed=digits.TrimEnd('0');power+=digits.Length-trimmed.Length;digits=trimmed;
        int Count(int p)=>p>=0?digits.Length+p:digits.Length+p>0?digits.Length:1-p;
        string Plain(int p)
        {
            if(p>=0)return digits+new string('0',p);
            int split=digits.Length+p;
            return split>0?digits[..split]+"."+digits[split..]:"0."+new string('0',-split)+digits;
        }
        string sign=neg?"-":"";
        if(Count(power)<=4096)return sign+Plain(power);
        (int cost,int abs,int e)? best=null;
        (int,int)[] ranges=[(-10000,-10000),(-9999,-1000),(-999,-100),(-99,-10),(-9,-1),(0,0),(1,9),(10,99),(100,999),(1000,9999),(10000,10000)];
        foreach(var (lo,hi) in ranges)foreach(int x in new[]{power,power+digits.Length-1,0})
        {
            int e=Math.Clamp(x,lo,hi),cost=Count(power-e)+Math.Abs(e).ToString(CultureInfo.InvariantCulture).Length;
            var candidate=(cost,Math.Abs(e),e);if(cost<=4096 && (best is null||candidate.CompareTo(best.Value)<0))best=candidate;
        }
        if(best is not null)return sign+Plain(power-best.Value.e)+"e"+best.Value.e.ToString(CultureInfo.InvariantCulture);
        if(power>=0)
        {
            var n=BigInteger.Parse(digits,CultureInfo.InvariantCulture)*BigInteger.Pow(10,power);
            string hex=n.ToString("x",CultureInfo.InvariantCulture).TrimStart('0');
            if(hex.Length<=4096)return sign+"0x"+hex;
        }
        throw new Failure("RESOURCE","lex","number outside canonical profile");
    }
    internal static List<Token> Scan(string s,Limits l)
    {
        if(Encoding.UTF8.GetByteCount(s)>l.SourceBytes)throw new Failure("RESOURCE","lex","source limit exceeded");
        int i=0,count=0;var ts=new List<Token>();
        int Bytes(int p)=>Encoding.UTF8.GetByteCount(s.AsSpan(0,Math.Clamp(p,0,s.Length)));
        void Bad(int a,int b,string msg)=>throw new Failure("SYNTAX","lex",msg,Bytes(a),Bytes(b));
        bool At(string x)=>s.AsSpan(i).StartsWith(x,StringComparison.Ordinal);
        void Add(string k,int a,string text=null)
        {
            if(k is not ("nl" or "comment" or "end") && ++count>l.Tokens)throw new Failure("RESOURCE","lex","token limit exceeded");
            ts.Add(new(k,s[a..i],text??s[a..i],a,i));
        }
        int Hex(int a)
        {
            if(i+4>s.Length){Bad(a,i,"invalid Unicode escape");return 0;}
            int n=0;for(int j=0;j<4;j++){int d=Uri.FromHex(s[i++]);if(d<0)Bad(a,i,"invalid Unicode escape");n=n*16+d;}return n;
        }
        if(s.StartsWith('\uFEFF'))i++;
        while(i<s.Length)
        {
            int a=i;char c=s[i];if(c is ' ' or '\t'){i++;continue;}
            if(c=='\n'||At("\r\n")){i+=c=='\r'?2:1;Add("nl",a);continue;}
            if(c=='#'||At("//")){while(i<s.Length && s[i] is not ('\r' or '\n'))i++;Add("comment",a);continue;}
            if(At("/*"))
            {
                i+=2;int depth=1;
                while(i<s.Length&&depth>0)
                {
                    if(At("/*")){i+=2;if(++depth>l.CommentDepth)throw new Failure("RESOURCE","lex","comment depth exceeded");}
                    else if(At("*/")){i+=2;depth--;}else i++;
                }
                if(depth!=0)Bad(a,i,"unclosed comment");Add("comment",a);continue;
            }
            if(c is '"' or '\'')
            {
                int q=i+2<s.Length&&s[i+1]==c&&s[i+2]==c?3:1;string delimiter=new(c,q);i+=q;var b=new StringBuilder();
                while(i<s.Length&&!At(delimiter))
                {
                    char x=s[i++];if(q==1&&x<32)Bad(i-1,i,"control in string");
                    if(c=='"'&&x=='\\')
                    {
                        if(i>=s.Length)Bad(a,i,"unclosed string");char e=s[i++];
                        if(e=='u')
                        {
                            int n=Hex(a);
                            if(n is >=0xd800 and <=0xdbff)
                            {
                                if(!At("\\u"))Bad(a,i,"unpaired surrogate");i+=2;int lo=Hex(a);
                                if(lo is <0xdc00 or >0xdfff)Bad(a,i,"unpaired surrogate");b.Append((char)n).Append((char)lo);
                            }
                            else {if(n is >=0xdc00 and <=0xdfff)Bad(a,i,"unpaired surrogate");b.Append((char)n);}continue;
                        }
                        x=e switch {'"'=>'"','\\'=>'\\','/'=>'/','b'=>'\b','f'=>'\f','n'=>'\n','r'=>'\r','t'=>'\t',_=>'\0'};
                        if(x=='\0')Bad(i-2,i,"invalid escape");
                    }
                    b.Append(x);
                }
                if(i>=s.Length)Bad(a,i,"unclosed string");i+=q;Add(q==3?"multi":"str",a,b.ToString());continue;
            }
            if(At(":=")){i+=2;Add(":=",a);continue;}if(At("...")){i+=3;Add("...",a);continue;}
            if("{}[]()=,;@$:.".Contains(c)){i++;Add(c.ToString(),a);continue;}
            int cp=Cp(s,i,out int w);if(cp<0)Bad(i,i+1,"invalid Unicode scalar");
            if(Start(cp))
            {
                i+=w;while(i<s.Length){cp=Cp(s,i,out w);if(!More(cp))break;i+=w;}Add("id",a);continue;
            }
            if(char.IsAsciiDigit(c)||c is '+' or '-')
            {
                i++;while(i<s.Length&&(char.IsAsciiLetterOrDigit(s[i])||"_.+-".Contains(s[i])))i++;
                string raw=s[a..i];if(!Number.IsMatch(raw))Bad(a,i,"invalid number");
                string clean=raw.TrimStart('+','-').Replace("_","");bool radix=clean.Length>1&&clean[0]=='0'&&"xXoObB".Contains(clean[1]);
                int digits=radix?clean.Length-2:clean.Count(char.IsAsciiDigit);
                int e=radix?-1:clean.IndexOfAny(['e','E']);
                if(digits>l.NumericDigits || e>=0 && (!int.TryParse(clean[(e+1)..],out int exp)||Math.Abs((long)exp)>l.DecimalExponent))
                    throw new Failure("RESOURCE","lex","numeric limit exceeded");
                Add("num",a);continue;
            }
            Bad(i,i+Math.Max(1,w),"unexpected character");
        }
        Add("end",i,"");return ts;
    }
}
