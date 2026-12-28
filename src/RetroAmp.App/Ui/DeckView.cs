using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RetroAmp.Core;

namespace RetroAmp.App.Ui;

/// <summary>
/// The complete player deck, ported from the Android reference's RetroAmpScreen: title strip, LCD,
/// visualiser, seek, transport, toggles, playlist, bottom bar and the compact player variant.
/// Layout switches the same way as the original (wide / tall / compact), and the visualiser can be
/// expanded to fill the window.
/// </summary>
public sealed class DeckView : Panel
{
    public PlaybackController Engine { get; }
    public MainViewModel Vm { get; }
    public event Action<string?>? TitleChanged;

    /// <summary>Set by the host window (file dialogs).</summary>
    public Action? OpenFiles { get; set; }
    public Action? OpenFolder { get; set; }

    /// <summary>Set by the host window (MilkDrop preset import dialogs, WP D).</summary>
    public Action? ImportPresetFiles { get; set; }
    public Action? ImportPresetFolder { get; set; }

    private readonly KeyboardShortcuts _shortcuts;
    private readonly DispatcherTimer _ticker;
    private long _tickerValue;

    // Components (created once, re-arranged per layout like the Compose original).
    private readonly TitleStrip _title = new();
    private readonly LcdDisplay _lcd;
    private readonly VisualizerPanel _vis;
    private readonly RetroSlider _seek;
    private readonly RetroButton _btnPrev;
    private readonly RetroButton _btnPlay;
    private readonly RetroButton _btnStop;
    private readonly RetroButton _btnNext;
    private readonly RetroButton _btnEject;
    private readonly TransportGlyph _playGlyph = new();
    private readonly RetroButton _btnShuffle;
    private readonly RetroButton _btnRepeat;
    private readonly PlaylistView _playlist;
    private readonly RetroButton _btnAddFile;
    private readonly RetroButton _btnAddFolder;
    private readonly RetroButton _btnRemove;
    private readonly RetroButton _btnClear;
    private readonly RetroSlider _volume;
    private readonly RetroButton _btnList;
    private readonly RetroButton _btnShuffleC;
    private readonly RetroButton _btnRepeatC;
    private readonly RetroButton _btnVisC;
    private readonly RetroButton _btnMenu;
    private readonly RetroButton _btnVisPrev;
    private readonly RetroButton _btnVisNext;
    private readonly RetroButton _btnVisAuto;
    private readonly RetroButton _btnVisClose;
    private readonly TextBlock _visName = new();
    private readonly Border _visNameField;
    private readonly RetroButton _btnVisMode;
    private readonly PanelGlyph _volumeIcon = new() { Icon = PanelIcon.Volume, GlyphColor = RetroColors.Text, Width = 14, Height = 11 };
    private readonly ContextMenuOverlay _menu = new();

    private bool _visExpanded;
    private bool _showList;
    // Seek-knob hold: while an async (MP3-path) seek is landing, the knob holds the committed
    // target instead of snapping back to the old track's live position — PositionMs still
    // reports the old track until the chain installs the new position, and snapping back and
    // jumping forward reads as a broken slider. Released when the position lands, the track
    // changes, playback stops, or a safety timeout expires.
    private double? _seekHold;
    private long _seekHoldSerial = -1;
    private long _seekHoldUntil;

