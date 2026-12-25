using SheriffServer.Services;

NetworkServer server = new NetworkServer(8888);

await server.StartAsync();

Console.ReadLine();