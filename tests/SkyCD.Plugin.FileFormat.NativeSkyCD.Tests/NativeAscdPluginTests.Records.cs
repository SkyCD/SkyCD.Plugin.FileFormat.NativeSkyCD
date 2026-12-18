using SkyCD.Testing;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SkyCD.SDK.Capabilities.Catalog;
using Xunit;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Tests;

public partial class NativeAscdPluginTests
{
    [Fact]
    public async Task AssessmentReportsUncheckedNamesSeparatelyFromKnownCollisions()
    {
        var records = new[]
        {
            new CatalogRecord("unchecked", "Unchecked", CatalogRecordKind.File)
            {
                Properties = new SkyCD.SDK.Properties.PropertiesCollection(Enumerable.Range(0, 1024).ToDictionary(index => $"Property {index}", index => (object?)index))
            },
            new CatalogRecord("known", "Known", CatalogRecordKind.File)
            {
                Properties = new SkyCD.SDK.Properties.PropertiesCollection { ["Rating"] = 3, ["rating"] = 4 }
            }
        };
        var writer = LegacyAscdReaderFixture.CreateReader();

        var losses = (await writer.AssessDataLossAsync("catalog.ascd", new InMemoryCatalogRepository(records)))
            .Where(item => item.AffectedCount > 0);

        Assert.Collection(losses, collision =>
        {
            Assert.Equal("propertyNameOlderReaderCompatibility", collision.Name);
            Assert.Equal(1, collision.AffectedCount);
            Assert.Contains("Known", collision.Sample);
        }, uncheckedEntries =>
        {
            Assert.Equal("propertyNameOlderReaderCompatibilityUnchecked", uncheckedEntries.Name);
            Assert.Equal(1, uncheckedEntries.AffectedCount);
        });
    }

    [Fact]
    public async Task WriteAsync_ReportsAndWritesUnrepresentablePropertiesAsText()
    {
        using var files = new TestFiles();
        var record = new CatalogRecord("root", "Root", CatalogRecordKind.Folder)
        {
            Properties = new SkyCD.SDK.Properties.PropertiesCollection
            {
                ["invalid"] = double.NaN,
                ["valid"] = new Dictionary<string, object?> { ["Stars"] = 4 }
            }
        };
        var plugin = LegacyAscdReaderFixture.CreateReader();
        var records = new[] { record };

        var loss = Assert.Single(await plugin.AssessDataLossAsync(files.Output, new InMemoryCatalogRepository(records)), item => item.AffectedCount > 0);
        Assert.Equal(SkyCD.SDK.Capabilities.FileFormats.FileFormatDataLossFields.PropertyKeyPrefix + "invalid", loss.Name);

        await plugin.WriteAsync(files.Output, new InMemoryCatalogRepository(records));
        var restored = Assert.Single(await plugin.ReadAsync(files.Output).Records.ToArrayAsync());
        Assert.Equal("NaN", restored.Properties["invalid"]);
        Assert.Equal(4, Assert.IsType<JsonElement>(restored.Properties["valid"]).GetProperty("Stars").GetInt32());
    }

    [Fact]
    public async Task ReadAsync_PreservesMultipleRootLevelItems()
    {
        const string text = """
            # format: skycd-nf 1.0
            INSERT INTO list VALUES ('first', 'First', '-1', 'scdFolder', '', '0', '')
            INSERT INTO list VALUES ('second', 'Second', '-1', 'scdFolder', '', '0', '')
            INSERT INTO list VALUES ('file', 'File.txt', 'first', 'scdFile', '', '42', '')
            """;
        using var files = new TestFiles();
        var records = await ReadRecordsAsync(files.WriteSource(text));

        Assert.Equal(3, records.Length);
        Assert.Null(records.Single(record => record.Id == "first").ParentId);
        Assert.Null(records.Single(record => record.Id == "second").ParentId);
        Assert.Equal("first", records.Single(record => record.Id == "file").ParentId);
    }