    public DeckView(PlaybackController engine, MainViewModel vm)
    {
        Engine = engine;
        Vm = vm;
        ClipToBounds = true;

        _lcd = new LcdDisplay
        {
            Engine = engine,
            Ticker = () => _tickerValue,
            OnWheelVolume = delta => engine.ChangeVolume((float)delta),
        };
        _vis = new VisualizerPanel { OnTap = ToggleVisExpanded };
        _vis.InitAnalyzer(engine);
        // Built after _vis exists: the preset shortcuts route through the panel.
        _shortcuts = new KeyboardShortcuts(vm, () => OpenFiles?.Invoke(), () => OpenFolder?.Invoke(),
            delta => _vis.StepPreset(delta), () => _vis.RandomPreset());

        _seek = new RetroSlider
        {
            Fill = RetroColors.Brush(RetroColors.SeekFill),
            ValueFunc = () =>
            {
                if (_seekHold is double held)
                {
                    long pos = engine.PositionMs();
                    long? total = engine.DurationMs();
                    bool landed = total is > 0 && Math.Abs(pos - held * total.Value) < 750;
                    bool stale = engine.State.PlaySerial != _seekHoldSerial
                        || engine.State.PlayState == PlayState.Stopped;
                    if (landed || stale || Environment.TickCount64 > _seekHoldUntil) _seekHold = null;
                    else return (float)held;
                }
                long p = engine.PositionMs();
                long? t = engine.DurationMs();
                return t is > 0 ? (float)(p / (double)t.Value) : 0f;
            },
            OnScrub = f => engine.SeekMessage(f),
            OnCommit = f =>
            {
                _seekHold = f;
                _seekHoldSerial = engine.State.PlaySerial;
                _seekHoldUntil = Environment.TickCount64 + 3000;
                engine.SeekToFraction(f);
            },
        };

        _btnPrev = MakeButton(() => engine.Prev());
        _btnPrev.ContentControl = new TransportGlyph { Icon = TransportIcon.Prev };
        _btnPlay = MakeButton(() =>
        {
            // Toggle play/pause — the same semantics as the glyph, Space, the media keys and the
            // tray menu: start when stopped, pause/resume otherwise. False = empty playlist.
            if (!engine.PlayPausePressed(Vm.FocusIndex())) OpenFiles?.Invoke();
        }, accent: RetroColors.Brush(RetroColors.Amber));
        _btnPlay.ContentControl = _playGlyph;
        _btnStop = MakeButton(() => engine.Stop());
        _btnStop.ContentControl = new TransportGlyph { Icon = TransportIcon.Stop };
        _btnNext = MakeButton(() => engine.Next(false));
        _btnNext.ContentControl = new TransportGlyph { Icon = TransportIcon.Next };
        _btnEject = MakeButton(() => OpenFiles?.Invoke());
        _btnEject.ContentControl = new TransportGlyph { Icon = TransportIcon.Eject };

        _btnShuffle = MakeButton(() => engine.ToggleShuffle(), toggle: true, visual: Dims.ButtonVisual);
        _btnShuffle.ContentControl = Label(Strings.BtnShuffle, Dims.LabelSize);
        _btnRepeat = MakeButton(() => engine.ToggleRepeat(), toggle: true, visual: Dims.ButtonVisual);
        _btnRepeat.ContentControl = Label(Strings.BtnRepeat, Dims.LabelSize);

        _playlist = new PlaylistView { Vm = vm };
        // PlaylistView reports positions local to itself; the menu is positioned in deck
        // coordinates, so add the playlist's offset within the deck.
        _playlist.ContextMenuRequested += (index, pos) => OpenMenu(index, pos + _playlist.Bounds.Position);
        vm.SelectionChanged += () =>
        {
            _playlist.InvalidateVisual();
            if (vm.Cursor != null) _playlist.ScrollToIndex(IndexOf(vm.Cursor));
        };

        _btnAddFile = MakeButton(() => OpenFiles?.Invoke(), visual: Dims.ButtonVisual);
        _btnAddFile.ContentControl = Label(Strings.BtnAddFile);
        _btnAddFolder = MakeButton(() => OpenFolder?.Invoke(), visual: Dims.ButtonVisual);
        _btnAddFolder.ContentControl = Label(Strings.BtnAddFolder);
        _btnRemove = MakeButton(() => Vm.RemoveSelected(), visual: Dims.ButtonVisual);
        _btnRemove.ContentControl = Label(Strings.BtnRemove);
        _btnClear = MakeButton(() => Vm.ClearPlaylist(), visual: Dims.ButtonVisual);
        _btnClear.ContentControl = Label(Strings.BtnClear);

        _volume = new RetroSlider
        {
            Fill = RetroColors.Brush(RetroColors.VolumeFill),
            ValueFunc = () => engine.State.Volume,
            // m4: scrub updates the live volume without a per-move settings write; commit persists.
            OnScrub = f => engine.SetVolume(f, true, persist: false),
            OnCommit = f => engine.SetVolume(f, true),
        };

        _btnList = MakeButton(() => { _showList = !_showList; RelayoutDeck(); }, toggle: true, visual: Dims.ButtonVisual);
        _btnList.ContentControl = GlyphText(PanelIcon.List, Strings.BtnPlaylist);
        _btnShuffleC = MakeButton(() => engine.ToggleShuffle(), toggle: true, visual: Dims.ButtonVisual);
        _btnShuffleC.ContentControl = new PanelGlyph { Icon = PanelIcon.Shuffle, Width = 13, Height = 11 };
        _btnRepeatC = MakeButton(() => engine.ToggleRepeat(), toggle: true, visual: Dims.ButtonVisual);
        _btnRepeatC.ContentControl = new PanelGlyph { Icon = PanelIcon.Repeat, Width = 13, Height = 11 };
        _btnVisC = MakeButton(ToggleVisExpanded, toggle: true, accent: RetroColors.Brush(RetroColors.Cyan), visual: Dims.ButtonVisual);
        _btnVisC.ContentControl = new PanelGlyph { Icon = PanelIcon.Vis, Width = 12, Height = 11 };
        // The menu button lives in the bottom compact strip; open the menu above it (not at a
        // fixed top-right point, which detached the menu from the button in the compact layout).
        // _btnMenu is assigned here before any click can fire, so the null-forgiving is safe.
        _btnMenu = MakeButton(() => OpenMenu(-1, _btnMenu!.Bounds.Position, _btnMenu!.Bounds), visual: Dims.ButtonVisual);
        _btnMenu.ContentControl = new PanelGlyph { Icon = PanelIcon.Menu, Width = 11, Height = 11 };

        // Vis bar (expanded mode): in MILKDROP the arrows step through presets (Android
        // reference behaviour); in the other modes they cycle the visualization modes.
        _btnVisPrev = MakeButton(() => StepVis(-1), visual: Dims.ButtonVisual);
        _btnVisPrev.ContentControl = new PanelGlyph { Icon = PanelIcon.Left, Width = 9, Height = 11 };
        _btnVisNext = MakeButton(() => StepVis(1), visual: Dims.ButtonVisual);
        _btnVisNext.ContentControl = new PanelGlyph { Icon = PanelIcon.Right, Width = 9, Height = 11 };
        _btnVisAuto = MakeButton(() => engine.ToggleVisAuto(), toggle: true, accent: RetroColors.Brush(RetroColors.Cyan), visual: Dims.ButtonVisual);
        _btnVisAuto.ContentControl = Label("AUTO", 9);
        _btnVisClose = MakeButton(ToggleVisExpanded, visual: Dims.ButtonVisual);
        _btnVisClose.ContentControl = new PanelGlyph { Icon = PanelIcon.Close, Width = 10, Height = 10 };
        _btnVisMode = MakeButton(engine.CycleVisMode, visual: Dims.ButtonVisual);
        _btnVisMode.ContentControl = Label("MODUS", 9);
        _visName.Text = Strings.VisModes[0];
        _visName.FontSize = 11;
        _visName.FontFamily = new FontFamily("Consolas");
        _visName.FontWeight = FontWeight.Bold;
        _visName.Foreground = RetroColors.Brush(RetroColors.Lcd);
        _visName.HorizontalAlignment = HorizontalAlignment.Center;
        _visName.VerticalAlignment = VerticalAlignment.Center;
        _visNameField = new Border
        {
            CornerRadius = new CornerRadius(5),
            Background = RetroColors.Brush(Color.Parse("#07130B")),
            BorderBrush = RetroColors.Brush(RetroColors.Lcd, 0.12),
            BorderThickness = new Thickness(1),
            Child = _visName,
        };

        AddChildren();

        _ticker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _ticker.Tick += (_, _) =>
        {
            _tickerValue = Environment.TickCount64;
            SyncVisName(); // the engine loads presets asynchronously; converge the name field
            _lcd.InvalidateVisual();
        };

        engine.StateChanged += OnEngineStateChanged;
        engine.NowPlayingChanged += OnNowPlayingChanged;
        OnEngineStateChanged(engine.State);
    }

