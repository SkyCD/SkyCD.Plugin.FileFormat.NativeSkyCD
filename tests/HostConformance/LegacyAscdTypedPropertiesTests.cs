using SkyCD.SDK.FileFormats.DataLoss;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Couchbase.Lite;
using Microsoft.Extensions.Logging.Abstractions;
using SkyCD.App.PluginHost;
using SkyCD.Database.CouchbaseLite;
using SkyCD.Documents;
using SkyCD.Documents.Collections;
using SkyCD.Documents.Repository;
using SkyCD.Plugin.Runtime.Discovery;
using SkyCD.Plugin.Runtime.Documents;
using SkyCD.Plugin.Runtime.Factories;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.Presentation.Catalog;


using SkyCD.SDK.Database.Catalog.Queries;
using SkyCD.SDK.Database.Catalog.Items;
using SkyCD.TestSupport;
using Xunit;
using SkyCD.TestFixtures;

namespace SkyCD.App.Tests;

public sealed class LegacyAscdTypedPropertiesTests
{
    private const string FormatId = "advanced-skycd";
    private const long LargeNumber = 9_007_199_254_740_993L;

    public sealed class ConformanceProperty
    {
        public string Label { get; set; } = string.Empty;
        public long Count { get; set; }
    }


    [Fact]
    public async Task AscdStatusNames_AreAppliedOnlyWhenConfiguredAndSurviveResaving()
    {
        using var workspace = new TestWorkspace();
        using var database = new DatabaseManager();
        using var connection = database.Connect("default", workspace.GetPath("status-profile"));
        var repository = Assert.IsType<CatalogDocumentRepository>(new RepositoryManager(database).For<CatalogDocument>());
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var save = new CatalogSaveService(formats);
        var original = workspace.GetPath("original.ascd");
        var copy = workspace.GetPath("copy.ascd");
        var definitions = CatalogScopeDataService.Collect(
            [new StatusVariantDocument { Id = "custom-status", Name = "Archived" }]);
        var entry = new CatalogDocument { Id = "entry", Name = "Entry", Status = "Archived" };

        Assert.True(await save.SaveAsync(original, [entry], definitions, UnexpectedLoss, selectedFormatId: FormatId));
        await using (var stream = File.OpenRead(original))
        using (var deflate = new DeflateStream(stream, CompressionMode.Decompress))
        using (var reader = new StreamReader(deflate))
        {
            Assert.Contains("\"skycd.status_name\":\"Archived\"", await reader.ReadToEndAsync());
        }

        Task<IReadOnlyList<CatalogDocument>> Load(string path, IReadOnlyList<StatusVariantDocument> variants) =>
            new CatalogLoadService(formats).LoadWithFormatAsync(path, (payload, formatId, _) =>
                CatalogImport.ExtractCatalogEntriesForFormat(payload, formatId, () => { }, variants),
                new Progress<int>(_ => { }));

        var unresolved = Assert.Single(await Load(original, []));
        Assert.Null(unresolved.Status);
        Assert.Equal("Archived", unresolved.UnresolvedAscdStatus);
        Assert.False(unresolved.Properties.ContainsKey("StatusName"));
        repository.Save(unresolved.Id, unresolved);
        var persisted = Assert.Single(repository.GetAll());
        Assert.Equal("Archived", persisted.UnresolvedAscdStatus);

        Assert.True(await save.SaveAsync(copy, [persisted], new FileFormatDataLossCollection(), UnexpectedLoss, selectedFormatId: FormatId));
        var matched = Assert.Single(await Load(copy,
            [new StatusVariantDocument { Name = "archived", IconGlyph = "check" }]));
        Assert.Equal("archived", matched.Status);
        Assert.Equal("check", matched.Properties["StatusIconGlyph"]);
        Assert.Null(matched.UnresolvedAscdStatus);

        var repositories = new RepositoryManager(database);
        var state = new OpenCatalogState();
        state.Attach(repository);
        var plugins = new PluginManager(NullLogger<PluginManager>.Instance,
            new AssembliesListFactory(NullLogger<AssembliesListFactory>.Instance), new DiscoveredPluginFactory(),
            repositories.For<PluginDocument>());
        var host = new CatalogSaveHostApi(repositories, state, () => plugins, () => formats);
        using var catalogHost = new CatalogServiceHost(state, () => throw new InvalidOperationException(),
            (_, exception) => throw exception, catalogDatabases: database);
        var catalogService = catalogHost.ForPlugin("writer-test");
        using var active = catalogService.Active;
        var entries = await active.Items.GetAll().ToArrayAsync();
        var partPath = workspace.GetPath("catalog-part.ascd");
        var writer = host.FileFormats.GetWriter(FormatId);
        using var part = catalogService.CreateTemporary();
        await part.Items.ReplaceAsync(entries.ToAsyncEnumerable());
        Assert.False((await writer.AssessDataLossAsync(Path.GetFileName(partPath), part)).HasLoss);
        await writer.WriteAsync(partPath, part);
        var fromPart = Assert.Single(await Load(partPath, []));
        Assert.Null(fromPart.Status);
        Assert.Equal("Archived", fromPart.UnresolvedAscdStatus);

        static Task<bool> UnexpectedLoss(CatalogSavePreview _) =>
            throw new InvalidOperationException("The status name is representable.");
    }

