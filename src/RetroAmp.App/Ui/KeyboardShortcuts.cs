using Avalonia.Input;
using RetroAmp.Core;

namespace RetroAmp.App.Ui;

/// <summary>
/// The Winamp shortcuts from the original's OnKeyDown, plus normal list keys, ported from the
/// Android reference's KeyboardShortcuts. Handled at window level so they work regardless of focus.
/// </summary>
public sealed class KeyboardShortcuts
{
    private readonly MainViewModel _vm;
    private readonly Action _openFiles;
    private readonly Action _openFolder;
    private readonly Action<int> _stepVisPreset;
    private readonly Action _randomVisPreset;

    public KeyboardShortcuts(MainViewModel vm, Action openFiles, Action openFolder,
        Action<int> stepVisPreset, Action randomVisPreset)
    {
        _vm = vm;
        _openFiles = openFiles;
        _openFolder = openFolder;
        _stepVisPreset = stepVisPreset;
        _randomVisPreset = randomVisPreset;
    }

    /// <summary>Returns true when the key was handled.</summary>
    public bool Dispatch(Key key, KeyModifiers modifiers)
    {
        bool alt = modifiers.HasFlag(KeyModifiers.Alt);
        bool ctrl = modifiers.HasFlag(KeyModifiers.Control);
        bool shift = modifiers.HasFlag(KeyModifiers.Shift);
        if (modifiers.HasFlag(KeyModifiers.Meta)) return false;

        switch (key)
        {
            case Key.Up:
            case Key.Down:
                int d = key == Key.Up ? -1 : 1;
                if (alt) _vm.MoveSelection(d);
                else _vm.MoveCursor(d, shift);
                return true;
            case Key.Prior:
                _vm.MoveCursor(-10, shift);
                return true;
            case Key.Next:
                _vm.MoveCursor(10, shift);
                return true;
            case Key.Home:
                _vm.MoveCursor(-1_000_000, shift);
                return true;
            case Key.End:
                _vm.MoveCursor(1_000_000, shift);
                return true;
            case Key.A:
                if (ctrl) { _vm.SelectAll(); return true; }
                break;
        }
        if (ctrl || alt) return false;

        switch (key)
        {
            case Key.Left:
                _vm.Engine.SeekBy(-5);
                return true;
            case Key.Right:
                _vm.Engine.SeekBy(5);
                return true;
            case Key.OemPlus:
            case Key.Add:
                _vm.Engine.ChangeVolume(0.05f);
                return true;
            case Key.OemMinus:
            case Key.Subtract:
                _vm.Engine.ChangeVolume(-0.05f);
                return true;
            case Key.Z:
                _vm.Engine.Prev();
                return true;
            case Key.X:
                if (!_vm.Engine.PlayPressed(_vm.FocusIndex())) _openFiles();
                return true;
            case Key.C:
                _vm.Engine.TogglePause();
                return true;
            case Key.V:
                _vm.Engine.Stop();
                return true;
            case Key.B:
                _vm.Engine.Next(false);
                return true;
            case Key.L:
                if (shift) _openFolder();
                else _openFiles();
                return true;
            case Key.Q:
                _vm.ToggleQueueSelected();
                return true;
            case Key.OemOpenBrackets:  // [ — previous MilkDrop preset (WP D; only in MILKDROP mode)
            case Key.OemCloseBrackets: // ] — next MilkDrop preset
            case Key.R:                // R — random MilkDrop preset (Windows-only extension)
                if (_vm.Engine.State.VisMode != Settings.VisModeMilkDrop) return false;
                if (key == Key.R) _randomVisPreset();
                else _stepVisPreset(key == Key.OemCloseBrackets ? 1 : -1);
                return true;
            case Key.Space:
                if (_vm.Engine.State.PlayState == PlayState.Stopped)
                {
                    if (!_vm.Engine.PlayPressed(_vm.FocusIndex())) _openFiles();
                }
                else
                {
                    _vm.Engine.TogglePause();
                }
                return true;
            case Key.Enter:
                _vm.PlayFocused();
                return true;
            case Key.Delete:
                _vm.RemoveSelected();
                return true;
        }
        return false;
    }
}
