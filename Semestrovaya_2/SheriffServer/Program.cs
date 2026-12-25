using SheriffServer.Services;

using var certificate = ServerCertificate.Create();
var server = new NetworkServer(System.Net.IPAddress.Any, 8888, certificate);

await server.StartAsync(publishLocalFingerprint: true);
