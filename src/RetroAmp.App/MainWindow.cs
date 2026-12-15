using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using RetroAmp.App.Audio;
using RetroAmp.App.Ui;
using RetroAmp.Core;

namespace RetroAmp.App;

/// <summary>
/// The main window: wires the deck to the engine, file/folder dialogs, drag and drop from
/// Explorer, keyboard shortcuts and the window title ("Spor - RetroAmp" like the original).
/// </summary>
public class MainWindow : Window
{
    private readonly PlaybackController _engine;
    private readonly DeckView _deck;

    public MainWindow()
    {
        Title = "RetroAmp";
        Width = 960;
        Height = 640;
        MinWidth = 480;
        MinHeight = 320;
        Background = RetroColors.Brush(RetroColors.Frame);

        // Services: store + output (with a no-device fallback) + engine + view model.
        var store = new PlaylistStore();
        IAudioOutput output;
        try
        {
            output = new WasapiOutput();
        }
        catch (Exception ex)
        {
            Diag.Log("No audio output device: " + ex.Message);
            output = new NullOutput();
        }
        _engine = new PlaybackController(output, new NaudioMetadataReader(), store);
        var vm = new MainViewModel(_engine);
        _deck = new DeckView(_engine, vm);
        _deck.OpenFiles = () =>
        {
            Diag.Log("OpenFiles requested (button/key)");
            _ = OpenFilesAsync();
        };
        _deck.OpenFolder = () =>
        {
            Diag.Log("OpenFolder requested (button/key)");
            _ = OpenFolderAsync();
        };
        // Routed drag events reach the window; attaching them to the deck as well
        // covers drops that originate over child controls.
        _deck.AddHandler(Avalonia.Input.DragDrop.DropEvent, OnDrop);
        _deck.AddHandler(Avalonia.Input.DragDrop.DragOverEvent, OnDragOver);
        _deck.TitleChanged += title =>
            Title = string.IsNullOrEmpty(title) ? "RetroAmp" : $"{title} - RetroAmp";
        Content = _deck;

        // Drag and drop from Explorer: files, folders and playlists.
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        // Winamp keys work regardless of focus.
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

        // Command-line files: add and play, like the original's ACTION_VIEW handling.
        var args = Environment.GetCommandLineArgs()
            .Skip(1)
            .Where(a => File.Exists(a))
            .ToList();
        if (args.Count > 0)
        {
            Diag.Log($"CommandLine: adding {args.Count} file(s)");
            _engine.AddPaths(args, PlaybackController.AddMode.Always);
        }

        Closed += (_, _) =>
        {
            _engine.SaveNow();
            _engine.Dispose();
        };
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_deck.HandleKey(e.Key, e.KeyModifiers))
        {
            Diag.Log($"Key handled: {e.Key} {e.KeyModifiers}");
            e.Handled = true;
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        // Explorer drops files/folders; accept anything that can carry them.
        e.DragEffects = DragDropEffects.Copy;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var paths = new List<string>();
        CollectPaths(e.DataTransfer.Items, paths);
        Diag.Log($"Drop: {e.DataTransfer.Items.Count} item(s), {paths.Count} path(s): {string.Join("; ", paths)}");
        if (paths.Count == 0)
        {
            Diag.Log("Drop: no usable paths in the drop data");
            return;
        }

        var files = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) _engine.AddFolder(path);
            else if (File.Exists(path)) files.Add(path);
        }
        if (files.Count > 0)
        {
            Diag.Log($"Drop: adding {files.Count} file(s)");
            _engine.AddPaths(files, PlaybackController.AddMode.IfStopped);
        }
    }

    /// <summary>
    /// Collects local paths from the drop items: storage items (files/folders), plain path strings
    /// and uri-list text.
    /// </summary>
    private static void CollectPaths(System.Collections.IEnumerable items, List<string> paths)
    {
        foreach (var item in items)
        {
            switch (item)
            {
                case Avalonia.Platform.Storage.IStorageItem storage:
                    if (storage.Path is { IsFile: true } uri) paths.Add(uri.LocalPath);
                    break;
                case string text:
                    AddTextPaths(text, paths);
                    break;
                case System.Collections.IEnumerable nested when item is not string:
                    CollectPaths(nested, paths);
                    break;
            }
        }
    }

    private static void AddTextPaths(string text, List<string> paths)
    {
        foreach (var line in text.Split('\n'))
        {
            var t = line.Trim();
            if (t.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(t, UriKind.Absolute, out var uri) && uri.IsFile)
                    paths.Add(uri.LocalPath);
            }
            else if (t.Length > 0 && (File.Exists(t) || Directory.Exists(t)))
            {
                paths.Add(t);
            }
        }
    }

    private async System.Threading.Tasks.Task OpenFilesAsync()
    {
        Diag.Log("OpenFilesAsync: opening file picker");
        try
        {
            var audioFilter = new FilePickerFileType("Lydfiler")
            {
                Patterns = AudioFormats.Extensions.Select(e => "*." + e).ToArray(),
            };
            var listFilter = new FilePickerFileType("Spillelister")
            {
                Patterns = new[] { "*.m3u", "*.m3u8" },
            };
            var allFilter = new FilePickerFileType("Alle filer") { Patterns = new[] { "*" } };
            var result = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = StringsDlg.AddFiles,
                AllowMultiple = true,
                FileTypeFilter = new[] { audioFilter, listFilter, allFilter },
            });
            var paths = result
                .Select(item => item.Path is { IsFile: true } p ? p.LocalPath : item.Path?.ToString())
                .Where(p => !string.IsNullOrEmpty(p))
                .Cast<string>()
                .ToList();
            Diag.Log($"OpenFiles: {paths.Count} selected: {string.Join("; ", paths)}");
            if (paths.Count > 0) _engine.AddPaths(paths, PlaybackController.AddMode.IfStopped);
        }
        catch (Exception ex)
        {
            Diag.Log("OpenFiles failed: " + ex);
        }
    }

    private async System.Threading.Tasks.Task OpenFolderAsync()
    {
        Diag.Log("OpenFolderAsync: opening folder picker");
        try
        {
            var result = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = StringsDlg.AddFolder,
                AllowMultiple = true,
            });
            Diag.Log($"OpenFolder: {result.Count} selected");
            foreach (var folder in result)
            {
                if (folder.Path is { IsFile: false } p)
                {
                    Diag.Log($"OpenFolder: adding {p.LocalPath}");
                    _engine.AddFolder(p.LocalPath);
                }
            }
        }
        catch (Exception ex)
        {
            Diag.Log("OpenFolder failed: " + ex);
        }
    }
}

/// <summary>Dialog titles (Norwegian, like the original's picker labels).</summary>
internal static class StringsDlg
{
    public const string AddFiles = "Legg til lydfiler";
    public const string AddFolder = "Velg mappe med musikk";
}
