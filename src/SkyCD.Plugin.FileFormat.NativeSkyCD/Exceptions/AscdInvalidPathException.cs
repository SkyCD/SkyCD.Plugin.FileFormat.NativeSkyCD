using System;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

/// <summary>A historical ASCD path cannot identify a record.</summary>
public sealed class AscdInvalidPathException(ITranslationProvider localization, string path)
    : Exception(localization.Format("message.ascd_reader.invalid_path", path));