    private void AddChildren()
    {
        Children.Add(_title);
        Children.Add(_lcd);
        Children.Add(_vis);
        Children.Add(_seek);
        foreach (var b in new[] { _btnPrev, _btnPlay, _btnStop, _btnNext, _btnEject, _btnShuffle, _btnRepeat })
            Children.Add(b);
        Children.Add(_playlist);
        foreach (var b in new[] { _btnAddFile, _btnAddFolder, _btnRemove, _btnClear, _btnList, _btnShuffleC, _btnRepeatC, _btnVisC, _btnMenu, _btnVisPrev, _btnVisNext, _btnVisAuto, _btnVisClose, _btnVisMode })
            Children.Add(b);
        Children.Add(_volume);
        Children.Add(_volumeIcon);
        Children.Add(_visNameField);
        Children.Add(_menu); // last: the context menu draws on top
    }

    private static RetroButton MakeButton(Action onClick, bool toggle = false, IBrush? accent = null, double visual = Dims.TransportVisual)
    {
        var b = new RetroButton { VisualHeight = visual, IsToggle = toggle };
        if (accent != null) b.Accent = accent;
        b.Clicked += onClick;
        return b;
    }

    private static TextBlock Label(string text, double size = Dims.LabelSize) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = FontWeight.SemiBold,
        FontFamily = new FontFamily("Segoe UI"),
        Foreground = RetroColors.Brush(RetroColors.Text),
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static StackPanel GlyphText(PanelIcon icon, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        sp.Children.Add(new PanelGlyph { Icon = icon, GlyphColor = RetroColors.Text, Width = 12, Height = 10, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = Dims.LabelSize,
            FontWeight = FontWeight.SemiBold,
            FontFamily = new FontFamily("Segoe UI"),
            Foreground = RetroColors.Brush(RetroColors.Text),
            VerticalAlignment = VerticalAlignment.Center,
        });
        return sp;
    }

    private int IndexOf(long? id)
    {
        if (id == null) return -1;
        var tracks = Engine.State.Tracks;
        for (int i = 0; i < tracks.Count; i++) if (tracks[i].Id == id) return i;
        return -1;
    }

    private void ToggleVisExpanded()
    {
        _visExpanded = !_visExpanded;
        RelayoutDeck();
        SyncState();
    }

    /// <summary>Marks the deck for a full re-layout and redraw. The expand/collapse and
    /// list-mode flags change how <see cref="ArrangeOverride"/> positions the controls — not
    /// the deck's size — so a render-only invalidation leaves the stale arrangement on screen
    /// (and stale bounds steal clicks) until an unrelated resize happens to re-arrange. The
    /// deck is the window's content: its ArrangeOverride only re-runs when the window re-arranges
    /// it, and a self-invalidation on the deck (measure/arrange/visual) is not picked up by the
    /// layout pass — the same as how a window resize re-arranges it — so the top level is
    /// invalidated as well.</summary>
    private void RelayoutDeck()
    {
        InvalidateMeasure();
        InvalidateArrange();
        if (TopLevel.GetTopLevel(this) is { } top)
        {
            top.InvalidateMeasure();
            top.InvalidateArrange();
        }
        InvalidateVisual();
    }

    private void OnEngineStateChanged(EngineState state)
    {
        _tickerValue = Environment.TickCount64;
        SyncState();
        // Ticker rate mirrors the original: fast while playing or when the list is empty,
        // slow while paused, very slow when stopped.
        _ticker.Interval = state.PlayState switch
        {
            PlayState.Playing or PlayState.Stopped when state.Tracks.Count == 0 => TimeSpan.FromMilliseconds(33),
            PlayState.Playing => TimeSpan.FromMilliseconds(33),
            PlayState.Paused => TimeSpan.FromMilliseconds(250),
            _ => TimeSpan.FromMilliseconds(500),
        };
    }

    private void OnNowPlayingChanged(NowPlaying? info)
    {
        _lcd.Info = info;
        _lcd.InvalidateVisual();
        SyncState();
    }

