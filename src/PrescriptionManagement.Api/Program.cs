using PrescriptionManagement.Api.Authentication;

var builder = WebApplication.CreateBuilder(args);
builder.AddStaffSessions();
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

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

app.UseExceptionHandler();
app.UseStatusCodePages();
app.Use(SessionEndpoints.Guard);
app.MapStaffSessions();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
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
