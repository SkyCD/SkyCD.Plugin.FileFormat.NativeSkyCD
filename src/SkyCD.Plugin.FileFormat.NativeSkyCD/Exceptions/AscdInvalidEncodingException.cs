using SkyCD.SDK.Services;
using System;
using System.Text;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

public sealed class AscdInvalidEncodingException(ITranslationService localization, DecoderFallbackException innerException)
    : Exception(localization.Get("message.ascd_reader.invalid_encoding"), innerException);
