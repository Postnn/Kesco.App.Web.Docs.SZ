using Clayzor.Lib.Entities.Documents;
using Clayzor.Lib.Entities.Documents.SZ;
using Clayzor.Lib.Web.Controls.Components.Documents;
using Clayzor.Lib.Web.DBSelect.Documents;
using Microsoft.AspNetCore.WebUtilities;

namespace Kesco.App.Web.Docs.SZ;

/// <summary>Подписи платежа для статического бланка, разрешённые при запросе печати.</summary>
public sealed record PrintedNames(Choice? Payer,Choice? Recipient,Choice? Account,Choice? Currency,Choice? PayerFor,Choice? RecipientFor);

internal sealed record TaxSettings(SinglePayment? Single);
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
        return (new(source,field,parent,person,contract,auto==1),QueryHelpers.AddQueryString(uri.GetLeftPart(UriPartial.Path),query));
    }
}

internal sealed class MemoPage<T>(DocumentSession<T> session,IDocumentActor actor,IDocumentStore<T> store)
    : DocumentPage<T>(session,actor,store) where T:Memo
{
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
        var page=new MemoPage<T>(session,actor,store);
        if(entry.Print) return page;

        if(!session.Editable) return page;
        var data=session.Input;
        var day=data.Header.Date;
        var memo=data.Body;
        if(input?.Source!=null && memo is Fiscal)
            throw new FormatException("Эта форма не принимает основание.");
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
                if(import)SzRules.RequireAgreement((Commercial)(Memo)memo,day,agreement);
                memo=memo with { Payer=agreement.Other,Recipient=agreement.Manager,
                    Amount=import?memo.Amount:field.FieldId==key?null:choice.Amount,Currency=currency };
                var prior=(await directory.Find(new("prior",day,contract,Other:definition.Map.Type,Kind:key),"",0,ct)).SingleOrDefault();
                var paymentCurrency=memo is CurrencyTransfer?currency:183;
                if(memo is CurrencyTransfer fx)memo=(T)(Memo)(fx with {PaymentCurrency=paymentCurrency});
                if(prior!=null)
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
                if(memo.Account==null && agreement.Bank>0 &&
                   (await directory.Find(new("account",day,memo.Recipient,paymentCurrency,Kind:paymentCurrency==183?1:2),"",agreement.Bank,ct)).SingleOrDefault() is {} suggested &&
                   SzRules.Route(suggested.Currency,suggested.Country)==definition.Map.Type)
                    memo=memo with {Account=suggested.Id};
            }
        }
        if(entry.Id==0 && memo is Commercial commercial)
            memo=(T)(Memo)(commercial with { PayerFor=commercial.PayerFor??commercial.Payer,RecipientFor=commercial.RecipientFor??commercial.Recipient });
        ct.ThrowIfCancellationRequested();
        if(data!=source.Content || memo!=source.Content.Body)
            session.Change(data with { Body=memo });
        return page;
    }

    internal async Task<object> Print(DocumentEntry entry,CancellationToken ct)
    {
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
        var account=await Find(new("account",day,body.Recipient,(body as CurrencyTransfer)?.PaymentCurrency??183),body.Account);
        var names=new PrintedNames(payer,recipient,account,await Find(new("currency",day),body.Currency),
            await Find(person,(body as Commercial)?.PayerFor),await Find(person,(body as Commercial)?.RecipientFor));
        var history=entry.Messages?await messages.ReadAsync(entry.Id,ct):[];
        return new { View=page.View,Names=names, Body=(Memo)model.Body,model.Sections,model.Links,Zone=entry.ClientZone,
            Messages=history.Select(x=>new ClayPrintedMessage(x.Отправитель,x.Получатели,x.Сообщение,x.Отправлено)).ToArray() };
    }
}
