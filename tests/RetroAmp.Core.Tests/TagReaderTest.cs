using System.Text;
using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Core.Tests;

/// <summary>
/// Tests for the hand-rolled <see cref="TagReader"/>: ID3v1/ID3v2 (MP3), FLAC (Vorbis comments +
/// PICTURE) and MP4 (ilst). Containers are synthesised to the validated byte layouts (real-file
/// layouts were confirmed against the owner's collection during development); the parsers must
/// never throw on malformed input.
/// </summary>
public class TagReaderTest
{
    // ---------- synthetic-container builders ----------

    private static byte[] Synchsafe(int v) =>
        new[] { (byte)((v >> 21) & 0x7F), (byte)((v >> 14) & 0x7F), (byte)((v >> 7) & 0x7F), (byte)(v & 0x7F) };

    private static byte[] Be32(int v) =>
        new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    private static byte[] Le32(int v) =>
        new[] { (byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24) };

    private static byte[] Id3Frame(string id, byte[] payload, int ver)
    {
        var sb = new MemoryStream();
        foreach (char c in id) sb.WriteByte((byte)c);
        if (ver == 2)
        {
            sb.WriteByte((byte)(payload.Length >> 16));
            sb.WriteByte((byte)(payload.Length >> 8));
            sb.WriteByte((byte)payload.Length);
        }
        else
        {
            var size = ver >= 4 ? Synchsafe(payload.Length) : Be32(payload.Length);
            sb.Write(size, 0, 4);
            sb.WriteByte(0); sb.WriteByte(0); // flags
        }
        sb.Write(payload, 0, payload.Length);
        return sb.ToArray();
    }

    private static byte[] Id3Text(string id, string text, int encoding, int ver)
    {
        byte[] textBytes = encoding switch
        {
            0 => Encoding.Latin1.GetBytes(text),
            1 => Concat(new byte[] { 0xFF, 0xFE }, Encoding.Unicode.GetBytes(text)),
            2 => Encoding.BigEndianUnicode.GetBytes(text),
            _ => Encoding.UTF8.GetBytes(text),
        };
        var payload = new byte[textBytes.Length + 1];
        payload[0] = (byte)encoding;
        Buffer.BlockCopy(textBytes, 0, payload, 1, textBytes.Length);
        return Id3Frame(id, payload, ver);
    }

    private static byte[] Id3Apic(string mime, int picType, byte[] image, int ver, string desc = "")
    {
        var sb = new MemoryStream();
        sb.WriteByte(0); // encoding: ISO-8869-1 for description
        foreach (char c in mime) sb.WriteByte((byte)c);
        sb.WriteByte(0); // mime terminator
        sb.WriteByte((byte)picType);
        foreach (char c in desc) sb.WriteByte((byte)c);
        sb.WriteByte(0); // description terminator
        sb.Write(image, 0, image.Length);
        return Id3Frame(ver >= 3 ? "APIC" : "PIC", sb.ToArray(), ver);
    }

    private static byte[] Id3v2(int ver, byte[] body, bool unsync = false)
    {
        var sb = new MemoryStream();
        sb.Write(new byte[] { (byte)'I', (byte)'D', (byte)'3' }, 0, 3);
        sb.WriteByte((byte)ver);
        sb.WriteByte(0); // revision
        byte flags = 0;
        if (unsync) flags |= 0x80;
        sb.WriteByte(flags);
        sb.Write(Synchsafe(body.Length), 0, 4);
        sb.Write(body, 0, body.Length);
        return sb.ToArray();
    }

    private static byte[] Id3v1(string artist, string album)
    {
        var tag = new byte[128];
        tag[0] = (byte)'T'; tag[1] = (byte)'A'; tag[2] = (byte)'G';
        void Write(int off, string s, int len)
        {
            var b = Encoding.Latin1.GetBytes(s);
            for (int i = 0; i < Math.Min(b.Length, len - 1); i++) tag[off + i] = b[i];
        }
        Write(3, "Title", 30);
        Write(33, artist, 30);
        Write(63, album, 30);
        return tag;
    }

    private static byte[] Concat(params byte[][] arrays)
    {
        int len = arrays.Sum(a => a.Length);
        var result = new byte[len];
        int off = 0;
        foreach (var a in arrays) { Buffer.BlockCopy(a, 0, result, off, a.Length); off += a.Length; }
        return result;
    }

    private static byte[] Mp4Atom(string type, byte[] payload) => Concat(Be32(payload.Length + 8), Encoding.Latin1.GetBytes(type), payload);

