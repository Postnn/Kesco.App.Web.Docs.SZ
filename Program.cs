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
var single=int.TryParse(stp["Year"],out var year) && int.TryParse(stp["RecipientId"],out var recipient)
    && int.TryParse(stp["RecipientRSId"],out var account)
    ? new SinglePayment(year,recipient,account,stp["KBK"]??"",stp["Purpose"]??"") : null;
var years=config.GetSection("SZ:Periods");
int ReadYear(string key)=>int.TryParse(years[key],out var value)?value:0;
var profile=years.Exists()?new Generations(ReadYear("Date11"),ReadYear("Date12"),ReadYear("Date14"),ReadYear("Date17")):Generations.Legacy;
di.AddSingleton(profile);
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
app.UseDocumentPrint<PrintMemo>(["/sz1.aspx","/sz2.aspx","/sz3.aspx","/sz4.aspx","/sz5.aspx"], async (http,entry,kind) =>
{
    var provider=http.RequestServices;
    Task<object> Read<T>() where T:Memo => provider.GetRequiredService<Reader<T>>().Print(entry,http.RequestAborted);
    return await (http.Request.Path.Value?.ToLowerInvariant() switch
    {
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
