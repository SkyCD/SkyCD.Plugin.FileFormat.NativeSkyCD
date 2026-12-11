using System.Text.Json;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

internal sealed class AscdUnsupportedPropertyValueException()
    : JsonException("Unsupported ASCD property value.");