    /// <summary>Push the current state into all components and redraw.</summary>
    private void SyncState()
    {
        var state = Engine.State;
        _lcd.State = state;
        _vis.State = state;
        _playlist.State = state;
        _title.Power = state.PlayState == PlayState.Playing;

        // Transport glyph reflects the play state.
        switch (state.PlayState)
        {
            case PlayState.Playing:
                _playGlyph.Icon = TransportIcon.Pause;
                _playGlyph.GlyphColor = RetroColors.Lcd;
                _playGlyph.Glow = true;
                break;
            case PlayState.Paused:
                _playGlyph.Icon = TransportIcon.Play;
                _playGlyph.GlyphColor = RetroColors.Amber;
                _playGlyph.Glow = true;
                break;
            default:
                _playGlyph.Icon = TransportIcon.Play;
                _playGlyph.GlyphColor = RetroColors.Text;
                _playGlyph.Glow = false;
                break;
        }
        _btnStop.IsEnabled = state.PlayState != PlayState.Stopped;
        _btnRemove.IsEnabled = state.Tracks.Count > 0;
        _btnClear.IsEnabled = state.Tracks.Count > 0;
        _btnShuffle.IsChecked = state.Shuffle;
        _btnRepeat.IsChecked = state.Repeat;
        _btnShuffleC.IsChecked = state.Shuffle;
        _btnRepeatC.IsChecked = state.Repeat;
        _btnList.IsChecked = _showList;
        _btnVisC.IsChecked = state.PlayState == PlayState.Playing || _visExpanded;
        // AUTO toggle: preset modes only (MilkDrop presets, Crystal Nexus variants), checked while
        // automatic rotation is on (Android parity).
        bool presetMode = Settings.IsPresetMode(state.VisMode);
        _btnVisAuto.IsEnabled = presetMode;
        _btnVisAuto.IsChecked = presetMode && state.VisAuto;

        long totalMs = state.Tracks.Where(t => t.DurationMs != null).Sum(t => t.DurationMs!.Value);
        _playlist.InfoText = state.Tracks.Count == 0 ? ""
            : Strings.InfoTracks(state.Tracks.Count, TrackInfo.FormatTime(totalMs), state.Queue.Count > 0 ? $" +{state.Queue.Count}" : "");

        SyncVisName();

        TitleChanged?.Invoke(state.CurrentTrack?.Title);

        _ticker.Start();
        _lcd.InvalidateVisual();
        _vis.InvalidateVisual();
        _playlist.InvalidateVisual();
        _vis.UpdateLoop();
        _playlist.ScrollToCurrent();
        _seek.InvalidateVisual();
        _volume.InvalidateVisual();
    }

    /// <summary>The vis-bar name field shows the mode name — or, in a preset mode (MILKDROP,
    /// CRYSTAL NEXUS), the current preset/variant's name (uppercased like the Android reference;
    /// the mode name until one is loaded). Called from SyncState and the ticker so async engine
    /// loads converge.</summary>
    private void SyncVisName()
    {
        int mode = Math.Clamp(Engine.State.VisMode, 0, Strings.VisModes.Length - 1);
        string text = Strings.VisModes[mode];
        if (Settings.IsPresetMode(mode))
        {
            string preset = _vis.PresetDisplayName;
            if (preset.Length > 0) text = preset.ToUpperInvariant();
        }
        if (_visName.Text != text) _visName.Text = text;
    }

    /// <summary>Vis-bar arrows: step presets/variants in preset modes, cycle modes otherwise
    /// (Android parity).</summary>
    private void StepVis(int delta)
    {
        if (Settings.IsPresetMode(Engine.State.VisMode)) _vis.StepPreset(delta);
        else Engine.CycleVisMode();
    }

    /// <summary>Refresh the MilkDrop preset pool after a user import and optionally select the
    /// imported preset (the host window calls this after the import dialogs).</summary>
    public void RefreshMilkDropPresets(int? selectIndex = null) => _vis.RefreshPresets(selectIndex);

    // ---------- Layout ----------

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(availableSize);
        return availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double w = finalSize.Width, h = finalSize.Height;
        double padX = 6;
        // The wide layout needs room for both panes; below that band the tall/compact layouts
        // take over. (A too-narrow right pane used to crush the bottom-bar text buttons.)
        bool wide = w >= 760 || (w >= 680 && h < 480);
        bool compact = !wide && h < 420;
        bool roomy = h >= 300;

        // Hide every layout-dependent control first; each arrange method reveals exactly the
        // controls it places. Without this, bounds from a previous layout linger on screen
        // (IsVisible stays true) and overlap — or steal clicks from — the current layout.
        foreach (var c in LayoutDependentControls) c.IsVisible = false;

        if (_visExpanded)
        {
            ArrangeExpanded(new Rect(padX, 0, w - 2 * padX, h), compact);
        }
        else
        {
            var content = new Rect(padX, 0, w - 2 * padX, h);
            if (wide) ArrangeWide(content, h, roomy);
            else if (!compact) ArrangeTall(content, h);
            else ArrangeCompact(content, h);
        }

