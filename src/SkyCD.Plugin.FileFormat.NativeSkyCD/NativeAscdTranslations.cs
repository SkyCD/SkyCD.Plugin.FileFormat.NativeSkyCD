using System.Collections.Generic;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD;

public sealed class NativeAscdTranslations : ILocalizationPluginCapability
{
    private static readonly EmbeddedTranslationCatalog Catalogs =
        new(typeof(NativeAscdTranslations).Assembly, "SkyCD.Plugin.FileFormat.NativeSkyCD.Translations.");

    public IReadOnlyDictionary<string, string> GetTranslations() => Catalogs.GetTranslations();

    public IEnumerable<string> GetSupportedCultures() => Catalogs.GetSupportedCultures();

    public string? GetCatalog(string cultureName) => Catalogs.GetCatalog(cultureName);
}
