using SkyCD.SDK.Services;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Export;
using SkyCD.SDK.Properties;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Models;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Parsing;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.FileFormats;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD;

public sealed partial class NativeAscdPlugin
{
    private const string SourceTypeKey = "skycd.live_source_type";

    public FileReadResult ReadAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal);
        return new FileReadResult(ReadRecordsAsync(sourcePath, metadata, cancellationToken), metadata.AsReadOnly());
    }

    private async IAsyncEnumerable<CatalogRecord> ReadRecordsAsync(string sourcePath,
        IDictionary<string, object?> metadata, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var source = File.OpenRead(sourcePath);
        var records = new List<CatalogRecord>();
        var streamedCount = 0;
        var hasPathOnlyRecords = false;
        await foreach (var (fields, isMetadata) in ReadRowsAsync(source, cancellationToken))
        {
            if (!isMetadata)
            {
                var record = ToRecord(fields);
                records.Add(record);
                if (!hasPathOnlyRecords && record.Name.Length > 0)
                {
                    streamedCount++;
                    yield return record;
                }
                else
                {
                    hasPathOnlyRecords = true;
                }
                continue;
            }

            foreach (var (name, value) in fields)
            {
                cancellationToken.ThrowIfCancellationRequested();
                metadata[name] = value;
            }
        }

        if (!hasPathOnlyRecords)
        {
            yield break;
        }

        foreach (var record in AscdPathTreeBuilder.Build(records, localization).Skip(streamedCount))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return record;
        }
    }

    public async Task<IReadOnlyList<FileFormatDataLossItem>> AssessDataLossAsync(string fileName,
        ICatalogReadRepository catalog, CancellationToken cancellationToken = default)
    {
        var records = catalog.ReadDocumentsAsync(cancellationToken);
        var olderReaders = new OlderReaderPropertyNameAssessment();
        var losses = new Dictionary<string, (int Count, List<string> Examples)>(StringComparer.OrdinalIgnoreCase);
        await foreach (var record in records.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            olderReaders.Add(record);
            foreach (var (name, value) in record.Properties)
            {
                if (CanPreserveProperty(name, value))
                {
                    continue;
                }

                if (!losses.TryGetValue(name, out var loss))
                {
                    loss = (0, []);
                }

                if (loss.Examples.Count < 3)
                {
                    loss.Examples.Add(record.Name);
                }

                losses[name] = (loss.Count + 1, loss.Examples);
            }
        }

        return
        [
            .. losses.Select(loss => new FileFormatDataLossItem(FileFormatDataLossCategories.Entries,
                FileFormatDataLossFields.PropertyKeyPrefix + loss.Key, loss.Value.Count,
                string.Join(", ", loss.Value.Examples))),
            .. olderReaders.GetLosses(),
            new("tags", "tagDefinitions", 0),
            new("locations", "locationDefinitions", 0),
            new(FileFormatDataLossCategories.Statuses, "statusDefinitions", 0)
        ];
    }

    private static async IAsyncEnumerable<CatalogRecord> PrepareRecordsForWriteAsync(
        IAsyncEnumerable<CatalogRecord> records, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var record in records.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var properties = record.Properties
                .Where(property => LegacyAscdPropertyValueCodec.IsJsonPropertyName(property.Key))
                .ToDictionary(property => property.Key,
                    property => PreparePropertyValue(property.Key, property.Value), StringComparer.Ordinal);
            yield return record with { Properties = new SkyCD.SDK.Properties.PropertiesCollection(properties) };
        }
    }

    public async Task<long> WriteAsync(string destinationPath, ICatalogReadRepository catalog,
        IReadOnlyDictionary<string, object?>? metadata = null, CancellationToken cancellationToken = default)
    {
        var records = catalog.ReadDocumentsAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var wireMetadata = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in metadata?.AsEnumerable() ?? [])
        {
            if (string.IsNullOrWhiteSpace(name) || name == "nodes" ||
                value is JsonElement { ValueKind: JsonValueKind.Undefined } ||
                !wireMetadata.TryAdd(name, value))
            {
                throw AsInvalidData(new AscdInvalidExportMetadataException(localization));
            }
        }

        await using var destination = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, bufferSize: 4096, useAsync: true);
        var output = PrepareRecordsForWriteAsync(records, cancellationToken);
        await WriteRowsAsync(destination, wireMetadata, EncodeRowsAsync(output, cancellationToken), cancellationToken);
        await destination.FlushAsync(cancellationToken);
        return destination.Length;
    }

    private CatalogRecord ToRecord(Dictionary<string, object?> row)
    {
        var properties = ReadRecordProperties(row.GetValueOrDefault("properties") ?? row.GetValueOrDefault("propertiesXml"));
        var status = GetString(row, "status", GetString(row, "statusName"));
        var icon = GetString(row, "icon");
        if (!string.IsNullOrWhiteSpace(icon))
        {
            properties.TryAdd(KnownPropertyKeys.Icon, icon);
        }

        var name = row.GetValueOrDefault("name")?.ToString() ?? string.Empty;
        var fullPath = GetString(row, "fullPath");
        var isPathOnly = name.Length == 0 && fullPath.Length > 0;
        var type = isPathOnly
            ? GetString(row, "kind", GetString(row, "type"))
            : GetString(row, "type", GetString(row, "kind"));
        var kind = type.ToLowerInvariant() switch
        {
            "file" => CatalogRecordKind.File,
            "folder" => CatalogRecordKind.Folder,
            "media" => CatalogRecordKind.Media,
            "networkfolder" => CatalogRecordKind.NetworkFolder,
            "networkresource" => CatalogRecordKind.NetworkResource,
            _ => isPathOnly ? CatalogRecordKind.File : CatalogRecordKind.Media
        };

        var state = GetString(row, "contentsState");
        if (state.Length == 0)
        {
            state = properties.FirstOrDefault(property => KeyComparer.Equals(property.Key, "ContentsState"))
                .Value?.ToString() ?? string.Empty;
        }

        var parent = GetString(row, "parentId");
        var id = GetString(row, "id", GetString(row, "nodeId"));
        return new CatalogRecord(id, name, kind)
        {
            ParentId = parent is "" or "-1" ? null : parent,
            Path = fullPath.Length == 0 ? null : fullPath,
            Size = GetLong(row, "size", "sizeBytes"),
            ChildrenCount = GetLong(row, "childrenCount"),
            ContentsState = Enum.TryParse<CatalogRecordContentsState>(state, ignoreCase: true, out var contentsState)
                ? contentsState : CatalogRecordContentsState.Known,
            Status = status.Length == 0 ? null : status,
            SourceType = properties.GetValueOrDefault(SourceTypeKey) as string,
            Properties = new SkyCD.SDK.Properties.PropertiesCollection(properties)
        };
    }

    private Dictionary<string, object?> ReadRecordProperties(object? value)
    {
        try
        {
            var properties = value as IReadOnlyDictionary<string, JsonElement> ?? AscdJsonProperties.FromPayload(value);
            return properties.ToDictionary(property => property.Key,
                property => ReadRecordProperty(property.Key, property.Value), StringComparer.Ordinal);
        }
        catch (XmlException)
        {
            // Historical ASCD rows may carry opaque optional property XML.
            return new Dictionary<string, object?>(StringComparer.Ordinal);
        }
        catch (UnsupportedHistoricalAscdPropertyException exception)
        {
            throw new InvalidDataException(FormatUnsupportedProperty(exception), exception);
        }
    }

    private static object? ReadRecordProperty(string key, JsonElement value)
    {
        if (key == KnownPropertyKeys.ItemLocation)
        {
            if (value.ValueKind != JsonValueKind.Object)
                return null;

            try
            {
                return value.Deserialize<ItemLocation>(JsonSerializerOptions.Web);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return value.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => value.GetString(),
            _ => value
        };
    }

    private static async IAsyncEnumerable<string> EncodeRowsAsync(IAsyncEnumerable<CatalogRecord> records,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var record in records.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var properties = record.Properties.ToDictionary(StringComparer.Ordinal);
            if (record.SourceType is not null)
            {
                properties[SourceTypeKey] = record.SourceType;
            }

            var entry = new LegacyAscdEntry
            {
                Id = record.Id,
                Name = record.Name,
                FullPath = record.Path,
                Kind = record.Path is null ? null : record.Kind.ToString(),
                ParentId = record.ParentId ?? "-1",
                Type = DenormalizeLegacyType(record.Kind.ToString()),
                SizeBytes = record.Size,
                ChildrenCount = record.ChildrenCount,
                ContentsState = record.ContentsState.ToString(),
                Status = record.Status ?? record.UnresolvedStatusName,
                ApplicationId = Guid.Empty.ToString()
            };
            yield return BuildDocumentRecordLine(entry, AscdJsonProperties.FromPayload(properties));
        }
    }

    private static bool CanPreserveProperty(string name, object? value) =>
        (name == KnownPropertyKeys.ItemLocation && value is ItemLocation) ||
        LegacyAscdPropertyValueCodec.CanPreserveJson(name, value);

    private static object? PreparePropertyValue(string name, object? value)
    {
        if (CanPreserveProperty(name, value) || value is JsonElement element && AscdJsonProperties.IsRepresentable(element))
        {
            return value;
        }

        if (value is JsonElement { ValueKind: not JsonValueKind.Undefined } json)
        {
            return json.GetRawText();
        }

        return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
    }
}
