using System.Text.Json.Serialization;
using Tms.Api;
using Tms.Application;
using Tms.Infrastructure;
using Tms.Infrastructure.Persistence;
using Tms.Infrastructure.Production;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
});
builder.Services.AddTmsApplication();
builder.Services.AddTmsInfrastructure(builder.Configuration);

var app = builder.Build();
var modes = app.Services.GetRequiredService<IntegrationModes>();

// Početni podaci i usklađivanje simulacije sa stanjem skladišta.
using (var scope = app.Services.CreateScope())
{
    var store = app.Services.GetRequiredService<InMemoryStore>();
    var fresh = store.IsEmpty && app.Configuration.GetValue("Seed:Demo", true);
    if (fresh) SeedData.Run(scope.ServiceProvider);
    if (modes.AnySimulated) SimulationBootstrap.Sync(scope.ServiceProvider, fresh);
}
foreach (var (port, mode) in modes.Ports)
    app.Logger.LogInformation("Port {Port}: {Mode}", port, mode == IntegrationMode.Simulation ? "SIMULACIJA" : "PRODUKCIJA");

app.UseDefaultFiles();
app.UseStaticFiles();

// Svaki API zahtev je jedna poslovna operacija: ulazi kroz kapiju, a greške se vraćaju u jednom obliku.
app.Use(async (ctx, next) =>
{
    if (!ctx.Request.Path.StartsWithSegments("/api")) { await next(); return; }
    var gate = ctx.RequestServices.GetRequiredService<IOperationGate>();
    using var _ = await gate.EnterAsync(ctx.RequestAborted);
    var op = ctx.Request.Headers["X-Operator"].FirstOrDefault();
    ctx.RequestServices.GetRequiredService<IOperatorContext>().Name = string.IsNullOrWhiteSpace(op) ? null : Uri.UnescapeDataString(op);
    try
    {
        await next();
        await ctx.RequestServices.GetRequiredService<ITmsStore>().SaveChangesAsync(ctx.RequestAborted);
    }
    catch (TmsException ex) { await Fail(ctx, ex.StatusCode, ex.Message, ex.Details); }
    catch (IntegrationNotImplementedException ex) { await Fail(ctx, 501, ex.Message, Array.Empty<string>()); }
    catch (BadHttpRequestException ex) { await Fail(ctx, 400, "Neispravan zahtev: " + ex.Message, Array.Empty<string>()); }
    catch (System.Text.Json.JsonException ex) { await Fail(ctx, 400, "Neispravan JSON: " + ex.Message, Array.Empty<string>()); }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        app.Logger.LogError(ex, "Neočekivana greška");
        await Fail(ctx, 500, "Neočekivana greška: " + ex.Message, Array.Empty<string>());
    }
});

app.MapTmsEndpoints(modes);
app.Run();

static Task Fail(HttpContext ctx, int status, string error, IReadOnlyList<string> details)
{
    if (ctx.Response.HasStarted) return Task.CompletedTask;
    ctx.Response.StatusCode = status;
    return ctx.Response.WriteAsJsonAsync(new { error, details });
}

public partial class Program { }
