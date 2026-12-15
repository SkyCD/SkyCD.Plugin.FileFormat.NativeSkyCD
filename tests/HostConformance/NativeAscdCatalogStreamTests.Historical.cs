using KnownPropertyKeys = SkyCD.SDK.Properties.KnownPropertyKeys;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using SkyCD.Database.CouchbaseLite;
using SkyCD.Documents;
using SkyCD.Documents.Collections;
using SkyCD.Documents.Enum;
using SkyCD.Documents.Repository;
using SkyCD.Plugin.Runtime.Exceptions;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.Plugin.Runtime.Security;
using SkyCD.Presentation.Catalog;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.TestFixtures;
using SkyCD.TestSupport;
using Xunit;

namespace SkyCD.App.Tests;

public sealed partial class NativeAscdCatalogStreamTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HostLoad_KeepsHistoricalPathFoldersAndImplicitFiles(bool mixedWithStructuredRecord)
    {
        using var workspace = new TestWorkspace();
        using var database = new DatabaseManager();
        using var connection = database.Connect("default", workspace.GetPath("profile"));
        var repositories = new RepositoryManager(database);
        var formats = new FileFormatManager([LegacyAscdReaderFixture.CreateReader()]);
        var path = workspace.GetPath("historical.ascd");
        const string text = """
            # format: skycd-nf 2.0
            {"id":"reports","fullPath":"Reports","kind":"Folder","properties":{"Note":"folder note"}}
            {"id":"file","fullPath":"Reports/Data.bin","size":12,"properties":{}}
            """;
        const string structuredRoot = """

            {"id":"library","name":"Named library","kind":"Folder","properties":{}}
            """;
        await WriteCompressedAsync(path, mixedWithStructuredRecord ? text + structuredRoot : text);

        var entries = await LoadAsync(formats, path, repositories);

        var reports = Assert.Single(entries, entry => entry.Name == "Reports");
        Assert.Equal(CatalogDocumentType.Folder, reports.Type);
        Assert.Equal("folder note", reports.Properties["Note"]);
        var file = Assert.Single(entries, entry => entry.Name == "Data.bin");
        Assert.Equal(CatalogDocumentType.File, file.Type);
        Assert.Equal(reports.Id, file.ParentId);
        Assert.Equal(12L, file.Size);
    }
}
