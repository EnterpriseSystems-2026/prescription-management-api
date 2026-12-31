using Microsoft.AspNetCore.HttpOverrides;
using PrescriptionManagement.Api.Authentication;

var builder = WebApplication.CreateBuilder(args);
builder.AddStaffSessions();
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

if (builder.Configuration.GetValue<bool>("ForwardedHeaders:Enabled"))
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    });
}

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.TraceIdentifier;
    };
});
builder.Services.AddOpenApi();

var app = builder.Build();

if (app.Configuration.GetValue<bool>("ForwardedHeaders:Enabled"))
{
    app.UseForwardedHeaders();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.Use(SessionEndpoints.Guard);
app.MapStaffSessions();

if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "Drugs 4U Prescription Management API v1");
        options.RoutePrefix = "swagger";
    });
}

// Host readiness only. No persistence or staff session is required to start this baseline.
app.MapGet("/health/ready", (HttpResponse response) =>
{
    response.Headers.CacheControl = "no-store";
    return TypedResults.Ok(new Readiness("ready"));
})
.WithName("GetReadiness")
.WithSummary("Check that the API host can serve requests.");

app.Run();

internal sealed record Readiness(string Status);

// Expose the entry point to WebApplicationFactory.
public partial class Program { }
