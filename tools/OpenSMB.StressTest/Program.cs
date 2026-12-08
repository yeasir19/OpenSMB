using System.Collections.Concurrent;
using System.Net;
using SMBLibrary;
using SMBLibrary.Client;

// Usage: OpenSMB.StressTest [hostIp] [shareName] [username] [password] [sessionCount]
string host = args.Length > 0 ? args[0] : "127.0.0.1";
string shareName = args.Length > 1 ? args[1] : "Public";
string username = args.Length > 2 ? args[2] : "admin";
string password = args.Length > 3 ? args[3] : "ChangeMe123!";
int targetSessions = args.Length > 4 && int.TryParse(args[4], out var n) ? n : 35;

Console.WriteLine("=== OpenSMB Multi-Session Stress Tester ===");
Console.WriteLine($"Host     : {host}");
Console.WriteLine($"User     : {username}");
Console.WriteLine($"Sessions : {targetSessions} simultaneous independent SMB2/3 connections");
Console.WriteLine();

// Preflight: list available shares so mismatched share names are caught immediately
var probe = new SMB2Client();
if (!probe.Connect(IPAddress.Parse(host), SMBTransportType.DirectTCPTransport))
{
    Console.WriteLine($"ERROR: Could not connect to {host}:445. Is OpenSMB running?");
    return;
}

var probeLogin = probe.Login(string.Empty, username, password);
if (probeLogin != NTStatus.STATUS_SUCCESS)
{
    Console.WriteLine($"ERROR: Login failed for '{username}': {probeLogin}");
    probe.Disconnect();
    return;
}

var availableShares = probe.ListShares(out var listStatus);
probe.Logoff();
probe.Disconnect();

if (listStatus == NTStatus.STATUS_SUCCESS && availableShares is { Count: > 0 })
{
    Console.WriteLine("Available shares on server: " + string.Join(", ", availableShares));
    if (!availableShares.Any(s => string.Equals(s, shareName, StringComparison.OrdinalIgnoreCase)))
    {
        Console.WriteLine($"NOTE: Share '{shareName}' was not found; switching automatically to '{availableShares[0]}'.");
        shareName = availableShares[0];
    }
}
Console.WriteLine($"Testing share: \\\\{host}\\{shareName}");
Console.WriteLine();

var activeClients = new ConcurrentBag<SMB2Client>();
int succeeded = 0;
int failed = 0;

await Parallel.ForEachAsync(Enumerable.Range(1, targetSessions), new ParallelOptions { MaxDegreeOfParallelism = 20 }, async (id, _) =>
{
    await Task.Yield();
    var client = new SMB2Client();
    try
    {
        // Pass host string (not IPAddress) so SMB2Client populates server name properly for SMB2 TreeConnect
        bool connected = client.Connect(host, SMBTransportType.DirectTCPTransport);
        if (!connected)
        {
            Interlocked.Increment(ref failed);
            Console.WriteLine($"[#{id:00}] TCP Connect failed.");
            return;
        }

        var loginStatus = client.Login(string.Empty, username, password);
        if (loginStatus != NTStatus.STATUS_SUCCESS)
        {
            Interlocked.Increment(ref failed);
            Console.WriteLine($"[#{id:00}] Login failed: {loginStatus}");
            client.Disconnect();
            return;
        }

        var fileStore = client.TreeConnect(shareName, out var treeStatus);
        if (treeStatus != NTStatus.STATUS_SUCCESS || fileStore is null)
        {
            Interlocked.Increment(ref failed);
            Console.WriteLine($"[#{id:00}] TreeConnect failed: {treeStatus}");
            client.Logoff();
            client.Disconnect();
            return;
        }

        activeClients.Add(client);
        var count = Interlocked.Increment(ref succeeded);
        Console.WriteLine($"[#{id:00}] CONNECTED & MOUNTED ({count}/{targetSessions})");
    }
    catch (Exception ex)
    {
        Interlocked.Increment(ref failed);
        Console.WriteLine($"[#{id:00}] Exception: {ex.Message}");
    }
});

Console.WriteLine();
Console.WriteLine($"RESULT: {succeeded} active simultaneous sessions opened, {failed} failed.");
Console.WriteLine("Check your OpenSMB Dashboard now — all sessions are live under 'ACTIVE SESSIONS'!");
Console.WriteLine("Press ENTER to cleanly disconnect all test sessions...");
Console.ReadLine();

foreach (var client in activeClients)
{
    try
    {
        client.Logoff();
        client.Disconnect();
    }
    catch { }
}

Console.WriteLine("All test sessions disconnected.");
