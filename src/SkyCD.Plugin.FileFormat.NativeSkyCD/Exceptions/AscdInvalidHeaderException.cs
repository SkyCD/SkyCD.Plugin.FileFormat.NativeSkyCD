using SkyCD.SDK.Services;
using System;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

public sealed class AscdInvalidHeaderException(ITranslationService localization)
    : Exception(localization.Get("message.ascd_reader.invalid_header"));
