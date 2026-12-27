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

    public event Action<AppSettings>? SettingsSaved;

    public JsonSettingsStore(AppPaths paths)
    {
        _paths = paths;
    }

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_paths.SettingsPath))
            {
                var defaults = new AppSettings();
                await SaveInternalAsync(defaults, ct).ConfigureAwait(false);
                return defaults;
            }

            string json = await File.ReadAllTextAsync(_paths.SettingsPath, ct).ConfigureAwait(false);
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
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await SaveInternalAsync(settings, ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
        SettingsSaved?.Invoke(settings);
    }

    public async Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default)
    {
        var defaults = new AppSettings();
        await SaveAsync(defaults, ct).ConfigureAwait(false);
        return defaults;
    }

    private async Task SaveInternalAsync(AppSettings settings, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.SettingsPath)!);
        string tempPath = _paths.SettingsPath + ".tmp";
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        await File.WriteAllTextAsync(tempPath, json, ct).ConfigureAwait(false);
        File.Move(tempPath, _paths.SettingsPath, overwrite: true);
    }
}