        _menu.IsVisible = _menu.IsOpen;
        if (_menu.IsOpen)
            _menu.Arrange(new Rect(_menu.MenuAt, _menu.MenuSize));
        return finalSize;
    }

    /// <summary>Every control whose placement — and therefore visibility — depends on the
    /// active layout. The context menu is excluded (its visibility is driven by IsOpen).</summary>
    private IEnumerable<Control> LayoutDependentControls => new Control[]
    {
        _title, _lcd, _vis, _seek,
        _btnPrev, _btnPlay, _btnStop, _btnNext, _btnEject, _btnShuffle, _btnRepeat,
        _playlist, _btnAddFile, _btnAddFolder, _btnRemove, _btnClear,
        _btnList, _btnShuffleC, _btnRepeatC, _btnVisC, _btnMenu,
        _btnVisPrev, _btnVisNext, _btnVisAuto, _btnVisClose, _btnVisMode, _visNameField,
        _volume, _volumeIcon,
    };

    private void ArrangeWide(Rect content, double h, bool roomy)
    {
        double w = content.Width;
        double leftW = Math.Clamp(0.44 * w, 320, 520);
        double rightX = content.X + leftW + 6;
        double rightW = Math.Max(0, content.Right - rightX);

        double y = content.Y;
        if (roomy)
        {
            _title.IsVisible = true;
            _title.Arrange(new Rect(content.X, y, leftW, 18));
            y += 18;
        }
        else y += 4;

        _lcd.Slim = !roomy;
        double lcdH = roomy ? 82 : 52;
        _lcd.IsVisible = true;
        _lcd.Arrange(new Rect(content.X, y, leftW, lcdH));
        y += lcdH + 3;

        double visH = Math.Max(0, content.Bottom - 2 - y - 54);
        _vis.IsVisible = true;
        _vis.Arrange(new Rect(content.X, y, leftW, visH));
        y += visH + 3;

        _seek.IsVisible = true;
        _seek.Arrange(new Rect(content.X, y, leftW, 18));
        y += 18 + 3;
        ArrangeControlRow(new Rect(content.X, y, leftW, 30), eject: true);

        _playlist.IsVisible = true;
        _playlist.Arrange(new Rect(rightX, content.Y, rightW, Math.Max(0, h - content.Y - 26 - 2)));
        ArrangeBottomBar(new Rect(rightX, content.Bottom - 26 - 2, rightW, 26));
    }

    private void ArrangeTall(Rect content, double h)
    {
        double y = content.Y;
        _title.IsVisible = true;
        _title.Arrange(new Rect(content.X, y, content.Width, 18));
        y += 18;
        _lcd.Slim = false;
        _lcd.IsVisible = true;
        _lcd.Arrange(new Rect(content.X, y, content.Width, 82));
        y += 82 + 3;

        double visH = Math.Clamp(0.2 * h, 84, 176);
        _vis.IsVisible = true;
        _vis.Arrange(new Rect(content.X, y, content.Width, visH));
        y += visH + 3;

        _seek.IsVisible = true;
        _seek.Arrange(new Rect(content.X, y, content.Width, 18));
        y += 18 + 3;
        ArrangeControlRow(new Rect(content.X, y, content.Width, 30), eject: false);
        y += 30 + 3;

        double playlistH = Math.Max(0, content.Bottom - 2 - 26 - y);
        _playlist.IsVisible = true;
        _playlist.Arrange(new Rect(content.X, y, content.Width, playlistH));
        ArrangeBottomBar(new Rect(content.X, content.Bottom - 26 - 2, content.Width, 26));
    }

    private void ArrangeCompact(Rect content, double h)
    {
        double y = content.Y + 3;
        // Bottom stack, top to bottom: seek (18) + gap (3) + transport (30) + compact strip
        // (26) + spacer (2). bottomY is where the seek row starts.
        double bottomY = content.Bottom - 2 - 26 - 3 - 30 - 18;
        if (_showList)
        {
            _playlist.IsVisible = true;
            _playlist.Arrange(new Rect(content.X, y, content.Width, Math.Max(0, bottomY - y)));
        }
        else
        {
            _lcd.Slim = true;
            _lcd.IsVisible = true;
            _lcd.Arrange(new Rect(content.X, y, content.Width, 52));
            y += 52 + 3;
            double rowH = Math.Max(0, bottomY - y);
            double rowW = content.Width;
            double visW = 0;
            if (rowH >= 78 && rowW >= 250) visW = Math.Min(1.25 * rowH, 0.4 * rowW);
            _playlist.Preview = visW > 0;
            if (visW > 0)
            {
                _vis.IsVisible = true;
                _vis.Arrange(new Rect(content.X, y, visW, rowH));
                _playlist.IsVisible = true;
                _playlist.Arrange(new Rect(content.X + visW + 3, y, rowW - visW - 3, rowH));
            }
            else
            {
                _playlist.IsVisible = true;
                _playlist.Arrange(new Rect(content.X, y, rowW, rowH));
            }
        }

        // The seek row starts at bottomY (it used to start 3px lower, which pushed the
        // transport row into the compact strip below it).
        double sy = bottomY;
        _seek.IsVisible = true;
        _seek.Arrange(new Rect(content.X, sy, content.Width, 18));
        ArrangeTransportRow(new Rect(content.X, sy + 18 + 3, content.Width, 30), eject: false);
        ArrangeCompactStrip(new Rect(content.X, content.Bottom - 2 - 26, content.Width, 26));
    }

    private void ArrangeExpanded(Rect content, bool compact)
    {
        double y = content.Y + 3;
        // Stack: vis + 3 + bar (26) + 3 + seek (18) + 3 + controls + spacer (2).
        double controls = compact ? 30 + 3 + 26 : 30;
        double stack = 3 + 26 + 3 + 18 + 3 + controls + 2;
        double visH = Math.Max(0, (content.Bottom - 2) - y - stack);
        _vis.IsVisible = true;
        _vis.Arrange(new Rect(content.X, y, content.Width, visH));
        y += visH + 3;

        // Visualiser control bar: prev | name | next | AUTO | MODUS | close (Android reference).
        double barX = content.X;
        double btn = 30, autoW = 40, closeW = 30, modeW = 46;
        _btnVisPrev.IsVisible = true;
        _btnVisPrev.Arrange(new Rect(barX, y, btn, 26)); barX += btn + 3;
        _btnVisClose.IsVisible = true;
        _btnVisClose.Arrange(new Rect(content.Right - closeW, y, closeW, 26));
        _btnVisMode.IsVisible = true;
        _btnVisMode.Arrange(new Rect(content.Right - closeW - 3 - modeW, y, modeW, 26));
        _btnVisAuto.IsVisible = true;
        _btnVisAuto.Arrange(new Rect(content.Right - closeW - 3 - modeW - 3 - autoW, y, autoW, 26));
        double nextX = content.Right - closeW - 3 - modeW - 3 - autoW - 3 - btn;
        _btnVisNext.IsVisible = true;
        _btnVisNext.Arrange(new Rect(nextX, y, btn, 26));
        double nameX = barX;
        double nameW = Math.Max(0, (nextX - 3) - nameX);
        _visNameField.IsVisible = true;
        _visNameField.Arrange(new Rect(nameX, y, nameW, 26));
        y += 26 + 3;

        _seek.IsVisible = true;
        _seek.Arrange(new Rect(content.X, y, content.Width, 18));
        y += 18;
        if (compact)
        {
            ArrangeTransportRow(new Rect(content.X, y + 3, content.Width, 30), eject: false);
            ArrangeCompactStrip(new Rect(content.X, content.Bottom - 2 - 26, content.Width, 26));
        }
        else
        {
            ArrangeControlRow(new Rect(content.X, y + 3, content.Width, 30), eject: false);
        }
    }

    private void ArrangeControlRow(Rect area, bool eject)
    {
        // Transport buttons (weighted) on the left, SHUF/REP toggles on the right.
        double toggleW = Math.Min(56, area.Width * 0.18);
        double transportW = Math.Max(0, area.Width - 8 - toggleW * 2 - 3);
        var transport = new List<(Control, double)>
        {
            (_btnPrev, 1), (_btnPlay, 1.35), (_btnStop, 1), (_btnNext, 1),
        };
        if (eject) transport.Add((_btnEject, 1));
        // Reveal BEFORE arranging: ArrangeOverride's hide-first pass leaves these IsVisible=false,
        // and a control arranged while invisible does not retain its bounds (it comes back at
        // 0,0,0,0 and stops rendering / stealing its clicks). ArrangeBottomBar and
        // ArrangeCompactStrip already reveal-then-arrange for the same reason.
        foreach (var (c, _) in transport) c.IsVisible = true;
        _btnShuffle.IsVisible = _btnRepeat.IsVisible = true;
        ArrangeWeighted(new Rect(area.X, area.Y, transportW, area.Height), transport, 3);

        double tx = area.X + transportW + 8;
        _btnShuffle.Arrange(new Rect(tx, area.Y, toggleW, area.Height));
        _btnRepeat.Arrange(new Rect(tx + toggleW + 3, area.Y, toggleW, area.Height));
    }

    private void ArrangeTransportRow(Rect area, bool eject)
    {
        var items = new List<(Control, double)> { (_btnPrev, 1), (_btnPlay, 1.35), (_btnStop, 1), (_btnNext, 1) };
        if (eject) items.Add((_btnEject, 1));
        foreach (var (c, _) in items) c.IsVisible = true; // reveal before arrange (see ArrangeControlRow)
        ArrangeWeighted(area, items, 3);
    }

    private void ArrangeBottomBar(Rect area)
    {
        // Text buttons (weight 4) + volume icon + volume slider (weight 1.7). When the bar is
        // too narrow for comfortable text buttons (the wide layout's narrow right pane), the
        // volume is dropped so the four action buttons keep their full width.
        bool withVolume = area.Width >= 380;
        double iconW = 14;
        double avail = Math.Max(0, area.Width - 8 - 8 - (withVolume ? iconW + 8 : 0));
        double btnW = avail * (withVolume ? 4 / 5.7 : 1);
        double volW = avail * 1.7 / 5.7;

        double x = area.X;
        foreach (var btn in new[] { _btnAddFile, _btnAddFolder, _btnRemove, _btnClear })
        {
            btn.IsVisible = true;
            btn.Arrange(new Rect(x, area.Y, Math.Max(0, btnW / 4 - 2.25), area.Height));
            x += btnW / 4 + 3;
        }
        if (withVolume)
        {
            x = area.X + btnW + 8;
            _volumeIcon.IsVisible = true;
            _volumeIcon.Arrange(new Rect(x + 8, area.Center.Y - 5.5, iconW, 11));
            _volume.IsVisible = true;
            _volume.Arrange(new Rect(x + 8 + iconW + 8, area.Y, Math.Max(0, volW), area.Height));
        }
    }

    private void ArrangeCompactStrip(Rect area)
    {
        // LISTE toggle, shuffle, repeat, vis, menu.
        double fixedBtn = 36;
        double menuW = 46;
        // Width consumed by everything after the LISTE button: gap, shuffle, gap, repeat, gap,
        // vis, gap, menu. The previous formula omitted the vis button and one gap, so the strip
        // overflowed by ~39px and the menu button was clipped at the window's right edge on every
        // compact layout (user-reachable down to MinWidth=480).
        double fixedTotal = 8 + fixedBtn + 3 + fixedBtn + 8 + fixedBtn + 3 + menuW;
        double remaining = Math.Max(0, area.Width - fixedTotal);
        double liste = Math.Max(40, remaining);

        double x = area.X;
        _btnList.IsVisible = true;
        _btnList.Arrange(new Rect(x, area.Y, liste, area.Height));
        x += liste + 8;
        _btnShuffleC.IsVisible = true;
        _btnShuffleC.Arrange(new Rect(x, area.Y, fixedBtn, area.Height));
        x += fixedBtn + 3;
        _btnRepeatC.IsVisible = true;
        _btnRepeatC.Arrange(new Rect(x, area.Y, fixedBtn, area.Height));
        x += fixedBtn + 8;
        _btnVisC.IsVisible = true;
        _btnVisC.Arrange(new Rect(x, area.Y, fixedBtn, area.Height));
        x += fixedBtn + 3;
        _btnMenu.IsVisible = true;
        _btnMenu.Arrange(new Rect(x, area.Y, menuW, area.Height));
    }

    private static void ArrangeWeighted(Rect area, List<(Control child, double weight)> items, double gap)
    {
        double totalGap = gap * (items.Count - 1);
        double totalW = Math.Max(0, area.Width - totalGap);
        double totalWeight = 0;
        foreach (var (_, weight) in items) totalWeight += weight;
        double x = area.X;
        foreach (var (child, weight) in items)
        {
            double cw = totalWeight > 0 ? totalW * weight / totalWeight : 0;
            child.Arrange(new Rect(x, area.Y, Math.Max(0, cw), area.Height));
            x += cw + gap;
        }
    }

    // ---------- Context menu ----------

    private void OpenMenu(int trackIndex, Point pos, Rect? aboveAnchor = null)
    {
        var items = new List<ContextMenuOverlay.Item>();
        if (trackIndex >= 0 && trackIndex < Engine.State.Tracks.Count)
        {
            int index = trackIndex;
            var state = Engine.State;
            bool queued = state.Queue.Contains(state.Tracks[index].Id);
            items.Add(new ContextMenuOverlay.Item(Strings.CtxPlay, Strings.CtxPlayKey, () => Vm.Activate(index)));
            items.Add(new ContextMenuOverlay.Item(Strings.CtxQueue, Strings.CtxQueueKey, () => Vm.ToggleQueueSelected()));
            items.Add(new ContextMenuOverlay.Item(Strings.CtxMoveUp, Strings.CtxMoveUpKey, () => Vm.MoveSelection(-1)));
            items.Add(new ContextMenuOverlay.Item(Strings.CtxMoveDown, Strings.CtxMoveDownKey, () => Vm.MoveSelection(1)));
            items.Add(new ContextMenuOverlay.Item(Strings.CtxRemove, Strings.CtxRemoveKey, () => Vm.RemoveSelected()));
            items.Add(new ContextMenuOverlay.Item(Strings.CtxSelectAll, Strings.CtxSelectAllKey, () => Vm.SelectAll()));
        }
        else
        {
            items.Add(new ContextMenuOverlay.Item(Strings.CtxAddFiles, Strings.CtxAddFilesKey, () => OpenFiles?.Invoke()));
            items.Add(new ContextMenuOverlay.Item(Strings.CtxAddFolder, Strings.CtxAddFolderKey, () => OpenFolder?.Invoke()));
            // WP D: MilkDrop preset import (files or a whole folder of *.milk).
            items.Add(new ContextMenuOverlay.Item(Strings.CtxImportPreset, null, () => ImportPresetFiles?.Invoke()));
            items.Add(new ContextMenuOverlay.Item(Strings.CtxImportPresetFolder, null, () => ImportPresetFolder?.Invoke()));
            items.Add(new ContextMenuOverlay.Item(Strings.CtxClear, null, () => Vm.ClearPlaylist(), Engine.State.Tracks.Count > 0));
        }
        _menu.Show(pos, items, Bounds, aboveAnchor);
        InvalidateVisual();
    }

    /// <summary>Key handling from the host window; returns true when consumed.</summary>
    public bool HandleKey(Key key, KeyModifiers modifiers)
    {
        if (key == Key.Escape && _menu.IsOpen)
        {
            _menu.Hide();
            InvalidateVisual();
            return true;
        }
        return _shortcuts.Dispatch(key, modifiers);
    }

    /// <summary>Click anywhere outside the context menu closes it.</summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_menu.IsOpen)
        {
            var p = e.GetCurrentPoint(this).Position;
            if (!_menu.Bounds.Contains(p))
            {
                _menu.Hide();
                InvalidateVisual();
            }
        }
    }
}

