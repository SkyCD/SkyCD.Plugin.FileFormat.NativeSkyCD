using SkyCD.SDK.Capabilities;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD;

public sealed class NativeAscdTranslations : IPluginCapability, ITranslationRegistryConsumer
{
    private static readonly EmbeddedTranslationCatalog Catalogs =
        new(typeof(NativeAscdTranslations).Assembly, "SkyCD.Plugin.FileFormat.NativeSkyCD.Translations.");

    public void InitializeTranslationRegistry(ITranslationRegistry registry) =>
        registry.RegisterCatalog(Catalogs);
}
