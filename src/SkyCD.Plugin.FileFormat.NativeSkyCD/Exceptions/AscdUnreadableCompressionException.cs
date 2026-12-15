using SkyCD.SDK.Services;
using System;
using System.IO;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

public sealed class AscdUnreadableCompressionException(ITranslationService localization, InvalidDataException cause)
    : Exception(localization.Get("message.ascd_reader.unreadable_compression"), cause);
