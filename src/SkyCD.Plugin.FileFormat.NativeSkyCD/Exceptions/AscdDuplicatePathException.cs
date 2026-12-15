using SkyCD.SDK.Services;
using System;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

/// <summary>Two historical ASCD rows identify the same catalog path.</summary>
public sealed class AscdDuplicatePathException(ITranslationService localization, string path)
    : Exception(localization.Format("message.ascd_reader.duplicate_path", path));
