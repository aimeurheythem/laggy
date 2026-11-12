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
    public static readonly IQosStore Qos = new PowerShellQosStore();
    /// <summary>One ETW session, shared by the Guard and the live monitor.</summary>
    public static readonly ITrafficMonitor Traffic = new EtwTrafficMonitor();
    public static readonly GuardService Guard = new(Games, Qos, Traffic, () => Config);

    public static readonly IGeoIp Geo = new IpInfoGeoIp(Config.GeoIp);
    public static readonly IRegionCatalog Regions = new RegionCatalog(() => Config);
    public static RegionTester RegionTester() => new(Pinger);
    public static DnsBenchmark DnsBenchmark() => new(new DnsClientQuery());
    public static readonly HourlyProbes Hourly = new(Games, Pinger, Adapters, () => Config);
    public static readonly LiveMonitor Live = new(Games, Pinger, Traffic, Adapters, Geo, () => Config);

    public static GuardCheck GuardCheck() => new(Qos, Pinger, Adapters, Config);

    public static IDiagnoser Diagnoser() => new Diagnoser(Config, Adapters, Pinger,
        new RouteTracer(Pinger, Asn), new CloudflareLoadTester(Config.SpeedTest, Pinger), Games);
}