/// <summary>Thin decorative strip above the deck: grooves, power LED and the wordmark.</summary>
public sealed class TitleStrip : Control
{
    public static readonly StyledProperty<bool> PowerProperty =
        AvaloniaProperty.Register<TitleStrip, bool>(nameof(Power));

    public bool Power { get => GetValue(PowerProperty); set => SetValue(PowerProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PowerProperty) InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(availableSize.Width, 18);

    public override void Render(DrawingContext context)
    {
        var b = Bounds;
        double w = b.Width, h = b.Height;
        if (w < 40) { base.Render(context); return; }
        double cy = h / 2;
        var text = LcdDisplay.LcdText("R E T R O A M P", Dims.Mono, 10, RetroColors.HeaderText, bold: true);
        double ledR = 3;
        double tx = ledR * 3 + 6;
        double gap = 10;
        double textW = Math.Min(text.Width, Math.Max(0, w - tx * 2 - gap * 2));

        for (int k = -1; k <= 1; k++)
        {
            double y = cy + k * 3.5;
            var dark = new Pen(RetroColors.Brush(Colors.Black, 0.7), 1);
            var light = new Pen(RetroColors.Brush(RetroColors.HeaderLine), 1);
            context.DrawLine(dark, new Point(ledR * 4, y + 1), new Point(Math.Max(ledR * 4, tx - gap), y + 1));
            context.DrawLine(light, new Point(ledR * 4, y), new Point(Math.Max(ledR * 4, tx - gap), y));
            context.DrawLine(dark, new Point(Math.Min(w, tx + textW + gap), y + 1), new Point(w, y + 1));
            context.DrawLine(light, new Point(Math.Min(w, tx + textW + gap), y), new Point(w, y));
        }

        var led = new Point(ledR * 1.5, cy);
        if (Power) context.DrawEllipse(RetroColors.Brush(RetroColors.Lcd, 0.25), null, led, ledR * 2.2, ledR * 2.2);
        context.DrawEllipse(RetroColors.Brush(Power ? RetroColors.Lcd : RetroColors.LcdDim), null, led, ledR, ledR);
        context.DrawEllipse(RetroColors.Brush(Colors.White, 0.4), null, new Point(led.X - 1, led.Y - 1), ledR * 0.3, ledR * 0.3);

        var shadow = LcdDisplay.LcdText("R E T R O A M P", Dims.Mono, 10, RetroColors.Brush(Colors.Black, 0.8).Color, bold: true);
        context.DrawText(shadow, new Point(tx, cy - text.Height / 2 + 1));
        context.DrawText(text, new Point(tx, cy - text.Height / 2));
        base.Render(context);
    }
}

/// <summary>
/// The context menu (port of the Android reference's ContextMenu): dark rounded panel with
/// retro-style rows, action label on the left and the shortcut on the right.
/// </summary>
public sealed class ContextMenuOverlay : Control
{
    public sealed record Item(string Label, string? Shortcut, Action? OnClick, bool Enabled = true);

