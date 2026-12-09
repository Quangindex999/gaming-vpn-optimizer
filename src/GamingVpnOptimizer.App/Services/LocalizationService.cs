using System.Windows;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.Services;

public sealed class LocalizationService
{
    private ResourceDictionary? _currentLangDict;
    public AppLanguage CurrentLanguage { get; private set; } = AppLanguage.English;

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
    }
}

