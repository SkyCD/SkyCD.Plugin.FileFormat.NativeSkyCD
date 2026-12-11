using System.Text.Json;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

internal sealed class AscdPropertyObjectRequiredException()
    : JsonException("ASCD properties must be a JSON object.");
