using System.Xml;
using System.Xml.Linq;
using Clayzor.Lib.Entities.Documents.SZ;

namespace Kesco.App.Web.Docs.SZ;

/// <summary>Единый снимок настроек для ввода, проверки, переходов и печати. Веб-запрос не задаёт путь.</summary>
internal sealed class TaxSettings
{
    internal SinglePayment? Single {get;}
    internal Generations Periods {get;}
    internal string? Warning {get;}
    private readonly string?[] codes=new string?[12];
    internal string? Code(int part)=>part>=0 && part<codes.Length?codes[part]:null;

    internal TaxSettings(IConfiguration config)
    {
        Periods=Generations.Legacy;
        var path=config["SZ:TaxConfigFile"]??"";
        var fromFile=!string.IsNullOrWhiteSpace(path);
        Dictionary<string,string?>? values=null;
        if(fromFile)
        {
            try
            {
                if(!Path.IsPathFullyQualified(path))throw new InvalidDataException();
                using var input=File.OpenRead(path);
                using var xml=XmlReader.Create(input,new XmlReaderSettings
                {
                    DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=1024*1024
                });
                values=Read(XDocument.Load(xml).Element("configuration"));
            }
            catch(Exception e) when(e is IOException or InvalidDataException or XmlException or
                UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Periods=new(0,0,0,0);
                Warning="Не удалось прочитать настройки ЕНП и КБК. Проверьте конфигурацию приложения.";
                return;
            }
        }
        // Явно выбранный файл образует один комплект. Не смешиваем получателя с кодами другого профиля.
        string? Value(string key)=>values!=null?values.GetValueOrDefault(key):config["STP:"+key];
        var dates=config.GetSection("SZ:Periods");
        int Year(string key)=>int.TryParse(values!=null?Value(key):dates[key],out var year)?year:0;
        if(fromFile || dates.Exists())Periods=new(Year("Date11"),Year("Date12"),Year("Date14"),Year("Date17"));
        for(var part=0;part<codes.Length;part++)
        {
            var key=$"KBK{part+1}";
            codes[part]=ValidCode(fromFile?Value(key):config["SZ:"+key]??Value(key));
        }
        var single=SinglePayment.From(Value("Year"),Value("RecipientId"),Value("RecipientRSId"),
            ValidCode(Value("KBK")),Value("Purpose"));
        if(single!=null && Value("RecipientBankId") is {} bank)
            single=int.TryParse(bank,out var id) && id>0?single with {RecipientBankId=id}:null;
        Single=single;
    }

    private static string? ValidCode(string? text)
    {
        if(string.IsNullOrWhiteSpace(text) || text.Length>50)return null;
        var digits=text.Replace(" ","");
        return digits.Length==20 && digits.All(char.IsAsciiDigit) && digits.Any(c=>c!='0')?text:null;
    }

    private static Dictionary<string,string?> Read(XElement? root)
    {
        if(root==null)throw new InvalidDataException();
        var result=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
        void Section(string name,IEnumerable<string> keys)
        {
            var groups=root.Elements(name).ToArray();
            if(groups.Length!=1)throw new InvalidDataException();
            foreach(var entry in groups[0].Elements("add"))
            {
                var key=(string?)entry.Attribute("key");
                if(key!=null && keys.Contains(key,StringComparer.OrdinalIgnoreCase) &&
                    !result.TryAdd(key,(string?)entry.Attribute("value")??""))throw new InvalidDataException();
            }
        }
        Section("appSettings",["Date11","Date12","Date14","Date17"]);
        Section("STP",["Year","RecipientId","RecipientRSId","RecipientBankId","KBK","Purpose",
            ..Enumerable.Range(1,12).Select(i=>$"KBK{i}")]);
        return result;
    }
}
