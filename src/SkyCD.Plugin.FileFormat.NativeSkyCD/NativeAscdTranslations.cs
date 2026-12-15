using SkyCD.SDK.Services;
using SkyCD.SDK.Capabilities;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD;

public sealed class NativeAscdTranslations : IPluginCapability
{
    private static readonly EmbeddedTranslationCatalog Catalogs =
        new(typeof(NativeAscdTranslations).Assembly, "SkyCD.Plugin.FileFormat.NativeSkyCD.Translations.");

    public NativeAscdTranslations(ITranslationService registry) =>
        registry.RegisterCatalog(Catalogs);
}
