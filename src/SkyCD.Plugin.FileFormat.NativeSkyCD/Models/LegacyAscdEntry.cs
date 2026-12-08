using System;
using System.Collections.Generic;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Models;

public sealed class LegacyAscdEntry
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string? FullPath { get; init; }

    public string? Kind { get; init; }

    public string? Status { get; init; }

    public string? Icon { get; init; }

    public required string ParentId { get; init; }

    public required string Type { get; init; }

    public object? Properties { get; init; }

    public long SizeBytes { get; init; }

    public long ChildrenCount { get; init; }

    public string? ContentsState { get; init; }

    public string ApplicationId { get; init; } = "<?Application_ID?>";

    internal Dictionary<string, object?> ToDocument()
    {
        var normalizedType = NormalizeLegacyType(Type);
        var parentId = ParentId is "-1" or "" ? null : ParentId;

        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = Id,
            ["name"] = Name,
            ["parentId"] = parentId,
            ["type"] = normalizedType,
            ["size"] = SizeBytes,
            ["childrenCount"] = ChildrenCount,
            ["properties"] = Properties,
            ["contentsState"] = ContentsState,
            // Compatibility
            ["legacyType"] = Type,
            ["applicationId"] = string.IsNullOrWhiteSpace(ApplicationId) ? Guid.Empty.ToString() : ApplicationId
        };
        if (FullPath is not null)
        {
            row["fullPath"] = FullPath;
        }

        if (Kind is not null)
        {
            row["kind"] = Kind;
        }

        if (Status is not null)
        {
            row["status"] = Status;
        }

        if (Icon is not null)
        {
            row["icon"] = Icon;
        }

        return row;
    }

    private static string NormalizeLegacyType(string legacyType)
    {
        return legacyType.Trim().ToLowerInvariant() switch
        {
            "scdfolder" => "Folder",
            "scdmedia" or "scdcddisk" => "Media",
            // This spelling is the original enum name, used by historical FTP catalogs.
            "scdnetworkrecource" or "scdnetworkfolder" => "NetworkFolder",
            "scdnetworkresource" => "NetworkResource",
            _ => "File"
        };
    }
}
