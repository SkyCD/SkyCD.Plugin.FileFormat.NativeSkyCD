using System;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

internal sealed class UnsupportedHistoricalAscdPropertyException(string name)
    : Exception($"The historical ASCD property '{name}' cannot be represented without data loss.")
{
    internal string PropertyName { get; } = name;
}
