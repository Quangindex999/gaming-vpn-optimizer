using System.Text.Json;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Data;

public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly AppPaths _paths;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public JsonSettingsStore(AppPaths paths)
    {
        _paths = paths;
    }

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (!File.Exists(_paths.SettingsPath))
            {
                var defaults = new AppSettings();
                await SaveInternalAsync(defaults, ct);
                return defaults;
            }

            string json = await File.ReadAllTextAsync(_paths.SettingsPath, ct);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            await SaveInternalAsync(settings, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default)
    {
        var defaults = new AppSettings();
        await SaveAsync(defaults, ct);
        return defaults;
    }

    private async Task SaveInternalAsync(AppSettings settings, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.SettingsPath)!);
        string tempPath = _paths.SettingsPath + ".tmp";
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        await File.WriteAllTextAsync(tempPath, json, ct);
        File.Move(tempPath, _paths.SettingsPath, overwrite: true);
    }
}

