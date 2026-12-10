using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenSMB.Core.Security;
using OpenSMB.Service.Engine;
using OpenSMB.Service.Ipc;
using OpenSMB.Service.Logging;
using OpenSMB.Service.Workers;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "OpenSMBService";
});

var configStore = new ConfigStore();
var logBuffer = new InMemoryLogBuffer();

builder.Services.AddSingleton(configStore);
builder.Services.AddSingleton(logBuffer);
builder.Logging.AddProvider(new RollingFileLoggerProvider(configStore, logBuffer));

builder.Services.AddSingleton<Port445Manager>();
builder.Services.AddSingleton<OpenSmbServerEngine>();
builder.Services.AddSingleton<NamedPipeControlServer>();
builder.Services.AddHostedService<SmbHostWorker>();

var host = builder.Build();
await host.RunAsync();
