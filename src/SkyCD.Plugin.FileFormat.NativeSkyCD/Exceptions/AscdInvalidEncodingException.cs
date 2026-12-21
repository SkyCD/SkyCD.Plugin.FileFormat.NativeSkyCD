using SkyCD.SDK.Localization;
using System;
using System.Text;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

public sealed class AscdInvalidEncodingException(ITranslationService localization, DecoderFallbackException innerException)
    : Exception(localization.Get("message.ascd_reader.invalid_encoding"), innerException);
