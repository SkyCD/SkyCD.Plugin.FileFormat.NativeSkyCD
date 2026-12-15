using SkyCD.SDK.Services;
using System;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

/// <summary>A historical ASCD path refers to an invalid parent.</summary>
public sealed class AscdInvalidParentException(ITranslationService localization, string entryId, string parentId, string reason)
    : Exception(localization.Format("message.ascd_reader.invalid_parent", entryId, parentId,
        localization.Get("message.ascd_reader.parent_reason." + reason)));
