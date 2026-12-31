using System.Text;
using FolderPainter.Core;

namespace FolderPainter.Tests;

public class ApplyResetTests : TestBase
{
    private void RoundTrip(string f, bool twice = false)
    {
        string state = State(f); var files = Contents(f);
        Assert.True(Painter.Apply([f], Blue).Single().Succeeded);
        AssertColored(f, Blue);
        if (twice)
        {
            Assert.True(Painter.Apply([f], Red).Single().Succeeded);
            AssertColored(f, Red);
            Assert.Single(Painter.Store.Load());
        }
        Assert.Equal(files, Contents(f));
        var r = Painter.Reset([f]).Single();
        Assert.True(r.Succeeded, r.Message);
        Assert.Equal(state, State(f));
        Assert.Equal(files, Contents(f));
        Assert.Empty(Painter.Store.Load());
    }

    [Fact] public void Normal_folder() => RoundTrip(NewFolder("plain"));

    [Theory]
    [InlineData("My Holiday Photos 2024")]
    [InlineData("हिन्दी फ़ोल्डर")]
    [InlineData("日本語 フォルダー — ñ é 🎨")]
    [InlineData("semi;colon, comma & 'quote' [x]")]
    public void Names_with_spaces_and_other_scripts(string name) => RoundTrip(NewFolder(name));

    [Fact] public void Recolor_twice_then_reset_restores_first_original() => RoundTrip(NewFolder("twice"), twice: true);

    public static TheoryData<string, string> ExistingInis => new()
    {
        { "ansi", "[.ShellClassInfo]\r\nInfoTip=My tip\r\nIconFile=C:\\Windows\\System32\\shell32.dll\r\nIconIndex=4\r\n\r\n; comment\r\n[ViewState]\r\nMode=\r\nVid=\r\nFolderType=Pictures\r\n" },
        { "utf16", "[.ShellClassInfo]\r\nLocalizedResourceName=मेरा फ़ोल्डर\r\nIconResource=C:\\Windows\\System32\\shell32.dll,-4\r\n[Custom]\r\nA=1\r\n" },
        { "utf8", "[ViewState]\nFolderType=Music\n[Other]\nName=é" },
        { "ansi", "" },
    };

    [Theory, MemberData(nameof(ExistingInis))]
    public void Existing_desktop_ini_is_preserved(string enc, string text)
    {
        var f = NewFolder("has ini " + enc);
        byte[] bytes = enc switch
        {
            "utf16" => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)],
            "utf8" => [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)],
            _ => Encoding.Latin1.GetBytes(text),
        };
        WriteIni(f, bytes);
        File.SetAttributes(f, File.GetAttributes(f) | FileAttributes.ReadOnly);
        var others = DesktopIni.Parse(bytes).OtherSettings();
        Painter.Apply([f], Blue);
        AssertColored(f, Blue);
        Assert.Equal(others, DesktopIni.Parse(File.ReadAllBytes(Ini(f))).OtherSettings());
        Painter.Reset([f]);
        Assert.Equal(bytes, File.ReadAllBytes(Ini(f)));
        RoundTrip(f, twice: true);
    }

    [Fact]
    public void Read_only_desktop_ini_with_unusual_attributes_is_restored()
    {
        var f = NewFolder("ro ini");
        WriteIni(f, "[.ShellClassInfo]\r\nInfoTip=x\r\n"u8.ToArray(), FileAttributes.ReadOnly | FileAttributes.Archive);
        File.SetAttributes(f, File.GetAttributes(f) | FileAttributes.System | FileAttributes.Hidden);
        RoundTrip(f, twice: true);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Edits_made_by_others_survive_reset(bool recolorAfterEdit)
    {
        var f = NewFolder("edited");
        WriteIni(f, "[.ShellClassInfo]\r\nIconResource=C:\\a.ico,0\r\nInfoTip=old\r\n"u8.ToArray());
        Painter.Apply([f], Blue);
        File.SetAttributes(Ini(f), FileAttributes.Normal);
        File.WriteAllText(Ini(f), File.ReadAllText(Ini(f)).Replace("InfoTip=old", "InfoTip=new"));
        if (recolorAfterEdit) Assert.True(Painter.Apply([f], Red).Single().Succeeded);
        Assert.True(Painter.Reset([f]).Single().Succeeded);
        var ini = DesktopIni.Parse(File.ReadAllBytes(Ini(f)));
        Assert.Equal(@"C:\a.ico", ini.IconPath);
        Assert.Equal("new", ini.Get("InfoTip"));
    }

    [Fact]
    public void Renamed_colored_folder_can_still_be_reset()
    {
        var f = NewFolder("before"); var state = State(f);
        Painter.Apply([f], Blue);
        var g = f + " renamed";
        Directory.Move(f, g);
        Assert.True(Painter.Reset([g]).Single().Succeeded);
        Assert.Equal(state, State(g));
    }

    [Fact]
    public void Icon_path_with_other_scripts_works()
    {
        var p = new Painter(Path.Combine(Root, "अनुप्रयोग 日本"));
        var f = NewFolder("x");
        WriteIni(f, "[.ShellClassInfo]\r\nInfoTip=caf\xE9\r\n"u8.ToArray());
        var state = State(f);
        var r = p.Apply([f], Blue).Single();
        Assert.True(r.Succeeded, r.Message);
        Assert.True(File.Exists(DesktopIni.Parse(File.ReadAllBytes(Ini(f))).IconPath));
        Assert.True(p.Reset([f]).Single().Succeeded);
        Assert.Equal(state, State(f));
    }

    [Fact]
    public void Reset_without_a_color_changes_nothing()
    {
        var f = NewFolder("never"); var s = State(f);
        Assert.False(Painter.Reset([f]).Single().Succeeded);
        Assert.Equal(s, State(f));
    }

    [Fact]
    public void Damaged_list_falls_back_to_backup()
    {
        var a = NewFolder("a"); var b = NewFolder("b");
        Painter.Apply([a, b], Blue);
        File.WriteAllText(Path.Combine(Painter.DataDirectory, "folders.json"), "{ nope");
        Assert.NotNull(Painter.Store.Find(a));
    }
}