    [Fact]
    public async Task ReadAsync_ConvertsHistoricalSqlRowsAndXmlProperties()
    {
        const string text = """
            # format: skycd-nf 1.0
            INSERT INTO list VALUES ('root', 'Library', '-1', 'scdFolder', '', '0', '')
            INSERT INTO list VALUES ('file', 'Text.txt', 'root', 'scdFile', '<properties><property name="Note" value="Keep me" /></properties>', '42', '')
            """;
        using var files = new TestFiles();
        var source = files.WriteSource(text);
        var items = await LegacyAscdReaderFixture.CreateReader().ReadAsync(source).Records.ToArrayAsync();

        Assert.Collection(items,
            root =>
            {
                Assert.Equal("root", root.Id);
                Assert.Equal(CatalogRecordKind.Folder, root.Kind);
                Assert.Null(root.ParentId);
                Assert.Null(root.Path);
            },
            file =>
            {
                Assert.Equal("file", file.Id);
                Assert.Equal("root", file.ParentId);
                Assert.Equal(CatalogRecordKind.File, file.Kind);
                Assert.Equal(42L, file.Size);
                Assert.Equal("Keep me", file.Properties["Note"]);
            });
    }

    [Fact]
    public async Task ReadAsync_BuildsHistoricalPathRowsWithoutAWrapper()
    {
        const string text = """
            # format: skycd-nf 2.0
            {"id":"", "fullPath":"\\share\\root", "kind":"folder", "properties":{"Password":"encrypted"}}
            # skycd.metadata {"tagDefinitions":[]}
            {"id":"raw","fullPath":"Reports/raw.txt","size":12,"properties":{}}
            {"id":"child","name":"Photo","parentId":"external","type":"File","properties":{}}
            """;
        using var files = new TestFiles();
        var source = files.WriteSource(text);
        var (records, metadata) = LegacyAscdReaderFixture.CreateReader().ReadAsync(source);
        var items = await records.ToArrayAsync();
        var section = Assert.Single(metadata);
        Assert.Equal("tagDefinitions", section.Key);
        var tags = Assert.IsType<JsonElement>(section.Value);
        Assert.Equal(JsonValueKind.Array, tags.ValueKind);
        Assert.Empty(tags.EnumerateArray());

        var share = Assert.Single(items, row => row.Name == "share");
        var root = Assert.Single(items, row => row.Name == "root");
        var reports = Assert.Single(items, row => row.Name == "Reports");
        var file = Assert.Single(items, row => row.Id == "raw");
        Assert.Null(share.ParentId);
        Assert.Null(reports.ParentId);
        Assert.Equal(share.Id, root.ParentId);
        Assert.Equal(CatalogRecordKind.Folder, root.Kind);
        Assert.Equal("encrypted", root.Properties["Password"]);
        Assert.Equal(reports.Id, file.ParentId);
        Assert.Equal("raw.txt", file.Name);
        Assert.Equal(12L, file.Size);
        Assert.Equal("external", Assert.Single(items, row => row.Id == "child").ParentId);
    }

    [Fact]
    public async Task ReadWriteReadAsync_PreservesHistoricalTerminalsAndNamedAncestors()
    {
        const string text = """
            # format: skycd-nf 2.0
            {"id":"anchor","name":"Documents","fullPath":"Disk/Documents","kind":"folder","properties":{}}
            {"id":"terminal","parentId":"anchor","fullPath":"Disk/Documents/report.pdf","size":12,"properties":{}}
            {"id":"child","name":"Notes.txt","parentId":"anchor","type":"File","properties":{}}
            """;
        using var files = new TestFiles();
        var plugin = LegacyAscdReaderFixture.CreateReader();
        var records = await ReadRecordsAsync(files.WriteSource(text));

        await plugin.WriteAsync(files.Output, new InMemoryCatalogRepository(records));

        var decoded = await ReadRecordsAsync(files.Output);
        Assert.Equal(records.Select(record => (record.Id, record.Name, record.ParentId, record.Path, record.Kind, record.Size)),
            decoded.Select(record => (record.Id, record.Name, record.ParentId, record.Path, record.Kind, record.Size)));
        Assert.Equal("Disk/Documents", Assert.Single(decoded, record => record.Id == "anchor").Path);
        var terminal = Assert.Single(decoded, record => record.Id == "terminal");
        Assert.Equal("report.pdf", terminal.Name);
        Assert.Equal("anchor", terminal.ParentId);
        Assert.Equal("anchor", Assert.Single(decoded, record => record.Id == "child").ParentId);
        Assert.DoesNotContain(decoded, record => record.Name == "Disk");
    }

