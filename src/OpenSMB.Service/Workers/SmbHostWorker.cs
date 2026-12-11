using System.Runtime.Versioning;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenSMB.Service.Engine;
using OpenSMB.Service.Ipc;

namespace OpenSMB.Service.Workers;

[SupportedOSPlatform("windows")]
public sealed class SmbHostWorker : BackgroundService
{
    private readonly OpenSmbServerEngine _engine;
    private readonly NamedPipeControlServer _pipeServer;
    private readonly ILogger<SmbHostWorker> _logger;

    public SmbHostWorker(
        OpenSmbServerEngine engine,
        NamedPipeControlServer pipeServer,
        ILogger<SmbHostWorker> logger)
    {
        _engine = engine;
        _pipeServer = pipeServer;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pipeTask = _pipeServer.RunAsync(stoppingToken);

        _ = Task.Run(() =>
        {
            var result = _engine.Start();
            if (!result.Success)
            {
                _logger.LogWarning("Initial SMB start deferred: {Message}. Waiting for UI commands via Named Pipe.", result.Message);
            }
        }, stoppingToken);

        await pipeTask;
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _engine.Stop();
        return base.StopAsync(cancellationToken);
    }
}
