using SkyCD.SDK.Localization;
using System;
using System.IO;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

public sealed class AscdUnreadableCompressionException(ITranslationService localization, InvalidDataException cause)
    : Exception(localization.Get("message.ascd_reader.unreadable_compression"), cause);
