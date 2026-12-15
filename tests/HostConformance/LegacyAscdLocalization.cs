using System.Globalization;
using System.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using SkyCD.Plugin.FileFormat.NativeSkyCD;
using SkyCD.Plugin.Runtime.Factories;
using SkyCD.UI.Localization;
using SkyCD.Presentation.Localization;

namespace SkyCD.App.Tests;

internal static class LegacyAscdLocalization
{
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
