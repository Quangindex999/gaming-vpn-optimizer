namespace GamingVpnOptimizer.Data;

public sealed class AppPaths
{
    public string BaseDirectory { get; }
    public string DatabasePath => Path.Combine(BaseDirectory, "gaming_vpn_optimizer.db");
    public string SettingsPath => Path.Combine(BaseDirectory, "settings.json");
    public string VaultDirectory => Path.Combine(BaseDirectory, "vault");
    public string LogsDirectory => Path.Combine(BaseDirectory, "logs");
    public string RuntimeTempDirectory => Path.Combine(BaseDirectory, "runtime");

    public AppPaths(string? baseDirectory = null)
    {
        BaseDirectory = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GamingVpnOptimizer");

        Directory.CreateDirectory(BaseDirectory);
        Directory.CreateDirectory(VaultDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(RuntimeTempDirectory);
    }
}