    private static byte[] FlacVorbisComment(params (string Key, string Value)[] comments)
    {
        var sb = new MemoryStream();
        var vendor = Encoding.UTF8.GetBytes("reference test");
        sb.Write(Le32(vendor.Length), 0, 4);
        sb.Write(vendor, 0, vendor.Length);
        sb.Write(Le32(comments.Length), 0, 4);
        foreach (var (k, v) in comments)
        {
            var cv = Encoding.UTF8.GetBytes(k + "=" + v);
            sb.Write(Le32(cv.Length), 0, 4);
            sb.Write(cv, 0, cv.Length);
        }
        return sb.ToArray();
    }

    private static byte[] FlacPicture(int picType, string mime, byte[] image)
    {
        var sb = new MemoryStream();
        sb.Write(Be32(picType), 0, 4);
        var mimeBytes = Encoding.Latin1.GetBytes(mime);
        sb.Write(Be32(mimeBytes.Length), 0, 4);
        sb.Write(mimeBytes, 0, mimeBytes.Length);
        sb.Write(Be32(0), 0, 4); // empty description
        sb.Write(Be32(100), 0, 4); sb.Write(Be32(100), 0, 4); sb.Write(Be32(24), 0, 4); sb.Write(Be32(0), 0, 4);
        sb.Write(image, 0, image.Length);
        return sb.ToArray();
    }

