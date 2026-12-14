using SkyCD.Presentation.Catalog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;
using SkyCD.App.Views;
using SkyCD.Couchbase;
using SkyCD.Documents;
using SkyCD.Documents.Repository;
using SkyCD.Plugin.Runtime.Exceptions;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.TestSupport;
using SkyCD.UI.Localization;
using Xunit;
using SkyCD.TestFixtures;

namespace SkyCD.App.Tests;

public sealed class LegacyAscdHistoricalPropertiesTests
{
    [Fact]
    public async Task HistoricalObjectsAndXmlSurviveDesktopImportAndProviderRewrite()
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("historical.ascd");
        await WriteCatalogAsync(input,
            """{"id":"typed","name":"Earlier JSON","fullPath":"ignored/typed","status":"wrapper","properties":{"StatusName":"stored","Year":9007199254740993.0,"Details":{"I":1,"i":2,"tags":[true,null]},"Note":"{\"looks\":true}","Null":null}}""",
            """{"id":"xml","name":"Legacy XML","properties":"<properties><property name=\"Year\" value=\"2026\" /></properties>"}""");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var rewritten = workspace.GetPath("rewritten.ascd");
        var original = await new CatalogLoadService(formats).LoadAsync(input,
            (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>());
        AssertProperties(original);
        var payload = await CatalogFileImport.ReadAsync(formats.ReadCatalog(input, "legacy-ascd"),
            System.Threading.CancellationToken.None);
        await RewriteAsync(formats, rewritten, payload);
        var reopened = await new CatalogLoadService(formats).LoadAsync(rewritten,
            (rows, _) => CatalogImportTests.Extract(rows!), new Progress<int>());
        AssertProperties(reopened);
        using var database = new DatabaseManager();
        using var connection = database.Connect("default", workspace.GetPath("fresh-profile"));
        var repository = Assert.IsType<CatalogDocumentRepository>(new RepositoryManager(database).For<CatalogDocument>());
        foreach (var document in reopened)
        {
            repository.Save(document.Id, document);
        }
        AssertProperties(repository.GetAll());
    }

