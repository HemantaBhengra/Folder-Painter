using Microsoft.Win32;

namespace FolderPainter.Core;

/// <summary>The optional "Change folder color" right-click item, stored for the current user only.</summary>
public sealed class ContextMenu(string classesKey = @"Software\Classes")
{
    private string Key => classesKey + @"\Directory\shell\FolderPainter";

    public bool IsInstalled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k is not null; }
    }

    public void Install(string exePath)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key);
        k.SetValue(null, "Change folder color");
        k.SetValue("Icon", $"\"{exePath}\"");
        k.SetValue("MultiSelectModel", "Player");
        using var c = k.CreateSubKey("command");
        c.SetValue(null, $"\"{exePath}\" \"%1\"");
    }

    public void Uninstall() => Registry.CurrentUser.DeleteSubKeyTree(Key, throwOnMissingSubKey: false);

    /// <summary>Points the item at this copy of the app if the .exe was moved.</summary>
    public void Repair(string exePath) { if (IsInstalled) Install(exePath); }
}
