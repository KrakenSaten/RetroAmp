using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RetroAmp.App.Audio;
using RetroAmp.App.Interop;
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
    private MediaKeysInterceptor? _mediaKeys;
    private TrayIcon? _tray;
    private Avalonia.Media.Imaging.Bitmap? _iconBitmap;

    public MainWindow()
    {
        Diag.Stage("mainwindow-ctor-start");
        Title = "RetroAmp";
        Width = 960;
        Height = 640;
        MinWidth = 480;
        MinHeight = 320;
        Background = RetroColors.Brush(RetroColors.Frame);
        var iconBmp = LoadIconBitmap();
        if (iconBmp != null) Icon = new WindowIcon(iconBmp);

        // Services: store + output (with a no-device fallback) + engine + view model.
        var store = new PlaylistStore();
        IAudioOutput output;
        bool noAudioDevice = false;
        try
        {
            output = new WasapiOutput();
        }
        catch (Exception ex)
        {
            Diag.Log("No audio output device: " + ex.Message);
            output = new NullOutput();
            noAudioDevice = true;
        }
        _engine = new PlaybackController(output, new NaudioMetadataReader(), store);
        // m9: surface the missing-device condition once. NullOutput.Open is a no-op, so playback
        // does not walk the playlist flashing a per-track error; the LCD shows this until
        // MessageUntil (generous duration so it is still visible after the window opens).
        if (noAudioDevice) _engine.ShowMessage(Strings.MsgNoAudioDevice, 6000);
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
        _deck.ImportPresetFiles = () =>
        {
            Diag.Log("ImportPresetFiles requested (menu)");
            _ = ImportPresetFilesAsync();
        };
        _deck.ImportPresetFolder = () =>
        {
            Diag.Log("ImportPresetFolder requested (menu)");
            _ = ImportPresetFolderAsync();
        };
        _deck.TitleChanged += title =>
            Title = string.IsNullOrEmpty(title) ? "RetroAmp" : $"{title} - RetroAmp";
        Content = _deck;
        Diag.Stage("services-ready");

        // Drag and drop from Explorer: files, folders and playlists. Avalonia only raises
        // drag events on elements that allow drops (DragDropDevice hit-tests and requires
        // AllowDrop on the first Interactive ancestor); the flag is inherited, so setting it
        // on the window covers the whole deck. DragOver accepts the drop; OnDrop extracts
        // the paths (see CollectPaths).
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        // Winamp keys work regardless of focus.
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

        // Media keys (play/pause/next/prev/stop) arrive as WM_APPCOMMAND on the HWND, not as key
        // events, so they need a window-proc subclass (attached once the platform handle exists).
        // The system-tray icon is attached at the same point (platform is ready after Opened).
        Opened += (_, _) => { Diag.Stage("window-opened"); HookMediaKeys(vm); HookTray(vm); };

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
            DisposeMediaKeys();
            if (_tray != null) { _tray.Dispose(); _tray = null; }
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

    /// <summary>Subclasses the window HWND to receive media-key WM_APPCOMMAND messages.</summary>
    private void HookMediaKeys(MainViewModel vm)
    {
        if (_mediaKeys != null) return;
        var handle = TryGetPlatformHandle();
        if (handle == null || handle.Handle == IntPtr.Zero) return;
        try
        {
            _mediaKeys = new MediaKeysInterceptor(handle.Handle);
            // The window proc runs on the UI thread; defer the engine call until message handling ends.
            _mediaKeys.AppCommand += command => Dispatcher.UIThread.Post(() => HandleMediaCommand(command, vm));
        }
        catch (Exception ex)
        {
            Diag.Log("Media key hook failed: " + ex.Message);
            _mediaKeys = null;
        }
    }

    private void HandleMediaCommand(int command, MainViewModel vm)
    {
        switch (command)
        {
            case MediaKeysInterceptor.AppCommandMediaPlayPause:
                if (vm.Engine.State.PlayState == PlayState.Stopped) vm.Engine.PlayPressed(vm.FocusIndex());
                else vm.Engine.TogglePause();
                break;
            case MediaKeysInterceptor.AppCommandMediaNextTrack:
                vm.Engine.Next(false);
                break;
            case MediaKeysInterceptor.AppCommandMediaPreviousTrack:
                vm.Engine.Prev();
                break;
            case MediaKeysInterceptor.AppCommandMediaStop:
                vm.Engine.Stop();
                break;
        }
    }

    private void DisposeMediaKeys()
    {
        if (_mediaKeys == null) return;
        _mediaKeys.Dispose();
        _mediaKeys = null;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        // Accept the drop: Explorer files/folders are copied into the playlist.
        e.DragEffects = DragDropEffects.Copy;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        try
        {
            var paths = CollectPaths(e.DataTransfer);
            Diag.Log($"Drop: {paths.Count} path(s): {string.Join("; ", paths)}");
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
        catch (Exception ex)
        {
            Diag.Log("Drop failed: " + ex);
        }
    }

    /// <summary>
    /// Extracts local filesystem paths from a drop. Avalonia surfaces Explorer's file and folder
    /// items (CF_HDROP, or shell virtual files) as DataTransferItem wrappers around IStorageItem,
    /// so the paths must be read through the typed DataFormat.File accessor (TryGetFiles) —
    /// type-testing the wrapper itself never matches. The same ProjectStoragePath projection the
    /// pickers use keeps file and folder URIs consistent; a text fallback covers sources that
    /// place file:// URIs on the text format instead.
    /// </summary>
    private static List<string> CollectPaths(IDataTransfer dataTransfer)
    {
        var paths = new List<string>();
        IStorageItem[]? dropped = dataTransfer.TryGetFiles();
        if (dropped != null)
        {
            foreach (var item in dropped)
            {
                var path = MediaLibrary.ProjectStoragePath(item.Path);
                if (!string.IsNullOrEmpty(path)) paths.Add(path);
            }
        }
        if (paths.Count == 0)
        {
            var text = dataTransfer.TryGetText();
            if (!string.IsNullOrEmpty(text)) AddTextPaths(text, paths);
        }
        return paths;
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
                .Select(item => MediaLibrary.ProjectStoragePath(item.Path))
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
                // The folder picker only returns folders. Uri.IsFile is a scheme check (true for
                // every file:// URI, folders included), so the path is accepted unconditionally.
                var localPath = MediaLibrary.ProjectStoragePath(folder.Path);
                if (localPath != null)
                {
                    Diag.Log($"OpenFolder: adding {localPath}");
                    _engine.AddFolder(localPath);
                }
            }
        }
        catch (Exception ex)
        {
            Diag.Log("OpenFolder failed: " + ex);
        }
    }

    /// <summary>
    /// WP D: import individual MilkDrop presets (*.milk) into the user preset directory, rescan
    /// the pool and select the last imported preset. Source files are never modified.
    /// </summary>
    private async System.Threading.Tasks.Task ImportPresetFilesAsync()
    {
        try
        {
            var milkFilter = new FilePickerFileType("MilkDrop-presets") { Patterns = new[] { "*.milk" } };
            var allFilter = new FilePickerFileType("Alle filer") { Patterns = new[] { "*" } };
            var result = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = StringsDlg.ImportPresets,
                AllowMultiple = true,
                FileTypeFilter = new[] { milkFilter, allFilter },
            });
            var paths = result
                .Select(item => MediaLibrary.ProjectStoragePath(item.Path))
                .Where(p => !string.IsNullOrEmpty(p))
                .Cast<string>()
                .ToList();
            Diag.Log($"ImportPresets: {paths.Count} selected: {string.Join("; ", paths)}");
            int? lastIndex = null;
            int imported = 0;
            foreach (var path in paths)
            {
                var importedPreset = MilkDropPresetPool.ImportFile(
                    path, MilkDropPresetPool.BundledDirectory, MilkDropPresetPool.UserPresetDirectory);
                if (importedPreset == null)
                {
                    Diag.Log($"ImportPresets: rejected {path}");
                    continue;
                }
                imported++;
                if (importedPreset.Value.Index is int idx) lastIndex = idx;
            }
            if (imported == 0) return;
            Diag.Log($"ImportPresets: {imported} imported");
            ApplyPresetImport(lastIndex);
        }
        catch (Exception ex)
        {
            Diag.Log("ImportPresets failed: " + ex);
        }
    }

    /// <summary>
    /// WP D: import a whole folder of MilkDrop presets (*.milk) the same way as individual files.
    /// </summary>
    private async System.Threading.Tasks.Task ImportPresetFolderAsync()
    {
        try
        {
            var result = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = StringsDlg.ImportPresetFolder,
                AllowMultiple = false,
            });
            if (result.Count == 0) return;
            var localPath = MediaLibrary.ProjectStoragePath(result[0].Path);
            Diag.Log($"ImportPresetFolder: {localPath}");
            if (localPath == null) return;
            var imported = MilkDropPresetPool.ImportDirectory(
                localPath, MilkDropPresetPool.BundledDirectory, MilkDropPresetPool.UserPresetDirectory);
            if (imported == null)
            {
                Diag.Log("ImportPresetFolder: no *.milk files accepted");
                return;
            }
            Diag.Log($"ImportPresetFolder: {imported.Value.Indices.Count} imported");
            ApplyPresetImport(imported.Value.Indices.Count > 0 ? imported.Value.Indices[0] : null);
        }
        catch (Exception ex)
        {
            Diag.Log("ImportPresetFolder failed: " + ex);
        }
    }

    /// <summary>
    /// Makes a freshly imported preset live: rescans the engine's pool, selects the imported
    /// index and persists it. Works whether or not MILKDROP is the active mode.
    /// </summary>
    private void ApplyPresetImport(int? selectIndex)
    {
        _deck.RefreshMilkDropPresets(selectIndex);
        if (selectIndex is int i) _engine.SetVisPreset(i);
    }

    /// <summary>
    /// Loads the embedded app icon once (shared by the window and tray icons). Falls back to no
    /// icon (the exe's ApplicationIcon still applies in Explorer) if the resource is missing.
    /// </summary>
    private Avalonia.Media.Imaging.Bitmap? LoadIconBitmap()
    {
        if (_iconBitmap != null) return _iconBitmap;
        try
        {
            using var s = typeof(MainWindow).Assembly.GetManifestResourceStream("retroamp.png");
            if (s == null) return null;
            var bytes = new byte[s.Length];
            s.ReadExactly(bytes);
            _iconBitmap = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(bytes));
            return _iconBitmap;
        }
        catch (Exception ex)
        {
            Diag.Log("Icon load failed: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Shows a system-tray icon (best effort): app icon + tooltip, a right-click menu with the
    /// transport controls and exit, and left-click to restore the window. Wrapped in try/catch so
    /// a tray failure never blocks startup.
    /// </summary>
    private void HookTray(MainViewModel vm)
    {
        if (_tray != null) return;
        try
        {
            _tray = new TrayIcon();
            if (LoadIconBitmap() is { } bmp) _tray.Icon = new WindowIcon(bmp);
            _tray.ToolTipText = "RetroAmp";
            _tray.Menu = BuildTrayMenu(vm);
            _tray.Clicked += (_, _) => RestoreFromTray();
            _tray.IsVisible = true; // attaching happens when the tray becomes visible
        }
        catch (Exception ex)
        {
            Diag.Log("Tray icon failed: " + ex.Message);
            _tray = null;
        }
    }

    private NativeMenu BuildTrayMenu(MainViewModel vm)
    {
        // Norwegian labels; the transport words match the deck buttons, the rest are Windows-only.
        NativeMenu menu = new();
        void Add(string header, Action action)
        {
            var item = new NativeMenuItem(header);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Vis RetroAmp", RestoreFromTray);
        Add("Avspill/Pause", () =>
        {
            if (vm.Engine.State.PlayState == PlayState.Stopped) vm.Engine.PlayPressed(vm.FocusIndex());
            else vm.Engine.TogglePause();
        });
        Add("Forrige", () => vm.Engine.Prev());
        Add("Neste", () => vm.Engine.Next(false));
        Add("Stopp", () => vm.Engine.Stop());
        Add("Avslutt", Close);
        return menu;
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }
}

/// <summary>Dialog titles (Norwegian, like the original's picker labels).</summary>
internal static class StringsDlg
{
    public const string AddFiles = "Legg til lydfiler";
    public const string AddFolder = "Velg mappe med musikk";
    public const string ImportPresets = "Importer MilkDrop-presets";
    public const string ImportPresetFolder = "Velg mappe med MilkDrop-presets";
}
