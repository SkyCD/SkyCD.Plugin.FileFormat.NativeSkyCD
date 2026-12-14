using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Parsing;

internal static class AscdJsonProperties
{
    internal static Dictionary<string, JsonElement> Read(JsonElement properties)
    {
        if (properties.ValueKind != JsonValueKind.Object)
        {
            throw new AscdPropertyObjectRequiredException();
        }

        return ReadObject(properties);
    }

    internal static Dictionary<string, JsonElement> FromPayload(object? properties)
    {
        return properties switch
        {
            null or JsonElement { ValueKind: JsonValueKind.Null } => new(StringComparer.Ordinal),
            string xml => ReadLegacyXml(xml),
            JsonElement { ValueKind: JsonValueKind.String } text => ReadLegacyXml(text.GetString()!),
            JsonElement json => Read(json),
            IDictionary dictionary => FromDictionary(dictionary),
            _ => throw new AscdPropertyObjectRequiredException()
        };
    }

    internal static bool TryEncodeValue(object? value, out JsonElement encoded)
    {
        try
        {
            encoded = value is JsonElement element ? element : JsonSerializer.SerializeToElement(value);
            ValidateValue(encoded);
            return encoded.ValueKind != JsonValueKind.Undefined;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or ArgumentException or
            InvalidOperationException or UnsupportedHistoricalAscdPropertyException or DuplicateLegacyAscdPropertyException)
        {
            encoded = default;
            return false;
        }
    }

    private static Dictionary<string, JsonElement> FromDictionary(IDictionary properties)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (DictionaryEntry property in properties)
        {
            if (property.Key is not string { Length: > 0 } key)
            {
                throw new UnsupportedHistoricalAscdPropertyException(property.Key?.ToString() ?? string.Empty);
            }

            var value = JsonSerializer.SerializeToElement(property.Value);
            ValidateValue(value);
            result.Add(key, value);
        }

        return result;
    }

    private static Dictionary<string, JsonElement> ReadObject(JsonElement properties)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in properties.EnumerateObject())
        {
            ValidateKey(property.Name);
            if (!result.TryAdd(property.Name, property.Value.Clone()))
            {
                throw new DuplicateLegacyAscdPropertyException(property.Name);
            }

            ValidateValue(property.Value);
        }

        return result;
    }

    private static void ValidateValue(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in value.EnumerateObject())
                {
                    ValidateKey(property.Name);
                    if (!keys.Add(property.Name))
                    {
                        throw new DuplicateLegacyAscdPropertyException(property.Name);
                    }

                    ValidateValue(property.Value);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    ValidateValue(item);
                }

                break;
            case JsonValueKind.String:
                // Materialize the string to reject escaped unpaired UTF-16 surrogates.
                _ = value.GetString();
                break;
        }
    }

    private static void ValidateKey(string key)
    {
        if (key.Length == 0)
        {
            throw new UnsupportedHistoricalAscdPropertyException(key);
        }
    }

    private static Dictionary<string, JsonElement> ReadLegacyXml(string xml)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(xml))
        {
            return result;
        }

        using var input = new StringReader(xml);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var root = XElement.Load(reader);
        if (root.Name == "ArrayOfScdPropertyItem")
        {
            return LegacyAscdPropertyValueCodec.ReadOriginalProperties(root)
                .ToDictionary(property => property.Key, property => JsonSerializer.SerializeToElement(property.Value),
                    StringComparer.Ordinal);
        }

        if (root.Name != "properties")
        {
            throw new XmlException("Unsupported ASCD property XML.");
        }

        var historical = (string?)root.Attribute(LegacyAscdPropertyValueCodec.HistoricalJsonObjectAttribute) == "1";
        var saveNames = historical ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
        var storedNames = historical ? new HashSet<string>(StringComparer.CurrentCultureIgnoreCase) : null;
        foreach (var property in root.Elements("property"))
        {
            if ((string?)property.Attribute("name") is { Length: > 0 } key &&
                (string?)property.Attribute("value") is { } value)
            {
                if (historical && (!saveNames!.Add(key) || !storedNames!.Add(key)))
                {
                    throw new UnsupportedHistoricalAscdPropertyException(key);
                }

                result[key] = JsonSerializer.SerializeToElement(LegacyAscdPropertyValueCodec.ReadProperty(property, value));
            }
        }

        return result;
    }
}
