using System.Diagnostics;
using System.Security.Cryptography;
using FolderPainter.Core;

namespace FolderPainter.Tests;

/// <summary>Every test works inside its own new temp folder, with its own app data folder.</summary>
public abstract class TestBase : IDisposable
{
    protected readonly string Root = Directory.CreateTempSubdirectory("FolderPainterTest-").FullName;
    protected readonly Painter Painter;
    protected static readonly ColorValue Blue = ColorValue.Parse("#2F7DE1"), Red = ColorValue.Parse("#E5484D");

    protected TestBase() => Painter = new(Path.Combine(Root, "appdata"));

    protected string NewFolder(string name)
    {
        var p = Path.Combine(Root, "work", name);
        Directory.CreateDirectory(Path.Combine(p, "sub"));
        File.WriteAllText(Path.Combine(p, "notes.txt"), "keep me");
        File.WriteAllBytes(Path.Combine(p, "sub", "data.bin"), [1, 2, 3]);
        return p;
    }

    protected static string Ini(string folder) => Path.Combine(folder, "desktop.ini");

    protected static void WriteIni(string folder, byte[] bytes, FileAttributes a = FileAttributes.Hidden | FileAttributes.System)
    {
        File.WriteAllBytes(Ini(folder), bytes);
        File.SetAttributes(Ini(folder), a);
    }

    /// <summary>Name, content, attributes and write time of everything except the top-level desktop.ini.</summary>
    protected static List<string> Contents(string folder) => Directory
        .EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
        .Where(e => e != Ini(folder)).Order()
        .Select(e => $"{e}|{File.GetAttributes(e)}|{File.GetLastWriteTimeUtc(e).Ticks}|" +
                     (File.Exists(e) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(e))) : "dir")).ToList();

    /// <summary>Everything Reset has to put back.</summary>
    protected static string State(string folder) =>
        $"{File.GetAttributes(folder)}|" + (File.Exists(Ini(folder))
            ? $"{File.GetAttributes(Ini(folder))}|{Convert.ToHexString(File.ReadAllBytes(Ini(folder)))}" : "none");

    protected void AssertColored(string folder, ColorValue c)
    {
        var icon = DesktopIni.Parse(File.ReadAllBytes(Ini(folder))).IconPath!;
        Assert.StartsWith(Painter.Icons.IconDirectory, icon, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(c.Hex[1..], icon);
        Assert.True(File.Exists(icon));
        Assert.True(File.GetAttributes(folder).HasFlag(FileAttributes.ReadOnly));
        var a = File.GetAttributes(Ini(folder));
        Assert.True(a.HasFlag(FileAttributes.Hidden) && a.HasFlag(FileAttributes.System));
        Assert.Equal(c.Hex, Painter.Store.Find(folder)!.Color);
    }

    protected static void Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var text = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"{exe}: {text}");
    }

    public void Dispose()
    {
        foreach (var e in Directory.EnumerateFileSystemEntries(Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            File.SetAttributes(e, File.GetAttributes(e) & ~FileAttributes.ReadOnly);
        Directory.Delete(Root, true);
        GC.SuppressFinalize(this);
    }
}
