using ShadowDiff.Proxy;
using ShadowDiff.Proxy.Capture;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddShadowDiff(builder.Configuration);
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

var app = builder.Build();

app.MapShadowDiff();

// The tee runs inside the proxy pipeline, so it only ever sees proxied traffic. Supplying a pipeline
// replaces YARP's default one, so the default steps are re-added after the tee.
app.MapReverseProxy(proxy =>
{
    proxy.UseMiddleware<ShadowTeeMiddleware>();
    proxy.UseSessionAffinity();
    proxy.UseLoadBalancing();
    proxy.UsePassiveHealthChecks();
});

app.Run();

/// <summary>Entry point; public partial for test hosts.</summary>
public partial class Program;
