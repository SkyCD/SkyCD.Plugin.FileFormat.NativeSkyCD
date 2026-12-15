using SkyCD.SDK.Services;
using System.Globalization;
using System.IO;
using SkyCD.SDK.Localization;
using YamlDotNet.RepresentationModel;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Tests;

internal static class LegacyAscdReaderFixture
{
    internal static NativeAscdPlugin CreateReader(string culture = "en") => new(new CatalogTranslations(culture));

    private sealed class CatalogTranslations(string culture) : ITranslationService
    {
        public void RegisterCatalog(EmbeddedTranslationCatalog catalog) { }

        public System.Collections.Generic.IReadOnlyList<SkyCD.SDK.Capabilities.AutoTranslation.ConfiguredAutomaticTranslator>
            ConfiguredAutomaticTranslators => [];

        public System.Threading.Tasks.Task<string> DoAutomaticTranslatationAsync(string serviceId, string text,
            string? langFrom, string langTo, System.Threading.CancellationToken cancellationToken = default) =>
            throw new System.NotSupportedException();

        private static readonly EmbeddedTranslationCatalog Catalog = LoadCatalog();

        public string Get(string key)
        {
            var yaml = new YamlStream();
            using var input = new StringReader(Catalog.GetCatalog(culture)!);
            yaml.Load(input);
            var node = yaml.Documents[0].RootNode;
            foreach (var segment in key.Split('.'))
            {
                node = ((YamlMappingNode)node).Children[new YamlScalarNode(segment)];
            }

            return ((YamlScalarNode)node).Value!;
        }

        public string Format(string key, params object[] arguments) =>
            string.Format(CultureInfo.InvariantCulture, Get(key), arguments);

        private static EmbeddedTranslationCatalog LoadCatalog()
        {
            var registry = new TestRegistry();
            _ = new NativeAscdTranslations(registry);
            return registry.Catalog!;
        }
    }

    private sealed class TestRegistry : ITranslationService
    {
        public System.Collections.Generic.IReadOnlyList<SkyCD.SDK.Capabilities.AutoTranslation.ConfiguredAutomaticTranslator>
            ConfiguredAutomaticTranslators => [];

        public System.Threading.Tasks.Task<string> DoAutomaticTranslatationAsync(string serviceId, string text,
            string? langFrom, string langTo, System.Threading.CancellationToken cancellationToken = default) =>
            throw new System.NotSupportedException();

        public EmbeddedTranslationCatalog? Catalog { get; private set; }

        public void RegisterCatalog(EmbeddedTranslationCatalog catalog) => Catalog = catalog;
    }
}
