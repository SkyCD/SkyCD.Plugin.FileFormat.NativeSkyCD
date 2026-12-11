using System;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

public sealed class AscdInvalidMetadataException(ITranslationProvider localization, int lineNumber)
    : Exception(localization.Format("message.ascd_reader.line_error", lineNumber, localization.Get("message.ascd_reader.invalid_metadata")));
