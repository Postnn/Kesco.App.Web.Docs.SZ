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

var app=builder.Build();
app.UseClayStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
if (drafts.Enabled) DraftKeyEndpoint.Map(app);
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
