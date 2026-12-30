using Clayzor.Lib.Entities.Documents;
using Clayzor.Lib.Entities.Documents.SZ;
using Clayzor.Lib.Web.Controls.Components.Documents;
using Clayzor.Lib.Web.DBSelect.Documents;
using Microsoft.AspNetCore.WebUtilities;

namespace Kesco.App.Web.Docs.SZ;

/// <summary>Подписи платежа для статического бланка, разрешённые при запросе печати.</summary>
public sealed record PrintedNames(Choice? Payer,Choice? Recipient,Choice? Account,Choice? Currency,Choice? PayerFor,Choice? RecipientFor)
{
    /// <summary>Валюта фактического перечисления.</summary>
    public Choice? Payment {get;init;}
    /// <summary>Второе звено с собственным хранителем и номером.</summary>
    public Choice? Intermediary {get;init;}
    /// <summary>Рублёвый эквивалент и включённый НДС каждой проверенной позиции бланка утверждения.</summary>
    public IReadOnlyDictionary<Guid,(decimal Gross,decimal? Tax)> Rubles {get;init;}=new Dictionary<Guid,(decimal,decimal?)>();
    /// <summary>Читаемые подписи оснований из разрешённой выборки.</summary>
    public IReadOnlyDictionary<int,string> Bases {get;init;}=new Dictionary<int,string>();
    /// <summary>Статьи и ставки по паре из имени состава и кода.</summary>
    public IReadOnlyDictionary<(string,int),string> Lines {get;init;}=new Dictionary<(string,int),string>();
}

internal static class BankChain
{
    internal const string WrongRecipient="Распорядитель счёта не совпадает с получателем. Проверьте счёт в справочнике складов.";
    internal const string WrongBank="Распорядитель второго счёта не совпадает с банком получателя. Проверьте счёт в справочнике складов.";

    internal static async Task<bool> ChangedAsync(ISzDirectory directory,DateOnly day,int? account,
        int? expected,CancellationToken ct)=>account>0 && expected>0 &&
        (await directory.Find(new("account-owner",day,expected),"",account,ct)).Any(x=>x.Id==account);

    // Номер или название просроченного счёта не возвращаются. Из доступной связи нужен только хранитель.
    internal static async Task<int?> KeeperAsync(ISzDirectory directory,Memo body,DateOnly day,int currency,
        Choice? primary,CancellationToken ct)
    {
        if(primary?.Id==body.Account && primary?.Bank is >0)return primary.Bank;
        if(body.Recipient is not >0 || body.Account is not >0)return null;
        var filter=new SzFilter("account-bank",day,body.Recipient,currency,Kind:currency==183?1:2)
            {BankArea=body is Correspondent?-1:0};
        var source=(await directory.Find(filter,"",body.Account,ct)).SingleOrDefault();
        return source?.Id==body.Account && source.Bank>0?source.Bank:null;
    }
}

internal sealed record Seed(int Type,int Actor,int Payer,int? Recipient,Choice? Account);
internal sealed class Launch
{
    private Seed? pending;
    private string? key;
    internal string Offer(Seed value)
    {
        pending=value;
        return key=Guid.NewGuid().ToString("N");
    }

    internal Seed? Take(string? state)
    {
        var result=state!=null && state==key ? pending : null;
        pending=null;
        key=null;
        return result;
    }
    internal static string Path(int type)=>type switch
    {
        2294=>"sz1.aspx",
        2327=>"sz2.aspx",
        2295=>"sz3.aspx",
        2328=>"sz4.aspx",
        2329=>"sz5.aspx",
        _=>throw new FormatException("Неизвестный тип.")
    };
}