    [Theory]
    [InlineData("""{"same":1,"same":2}""", "en", "Line 3: The historical ASCD properties contain a duplicate key 'same'.")]
    [InlineData("""{"nested":{"same":1,"same":2}}""", "en", "Line 3: The historical ASCD properties contain a duplicate key 'same'.")]
    [InlineData("""{"items":[{"same":1,"same":2}]}""", "en", "Line 3: The historical ASCD properties contain a duplicate key 'same'.")]
    [InlineData("""{"same":1,"same":2}""", "lt", "Eilutė 3: Istorinio ASCD įrašo savybėse kartojasi raktas „same“.")]
    public async Task DuplicateHistoricalKeysFailBeforeTheDesktopImportCallback(
        string properties, string cultureName, string expected)
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("duplicate.ascd");
        await WriteCatalogAsync(input,
            """{"id":"good","name":"Good row","properties":{"valid":true}}""",
            $$$"""{"id":"bad","name":"Duplicate row","properties":{{{properties}}}}""");
        var formats = new FileFormatManager([LegacyAscdLocalization.CreateReader(cultureName)]);
        var importStarted = false;
        var error = await Assert.ThrowsAsync<FileFormatReadFailedException>(() =>
            new CatalogLoadService(formats).LoadAsync(input, (payload, _) =>
            {
                importStarted = true;
                return CatalogImportTests.Extract(payload!);
            }, new Progress<int>()));
        Assert.Contains(expected, error.Message);
        Assert.False(importStarted);
    }

    [Theory]
    [InlineData("en", "{", "Line 2: Invalid JSON record.")]
    [InlineData("lt", "{", "Eilutė 2: Netinkamas JSON įrašas.")]
    [InlineData("fr", "{", "Line 2: Invalid JSON record.")]
    [InlineData("en", """{"id":"bad","name":"Bad row","properties":{"number":1.00000000000000000000000000001}}""",
        "Line 2: The historical ASCD property 'number' cannot be represented without data loss.")]
    [InlineData("lt", """{"id":"bad","name":"Bad row","properties":{"number":1.00000000000000000000000000001}}""",
        "Eilutė 2: Istorinio ASCD įrašo savybės „number“ negalima perteikti neprarandant duomenų.")]
    public async Task HistoricalReadFailurePreservesTheLineAndLocalizesTheReason(
        string cultureName, string record, string expected)
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("invalid.ascd");
        await WriteCatalogAsync(input, record);
        var formats = new FileFormatManager([LegacyAscdLocalization.CreateReader(cultureName)]);
        var error = await Assert.ThrowsAsync<FileFormatReadFailedException>(() =>
            new CatalogLoadService(formats).LoadAsync(input,
                (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>()));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public async Task ReaderReturnsRecordsAndEmptyMetadataForHistoricalRows()
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("valid.ascd");
        await WriteCatalogAsync(input, """{"id":"good","name":"Valid row","properties":{"Tag":true}}""");

        var (records, metadata) = LegacyAscdReaderFixture.CreateReader().ReadAsync(input);

        Assert.Equal("good", (await records.SingleAsync()).Id);
        Assert.Empty(metadata);
    }

    [Theory]
    [InlineData("""{"":1}""")]
    [InlineData("""{"bad\u0001":1}""")]
    [InlineData("""{"number":1.00000000000000000000000000001}""")]
    public async Task UnrepresentableHistoricalPropertiesFailWithTheRecordLine(string properties)
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("unsupported.ascd");
        await WriteCatalogAsync(input,
            $$$"""{"id":"bad","name":"Unsupported row","properties":{{{properties}}}}""");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var error = await Assert.ThrowsAsync<FileFormatReadFailedException>(() =>
            new CatalogLoadService(formats).LoadAsync(input,
                (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>()));
        Assert.Contains("Line 2:", error.Message);
        Assert.Contains("cannot be represented without data loss", error.Message);
    }

    [Fact]
    public async Task HistoricalAliasesThatWouldCollapseOnSaveFailDesktopImport()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            using var workspace = new TestWorkspace();
            var input = workspace.GetPath("alias.ascd");
            await WriteCatalogAsync(input, """{"id":"bad","name":"Aliases","properties":{"I":1,"i":2}}""");
            var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
            var replacementStarted = false;
            var error = await Record.ExceptionAsync(() => new CatalogLoadService(formats).LoadAsync(input,
                (payload, _) =>
                {
                    var entries = CatalogImportTests.Extract(payload!);
                    replacementStarted = true;
                    return entries;
                }, new Progress<int>()));
            Assert.Contains("cannot be represented without data loss", Assert.IsAssignableFrom<Exception>(error)
                .GetBaseException().Message);
            Assert.False(replacementStarted);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public async Task LegacyPathOnlyRowsStillImportWithoutHistoricalObjects()
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("paths.ascd");
        await WriteCatalogAsync(input, """{"fullPath":"Folder/report.txt","size":24}""");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var entries = await new CatalogLoadService(formats).LoadAsync(input,
            (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>());
        Assert.Contains(entries, entry => entry.Name == "report.txt" && entry.Size == 24);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoricalObjectsAttachToMixedFilesystemAndHttpsTerminals(bool rewrite)
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("mixed.ascd");
        await WriteCatalogAsync(input,
            """{"id":"library","name":"Named library","kind":"Folder"}""",
            """{"id":"linked","fullPath":"Linked","kind":"Folder","parentId":"library","properties":{"Note":"Linked"}}""",
            """{"id":"ordinary","fullPath":" Branch /ordinary.txt","size":12}""",
            """{"id":"branch","fullPath":"Branch","kind":"Folder","size":48,"properties":{"BranchNotes":{"I":"upper","i":"lower"}}}""",
            """{"id":"file","fullPath":"Branch/report.txt","size":24,"icon":"wrapper","status":"wrapper","properties":{"Icon":"custom","StatusName":"stored","Null":null}}""",
            """{"id":"remote","fullPath":"https://example.test/branch?mode=x","size":96,"properties":{"Title":"HTTPS terminal"}}""",
            """{"id":"named","name":"Structured","parentId":"branch","properties":{"enabled":true}}""",
            """{"id":"archive","fullPath":"Archive.zip","kind":"File","size":50,"properties":{"Caption":"Archive"}}""",
            """{"id":"path-child","fullPath":"Archive.zip/asset.txt","size":12}""",
            """{"id":"named-child","name":"Named in archive","parentId":"archive"}""");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        if (rewrite)
        {
            var original = await CatalogFileImport.ReadAsync(formats.ReadCatalog(input, "legacy-ascd"),
                System.Threading.CancellationToken.None);
            input = workspace.GetPath("rewritten-mixed.ascd");
            await RewriteAsync(formats, input, original);
        }

        var entries = await new CatalogLoadService(formats).LoadAsync(input,
            (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>());
        using var database = new DatabaseManager();
        using var connection = database.Connect("default", workspace.GetPath("mixed-profile"));
        var repository = Assert.IsType<CatalogDocumentRepository>(new RepositoryManager(database).For<CatalogDocument>());
        foreach (var document in entries)
        {
            repository.Save(document.Id, document);
        }
        var reopened = repository.GetAll();

        Assert.Equal("Named library", Assert.Single(reopened, entry => entry.Id == "library").Name);
        Assert.Equal("library", Assert.Single(reopened, entry => entry.Id == "linked").ParentId);
        var branch = Assert.Single(reopened, entry => entry.Id == "branch");
        Assert.Equal(SkyCD.Documents.Enum.CatalogDocumentType.Folder, branch.Type);
        Assert.Null(branch.ParentId);
        Assert.Equal(48L, branch.Size);
        var notes = Assert.IsType<Dictionary<string, object?>>(branch.Properties["BranchNotes"]);
        Assert.Equal("upper", notes["I"]);
        Assert.Equal("lower", notes["i"]);
        Assert.Equal(branch.Id, Assert.Single(reopened, entry => entry.Id == "ordinary").ParentId);
        var file = Assert.Single(reopened, entry => entry.Id == "file");
        Assert.Equal(branch.Id, file.ParentId);
        Assert.Equal(24L, file.Size);
        Assert.Equal("custom", file.Properties["Icon"]);
        Assert.Equal("stored", file.Properties["StatusName"]);
        Assert.True(file.Properties.ContainsKey("Null"));
        Assert.Null(file.Properties["Null"]);
        var remote = Assert.Single(reopened, entry => entry.Id == "remote");
        Assert.Equal(SkyCD.Documents.Enum.CatalogDocumentType.NetworkResource, remote.Type);
        Assert.Equal(96L, remote.Size);
        Assert.Equal("HTTPS terminal", remote.Properties["Title"]);
        var named = Assert.Single(reopened, entry => entry.Id == "named");
        Assert.Equal(branch.Id, named.ParentId);
        Assert.Equal(true, named.Properties["enabled"]);
        var archive = Assert.Single(reopened, entry => entry.Id == "archive");
        Assert.Equal(2L, archive.ChildrenCount);
        Assert.Equal("Archive", archive.Properties["Caption"]);
        Assert.Equal(archive.Id, Assert.Single(reopened, entry => entry.Id == "path-child").ParentId);
        Assert.Equal(archive.Id, Assert.Single(reopened, entry => entry.Id == "named-child").ParentId);
    }

    [Fact]
    public async Task AllFullPathRowsRetainLegacyNamesKindsAndIdsWhileAddingProperties()
    {
        using var workspace = new TestWorkspace();
        var legacy = workspace.GetPath("legacy.ascd");
        var historical = workspace.GetPath("typed.ascd");
        const string folder = """{"id":"unused-folder","name":"ignored folder","kind":"Folder","fullPath":"Branch","size":48}""";
        const string file = """{"id":"unused-file","name":"ignored file","fullPath":"Branch/report.txt","size":24}""";
        await WriteCatalogAsync(legacy, folder, file);
        await WriteCatalogAsync(historical, folder,
            """{"id":"unused-file","name":"ignored file","fullPath":"Branch/report.txt","size":24,"properties":{"Value":true}}""");

        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var loader = new CatalogLoadService(formats);
        var originalShape = await loader.LoadAsync(legacy,
            (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>());
        var opened = await loader.LoadAsync(historical,
            (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>());
        Assert.Equal(originalShape.Select(entry => (entry.Id, entry.ParentId, entry.Name, entry.Type, entry.Size)),
            opened.Select(entry => (entry.Id, entry.ParentId, entry.Name, entry.Type, entry.Size)));
        var fileEntry = Assert.Single(opened, entry => entry.Id == "unused-file");
        Assert.Equal("ignored file", fileEntry.Name);
        Assert.Null(fileEntry.ParentId);
        Assert.Equal(true, fileEntry.Properties["Value"]);
    }

    [Theory]
    [InlineData(false, 8)]
    [InlineData(true, 9)]
    public async Task HistoricalPropertiesDoNotChangeLegacyDeduplicationOfUnrelatedPlainPaths(bool reverse, long expectedSize)
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("ordinary-aliases.ascd");
        const string first = """{"fullPath":"Shared/report.txt","size":8}""";
        const string second = """{"fullPath":"shared/report.txt","size":9}""";
        await WriteCatalogAsync(input, reverse ? second : first, reverse ? first : second,
            """{"fullPath":"Other.txt","properties":{"Tag":true}}""");

        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var entries = await new CatalogLoadService(formats).LoadAsync(input,
            (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>());
        Assert.Equal(expectedSize, Assert.Single(entries, entry => entry.Name == "report.txt").Size);
        Assert.Equal(true, Assert.Single(entries, entry => entry.Name == "Other.txt").Properties["Tag"]);
    }

    [Theory]
    [InlineData(" Branch /report.txt", "Branch/report.txt", false, false)]
    [InlineData(" Branch /report.txt", "Branch/report.txt", true, false)]
    [InlineData("https://EXAMPLE.test:443/report", "https://example.test/report", false, false)]
    [InlineData("https://EXAMPLE.test:443/report", "https://example.test/report", true, false)]
    [InlineData("Branch/report.txt", "branch/report.txt", false, true)]
    [InlineData("Branch/report.txt", "branch/report.txt", true, true)]
    public async Task MixedHistoricalPathAliasesFailBeforeReplacement(
        string first, string second, bool metadataLast, bool wrapperOnly)
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("path-alias.ascd");
        var metadataPath = metadataLast ? second : first;
        var metadata = wrapperOnly
            ? System.Text.Json.JsonSerializer.Serialize(new { fullPath = metadataPath, icon = "custom" })
            : System.Text.Json.JsonSerializer.Serialize(new { fullPath = metadataPath, properties = new { property = true } });
        var ordinary = System.Text.Json.JsonSerializer.Serialize(new { fullPath = metadataLast ? first : second, size = 24 });
        await WriteCatalogAsync(input, metadataLast ? ordinary : metadata, metadataLast ? metadata : ordinary,
            """{"id":"named","name":"Placed separately","properties":{"Tag":true}}""");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var replacementStarted = false;
        var error = await Record.ExceptionAsync(() => new CatalogLoadService(formats).LoadAsync(input, (payload, _) =>
        {
            var entries = CatalogImportTests.Extract(payload!);
            replacementStarted = true;
            return entries;
        }, new Progress<int>()));
        var cause = Assert.IsAssignableFrom<Exception>(error).GetBaseException();
        Assert.False(replacementStarted);
        if (IsReaderError(cause, "AscdDuplicatePathException"))
        {
            Assert.False(string.IsNullOrWhiteSpace(cause.Message));
            return;
        }

        var failure = Assert.IsType<DuplicateHistoricalAscdPathException>(cause);
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        try
        {
            var cultureName = metadataLast ? "lt" : "en";
            localization.SetCulture(CultureInfo.GetCultureInfo(cultureName));
            var request = MainWindow.BuildCatalogOpenErrorMessage(input, failure);
            var expected = cultureName == "lt"
                ? $"Istorinio ASCD keliai nurodo tą patį įrašą: „{failure.EntryPath}“."
                : $"Historical ASCD paths refer to the same entry: ‘{failure.EntryPath}’.";
            Assert.Equal([input, expected], request.Details);
        }
        finally
        {
            localization.SetCulture(previousCulture);
        }
    }

    [Fact]
    public async Task StructuredAndPathRecordsCannotOverwriteTheSameExplicitId()
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("duplicate-id.ascd");
        await WriteCatalogAsync(input,
            """{"id":"used","name":"Structured","properties":{"value":true}}""",
            """{"id":"used","fullPath":"Branch/report.txt","size":24}""");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var error = await Record.ExceptionAsync(() => new CatalogLoadService(formats).LoadAsync(input,
            (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>()));
        Assert.IsType<DuplicateCatalogEntryIdException>(Assert.IsAssignableFrom<Exception>(error).GetBaseException());
    }

    [Fact]
    public async Task OrdinaryAscdWriterDoesNotOverwriteCustomStatusName()
    {
        using var workspace = new TestWorkspace();
        var output = workspace.GetPath("ordinary.ascd");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var record = new CatalogRecord("ordinary", "Ordinary row", CatalogRecordKind.File)
        {
            Status = "wrapper",
            Properties = new Dictionary<string, object?> { ["StatusName"] = "custom" }
        };
        await formats.WriteCatalogFileAsync("legacy-ascd", output, new[] { record }.ToAsyncEnumerable());
        var documents = await new CatalogLoadService(formats).LoadAsync(output,
            (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>());
        Assert.Equal("custom", Assert.Single(documents).Properties["StatusName"]);
    }

    [Theory]
    [InlineData("""{"same":1,"same":2}""")]
    [InlineData("""{"nested":{"same":1,"same":2}}""")]
    [InlineData("""{"":42}""")]
    [InlineData("""{"nested":{"":42}}""")]
    public async Task WriterReportsInvalidPropertyObjectsAndPreservesTheirText(string properties)
    {
        using var workspace = new TestWorkspace();
        using var source = JsonDocument.Parse(properties);
        var target = workspace.GetPath("direct.ascd");
        var record = new CatalogRecord("direct", "Direct input", CatalogRecordKind.File)
        {
            Properties = new Dictionary<string, object?> { ["value"] = source.RootElement }
        };
        IFileWriter writer = LegacyAscdReaderFixture.CreateReader();
        var records = new[] { record };
        var warning = Assert.Single(await writer.AssessDataLossAsync(target, records.ToAsyncEnumerable()),
            item => item.AffectedCount > 0);
        Assert.Equal(FileFormatDataLossFields.PropertyKeyPrefix + "value", warning.Name);

        await writer.WriteAsync(target, records.ToAsyncEnumerable());
        var restored = Assert.Single(await ((IFileReader)writer).ReadAsync(target).Records.ToArrayAsync());
        Assert.Equal(properties, restored.Properties["value"]);
    }

    [Fact]
    public async Task DirectJsonWriterKeepsHistoricalObjectsAndCaseSensitiveNestedKeys()
    {
        using var workspace = new TestWorkspace();
        var target = workspace.GetPath("direct.ascd");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var record = new CatalogRecord("direct", "Direct input", CatalogRecordKind.File)
        {
            Properties = new Dictionary<string, object?>
            {
                ["nested"] = new Dictionary<string, object?> { ["I"] = 1L, ["i"] = 2L },
                ["empty"] = null
            }
        };
        await formats.WriteCatalogFileAsync("legacy-ascd", target, new[] { record }.ToAsyncEnumerable());
        var documents = await new CatalogLoadService(formats).LoadAsync(target,
            (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>());
        var properties = Assert.Single(documents).Properties;
        var nested = Assert.IsType<Dictionary<string, object?>>(properties["nested"]);
        Assert.Equal(1L, Assert.IsType<long>(nested["I"]));
        Assert.Equal(2L, Assert.IsType<long>(nested["i"]));
        Assert.True(properties.ContainsKey("empty"));
        Assert.Null(properties["empty"]);
    }

    [Fact]
    public async Task CatalogRewriteConvertsLegacyXmlPropertiesToJson()
    {
        using var workspace = new TestWorkspace();
        var source = workspace.GetPath("legacy.ascd");
        var target = workspace.GetPath("direct.ascd");
        await WriteCatalogAsync(source,
            """{"id":"direct","name":"Direct input","properties":"<properties><property name=\"old\" value=\"&lt;text&gt;\" /></properties>"}""");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var input = await CatalogFileImport.ReadAsync(formats.ReadCatalog(source, "legacy-ascd"),
            System.Threading.CancellationToken.None);
        await RewriteAsync(formats, target, input);
        var result = await CatalogFileImport.ReadAsync(formats.ReadCatalog(target, "legacy-ascd"),
            System.Threading.CancellationToken.None);
        Assert.Equal("<text>", Assert.Single(result.Records).Properties["old"]?.ToString());
    }

    private static Task RewriteAsync(FileFormatManager formats, string path, CatalogFileImport payload) =>
        formats.WriteCatalogFileAsync("legacy-ascd", path, payload.Records.ToAsyncEnumerable(),
            payload.Sections.ToDictionary(section => section.Key, section => (object?)section.Value));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedFullPathAnchorsOwnMixedPathDescendantsAndPruneUnusedScaffolding(bool rewrite)
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("anchors.ascd");
        await WriteCatalogAsync(input,
            """{"id":"branch","name":"Real folder","kind":"Folder","fullPath":"Scaffold/Branch","properties":{"Tag":"named folder"}}""",
            """{"id":"archive","name":"Real.zip","kind":"File","fullPath":"Scaffold/Archive.zip","properties":{"Tag":"named file"}}""",
            """{"id":"inside-folder","fullPath":"Scaffold/Branch/folder-asset.txt","properties":{"value":true}}""",
            """{"id":"inside-archive","fullPath":"Scaffold/Archive.zip/archive-asset.txt","properties":{"value":true}}""",
            """{"id":"independent","fullPath":"Needed/standalone.txt","size":12}""",
            """{"id":"unrelated","name":"Structured without path"}""");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        if (rewrite)
        {
            var original = await CatalogFileImport.ReadAsync(formats.ReadCatalog(input, "legacy-ascd"),
                System.Threading.CancellationToken.None);
            input = workspace.GetPath("rewritten-anchors.ascd");
            await RewriteAsync(formats, input, original);
        }

        var rows = await new CatalogLoadService(formats).LoadAsync(input,
            (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>());
        var folder = Assert.Single(rows, row => row.Id == "branch");
        Assert.Equal("Real folder", folder.Name);
        Assert.Equal(SkyCD.Documents.Enum.CatalogDocumentType.Folder, folder.Type);
        Assert.Equal("named folder", folder.Properties["Tag"]);
        var archive = Assert.Single(rows, row => row.Id == "archive");
        Assert.Equal("Real.zip", archive.Name);
        Assert.Equal(SkyCD.Documents.Enum.CatalogDocumentType.File, archive.Type);
        Assert.Equal("named file", archive.Properties["Tag"]);
        Assert.Equal(1L, archive.ChildrenCount);
        Assert.Equal("branch", Assert.Single(rows, row => row.Id == "inside-folder").ParentId);
        Assert.Equal("archive", Assert.Single(rows, row => row.Id == "inside-archive").ParentId);
        Assert.DoesNotContain(rows, row => row.Name is "Scaffold" or "Branch" or "Archive.zip");
        var needed = Assert.Single(rows, row => row.Name == "Needed");
        Assert.Equal(needed.Id, Assert.Single(rows, row => row.Id == "independent").ParentId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MixedHistoricalNamedAnchorsRejectCompetingTerminalOrId(bool useSameId)
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("anchor-conflict.ascd");
        await WriteCatalogAsync(input,
            """{"id":"anchor","name":"Real folder","kind":"Folder","fullPath":"Branch","properties":{"tag":"named"}}""",
            """{"id":"named","name":"Unrelated structured row"}""",
            useSameId
                ? """{"id":"anchor","fullPath":"Other/report.txt","properties":{"tag":"path"}}"""
                : """{"id":"path","fullPath":" branch ","properties":{"tag":"path"}}""");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var error = await Record.ExceptionAsync(() => new CatalogLoadService(formats).LoadAsync(input,
            (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>()));
        var underlying = Assert.IsAssignableFrom<Exception>(error).GetBaseException();
        if (useSameId)
        {
            Assert.IsType<DuplicateCatalogEntryIdException>(underlying);
        }
        else
        {
            Assert.True(underlying is DuplicateHistoricalAscdPathException ||
                IsReaderError(underlying, "AscdDuplicatePathException"));
        }
    }

    [Fact]
    public async Task UnusedNamedFullPathsDoNotConflictWithEachOtherOrCreateScaffolding()
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("unused-anchors.ascd");
        await WriteCatalogAsync(input,
            """{"id":"first","name":"First","fullPath":"Unused/Parent","properties":{"tag":"first"}}""",
            """{"id":"second","name":"Second","fullPath":" unused /parent ","properties":{"tag":"second"}}""",
            """{"id":"root-path","name":"Structured slash path","fullPath":"/","properties":{"tag":"root"}}""",
            """{"id":"unrelated","name":"Structured without path"}""",
            """{"id":"file","fullPath":"Needed/asset.txt","properties":{"tag":"file"}}""");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var rows = await new CatalogLoadService(formats).LoadAsync(input,
            (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>());
        Assert.Equal("first", Assert.Single(rows, row => row.Id == "first").Properties["tag"]);
        Assert.Equal("second", Assert.Single(rows, row => row.Id == "second").Properties["tag"]);
        Assert.Equal("root", Assert.Single(rows, row => row.Id == "root-path").Properties["tag"]);
        Assert.DoesNotContain(rows, row => row.Name.Equals("Unused", StringComparison.OrdinalIgnoreCase));
        var needed = Assert.Single(rows, row => row.Name == "Needed");
        Assert.Equal(needed.Id, Assert.Single(rows, row => row.Id == "file").ParentId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MixedPathTerminalsRetainExplicitParentsAndPruneUnusedScaffolding(bool rewrite)
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("explicit-parent.ascd");
        await WriteCatalogAsync(input,
            """{"id":"archive","name":"Real archive.zip","kind":"File","properties":{"label":"owner"}}""",
            """{"id":"child","parentId":"archive","fullPath":"Virtual/child.txt","properties":{"label":"child"}}""",
            """{"parentId":"archive","fullPath":"Elsewhere/second.txt","size":12}""");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        if (rewrite)
        {
            var original = await CatalogFileImport.ReadAsync(formats.ReadCatalog(input, "legacy-ascd"),
                System.Threading.CancellationToken.None);
            input = workspace.GetPath("rewritten-parents.ascd");
            await RewriteAsync(formats, input, original);
        }

        var rows = await new CatalogLoadService(formats).LoadAsync(input,
            (payload, _) => CatalogImportTests.Extract(payload!), new Progress<int>());
        var archive = Assert.Single(rows, row => row.Id == "archive");
        Assert.Equal(2L, archive.ChildrenCount);
        var child = Assert.Single(rows, row => row.Id == "child");
        Assert.Equal(archive.Id, child.ParentId);
        Assert.Equal("child", child.Properties["label"]);
        Assert.Equal(archive.Id, Assert.Single(rows, row => row.Name == "second.txt").ParentId);
        Assert.DoesNotContain(rows, row => row.Name is "Virtual" or "Elsewhere" or "Library");
    }

    [Theory]
    [InlineData("missing", "parent entry is missing")]
    [InlineData("self", "parent links form a cycle")]
    [InlineData("cycle", "parent links form a cycle")]
    [InlineData("path-conflict", "full path identifies a different recorded parent")]
    [InlineData("non-container", "parent is a network resource")]
    public async Task MixedPathTerminalRejectsInvalidExplicitParentsBeforeReplacement(string scenario, string detail)
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("invalid-parent.ascd");
        string[] records = scenario switch
        {
            "missing" => [
                """{"id":"unrelated","name":"Unrelated","properties":{"typed":true}}""",
                """{"id":"leaf","parentId":"absent","fullPath":"child.txt"}"""
            ],
            "self" => [
                """{"id":"unrelated","name":"Unrelated","properties":{"typed":true}}""",
                """{"id":"leaf","parentId":"leaf","fullPath":"child.txt"}"""
            ],
            "cycle" => [
                """{"id":"parent","parentId":"leaf","name":"Archive.zip","properties":{"typed":true}}""",
                """{"id":"leaf","parentId":"parent","fullPath":"child.txt"}"""
            ],
            "path-conflict" => [
                """{"id":"parent","name":"Archive.zip","properties":{"typed":true}}""",
                """{"id":"actual","kind":"Folder","fullPath":"Actual"}""",
                """{"id":"leaf","parentId":"parent","fullPath":"Actual/child.txt"}"""
            ],
            _ => [
                """{"id":"parent","type":"NetworkResource","name":"URL","properties":{"typed":true}}""",
                """{"id":"leaf","parentId":"parent","fullPath":"child.txt"}"""
            ]
        };
        await WriteCatalogAsync(input, records);
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var replacementStarted = false;
        var error = await Record.ExceptionAsync(() => new CatalogLoadService(formats).LoadAsync(input, (payload, _) =>
        {
            var entries = CatalogImportTests.Extract(payload!);
            replacementStarted = true;
            return entries;
        }, new Progress<int>()));
        var cause = Assert.IsAssignableFrom<Exception>(error).GetBaseException();
        Assert.False(replacementStarted);
        if (IsReaderError(cause, "AscdInvalidParentException"))
        {
            Assert.False(string.IsNullOrWhiteSpace(cause.Message));
            return;
        }

        var underlying = Assert.IsType<InvalidHistoricalAscdParentException>(cause);
        Assert.Contains(detail, underlying.Message);
        Assert.False(replacementStarted);
    }

    [Theory]
    [InlineData("cycle", "parent links form a cycle")]
    [InlineData("non-container", "parent is a network resource")]
    [InlineData("missing-ancestor", "parent entry is missing")]
    public async Task MixedHistoricalPathAnchorValidatesInferredParentChain(string scenario, string detail)
    {
        using var workspace = new TestWorkspace();
        var input = workspace.GetPath("invalid-anchor.ascd");
        var anchor = scenario switch
        {
            "cycle" => """{"id":"folder","name":"Folder","parentId":"leaf","kind":"Folder","fullPath":"Folder","properties":{"e":true}}""",
            "non-container" => """{"id":"folder","name":"URL","type":"NetworkResource","fullPath":"Folder","properties":{"e":true}}""",
            _ => """{"id":"folder","name":"Folder","parentId":"missing","kind":"Folder","fullPath":"Folder","properties":{"e":true}}"""
        };
        await WriteCatalogAsync(input, anchor,
            """{"id":"leaf","fullPath":"Folder/child.txt"}""",
            """{"id":"outside","name":"Unrelated structured row"}""");
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var replacementStarted = false;
        var error = await Record.ExceptionAsync(() => new CatalogLoadService(formats).LoadAsync(input, (payload, _) =>
        {
            var entries = CatalogImportTests.Extract(payload!);
            replacementStarted = true;
            return entries;
        }, new Progress<int>()));
        var cause = Assert.IsAssignableFrom<Exception>(error).GetBaseException();
        Assert.False(replacementStarted);
        if (IsReaderError(cause, "AscdInvalidParentException"))
        {
            Assert.False(string.IsNullOrWhiteSpace(cause.Message));
            return;
        }

        var underlying = Assert.IsType<InvalidHistoricalAscdParentException>(cause);
        Assert.Contains(detail, underlying.Message);
        Assert.False(replacementStarted);

        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo("en"));
            var english = MainWindow.BuildCatalogOpenErrorMessage(input, underlying);
            var expected = $"Historical ASCD entry ‘{underlying.EntryId}’ cannot use parent ‘{underlying.ParentId}’: {underlying.Reason}.";
            Assert.Equal([input, expected], english.Details);

            localization.SetCulture(CultureInfo.GetCultureInfo("lt"));
            var lithuanianReason = underlying.Reason switch
            {
                InvalidHistoricalAscdParentException.Missing => "pirminis įrašas nerastas",
                InvalidHistoricalAscdParentException.NotContainer => "pirminis įrašas yra tinklo išteklius ir negali turėti antrinių įrašų",
                InvalidHistoricalAscdParentException.PathConflict => "visas kelias nurodo kitą pirminį įrašą",
                InvalidHistoricalAscdParentException.Cycle => "pirminių įrašų nuorodos sudaro ciklą",
                _ => throw new InvalidOperationException(underlying.Reason)
            };
            var lithuanian = MainWindow.BuildCatalogOpenErrorMessage(input, underlying);
            Assert.Equal([input,
                $"Istorinio ASCD įrašui „{underlying.EntryId}“ negalima priskirti pirminio įrašo „{underlying.ParentId}“: {lithuanianReason}."],
                lithuanian.Details);
        }
        finally
        {
            localization.SetCulture(previousCulture);
        }
    }

    private static bool IsReaderError(Exception error, string name) =>
        error.GetType().FullName == $"SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions.{name}";

    private static void AssertProperties(IReadOnlyList<CatalogDocument> entries)
    {
        Assert.Equal(2, entries.Count);
        var typed = Assert.Single(entries, entry => entry.Id == "typed").Properties;
        Assert.Equal(9_007_199_254_740_993L, Assert.IsType<long>(typed["Year"]));
        var details = Assert.IsType<Dictionary<string, object?>>(typed["Details"]);
        Assert.Equal(1L, Assert.IsType<long>(details["I"]));
        Assert.Equal(2L, Assert.IsType<long>(details["i"]));
        Assert.Equal(new object?[] { true, null }, Assert.IsType<List<object?>>(details["tags"]));
        Assert.Equal("{\"looks\":true}", Assert.IsType<string>(typed["Note"]));
        Assert.Null(typed["Null"]);
        Assert.Equal("stored", typed["StatusName"]);
        Assert.Equal("2026", Assert.IsType<string>(Assert.Single(entries, entry => entry.Id == "xml").Properties["Year"]));
    }

    private static async Task WriteCatalogAsync(string path, params string[] records)
    {
        await using var stream = File.Create(path);
        await using var compressed = new DeflateStream(stream, CompressionLevel.Optimal);
        await using var writer = new StreamWriter(compressed);
        await writer.WriteLineAsync("# format: skycd-nf 1.0");
        foreach (var record in records)
        {
            await writer.WriteLineAsync(record);
        }
    }
}
