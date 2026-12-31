using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FolderPainter.Core;

public enum FolderStatus { Ok, NeedsConfirmation, Blocked, Missing, AccessDenied, ReadOnly, Failed }

public sealed record FolderCheckResult(FolderStatus Status, string Path, string Message);

/// <summary>Decides whether a folder may be changed. Never writes anything.</summary>
public sealed class FolderCheck
{
    private readonly List<(string Path, string Name)> _blockedTrees;
    private readonly Dictionary<string, string> _special = new(StringComparer.OrdinalIgnoreCase);

    public FolderCheck(IEnumerable<string>? extraSpecial = null, IEnumerable<string>? extraBlocked = null)
    {
        _blockedTrees =
        [
            (Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Windows folder"),
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Program Files folder"),
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Program Files folder"),
            (Environment.GetEnvironmentVariable("ProgramW6432") ?? "", "Program Files folder"),
        ];
        _blockedTrees.AddRange((extraBlocked ?? []).Select(p => (p, "protected folder")));
        _blockedTrees.RemoveAll(b => b.Path.Length == 0);

        foreach (var (id, name) in KnownFolders)
            if (Native.SHGetKnownFolderPath(new Guid(id), 0x4000 /* don't verify */, IntPtr.Zero, out var p) == 0)
            {
                _special.TryAdd(Path.TrimEndingDirectorySeparator(Marshal.PtrToStringUni(p)!), name);
                Marshal.FreeCoTaskMem(p);
            }
        foreach (var p in extraSpecial ?? []) _special[Path.TrimEndingDirectorySeparator(p)] = Path.GetFileName(p);
    }

    private static readonly (string, string)[] KnownFolders =
    [
        ("B4BFCC3A-DB2C-424C-B029-7FE99A87C641", "Desktop"),
        ("FDD39AD0-238F-46AF-ADB4-6C85480369C7", "Documents"),
        ("374DE290-123F-4565-9164-39C4925E467B", "Downloads"),
        ("4BD8D571-6D19-48D3-BE97-422220080E43", "Music"),
        ("33E28130-4E1E-4676-835A-98395C3BC3BB", "Pictures"),
        ("18989B1D-99B5-455B-841C-AB7C74E4DDFC", "Videos"),
        ("5E6C858F-0E22-4760-9AFE-EA3317B67173", "user profile"),
        ("1777F761-68AD-4D8A-87BD-30B759FA33DD", "Favorites"),
        ("56784854-C6CB-462B-8169-88E350ACB882", "Contacts"),
        ("BFB9D5E0-C6A9-404C-B2B2-AE6DB6AF4968", "Links"),
        ("4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4", "Saved Games"),
        ("7D1D3A04-DEBB-4115-95CF-2F29DA2920DA", "Searches"),
        ("A52BBA46-E9E1-435F-B3D9-28DAA648C0F6", "OneDrive"),
        ("DFDF76A2-C82A-4D63-906A-5644AC457385", "Public"),
        ("C4AA340D-F20F-4863-AFEF-F87EF2E6BA25", "Public Desktop"),
        ("ED4824AF-DCE4-45A8-81E2-FC7965083634", "Public Documents"),
        ("3D644C9B-1FB8-4F30-9B45-F670235F79C0", "Public Downloads"),
        ("F1B32785-6FBA-4FCF-9D55-7B8E7F157091", "local app data"),
        ("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D", "roaming app data"),
        ("62AB5D82-FDC1-4DC3-A9DD-070D1D495D97", "ProgramData"),
        ("0762D272-C50A-4BB0-A382-697DCD729B80", "Users"),
    ];

    public static string Normalize(string path)
    {
        var p = path.Trim().Trim('"');
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p[8..];
        else if (p.StartsWith(@"\\?\")) p = p[4..];
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
    }

    public FolderCheckResult Check(string input)
    {
        string path;
        try { path = Normalize(input); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException)
        { return new(FolderStatus.Missing, input, "That isn't a valid folder path."); }

        FolderCheckResult R(FolderStatus s, string m) => new(s, path, m);

        if (Blocked(path) is { } early) return R(FolderStatus.Blocked, early);

        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (UnauthorizedAccessException) { return R(FolderStatus.AccessDenied, DeniedText); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        { return R(FolderStatus.Missing, "This folder no longer exists. It may have been moved, renamed or deleted."); }
        catch (IOException e) { return R(FolderStatus.Missing, "This folder can't be reached. " + e.Message); }

        if (!attributes.HasFlag(FileAttributes.Directory)) return R(FolderStatus.Failed, "This is a file, not a folder.");

        var final = FinalPath(path, out var error);
        if (final is null)
            return error == Native.ERROR_ACCESS_DENIED ? R(FolderStatus.AccessDenied, DeniedText)
                : R(FolderStatus.Failed, "Windows couldn't open this folder. " + Marshal.GetPInvokeErrorMessage(error));
        if (Blocked(final) is { } late) return R(FolderStatus.Blocked, late);
        if (new DirectoryInfo(path).LinkTarget is not null)
            return R(FolderStatus.Failed, $"This is a link to another folder. Choose the real folder instead: {final}");

        // Asks Windows whether we could add a file and change attributes, without doing either.
        using (var h = Native.CreateFileW(Long(path), Native.FILE_ADD_FILE | Native.FILE_WRITE_ATTRIBUTES, 7, IntPtr.Zero, 3, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
            if (h.IsInvalid)
                return Marshal.GetLastPInvokeError() switch
                {
                    Native.ERROR_WRITE_PROTECT => R(FolderStatus.ReadOnly, ReadOnlyText),
                    Native.ERROR_ACCESS_DENIED => R(FolderStatus.AccessDenied, DeniedText),
                    var e => R(FolderStatus.Failed, "Windows couldn't open this folder. " + Marshal.GetPInvokeErrorMessage(e)),
                };

        if (_special.TryGetValue(path, out var name) || _special.TryGetValue(final, out name))
            return R(FolderStatus.NeedsConfirmation, $"This is your {name} folder, which Windows treats specially.");
        return R(FolderStatus.Ok, "");
    }

    public const string DeniedText = "Access denied. You don't have permission to change this folder.";
    public const string ReadOnlyText = "This folder is read-only, so its icon can't be changed.";

    private string? Blocked(string path)
    {
        var root = Path.GetPathRoot(path) ?? "";
        if (string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase))
            return "Drives can't be colored. Choose a folder inside the drive.";
        foreach (var (tree, name) in _blockedTrees)
            if (path.Equals(tree, StringComparison.OrdinalIgnoreCase) || path.StartsWith(tree + "\\", StringComparison.OrdinalIgnoreCase))
                return $"Protected: this is in the {name}. Changing it could affect Windows or your apps.";
        return null;
    }

    private static string Long(string p) => p.Length < 240 ? p : p.StartsWith(@"\\") ? @"\\?\UNC\" + p[2..] : @"\\?\" + p;

    private static string? FinalPath(string path, out int error)
    {
        using var h = Native.CreateFileW(Long(path), Native.FILE_READ_ATTRIBUTES, 7, IntPtr.Zero, 3, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        error = h.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        if (h.IsInvalid) return null;
        var sb = new StringBuilder(32768);
        if (Native.GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0) == 0) return path; // some network drives can't answer
        return Normalize(sb.ToString());
    }
}