internal sealed record Prefill(int? Source,int? Field,int? Parent,int? Person,int? Contract,bool Auto)
{
    internal string? Hint {get;init;}
    internal static (Prefill Input,string Address) Parse(Uri uri)
    {
        var query=QueryHelpers.ParseQuery(uri.Query);
        int? Read(string key)
        {
            if (!query.TryGetValue(key,out var v)) return null;
            if (v.Count!=1 || !int.TryParse(v[0],System.Globalization.NumberStyles.None,null,out var id) || id<0)
                throw new FormatException($"Проверьте параметр {key}.");
            return id;
        }
        var id=Read("id")??0;
        var source=Read("docId");
        var field=Read("fieldId");
        var parent=Read("parentID");
        var person=Read("currentperson");
        var contract=Read("contractId");
        var auto=Read("auto");
        var incomplete=auto==1 && id==0 && parent==null && person==null &&
            (source==null || field==null || contract==null);
        if(incomplete)
        {
            source=field=contract=null;
            auto=0;
        }
        if (source<=0 || field<=0 || person<=0 || parent<=0 || contract<=0 || source==null && field!=null ||
            parent!=null && (id!=0 || source!=null || person!=null) || auto is not (null or 0 or 1) ||
            auto==1 && (id!=0 || contract==null || source==null || field==null) || auto!=1 && contract!=null ||
            id>0 && source!=null && field==null || person!=null && (source!=null || id>0))
            throw new FormatException("Несовместимые параметры заполнения служебной записки.");
        foreach(var key in new[]{"readonly","noSign","prn","msg","noSendMsg"})
            if(query.TryGetValue(key,out var values) && values.Count!=1) throw new FormatException("Повтор параметра "+key);
        if(query.TryGetValue("prn",out var p) && !string.Equals(p,"yes",StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Для печати используйте prn=yes и номер сохранённой карточки.");
        foreach(var key in new[]{"docId","fieldId","parentID","currentperson","contractId","auto","docdir"}) query.Remove(key);
        return (new(source,field,parent,person,contract,auto==1)
        {
            Hint=incomplete?"Для автозаполнения нужны договор, документ и поле основания. Заполните записку вручную.":null
        },QueryHelpers.AddQueryString(uri.GetLeftPart(UriPartial.Path),query));
    }
}

internal interface IMemoInput
{
    Task DuringSelectionAsync(Func<Task> action,ClayDocumentEvents events);
    string? PendingText(string key);
}

internal sealed class MemoPage<T>(DocumentSession<T> session,IDocumentActor actor,IDocumentStore<T> store)
    : DocumentPage<T>(session,actor,store),IMemoInput where T:Memo
{
    internal string? Hint {get;set;}
    private int selections;
    /// <inheritdoc/>
    protected override bool Working=>selections!=0;
    string? IMemoInput.PendingText(string key)=>Session.Raw.GetValueOrDefault(key);
    async Task IMemoInput.DuringSelectionAsync(Func<Task> action,ClayDocumentEvents events)
    {
        selections++;
        try
        {
            var task=action();
            if(!task.IsCompleted && !events.Lifetime.IsCancellationRequested)await events.Changed();
            await task;
        }
        finally
        {
            selections--;
            if(!events.Lifetime.IsCancellationRequested && !Session.Revoked)await events.Changed();
        }
    }
    /// <inheritdoc/>
    protected override string Field(string path)=>path switch
    {
        "60" or "541" or "180" or "557" or "566"=>"Плательщик",
        "61" or "542" or "181" or "558" or "567"=>"Получатель",
        "62" or "544" or "182" or "560" or "569" or "Account"=>"Банк и счёт получателя",
        "CorrespondentAccount"=>"Счёт банка и корреспондент",
        "67" or "536" or "174" or "552" or "564"=>"Due",
        "68" or "537" or "184" or "553"=>"Amount",
        "69" or "538" or "173"=>"Валюта суммы",
        "178" or "PaymentCurrency"=>"Валюта платежа",
        "72" or "547" or "179" or "563" or "570"=>"Purpose",
        "1823" or "1824" or "1825"=>"Request",
        "561"=>"Kbk",
        "571"=>"Period",
        "1519" or "1520" or "Status"=>"Статус плательщика",
        "TaxKind"=>"Вид налога",
        "1441"=>"vat",
        "vat" or "budget" when Session.Input.Sections.Get<Allocation>(path) is {Rows.Length:>0} section
            =>section.CellKey(section.Rows[0].LocalId,"Amount"),
        _=>path
    };
}

internal sealed class Reader<T>(DocumentDefinition<T> definition,IDocumentStore<T> store,IDocumentActor actor,
    ISzDirectory directory,Launch launch,IDocumentMessages messages) where T:Memo
{
    internal Seed? Take(string? state)=>launch.Take(state);

    internal async Task<DocumentPage<T>> Open(DocumentEntry entry,Prefill? input,Uri? address,CancellationToken ct,Seed? seed=null)
    {
        // При навигации между карточками одного типа компонент редактора остаётся тем же.
        if(address!=null)_=Prefill.Parse(address);
        var user=await actor.CurrentAsync(ct);
        var source=await store.ReadAsync(entry.Id,ct);
        if(!source.HasForm && source.Editable && !entry.Print)
            source=source with {Content=source.Content with {Body=source.Content.Body with {Currency=source.Content.Body is Fiscal?183:null}}};
        var args=QueryHelpers.ParseQuery(address?.Query??"");
        var session=new DocumentSession<T>(definition,store,source,entry.Id,user.Id,entry.Print)
        {
            ViewOnly=args.TryGetValue("readonly",out var val) && val.ToString().ToLowerInvariant() is "yes" or "1",
            SuppressSignatures=args.TryGetValue("noSign",out var flag) && flag.ToString()!="0"
        };
        var page=new MemoPage<T>(session,actor,store){Hint=input?.Hint};
        if(entry.Print)return page;
        if(input?.Source!=null && session.Input.Body is Fiscal)
            throw new FormatException("Эта форма не принимает основание.");
        if(input?.Parent!=null && session.Input.Body is not TaxPayment)
            throw new FormatException("Копируется только налоговая записка.");
        if(!session.Editable)
        {
            if(input?.Source!=null || input?.Parent!=null || input?.Person!=null)
                page.Hint="Заполнение недоступно в режиме чтения.";
            return page;
        }
        var data=session.Input;
        var day=data.Header.Date;
        var memo=data.Body;
        if(input?.Parent is int parent)
        {
            if(memo is not TaxPayment || entry.Id!=0) throw new FormatException("Копируется только налоговая записка.");
            var from=await store.ReadAsync(parent,ct);
            from.Require(2328,parent,user.Id);
            if(!from.HasForm) throw new FormatException("Нет исходной электронной формы.");
            memo=from.Content.Body with { Due=null };
            data=data with { Header=data.Header with { Description=from.Content.Header.Description } };
        }
        else if(entry.Id==0 && seed!=null && seed.Actor==user.Id && seed.Type==definition.Map.Type && input?.Source==null)
        {
            memo=memo with { Payer=seed.Payer,Recipient=seed.Recipient,Account=seed.Account?.Id,Currency=seed.Account?.Currency??183 };
            if(memo is CurrencyTransfer fx) memo=(T)(Memo)(fx with {PaymentCurrency=seed.Account?.Currency});
        }
        else if(input?.Person is int person)
        {
            var payer=(await directory.Find(new("person",day,Payer:true),"",person,ct)).SingleOrDefault();
            if(payer?.Verified!=true) throw new FormatException("Плательщик недоступен или не проверен.");
            memo=memo with { Payer=person };
        }
        if(input?.Source is int basis)
        {
            var matches=new List<(BasisRule Rule,Choice Doc)>();
            foreach(var rule in definition.Bases.Where(x=>input.Field==null || x.FieldId==input.Field))
                if((await directory.Find(new("basis",day,rule.FieldId,Other:definition.Map.Type),"",basis,ct)).SingleOrDefault() is {} doc)
                    matches.Add((rule,doc));
            if(matches.Count!=1) throw new FormatException("Не удалось однозначно определить поле основания.");
            var (field,choice)=matches.Single();
            var connected=data.Links.Items.Where(x=>x.FieldId==field.FieldId).Select(x=>new BasisChoice(x.BasisId,x.BasisType));
            var import=field.Multiple && BasisImport.Monetary(choice.Kind);
            if(import)
            {
                data=await BasisImport.AddAsync(data,definition.Map.Type,field.FieldId,choice,directory,ct);
                memo=data.Body;
            }
            else data=data with { Links=data.Links.Set(field.FieldId,[..connected.Append(new(basis,choice.Kind)).Distinct()]) };
            if(input.Auto && input.Contract is int contract)
            {
                var key=definition.Bases.Single(x=>x.FieldId is 63 or 175 or 549).FieldId;
                var agreement=(await directory.Find(new("basis",day,key,Other:definition.Map.Type),"",contract,ct)).SingleOrDefault();
                if(agreement==null || SzRules.AutoRoute(agreement.Currency,agreement.Country)!=definition.Map.Type)
                    throw new FormatException("Договор не соответствует форме.");
                data=data with { Links=data.Links.Set(key,new BasisChoice(contract,agreement.Kind)) };
                if(field.FieldId==key && contract!=basis)
                    throw new FormatException("Переданы разные договоры.");
                var currency=agreement.Currency==0?183:agreement.Currency;
                if(choice.Currency!=0 && choice.Currency!=currency) throw new FormatException("Валюты договора и основания различаются.");
                if(agreement.Other<=0 || agreement.Manager<=0 || import && (agreement.Other!=memo.Payer || agreement.Manager!=memo.Recipient))
                    throw new FormatException("Стороны договора и основания не согласованы.");
                memo=memo with {Payer=agreement.Other,Recipient=agreement.Manager,
                    Amount=import?memo.Amount:field.FieldId==key?null:choice.Amount,Currency=currency};
                var template="";
                try
                {
                    var plan=await directory.ScheduleAsync(contract,choice.Kind,ct);
                    if(plan==null || choice.Stamp==null)page.Hint="Нет единственного графика договора. Проверьте сумму и дату вручную.";
                    else
                    {
                        var month=plan.Month(DateOnly.FromDateTime(choice.Stamp.Value));
                        var due=await plan.DueAsync(month,day,agreement,directory,ct);
                        var customer=(await directory.Find(new("person",due,Payer:true),"",memo.Payer,ct)).Single();
                        var contractor=(await directory.Find(new("person",due),"",memo.Recipient,ct)).Single();
                        template=plan.Describe(month,customer.Name??customer.Title,contractor.Name??contractor.Title);
                        if(template.Length>500)throw new FormatException();
                        if(plan.Amount is >0 && import && memo.Amount!=plan.Amount)
                            page.Hint="Сумма основания отличается от абонентской платы. Проверьте расчёт.";
                        memo=memo with {Due=due,Amount=!import && plan.Amount>0?plan.Amount:memo.Amount};
                        day=due;
                    }
                }
                catch(Exception) when(!ct.IsCancellationRequested)
                {
                    template="";
                    page.Hint="Не подтверждён график, календарь или шаблон договора. Сверьте реквизиты вручную.";
                }
                var prior=(await directory.Find(new("prior",day,contract,Other:definition.Map.Type,Kind:key),"",0,ct)).SingleOrDefault();
                var paymentCurrency=memo is CurrencyTransfer?currency:183;
                if(memo is CurrencyTransfer fx)memo=(T)(Memo)(fx with {PaymentCurrency=paymentCurrency});
                if(prior!=null)
                try
                {
                    var history=await store.ReadAsync(prior.Id,ct);
                    history.Require(definition.Map.Type,prior.Id,user.Id);
                    var old=history.Content.Body;
                    if(!history.HasForm || old.Payer!=memo.Payer || old.Recipient!=memo.Recipient ||
                        !history.Content.Links.Items.Any(x=>x.FieldId==key && x.BasisId==contract))
                        throw new FormatException("Не подтверждена предыдущая записка.");
                    if(old.Account is int primary)
                    {
                        var account=(await directory.Find(new("account",day,memo.Recipient,paymentCurrency,Kind:paymentCurrency==183?1:2),"",primary,ct)).SingleOrDefault();
                        if(account!=null && SzRules.Route(account.Currency,account.Country)==definition.Map.Type)
                        {
                            memo=memo with { Account=primary };
                            int? second=old switch {Correspondent c=>c.CorrespondentAccount,CurrencyTransfer x=>x.CorrespondentAccount,_=>null};
                            if(second!=null && (await directory.Find(new("account",day,account.Bank,paymentCurrency),"",second,ct)).SingleOrDefault() is {} valid)
                            {
                                if(memo is Correspondent c && valid.Country==188)memo=(T)(Memo)(c with {CorrespondentAccount=second});
                                if(memo is CurrencyTransfer x)memo=(T)(Memo)(x with {CorrespondentAccount=second});
                            }
                        }
                    }
                    data=data with {Header=data.Header with {Description=history.Content.Header.Description}};
                    if(old.Currency==currency && old.Amount==memo.Amount)
                    {
                        var sections=data.Sections;
                        foreach(var section in definition.Sections)
                        {
                            var copy=sections.Get<Allocation>(section);
                            if(!copy.Rows.IsEmpty)continue;
                            foreach(var line in history.Content.Sections.Get<Allocation>(section).Rows)copy=copy.Add(line.Data);
                            sections=sections.With(copy);
                        }
                        data=data with {Sections=sections};
                    }
                }
                catch(Exception) when(!ct.IsCancellationRequested)
                {
                    page.Hint="Предыдущая записка недоступна. Сверьте реквизиты вручную.";
                }
                if(template!="")data=data with {Header=data.Header with {Description=template}};
                if(memo is Domestic or Correspondent && memo.Amount is >0 && data.Sections.Get<Allocation>("vat").Rows.IsEmpty)
                {
                    var lines=await directory.Find(new("contract-lines",day,contract),"",null,ct);
                    if(lines.Length>0)
                    {
                        var rates=await directory.Find(new("vat",day,memo.Payer,Other:memo.Recipient),"",null,ct);
                        var positions=Settlement.ContractVat(lines,rates,memo.Amount.Value);
                        if(positions.Length==0)page.Hint="Проверьте распределение НДС по позициям договора вручную.";
                        else
                        {
                            var vat=data.Sections.Get<Allocation>("vat");
                            foreach(var line in positions)vat=vat.Add(line);
                            data=data with {Sections=data.Sections.With(vat)};
                        }
                    }
                }
                memo=Settlement.Rate(memo,data.Sections);
                if(memo.Account==null && agreement.Bank>0 &&
                   (await directory.Find(new("account",day,memo.Recipient,paymentCurrency,Kind:paymentCurrency==183?1:2),"",agreement.Bank,ct)).SingleOrDefault() is {} suggested &&
                   SzRules.Route(suggested.Currency,suggested.Country)==definition.Map.Type)
                    memo=memo with {Account=suggested.Id};
            }
        }
        if(entry.Id==0 && memo is Commercial commercial)
        {
            memo=(T)(Memo)(commercial with { PayerFor=commercial.PayerFor??commercial.Payer,RecipientFor=commercial.RecipientFor??commercial.Recipient });
            if(data.Links.Items.Any(x=>x.FieldId is 63 or 175 or 549))
            {
                data=await Agreements.CompleteAsync(data with {Body=memo},definition,directory,null,_=>Task.FromResult(false),ct);
                memo=data.Body;
            }
        }
        ct.ThrowIfCancellationRequested();
        if(data!=source.Content || memo!=source.Content.Body)
            session.Change(data with { Body=memo });
        return page;
    }

    internal async Task<object> Print(DocumentEntry entry,CancellationToken ct,bool approval=false)
    {
        if(approval && !typeof(Commercial).IsAssignableFrom(typeof(T)))throw new FormatException("Бланк неприменим к этому типу.");
        var page=await Open(entry,null,null,ct);
        var model=page.Session.Input;
        if(entry.Id<=0 || !page.Session.Source.HasForm) throw new FormatException("Электронная форма недоступна.");
        var body=model.Body;
        var day=body.Due??model.Header.Date;
        async Task<Choice?> Find(SzFilter filter,int? id)=>id is >0
            ?(await directory.Find(filter,"",id,ct)).SingleOrDefault():null;
        var person=new SzFilter("person",day);
        var payer=await Find(person,body.Payer);
        var recipient=await Find(person,body.Recipient);
        var currency=(body as CurrencyTransfer)?.PaymentCurrency??183;
        var account=approval || body.Recipient is not >0?null:
            await Find(new SzFilter("account",day,body.Recipient,currency,Kind:currency==183?1:2)
                {BankArea=body is Correspondent?-1:body is CurrencyTransfer?0:1},body.Account);
        var second=body switch {Correspondent c=>c.CorrespondentAccount,CurrencyTransfer x=>x.CorrespondentAccount,_=>null};
        var captions=new Dictionary<int,string>();
        var basis=new List<Choice>();
        foreach(var link in model.Links.Items.Where(x=>x.FieldId!=null && definition.Bases.Any(rule=>rule.FieldId==x.FieldId)))
        {
            var item=await Find(new("basis",day,link.FieldId,Other:definition.Map.Type),link.BasisId);
            if(item==null || item.Kind!=link.BasisType)continue;
            captions[item.Id]=item.Title;
            basis.Add(item);
        }
        var contract=model.Links.Items.FirstOrDefault(x=>x.FieldId is 63 or 175 or 549);
        var rateDate=Settlement.VatDate(model.Header.Date,day,basis);
        var labels=new Dictionary<(string,int),string>();
        var converted=new Dictionary<Guid,(decimal,decimal?)>();
        var fractions=new Dictionary<int,decimal?>();
        foreach(var set in model.Sections.Items)
        foreach(var item in model.Sections.Get<Allocation>(set.Key).Rows.Select(x=>x.Data.Item).Distinct())
        {
            if(set.Key=="budget" && contract==null) continue;
            var filter=set.Key=="budget"?new SzFilter("budget",day,contract!.BasisId):new("vat",rateDate,body.Payer,Other:body.Recipient);
            var label=await Find(filter,item);
            if(label==null)continue;
            labels[(set.Key,item)]=label.Title;
            if(set.Key=="vat")fractions[item]=label.Fraction;
        }
        if(approval && body is Domestic or Correspondent && body.Currency is int resource && resource!=183 && body.Due!=null)
        {
            var (mode,value)=body is Domestic d?(d.Mode,d.Rate):
                (((Correspondent)(Memo)body).Mode,((Correspondent)(Memo)body).Rate);
            if(mode is int rule)
            foreach(var row in model.Sections.Get<Allocation>("vat").Rows)
            {
                if(!fractions.TryGetValue(row.Data.Item,out var fraction))continue;
                try
                {
                    var rubles=await SzRules.ConvertAsync(row.Data.Amount,resource,rule,value,day,directory,ct);
                    converted[row.LocalId]=(rubles.Total,SzRules.Included(rubles.Total,fraction));
                }
                catch(DocumentRuleException) { /* Суммы в валюте документа печатаются с явной пометкой. */ }
            }
        }
        Choice? intermediary=null;
        if(!approval && second!=null && await BankChain.KeeperAsync(directory,body,day,currency,account,ct) is int keeper)
        {
            var linked=await Find(new SzFilter("account",day,keeper,currency)
                {Intermediary=true,BankArea=body is Correspondent?1:0},second);
            if(linked?.Manager==keeper && linked.Currency==currency)intermediary=linked;
        }
        var names=new PrintedNames(payer,recipient,account,await Find(new("currency",day),body.Currency),
            await Find(person,(body as Commercial)?.PayerFor),await Find(person,(body as Commercial)?.RecipientFor))
        {
            Payment=await Find(new("currency",day),currency),Bases=captions,Lines=labels,Rubles=converted,
            Intermediary=intermediary
        };
        var history=entry.Messages && !approval?await messages.ReadAsync(entry.Id,ct):[];
        return new { View=page.View,Names=names, Body=(Memo)model.Body,model.Sections,model.Links,Zone=entry.ClientZone,Approval=approval,
            Messages=history.Select(x=>new ClayPrintedMessage(x.Отправитель,x.Получатели,x.Сообщение,x.Отправлено)).ToArray() };
    }
}
