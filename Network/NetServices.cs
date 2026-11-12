namespace Laggy.Net;

/// <summary>Where each network service is created. Pages and the command line get their services from here.</summary>
internal static class NetServices
{
    private static IAsnLookup? _asn;

    public static NetConfig Config => NetConfigStore.Current;
    public static readonly IPinger Pinger = new Pinger();
    public static readonly IAdapterProbe Adapters = new AdapterProbe();
    public static readonly IGameDetector Games = new GameDetector(() => Config);
    public static readonly SnapshotStore Snapshots = new();
    public static IAsnLookup Asn => _asn ??= new CymruAsnLookup(Config.Asn);

    public static IDiagnoser Diagnoser() => new Diagnoser(Config, Adapters, Pinger,
        new RouteTracer(Pinger, Asn), new CloudflareLoadTester(Config.SpeedTest, Pinger), Games);
}
