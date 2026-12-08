using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Parsing;

internal static class AscdTextEncoding
{
    internal static async Task<StreamReader> CreateReaderAsync(Stream source, CancellationToken cancellationToken)
    {
        var prefix = new byte[4];
        var read = await source.ReadAtLeastAsync(prefix, prefix.Length, throwOnEndOfStream: false,
            cancellationToken).ConfigureAwait(false);
        var (encoding, preambleLength) = DetectEncoding(prefix.AsSpan(0, read));
        var input = new AscdTextPrefixStream(source, prefix.AsMemory(preambleLength, read - preambleLength));
        // StreamReader's automatic BOM detection switches to replacement-fallback encodings.
        return new StreamReader(input, encoding, detectEncodingFromByteOrderMarks: false);
    }

    private static (Encoding Encoding, int PreambleLength) DetectEncoding(ReadOnlySpan<byte> prefix) =>
        prefix switch
        {
            [0x00, 0x00, 0xFE, 0xFF] => (new UTF32Encoding(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true), 4),
            [0xFF, 0xFE, 0x00, 0x00] => (new UTF32Encoding(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true), 4),
            [0xFE, 0xFF, ..] => (new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true), 2),
            [0xFF, 0xFE, ..] => (new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true), 2),
            [0xEF, 0xBB, 0xBF, ..] => (new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true), 3),
            _ => (new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true), 0)
        };
}
