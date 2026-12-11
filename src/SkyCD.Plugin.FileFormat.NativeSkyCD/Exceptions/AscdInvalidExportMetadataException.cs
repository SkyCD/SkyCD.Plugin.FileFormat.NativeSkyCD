using System;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

public sealed class AscdInvalidExportMetadataException(ITranslationProvider localization)
    : Exception(localization.Get("message.ascd_reader.invalid_metadata"));
