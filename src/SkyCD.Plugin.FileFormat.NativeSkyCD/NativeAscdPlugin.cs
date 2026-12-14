using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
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

public sealed partial class NativeAscdPlugin(ITranslationProvider localization) :
    IFileReader, IFileWriterPreparation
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
            CanWrite: true)
        { Priority = 1 };

    public int ExactPropertyNamesVersion => 1;

    public bool SupportsExactPropertyNames => true;

    public bool SupportsCatalogMetadata(string name) => name is "tagDefinitions" or "locationDefinitions";

    public bool HandlesCatalogScopeLoss(FileFormatDataLossItem item) =>
        item.Category == FileFormatDataLossCategories.Statuses && item.Name == "statusDefinitions";


    // The host catches InvalidDataException to translate import failures. Preserve the typed cause.
    private static InvalidDataException AsInvalidData(Exception cause) => new(cause.Message, cause);

    private string FormatLineError(int lineNumber, string detail) =>
        localization.Format("message.ascd_reader.line_error", lineNumber, detail);

    private string FormatHistoricalReadError(int lineNumber, Exception exception)
    {
        var detail = exception switch
        {
            DuplicateLegacyAscdPropertyException duplicate => localization.Format("message.ascd_reader.duplicate_property", duplicate.PropertyName),
            UnsupportedHistoricalAscdPropertyException unsupported => FormatUnsupportedProperty(unsupported),
            _ => localization.Get("message.ascd_reader.invalid_historical_properties")
        };
        return FormatLineError(lineNumber, detail);
    }

    private string FormatUnsupportedProperty(UnsupportedHistoricalAscdPropertyException exception) =>
        localization.Format("message.ascd_reader.unsupported_property", exception.PropertyName);

    private async IAsyncEnumerable<(Dictionary<string, object?> Fields, bool IsMetadata)> ReadRowsAsync(
        Stream source, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var compressed = new DeflateStream(source, CompressionMode.Decompress, leaveOpen: true);
        using var reader = await CreateTextReaderAsync(compressed, cancellationToken);

        var lineNumber = 0;
        string? header;
        do
        {
            header = await ReadLineAsync(reader, cancellationToken);
            lineNumber++;
        }
        while (header is not null && string.IsNullOrWhiteSpace(header));

        if (header is null || GetRecordParser(header) is not { } parser)
        {
            throw AsInvalidData(new AscdInvalidHeaderException(localization));
        }

        string? line;
        var hasMetadata = false;
        while ((line = await ReadLineAsync(reader, cancellationToken)) is not null)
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
                if (hasMetadata)
                {
                    throw AsInvalidData(new AscdDuplicateMetadataException(localization, lineNumber));
                }

                if (!TryReadMetadata(trimmedLine[MetadataPrefix.Length..], out var metadata))
                {
                    throw AsInvalidData(new AscdInvalidMetadataException(localization, lineNumber));
                }

                hasMetadata = true;
                yield return (metadata, true);
            }
            else if (ReadRow(parser, trimmedLine, lineNumber) is { } document)
            {
                yield return (document, false);
            }
        }
    }

    private async Task<StreamReader> CreateTextReaderAsync(Stream compressed, CancellationToken cancellationToken)
    {
        try
        {
            return await AscdTextEncoding.CreateReaderAsync(compressed, cancellationToken);
        }
        catch (InvalidDataException exception)
        {
            throw AsInvalidData(new AscdUnreadableCompressionException(localization, exception));
        }
    }

    private async ValueTask<string?> ReadLineAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        try
        {
            return await reader.ReadLineAsync(cancellationToken);
        }
        catch (DecoderFallbackException exception)
        {
            throw AsInvalidData(new AscdInvalidEncodingException(localization, exception));
        }
        catch (InvalidDataException exception)
        {
            throw AsInvalidData(new AscdUnreadableCompressionException(localization, exception));
        }
    }

    private Dictionary<string, object?>? ReadRow(AscdRecordParser parser, string line, int lineNumber)
    {
        Dictionary<string, object?>? document;
        string? error;
        try
        {
            (document, error) = parser.Read(line);
        }
        catch (Exception exception) when (exception is DuplicateLegacyAscdPropertyException or
            UnsupportedHistoricalAscdPropertyException or InvalidOperationException)
        {
            throw new InvalidDataException(FormatHistoricalReadError(lineNumber, exception), exception);
        }

        if (error is not null)
        {
            throw AsInvalidData(new AscdInvalidRecordException(localization, lineNumber, error));
        }

        if (document?.Remove(StatusNameKey, out var statusName) == true)
        {
            document["status"] = statusName;
        }

        return document;
    }

    private static async Task WriteRowsAsync(Stream target, IReadOnlyDictionary<string, object?> metadata,
        IAsyncEnumerable<string> rows, CancellationToken cancellationToken)
    {
        using var compressed = new DeflateStream(target, CompressionMode.Compress, leaveOpen: true);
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

        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            await writer.WriteLineAsync(row.AsMemory(), cancellationToken);
        }

        await writer.FlushAsync(cancellationToken);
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
