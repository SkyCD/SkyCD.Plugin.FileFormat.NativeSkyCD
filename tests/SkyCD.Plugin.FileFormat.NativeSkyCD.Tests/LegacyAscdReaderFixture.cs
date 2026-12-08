using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SkyCD.SDK.Localization;
using YamlDotNet.RepresentationModel;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Tests;

internal static class LegacyAscdReaderFixture
{
    internal static NativeAscdPlugin CreateReader() => new(new EnglishTranslations());

    private sealed class EnglishTranslations : ITranslationProvider
    {
        private readonly NativeAscdTranslations catalogs = new();

        public string Get(string key)
        {
            var yaml = new YamlStream();
            using var input = new StringReader(catalogs.GetCatalog("en")!);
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

        public IReadOnlyDictionary<string, string> GetTranslations() => catalogs.GetTranslations();
    }
}
