using System.Text.Json;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

internal sealed class AscdDuplicatePropertyObjectKeyException()
    : JsonException("Duplicate ASCD property object key.");
