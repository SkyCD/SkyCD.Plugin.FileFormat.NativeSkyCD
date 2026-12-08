using System;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;

internal sealed class DuplicateLegacyAscdPropertyException(string name)
    : Exception($"The historical ASCD properties contain a duplicate key '{name}'.")
{
    internal string PropertyName { get; } = name;
}
