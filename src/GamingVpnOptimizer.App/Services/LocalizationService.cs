using System.Windows;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.Services;

public sealed class LocalizationService
{
    private ResourceDictionary? _currentLangDict;
    public AppLanguage CurrentLanguage { get; private set; } = AppLanguage.English;
    public event Action<AppLanguage>? LanguageChanged;

    public void ApplyLanguage(AppLanguage language)
    {
        CurrentLanguage = language;
        string uriStr = language == AppLanguage.Vietnamese
            ? "Resources/Strings.vi.xaml"
            : "Resources/Strings.en.xaml";

        var newDict = new ResourceDictionary { Source = new Uri(uriStr, UriKind.Relative) };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (_currentLangDict is not null)
        {
            merged.Remove(_currentLangDict);
        }
        merged.Add(newDict);
        _currentLangDict = newDict;

        LanguageChanged?.Invoke(language);
    }

    public string Get(string key, string fallback = "")
    {
        if (_currentLangDict is not null && _currentLangDict.Contains(key) && _currentLangDict[key] is string s)
            return s;

        if (Application.Current?.TryFindResource(key) is string res)
            return res;

        return fallback;
    }

    public bool IsVietnamese => CurrentLanguage == AppLanguage.Vietnamese;
}
