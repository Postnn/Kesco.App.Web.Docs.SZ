using System.Globalization;
using Clayzor.Lib.Entities.Documents.SZ;
using Microsoft.AspNetCore.WebUtilities;

namespace Kesco.App.Web.Docs.SZ;

/// <summary>Параметры, распознаваемые получателями Persons, Stores и BudgetLines. Режим возврата задаёт служба выбора.</summary>
internal static class DirectoryLinks
{
    internal static string? Address(IConfiguration config,string key)
    {
        if(!Uri.TryCreate(config[key],UriKind.Absolute,out var address) || address.Scheme is not ("http" or "https")
            || address.UserInfo.Length!=0 || address.Fragment.Length!=0)return null;
        return address.AbsoluteUri;
    }

    internal static string? Search(IConfiguration config,SzFilter filter,string? path,string text,int? selected=null)
    {
        if(filter.Source=="budget")
        {
            if(filter.Manager is not >0 || filter.BudgetRoot is not >0 || Address(config,"URI_budgetline_search") is not {} budget)
                return null;
            return QueryHelpers.AddQueryString(budget,new Dictionary<string,string?>
            {
                ["blineroot"]=filter.BudgetRoot.Value.ToString(CultureInfo.InvariantCulture),
                ["search"]=text,
                ["id"]=selected>0?selected.Value.ToString(CultureInfo.InvariantCulture):null
            });
        }
        bool store=filter.Source=="account";
        if(!store && filter.Source is not ("person" or "bank"))return null;
        var root=Address(config,store?"URI_store_search":"URI_person_search");
        if(root==null)return null;
        var query=new Dictionary<string,string?> { ["Search"]=text };
        if(store)
        {
            query["clid"]="31";
            query["StoreManager"]=filter.Manager?.ToString(CultureInfo.InvariantCulture);
            query["StoreResource"]=filter.Currency?.ToString(CultureInfo.InvariantCulture);
            query["StoreKeeper"]=filter.Other?.ToString(CultureInfo.InvariantCulture);
            query["StoreType"]=filter.Kind?.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            var bank=filter.Source=="bank";
            query["clid"]=bank?"30":filter.Payer || path=="За получателя"?"28":"29";
            query["PersonValidAt"]=filter.Day.ToString("yyyyMMdd",CultureInfo.InvariantCulture);
            if(filter.Payer)query["PersonAllBProject"]="1";
            if(bank || filter.Government)query["PersonType"]="1";
            if(bank && filter.BankArea==1)query["PersonArea"]="188";
        }
        return QueryHelpers.AddQueryString(root,query);
    }

    internal static string? Card(IConfiguration config,SzFilter filter,int id)
    {
        if(id<=0)return null;
        var key=filter.Source switch
        {
            "person" or "bank"=>"URI_person_form",
            "account"=>"URI_store_form",
            _=>null
        };
        return key!=null && Address(config,key) is {} url
            ? QueryHelpers.AddQueryString(url,"id",id.ToString(CultureInfo.InvariantCulture)):null;
    }
}