    [Fact]
    public async Task SaveAs_PreservesWholeJsonNumberSpellingsInFreshCatalog()
    {
        using var workspace = new TestWorkspace();
        using var json = JsonDocument.Parse("""{"decimal":9007199254740993.0,"exponent":9007199254740993e0,"min":-9223372036854775808.0,"max":18446744073709551615.000,"negativeZero":-0.00e42,"largeFloat":2e19,"negativeLargeFloat":-2e19}""");
        var entry = new CatalogDocument { Id = "numbers", Name = "numbers", Properties = new PropertiesCollection() };
        foreach (var property in json.RootElement.EnumerateObject())
        {
            entry.Properties[property.Name] = property.Value;
        }

        var target = workspace.GetPath("numbers.ascd");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        Assert.True(await new CatalogSaveService(formats).SaveAsync(target, [entry], new FileFormatDataLossCollection(),
            _ => throw new InvalidOperationException("These numbers are representable."), selectedFormatId: FormatId));
        var imported = Assert.Single(await LoadEntriesAsync(formats, target));
        using var database = new DatabaseManager();
        using var connection = database.Connect("default", workspace.GetPath("numeric-profile"));
        var repository = Assert.IsType<CatalogDocumentRepository>(new RepositoryManager(database).For<CatalogDocument>());
        repository.Save(imported.Id, imported);
        var persisted = Assert.Single(repository.GetAll());
        Assert.Equal(LargeNumber, Assert.IsType<long>(persisted.Properties["decimal"]));
        Assert.Equal(LargeNumber, Assert.IsType<long>(persisted.Properties["exponent"]));
        Assert.Equal(long.MinValue, Assert.IsType<long>(persisted.Properties["min"]));
        Assert.Equal(ulong.MaxValue, Assert.IsType<ulong>(persisted.Properties["max"]));
        Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(Assert.IsType<double>(persisted.Properties["negativeZero"])));
        Assert.Equal(2e19, Assert.IsType<double>(persisted.Properties["largeFloat"]));
        Assert.Equal(-2e19, Assert.IsType<double>(persisted.Properties["negativeLargeFloat"]));
    }

    [Fact]
    public async Task SaveAs_ReopensTypedPropertiesStoredAsJson()
    {
        using var workspace = new TestWorkspace();
        var target = workspace.GetPath("catalog.ascd");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var saved = await new CatalogSaveService(formats).SaveAsync(target, [CreateEntry("first")], new FileFormatDataLossCollection(),
            _ => throw new InvalidOperationException("The selected entry properties are representable."),
            selectedFormatId: FormatId);
        Assert.True(saved);

        var reopened = Assert.Single(await LoadEntriesAsync(formats, target));
        AssertTypedProperties(reopened);

        using var encoded = File.OpenRead(target);
        using var compressed = new DeflateStream(encoded, CompressionMode.Decompress);
        using var reader = new StreamReader(compressed);
        Assert.Equal("# format: skycd-nf 2.0", await reader.ReadLineAsync());
        using var record = JsonDocument.Parse((await reader.ReadLineAsync())!);
        var properties = record.RootElement.GetProperty("properties");
        Assert.Equal(["tag-favorite", "tag-archive"], properties.GetProperty("Tags")
            .EnumerateArray().Select(tag => tag.GetString()!).ToArray());
        Assert.Equal(9007199254740993L, properties.GetProperty("Year").GetInt64());
        Assert.Equal("{\"literal\":true}", properties.GetProperty("Note").GetString());
    }

    [Fact]
    public async Task Writer_ReopensTypedPropertiesInEachPartAndInAFreshCatalog()
    {
        const string modelKey = "nativeascd.conformance.property";
        var previousModels = CatalogPropertyModelRegistry.Registrations;
        var previousCatalogModels = CatalogPropertyModelRegistry.CatalogRegistrations;
        CatalogPropertyModelRegistry.SetPluginModels(previousModels.Append(new(modelKey, typeof(ConformanceProperty))), previousCatalogModels);
        try
        {
            using var workspace = new TestWorkspace();
            using var database = new DatabaseManager();
            using var sourceDatabase = database.Connect("default", workspace.GetPath("source-profile"));
            var repositories = new RepositoryManager(database);
            var source = Assert.IsType<CatalogDocumentRepository>(repositories.For<CatalogDocument>());
            foreach (var id in new[] { "first", "second" })
            {
                var entry = CreateEntry(id);
                entry.Properties[modelKey] = new ConformanceProperty { Label = id, Count = LargeNumber };
                source.Save(id, entry);
            }

            var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
            var state = new OpenCatalogState();
            state.Attach(source);
            var plugins = new PluginManager(NullLogger<PluginManager>.Instance,
                new AssembliesListFactory(NullLogger<AssembliesListFactory>.Instance), new DiscoveredPluginFactory(),
                repositories.For<PluginDocument>());
            var host = new CatalogSaveHostApi(repositories, state, () => plugins, () => formats);
            using var catalogHost = new CatalogServiceHost(state, () => throw new InvalidOperationException(),
                (_, exception) => throw exception, catalogDatabases: database);
            var catalogService = catalogHost.ForPlugin("writer-test");
            using var active = catalogService.Active;
            var entries = await active.Items.GetAll().ToArrayAsync();
            Assert.Equal(2, entries.Length);
            var writer = host.FileFormats.GetWriter(FormatId);

            using var freshDatabase = new DatabaseManager();
            using var freshConnection = freshDatabase.Connect("default", workspace.GetPath("fresh-profile"));
            var freshRepositories = new RepositoryManager(freshDatabase);
            var fresh = Assert.IsType<CatalogDocumentRepository>(freshRepositories.For<CatalogDocument>());
            foreach (var entry in entries)
            {
                var path = workspace.GetPath(entry.Id + ".ascd");
                using var part = catalogService.CreateTemporary();
                await part.Items.ReplaceAsync(new[] { entry }.ToAsyncEnumerable());
                Assert.False((await writer.AssessDataLossAsync(Path.GetFileName(path), part)).HasLoss);
                await writer.WriteAsync(path, part);
                var imported = Assert.Single(await LoadEntriesAsync(formats, path));
                AssertTypedProperties(imported);
                fresh.Save(imported.Id, imported);

                var hydrated = Assert.IsType<ConformanceProperty>(imported.Properties[modelKey]);
                Assert.Equal(imported.Id, hydrated.Label);
                Assert.Equal(LargeNumber, hydrated.Count);
                var persisted = Assert.Single(fresh.GetAll(), document => document.Id == imported.Id);
                AssertTypedProperties(persisted);
                var persistedModel = Assert.IsType<ConformanceProperty>(persisted.Properties[modelKey]);
                Assert.Equal(imported.Id, persistedModel.Label);
                Assert.Equal(LargeNumber, persistedModel.Count);
            }

            Assert.Equal(["first", "second"], fresh.GetAll().Select(document => document.Id).Order().ToArray());
        }
        finally
        {
            CatalogPropertyModelRegistry.SetPluginModels(previousModels, previousCatalogModels);
        }
    }

    [Fact]
    public async Task SaveAsAndWriterPreserveCustomStatusNameInOrdinaryAscd()
    {
        using var workspace = new TestWorkspace();
        using var database = new DatabaseManager();
        using var connection = database.Connect("default", workspace.GetPath("ordinary-profile"));
        var repositories = new RepositoryManager(database);
        var source = Assert.IsType<CatalogDocumentRepository>(repositories.For<CatalogDocument>());
        source.Save("ordinary", new CatalogDocument
        {
            Id = "ordinary",
            Name = "Ordinary row",
            Status = "wrapper value",
            Properties = new PropertiesCollection { ["StatusName"] = "custom value" }
        });
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var save = workspace.GetPath("ordinary.ascd");
        Assert.True(await new CatalogSaveService(formats).SaveAsync(save, source.GetAll(), new FileFormatDataLossCollection(),
            _ => Task.FromResult(true), selectedFormatId: FormatId));
        Assert.Equal("custom value", Assert.Single(await LoadEntriesAsync(formats, save)).Properties["StatusName"]);

        var state = new OpenCatalogState();
        state.Attach(source);
        var plugins = new PluginManager(NullLogger<PluginManager>.Instance,
            new AssembliesListFactory(NullLogger<AssembliesListFactory>.Instance), new DiscoveredPluginFactory(),
            repositories.For<PluginDocument>());
        var host = new CatalogSaveHostApi(repositories, state, () => plugins, () => formats);
        using var catalogHost = new CatalogServiceHost(state, () => throw new InvalidOperationException(),
            (_, exception) => throw exception, catalogDatabases: database);
        var catalogService = catalogHost.ForPlugin("writer-test");
        using var active = catalogService.Active;
        var entries = await active.Items.GetAll().ToArrayAsync();
        var partPath = workspace.GetPath("catalog-part.ascd");
        var writer = host.FileFormats.GetWriter(FormatId);
        using var part = catalogService.CreateTemporary();
        await part.Items.ReplaceAsync(entries.ToAsyncEnumerable());
        await writer.WriteAsync(partPath, part);
        var reopened = Assert.Single(await LoadEntriesAsync(formats, partPath));
        Assert.Equal("custom value", reopened.Properties["StatusName"]);
    }

    [Fact]
    public async Task Writer_AssessesPersistedUnsupportedValuesBeforeWritingEachPart()
    {
        using var workspace = new TestWorkspace();
        using var database = new DatabaseManager();
        using var sourceDatabase = database.Connect("default", workspace.GetPath("source-profile"));
        var repositories = new RepositoryManager(database);
        var source = Assert.IsType<CatalogDocumentRepository>(repositories.For<CatalogDocument>());
        foreach (var id in new[] { "first", "second" })
        {
            // Use Couchbase's native writer to exercise a persisted value outside the ASCD value set.
            using var document = new MutableDocument(id);
            document.SetString(nameof(CatalogDocument.Id), id);
            document.SetString(nameof(CatalogDocument.Name), id);
            var properties = new MutableDictionaryObject();
            properties.SetString("Note", "Keep this note");
            properties.SetBlob("Artwork", new Blob("application/octet-stream", new byte[] { 1, 2, 3 }));
            document.SetDictionary(nameof(CatalogDocument.Properties), properties);
            source.Collection.Save(document);
        }

        Assert.All(source.GetAll(), entry => Assert.IsType<Blob>(entry.Properties["Artwork"]));
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var state = new OpenCatalogState();
        state.Attach(source);
        var plugins = new PluginManager(NullLogger<PluginManager>.Instance,
            new AssembliesListFactory(NullLogger<AssembliesListFactory>.Instance), new DiscoveredPluginFactory(),
            repositories.For<PluginDocument>());
        var host = new CatalogSaveHostApi(repositories, state, () => plugins, () => formats);
        using var catalogHost = new CatalogServiceHost(state, () => throw new InvalidOperationException(),
            (_, exception) => throw exception, catalogDatabases: database);
        var catalogService = catalogHost.ForPlugin("writer-test");
        using var active = catalogService.Active;
        var entries = await active.Items.GetAll().ToArrayAsync();
        var output = workspace.CreateDirectory("parts");
        var sentinel = workspace.CreateFile(Path.Combine("parts", "existing.txt"), "unchanged");
        Assert.Equal(2, entries.Length);
        var writer = host.FileFormats.GetWriter(FormatId);
        foreach (var entry in entries)
        {
            using var part = catalogService.CreateTemporary();
            await part.Items.ReplaceAsync(new[] { entry }.ToAsyncEnumerable());
            var warning = await writer.AssessDataLossAsync(entry.Id + ".ascd", part);
            Assert.Equal(1, warning[FileFormatDataLossCategories.EntryProperties]);
        }

        Assert.Equal([sentinel], Directory.GetFileSystemEntries(output));
        Assert.Equal("unchanged", await File.ReadAllTextAsync(sentinel));
        foreach (var entry in entries)
        {
            var path = Path.Combine(output, entry.Id + ".ascd");
            using var part = catalogService.CreateTemporary();
            await part.Items.ReplaceAsync(new[] { entry }.ToAsyncEnumerable());
            await writer.WriteAsync(path, part);
            var reopened = Assert.Single(await LoadEntriesAsync(formats, path));
            Assert.IsType<string>(reopened.Properties["Artwork"]);
            Assert.Equal("Keep this note", reopened.Properties["Note"]);
        }

        Assert.All(source.GetAll(), entry => Assert.IsType<Blob>(entry.Properties["Artwork"]));
    }

    [Fact]
    public async Task SaveAs_DecliningAnUnsupportedTypedPropertyKeepsTheExistingDestination()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.ascd", "original contents");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var entry = CreateEntry("unsupported");
        entry.Properties["Nonfinite"] = double.NaN;
        var confirmations = 0;
        var saved = await new CatalogSaveService(formats).SaveAsync(path, [entry], new FileFormatDataLossCollection(), preview =>
        {
            confirmations++;
            Assert.Equal(1, preview.Items[FileFormatDataLossCategories.EntryProperties]);
            return Task.FromResult(false);
        }, selectedFormatId: FormatId);

        Assert.False(saved);
        Assert.Equal(1, confirmations);
        Assert.Equal("original contents", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task SaveAs_ExplainsUnsupportedUnicodeNumericAndCollectionValuesBeforeWriting()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.ascd", "unchanged");
        using var duplicate = JsonDocument.Parse("""{ "value": 1, "value": 2 }""");
        using var rounded = JsonDocument.Parse("0.123456789012345678901234567890123456789");
        using var underflow = JsonDocument.Parse("0." + new string('0', 350) + "1");
        using var tooLarge = JsonDocument.Parse("1844674407370955162e1");
        using var tooSmall = JsonDocument.Parse("-9223372036854775809.0");
        using var unicode = JsonDocument.Parse("\"\\uD800\"");
        var entry = CreateEntry("unsupported");
        entry.Properties["Invalid Unicode"] = "\uD800";
        entry.Properties["Invalid JSON Unicode"] = unicode.RootElement;
        entry.Properties["Duplicate Keys"] = duplicate.RootElement;
        entry.Properties["Rounded Number"] = rounded.RootElement;
        entry.Properties["Underflow"] = underflow.RootElement;
        entry.Properties["Too Large"] = tooLarge.RootElement;
        entry.Properties["Too Small"] = tooSmall.RootElement;
        entry.Properties["Decimal"] = 0.125m;
        entry.Properties["Matrix"] = new[,] { { 1, 2 }, { 3, 4 } };
        entry.Properties["Nonzero Bound"] = Array.CreateInstance(typeof(int), [2], [1]);
        var expectedNames = new[]
        {
            "Invalid Unicode", "Invalid JSON Unicode", "Duplicate Keys",
            "Rounded Number", "Underflow", "Too Large", "Too Small", "Decimal", "Matrix", "Nonzero Bound"
        };
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var saver = new CatalogSaveService(formats);

        Task<bool> Confirm(CatalogSavePreview preview, bool accept)
        {
            Assert.Equal(expectedNames.LongLength, preview.Items[FileFormatDataLossCategories.EntryProperties]);
            return Task.FromResult(accept);
        }

        Assert.False(await saver.SaveAsync(path, [entry], new FileFormatDataLossCollection(), preview => Confirm(preview, false),
            selectedFormatId: FormatId));
        Assert.Equal("unchanged", await File.ReadAllTextAsync(path));

        Assert.True(await saver.SaveAsync(path, [entry], new FileFormatDataLossCollection(), preview => Confirm(preview, true),
            selectedFormatId: FormatId));
        var reopened = Assert.Single(await LoadEntriesAsync(formats, path));
        AssertTypedProperties(reopened);
        Assert.All(expectedNames, name => Assert.IsType<string>(reopened.Properties[name]));
        Assert.Equal(duplicate.RootElement.GetRawText(), reopened.Properties["Duplicate Keys"]);
        Assert.Equal(rounded.RootElement.GetRawText(), reopened.Properties["Rounded Number"]);
        Assert.Equal(underflow.RootElement.GetRawText(), reopened.Properties["Underflow"]);
    }

    [Fact]
    public async Task Version1XmlPropertyTypesSurviveSavingAsVersion2()
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("original.ascd");
        await using (var stream = File.Create(input))
        await using (var compressed = new DeflateStream(stream, CompressionMode.Compress))
        await using (var writer = new StreamWriter(compressed))
        {
            await writer.WriteLineAsync("# format: skycd-nf 1.0");
            await writer.WriteLineAsync("""
                INSERT INTO list VALUES ('1', 'Original', '-1', 'scdFile', '<?xml version="1.0" encoding="utf-16"?><ArrayOfScdPropertyItem xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema"><scdPropertyItem><Key>Count</Key><Value xsi:type="xsd:long">42</Value></scdPropertyItem><scdPropertyItem><Key>Enabled</Key><Value xsi:type="xsd:boolean">true</Value></scdPropertyItem></ArrayOfScdPropertyItem>', '0', '<?Application_ID?>')
                """);
        }

        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var entry = Assert.Single(await LoadEntriesAsync(formats, input));
        Assert.Equal(42L, entry.Properties["Count"]);
        Assert.Equal(true, entry.Properties["Enabled"]);

        var output = workspace.GetPath("saved.ascd");
        Assert.True(await new CatalogSaveService(formats).SaveAsync(output, [entry], new FileFormatDataLossCollection(),
            _ => Task.FromResult(false), selectedFormatId: FormatId));
        var reopened = Assert.Single(await LoadEntriesAsync(formats, output));
        Assert.Equal(42L, reopened.Properties["Count"]);
        Assert.Equal(true, reopened.Properties["Enabled"]);
    }

    [Fact]
    public async Task WriterPreservesTypedPropertiesInTheRecordStream()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.GetPath("catalog.ascd");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var record = new CatalogItem("year", "Year", CatalogItemKind.File)
        {
            Properties = new SkyCD.SDK.Database.Catalog.Properties.PropertiesCollection { ["Year"] = 2026L }
        };
        await formats.WriteCatalogFileAsync(FormatId, path, new CatalogItemCollection(new[] { record }));
        using var catalog = await formats.ReadCatalog(path, FormatId);
        var import = await CatalogFileImport.ReadAsync(catalog, System.Threading.CancellationToken.None);
        Assert.Equal(2026L, Assert.IsType<JsonElement>(Assert.Single(import.Records).Properties["Year"]).GetInt64());
        var reopened = Assert.Single(await LoadEntriesAsync(formats, path));
        Assert.Equal(2026L, Assert.IsType<long>(reopened.Properties["Year"]));
    }

    [Fact]
    public async Task NestedKeysRoundTripAcrossCulturesAndFreshDatabaseHydration()
    {
        using var workspace = new TestWorkspace();
        var target = workspace.GetPath("catalog.ascd");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var entry = CreateEntry("locale");
        var caseSensitive = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["I"] = 1L,
            ["i"] = 2L,
            ["ı"] = 3L,
            ["İ"] = 4L
        };
        entry.Properties["Locale keys"] = caseSensitive;

        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Assert.True(await new CatalogSaveService(formats).SaveAsync(target, [entry], new FileFormatDataLossCollection(),
                _ => throw new InvalidOperationException("Nested JSON keys are ordinal."),
                selectedFormatId: FormatId));

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var imported = Assert.Single(await LoadEntriesAsync(formats, target));
            AssertLocaleKeys(imported);
            using var freshDatabase = new DatabaseManager();
            using var connection = freshDatabase.Connect("default", workspace.GetPath("fresh-profile"));
            var repository = Assert.IsType<CatalogDocumentRepository>(
                new RepositoryManager(freshDatabase).For<CatalogDocument>());
            repository.Save(imported.Id, imported);

            // GetAll disposes its query context before returning the hydrated models.
            AssertLocaleKeys(Assert.Single(repository.GetAll()));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }

        void AssertLocaleKeys(CatalogDocument document)
        {
            var keys = Assert.IsType<Dictionary<string, object?>>(document.Properties["Locale keys"]);
            Assert.Equal(caseSensitive.OrderBy(property => property.Key, StringComparer.Ordinal),
                keys.OrderBy(property => property.Key, StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task HistoricalUnmarkedValuesRemainTextEvenWhenTheyLookLikeJson()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.GetPath("historical.ascd");
        await using (var stream = File.Create(path))
        await using (var deflate = new DeflateStream(stream, CompressionLevel.Optimal))
        await using (var writer = new StreamWriter(deflate))
        {
            await writer.WriteLineAsync("# format: skycd-nf 1.0");
            await writer.WriteLineAsync("""
                {"id":"historical","name":"Historical","type":"File","properties":"<properties><property name=\"Count\" value=\"7\" /><property name=\"Flag\" value=\"true\" /><property name=\"Unknown\" value=\"[1,2]\" /></properties>"}
                """);
        }

        var entries = await LoadEntriesAsync(new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]), path);
        var properties = Assert.Single(entries).Properties;
        Assert.Equal("7", Assert.IsType<string>(properties["Count"]));
        Assert.Equal("true", Assert.IsType<string>(properties["Flag"]));
        Assert.Equal("[1,2]", Assert.IsType<string>(properties["Unknown"]));
    }

    private static CatalogDocument CreateEntry(string id) => new()
    {
        Id = id,
        Name = id,
        Properties = new PropertiesCollection
        {
            ["Tags"] = new List<string> { "tag-favorite", "tag-archive" },
            ["Year"] = LargeNumber,
            ["Minimum"] = long.MinValue,
            ["Maximum"] = long.MaxValue,
            ["Unsigned maximum"] = ulong.MaxValue,
            ["Fraction"] = 0.125,
            ["Small positive"] = 1e-310,
            ["Negative zero"] = -0.0d,
            ["Flag"] = true,
            ["Null"] = null,
            ["Note"] = "{\"literal\":true}",
            ["Nested"] = new Dictionary<string, object?>
            {
                ["array"] = new List<object?>
                {
                    false, 12L, null,
                    new Dictionary<string, object?> { ["wrapped"] = new List<object?> { null, 7L } }
                }
            }
        }
    };

    private static void AssertTypedProperties(CatalogDocument document)
    {
        Assert.Equal(LargeNumber, Assert.IsType<long>(document.Properties["Year"]));
        Assert.Equal(long.MinValue, Assert.IsType<long>(document.Properties["Minimum"]));
        Assert.Equal(long.MaxValue, Assert.IsType<long>(document.Properties["Maximum"]));
        Assert.Equal(ulong.MaxValue, Assert.IsType<ulong>(document.Properties["Unsigned maximum"]));
        Assert.Equal(0.125, Assert.IsType<double>(document.Properties["Fraction"]));
        Assert.Equal(1e-310, Assert.IsType<double>(document.Properties["Small positive"]));
        Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(Assert.IsType<double>(document.Properties["Negative zero"])));
        Assert.True(Assert.IsType<bool>(document.Properties["Flag"]));
        Assert.Null(document.Properties["Null"]);
        Assert.Equal("{\"literal\":true}", Assert.IsType<string>(document.Properties["Note"]));
        var tags = Assert.IsType<List<object?>>(document.Properties["Tags"]);
        Assert.Equal(["tag-favorite", "tag-archive"], tags.Select(Assert.IsType<string>));
        var nested = Assert.IsType<Dictionary<string, object?>>(document.Properties["Nested"]);
        var array = Assert.IsType<List<object?>>(nested["array"]);
        Assert.Equal(new object?[] { false, 12L, null }, array.Take(3));
        var dictionary = Assert.IsType<Dictionary<string, object?>>(array[3]);
        Assert.Equal(new object?[] { null, 7L }, Assert.IsType<List<object?>>(dictionary["wrapped"]));
    }

    private static Task<IReadOnlyList<CatalogDocument>> LoadEntriesAsync(FileFormatManager formats, string path) =>
        new CatalogLoadService(formats).LoadAsync(path, (payload, _) => CatalogImportTests.Extract(payload!),
            new Progress<int>(_ => { }));
}