    [Fact]
    public async Task ReadAsync_BuildsIndependentPathRootsAndNetworkResources()
    {
        const string text = """
            # format: skycd-nf 2.0
            {"id":"first","fullPath":"Library/x.txt","size":12,"properties":{"Note":"kept"}}
            {"id":"second","fullPath":"Other/y.txt","size":24,"properties":{}}
            {"id":"url","fullPath":"https://example.test/a","size":8,"properties":{}}
            """;
        using var files = new TestFiles();
        var records = await ReadRecordsAsync(files.WriteSource(text));

        var library = Assert.Single(records, record => record.Name == "Library");
        var other = Assert.Single(records, record => record.Name == "Other");
        var host = Assert.Single(records, record => record.Name == "example.test");
        Assert.All(new[] { library, other, host }, root => Assert.Null(root.ParentId));
        var file = Assert.Single(records, record => record.Id == "first");
        Assert.Equal(library.Id, file.ParentId);
        Assert.Equal("kept", file.Properties["Note"]);
        Assert.Equal(other.Id, Assert.Single(records, record => record.Id == "second").ParentId);
        var url = Assert.Single(records, record => record.Id == "url");
        Assert.Equal(host.Id, url.ParentId);
        Assert.Equal(CatalogRecordKind.NetworkResource, url.Kind);
    }

    [Fact]
    public async Task ReadAsync_RejectsHistoricalPathAliasesInsteadOfDroppingARecord()
    {
        const string text = """
            # format: skycd-nf 2.0
            {"id":"first","fullPath":"Library/x.txt","properties":{"Note":"one"}}
            {"id":"second","fullPath":"library/x.txt","properties":{"Note":"two"}}
            """;
        using var files = new TestFiles();
        await Assert.ThrowsAsync<AscdDuplicatePathException>(() => ReadRecordsAsync(files.WriteSource(text)));
    }

