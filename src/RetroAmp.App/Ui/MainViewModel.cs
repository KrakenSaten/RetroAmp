using RetroAmp.Core;

namespace RetroAmp.App.Ui;

/// <summary>
/// Playlist selection, ported 1:1 from the Android reference's MainViewModel. Tracks are identified
/// by id so the selection survives reordering, deletion and configuration changes.
/// </summary>
public sealed class MainViewModel
{
    public PlaybackController Engine { get; }

    public IReadOnlySet<long> Selection { get; private set; } = new HashSet<long>();
    public long? Cursor { get; private set; }
    private long? _anchor;

    /// <summary>Raised when the selection or cursor changes (the list redraws).</summary>
    public event Action? SelectionChanged;

    public MainViewModel(PlaybackController engine) => Engine = engine;

    private IReadOnlyList<Track> Tracks => Engine.State.Tracks;

    private int IndexOf(long? id) => id == null ? -1 : Tracks.ToList().FindIndex(t => t.Id == id);

    public List<int> SelectedIndices()
    {
        var list = new List<int>();
        for (int i = 0; i < Tracks.Count; i++)
            if (Selection.Contains(Tracks[i].Id)) list.Add(i);
        return list;
    }

    private List<long> SelectedIdsInOrder() =>
        Tracks.Where(t => Selection.Contains(t.Id)).Select(t => t.Id).ToList();

    /// <summary>The row the keyboard stands on: the cursor, else the first selected track.</summary>
    public int FocusIndex()
    {
        int i = IndexOf(Cursor);
        if (i >= 0) return i;
        var sel = SelectedIndices();
        return sel.Count > 0 ? sel[0] : -1;
    }

    public void PointerSelect(int index, bool ctrl, bool shift)
    {
        var list = Tracks;
        if (index < 0 || index >= list.Count)
        {
            if (!ctrl && !shift) ClearSelection();
            return;
        }
        var t = list[index];
        if (shift)
        {
            int a = IndexOf(_anchor);
            if (a < 0) a = index;
            var range = new HashSet<long>();
            for (int i = Math.Min(a, index); i <= Math.Max(a, index); i++) range.Add(list[i].Id);
            Selection = ctrl ? Selection.Concat(range).ToHashSet() : range;
        }
        else if (ctrl)
        {
            var next = Selection.ToHashSet();
            if (!next.Add(t.Id)) next.Remove(t.Id);
            Selection = next;
            _anchor = t.Id;
        }
        else
        {
            Selection = new HashSet<long> { t.Id };
            _anchor = t.Id;
        }
        Cursor = t.Id;
        SelectionChanged?.Invoke();
    }

    /// <summary>On right-click or drag: keep the multi-selection if the row is part of it, else select just the row.</summary>
    public void EnsureSelected(int index)
    {
        if (index < 0 || index >= Tracks.Count) return;
        var t = Tracks[index];
        if (!Selection.Contains(t.Id)) PointerSelect(index, ctrl: false, shift: false);
        else { Cursor = t.Id; SelectionChanged?.Invoke(); }
    }

    public void MoveCursor(int delta, bool extend)
    {
        int size = Tracks.Count;
        if (size == 0) return;
        int cur = FocusIndex();
        if (cur < 0) cur = delta > 0 ? -1 : size;
        int target = Math.Clamp(cur + delta, 0, size - 1);
        PointerSelect(target, ctrl: false, shift: extend);
    }

    public void SelectAll()
    {
        Selection = Tracks.Select(t => t.Id).ToHashSet();
        SelectionChanged?.Invoke();
    }

    public void ClearSelection()
    {
        Selection = new HashSet<long>();
        _anchor = null;
        SelectionChanged?.Invoke();
    }

    public void RemoveSelected()
    {
        if (Selection.Count == 0) return;
        var sel = SelectedIndices();
        long? next = null;
        if (sel.Count > 0)
        {
            int max = sel.Max();
            if (max + 1 < Tracks.Count) next = Tracks[max + 1].Id;
        }
        Engine.RemoveIds(Selection);
        ClearSelection();
        Cursor = next;
        SelectionChanged?.Invoke();
    }

    public void ClearPlaylist()
    {
        Engine.Clear();
        ClearSelection();
        Cursor = null;
        SelectionChanged?.Invoke();
    }

    public void ToggleQueueSelected() => Engine.ToggleQueue(SelectedIdsInOrder());

    /// <summary>Alt+Up/Down (MoveSelection in the original).</summary>
    public void MoveSelection(int direction)
    {
        var selected = SelectedIndices();
        if (selected.Count == 0) return;
        if (direction < 0 && selected.Min() > 0) Engine.MoveTracks(selected, selected.Min() - 1);
        else if (direction > 0 && selected.Max() < Tracks.Count - 1) Engine.MoveTracks(selected, selected.Max() + 2);
    }

    public void MoveSelectionTo(int insertAt)
    {
        var selected = SelectedIndices();
        if (selected.Count > 0) Engine.MoveTracks(selected, insertAt);
    }

    public void PlayFocused()
    {
        int i = FocusIndex();
        if (i >= 0) Engine.Play(i);
    }

    public void Activate(int index)
    {
        PointerSelect(index, ctrl: false, shift: false);
        Engine.Play(index);
    }
}
