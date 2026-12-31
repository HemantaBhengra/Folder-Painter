using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace FolderPainter.App;

/// <summary>A folder waiting to be colored.</summary>
public sealed class SelectedFolder(string path) : INotifyPropertyChanged
{
    private string _message = "";
    private bool _isError;
    public string Path { get; } = path;
    public string Name { get; } = System.IO.Path.GetFileName(path) is { Length: > 0 } n ? n : path;
    public string Message { get => _message; set { _message = value; Changed(); Changed(nameof(Detail)); } }
    public string Detail => _message.Length > 0 ? _message : Path;
    public bool IsError { get => _isError; set { _isError = value; Changed(); } }
    public string RemoveLabel => $"Remove {Name} from the selection";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}

/// <summary>A folder that currently has a color.</summary>
public sealed record ColoredFolder(string Path, string Hex, ImageSource Icon, bool Exists)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Detail => Exists ? Path : "Not found: " + Path;
    public Visibility WhenExists => Exists ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WhenMissing => Exists ? Visibility.Collapsed : Visibility.Visible;
    public string RecolorLabel => $"Recolor {Name}";
    public string ResetLabel => $"Reset {Name}";
}

public sealed record Preset(string Name, string Hex)
{
    public Brush Brush { get; } = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Hex));
    public string Label => $"{Name} {Hex}";
}
