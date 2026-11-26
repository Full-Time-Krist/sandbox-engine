using Server;
using Shared.Modding;
using Shared.Networking;
using Shared.Protocol;

namespace Client;

/// <summary>Один игровой сеанс: встроенный сервер, его поток и клиентское соединение.</summary>
internal sealed class LocalGameSession : IDisposable
{
    private readonly GameServer _server;

    public IConnection<ClientMessage, ServerMessage> Connection { get; }
    public ServerHost Host { get; }
    public IReadOnlyList<ModInfo> Mods { get; }

    private LocalGameSession(GameServer server, ServerHost host,
        IConnection<ClientMessage, ServerMessage> connection, IReadOnlyList<ModInfo> mods)
    {
        _server = server;
        Host = host;
        Connection = connection;
        Mods = mods;
    }

    public static LocalGameSession Start(string savePath, int? seed, (int X, int Z)? spawnColumn,
        Shared.GameMode? defaultMode, string modsDirectory)
    {
        var mods = ModDiscovery.Discover(modsDirectory);
        var server = new GameServer(seed, spawnColumn: spawnColumn, savePath: savePath, defaultMode: defaultMode, mods: mods);
        ServerHost? host = null;
        try
        {
            var (client, serverSide) = LocalConnection.CreatePair<ClientMessage, ServerMessage>();
            server.Connect(serverSide);
            host = new ServerHost(server);
            host.Start();
            return new LocalGameSession(server, host, client, mods);
        }
        catch
        {
            try { host?.Dispose(); }
            finally { server.Dispose(); }
            throw;
        }
    }

    public void Dispose()
    {
        try { Host.Dispose(); }
        finally { _server.Dispose(); }
    }
}
