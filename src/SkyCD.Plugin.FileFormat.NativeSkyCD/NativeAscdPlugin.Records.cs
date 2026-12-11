using SkyCD.SDK.Properties;
using System;
using System.Collections.Generic;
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
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var hasStructuredEntries = false;
        var hasPathRows = false;
        var hasRoot = false;
        try
        {
            await using var scan = File.OpenRead(sourcePath);
            await foreach (var (fields, isMetadata) in ReadRowsAsync(scan, cancellationToken))
            {
                if (isMetadata)
                {
                    continue;
                }

                var id = GetString(fields, "id", GetString(fields, "nodeId"));
                var name = fields.GetValueOrDefault("name")?.ToString() ?? string.Empty;
                var path = GetString(fields, "fullPath");
                var parent = GetString(fields, "parentId");
                var type = name.Length == 0 && path.Length > 0
                    ? GetString(fields, "kind", GetString(fields, "type"))
                    : GetString(fields, "type", GetString(fields, "kind"));
                if (id.Length > 0)
                {
                    ids.Add(id);
                }

                hasStructuredEntries |= name.Length > 0;
                hasPathRows |= path.Length > 0;
                hasRoot |= id == "library" && parent is "" or "-1" &&
                    type.Equals("folder", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (InvalidDataException)
        {
            // Preserve deferred parse errors during the actual enumeration below.
        }

        var normalizeStructuredRoots = hasStructuredEntries && !hasPathRows;
        string? remappedId = null;
        if (normalizeStructuredRoots && !hasRoot && ids.Contains("library"))
        {
            do
            {
                remappedId = $"import-{Guid.NewGuid():N}";
            } while (ids.Contains(remappedId));
        }

        await using var source = File.OpenRead(sourcePath);
        await foreach (var (fields, isMetadata) in ReadRowsAsync(source, cancellationToken))
        {
            if (!isMetadata)
            {
                var record = ToRecord(fields);
                if (normalizeStructuredRoots && (record.Id != "library" || !hasRoot))
                {
                    var id = record.Id == "library" && remappedId is not null ? remappedId : record.Id;
                    var parent = record.ParentId is null && record.Name.Length > 0 ? "library" :
                        record.ParentId == "library" && remappedId is not null ? remappedId : record.ParentId;
                    record = record with { Id = id, ParentId = parent };
                }

                yield return record;
                continue;
            }

            foreach (var (name, value) in fields)
            {
                cancellationToken.ThrowIfCancellationRequested();
                metadata[name] = value;
            }
        }

        if (normalizeStructuredRoots && !hasRoot)
        {
            yield return new CatalogRecord("library", "Library", CatalogRecordKind.Folder);
        }
    }

    public async Task<long> WriteAsync(string destinationPath, IAsyncEnumerable<CatalogRecord> records,
        IReadOnlyDictionary<string, object?>? metadata = null, CancellationToken cancellationToken = default)
    {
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
        await WriteRowsAsync(destination, wireMetadata, EncodeRowsAsync(records, cancellationToken), cancellationToken);
        await destination.FlushAsync(cancellationToken);
        return destination.Length;
    }

    private static CatalogRecord ToRecord(Dictionary<string, object?> row)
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
            Properties = properties
        };
    }

    private static Dictionary<string, object?> ReadRecordProperties(object? value)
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
            throw new InvalidDataException(exception.Message, exception);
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
}
