using System.Text;

namespace RetroAmp.Core;

/// <summary>
/// Tag metadata read from an audio file: artist, album and embedded cover art. Parity with the
/// Android reference's <c>MediaLibrary.Info</c> (art/artist/album); bitrate is computed separately
/// by the app-layer reader from file size and duration.
///
/// Hand-rolled parsers for the containers in <see cref="AudioFormats"/> — zero new dependencies,
/// matching the project's hand-rolled-decoding precedent (see the Windows-1252 table in
/// <see cref="MediaLibrary"/>). Supported: MP3 (ID3v1 + ID3v2.2/2.3/2.4), FLAC (Vorbis comments +
/// PICTURE block) and MP4/M4A/AAC (ilst atoms). The layouts were validated against real files in
/// the owner's collection (ID3v2.4 MP3s, FLAC Vorbis comments, MP4 ilst data atoms).
///
/// Not parsed (documented limitation): WMA/ASF and OGG/Opus tags, and WAV carries no tags. For
/// those the LCD falls back to the drawn disc and the file-name title — exactly as the Android
/// original does for a file that carries no metadata.
/// </summary>
public sealed record Tags(string? Artist, string? Album, byte[]? Art);

public static class TagReader
{
    private const int MaxMetadataBytes = 40 * 1024 * 1024;  // sanity cap for a metadata block
    private const int MaxArtBytes = 20 * 1024 * 1024;       // sanity cap for embedded artwork

    /// <summary>Reads artist/album/art from <paramref name="path"/>. Never throws: any failure
    /// (missing file, unreadable, malformed tag) yields empty tags so the LCD falls back.</summary>
    public static Tags Read(string path)
    {
        try
        {
            // FileShare.ReadWrite: the file may be open for playback (Media Foundation) while we read.
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Read(fs, fs.Length);
        }
        catch (Exception)
        {
            return Empty;
        }
    }

    private static readonly Tags Empty = new(null, null, null);

    private static Tags Read(FileStream fs, long len)
    {
        if (len < 4) return Empty;
        var head = new byte[12];
        if (ReadAt(fs, 0, head, head.Length) < 4) return Empty;

        // ID3v2 tag at the start ("ID3").
        if (head[0] == (byte)'I' && head[1] == (byte)'D' && head[2] == (byte)'3')
        {
            var v2 = ReadId3v2(fs, head, len);
            if (v2.Artist == null || v2.Album == null || v2.Art == null)
                v2 = Merge(v2, ReadId3v1(fs, len));
            return v2;
        }
        // Native FLAC ("fLaC").
        if (head[0] == (byte)'f' && head[1] == (byte)'L' && head[2] == (byte)'a' && head[3] == (byte)'C')
            return ReadFlac(fs, len);
        // ISO BMFF / MP4 ("....ftyp").
        if (head[4] == (byte)'f' && head[5] == (byte)'t' && head[6] == (byte)'y' && head[7] == (byte)'p')
            return ReadMp4(fs, len);

        // No recognised container header: fall back to an ID3v1 tag at the end (a raw MP3 with
        // only a v1 tag, or anything else — ReadId3v1 returns Empty when there is no "TAG").
        return ReadId3v1(fs, len);
    }

    // ---------- helpers ----------