    private IReadOnlyList<Item> _items = Array.Empty<Item>();
    private Point _at;
    private int _hover = -1;
    private double _rowHeight = 22;

    public bool IsOpen { get; private set; }
    /// <summary>Position and size the host should arrange the menu at (set by Show).</summary>
    public Point MenuAt { get; private set; }
    public Size MenuSize { get; private set; }

    public ContextMenuOverlay()
    {
        IsVisible = false;
    }

    public void Show(Point at, IReadOnlyList<Item> items, Rect bounds, Rect? aboveAnchor = null)
    {
        _items = items;
        IsOpen = true;
        IsVisible = true;
        // Size: measure labels.
        double maxLabel = 0, maxShortcut = 0;
        foreach (var item in items)
        {
            var l = LcdDisplay.LcdText(item.Label, Dims.Row, Dims.LabelSize, RetroColors.Text);
            maxLabel = Math.Max(maxLabel, l.Width);
            if (item.Shortcut != null)
            {
                var s = LcdDisplay.LcdText(item.Shortcut, Dims.Mono, Dims.LabelSize * 0.85, RetroColors.ToggleOff);
                maxShortcut = Math.Max(maxShortcut, s.Width);
            }
        }
        double width = maxLabel + (maxShortcut > 0 ? maxShortcut + 24 : 0) + 2 * 12;
        double height = items.Count * _rowHeight + 2 * 5;
        // Position: open upward, right-aligned to a toolbar button when anchored (the compact
        // strip's menu button sits at the bottom), otherwise at the given point (e.g. the cursor).
        double x, y;
        if (aboveAnchor is { } a)
        {
            x = a.Right - width;
            y = a.Top - height - 4;
        }
        else
        {
            x = at.X;
            y = at.Y;
        }
        // Keep inside the deck bounds.
        x = Math.Min(x, bounds.Width - width - 4);
        y = Math.Min(y, bounds.Height - height - 4);
        _at = new Point(Math.Max(4, x), Math.Max(4, y));
        MenuAt = _at;
        MenuSize = new Size(width, height);
        InvalidateVisual();
    }

