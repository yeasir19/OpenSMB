using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OpenSMB.Core.Ipc;
using OpenSMB.Core.Models;
using OpenSMB.Service.Engine;

namespace OpenSMB.Service.Ipc;

[SupportedOSPlatform("windows")]
public sealed class NamedPipeControlServer
{
    private readonly OpenSmbServerEngine _engine;
    private readonly Port445Manager _port445Manager;
    private readonly ILogger<NamedPipeControlServer> _logger;

    public NamedPipeControlServer(
        OpenSmbServerEngine engine,
        Port445Manager port445Manager,
        ILogger<NamedPipeControlServer> logger)
    {
        _engine = engine;
        _port445Manager = port445Manager;
        _logger = logger;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Named Pipe control server listening on \\\\.\\pipe\\{PipeName}", PipeConstants.PipeName);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var pipeSecurity = new PipeSecurity();
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    PipeAccessRights.FullControl,
                    AccessControlType.Allow));
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    PipeAccessRights.FullControl,
                    AccessControlType.Allow));

                await using var server = NamedPipeServerStreamAcl.Create(
                    PipeConstants.PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 65536,
                    outBufferSize: 65536,
                    pipeSecurity);

                await server.WaitForConnectionAsync(cancellationToken);
                await HandleClientAsync(server, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Named Pipe control loop error.");
                await Task.Delay(500, cancellationToken);
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
        await using var writer = new StreamWriter(server, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };

        var line = await reader.ReadLineAsync(ct);
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        PipeResponse response;
        try
        {
            var request = JsonSerializer.Deserialize<PipeRequest>(line);
            response = request is null
                ? PipeResponse.Fail("Invalid request.")
                : Dispatch(request);
        }
        catch (Exception ex)
        {
            response = PipeResponse.Fail(ex.Message);
        }

        await writer.WriteLineAsync(JsonSerializer.Serialize(response));
    }

    private PipeResponse Dispatch(PipeRequest request)
    {
        switch (request.Command)
        {
            case PipeCommands.GetStatus:
                return PipeResponse.Ok(_engine.GetStatus());

            case PipeCommands.GetConfig:
                return PipeResponse.Ok(_engine.GetConfig());

            case PipeCommands.SaveConfigAndReload:
                if (string.IsNullOrWhiteSpace(request.PayloadJson))
                    return PipeResponse.Fail("Missing config payload.");
                var cfg = JsonSerializer.Deserialize<AppConfig>(request.PayloadJson);
                if (cfg is null)
                    return PipeResponse.Fail("Could not parse config.");
                var reload = _engine.SaveConfigAndReload(cfg);
                return reload.Success ? PipeResponse.Ok(_engine.GetStatus(), reload.Message) : PipeResponse.Fail(reload.Message);

            case PipeCommands.StartServer:
                var start = _engine.Start();
                return start.Success ? PipeResponse.Ok(_engine.GetStatus(), start.Message) : PipeResponse.Fail(start.Message);

            case PipeCommands.StopServer:
                var stop = _engine.Stop();
                return stop.Success ? PipeResponse.Ok(_engine.GetStatus(), stop.Message) : PipeResponse.Fail(stop.Message);

            case PipeCommands.FreePort445:
                _engine.Stop();
                var freed = _port445Manager.FreePort445(_engine.GetConfig().Server.Port);
                return freed.Success ? PipeResponse.Ok(freed.State, freed.Message) : PipeResponse.Fail(freed.Message);

            case PipeCommands.RestoreWindowsSharing:
                _engine.Stop();
                var restored = _port445Manager.RestoreWindowsSharing();
                return restored.Success ? PipeResponse.Ok(restored.State, restored.Message) : PipeResponse.Fail(restored.Message);

            default:
                return PipeResponse.Fail($"Unknown command: {request.Command}");
        }
    }
}