    private static int ReadAt(FileStream fs, long offset, byte[] buffer, int count)
    {
        if (offset < 0 || offset >= fs.Length || count <= 0) return 0;
        fs.Seek(offset, SeekOrigin.Begin);
        int total = 0;
        while (total < count)
        {
            int n = fs.Read(buffer, total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private static byte[] ReadSlice(FileStream fs, long offset, int count)
    {
        if (count <= 0) return Array.Empty<byte>();
        var buf = new byte[count];
        int n = ReadAt(fs, offset, buf, count);
        if (n < count) Array.Resize(ref buf, n);
        return buf;
    }

    private static int Synchsafe(byte[] b, int off) =>
        (b[off] << 21) | (b[off + 1] << 14) | (b[off + 2] << 7) | b[off + 3];

    private static int BE32(byte[] b, int off) =>
        (b[off] << 24) | (b[off + 1] << 16) | (b[off + 2] << 8) | b[off + 3];

    private static int LE32(byte[] b, int off) =>
        b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24);

    private static string Ascii(byte[] b, int off, int count)
    {
        var sb = new StringBuilder(count);
        for (int i = 0; i < count && off + i < b.Length; i++) sb.Append((char)b[off + i]);
        return sb.ToString();
    }

    private static Tags Merge(Tags primary, Tags fallback) =>
        new(primary.Artist ?? fallback.Artist, primary.Album ?? fallback.Album, primary.Art ?? fallback.Art);

    private static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim('\0', ' ', '\t', '\r', '\n');
        return s.Length == 0 ? null : s;
    }

    // ---------- ID3v2 (MP3) ----------

    private static Tags ReadId3v2(FileStream fs, byte[] head, long len)
    {
        int ver = head[3];                 // 2, 3 or 4
        int flags = head[5];
        int tagSize = Synchsafe(head, 6);
        if (tagSize < 0 || ver < 2 || ver > 4) return Empty;

        long bodyLen = Math.Min(tagSize, Math.Min(MaxMetadataBytes, len - 10));
        if (bodyLen <= 0) return Empty;
        byte[] body = ReadSlice(fs, 10, (int)bodyLen);
        int bn = body.Length;

        bool unsync = (flags & 0x80) != 0;
        if (unsync)
        {
            body = RemoveUnsynchronisation(body, bn);
            bn = body.Length;
        }

        int off = 0;
        // Extended header (rare): skip it best-effort. A wrong skip degrades to "no frames parsed"
        // (the frame loop validates IDs and stops), never a crash.
        if ((flags & 0x40) != 0 && off + 4 <= bn)
        {
            int extSize = ver >= 4 ? Synchsafe(body, off) : BE32(body, off);
            if (extSize > 0) off += 4 + Math.Min(extSize, bn - off - 4);
        }

        int idLen = ver == 2 ? 3 : 4;
        int headerLen = ver == 2 ? 6 : 10;

        string? tpe1 = null, tpe2 = null, talb = null;
        byte[]? artFirst = null, artFront = null;

        while (off + headerLen <= bn)
        {
            string id = Ascii(body, off, idLen);
            if (!IsValidFrameId(id, ver)) break;   // padding or malformed -> stop

            int fsz;
            int payloadOff;
            if (ver == 2)
            {
                fsz = (body[off + 3] << 16) | (body[off + 4] << 8) | body[off + 5];
                payloadOff = off + 6;
            }
            else
            {
                fsz = ver >= 4 ? Synchsafe(body, off + 4) : BE32(body, off + 4);
                payloadOff = off + 10;
            }
            if (fsz <= 0 || payloadOff + fsz > bn) break;   // malformed frame -> stop

            int payloadStart = payloadOff;
            switch (id)
            {
                case "TPE1": case "TP1":
                    tpe1 ??= DecodeId3Text(body, payloadStart, fsz);
                    break;
                case "TPE2":
                    tpe2 ??= DecodeId3Text(body, payloadStart, fsz);
                    break;
                case "TALB": case "TAL":
                    talb ??= DecodeId3Text(body, payloadStart, fsz);
                    break;
                case "APIC": case "PIC":
                    var (img, ptype) = ExtractId3Picture(body, payloadStart, fsz, ver);
                    if (img != null)
                    {
                        artFirst ??= img;
                        if (ptype == 3) artFront ??= img;   // 0x03 = front cover
                    }
                    break;
            }
            off = payloadOff + fsz;
        }

        return new Tags(Clean(tpe1 ?? tpe2), Clean(talb), artFront ?? artFirst);
    }

    private static bool IsValidFrameId(string id, int ver)
    {
        foreach (char c in id)
        {
            bool ok = c is >= 'A' and <= 'Z' or >= '0' and <= '9';
            if (!ok) return false;
        }
        return id.Length == (ver == 2 ? 3 : 4);
    }

    /// <summary>Undo ID3 unsynchronisation: drop the stuffed 0x00 that follows each 0xFF.</summary>
    private static byte[] RemoveUnsynchronisation(byte[] data, int count)
    {
        var result = new byte[count];
        int w = 0;
        for (int i = 0; i < count; i++)
        {
            result[w++] = data[i];
            // 0xFF 0x00 -> 0xFF: keep the 0xFF, skip the stuffed 0x00.
            if (data[i] == 0xFF && i + 1 < count && data[i + 1] == 0x00) i++;
        }
        Array.Resize(ref result, w);
        return result;
    }

    /// <summary>Decodes an ID3v2 text frame payload: [encoding byte][text, NUL-separated].</summary>
    private static string? DecodeId3Text(byte[] body, int start, int size)
    {
        if (size < 1) return null;
        int enc = body[start];
        int dataStart = start + 1;
        int dataLen = size - 1;
        if (dataLen <= 0) return null;

        string s = enc switch
        {
            0 => Encoding.Latin1.GetString(body, dataStart, dataLen),
            1 => DecodeUtf16Bom(body, dataStart, dataLen),
            2 => Encoding.BigEndianUnicode.GetString(body, dataStart, dataLen),
            _ => SafeUtf8(body, dataStart, dataLen),
        };
        int nul = s.IndexOf('\0');
        if (nul >= 0) s = s.Substring(0, nul);
        return Clean(s);
    }

    private static string DecodeUtf16Bom(byte[] b, int off, int len)
    {
        if (len >= 2 && b[off] == 0xFF && b[off + 1] == 0xFE)
            return Encoding.Unicode.GetString(b, off + 2, len - 2);
        if (len >= 2 && b[off] == 0xFE && b[off + 1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(b, off + 2, len - 2);
        return Encoding.Unicode.GetString(b, off, len);
    }

    private static string SafeUtf8(byte[] b, int off, int len)
    {
        try { return Encoding.UTF8.GetString(b, off, len); }
        catch (Exception) { return Encoding.Latin1.GetString(b, off, len); }
    }

    /// <summary>
    /// Extracts the image + picture type from an APIC (v2.3/2.4) or PIC (v2.2) frame.
    /// APIC: [enc][MIME latin-1 NUL][type byte][desc per enc, NUL-terminated][image].
    /// PIC:  [enc][format 3 ascii][desc per enc, NUL-terminated][image] (no type byte).
    /// </summary>
    private static (byte[]? Image, int Type) ExtractId3Picture(byte[] body, int start, int size, int ver)
    {
        if (size < 4) return (null, -1);
        int enc = body[start];
        int p = start + 1;
        int end = start + size;
        int type = -1;

        if (ver >= 3) // APIC: MIME is always ISO-8869-1, NUL-terminated
        {
            int mimeEnd = p;
            while (mimeEnd < end && body[mimeEnd] != 0) mimeEnd++;
            if (mimeEnd >= end) return (null, -1);
            p = mimeEnd + 1;
            if (p >= end) return (null, -1);
            type = body[p];
            p++;
        }

        // Description: encoded per `enc`, NUL-terminated. Skip past it.
        p = FindTextEnd(body, p, end, enc);
        if (p < 0) return (null, type);   // no terminator -> no image

        int imgLen = end - p;
        if (imgLen <= 0 || imgLen > MaxArtBytes) return (null, type);
        var img = new byte[imgLen];
        Array.Copy(body, p, img, 0, imgLen);
        return (img, type);
    }

    /// <summary>Returns the offset just past the NUL terminator of an encoded string, or -1.</summary>
    private static int FindTextEnd(byte[] b, int start, int end, int enc)
    {
        if (enc == 1 || enc == 2)
        {
            for (int i = start; i + 1 < end; i++)
                if (b[i] == 0 && b[i + 1] == 0) return i + 2;
            return -1;
        }
        for (int i = start; i < end; i++)
            if (b[i] == 0) return i + 1;
        return -1;
    }

    // ---------- ID3v1 / v1.1 (MP3 fallback) ----------

    private static Tags ReadId3v1(FileStream fs, long len)
    {
        if (len < 128) return Empty;
        var tail = new byte[128];
        if (ReadAt(fs, len - 128, tail, 128) < 128) return Empty;
        if (tail[0] != (byte)'T' || tail[1] != (byte)'A' || tail[2] != (byte)'G') return Empty;
        // title[3..33), artist[33..63), album[63..93) — latin-1, NUL/space padded. No artwork in v1.
        return new Tags(Clean(Id3v1Field(tail, 33, 30)), Clean(Id3v1Field(tail, 63, 30)), null);
    }

    private static string Id3v1Field(byte[] t, int off, int count)
    {
        int end = off;
        while (end < off + count && t[end] != 0) end++;
        return Encoding.Latin1.GetString(t, off, end - off);
    }

    // ---------- FLAC ----------

    private static Tags ReadFlac(FileStream fs, long len)
    {
        string? artist = null, albumArtist = null, album = null;
        byte[]? artFirst = null, artFront = null;
        long off = 4; // skip "fLaC"

        while (off + 4 <= len)
        {
            var hdr = ReadSlice(fs, off, 4);
            if (hdr.Length < 4) break;
            bool last = (hdr[0] & 0x80) != 0;
            int btype = hdr[0] & 0x7F;
            int blen = (hdr[1] << 16) | (hdr[2] << 8) | hdr[3];   // 24-bit length
            if (blen < 0 || blen > MaxMetadataBytes || off + 4 + blen > len) break;

            var block = ReadSlice(fs, off + 4, blen);
            if (block.Length < blen) break;

            if (btype == 4) // VORBIS_COMMENT
            {
                ParseVorbisComment(block, ref artist, ref albumArtist, ref album, ref artFirst, ref artFront);
            }
            else if (btype == 6) // PICTURE
            {
                var (img, ptype) = ParseFlacPicture(block);
                if (img != null) { artFirst ??= img; if (ptype == 3) artFront ??= img; }
            }

            off += 4 + blen;
            if (last) break;
        }
        return new Tags(Clean(artist ?? albumArtist), Clean(album), artFront ?? artFirst);
    }

    /// <summary>Vorbis comment: [LE32 vendorLen][vendor][LE32 count]([LE32 len][comment])…
    /// Keys are case-insensitive; ARTIST/ALBUMARTIST/ALBUM and METADATA_BLOCK_PICTURE (base64).</summary>
    private static void ParseVorbisComment(byte[] b, ref string? artist, ref string? albumArtist,
        ref string? album, ref byte[]? artFirst, ref byte[]? artFront)
    {
        int p = 0;
        if (p + 4 > b.Length) return;
        int vlen = LE32(b, p); p += 4;
        if (vlen < 0 || p + vlen > b.Length) return;
        p += vlen;
        if (p + 4 > b.Length) return;
        int count = LE32(b, p); p += 4;
        if (count < 0 || count > 100_000) return;

        for (int i = 0; i < count && p + 4 <= b.Length; i++)
        {
            int clen = LE32(b, p); p += 4;
            if (clen < 0 || p + clen > b.Length) break;
            string comment = Encoding.UTF8.GetString(b, p, clen);
            p += clen;
            int eq = comment.IndexOf('=');
            if (eq <= 0) continue;
            string key = comment.Substring(0, eq).Trim().ToUpperInvariant();
            string val = comment.Substring(eq + 1);
            switch (key)
            {
                case "ARTIST":
                    if (string.IsNullOrWhiteSpace(val)) break;
                    artist ??= val;
                    break;
                case "ALBUMARTIST":
                    if (string.IsNullOrWhiteSpace(val)) break;
                    albumArtist ??= val;
                    break;
                case "ALBUM":
                    if (string.IsNullOrWhiteSpace(val)) break;
                    album ??= val;
                    break;
                case "METADATA_BLOCK_PICTURE":
                    try
                    {
                        var img = Convert.FromBase64String(val.Trim());
                        var (parsed, ptype) = ParseFlacPicture(img);
                        if (parsed != null) { artFirst ??= parsed; if (ptype == 3) artFront ??= parsed; }
                    }
                    catch (FormatException) { /* not valid base64; ignore */ }
                    break;
            }
        }
    }

    /// <summary>FLAC PICTURE: [BE32 type][BE32 mimeLen][mime][BE32 descLen][desc][BE32 w][h][depth][colors][image].</summary>
    private static (byte[]? Image, int Type) ParseFlacPicture(byte[] b)
    {
        int p = 0;
        if (p + 4 > b.Length) return (null, -1);
        int ptype = BE32(b, p); p += 4;
        if (p + 4 > b.Length) return (null, ptype);
        int mimeLen = BE32(b, p); p += 4;
        if (mimeLen < 0 || p + mimeLen > b.Length) return (null, ptype);
        p += mimeLen;
        if (p + 4 > b.Length) return (null, ptype);
        int descLen = BE32(b, p); p += 4;
        if (descLen < 0 || p + descLen > b.Length) return (null, ptype);
        p += descLen;
        p += 16; // width, height, depth, colors
        if (p > b.Length) return (null, ptype);
        int imgLen = b.Length - p;
        if (imgLen <= 0 || imgLen > MaxArtBytes) return (null, ptype);
        var img = new byte[imgLen];
        Array.Copy(b, p, img, 0, imgLen);
        return (img, ptype);
    }

    // ---------- MP4 / M4A / AAC (ilst) ----------

    private static Tags ReadMp4(FileStream fs, long len)
    {
        var ilst = FindIlst(fs, 0, len, 0);
        if (ilst == null) return Empty;
        return ParseIlst(fs, ilst.Value.off, ilst.Value.end);
    }

    /// <summary>Finds the <c>ilst</c> atom (bounded depth). <c>meta</c> is a full atom: its children
    /// start 4 bytes after the header (version/flags).</summary>
    private static (long off, long end)? FindIlst(FileStream fs, long off, long end, int depth)
    {
        if (depth > 6) return null;
        foreach (var (type, payOff, payEnd) in Atoms(fs, off, end))
        {
            if (type == "ilst") return (payOff, payEnd);
            if (type == "meta")
            {
                if (payOff + 4 <= payEnd)
                {
                    var r = FindIlst(fs, payOff + 4, payEnd, depth + 1);
                    if (r != null) return r;
                }
            }
            else if (type is "moov" or "udta" or "trak" or "mdia" or "minf" or "stbl")
            {
                var r = FindIlst(fs, payOff, payEnd, depth + 1);
                if (r != null) return r;
            }
        }
        return null;
    }

    /// <summary>Enumerates child atoms in [off, end). Yields (type, payloadOff, payloadEnd).
    /// Handles 64-bit largesize (size==1) and size==0 (extends to end); stops on malformed atoms.</summary>
    private static IEnumerable<(string Type, long PayOff, long PayEnd)> Atoms(FileStream fs, long off, long end)
    {
        long p = off;
        while (p + 8 <= end)
        {
            var hdr = ReadSlice(fs, p, 8);
            if (hdr.Length < 8) yield break;
            uint size32 = (uint)BE32(hdr, 0);
            string type = Ascii(hdr, 4, 4);
            long payOff = p + 8;
            long size = size32;
            if (size32 == 1)
            {
                var lg = ReadSlice(fs, p + 8, 8);
                if (lg.Length < 8) yield break;
                size = 0;
                for (int i = 0; i < 8; i++) size = (size << 8) | lg[i];
                payOff = p + 16;
            }
            else if (size32 == 0)
            {
                size = end - p;
            }
            long payEnd = payOff + (size - 8);
            if (size < 8 || payEnd > end || payOff > end) yield break;
            yield return (type, payOff, payEnd);
            p = payEnd;
        }
    }

    private static Tags ParseIlst(FileStream fs, long off, long end)
    {
        string? artist = null, albumArtist = null, album = null;
        byte[]? art = null;

        foreach (var (itemType, itemOff, itemEnd) in Atoms(fs, off, end))
        {
            foreach (var (dataType, dataOff, dataEnd) in Atoms(fs, itemOff, itemEnd))
            {
                if (dataType != "data") continue;
                // The data atom carries an 8-byte sub-header after size+'data':
                //   [uint32 info (low byte = encoding: 1=UTF-8, 0=ISO-8869-1, 0x0D=JPEG, 0x0E=PNG)]
                //   [uint32 reserved]
                // then the payload. Validated against real ilst atoms (©nam/©ART/covr).
                var sub = ReadSlice(fs, dataOff, (int)Math.Min(dataEnd - dataOff, MaxMetadataBytes));
                if (sub.Length < 9) continue;
                int encoding = sub[3];
                var payload = sub[8..];
                if (payload.Length == 0) continue;

                switch (itemType)
                {
                    case "\u00A9ART": // ©ART
                        if (artist == null) artist = DecodeMp4Text(payload, encoding);
                        break;
                    case "aART":
                        if (albumArtist == null) albumArtist = DecodeMp4Text(payload, encoding);
                        break;
                    case "\u00A9alb": // ©alb
                        if (album == null) album = DecodeMp4Text(payload, encoding);
                        break;
                    case "covr":
                        // p11: cap the art like the ID3/FLAC paths — a covr payload can reach
                        // MaxMetadataBytes (40 MB) and would otherwise be decoded as a one-shot
                        // byte[] on the UI thread at track change.
                        if (payload.Length <= MaxArtBytes) art ??= payload;
                        break;
                }
            }
        }
        return new Tags(Clean(artist ?? albumArtist), Clean(album), art);
    }

    private static string? DecodeMp4Text(byte[] payload, int encoding)
    {
        string s = encoding == 0
            ? Encoding.Latin1.GetString(payload)
            : SafeUtf8(payload, 0, payload.Length);
        int nul = s.IndexOf('\0');
        if (nul >= 0) s = s.Substring(0, nul);
        return Clean(s);
    }
}
