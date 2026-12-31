using System.Security.Principal;
using FolderPainter.Core;

namespace FolderPainter.Tests;

public class SafetyTests : TestBase
{
    private static readonly string Sid = "*" + WindowsIdentity.GetCurrent().User!.Value;

    // Only Check is called for real system folders, never Apply, so nothing there can change.
    [Fact]
    public void System_locations_are_blocked()
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        foreach (var p in new[] { @"C:\", "C:/", @"\\?\C:\", win, win.ToLower() + @"\", win + @"\System32", pf, pf + @"\Common Files", x86, win + @"\..\Windows", @"\\server\share" })
            Assert.Equal((p, FolderStatus.Blocked), (p, Painter.Check(p).Status));
    }

    [Fact]
    public void Similar_names_are_not_blocked() =>
        Assert.Equal(FolderStatus.Missing, Painter.Check(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "Extra-none").Status);

    [Fact]
    public void Personal_folders_need_confirmation()
    {
        foreach (var s in new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.UserProfile })
            Assert.Equal(FolderStatus.NeedsConfirmation, Painter.Check(Environment.GetFolderPath(s)).Status);
        Assert.Equal(FolderStatus.NeedsConfirmation, Painter.Check(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")).Status);
    }

    [Fact]
    public void Special_folder_is_only_changed_after_confirmation()
    {
        var f = NewFolder("special");
        var p = new Painter(Path.Combine(Root, "appdata2"), new FolderCheck(extraSpecial: [f]));
        var s = State(f);
        Assert.Equal(FolderStatus.NeedsConfirmation, p.Apply([f], Blue).Single().Status);
        Assert.Equal(s, State(f));
        Assert.True(p.Apply([f], Blue, allowSpecial: true).Single().Succeeded);
        Assert.True(p.Reset([f]).Single().Succeeded);
        Assert.Equal(s, State(f));
    }

    [Fact]
    public void Links_cannot_be_used_to_reach_blocked_folders()
    {
        var target = NewFolder("protected"); var s = State(target);
        var link = Path.Combine(Root, "work", "link");
        Run("cmd.exe", "/c", "mklink", "/J", link, target);
        try
        {
            var p = new Painter(Path.Combine(Root, "appdata2"), new FolderCheck(extraBlocked: [target]));
            Assert.Equal(FolderStatus.Blocked, p.Apply([link], Blue).Single().Status);
            Assert.Equal(FolderStatus.Blocked, p.Apply([Path.Combine(link, "sub")], Blue).Single().Status);
            Assert.Equal(FolderStatus.Failed, Painter.Apply([link], Blue).Single().Status); // a link, but not to a blocked place
            Assert.Equal(s, State(target));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void Batch_continues_past_missing_denied_blocked_and_files()
    {
        var ok1 = NewFolder("ok1"); var denied = NewFolder("denied"); var ok2 = NewFolder("ok2");
        var s = State(denied);
        Run("icacls.exe", denied, "/deny", Sid + ":(WD,AD,WA)");
        try
        {
            var r = Painter.Apply([ok1, Path.Combine(Root, "gone"), denied, @"C:\", Path.Combine(ok1, "notes.txt"), ok2], Blue);
            Assert.Equal([FolderStatus.Ok, FolderStatus.Missing, FolderStatus.AccessDenied, FolderStatus.Blocked, FolderStatus.Failed, FolderStatus.Ok], r.Select(x => x.Status));
            Assert.All(r.Where(x => !x.Succeeded), x => Assert.NotEmpty(x.Message));
            Assert.Equal(s, State(denied));
            Assert.Equal(2, Painter.Store.Load().Count);
        }
        finally { Run("icacls.exe", denied, "/remove:d", Sid); }
    }

    [Fact]
    public void Failure_midway_rolls_back()
    {
        var f = NewFolder("locked ini");
        WriteIni(f, "[.ShellClassInfo]\r\nInfoTip=x\r\n"u8.ToArray());
        var s = State(f);
        using (File.Open(Ini(f), FileMode.Open, FileAccess.Read, FileShare.Read)) // another program has it open
            Assert.False(Painter.Apply([f], Blue).Single().Succeeded);
        Assert.Equal(s, State(f));
        Assert.Empty(Painter.Store.Load());
    }

    [Fact]
    public void Folder_with_read_only_attribute_is_not_really_read_only()
    {
        var f = NewFolder("ro"); File.SetAttributes(f, File.GetAttributes(f) | FileAttributes.ReadOnly);
        Assert.True(Painter.Apply([f], Blue).Single().Succeeded);
        Painter.Reset([f]);
        Assert.True(File.GetAttributes(f).HasFlag(FileAttributes.ReadOnly));
    }
}

public class IconAndMenuTests : TestBase
{
    [Fact]
    public void Ico_has_all_sizes_and_keeps_transparency()
    {
        var path = Painter.Icons.GetOrCreateIcon(Blue);
        var b = File.ReadAllBytes(path);
        Assert.Equal(9, BitConverter.ToUInt16(b, 4));
        Assert.Equal(IconFactory.Sizes, Enumerable.Range(0, 9).Select(i => b[6 + 16 * i] == 0 ? 256 : b[6 + 16 * i]));
        foreach (var size in IconFactory.Sizes)
        {
            var win = IconFactory.Extract(path, 0, size); // decoded by Windows itself
            var src = Painter.Icons.Source.First(i => i.Size == size);
            for (var i = 3; i < win.Bgra.Length; i += 4) Assert.Equal(src.Bgra[i], win.Bgra[i]);
        }
    }

    [Fact]
    public void Each_color_has_its_own_stable_file()
    {
        Assert.Equal(Painter.Icons.GetOrCreateIcon(Blue), Painter.Icons.GetOrCreateIcon(Blue));
        Assert.NotEqual(Painter.Icons.GetOrCreateIcon(Blue), Painter.Icons.GetOrCreateIcon(Red));
    }

    [Theory, InlineData("#2F7DE1"), InlineData("#E5484D"), InlineData("#FFFFFF"), InlineData("#000000"), InlineData("#808080")]
    public void Color_is_close_and_shading_survives(string hex)
    {
        var c = ColorValue.Parse(hex);
        var img = Painter.Icons.Render(c, 256);
        var l = new List<(int R, int G, int B)>();
        for (var i = 0; i < img.Bgra.Length; i += 4)
            if (img.Bgra[i + 3] > 250) l.Add((img.Bgra[i + 2], img.Bgra[i + 1], img.Bgra[i]));
        int Mid(Func<(int R, int G, int B), int> f) => l.Select(f).Order().ElementAt(l.Count / 2);
        Assert.InRange(Mid(p => p.R), c.R - 60, c.R + 60);
        Assert.InRange(Mid(p => p.G), c.G - 60, c.G + 60);
        Assert.InRange(Mid(p => p.B), c.B - 60, c.B + 60);
        var tones = l.Select(p => p.G).Order().ToList();
        Assert.True(tones[tones.Count * 97 / 100] - tones[tones.Count * 3 / 100] >= 25, "shading was flattened");
    }

    [Theory, InlineData("#fff", "#FFFFFF"), InlineData(" 2f7de1 ", "#2F7DE1"), InlineData("#12", null), InlineData("#GGGGGG", null), InlineData("", null)]
    public void Hex_parsing(string text, string? expected) =>
        Assert.Equal(expected, ColorValue.TryParse(text, out var c) ? c.Hex : null);

    [Fact]
    public void Hsv_round_trips()
    {
        foreach (var h in new[] { "#2F7DE1", "#000000", "#FFFFFF", "#E5484D", "#13A37F" })
        {
            var (a, b, c) = ColorValue.Parse(h).ToHsv();
            Assert.Equal(h, ColorValue.FromHsv(a, b, c).Hex);
        }
    }

    [Fact]
    public void Menu_item_installs_repairs_and_uninstalls_cleanly()
    {
        var key = @"Software\FolderPainterTest-" + Guid.NewGuid().ToString("N");
        try
        {
            var m = new ContextMenu(key);
            m.Repair(@"C:\x.exe"); Assert.False(m.IsInstalled);
            m.Install(@"C:\old place\x.exe"); Assert.True(m.IsInstalled);
            m.Repair(@"C:\new place\x.exe");
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key + @"\Directory\shell\FolderPainter\command"))
                Assert.Equal("\"C:\\new place\\x.exe\" \"%1\"", k!.GetValue(null));
            m.Uninstall(); m.Uninstall(); Assert.False(m.IsInstalled);
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, false); }
    }
}
