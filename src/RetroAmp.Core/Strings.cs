namespace RetroAmp.Core;

/// <summary>
/// Norwegian UI text, ported 1:1 from the Android reference's res/values/strings.xml.
/// Kept in Core so both the engine (messages) and the UI use the exact same strings.
/// </summary>
public static class Strings
{
    public const string AppName = "RetroAmp";
    public const string HeaderTitle = "R E T R O A M P";

    public const string BtnAddFile = "+ FIL";
    public const string BtnAddFolder = "+ MAPPE";
    public const string BtnRemove = "FJERN";
    public const string BtnClear = "TØM";
    public const string BtnShuffle = "SHUFFLE";
    public const string BtnRepeat = "REPEAT";

    public const string CdPrev = "Forrige";
    public const string CdPlay = "Spill av";
    public const string CdPause = "Pause";
    public const string CdStop = "Stopp";
    public const string CdNext = "Neste";
    public const string CdEject = "Åpne filer";
    public const string CdSeek = "Posisjon";
    public const string CdVolume = "Volum";

    public static string LcdTrack(int current, int total) => $"SPOR {current}/{total}";
    public static string LcdTrack(string current, int total) => $"SPOR {current}/{total}";
    public const string LcdTrackNone = "SPOR --/--";
    public static string LcdVolume(int percent) => $"VOL {percent}%";
    public static string LcdQueue(int count) => $"KØ {count}";
    public const string LcdHintEmptyMouse = "RETROAMP  -  Dra musikkfiler hit, eller trykk + FIL / + MAPPE";
    public const string LcdHintEmptyTouch = "RETROAMP  -  Trykk + FIL eller + MAPPE for å legge til musikk";
    public const string LcdHintPlayMouse = "RETROAMP  -  Dobbeltklikk et spor for å spille";
    public const string LcdHintPlayTouch = "RETROAMP  -  Trykk på et spor for å spille";

    public const string ListEmpty = "Ingen spor i spillelisten";
    public const string ListEmptyHintTouch = "Trykk + FIL eller + MAPPE for å legge til musikk";
    public const string ListEmptyHintMouse = "Dra musikkfiler hit, eller bruk + FIL / + MAPPE";
    public const string ListHeader = "SPILLELISTE";

    // Context menu (track menu and empty-area menu in the reference).
    public const string CtxPlay = "Spill av";
    public const string CtxPlayKey = "Enter";
    public const string CtxQueue = "Legg i / ta ut av kø";
    public const string CtxQueueKey = "Q";
    public const string CtxMoveUp = "Flytt opp";
    public const string CtxMoveUpKey = "Alt+↑";
    public const string CtxMoveDown = "Flytt ned";
    public const string CtxMoveDownKey = "Alt+↓";
    public const string CtxRemove = "Fjern";
    public const string CtxRemoveKey = "Del";
    public const string CtxSelectAll = "Merk alle";
    public const string CtxSelectAllKey = "Ctrl+A";
    public const string CtxAddFiles = "Legg til filer…";
    public const string CtxAddFilesKey = "L";
    public const string CtxAddFolder = "Legg til mappe…";
    public const string CtxAddFolderKey = "Shift+L";
    public const string CtxImportPreset = "Importer MilkDrop-preset…";
    public const string CtxImportPresetFolder = "Importer mappe med presets…";
    public const string CtxClear = "Tøm spillelisten";
    public static string InfoTracks(int count, string time, string plus) => $"{count} SPOR  {time}{plus}";
    public static string InfoTracksShort(int count) => $"{count} SPOR";

    public const string LcdStereo = "STEREO";
    public const string LcdMono = "MONO";
    public const string LcdShuffle = "SHUF";
    public const string LcdRepeat = "REP";

    /// <summary>
    /// Visualisation modes. Indices are persisted (VisMode) and must match VisualizationRegistry
    /// order. Index 3 is RetroAmp's first GPU original (Aurora, WP B); index 4 is MilkDrop
    /// Heritage via the native libprojectM engine (WP D); index 5 is Crystal Nexus, RetroAmp's
    /// flagship original (WP F — appended last, see <see cref="Settings.VisModeCrystalNexus"/>);
    /// indices 6-8 are the WP G originals (Liquid Chromium, Event Horizon, Infinite Architecture).
    /// Every mode is appended last so previously persisted VisMode values keep their meaning.
    /// </summary>
    public static readonly string[] VisModes = { "SPEKTRUM", "OSCILLOSKOP", "IRIS", "AURORA", "MILKDROP", "CRYSTAL NEXUS", "LIQUID CHROMIUM", "EVENT HORIZON", "INFINITE ARCHITECTURE" };
    public const string VisNoSignal = "INGEN SIGNALDATA";
    public const string CdVisMode = "Bytt visualisering";

    public const string BtnPlaylist = "SPILLELISTE";
    public const string BtnPlaylistShort = "LISTE";
    public const string BtnAuto = "AUTO";
    public const string BtnMode = "MODUS";

    public const string MenuPlay = "Spill av";
    public const string MenuQueue = "Legg i / ta ut av kø";
    public const string MenuMoveUp = "Flytt opp";
    public const string MenuMoveDown = "Flytt ned";
    public const string MenuRemove = "Fjern";
    public const string MenuSelectAll = "Merk alle";
    public const string MenuAddFiles = "Legg til filer…";
    public const string MenuAddFolder = "Legg til mappe…";
    public const string MenuClear = "Tøm spillelisten";

    public static string MsgVolume(int percent) => $"VOLUM: {percent}%";
    public static string MsgSeek(string pos, string total) => $"SPOL TIL: {pos} / {total}";
    public const string MsgQueueEmpty = "KØEN ER TOM";
    public static string MsgQueued(int count) => $"I KØ: {count} SPOR";
    public static string MsgCannotPlay(string title) => $"KAN IKKE SPILLE AV: {title}";
    public static string MsgError(string detail) => $"FEIL: {detail}";
    // Windows-only addition (m9): the Android reference always has an audio output, so this
    // condition has no ported string. Surfaced once at startup when no WASAPI render device exists.
    public const string MsgNoAudioDevice = "NO LYDENHET — KAN IKKE SPILLE AV";
    public const string MsgScanning = "LESER MAPPE…";
    public static string MsgAdded(int count) => $"LA TIL {count} SPOR";
    public const string MsgNoneFound = "FANT INGEN LYDFILER";
    public const string MsgFoldersSkipped = "MAPPER MÅ LEGGES TIL MED + MAPPE";
    public static string MsgM3uUnresolved(int count) => $"M3U: {count} SPOR IKKE FUNNET. GI TILGANG TIL MAPPEN MED + MAPPE";
}
