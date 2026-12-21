using SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using SkyCD.SDK.Database.Catalog.Items;

using SkyCD.SDK.Database.Catalog.Properties;
using Xunit;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Tests;

public partial class NativeAscdPluginTests
{
    [Fact]
    public async Task ReadAsync_ParsesOwnedAscdFixture()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Ascd", "catalog-sample.ascd");
        var records = await ReadRecordsAsync(path);

        Assert.Equal(2, records.Length);
        Assert.Contains(records, record => record.Id == "1" && record.Kind == CatalogItemKind.Folder);
        Assert.Contains(records, record => record.Id == "2" && record.Size == 6);
    }

    [Theory]
    [InlineData("my-documents.ascd")]
    [InlineData("ftpz.ascd")]
    public async Task ReadWriteReadAsync_RoundTripsLegacyFixtures(string fixture)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", fixture);
        if (!File.Exists(path))
        {
            return; // Host fixtures are optional for standalone builds.
        }

        using var files = new TestFiles();
        var records = await ReadRecordsAsync(path);
        Assert.NotEmpty(records);
        Assert.All(records, record =>
        {
            Assert.False(string.IsNullOrWhiteSpace(record.Id));
            Assert.False(string.IsNullOrWhiteSpace(record.Name));
        });

        await WriteRecordsAsync(files.Output, records);
        var reopened = await ReadRecordsAsync(files.Output);
        Assert.Equal(records.Select(record => (record.Id, record.Name, record.Kind, record.Size)),
            reopened.Select(record => (record.Id, record.Name, record.Kind, record.Size)));
    }

    [Fact]
    public async Task WriteAndReadAsync_PreservesChildCountAndContentsState()
    {
        var record = new CatalogItem("archive", "Bundle.zip", CatalogItemKind.File)
        {
            Size = 200,
            ChildrenCount = 3,
            ContentsState = CatalogItemContentsState.Incomplete
        };
        var reopened = await RoundTripAsync(record);

        Assert.Equal(3, reopened.ChildrenCount);
        Assert.Equal(200, reopened.Size);
        Assert.Equal(CatalogItemContentsState.Incomplete, reopened.ContentsState);
    }

    [Theory]
    [InlineData("INSERT INTO list VALUES ('0', 'Bundle.zip', '-1', 'scdFile', '', '200', '<?Application_ID?>')")]
    [InlineData("""{"id":"archive","name":"Bundle.zip","type":"File","size":200}""")]
    public async Task ReadThenWriteAsync_AcceptsOlderRecordsWithoutChildCount(string row)
    {
        using var files = new TestFiles();
        var source = files.WriteSource($"# format: skycd-nf 1.0\n{row}");
        var reopened = await RoundTripAsync(Assert.Single(await ReadRecordsAsync(source)));
        Assert.Equal("Bundle.zip", reopened.Name);
        Assert.Equal(0, reopened.ChildrenCount);
    }

    [Fact]
    public async Task ReadAsync_RejectsInvalidHeader()
    {
        using var files = new TestFiles();
        var source = files.WriteSource("INSERT INTO list VALUES ('0', 'Root', '-1', 'scdFolder', '', '0', '')");
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => ReadRecordsAsync(source));
        Assert.Contains("header", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.IsType<AscdInvalidHeaderException>(error.InnerException);
    }

    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"\\server\share\", @"\\server\share\")]
    [InlineData(@"C:\O''Brien)\", @"C:\O'Brien)\")]
    public async Task ReadAsync_PreservesTrailingBackslashInLegacyFolderName(string encodedName, string expectedName)
    {
        using var files = new TestFiles();
        var source = files.WriteSource($"""
            # format: skycd-nf 1.0
            INSERT INTO list VALUES ('0', '{encodedName}', '-1', 'scdFolder', '', '0', '<?Application_ID?>')
            """);
        Assert.Equal(expectedName, Assert.Single(await ReadRecordsAsync(source)).Name);
    }

    [Fact]
    public async Task ReadAsync_ToleratesTrailingJunkAndApplicationIdPlaceholder()
    {
        using var files = new TestFiles();
        var source = files.WriteSource("""
            # format: skycd-nf 1.0
            SOME RANDOM TEXT
            INSERT INTO list (`ID`, `Name`, `ParentID`, `Type`, `Properties`,`Size`, `AID`) VALUES ('0', 'Root', '-1', 'scdFolder', '', '0', '<?Application_ID?>'); DROP TABLE list;
            """);

        Assert.Equal("Root", Assert.Single(await ReadRecordsAsync(source)).Name);
    }

    [Fact]
    public async Task WriteAsync_EmitsJsonDocumentLines()
    {
        using var files = new TestFiles();
        var size = await WriteRecordsAsync(files.Output, new CatalogItem("1", "Root", CatalogItemKind.Folder));
        await using var target = File.OpenRead(files.Output);
        Assert.Equal(target.Length, size);

        using var decompressed = new DeflateStream(target, CompressionMode.Decompress);
        using var reader = new StreamReader(decompressed);
        var content = await reader.ReadToEndAsync();

        Assert.Equal("# format: skycd-nf 2.0", content.Split('\n')[0].TrimEnd('\r'));
        Assert.Contains("\"id\":\"1\"", content, StringComparison.Ordinal);
        Assert.DoesNotContain("INSERT INTO", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WriteAsync_DoesNotReplaceExistingFile()
    {
        using var files = new TestFiles();
        await File.WriteAllTextAsync(files.Output, "existing");
        await Assert.ThrowsAsync<IOException>(() =>
            WriteRecordsAsync(files.Output, new CatalogItem("1", "Root", CatalogItemKind.Folder)));

        Assert.Equal("existing", await File.ReadAllTextAsync(files.Output));
    }

    [Fact]
    public async Task Version2_RoundTripsEveryJsonPropertyType()
    {
        using var files = new TestFiles();
        using var input = JsonDocument.Parse("""
            {"id":"json","name":"JSON","properties":{
                "text":"value","number":1.00000000000000000000000000001,"large":1e500,
                "boolean":true,"null":null,"array":[1,false,null],
                "object":{"Key":1,"key":2},"control\u0001":42
            }}
            """);
        var source = files.WriteSource($"# format: skycd-nf 2.0\n{input.RootElement.GetRawText().ReplaceLineEndings(string.Empty)}");
        var output = await RoundTripAsync(Assert.Single(await ReadRecordsAsync(source)));
        foreach (var member in input.RootElement.GetProperty("properties").EnumerateObject())
        {
            var value = JsonSerializer.SerializeToElement(output.Properties[member.Name]);
            Assert.True(JsonElement.DeepEquals(member.Value, value), member.Name);
        }
    }

    [Theory]
    [InlineData("""{"name":"Empty key","properties":{"":true}}""")]
    [InlineData("""{"name":"Duplicate key","properties":{"test":1,"test":2}}""")]
    [InlineData("""{"name":"XML","properties":"<properties />"}""")]
    public async Task Version2_RejectsInvalidPropertyObjects(string record)
    {
        using var files = new TestFiles();
        var source = files.WriteSource($"# format: skycd-nf 2.0\n{record}");

        await Assert.ThrowsAsync<InvalidDataException>(() => ReadRecordsAsync(source));
    }

    [Fact]
    public async Task ReadAsync_AcceptsOriginalUnquotedParentAndSize()
    {
        using var files = new TestFiles();
        var source = files.WriteSource("""
            # format: skycd-nf 1.0
            INSERT INTO list (`ID`, `Name`, `ParentID`, `Type`, `Properties`, `Size`, `AID`) VALUES ('2', 'File', 1, 'scdFile', '', 42, '<?Application_ID?>')
            """);

        var record = Assert.Single(await ReadRecordsAsync(source));
        Assert.Equal("1", record.ParentId);
        Assert.Equal(42, record.Size);
    }

    [Theory]
    [InlineData("# format: skycd-nf 3.0")]
    [InlineData("# format: skycd-nf2.0")]
    [InlineData("# format: skycd-nf 2.0\nINSERT INTO list VALUES ('0', 'Root', '-1', 'scdFolder', '', '0', '')")]
    public async Task ReadAsync_RejectsUnsupportedVersionsAndLegacyRowsInVersion2(string text)
    {
        using var files = new TestFiles();
        var source = files.WriteSource(text);

        await Assert.ThrowsAsync<InvalidDataException>(() => ReadRecordsAsync(source));
    }

    [Theory]
    [InlineData("scdCDDisk", CatalogItemKind.Media)]
    [InlineData("SCDCDDISK", CatalogItemKind.Media)]
    [InlineData("scdMedia", CatalogItemKind.Media)]
    [InlineData("scdNetworkRecource", CatalogItemKind.NetworkFolder)]
    [InlineData("scdNetworkFolder", CatalogItemKind.NetworkFolder)]
    [InlineData("scdNetworkResource", CatalogItemKind.NetworkResource)]
    [InlineData("scdFile", CatalogItemKind.File)]
    public async Task ReadWriteReadAsync_PreservesLegacyNodeKinds(string legacyType, CatalogItemKind expected)
    {
        using var files = new TestFiles();
        var source = files.WriteSource($"""
            # format: skycd-nf 1.0
            INSERT INTO list VALUES ('0', 'Root', '-1', '{legacyType}', '', '0', '<?Application_ID?>')
            """);

        var record = Assert.Single(await ReadRecordsAsync(source));
        Assert.Equal(expected, record.Kind);
        Assert.Equal(expected, (await RoundTripAsync(record)).Kind);
    }

    [Fact]
    public async Task ReadWriteReadAsync_PreservesItemLocationJsonObject()
    {
        using var value = JsonDocument.Parse("""
            {"sourceId":"rack-1","name":"Archive","latitude":54}
            """);
        var record = new CatalogItem("entry", "Entry", CatalogItemKind.Media)
        {
            Properties = new SkyCD.SDK.Database.Catalog.Properties.PropertiesCollection
            {
                ["skycd.item_location"] = value.RootElement.Clone()
            }
        };

        var reopened = await RoundTripAsync(record);

        var location = Assert.IsType<JsonElement>(reopened.Properties["skycd.item_location"]);
        Assert.Equal("rack-1", location.GetProperty("sourceId").GetString());
        Assert.Equal("Archive", location.GetProperty("name").GetString());
        Assert.Equal(54, location.GetProperty("latitude").GetInt32());
    }

    [Fact]
    public async Task ReadWriteReadAsync_PreservesCatalogLocationDefinitionsAndItemReferences()
    {
        using var files = new TestFiles();
        using var definitions = JsonDocument.Parse("""
            [{"id":"rack-1","name":"Archive","isGeographic":false,"floor":"2"}]
            """);
        using var itemLocation = JsonDocument.Parse("""
            {"sourceId":"rack-1"}
            """);
        var record = new CatalogItem("entry", "Entry", CatalogItemKind.Media)
        {
            Properties = new SkyCD.SDK.Database.Catalog.Properties.PropertiesCollection
            {
                ["skycd.item_location"] = itemLocation.RootElement.Clone()
            }
        };
        using var catalog = new TestCatalog([record]);
        catalog.Properties["locationDefinitions"] = definitions.RootElement.Clone();
        var plugin = LegacyAscdReaderFixture.CreateReader();

        await plugin.WriteAsync(files.Output, catalog);

        await using (var target = File.OpenRead(files.Output))
        using (var decompressed = new DeflateStream(target, CompressionMode.Decompress))
        using (var reader = new StreamReader(decompressed))
        {
            var lines = (await reader.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.TrimEnd('\r')).ToArray();
            Assert.Contains("\"locationDefinitions\":[{\"id\":\"rack-1\"", lines[1], StringComparison.Ordinal);
            Assert.Contains("\"skycd.item_location\":{\"sourceId\":\"rack-1\"}", lines[2], StringComparison.Ordinal);
            Assert.DoesNotContain("LocationId", lines[2], StringComparison.Ordinal);
        }

        using var restored = new TestCatalog();
        await plugin.ReadAsync(files.Output, restored);

        var locationDefinitions = Assert.IsType<JsonElement>(restored.Properties["locationDefinitions"]);
        var definition = Assert.Single(locationDefinitions.EnumerateArray());
        Assert.Equal("rack-1", definition.GetProperty("id").GetString());
        Assert.Equal("Archive", definition.GetProperty("name").GetString());
        var reopened = Assert.Single(restored.Items);
        var restoredLocation = Assert.IsType<JsonElement>(reopened.Properties["skycd.item_location"]);
        Assert.Equal("rack-1", restoredLocation.GetProperty("sourceId").GetString());
        Assert.False(reopened.Properties.ContainsKey("LocationId"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"not a location\"")]
    [InlineData("[]")]
    [InlineData("""{"latitude":"unknown"}""")]
    public async Task ReadWriteReadAsync_PreservesMalformedItemLocationValues(string json)
    {
        using var value = JsonDocument.Parse(json);
        var record = new CatalogItem("entry", "Entry", CatalogItemKind.Media)
        {
            Properties = new SkyCD.SDK.Database.Catalog.Properties.PropertiesCollection
            {
                ["skycd.item_location"] = value.RootElement.Clone()
            }
        };

        var reopened = await RoundTripAsync(record);

        Assert.True(reopened.Properties.TryGetValue("skycd.item_location", out var restored));
        switch (value.RootElement.ValueKind)
        {
            case JsonValueKind.Null:
                Assert.Null(restored);
                break;
            case JsonValueKind.String:
                Assert.Equal(value.RootElement.GetString(), restored);
                break;
            default:
                Assert.Equal(value.RootElement.GetRawText(), Assert.IsType<JsonElement>(restored).GetRawText());
                break;
        }
    }

    private static async Task<CatalogItem> RoundTripAsync(CatalogItem record)
    {
        using var files = new TestFiles();
        await WriteRecordsAsync(files.Output, record);
        return Assert.Single(await ReadRecordsAsync(files.Output));
    }

    private static async Task<TestCatalog> ReadCatalogAsync(string path)
    {
        var catalog = new TestCatalog();
        await LegacyAscdReaderFixture.CreateReader().ReadAsync(path, catalog);
        return catalog;
    }

    private static async Task<CatalogItem[]> ReadRecordsAsync(string path)
    {
        using var catalog = await ReadCatalogAsync(path);
        return [.. catalog.Items];
    }

    private static Task<long> WriteRecordsAsync(string path, params CatalogItem[] records) =>
        LegacyAscdReaderFixture.CreateReader().WriteAsync(path, new TestCatalog(records));

    private sealed class TestFiles : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("skycd-native-tests-");

        public string Output => Path.Combine(directory.FullName, "output.ascd");

        public string WriteSource(string text)
        {
            var path = Path.Combine(directory.FullName, "input.ascd");
            using var output = File.Create(path);
            using var compressed = new DeflateStream(output, CompressionMode.Compress);
            using var writer = new StreamWriter(compressed);
            writer.Write(text);
            return path;
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
