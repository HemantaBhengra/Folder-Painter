using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace FolderPainter.Core;

public sealed record FolderResult(string Path, FolderStatus Status, string Message)
{
    public bool Succeeded => Status == FolderStatus.Ok;
}

/// <summary>Colors folders and puts them back. The only file it ever touches inside a folder is desktop.ini.</summary>
public sealed class Painter
{
    private const FileAttributes IniAttributes = FileAttributes.Hidden | FileAttributes.System;
    private const FileAttributes FolderBits = FileAttributes.ReadOnly | FileAttributes.System;

    private readonly FolderCheck _check;
    private readonly string _mutexName;

    public Painter(string dataDirectory, FolderCheck? check = null)
    {
        DataDirectory = Path.GetFullPath(dataDirectory);
        Icons = new(Path.Combine(DataDirectory, "icons"));
        Store = new(Path.Combine(DataDirectory, "folders.json"));
        _check = check ?? new();
        _mutexName = @"Local\FolderPainter-" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(DataDirectory.ToUpperInvariant())))[..16];
    }

    public static string DefaultDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FolderPainter");

    public string DataDirectory { get; }
    public IconFactory Icons { get; }
    public FolderStore Store { get; }

    public FolderCheckResult Check(string folder) => _check.Check(folder);

    public IReadOnlyList<FolderResult> Apply(IEnumerable<string> folders, ColorValue color, bool allowSpecial = false) =>
        folders.Select(f => Run(f, allowSpecial, p => ApplyCore(p, color))).ToList();

    public IReadOnlyList<FolderResult> Reset(IEnumerable<string> folders) =>
        folders.Select(f => Run(f, allowSpecial: true, ResetCore)).ToList();

    private FolderResult Run(string folder, bool allowSpecial, Func<string, FolderResult> action)
    {
        var c = _check.Check(folder);
        if (c.Status != FolderStatus.Ok && !(c.Status == FolderStatus.NeedsConfirmation && allowSpecial))
            return new(c.Path, c.Status, c.Message);
        using var mutex = new Mutex(false, _mutexName);
        try { if (!mutex.WaitOne(TimeSpan.FromSeconds(15))) return new(c.Path, FolderStatus.Failed, "Folder Painter is busy in another window. Try again."); }
        catch (AbandonedMutexException) { }
        try { return action(c.Path); }
        catch (UnauthorizedAccessException) { return new(c.Path, FolderStatus.AccessDenied, FolderCheck.DeniedText); }
        catch (Exception e) when (e.HResult == unchecked((int)0x80070013)) { return new(c.Path, FolderStatus.ReadOnly, FolderCheck.ReadOnlyText); }
        catch (Exception e) { return new(c.Path, FolderStatus.Failed, "The folder couldn't be changed. " + e.Message); }
        finally { mutex.ReleaseMutex(); }
    }

    private sealed record Snapshot(byte[]? Ini, FileAttributes IniAttributes, FileAttributes FolderAttributes);

    private static string IniPath(string folder) => Path.Combine(folder, "desktop.ini");

    private static Snapshot Take(string folder)
    {
        var ini = IniPath(folder);
        var bytes = File.Exists(ini) ? File.ReadAllBytes(ini) : null;
        return new(bytes, bytes is null ? 0 : File.GetAttributes(ini), File.GetAttributes(folder));
    }

    private bool IsOurs(byte[]? ini) =>
        DesktopIni.Parse(ini).IconPath is { } p && p.StartsWith(Icons.IconDirectory + "\\", StringComparison.OrdinalIgnoreCase);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    // ---- apply ---------------------------------------------------------------------------------

    private FolderResult ApplyCore(string folder, ColorValue color)
    {
        var icon = Icons.GetOrCreateIcon(color);
        var before = Take(folder);
        var previous = Store.Find(folder);
        FolderRecord record;
        if (previous is not null && IsOurs(before.Ini))
        {
            // Recoloring: the first recorded original stays the original.
            record = previous with { EditedByOthers = previous.EditedByOthers || Hash(before.Ini!) != previous.AppliedHash };
        }
        else
        {
            var original = before;
            if (IsOurs(before.Ini)) original = WithoutOurIcon(before); // a copied or renamed colored folder
            record = new()
            {
                Path = folder, Color = color.Hex, ColoredAtUtc = DateTime.UtcNow,
                OriginalIni = original.Ini, OriginalIniAttributes = original.IniAttributes, OriginalFolderAttributes = original.FolderAttributes,
            };
        }

        Store.Put(record); // recorded before anything changes, so a crash cannot lose the original
        try
        {
            WriteIcon(folder, icon, before);
            var after = File.ReadAllBytes(IniPath(folder));
            Store.Put(record with { Color = color.Hex, ColoredAtUtc = DateTime.UtcNow, AppliedHash = Hash(after) });
        }
        catch
        {
            try { Restore(folder, before); } catch { /* report the first problem */ }
            if (previous is null) Store.Remove(folder); else Store.Put(previous);
            throw;
        }
        Notify(folder);
        return new(folder, FolderStatus.Ok, "Colored");
    }

    private static Snapshot WithoutOurIcon(Snapshot s)
    {
        var ini = DesktopIni.Parse(s.Ini);
        ini.SetIconSettings([]);
        return ini.IsEffectivelyEmpty
            ? new(null, 0, s.FolderAttributes & ~FileAttributes.ReadOnly)
            : s with { Ini = ini.ToBytes() };
    }

    private static void WriteIcon(string folder, string icon, Snapshot before)
    {
        var path = IniPath(folder);
        if (before.Ini is not null) File.SetAttributes(path, before.IniAttributes & ~FileAttributes.ReadOnly);

        var hr = SetIconWithShell(folder, icon, 0);
        if (hr < 0 || !IsCorrect())
        {
            // The API can't represent some cases (such as an icon path outside the file's encoding).
            var ini = DesktopIni.Parse(before.Ini);
            ini.SetIconSettings([("IconResource", icon + ",0")]);
            WriteFile(path, ini.ToBytes());
            if (!IsCorrect()) throw new IOException("Windows didn't save the new icon setting.");
        }
        File.SetAttributes(path, (File.GetAttributes(path) | IniAttributes | before.IniAttributes) & ~FileAttributes.Normal);
        // Explorer only reads desktop.ini when the folder carries this attribute; it doesn't lock the folder.
        File.SetAttributes(folder, File.GetAttributes(folder) | FileAttributes.ReadOnly);

        bool IsCorrect()
        {
            if (!File.Exists(path)) return false;
            var now = DesktopIni.Parse(File.ReadAllBytes(path));
            return string.Equals(now.IconPath, icon, StringComparison.OrdinalIgnoreCase)
                && now.OtherSettings().SequenceEqual(DesktopIni.Parse(before.Ini).OtherSettings());
        }
    }

    private static int SetIconWithShell(string folder, string? icon, int index)
    {
        var s = new Native.SHFOLDERCUSTOMSETTINGS
        {
            dwSize = (uint)Marshal.SizeOf<Native.SHFOLDERCUSTOMSETTINGS>(),
            dwMask = Native.FCSM_ICONFILE, pszIconFile = icon, iIconIndex = index,
        };
        return Native.SHGetSetFolderCustomSettings(ref s, folder, Native.FCS_FORCEWRITE);
    }

    // ---- reset ---------------------------------------------------------------------------------

    private FolderResult ResetCore(string folder)
    {
        var record = Store.Find(folder);
        var now = Take(folder);
        if (record is null)
        {
            if (!IsOurs(now.Ini)) return new(folder, FolderStatus.Failed, "This folder has no color to reset.");
            ShowPreviousIcon(folder, now, WithoutOurIcon(now));
            Restore(folder, WithoutOurIcon(now));
        }
        else
        {
            var target = new Snapshot(record.OriginalIni, record.OriginalIniAttributes, record.OriginalFolderAttributes);
            var untouched = now.Ini is null || (!record.EditedByOthers && Hash(now.Ini) == record.AppliedHash);
            if (!untouched)
            {
                // Something else edited desktop.ini since: put back only the icon settings.
                var ini = DesktopIni.Parse(now.Ini);
                ini.SetIconSettings(DesktopIni.Parse(record.OriginalIni).GetIconSettings());
                if (record.OriginalIni is not null || !ini.IsEffectivelyEmpty)
                    target = new(ini.ToBytes(), record.OriginalIni is null ? now.IniAttributes : record.OriginalIniAttributes,
                        record.OriginalIni is null ? now.FolderAttributes : record.OriginalFolderAttributes);
            }
            ShowPreviousIcon(folder, now, target);
            Restore(folder, target);
            Store.Remove(folder);
        }
        Notify(folder);
        return new(folder, FolderStatus.Ok, "Reset");
    }

    /// <summary>When desktop.ini stays in place, Explorer keeps showing the old picture unless the change goes
    /// through the shell. Restore then puts the exact original bytes back.</summary>
    private static void ShowPreviousIcon(string folder, Snapshot now, Snapshot target)
    {
        if (now.Ini is null || target.Ini is null) return;
        File.SetAttributes(IniPath(folder), now.IniAttributes & ~FileAttributes.ReadOnly);
        var ini = DesktopIni.Parse(target.Ini);
        SetIconWithShell(folder, ini.IconPath, ini.IconIndex); // display only, so a failure here doesn't matter
    }

    private static void Restore(string folder, Snapshot s)
    {
        var path = IniPath(folder);
        if (s.Ini is null)
        {
            if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); }
        }
        else
        {
            // Skipping an identical write lets attributes be put back even while another program has the file open.
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(s.Ini)) WriteFile(path, s.Ini);
            File.SetAttributes(path, s.IniAttributes);
        }
        File.SetAttributes(folder, (File.GetAttributes(folder) & ~FolderBits) | (s.FolderAttributes & FolderBits));
    }

    private static void WriteFile(string path, byte[] bytes)
    {
        if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal); // hidden files can't be overwritten
        File.WriteAllBytes(path, bytes);
    }

    private static void Notify(string folder)
    {
        const uint flags = Native.SHCNF_PATHW | Native.SHCNF_FLUSHNOWAIT;
        Native.SHChangeNotify(Native.SHCNE_ATTRIBUTES, flags, folder, null);
        Native.SHChangeNotify(Native.SHCNE_UPDATEITEM, flags, folder, null);
        Native.SHChangeNotify(Native.SHCNE_UPDATEDIR, flags, folder, null);
    }
}
