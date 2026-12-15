using SkyCD.SDK.Services;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Models;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Parsing;

// Original SQL-style rows with XML properties.
internal sealed class AscdV1RecordParser(ITranslationService localization) : AscdRecordParser(localization)
{
    internal const string Version = "1.0";

    protected override object? ReadProperties(JsonElement value, JsonElement? previous)
    {
        if (previous is { } earlier &&
            (earlier.ValueKind == JsonValueKind.Object || value.ValueKind == JsonValueKind.Object))
        {
            throw new DuplicateLegacyAscdPropertyException("properties");
        }

        return value.ValueKind == JsonValueKind.Object
            ? LegacyAscdPropertyValueCodec.WriteHistoricalProperties(value)
            : ReadScalar(value);
    }

    protected override (Dictionary<string, object?>? Row, string? Error) ReadLegacyRecord(string line, int openParen)
    {
        var closeParen = -1;
        var inQuotes = false;
        for (var i = openParen + 1; i < line.Length; i++)
        {
            if (line[i] == '\'')
            {
                // Doubled quotes toggle twice. Backslashes are literal.
                inQuotes = !inQuotes;
            }

            if (!inQuotes && line[i] == ')')
            {
                closeParen = i;
                break;
            }
        }

        if (closeParen <= openParen)
        {
            return (null, Localization.Get("message.ascd_reader.multiple_values_statements"));
        }

        if (!TryParseLegacyFields(line, openParen + 1, closeParen - 1, out var values, out var error))
        {
            return (null, error);
        }

        if (values.Count != 7)
        {
            return (null, Localization.Format("message.ascd_reader.wrong_value_count", values.Count));
        }

        var appId = values[6];
        if (appId == "<?Application_ID?>")
        {
            appId = Guid.Empty.ToString();
        }

        var entry = new LegacyAscdEntry
        {
            Id = values[0],
            Name = values[1],
            ParentId = values[2],
            Type = values[3],
            Properties = values[4],
            SizeBytes = TryParseSize(values[5]),
            ApplicationId = appId
        };
        return (entry.ToDocument(), null);
    }

    private bool TryParseLegacyFields(string text, int startIndex, int endIndex, out List<string> values,
        out string error)
    {
        values = [];
        var index = startIndex;

        while (index <= endIndex)
        {
            while (index <= endIndex && char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            if (index <= endIndex && text[index] == '\'')
            {
                index++;
                var builder = new StringBuilder();
                var closed = false;
                while (index <= endIndex)
                {
                    var ch = text[index];
                    if (ch == '\'')
                    {
                        if (index + 1 <= endIndex && text[index + 1] == '\'')
                        {
                            builder.Append('\'');
                            index += 2;
                            continue;
                        }

                        closed = true;
                        index++;
                        break;
                    }

                    builder.Append(ch);
                    index++;
                }

                if (!closed)
                {
                    error = Localization.Get("message.ascd_reader.unterminated_quoted_value");
                    return false;
                }

                values.Add(builder.ToString());

            }
            else
            {
                // Some original writers left ParentID and Size unquoted.
                var start = index;
                while (index <= endIndex && text[index] != ',')
                {
                    index++;
                }

                var number = text.AsSpan(start, index - start).Trim();
                if (values.Count is not (2 or 5) || !long.TryParse(number, out _))
                {
                    error = Localization.Get("message.ascd_reader.expected_quoted_value");
                    return false;
                }

                values.Add(number.ToString());
            }

            while (index <= endIndex && char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            if (index <= endIndex)
            {
                if (text[index] != ',')
                {
                    error = Localization.Get("message.ascd_reader.expected_comma");
                    return false;
                }

                index++;
            }
        }

        error = string.Empty;
        return true;
    }

    private static long TryParseSize(string raw) =>
        long.TryParse(raw, out var parsed) ? parsed : 0L;
}
