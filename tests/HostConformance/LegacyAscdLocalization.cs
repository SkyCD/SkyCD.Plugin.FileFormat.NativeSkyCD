using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using SkyCD.Plugin.FileFormat.NativeSkyCD;
using SkyCD.Plugin.Runtime.Factories;
using SkyCD.UI.Localization;
using SkyCD.Presentation.Localization;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.SDK.FileFormats.Reading;
using SkyCD.SDK.Database.Catalog.Items;

namespace SkyCD.App.Tests;

internal static class LegacyAscdLocalization
{
    internal static async Task<CatalogItemCollection> ReadCatalogAsync(IFileReaderCapability reader, string path)
    {
        var catalog = new CatalogItemCollection([]);
        await reader.ReadAsync(path, catalog);
        return catalog;
    }

    internal static async Task<CatalogItem[]> ReadRecordsAsync(IFileReaderCapability reader, string path)
    {
        using var catalog = await ReadCatalogAsync(reader, path);
        return [.. catalog.Items];
    }

    internal static NativeAscdPlugin CreateReader(string cultureName)
    {
        var localizer = new LocalizationService();
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        var originalDefaultCulture = CultureInfo.DefaultThreadCurrentCulture;
        var originalDefaultUiCulture = CultureInfo.DefaultThreadCurrentUICulture;
        try
        {
            localizer.SetCulture(CultureInfo.GetCultureInfo(cultureName));
        }
        finally
        {
            CultureInfo.DefaultThreadCurrentCulture = originalDefaultCulture;
            CultureInfo.DefaultThreadCurrentUICulture = originalDefaultUiCulture;
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }

        var factory = new DiscoveredPluginFactory(resolveTranslations: namespaceName =>
        {
            var scope = localizer.ForNamespace(namespaceName);
            return (key => scope.Get(key), (key, arguments) => scope.Format(key, arguments));
        });
        var plugin = factory.BuildFromAssembly(typeof(NativeAscdPlugin).Assembly);
        new PluginTranslationRegistry(localizer, NullLogger<PluginTranslationRegistry>.Instance).Refresh([plugin]);
        return plugin.Capabilities.OfType<NativeAscdPlugin>().Single();
    }
}
