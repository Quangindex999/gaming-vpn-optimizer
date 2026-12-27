namespace GamingVpnOptimizer.Core.Models;

public enum VpnProtocol
{
    WireGuard = 0,
    OpenVpnUdp = 1,
    OpenVpnTcp = 2
}

public enum ServerHealthStatus
{
    Unknown = 0,     // Gray
    Offline = 1,     // Gray
    Poor = 2,        // Red
    Average = 3,     // Yellow
    Good = 4,        // Blue
    Excellent = 5    // Green
}

public enum ConnectionState
{
    Disconnected = 0,
    Scanning = 1,
    Connecting = 2,
    Verifying = 3,
    Connected = 4,
    Reconnecting = 5,
    Disconnecting = 6,
    Failed = 7
}

public enum ServerSelectionMode
{
    AutoLowestPing = 0,
    AutoSmartScore = 1,
    Manual = 2
}

public enum SmartConnectStrategy
{
    LowestVpnPing = 0,
    BestRobloxRoute = 1
}

public enum ServerSortBy
{
    LowestPing = 0,
    LowestJitter = 1,
    LowestPacketLoss = 2,
    HighestDownloadSpeed = 3,
    HighestUploadSpeed = 4,
    LowestServerLoad = 5,
    Country = 6,
    Availability = 7,
    SmartScore = 8
}

public enum ProbeMethod
{
    None = 0,
    IcmpEcho = 1,
    TcpConnect = 2,
    UdpReachability = 3,
    Unreachable = 4
}

public enum RegionAccessStatus
{
    Unverified = 0,
    Unknown = 1,
    Allowed = 2,
    Restricted = 3
}

public enum FeatureVerificationStatus
{
    Implemented = 0,
    Tested = 1,
    Failed = 2,
    Unsupported = 3,
    RequiresExternalConfiguration = 4
}

public enum OptimizationCategory
{
    Gaming = 0,
    Network = 1
}

public enum OptimizationProfileType
{
    Balanced = 0,
    Gaming = 1,
    MaximumPerformance = 2,
    Custom = 3
}

public enum OptimizationApplyOutcome
{
    Success = 0,
    NoChangeNeeded = 1,
    RequiresAdmin = 2,
    Unsupported = 3,
    Failed = 4,
    RebootRequired = 5
}

public enum AppLanguage
{
    English = 0,
    Vietnamese = 1
}

public enum AppThemeMode
{
    System = 0,
    Light = 1,
    Dark = 2
}

public enum AppWindowStartupMode
{
    Maximized = 0,
    StandardWindow = 1,
    RememberLast = 2
}

public enum UiExperienceMode
{
    Standard = 0,
    Advanced = 1
}

public enum SessionLifecycleStatus
{
    Active = 0,
    Disconnected = 1,
    Interrupted = 2,
    Failed = 3
}

