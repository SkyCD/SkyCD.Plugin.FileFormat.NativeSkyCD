using System.Collections.Generic;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Models;

public sealed class LegacyAscdCatalog
{
    public List<LegacyAscdEntry> Entries { get; } = [];
}
