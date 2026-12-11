using System;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

public sealed class AscdInvalidRecordException(ITranslationProvider localization, int lineNumber, string detail)
    : Exception(localization.Format("message.ascd_reader.line_error", lineNumber, detail));
