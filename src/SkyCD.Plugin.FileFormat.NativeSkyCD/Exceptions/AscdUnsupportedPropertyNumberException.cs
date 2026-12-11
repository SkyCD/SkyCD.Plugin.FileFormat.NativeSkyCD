using System.Text.Json;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

internal sealed class AscdUnsupportedPropertyNumberException()
    : JsonException("Unsupported ASCD property number.");