    [Theory]
    [InlineData("en", "duplicate path")]
    [InlineData("lt", "kartojasi kelias")]
    public async Task ReadAsync_LocalizesHistoricalPathErrors(string culture, string expected)
    {
        const string text = """
            # format: skycd-nf 2.0
            {"id":"first","fullPath":"Library/x.txt"}
            {"id":"second","fullPath":"library/x.txt"}
            """;
        using var files = new TestFiles();
        var source = files.WriteSource(text);
        var reader = LegacyAscdReaderFixture.CreateReader(culture);
        var error = await Assert.ThrowsAsync<AscdDuplicatePathException>(async () => await reader.ReadAsync(source).Records.ToArrayAsync());
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAsync_ExplicitPathParentDoesNotCreateAnUnrelatedFolder()
    {
        const string text = """
            # format: skycd-nf 2.0
            {"id":"parent","name":"Real","type":"Folder"}
            {"id":"child","parentId":"parent","fullPath":"Unrelated/file.txt","size":12}
            """;
        using var files = new TestFiles();
        var records = await ReadRecordsAsync(files.WriteSource(text));

        Assert.Equal(2, records.Length);
        var child = Assert.Single(records, record => record.Id == "child");
        Assert.Equal("parent", child.ParentId);
        Assert.Equal("file.txt", child.Name);
        Assert.DoesNotContain(records, record => record.Name == "Unrelated");
    }

    [Fact]
    public async Task ReadAsync_RejectsMissingHistoricalPathParents()
    {
        const string text = """
            # format: skycd-nf 2.0
            {"id":"child","parentId":"missing","fullPath":"Library/x.txt"}
            """;
        using var files = new TestFiles();
        await Assert.ThrowsAsync<AscdInvalidParentException>(() => ReadRecordsAsync(files.WriteSource(text)));
    }

    [Fact]
    public async Task TypedRoundTrip_KeepsRecordHierarchyExactPropertiesAndSections()
    {
        const string envelope = "skycd.enc.v1:opaque-secret-envelope";
        CatalogRecord[] records =
        [
            new("root", "Capture", CatalogRecordKind.Folder)
            {
                ChildrenCount = 1,
                ContentsState = CatalogRecordContentsState.NotScanned,
                UnresolvedStatusName = "Review",
                SourceType = "test.capture",
                Properties = new SkyCD.SDK.Properties.PropertiesCollection(StringComparer.Ordinal)
                {
                    ["Serial number"] = envelope,
                    ["Rating"] = new Dictionary<string, object?> { ["Stars"] = 4 },
                    ["rating"] = false
                }
            },
            new("file", "Picture.jpg", CatalogRecordKind.File) { ParentId = "root", Size = 24 }
        ];
        var metadata = new Dictionary<string, object?>
        {
            ["tagDefinitions"] = new[] { new { Id = "tag", Name = "Photos" } },
            ["locationDefinitions"] = Array.Empty<object>(),
            ["example.catalog"] = JsonSerializer.SerializeToElement(new { Notes = "Kept (for users)" }),
            ["nullable"] = null
        };
        var plugin = LegacyAscdReaderFixture.CreateReader();
        using var files = new TestFiles();
        var size = await plugin.WriteAsync(files.Output, new InMemoryCatalogRepository(records), metadata);
        Assert.Equal(new FileInfo(files.Output).Length, size);

        var (restored, restoredMetadata) = plugin.ReadAsync(files.Output);
        var output = await restored.ToArrayAsync();
        Assert.Equal(metadata.Keys, restoredMetadata.Keys);
        Assert.Equal("Photos", Assert.IsType<JsonElement>(restoredMetadata["tagDefinitions"])[0].GetProperty("name").GetString());
        Assert.Empty(Assert.IsType<JsonElement>(restoredMetadata["locationDefinitions"]).EnumerateArray());
        Assert.Equal("Kept (for users)", Assert.IsType<JsonElement>(restoredMetadata["example.catalog"]).GetProperty("Notes").GetString());
        Assert.Equal(JsonValueKind.Null, Assert.IsType<JsonElement>(restoredMetadata["nullable"]).ValueKind);
        Assert.Equal(records.Select(record => record.Id), output.Select(record => record.Id));
        Assert.Null(output[0].Path);
        Assert.Equal("Review", output[0].Status);
        Assert.Equal("test.capture", output[0].SourceType);
        Assert.Equal(CatalogRecordContentsState.NotScanned, output[0].ContentsState);
        Assert.Equal(1L, output[0].ChildrenCount);
        Assert.Equal(envelope, output[0].Properties["Serial number"]);
        Assert.Equal(4, Assert.IsType<JsonElement>(output[0].Properties["Rating"]).GetProperty("Stars").GetInt32());
        Assert.False(Assert.IsType<JsonElement>(output[0].Properties["rating"]).GetBoolean());
        Assert.Equal("root", output[1].ParentId);
        Assert.Equal(24L, output[1].Size);
    }

    [Fact]
    public async Task ReadAsync_RejectsAliasesInHistoricalJsonPropertyObjects()
    {
        const string text = """
            # format: skycd-nf 1.0
            {"id":"bad","name":"Aliases","properties":{"Rating":1,"rating":2}}
            """;
        using var files = new TestFiles();
        var source = files.WriteSource(text);
        var error = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await LegacyAscdReaderFixture.CreateReader().ReadAsync(source).Records.ToArrayAsync());

        Assert.Contains("cannot be represented without data loss", error.GetBaseException().Message);
    }

    [Fact]
    public async Task ReadAsync_LocalizesInvalidCompressionAndPreservesTheUnderlyingError()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, [0x07]);
            var reader = LegacyAscdReaderFixture.CreateReader("lt");

            var error = await Assert.ThrowsAsync<InvalidDataException>(async () =>
                await reader.ReadAsync(path).Records.ToArrayAsync());

            Assert.Equal("Nepavyko išskleisti šio ASCD failo.", error.Message);
            var compressionError = Assert.IsType<AscdUnreadableCompressionException>(error.InnerException);
            Assert.IsType<InvalidDataException>(compressionError.InnerException);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ReadAsync_ReportsLineNumberDuringDeferredEnumeration()
    {
        const string text = """
            # format: skycd-nf 2.0
            {"id":"first","name":"First","type":"File","properties":{}}
            {"id":"bad","name":
            """;
        using var files = new TestFiles();
        var source = files.WriteSource(text);
        await using var items = LegacyAscdReaderFixture.CreateReader().ReadAsync(source).Records.GetAsyncEnumerator();
        Assert.True(await items.MoveNextAsync());
        Assert.Equal("first", items.Current.Id);

        var failure = await Assert.ThrowsAsync<InvalidDataException>(async () => await items.MoveNextAsync());
        Assert.Equal("Line 3: Invalid JSON record.", failure.Message);
        Assert.IsType<AscdInvalidRecordException>(failure.InnerException);
    }
}