    private static byte[] FlacBlock(int type, byte[] body, bool last = false) =>
        Concat(new byte[] { (byte)((last ? 0x80 : 0) | type) }, new[] { (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length }, body);

    private static byte[] Mp4DataAtom(byte[] payload, byte encoding) =>
        Mp4Atom("data", Concat(new byte[] { 0, 0, 0, encoding }, Be32(0), payload));

    private static byte[] FakeAudio(int len = 64) => new byte[len]; // any bytes after the metadata

    private static Tags ReadBytes(byte[] file)
    {
        var path = Path.Combine(Path.GetTempPath(), "retroamp-tagreader-" + Guid.NewGuid() + ".bin");
        try
        {
            File.WriteAllBytes(path, file);
            return TagReader.Read(path);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    private static readonly byte[] ImageBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5 };

    // ---------- MP3 / ID3v2 ----------

    [Fact]
    public void Id3v24_Utf8Text_ArtistAndAlbum()
    {
        var body = Concat(
            Id3Text("TPE1", "AURORA", 3, 4),
            Id3Text("TALB", "A Different Beat", 3, 4));
        var tags = ReadBytes(Concat(Id3v2(4, body), FakeAudio()));
        Assert.Equal("AURORA", tags.Artist);
        Assert.Equal("A Different Beat", tags.Album);
        Assert.Null(tags.Art);
    }

    [Fact]
    public void Id3v23_BigEndianFrameSizes()
    {
        var body = Concat(
            Id3Text("TPE1", "Kent", 3, 3),
            Id3Text("TALB", "Vinter", 3, 3));
        var tags = ReadBytes(Concat(Id3v2(3, body), FakeAudio()));
        Assert.Equal("Kent", tags.Artist);
        Assert.Equal("Vinter", tags.Album);
    }

    [Fact]
    public void Id3v22_ThreeCharIds()
    {
        var body = Concat(
            Id3Text("TP1", "DDE", 3, 2),
            Id3Text("TAL", "XXX", 3, 2));
        var tags = ReadBytes(Concat(Id3v2(2, body), FakeAudio()));
        Assert.Equal("DDE", tags.Artist);
        Assert.Equal("XXX", tags.Album);
    }

    [Fact]
    public void Id3v2_Artwork_FrontCoverPreferred()
    {
        var back = new byte[] { 9, 8, 7, 6 };
        var body = Concat(
            Id3Apic("image/jpeg", 4, back, 4),      // back cover first
            Id3Apic("image/png", 3, ImageBytes, 4), // front cover second
            Id3Text("TPE1", "X", 3, 4));
        var tags = ReadBytes(Concat(Id3v2(4, body), FakeAudio()));
        Assert.Equal(ImageBytes, tags.Art); // front cover wins regardless of order
        Assert.Equal("X", tags.Artist);
    }

    [Fact]
    public void Id3v2_Artwork_SingleFrontCover()
    {
        var body = Id3Apic("image/jpeg", 3, ImageBytes, 4, "cover");
        var tags = ReadBytes(Concat(Id3v2(4, body), FakeAudio()));
        Assert.Equal(ImageBytes, tags.Art);
    }

    [Fact]
    public void Id3v2_AlbumArtist_FallbackWhenNoLeadArtist()
    {
        var body = Concat(Id3Text("TPE2", "Album Artist", 3, 4));
        var tags = ReadBytes(Concat(Id3v2(4, body), FakeAudio()));
        Assert.Equal("Album Artist", tags.Artist);
    }

    [Fact]
    public void Id3v2_Latin1AndUtf16Encodings()
    {
        var body = Concat(
            Id3Text("TPE1", "ÆØÅ Latin-1", 0, 4),
            Id3Text("TALB", "ÆØÅ UTF-16", 1, 4));
        var tags = ReadBytes(Concat(Id3v2(4, body), FakeAudio()));
        Assert.Equal("ÆØÅ Latin-1", tags.Artist);
        Assert.Equal("ÆØÅ UTF-16", tags.Album);
    }

    [Fact]
    public void Id3v2_MultiValue_TakesFirstSegment()
    {
        // Multiple artists are NUL-separated within one frame; the first is used.
        var frame = Id3Frame("TPE1", Concat(new byte[] { 3 }, Encoding.UTF8.GetBytes("First\0Second\0"), new byte[] { 0 }), 4);
        var tags = ReadBytes(Concat(Id3v2(4, frame), FakeAudio()));
        Assert.Equal("First", tags.Artist);
    }

    [Fact]
    public void Id3v2_Unsynchronisation_RoundTrips()
    {
        // Embedded artwork (binary) legitimately contains the 0xFF 0x00 pattern (e.g. JPEG).
        // Proper unsynchronisation stuffs an extra 0x00 after each such 0xFF when storing; the
        // reader must collapse it back so the extracted image is byte-identical.
        var image = new byte[] { 0xFF, 0xD8, 0xFF, 0x00, 0x00, 0xFF, 0x00, 0xD8, 0xFF, 0xD9 };
        var frame = Id3Apic("image/jpeg", 3, image, 4);
        var body = ApplyUnsynchronisation(frame); // expand 0xFF 0x00 -> 0xFF 0x00 0x00
        var tag = Id3v2(4, body, unsync: true);
        var tags = ReadBytes(Concat(tag, FakeAudio()));
        Assert.Equal(image, tags.Art); // collapsed back to the original bytes
    }

    /// <summary>Test-side inverse of the reader's de-unsynchronisation: 0xFF 0x00 -> 0xFF 0x00 0x00.</summary>
    private static byte[] ApplyUnsynchronisation(byte[] data)
    {
        var sb = new MemoryStream();
        for (int i = 0; i < data.Length; i++)
        {
            sb.WriteByte(data[i]);
            if (data[i] == 0xFF && i + 1 < data.Length && data[i + 1] == 0x00) sb.WriteByte(0x00);
        }
        return sb.ToArray();
    }

    // ---------- MP3 / ID3v1 ----------

    [Fact]
    public void Id3v1_Only()
    {
        var tags = ReadBytes(Concat(FakeAudio(), Id3v1("Vinz", "Greip")));
        Assert.Equal("Vinz", tags.Artist);
        Assert.Equal("Greip", tags.Album);
        Assert.Null(tags.Art);
    }

    [Fact]
    public void Id3v2PreferredOverV1_MergeFillsGaps()
    {
        var body = Id3Text("TPE1", "V2 Artist", 3, 4);
        var file = Concat(Id3v2(4, body), FakeAudio(), Id3v1("V1 Artist", "V1 Album"));
        var tags = ReadBytes(file);
        Assert.Equal("V2 Artist", tags.Artist); // v2 wins
        Assert.Equal("V1 Album", tags.Album);   // v1 fills the gap
    }

    // ---------- FLAC ----------

    [Fact]
    public void Flac_VorbisComment_CaseInsensitive()
    {
        var vc = FlacVorbisComment(("artist", "klovner i kamp"), ("album", "Fritt Vilt EP"), ("title", "Fritt Vilt"));
        var file = Concat(new byte[] { (byte)'f', (byte)'L', (byte)'a', (byte)'C' },
            FlacBlock(4, vc), FlacBlock(1, new byte[8], last: true), FakeAudio());
        var tags = ReadBytes(file);
        Assert.Equal("klovner i kamp", tags.Artist);
        Assert.Equal("Fritt Vilt EP", tags.Album);
    }

    [Fact]
    public void Flac_PictureBlock_FrontCover()
    {
        var pic = FlacPicture(3, "image/png", ImageBytes);
        var file = Concat(new byte[] { (byte)'f', (byte)'L', (byte)'a', (byte)'C' },
            FlacBlock(6, pic), FlacBlock(1, new byte[8], last: true), FakeAudio());
        var tags = ReadBytes(file);
        Assert.Equal(ImageBytes, tags.Art);
    }

    [Fact]
    public void Flac_MetadataBlockPicture_Base64()
    {
        var picBlock = FlacPicture(3, "image/jpeg", ImageBytes);
        var vc = FlacVorbisComment(
            ("artist", "X"),
            ("METADATA_BLOCK_PICTURE", Convert.ToBase64String(picBlock)));
        var file = Concat(new byte[] { (byte)'f', (byte)'L', (byte)'a', (byte)'C' },
            FlacBlock(4, vc), FlacBlock(1, new byte[8], last: true), FakeAudio());
        var tags = ReadBytes(file);
        Assert.Equal(ImageBytes, tags.Art);
        Assert.Equal("X", tags.Artist);
    }

    // ---------- MP4 / ilst ----------

    [Fact]
    public void Mp4_Ilst_ArtistAlbumArt()
    {
        var ilstItems = Concat(
            Mp4Atom("\u00A9ART", Mp4DataAtom(Encoding.UTF8.GetBytes("Jo Nesbø"), 1)),
            Mp4Atom("\u00A9alb", Mp4DataAtom(Encoding.UTF8.GetBytes("Sjalusimannen"), 1)),
            Mp4Atom("covr", Mp4DataAtom(ImageBytes, 0x0E)));
        var ilst = Mp4Atom("ilst", ilstItems);
        var meta = Mp4Atom("meta", Concat(Be32(0), ilst)); // full atom: version/flags then children
        var udta = Mp4Atom("udta", meta);
        var moov = Mp4Atom("moov", udta);
        var ftyp = Mp4Atom("ftyp", Encoding.Latin1.GetBytes("M4B \0"));
        var tags = ReadBytes(Concat(ftyp, moov, FakeAudio()));
        Assert.Equal("Jo Nesbø", tags.Artist);
        Assert.Equal("Sjalusimannen", tags.Album);
        Assert.Equal(ImageBytes, tags.Art);
    }

    [Fact]
    public void Mp4_Latin1Text_Encoding0()
    {
        var ilst = Mp4Atom("ilst", Mp4Atom("\u00A9ART", Mp4DataAtom(Encoding.Latin1.GetBytes("ÆRG"), 0)));
        var meta = Mp4Atom("meta", Concat(Be32(0), ilst));
        var moov = Mp4Atom("moov", Mp4Atom("udta", meta));
        var tags = ReadBytes(Concat(Mp4Atom("ftyp", new byte[8]), moov, FakeAudio()));
        Assert.Equal("ÆRG", tags.Artist);
    }

    // ---------- robustness ----------

    [Fact]
    public void GarbageFile_ReturnsEmpty_NoThrow()
    {
        var tags = ReadBytes(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 });
        Assert.Null(tags.Artist);
        Assert.Null(tags.Album);
        Assert.Null(tags.Art);
    }

    [Fact]
    public void TruncatedId3_NoThrow()
    {
        // Valid ID3v2 header claiming a large tag, but the file is cut short.
        var header = new List<byte> { (byte)'I', (byte)'D', (byte)'3', 4, 0, 0 };
        header.AddRange(Synchsafe(1000));
        var tags = ReadBytes(Concat(header.ToArray(), new byte[20]));
        Assert.NotNull(tags); // must not throw; partial/empty is fine
    }

    [Fact]
    public void MissingFile_ReturnsEmpty()
    {
        var tags = TagReader.Read(Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid() + ".mp3"));
        Assert.Null(tags.Artist);
        Assert.Null(tags.Album);
        Assert.Null(tags.Art);
    }

    [Fact]
    public void Id3v2_MalformedFrameId_StopsGracefully()
    {
        // A frame with a non-alphanumeric ID must stop parsing, not crash or run away.
        var bad = Concat(new byte[] { 0xC1, 0xDE, 0x00, 0x10 }, Be32(4), new byte[] { 0, 0 }, new byte[4]);
        var body = Concat(Id3Text("TPE1", "Good", 3, 4), bad, Id3Text("TALB", "Never", 3, 4));
        var tags = ReadBytes(Concat(Id3v2(4, body), FakeAudio()));
        Assert.Equal("Good", tags.Artist);
        Assert.Null(tags.Album); // parsing stopped at the malformed frame
    }
}
