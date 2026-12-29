using Clayzor.Lib.Entities.Documents.SZ;
using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.Documents;
using Clayzor.Lib.Entities.MedicalTests;
using Clayzor.Lib.Web.Controls;
using Clayzor.Lib.Web.Controls.Components.Documents;
using Clayzor.Lib.Web.Controls.Components.Presence;
using Clayzor.Lib.Web.Controls.Services;
using Clayzor.Lib.Web.Controls.Themes;
using Clayzor.Lib.Web.Settings;
using Kesco.App.Web.Docs.SZ;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor.Extensions;
using MudBlazor.Extensions.Options;
using MudBlazor.Services;

var directory = Environment.GetEnvironmentVariable("CLAYZOR_CONFIG");
ClayCorporateCulture.Apply(directory);
var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
config.AddClayDeployment(builder.Environment.ContentRootPath, directory).AddEnvironmentVariables();
DapperColumnMapper.Initialize();

var di = builder.Services;
di.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
di.AddAuthorization(policy => policy.FallbackPolicy = policy.DefaultPolicy);
di.AddHttpContextAccessor();
di.AddCascadingAuthenticationState();
di.AddRazorComponents().AddInteractiveServerComponents();
di.AddMudServices();
di.AddMudExtensions(o => o.WithDefaultDialogOptions(d => d.DragMode = MudDialogDragMode.Simple));
di.AddSingleton(config.BindClaySettings());
di.AddScoped<ClayErrorService>();
di.AddScoped<ISqlErrorHandler>(s => s.GetRequiredService<ClayErrorService>());
di.AddScoped<ClayDbReconnectService>();
di.AddScoped<ClaySelectAdvancedSearchService>();
di.AddScoped<ClayFormWindowService>();
di.AddSingleton<ClayDialogRegistry>();
di.AddClayEntityPresence();
di.AddDocumentEditors();
var drafts = config.BindClayDraftSettings();
di.AddSingleton(drafts);
di.AddScoped<ClayDraftService>();

foreach (var source in new[]{"DS_user","DS_resource","DS_doc","DS_person"})
    di.AddKeyedScoped<DbManager>(source,(s,_) => new DbManager(config.RequireConnection(source),
        s.GetRequiredService<ISqlErrorHandler>(), impersonationIdentityResolver: () => ClaySqlWindowsIdentity.ResolveAsync(s)));
di.AddScoped(s => s.GetRequiredKeyedService<DbManager>("DS_user"));
di.AddInventoryThemePreferences(async s => (await s.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync()).User,
    _ => new ClayAppSettings { ConnectionString=config.RequireConnection("DS_user") });
di.AddScoped<IDocumentActor>(s => new DocumentActor(s.GetRequiredService<DbManager>(),async () =>
{
    var user=s.GetRequiredService<IHttpContextAccessor>().HttpContext?.User ??
        (await s.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync()).User;
    return user.Identity?.IsAuthenticated==true ? user.Identity.Name : null;
}));
di.AddScoped(s => new DocumentSources(s.GetRequiredKeyedService<DbManager>("DS_doc"),s.GetRequiredService<DbManager>(),
    s.GetRequiredKeyedService<DbManager>("DS_person"),s.GetRequiredKeyedService<DbManager>("DS_resource"),
    s.GetRequiredService<IDocumentActor>()));
di.AddScoped<IDocumentMessages,SqlDocumentMessages>();

di.AddScoped<ISzDirectory>(s=>new SzDirectory(s.GetRequiredService<DocumentSources>(),
    config.GetConnectionString("DS_errors") is {Length:>0} requests
        ? new DbManager(requests,s.GetRequiredService<ISqlErrorHandler>(),impersonationIdentityResolver:()=>ClaySqlWindowsIdentity.ResolveAsync(s))
        : null));
di.AddScoped<Launch>();
var stp=config.GetSection("STP");
var single=SinglePayment.From(stp["Year"],stp["RecipientId"],stp["RecipientRSId"],stp["KBK"],stp["Purpose"]);
var years=config.GetSection("SZ:Periods");
int ReadYear(string key)=>int.TryParse(years[key],out var value)?value:0;
var profile=years.Exists()?new Generations(ReadYear("Date11"),ReadYear("Date12"),ReadYear("Date14"),ReadYear("Date17")):Generations.Legacy;
di.AddSingleton(profile);
di.AddSingleton(new TaxSettings(single));
di.AddScoped(s=>SzDefinitions.Register(single,profile,s.GetRequiredService<ISzDirectory>()));
Register<Domestic>(2294);
Register<Correspondent>(2327);
Register<CurrencyTransfer>(2295);
Register<TaxPayment>(2328);
Register<Contributions>(2329);
void Register<T>(int code) where T:Memo
{
    di.AddScoped(s=>s.GetRequiredService<DocumentRegistry>().Get<T>(code));
    di.AddScoped<IDocumentStore<T>>(s=>SzStore.Create(s.GetRequiredService<DocumentSources>(),s.GetRequiredService<DocumentDefinition<T>>()));
    di.AddScoped<Reader<T>>();
}

var app=builder.Build();
app.UseClayStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
if (drafts.Enabled) DraftKeyEndpoint.Map(app);

// Входы V3 ведут только на статический бланк. Канонический путь сохраняет PathBase для общей статики.
foreach(var form in new[]{"sz1","sz2","sz3"})
    app.MapMethods($"/V/{form}p1.aspx",["GET","HEAD"],(HttpContext http)=>
    {
        var request=http.Request;
        http.Response.Headers.CacheControl="private, no-store";
        if(request.Query.TryGetValue("prn",out var flag) && !string.Equals(flag,"yes",StringComparison.OrdinalIgnoreCase))
            return Results.BadRequest("Неверный режим печати.");
        var query=QueryString.Create("prn","yes");
        foreach(var key in new[]{"Id","tz"})
            if(request.Query.TryGetValue(key,out var value))
            {
                if(value.Count!=1)return Results.BadRequest("Повтор параметра печати.");
                query=query.Add(key,value.ToString());
            }
        return Results.LocalRedirect($"{request.PathBase}/{form}p1.aspx{query}");
    });
app.UseDocumentPrint<PrintMemo>(["/sz1.aspx","/sz2.aspx","/sz3.aspx","/sz4.aspx","/sz5.aspx",
    "/sz1p1.aspx","/sz2p1.aspx","/sz3p1.aspx"], async (http,entry,kind) =>
{
    var provider=http.RequestServices;
    Task<object> Read<T>(bool approval=false) where T:Memo => provider.GetRequiredService<Reader<T>>().Print(entry,http.RequestAborted,approval);
    return await (http.Request.Path.Value?.ToLowerInvariant() switch
    {
        "/sz1p1.aspx"=>Read<Domestic>(true),
        "/sz2p1.aspx"=>Read<Correspondent>(true),
        "/sz3p1.aspx"=>Read<CurrencyTransfer>(true),
        "/sz1.aspx"=>Read<Domestic>(),
        "/sz2.aspx"=>Read<Correspondent>(),
        "/sz3.aspx"=>Read<CurrencyTransfer>(),
        "/sz4.aspx"=>Read<TaxPayment>(),
        "/sz5.aspx"=>Read<Contributions>(),
        _=>throw new FormatException("Не выбран вид служебной записки.")
    });
});
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
