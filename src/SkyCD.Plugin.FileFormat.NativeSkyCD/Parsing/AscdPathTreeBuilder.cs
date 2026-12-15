using SkyCD.SDK.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using SkyCD.Plugin.FileFormat.NativeSkyCD.Exceptions;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Localization;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Parsing;

/// <summary>Converts historical path-only ASCD rows into catalog records with parent links.</summary>
internal static class AscdPathTreeBuilder
{
    public static IReadOnlyList<CatalogRecord> Build(IReadOnlyList<CatalogRecord> records, ITranslationService localization)
    {
        if (records.All(record => record.Name.Length > 0))
        {
            return records;
        }

        var result = new List<CatalogRecord>();
        var paths = new Dictionary<string, CatalogRecord>(StringComparer.OrdinalIgnoreCase);
        var terminals = new Dictionary<string, bool>(StringComparer.Ordinal);
        var terminalIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in records.Where(record => record.Name.Length > 0))
        {
            result.Add(record);
            if (!string.IsNullOrWhiteSpace(record.Path))
            {
                paths.TryAdd(Normalize(record.Path), record);
            }
        }

        foreach (var record in records.Where(record => record.Name.Length == 0 && !string.IsNullOrWhiteSpace(record.Path))
                     .OrderBy(record => Normalize(record.Path!).Length))
        {
            var path = record.Path!;
            if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            {
                if (!RegisterTerminal(terminals, "url:" + uri.AbsoluteUri, record, localization))
                {
                    continue;
                }

                var hostPath = "https://" + uri.Host;
                if (!paths.TryGetValue(hostPath, out var host))
                {
                    host = new CatalogRecord(CreateId(hostPath), uri.Host, CatalogRecordKind.NetworkFolder);
                    paths.Add(hostPath, host);
                    result.Add(host);
                }

                var resource = record with
                {
                    Id = string.IsNullOrWhiteSpace(record.Id) ? CreateId(uri.AbsoluteUri, preserveCase: true) : record.Id,
                    Name = path,
                    Kind = CatalogRecordKind.NetworkResource,
                    ParentId = record.ParentId ?? host.Id
                };
                result.Add(resource);
                terminalIds.Add(resource.Id);
                continue;
            }

            var parts = Normalize(path).Split('/', StringSplitOptions.RemoveEmptyEntries);
            var normalized = Normalize(path);
            if (parts.Length == 0)
            {
                throw new AscdInvalidPathException(localization, path);
            }
            if (paths.ContainsKey(normalized) && !terminals.ContainsKey("path:" + normalized.ToUpperInvariant()))
            {
                throw new AscdDuplicatePathException(localization, path);
            }

            if (!RegisterTerminal(terminals, "path:" + normalized.ToUpperInvariant(), record, localization))
            {
                continue;
            }

            if (record.ParentId is not null && parts.Length > 0)
            {
                var separator = normalized.LastIndexOf('/');
                if (separator >= 0 && paths.TryGetValue(normalized[..separator], out var inferredParent) &&
                    inferredParent.Id != record.ParentId)
                {
                    throw new AscdInvalidParentException(localization, record.Id, record.ParentId, "path_conflict");
                }

                var explicitNode = record with
                {
                    Id = string.IsNullOrWhiteSpace(record.Id) ? CreateId(normalized) : record.Id,
                    Name = parts[^1]
                };
                paths.Add(normalized, explicitNode);
                result.Add(explicitNode);
                terminalIds.Add(explicitNode.Id);
                continue;
            }

            string? parentId = null;
            var start = 0;
            for (var index = 0; index < parts.Length - 1; index++)
            {
                if (paths.TryGetValue(string.Join('/', parts, 0, index + 1), out var anchor))
                {
                    parentId = anchor.Id;
                    start = index + 1;
                }
            }

            for (var index = start; index < parts.Length; index++)
            {
                var currentPath = string.Join('/', parts, 0, index + 1);
                var last = index == parts.Length - 1;
                if (paths.TryGetValue(currentPath, out var existing))
                {
                    parentId = existing.Id;
                    continue;
                }

                var name = parts[index];
                var media = index == 0 && ((name.Length == 2 && char.IsLetter(name[0]) && name[1] == ':') ||
                    (name.StartsWith('[') && name.EndsWith(']')));
                var node = last
                    ? record with
                    {
                        Id = string.IsNullOrWhiteSpace(record.Id) ? CreateId(currentPath) : record.Id,
                        Name = name,
                        Kind = media && record.Kind == CatalogRecordKind.Folder ? CatalogRecordKind.Media : record.Kind,
                        ParentId = record.ParentId ?? parentId
                    }
                    : new CatalogRecord(CreateId(currentPath), name,
                        media ? CatalogRecordKind.Media : CatalogRecordKind.Folder)
                    { ParentId = parentId };
                paths.Add(currentPath, node);
                result.Add(node);
                if (last)
                {
                    terminalIds.Add(node.Id);
                }
                parentId = node.Id;
            }
        }

        ValidateParents(result, terminalIds, localization);
        return result;
    }

    private static bool RegisterTerminal(Dictionary<string, bool> terminals, string identity, CatalogRecord record,
        ITranslationService localization)
    {
        var hasMetadata = record.Properties.Count > 0 || !string.IsNullOrWhiteSpace(record.Id) ||
            record.ParentId is not null || record.Status is not null || record.ContentsState != CatalogRecordContentsState.Known;
        if (terminals.TryAdd(identity, hasMetadata))
        {
            return true;
        }

        if (hasMetadata || terminals[identity])
        {
            throw new AscdDuplicatePathException(localization, record.Path!);
        }

        return false;
    }

    private static void ValidateParents(IReadOnlyList<CatalogRecord> records, IEnumerable<string> terminalIds,
        ITranslationService localization)
    {
        var byId = new Dictionary<string, CatalogRecord>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            byId.TryAdd(record.Id, record);
        }

        foreach (var id in terminalIds)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var currentId = id;
            while (byId.TryGetValue(currentId, out var current) && current.ParentId is { } parentId)
            {
                if (!seen.Add(currentId))
                {
                    throw new AscdInvalidParentException(localization, id, parentId, "cycle");
                }

                if (!byId.TryGetValue(parentId, out var parent))
                {
                    throw new AscdInvalidParentException(localization, id, parentId, "missing");
                }

                if (parent.Kind == CatalogRecordKind.NetworkResource)
                {
                    throw new AscdInvalidParentException(localization, id, parentId, "network_resource");
                }

                currentId = parentId;
            }
        }
    }

    private static string Normalize(string path) =>
        string.Join('/', path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static string CreateId(string path, bool preserveCase = false) =>
        "ascd:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(preserveCase ? path : path.ToUpperInvariant())));
}
