using SkyCD.SDK.Localization;
using SkyCD.SDK.Plugins;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD;

public sealed class NativeAscdTranslations : IPluginCapability
{
    private static readonly EmbeddedTranslationCatalog Catalogs =
        new(typeof(NativeAscdTranslations).Assembly, "SkyCD.Plugin.FileFormat.NativeSkyCD.Translations.");

    public NativeAscdTranslations(ITranslationService registry) =>
        registry.RegisterCatalog(Catalogs);
}
