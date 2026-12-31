# Folder Painter

Changes the color of folder icons in Windows 11 File Explorer.

## Run it

Download `FolderPainter.exe` from the [latest release](https://github.com/HemantaBhengra/Folder-Painter/releases/latest) and double-click it. There is nothing to install, it doesn't need administrator rights, and .NET is built in. You can move the file anywhere.

If you [build it yourself](#build-it), the file is `publish\FolderPainter.exe`.

1. Drop folders into the window, or choose **Browse**.
2. Pick one of the 12 colors, open the **Color picker**, or type a hex code.
3. Click **Apply**.

**Reset** puts back the icon the folders had before. Every colored folder stays in the **Colored folders** list, where you can recolor or reset it later.

**Right-click menu (optional):** tick the box at the bottom of the window to add "Change folder color" to the folder menu. On Windows 11 it's under **Show more options**. Untick the box to remove it.

## What it changes

- Inside a folder, only `desktop.ini`, the hidden file Windows uses for folder settings. Its other settings are kept.
- The folder's read-only attribute, which Windows needs before it will show a custom icon. It doesn't stop you from changing files in the folder.
- Coloring or resetting can update the folder's "Date modified".

Reset restores `desktop.ini` byte for byte, along with the original attributes. If another program edited `desktop.ini` in the meantime, Reset restores only the icon settings and keeps those edits.

Drives, the Windows folder and Program Files are blocked. Desktop, Documents, Downloads and similar folders ask first. Links to folders are refused; choose the real folder.

## Where it keeps its data

`%LOCALAPPDATA%\FolderPainter` holds the generated icons, the list of colored folders with their original settings, and the theme choice. **Don't delete this folder while you have colored folders**: they would lose their icons, and Reset would lose the originals.

To uninstall: reset your folders, untick the right-click option, then delete the `.exe` and that data folder.

## Good to know

- Colors show only on this PC and Windows account. Someone else opening the folder sees the normal icon.
- If you rename or move a colored folder, its color stays, but the list shows the old location as not found. Add the folder again to recolor or reset it. Reset then removes the color, but can't bring back an earlier custom icon.
- The `.exe` isn't digitally signed, so SmartScreen may warn if you download it or copy it to another PC.

## Build it

Needs the .NET 10 SDK. If `dotnet` isn't on your PATH, use `%USERPROFILE%\.dotnet\dotnet.exe`.

    dotnet test tests
    dotnet publish src/App -c Release -o publish

`src/Core` has the icon and folder logic, `src/App` the window, and `tests` the tests, which only use temporary folders.
