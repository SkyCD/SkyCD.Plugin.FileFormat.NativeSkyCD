using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Collections;
using SkyCD.SDK.Models;
using SkyCD.SDK.Properties;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Tests;

internal sealed class TestCatalog : ICatalog, ICatalogItemsCollection
{
    private readonly List<CatalogItem> items;

    public TestCatalog(IEnumerable<CatalogItem>? records = null, PropertiesCollection? properties = null)
    {
        items = records is null ? [] : [.. records];
        Properties = properties ?? new PropertiesCollection();
    }

    public string Id => string.Empty;

    public PropertiesCollection Properties { get; }

    public ICatalogItemsCollection Items => this;

    public Type ElementType => items.AsQueryable().ElementType;

    public Expression Expression => items.AsQueryable().Expression;

    public IQueryProvider Provider => items.AsQueryable().Provider;

    public IEnumerator<CatalogItem> GetEnumerator() => items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public CatalogItem? FindById(string id) =>
        items.SingleOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));

    public Task ReplaceAsync(IAsyncEnumerable<CatalogItem> documents,
        CancellationToken cancellationToken = default) => ReplaceCoreAsync(documents, cancellationToken);

    private async Task ReplaceCoreAsync(IAsyncEnumerable<CatalogItem> documents,
        CancellationToken cancellationToken)
    {
        var replacement = new List<CatalogItem>();
        await foreach (var item in documents.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            replacement.Add(item);
        }

        items.Clear();
        items.AddRange(replacement);
    }

    public Task UpsertAsync(ICatalogMediaToken token, CatalogItem record,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task DeleteAsync(ICatalogMediaToken token, string sourceRecordId,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task SaveAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
    }
}
