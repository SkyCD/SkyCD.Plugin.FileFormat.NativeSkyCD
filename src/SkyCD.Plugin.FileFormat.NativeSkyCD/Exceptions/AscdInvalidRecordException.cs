using SkyCD.SDK.Localization;
using System;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

public sealed class AscdInvalidRecordException(ITranslationService localization, int lineNumber, string detail)
    : Exception(localization.Format("message.ascd_reader.line_error", lineNumber, detail));
