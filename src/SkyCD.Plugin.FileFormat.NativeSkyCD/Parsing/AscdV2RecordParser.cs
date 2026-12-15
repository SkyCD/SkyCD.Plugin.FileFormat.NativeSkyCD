using SkyCD.SDK.Services;
using System.Text.Json;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Parsing;

// JSON rows with JSON property objects and optional catalog metadata. All new saves use this version.
internal sealed class AscdV2RecordParser(ITranslationService localization) : AscdRecordParser(localization)
{
    internal const string Version = "2.0";

    protected override object ReadProperties(JsonElement value, JsonElement? previous)
    {
        if (previous is not null)
        {
            throw new DuplicateLegacyAscdPropertyException("properties");
        }

        return AscdJsonProperties.Read(value);
    }
}
