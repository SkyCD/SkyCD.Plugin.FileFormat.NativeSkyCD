using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.SDK.Localization;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Models;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Parsing;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD;

public sealed class NativeAscdPlugin(ITranslationProvider localization) :
    IFileFormatPluginCapability, IDataLossAwareFileFormatCapability
{
    private const string StatusNameKey = "skycd.status_name";
    private const string MetadataPrefix = "# skycd.metadata ";
    private static readonly JsonSerializerOptions MetadataJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private const string FormatHeaderPrefix = "# format: skycd-nf";
    private static readonly StringComparer KeyComparer = StringComparer.OrdinalIgnoreCase;

    public FileFormatDescriptor SupportedFormat =>
        new(
            FormatId: "legacy-ascd",
            DisplayName: "SkyCD Advanced Format",
            Extensions: [".ascd"],
            MimeTypes: ["application/vnd.skycd.ascd"],
            CanRead: true,
            CanWrite: true);

    public int ExactPropertyNamesVersion => 1;

    public bool PreservesCatalogScope => false;

    public FileFormatDataLossAssessment AssessDataLoss(FileFormatDataLossRequest request) =>
        new(FileFormatDataLossAssessmentBuilder.AssessEntries(request,
            FileFormatEntryFieldSupport.Id | FileFormatEntryFieldSupport.ParentId |
            FileFormatEntryFieldSupport.Kind | FileFormatEntryFieldSupport.Size |
            FileFormatEntryFieldSupport.Properties | FileFormatEntryFieldSupport.Status));

    private string FormatLineError(int lineNumber, string detail) =>
        localization.Format("message.ascd_reader.line_error", lineNumber, detail);

    private string FormatHistoricalReadError(int lineNumber, Exception exception)
    {
        var detail = exception switch
        {
            DuplicateLegacyAscdPropertyException duplicate => localization.Format("message.ascd_reader.duplicate_property", duplicate.PropertyName),
            UnsupportedHistoricalAscdPropertyException unsupported => localization.Format("message.ascd_reader.unsupported_property", unsupported.PropertyName),
            _ => localization.Get("message.ascd_reader.invalid_historical_properties")
        };
        return FormatLineError(lineNumber, detail);
    }

    public async Task<FileFormatReadResult> ReadAsync(FileFormatReadRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var compressed = new DeflateStream(request.Source, CompressionMode.Decompress, leaveOpen: true);
            using var reader = await AscdTextEncoding.CreateReaderAsync(compressed, cancellationToken);

            var lineNumber = 0;
            string? header = null;
            while ((header = await reader.ReadLineAsync(cancellationToken)) is not null)
            {
                lineNumber++;
                if (!string.IsNullOrWhiteSpace(header))
                {
                    break;
                }
            }

            if (header is null || GetRecordParser(header) is not { } parser)
            {
                return new FileFormatReadResult
                {
                    Success = false,
                    Error = localization.Get("message.ascd_reader.invalid_header")
                };
            }

            var documents = new List<Dictionary<string, object?>>();
            Dictionary<string, object?>? metadata = null;
            string? line;
            var processed = 0;
            while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lineNumber++;
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var trimmedLine = line.Trim();
                if (trimmedLine.StartsWith(MetadataPrefix, StringComparison.Ordinal))
                {
                    if (metadata is not null || !TryReadMetadata(trimmedLine[MetadataPrefix.Length..], out metadata))
                    {
                        return new FileFormatReadResult
                        {
                            Success = false,
                            Error = FormatLineError(lineNumber, localization.Get("message.ascd_reader.invalid_metadata"))
                        };
                    }

                    continue;
                }

                Dictionary<string, object?>? document;
                string? error;
                try
                {
                    (document, error) = parser.Read(trimmedLine);
                }
                catch (Exception exception) when (exception is DuplicateLegacyAscdPropertyException or
                    UnsupportedHistoricalAscdPropertyException or InvalidOperationException)
                {
                    return new FileFormatReadResult
                    {
                        Success = false,
                        Error = FormatHistoricalReadError(lineNumber, exception)
                    };
                }

                if (error is not null)
                {
                    return new FileFormatReadResult
                    {
                        Success = false,
                        Error = FormatLineError(lineNumber, error)
                    };
                }

                if (document is null)
                {
                    continue;
                }

                if (document.Remove(StatusNameKey, out var statusName))
                {
                    document["status"] = statusName;
                }

                documents.Add(document);
                processed++;
                request.Progress?.Report(Math.Min(99, processed % 100));
            }

            if (metadata is not null)
            {
                metadata.Add("nodes", documents);
            }

            request.Progress?.Report(100);
            return new FileFormatReadResult
            {
                Success = true,
                Payload = (object?)metadata ?? documents
            };
        }
        catch (DecoderFallbackException)
        {
            return new FileFormatReadResult
            {
                Success = false,
                Error = localization.Get("message.ascd_reader.invalid_encoding")
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new FileFormatReadResult
            {
                Success = false,
                Error = exception.Message
            };
        }
    }

    public async Task<FileFormatWriteResult> WriteAsync(FileFormatWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var (rows, metadata) = UnwrapPayload(request.Payload);
            var entries = ResolveEntries(rows);
            var properties = entries.Select(entry => AscdJsonProperties.FromPayload(entry.Properties)).ToArray();
            using var compressed = new DeflateStream(request.Target, CompressionMode.Compress, leaveOpen: true);
            using var writer = new StreamWriter(compressed, Encoding.UTF8, leaveOpen: true);

            var header = $"{FormatHeaderPrefix} {AscdV2RecordParser.Version}";
            await writer.WriteLineAsync(header.AsMemory(), cancellationToken);

            if (metadata.Count > 0)
            {
                // Older readers treat lines containing VALUES followed by '(' as historical rows.
                var json = JsonSerializer.Serialize(metadata, MetadataJsonOptions)
                    .Replace("(", """\u0028""", StringComparison.Ordinal);
                await writer.WriteLineAsync((MetadataPrefix + json).AsMemory(), cancellationToken);
            }

            for (var index = 0; index < entries.Count; index++)
            {
                var line = BuildDocumentRecordLine(entries[index], properties[index]);
                await writer.WriteLineAsync(line.AsMemory(), cancellationToken);

                request.Progress?.Report((int)((index + 1d) / Math.Max(1, entries.Count) * 100d));
            }

            await writer.FlushAsync(cancellationToken);
            request.Progress?.Report(100);
            return new FileFormatWriteResult { Success = true };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new FileFormatWriteResult
            {
                Success = false,
                Error = exception.Message
            };
        }
    }

    private static bool TryReadMetadata(string json, out Dictionary<string, object?> metadata)
    {
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
        metadata = fields;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.EnumerateObject().All(property =>
                    property.Name != "nodes" && fields.TryAdd(property.Name, property.Value.Clone()));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static (object? Rows, Dictionary<string, object?> Metadata) UnwrapPayload(object? payload)
    {
        if (payload is JsonElement { ValueKind: JsonValueKind.Object } json &&
            json.TryGetProperty("nodes", out var nodes))
        {
            return (nodes, json.EnumerateObject().Where(property => property.Name != "nodes")
                .ToDictionary(property => property.Name, property => (object?)property.Value, StringComparer.Ordinal));
        }

        if (payload is IReadOnlyDictionary<string, object?> fields && fields.TryGetValue("nodes", out var rows))
        {
            return (rows, fields.Where(field => field.Key != "nodes")
                .ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal));
        }

        return (payload, []);
    }

    private AscdRecordParser? GetRecordParser(string headerLine)
    {
        var trimmed = headerLine.Trim();
        if (trimmed.Equals(FormatHeaderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return new AscdV1RecordParser(localization);
        }

        if (trimmed.Length <= FormatHeaderPrefix.Length ||
            !trimmed.StartsWith(FormatHeaderPrefix, StringComparison.OrdinalIgnoreCase) ||
            !char.IsWhiteSpace(trimmed[FormatHeaderPrefix.Length]))
        {
            return null;
        }

        return trimmed[FormatHeaderPrefix.Length..].Trim() switch
        {
            AscdV1RecordParser.Version => new AscdV1RecordParser(localization),
            AscdV2RecordParser.Version => new AscdV2RecordParser(localization),
            _ => null
        };
    }

    private static string BuildDocumentRecordLine(LegacyAscdEntry entry,
        Dictionary<string, JsonElement> properties)
    {
        var document = entry.ToDocument();
        document["properties"] = properties;
        if (document.Remove("status", out var statusName) && statusName is string name && !string.IsNullOrWhiteSpace(name))
        {
            document[StatusNameKey] = name;
        }

        return JsonSerializer.Serialize(document);
    }

    private static List<LegacyAscdEntry> ResolveEntries(object? payload)
    {
        if (payload is LegacyAscdCatalog catalog)
        {
            return catalog.Entries;
        }

        if (payload is IEnumerable<Dictionary<string, object?>> rows)
        {
            return rows.Select(FromDocument).ToList();
        }

        if (payload is JsonElement { ValueKind: JsonValueKind.Array } arrayElement)
        {
            return arrayElement.EnumerateArray()
                .Where(static element => element.ValueKind == JsonValueKind.Object)
                .Select(FromJsonDocument)
                .ToList();
        }

        throw new InvalidOperationException("Payload must be document rows or LegacyAscdCatalog.");
    }

    private static LegacyAscdEntry FromDocument(Dictionary<string, object?> row)
    {
        var normalizedType = GetString(row, "type", defaultValue: GetString(row, "kind", defaultValue: "File"));

        var name = row.GetValueOrDefault("name")?.ToString() ?? string.Empty;
        var fullPath = row.GetValueOrDefault("fullPath")?.ToString();
        var defaultId = string.IsNullOrEmpty(name) && !string.IsNullOrWhiteSpace(fullPath)
            ? string.Empty : Guid.NewGuid().ToString();
        var properties = row.GetValueOrDefault("properties") ?? GetString(row, "propertiesXml");
        var preserveWrapper = !string.IsNullOrWhiteSpace(fullPath) ||
            properties is string xml && LegacyAscdPropertyValueCodec.IsHistoricalPropertiesMarkup(xml);
        return new LegacyAscdEntry
        {
            Id = GetString(row, "id", defaultValue: GetString(row, "nodeId", defaultValue: defaultId)),
            Name = name,
            FullPath = fullPath,
            Kind = preserveWrapper ? row.GetValueOrDefault("kind")?.ToString() : null,
            Status = GetString(row, "status", GetString(row, "statusName")),
            Icon = preserveWrapper ? row.GetValueOrDefault("icon")?.ToString() : null,
            ParentId = GetString(row, "parentId", defaultValue: "-1"),
            Type = GetString(row, "legacyType", defaultValue: DenormalizeLegacyType(normalizedType)),
            Properties = properties,
            SizeBytes = GetLong(row, "size", "sizeBytes"),
            ChildrenCount = GetLong(row, "childrenCount"),
            ContentsState = GetString(row, "contentsState"),
            ApplicationId = GetString(row, "applicationId", defaultValue: Guid.Empty.ToString())
        };
    }

    private static LegacyAscdEntry FromJsonDocument(JsonElement element)
    {
        var normalizedType = ReadJsonString(element, "type") ?? ReadJsonString(element, "kind") ?? "File";

        var name = ReadJsonString(element, "name") ?? string.Empty;
        var fullPath = ReadJsonString(element, "fullPath");
        var defaultId = string.IsNullOrEmpty(name) && !string.IsNullOrWhiteSpace(fullPath)
            ? string.Empty : Guid.NewGuid().ToString();
        var properties = (object?)ReadJsonProperties(element) ?? ReadJsonString(element, "propertiesXml");
        var preserveWrapper = !string.IsNullOrWhiteSpace(fullPath) ||
            properties is string xml && LegacyAscdPropertyValueCodec.IsHistoricalPropertiesMarkup(xml);
        return new LegacyAscdEntry
        {
            Id = ReadJsonString(element, "id") ?? defaultId,
            Name = name,
            FullPath = fullPath,
            Kind = preserveWrapper ? ReadJsonString(element, "kind") : null,
            Status = ReadJsonString(element, "status") ?? ReadJsonString(element, "statusName"),
            Icon = preserveWrapper ? ReadJsonString(element, "icon") : null,
            ParentId = ReadJsonString(element, "parentId") ?? "-1",
            Type = ReadJsonString(element, "legacyType") ?? DenormalizeLegacyType(normalizedType),
            Properties = properties,
            SizeBytes = ReadJsonLong(element, "size") ?? ReadJsonLong(element, "sizeBytes") ?? 0L,
            ChildrenCount = ReadJsonLong(element, "childrenCount") ?? 0L,
            ContentsState = ReadJsonString(element, "contentsState"),
            ApplicationId = ReadJsonString(element, "applicationId") ?? Guid.Empty.ToString()
        };
    }

    private static JsonElement? ReadJsonProperties(JsonElement element)
    {
        JsonElement? properties = null;
        foreach (var member in element.EnumerateObject())
        {
            if (!KeyComparer.Equals(member.Name, "properties"))
            {
                continue;
            }

            if (properties is not null)
            {
                throw new DuplicateLegacyAscdPropertyException("properties");
            }

            properties = member.Value;
        }

        return properties;
    }

    private static string GetString(Dictionary<string, object?> row, string key, string defaultValue = "")
    {
        if (row.TryGetValue(key, out var value) && value is not null)
        {
            var raw = value.ToString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                return raw;
            }
        }

        return defaultValue;
    }

    private static long GetLong(Dictionary<string, object?> row, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (!row.TryGetValue(key, out var value) || value is null)
            {
                continue;
            }

            if (value is long directLong)
            {
                return directLong;
            }

            if (long.TryParse(value.ToString(), out var parsed))
            {
                return parsed;
            }
        }

        return 0L;
    }

    private static string? ReadJsonString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) ? property.ToString() : null;
    }

    private static long? ReadJsonLong(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.Number when property.TryGetInt64(out var number) => number,
            _ when long.TryParse(property.ToString(), out var parsed) => parsed,
            _ => null
        };
    }

    private static string DenormalizeLegacyType(string normalizedType)
    {
        return normalizedType.Trim().ToLowerInvariant() switch
        {
            "folder" => "scdFolder",
            "media" => "scdMedia",
            "networkresource" => "scdNetworkResource",
            "networkfolder" => "scdNetworkRecource",
            _ => "scdFile"
        };
    }
}
