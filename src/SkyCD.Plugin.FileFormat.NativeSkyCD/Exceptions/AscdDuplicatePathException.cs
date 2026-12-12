using System;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

/// <summary>Two historical ASCD rows identify the same catalog path.</summary>
public sealed class AscdDuplicatePathException(ITranslationProvider localization, string path)
    : Exception(localization.Format("message.ascd_reader.duplicate_path", path));
