using System.IO;
using System.Text.Json;

namespace FolderPainter.Core;

public sealed record FolderRecord
{
    public required string Path { get; init; }
    public required string Color { get; init; }
    public required DateTime ColoredAtUtc { get; init; }
    /// <summary>Exact original desktop.ini, or null when there was none.</summary>
    public byte[]? OriginalIni { get; init; }
    public FileAttributes OriginalIniAttributes { get; init; }
    public FileAttributes OriginalFolderAttributes { get; init; }
    /// <summary>Hash of desktop.ini right after we wrote it; a mismatch means someone edited it since.</summary>
    public string? AppliedHash { get; init; }
    public bool EditedByOthers { get; init; }
}

/// <summary>The list of colored folders, saved as JSON with a backup of the previous version.</summary>
public sealed class FolderStore(string file)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private string Backup => file + ".bak";

    public List<FolderRecord> Load()
    {
        if (!File.Exists(file) && !File.Exists(Backup)) return [];
        foreach (var f in new[] { file, Backup })
            try { if (File.Exists(f)) return JsonSerializer.Deserialize<List<FolderRecord>>(File.ReadAllBytes(f)) ?? []; }
            catch (JsonException) { }
        // Keep the damaged file for recovery rather than overwriting it.
        File.Copy(file, $"{file}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
        return [];
    }

    public FolderRecord? Find(string path) => Load().Find(r => Same(r.Path, path));

    public void Put(FolderRecord record)
    {
        var all = Load();
        all.RemoveAll(r => Same(r.Path, record.Path));
        all.Add(record);
        Save(all);
    }

    public void Remove(string path)
    {
        var all = Load();
        if (all.RemoveAll(r => Same(r.Path, path)) > 0) Save(all);
    }

    private void Save(List<FolderRecord> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        using (var fs = File.Create(tmp))
        {
            JsonSerializer.Serialize(fs, all, Options);
            fs.Flush(flushToDisk: true);
        }
        if (File.Exists(file)) File.Replace(tmp, file, Backup, ignoreMetadataErrors: true);
        else File.Move(tmp, file);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