    public void Hide()
    {
        IsOpen = false;
        IsVisible = false;
        _hover = -1;
    }

    private Rect RowRect(int i) => new(5, 5 + i * _rowHeight, Width - 10, _rowHeight);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetCurrentPoint(this).Position;
        int hover = -1;
        for (int i = 0; i < _items.Count; i++)
            if (RowRect(i).Contains(p)) hover = i;
        if (hover != _hover) { _hover = hover; InvalidateVisual(); }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetCurrentPoint(this).Position;
        for (int i = 0; i < _items.Count; i++)
        {
            if (RowRect(i).Contains(p))
            {
                var item = _items[i];
                Hide();
                if (item.Enabled) item.OnClick?.Invoke();
                e.Handled = true;
                return;
            }
        }
        Hide();
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        if (!IsOpen || _items.Count == 0) { base.Render(context); return; }
        double w = Width, h = Height;
        var bg = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        bg.GradientStops.Add(new GradientStop(RetroColors.FrameHi, 0));
        bg.GradientStops.Add(new GradientStop(RetroColors.Frame, 1));
        context.DrawRectangle(bg, new Pen(RetroColors.Brush(RetroColors.Edge), 1), new Rect(0, 0, w, h), 8);

        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            var row = RowRect(i);
            if (i == _hover && item.Enabled)
            {
                context.DrawRectangle(RetroColors.Brush(RetroColors.Selected, 0.85), null, row, 4);
                context.DrawRectangle(RetroColors.Brush(RetroColors.SelectedEdge, 0.5), null, new Rect(row.X, row.Y, row.Width, 1));
            }
            var color = item.Enabled ? RetroColors.Text : RetroColors.ToggleOff;
            var label = LcdDisplay.LcdText(item.Label, Dims.Row, Dims.LabelSize, color);
            context.DrawText(label, new Point(row.X + 7, row.Center.Y - label.Height / 2));
            if (item.Shortcut != null)
            {
                var key = LcdDisplay.LcdText(item.Shortcut, Dims.Mono, Dims.LabelSize * 0.85, RetroColors.ToggleOff);
                context.DrawText(key, new Point(row.Right - 7 - key.Width, row.Center.Y - key.Height / 2));
            }
        }
        base.Render(context);
    }
}
