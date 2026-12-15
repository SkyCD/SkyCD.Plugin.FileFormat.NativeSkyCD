using SkyCD.SDK.Services;
using System;
using System.Collections.Generic;
using System.Text.Json;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Parsing;

internal abstract class AscdRecordParser(ITranslationService localization)
{
    protected ITranslationService Localization { get; } = localization;

    internal (Dictionary<string, object?>? Row, string? Error) Read(string line)
    {
        if (line.StartsWith('{'))
        {
            try
            {
                return (ReadJsonRecord(line), null);
            }
            catch (JsonException)
            {
                return (null, Localization.Get("message.ascd_reader.invalid_json"));
            }
        }

        var valuesIndex = line.IndexOf("VALUES", StringComparison.OrdinalIgnoreCase);
        var openParen = valuesIndex < 0 ? -1 : line.IndexOf('(', valuesIndex);
        return openParen < 0 ? (null, null) : ReadLegacyRecord(line, openParen);
    }

    protected virtual (Dictionary<string, object?>? Row, string? Error) ReadLegacyRecord(string line, int openParen) =>
        (null, Localization.Get("message.ascd_reader.unsupported_record"));

    protected abstract object? ReadProperties(JsonElement value, JsonElement? previous);

    protected static object? ReadScalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.Number when value.TryGetInt64(out var number) => number,
        _ => value.ToString()
    };

    private Dictionary<string, object?> ReadJsonRecord(string line)
    {
        using var json = JsonDocument.Parse(line);
        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        JsonElement? previousProperties = null;
        foreach (var member in json.RootElement.EnumerateObject())
        {
            if (member.Name.Equals("properties", StringComparison.OrdinalIgnoreCase))
            {
                row["properties"] = ReadProperties(member.Value, previousProperties);
                previousProperties = member.Value;
            }
            else
            {
                row[member.Name] = ReadScalar(member.Value);
            }
        }

        return row;
    }
}
