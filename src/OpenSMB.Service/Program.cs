using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenSMB.Core.Security;
using OpenSMB.Service.Engine;
using OpenSMB.Service.Ipc;
using OpenSMB.Service.Workers;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "OpenSMBService";
});

builder.Services.AddSingleton<ConfigStore>();
builder.Services.AddSingleton<Port445Manager>();
builder.Services.AddSingleton<OpenSmbServerEngine>();
builder.Services.AddSingleton<NamedPipeControlServer>();
builder.Services.AddHostedService<SmbHostWorker>();

var host = builder.Build();
await host.RunAsync();
