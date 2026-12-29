# DotFileExplorer

DotFileExplorer is a desktop file manager for Windows, macOS, and Linux built with Avalonia and .NET 10. Browse folders in tabs, pin frequently used locations, and search across folders by name. The interface is available in English and Turkish.

## Download and run

Choose the package for your system from [GitHub Releases](https://github.com/ugurozturk/DotFileExplorer/releases). Each package includes the .NET runtime.

| Platform | Package | How to run |
| --- | --- | --- |
| Windows x64 | `DotFileExplorer-win-x64.exe` | Run the executable directly. |
| macOS Apple Silicon | `DotFileExplorer-osx-arm64.dmg` | Open the disk image and drag DotFileExplorer to Applications. |
| macOS Intel | `DotFileExplorer-osx-x64.dmg` | Open the disk image and drag DotFileExplorer to Applications. |
| Linux x64 | `DotFileExplorer-linux-x64.tar.gz` | Extract the archive and run `./DotFileExplorer` from the extracted folder. |

The Windows executable is unsigned. The macOS app uses an ad hoc signature and lacks Apple notarization, so macOS may block it on first launch.

## Working with files

- To see dotfiles such as `.gitignore`, enable **Show hidden files and folders** in **Settings**.
- Select multiple files and press **F2** to rename them in a batch.
- Create ZIP and 7z archives. Browse ZIP, 7z, and RAR archives and extract individual entries or the entire archive.

## Search by name

1. Open **Settings → Indexing** and enable **Index file and folder names**.
2. Add the folders you want to search and save your settings. The indexer includes subfolders automatically.
3. Press **Ctrl+F** (**Cmd+F** on macOS) to search across all indexed folders.

Search returns up to 100 results, with names that start with your query listed first. One or two characters match only the start of a name. With three or more characters, you can match text anywhere in the name. For example, `gi` matches `gitconfig`, while `git` also matches `.gitignore` when hidden files are visible.

The indexer keeps running after you close the app. It stores names, paths, types, and hidden status in a local SQLite database, including entries hidden from view. It skips file contents. See the [indexing guide](src/Indexing/README.md) for details in Turkish.

## Keyboard shortcuts

| Action | Windows and Linux | macOS |
| --- | --- | --- |
| Open a tab | Ctrl+T | Cmd+T |
| Close the active tab | Ctrl+W | Cmd+W |
| Next / previous tab | Ctrl+Tab / Ctrl+Shift+Tab | Ctrl+Tab / Ctrl+Shift+Tab |
| Back / forward | Alt+← / Alt+→ | Cmd+← / Cmd+→ |
| Refresh | F5 | F5 |
| Rename selection | F2 | F2 |
| Search indexed folders | Ctrl+F | Cmd+F |

## Build from source

Install the .NET SDK specified in [global.json](global.json) (10.0.404 or a later patch in the 10.0.4xx feature band). From the repository root, run:

```sh
dotnet build DotFileExplorer.slnx
dotnet test DotFileExplorer.slnx
dotnet run --project src/Desktop/DotFileExplorer.csproj
```

For packaging and publishing instructions in Turkish, see [RELEASING.md](RELEASING.md).

## License

DotFileExplorer uses the [MIT License](LICENSE). See [ARCHIVE-NOTICES.txt](ARCHIVE-NOTICES.txt) for third-party archive library notices.
