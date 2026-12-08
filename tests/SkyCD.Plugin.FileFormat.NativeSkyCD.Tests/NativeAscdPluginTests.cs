using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.Plugin.FileFormat.NativeSkyCD;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Models;
using Xunit;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Tests;

public class NativeAscdPluginTests
{
    [Fact]
    public async Task ReadAsync_ParsesOwnedAscdFixture()
    {
        var plugin = LegacyAscdReaderFixture.CreateReader();
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Ascd", "catalog-sample.ascd");

        await using var source = File.OpenRead(fixturePath);
        var result = await plugin.ReadAsync(new FileFormatReadRequest
        {
            FormatId = "legacy-ascd",
            Source = source,
            FileName = "catalog-sample.ascd"
        });

        Assert.True(result.Success, result.Error);
        var rows = Assert.IsType<List<Dictionary<string, object?>>>(result.Payload);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, row => Equals(row["id"]?.ToString(), "1") && Equals(row["type"]?.ToString(), "Folder"));
        Assert.Contains(rows, row => Equals(row["id"]?.ToString(), "2") && Equals(row["size"]?.ToString(), "6"));
    }

    [Fact]
    public async Task ReadAsync_ParsesLegacyFixtures()
    {
        var plugin = LegacyAscdReaderFixture.CreateReader();
        var fixtures = new[] { "my-documents.ascd", "ftpz.ascd" };
        var fixtureDir = Path.Combine(AppContext.BaseDirectory, "fixtures");
        if (!Directory.Exists(fixtureDir) || fixtures.All(f => !File.Exists(Path.Combine(fixtureDir, f))))
        {
            return; // Skip if fixtures are not available (e.g., in CI without legacy folder)
        }

        foreach (var fixture in fixtures)
        {
            var fixturePath = Path.Combine(fixtureDir, fixture);
            if (!File.Exists(fixturePath))
                continue; // Skip missing fixtures
            var bytes = await File.ReadAllBytesAsync(fixturePath);
            await using var source = new MemoryStream(bytes);

            var result = await plugin.ReadAsync(new FileFormatReadRequest
            {
                FormatId = "legacy-ascd",
                Source = source,
                FileName = fixture
            });

            Assert.True(result.Success, result.Error);
            var payload = Assert.IsType<List<Dictionary<string, object?>>>(result.Payload);
            Assert.NotEmpty(payload);
            Assert.All(payload, row =>
            {
                Assert.False(string.IsNullOrWhiteSpace(row["id"]?.ToString()));
                Assert.False(string.IsNullOrWhiteSpace(row["name"]?.ToString()));
                Assert.False(string.IsNullOrWhiteSpace(row["type"]?.ToString()));
            });
        }
    }

    [Fact]
    public async Task ReadThenWriteThenReadAsync_RoundTripsEntries()
    {
        var plugin = LegacyAscdReaderFixture.CreateReader();
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "fixtures", "my-documents.ascd");

        if (!File.Exists(fixturePath))
        {
            return; // Skip if fixture is not available (e.g., in CI without legacy folder)
        }

        var bytes = await File.ReadAllBytesAsync(fixturePath);
        await using var source = new MemoryStream(bytes);

        var firstRead = await plugin.ReadAsync(new FileFormatReadRequest
        {
            FormatId = "legacy-ascd",
            Source = source,
            FileName = "my-documents.ascd"
        });

        Assert.True(firstRead.Success, firstRead.Error);
        var payload = Assert.IsType<List<Dictionary<string, object?>>>(firstRead.Payload);

        await using var target = new MemoryStream();
        var write = await plugin.WriteAsync(new FileFormatWriteRequest
        {
            FormatId = "legacy-ascd",
            Target = target,
            Payload = payload,
            FileName = "my-documents.ascd"
        });

        Assert.True(write.Success, write.Error);

        target.Position = 0;
        var secondRead = await plugin.ReadAsync(new FileFormatReadRequest
        {
            FormatId = "legacy-ascd",
            Source = target,
            FileName = "my-documents.ascd"
        });

        Assert.True(secondRead.Success, secondRead.Error);
        var reparsed = Assert.IsType<List<Dictionary<string, object?>>>(secondRead.Payload);
        Assert.Equal(payload.Count, reparsed.Count);
        Assert.Equal(payload[0]["name"]?.ToString(), reparsed[0]["name"]?.ToString());
        Assert.Equal(payload[0]["size"]?.ToString(), reparsed[0]["size"]?.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriteAndReadAsync_PreservesChildCountForTypedAndJsonPayloads(bool typedPayload)
    {
        object payload;
        if (typedPayload)
        {
            var catalog = new LegacyAscdCatalog();
            catalog.Entries.Add(new LegacyAscdEntry
            {
                Id = "archive",
                ParentId = "-1",
                Name = "Bundle.zip",
                Type = "scdFile",
                SizeBytes = 200,
                ChildrenCount = 3,
                ContentsState = "Incomplete"
            });
            payload = catalog;
        }
        else
        {
            payload = JsonSerializer.Deserialize<JsonElement>("""
                [{"id":"archive","name":"Bundle.zip","type":"File","size":200,
                  "childrenCount":3,"contentsState":"Incomplete"}]
                """);
        }

        var row = await RoundTripSingleRowAsync(payload);

        Assert.Equal(3L, row["childrenCount"]);
        Assert.Equal(200L, row["size"]);
        Assert.Equal("Incomplete", row["contentsState"]);
    }

    [Theory]
    [InlineData("INSERT INTO list VALUES ('0', 'Bundle.zip', '-1', 'scdFile', '', '200', '<?Application_ID?>')")]
    [InlineData("""{"id":"archive","name":"Bundle.zip","type":"File","size":200}""")]
    public async Task ReadThenWriteAsync_AcceptsOlderRecordsWithoutChildCount(string record)
    {
        await using var source = new MemoryStream(CompressText($"# format: skycd-nf 1.0\n{record}"));
        var result = await LegacyAscdReaderFixture.CreateReader().ReadAsync(new FileFormatReadRequest
        {
            FormatId = "legacy-ascd",
            Source = source
        });
        Assert.True(result.Success, result.Error);
        var row = await RoundTripSingleRowAsync(Assert.IsType<List<Dictionary<string, object?>>>(result.Payload));
        Assert.Equal("Bundle.zip", row["name"]);
        Assert.Equal(0L, row["childrenCount"]);
    }

    private static async Task<Dictionary<string, object?>> RoundTripSingleRowAsync(object payload)
    {
        var plugin = LegacyAscdReaderFixture.CreateReader();
        await using var stream = new MemoryStream();
        var written = await plugin.WriteAsync(new FileFormatWriteRequest
        {
            FormatId = "legacy-ascd",
            Target = stream,
            Payload = payload
        });
        Assert.True(written.Success, written.Error);

        stream.Position = 0;
        var reopened = await plugin.ReadAsync(new FileFormatReadRequest
        {
            FormatId = "legacy-ascd",
            Source = stream
        });
        Assert.True(reopened.Success, reopened.Error);
        return Assert.Single(Assert.IsType<List<Dictionary<string, object?>>>(reopened.Payload));
    }

    [Fact]
    public async Task ReadAsync_RejectsInvalidHeader()
    {
        var plugin = LegacyAscdReaderFixture.CreateReader();
        var invalidText =
            "INSERT INTO list (`ID`, `Name`, `ParentID`, `Type`, `Properties`,`Size`, `AID`) VALUES ('0', 'Root', '-1', 'scdFolder', '', '0', '<?Application_ID?>')";
        var compressed = CompressText(invalidText);
        await using var source = new MemoryStream(compressed);

        var result = await plugin.ReadAsync(new FileFormatReadRequest
        {
            FormatId = "legacy-ascd",
            Source = source
        });

        Assert.False(result.Success);
        Assert.Contains("header", result.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"\\server\share\", @"\\server\share\")]
    [InlineData(@"C:\O''Brien)\", @"C:\O'Brien)\")]
    public async Task ReadAsync_PreservesTrailingBackslashInLegacyFolderName(string encodedName, string expectedName)
    {
        var payload = $"""
                       # format: skycd-nf 1.0
                       INSERT INTO list VALUES ('0', '{encodedName}', '-1', 'scdFolder', '', '0', '<?Application_ID?>')
                       """;
        await using var source = new MemoryStream(CompressText(payload));
        var result = await LegacyAscdReaderFixture.CreateReader().ReadAsync(new FileFormatReadRequest
        {
            FormatId = "legacy-ascd",
            Source = source
        });

        Assert.True(result.Success, result.Error);
        var document = Assert.Single(Assert.IsType<List<Dictionary<string, object?>>>(result.Payload));
        Assert.Equal(expectedName, document["name"]);
    }

    [Fact]
    public async Task ReadAsync_RejectsMalformedJsonRecordWithLineNumber()
    {
        const string payload = """
                               # format: skycd-nf 1.0
                               {"id":"1","name":"before.txt","type":"File","size":1}
                               {"id":"2","name":"broken.txt
                               {"id":"3","name":"after.txt","type":"File","size":3}
                               """;
        await using var source = new MemoryStream(CompressText(payload));

        var result = await LegacyAscdReaderFixture.CreateReader().ReadAsync(new FileFormatReadRequest
        {
            FormatId = "legacy-ascd",
            Source = source
        });

        Assert.False(result.Success);
        Assert.Equal("Line 3: Invalid JSON record.", result.Error);
        Assert.Null(result.Payload);
    }

    [Fact]
    public async Task ReadAsync_ToleratesTrailingJunkAndSubstitutesAppId()
    {
        var plugin = LegacyAscdReaderFixture.CreateReader();
        var payload =
            """
            # format: skycd-nf 1.0
            SOME RANDOM TEXT
            INSERT INTO list (`ID`, `Name`, `ParentID`, `Type`, `Properties`,`Size`, `AID`) VALUES ('0', 'Root', '-1', 'scdFolder', '', '0', '<?Application_ID?>'); DROP TABLE list;
            """;
        var compressed = CompressText(payload);
        await using var source = new MemoryStream(compressed);

        var result = await plugin.ReadAsync(new FileFormatReadRequest
        {
            FormatId = "legacy-ascd",
            Source = source
        });

        Assert.True(result.Success, result.Error);
        var documents = Assert.IsType<List<Dictionary<string, object?>>>(result.Payload);
        var entry = Assert.Single(documents);
        Assert.Equal(Guid.Empty.ToString(), entry["applicationId"]?.ToString());
    }

    [Fact]
    public async Task WriteAsync_EmitsJsonDocumentLines()
    {
        var plugin = LegacyAscdReaderFixture.CreateReader();
        var payload = new List<Dictionary<string, object?>>
        {
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["id"] = "1",
                ["name"] = "Root",
                ["parentId"] = null,
                ["type"] = "Folder",
                ["size"] = 0L,
                ["childrenCount"] = 0L,
                ["properties"] = ""
            }
        };

        await using var target = new MemoryStream();
        var write = await plugin.WriteAsync(new FileFormatWriteRequest
        {
            FormatId = "legacy-ascd",
            Target = target,
            Payload = payload,
            FileName = "doc.ascd"
        });

        Assert.True(write.Success, write.Error);
        target.Position = 0;
        using var decompressed = new DeflateStream(target, CompressionMode.Decompress, leaveOpen: true);
        using var reader = new StreamReader(decompressed);
        var content = await reader.ReadToEndAsync();

        Assert.Equal("# format: skycd-nf 2.0", content.Split('\n')[0].TrimEnd('\r'));
        Assert.Contains("\"id\":\"1\"", content, StringComparison.Ordinal);
        Assert.DoesNotContain("INSERT INTO", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Version2_RoundTripsEveryJsonPropertyType()
    {
        using var input = JsonDocument.Parse("""
            [{"id":"json","name":"JSON","properties":{
                "text":"value","number":1.00000000000000000000000000001,"large":1e500,
                "boolean":true,"null":null,"array":[1,false,null],
                "object":{"Key":1,"key":2},"control\u0001":42
            }}]
            """);
        var row = await RoundTripSingleRowAsync(input.RootElement);
        var properties = Assert.IsType<Dictionary<string, JsonElement>>(row["properties"]);
        foreach (var member in input.RootElement[0].GetProperty("properties").EnumerateObject())
        {
            Assert.True(JsonElement.DeepEquals(member.Value, properties[member.Name]), member.Name);
        }
    }

    [Theory]
    [InlineData("""{"name":"Empty key","properties":{"":true}}""")]
    [InlineData("""{"name":"Duplicate key","properties":{"test":1,"test":2}}""")]
    [InlineData("""{"name":"XML","properties":"<properties />"}""")]
    public async Task Version2_RejectsInvalidPropertyObjects(string record)
    {
        await using var source = new MemoryStream(CompressText($"# format: skycd-nf 2.0\n{record}"));
        var result = await LegacyAscdReaderFixture.CreateReader().ReadAsync(
            new FileFormatReadRequest { FormatId = "legacy-ascd", Source = source });

        Assert.False(result.Success);
    }

    [Fact]
    public async Task ReadAsync_AcceptsOriginalUnquotedParentAndSize()
    {
        const string text = """
            # format: skycd-nf 1.0
            INSERT INTO list (`ID`, `Name`, `ParentID`, `Type`, `Properties`, `Size`, `AID`) VALUES ('2', 'File', 1, 'scdFile', '', 42, '<?Application_ID?>')
            """;
        await using var source = new MemoryStream(CompressText(text));
        var result = await LegacyAscdReaderFixture.CreateReader().ReadAsync(
            new FileFormatReadRequest { FormatId = "legacy-ascd", Source = source });

        Assert.True(result.Success, result.Error);
        var row = Assert.Single(Assert.IsType<List<Dictionary<string, object?>>>(result.Payload));
        Assert.Equal("1", row["parentId"]);
        Assert.Equal(42L, row["size"]);
    }

    [Theory]
    [InlineData("# format: skycd-nf 3.0")]
    [InlineData("# format: skycd-nf2.0")]
    [InlineData("# format: skycd-nf 2.0\nINSERT INTO list VALUES ('0', 'Root', '-1', 'scdFolder', '', '0', '')")]
    public async Task ReadAsync_RejectsUnsupportedVersionsAndLegacyRowsInVersion2(string text)
    {
        await using var source = new MemoryStream(CompressText(text));
        var result = await LegacyAscdReaderFixture.CreateReader().ReadAsync(
            new FileFormatReadRequest { FormatId = "legacy-ascd", Source = source });

        Assert.False(result.Success);
    }

    [Theory]
    [InlineData("scdCDDisk", "Media")]
    [InlineData("SCDCDDISK", "Media")]
    [InlineData("scdMedia", "Media")]
    [InlineData("scdNetworkRecource", "NetworkFolder")]
    [InlineData("scdNetworkFolder", "NetworkFolder")]
    [InlineData("scdNetworkResource", "NetworkResource")]
    [InlineData("scdFile", "File")]
    public async Task ReadWriteReadAsync_PreservesLegacyNodeTypes(string legacyType, string expected)
    {
        var text = "# format: skycd-nf 1.0\n" +
            $"INSERT INTO list VALUES ('0', 'Root', '-1', '{legacyType}', '', '0', '<?Application_ID?>')";
        await using var source = new MemoryStream(CompressText(text));
        var plugin = LegacyAscdReaderFixture.CreateReader();
        var read = await plugin.ReadAsync(new FileFormatReadRequest { FormatId = "legacy-ascd", Source = source });
        Assert.True(read.Success, read.Error);
        var row = Assert.Single(Assert.IsType<List<Dictionary<string, object?>>>(read.Payload));
        Assert.Equal(expected, row["type"]);
        Assert.Equal(legacyType, row["legacyType"]);
        await using var target = new MemoryStream();
        var write = await plugin.WriteAsync(new FileFormatWriteRequest { FormatId = "legacy-ascd", Target = target, Payload = read.Payload! });
        Assert.True(write.Success, write.Error);
        target.Position = 0;
        var reread = await plugin.ReadAsync(new FileFormatReadRequest { FormatId = "legacy-ascd", Source = target });
        Assert.True(reread.Success, reread.Error);
        var restored = Assert.Single(Assert.IsType<List<Dictionary<string, object?>>>(reread.Payload));
        Assert.Equal(expected, restored["type"]);
        Assert.Equal(legacyType, restored["legacyType"]);
    }

    private static byte[] CompressText(string text)
    {
        using var output = new MemoryStream();
        using (var compressed = new DeflateStream(output, CompressionMode.Compress, leaveOpen: true))
        using (var writer = new StreamWriter(compressed))
        {
            writer.Write(text);
        }

        return output.ToArray();
    }
}
