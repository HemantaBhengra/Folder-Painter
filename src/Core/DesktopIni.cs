using System.Text;

namespace FolderPainter.Core;

/// <summary>Line-based desktop.ini editor that leaves every line it does not own untouched.</summary>
public sealed class DesktopIni
{
    public const string Section = ".ShellClassInfo";
    public static readonly string[] IconKeys = ["IconResource", "IconFile", "IconIndex"];

    private static readonly Encoding Ansi = GetAnsi();
    private Encoding _encoding;
    private readonly byte[] _bom;
    private readonly List<string> _lines; // each keeps its own line ending

    private DesktopIni(Encoding encoding, byte[] bom, List<string> lines) => (_encoding, _bom, _lines) = (encoding, bom, lines);

    private static Encoding GetAnsi()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(0);
    }

    public static DesktopIni Parse(byte[]? bytes)
    {
        bytes ??= [];
        Encoding enc; byte[] bom;
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) (enc, bom) = (Encoding.Unicode, [0xFF, 0xFE]);
        else if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) (enc, bom) = (new UTF8Encoding(false), [0xEF, 0xBB, 0xBF]);
        else (enc, bom) = (Encoding.Latin1, []); // Latin1 maps bytes 1:1, so unknown encodings survive a round trip
        var text = enc.GetString(bytes, bom.Length, bytes.Length - bom.Length);
        var lines = new List<string>();
        for (var i = 0; i < text.Length;)
        {
            var nl = text.IndexOf('\n', i);
            var end = nl < 0 ? text.Length : nl + 1;
            lines.Add(text[i..end]);
            i = end;
        }
        return new(enc, bom, lines);
    }

    private static string? SectionName(string line)
    {
        var t = line.Trim();
        return t.StartsWith('[') && t.IndexOf(']') is > 0 and var e ? t[1..e].Trim() : null;
    }

    private static (string Key, string Value)? KeyValue(string line)
    {
        var t = line.Trim();
        var eq = t.IndexOf('=');
        return eq <= 0 || t[0] is ';' or '[' ? null : (t[..eq].Trim(), t[(eq + 1)..].Trim());
    }

    private static bool Eq(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private IEnumerable<(int Index, string Section, string Key, string Value)> Entries()
    {
        var section = "";
        for (var i = 0; i < _lines.Count; i++)
        {
            if (SectionName(_lines[i]) is { } s) section = s;
            else if (KeyValue(_lines[i]) is { } kv) yield return (i, section, kv.Key, kv.Value);
        }
    }

    public string? Get(string key)
    {
        foreach (var e in Entries()) if (Eq(e.Section, Section) && Eq(e.Key, key)) return e.Value;
        return null;
    }

    /// <summary>The file the icon settings point to, or null when there is no custom icon.</summary>
    public string? IconPath
    {
        get
        {
            var v = Get("IconResource");
            if (v is { Length: > 0 })
            {
                var comma = v.LastIndexOf(',');
                if (comma > 0 && int.TryParse(v[(comma + 1)..].Trim(), out _)) v = v[..comma];
            }
            else v = Get("IconFile");
            v = v?.Trim().Trim('"');
            return string.IsNullOrEmpty(v) ? null : Environment.ExpandEnvironmentVariables(v);
        }
    }

    public int IconIndex
    {
        get
        {
            var v = Get("IconResource") is { Length: > 0 } r ? r[(r.LastIndexOf(',') + 1)..] : Get("IconIndex");
            return int.TryParse(v?.Trim(), out var i) ? i : 0;
        }
    }

    /// <summary>Everything except the icon settings; used to prove other settings were preserved.</summary>
    public IReadOnlyList<(string, string, string)> OtherSettings() => Entries()
        .Where(e => !IsIconKey(e.Section, e.Key))
        .Select(e => (e.Section.ToLowerInvariant(), e.Key.ToLowerInvariant(), e.Value))
        .Order().ToList();

    private static bool IsIconKey(string section, string key) => Eq(section, Section) && IconKeys.Any(k => Eq(k, key));

    /// <summary>Replaces the icon settings. Pass an empty list to remove them.</summary>
    public void SetIconSettings(IReadOnlyList<(string Key, string Value)> settings)
    {
        foreach (var i in Entries().Where(e => IsIconKey(e.Section, e.Key)).Select(e => e.Index).Reverse().ToList())
            _lines.RemoveAt(i);
        if (settings.Count == 0) return;

        // An 8-bit file cannot hold every path; move it to UTF-16, which desktop.ini supports.
        if (_encoding == Encoding.Latin1 && settings.Any(s => s.Value.Any(c => c > 127)))
        {
            for (var i = 0; i < _lines.Count; i++) _lines[i] = Ansi.GetString(Encoding.Latin1.GetBytes(_lines[i]));
            _encoding = Encoding.Unicode;
        }
        var at = _lines.FindIndex(l => Eq(SectionName(l), Section));
        if (at < 0)
        {
            if (_lines.Count > 0 && !_lines[^1].EndsWith('\n')) _lines[^1] += "\r\n";
            _lines.Add($"[{Section}]\r\n");
            at = _lines.Count - 1;
        }
        else if (!_lines[at].EndsWith('\n')) _lines[at] += "\r\n";
        _lines.InsertRange(at + 1, settings.Select(s => $"{s.Key}={s.Value}\r\n"));
    }

    public IReadOnlyList<(string Key, string Value)> GetIconSettings() =>
        Entries().Where(e => IsIconKey(e.Section, e.Key)).Select(e => (e.Key, e.Value)).ToList();

    /// <summary>True when nothing is left but blank lines and an empty shell section.</summary>
    public bool IsEffectivelyEmpty => _lines.All(l => l.Trim().Length == 0 || Eq(SectionName(l), Section));

    public byte[] ToBytes()
    {
        var bom = _encoding == Encoding.Unicode ? [0xFF, 0xFE] : _bom;
        return [.. bom, .. _encoding.GetBytes(string.Concat(_lines))];
    }
}
