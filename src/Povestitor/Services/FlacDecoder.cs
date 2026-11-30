using System.Security.Cryptography;

namespace Povestitor.Services;

/// <summary>
/// A small FLAC decoder (written from the format specification) that turns a .flac file into a PCM .wav file.
/// Why: Windows plays FLAC but cannot speed it up, and its converter refuses FLAC as input; a WAV copy plays at any speed.
/// Handles 8 to 24-bit, 1 to 8 channels, fixed and LPC subframes, both Rice codings. Checks the result against the MD5 the file carries.
/// </summary>
/// <summary>
/// WAV copies of FLAC tracks, made so they can play faster than 1×. Kept in Data\Cache\Speed, newest few only.
/// </summary>
public static class SpeedCopies
{
    /// <summary>Longer single files would make WAV copies of several GB; those stay FLAC and keep 1× at most.</summary>
    public const double MaxSeconds = 2 * 3600;
    private const int Keep = 6;

    public static string Folder => Path.Combine(LibraryStore.DataDir, "Cache", "Speed");

    public static bool IsFlac(string path) => Path.GetExtension(path).Equals(".flac", StringComparison.OrdinalIgnoreCase);

    public static string PathFor(string flacPath)
    {
        var file = new FileInfo(flacPath);
        var key = $"{file.FullName.ToLowerInvariant()}|{(file.Exists ? file.Length : 0)}|{(file.Exists ? file.LastWriteTimeUtc.Ticks : 0)}";
        var hash = Convert.ToHexString(SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..20];
        return Path.Combine(Folder, hash + ".wav");
    }

    /// <summary>Makes the copy if it is not there yet (safe to call from several threads for different files).</summary>
    public static string Make(string flacPath)
    {
        var wav = PathFor(flacPath);
        if (File.Exists(wav)) { File.SetLastWriteTimeUtc(wav, DateTime.UtcNow); return wav; }
        Directory.CreateDirectory(Folder);
        var (_, md5) = FlacDecoder.ToWav(flacPath, wav);
        if (md5 == false) { File.Delete(wav); throw new InvalidDataException("the decoded audio did not match the file's checksum"); }
        Trim(wav);
        return wav;
    }

    private static void Trim(string keep)
    {
        try
        {
            foreach (var old in new DirectoryInfo(Folder).GetFiles("*.wav").OrderByDescending(f => f.LastWriteTimeUtc).Skip(Keep))
                if (!old.FullName.Equals(keep, StringComparison.OrdinalIgnoreCase)) old.Delete();
            foreach (var part in new DirectoryInfo(Folder).GetFiles("*.part").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1)))
                part.Delete();
        }
        catch
        {
            // A copy in use stays until next time.
        }
    }
}

public static class FlacDecoder
{
    public sealed record Info(int SampleRate, int Channels, int BitsPerSample, long TotalSamples, byte[] Md5);

    /// <summary>Decodes <paramref name="flacPath"/> into <paramref name="wavPath"/>. Returns the stream info and whether the MD5 matched (null when the file has none).</summary>
    public static (Info Info, bool? Md5Ok) ToWav(string flacPath, string wavPath, CancellationToken cancel = default)
    {
        using var input = new FileStream(flacPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 20);
        var reader = new BitReader(input);
        var info = ReadHeader(reader);
        if (info.BitsPerSample is not (8 or 16 or 24)) throw new NotSupportedException($"{info.BitsPerSample}-bit FLAC is not supported");

        var bytesPerSample = info.BitsPerSample / 8;
        var temp = wavPath + ".part";
        using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        using (var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5))
        {
            WriteWavHeader(output, info, 0);
            long frames = 0;
            var block = new int[info.Channels][];
            byte[] buffer = Array.Empty<byte>();
            while ((info.TotalSamples == 0 || frames < info.TotalSamples) && DecodeFrame(reader, info, ref block) is var count and > 0)
            {
                cancel.ThrowIfCancellationRequested();
                var size = count * info.Channels * bytesPerSample;
                if (buffer.Length < size) buffer = new byte[size];
                var at = 0;
                for (var i = 0; i < count; i++)
                    for (var ch = 0; ch < info.Channels; ch++)
                    {
                        var v = block[ch][i];
                        if (bytesPerSample == 1) { buffer[at++] = (byte)(v + 128); continue; }   // WAV 8-bit is unsigned
                        buffer[at++] = (byte)v;
                        buffer[at++] = (byte)(v >> 8);
                        if (bytesPerSample == 3) buffer[at++] = (byte)(v >> 16);
                    }
                output.Write(buffer, 0, size);
                // FLAC's MD5 is over signed little-endian samples, so 8-bit needs the sign back for the hash.
                if (bytesPerSample == 1) for (var i = 0; i < size; i++) buffer[i] -= 128;
                md5.AppendData(buffer, 0, size);
                frames += count;
            }
            output.Position = 0;
            WriteWavHeader(output, info, frames);

            var hasMd5 = info.Md5.Any(b => b != 0);
            bool? ok = hasMd5 ? md5.GetHashAndReset().AsSpan().SequenceEqual(info.Md5) : null;
            output.Dispose();
            File.Move(temp, wavPath, true);
            return (info, ok);
        }
    }

    // ------------------------------------------------------------------ header

    private static Info ReadHeader(BitReader r)
    {
        // Skip an ID3v2 tag some tools put in front.
        var magic = r.ReadUInt(32);
        if (magic >> 8 == 0x494433)                                   // "ID3"
        {
            r.ReadUInt(16);                                           // minor version and flags (the major version was magic's low byte)
            var size = 0;
            for (var i = 0; i < 4; i++) size = (size << 7) | (int)r.ReadUInt(8);
            r.Skip(size);                                             // the 10-byte tag header is read; skip its body
            magic = r.ReadUInt(32);
        }
        if (magic != 0x664C6143) throw new InvalidDataException("not a FLAC file");   // "fLaC"

        Info? info = null;
        bool last;
        do
        {
            last = r.ReadUInt(1) == 1;
            var type = r.ReadUInt(7);
            var length = (int)r.ReadUInt(24);
            if (type == 0)
            {
                r.ReadUInt(16); r.ReadUInt(16);                       // min / max block size
                r.ReadUInt(24); r.ReadUInt(24);                       // min / max frame size
                var rate = (int)r.ReadUInt(20);
                var channels = (int)r.ReadUInt(3) + 1;
                var bits = (int)r.ReadUInt(5) + 1;
                var total = ((long)r.ReadUInt(4) << 32) | r.ReadUInt(32);
                var md5 = new byte[16];
                for (var i = 0; i < 16; i++) md5[i] = (byte)r.ReadUInt(8);
                info = new Info(rate, channels, bits, total, md5);
            }
            else r.Skip(length);
        } while (!last);
        return info ?? throw new InvalidDataException("FLAC file has no STREAMINFO");
    }

    private static void WriteWavHeader(Stream s, Info info, long frames)
    {
        var bytesPerSample = info.BitsPerSample / 8;
        var data = frames * info.Channels * bytesPerSample;
        using var w = new BinaryWriter(s, System.Text.Encoding.ASCII, leaveOpen: true);
        w.Write("RIFF"u8);
        w.Write((uint)Math.Min(uint.MaxValue, 36 + data));
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)info.Channels);
        w.Write(info.SampleRate);
        w.Write(info.SampleRate * info.Channels * bytesPerSample);
        w.Write((short)(info.Channels * bytesPerSample));
        w.Write((short)info.BitsPerSample);
        w.Write("data"u8);
        w.Write((uint)Math.Min(uint.MaxValue, data));
    }

    // ------------------------------------------------------------------ frames

    /// <summary>Decodes one frame into <paramref name="block"/>; returns its sample count, or 0 at the end of the file.</summary>
    private static int DecodeFrame(BitReader r, Info info, ref int[][] block)
    {
        if (!r.TryAlignToSync()) return 0;                            // the 16 sync bits include the reserved and blocking-strategy bits
        var sizeCode = (int)r.ReadUInt(4);
        var rateCode = (int)r.ReadUInt(4);
        var channelCode = (int)r.ReadUInt(4);
        var bitsCode = (int)r.ReadUInt(3);
        r.ReadUInt(1);
        // Frame / sample number, UTF-8 style.
        var first = r.ReadUInt(8);
        var extra = 0;
        for (var mask = 0x80u; (first & mask) != 0 && mask > 1; mask >>= 1) extra++;
        for (var i = 1; i < extra; i++) r.ReadUInt(8);

        var size = sizeCode switch
        {
            1 => 192,
            >= 2 and <= 5 => 576 << (sizeCode - 2),
            6 => (int)r.ReadUInt(8) + 1,
            7 => (int)r.ReadUInt(16) + 1,
            >= 8 => 256 << (sizeCode - 8),
            _ => throw new InvalidDataException("reserved block size"),
        };
        if (rateCode == 12) r.ReadUInt(8);
        else if (rateCode is 13 or 14) r.ReadUInt(16);
        r.ReadUInt(8);                                                // header CRC-8

        var bits = bitsCode switch { 1 => 8, 2 => 12, 4 => 16, 5 => 20, 6 => 24, 7 => 32, _ => info.BitsPerSample };
        if (block.Length != info.Channels || block[0] == null || block[0].Length < size)
            block = Enumerable.Range(0, info.Channels).Select(_ => new int[Math.Max(size, 4608)]).ToArray();

        if (channelCode < 8)
        {
            for (var ch = 0; ch < channelCode + 1; ch++) DecodeSubframe(r, bits, size, block[ch]);
        }
        else
        {
            // Stereo decorrelation: the side channel carries one more bit.
            var sideIsFirst = channelCode == 9;
            DecodeSubframe(r, bits + (sideIsFirst ? 1 : 0), size, block[0]);
            DecodeSubframe(r, bits + (channelCode is 8 or 10 ? 1 : 0), size, block[1]);
            var a = block[0]; var b = block[1];
            for (var i = 0; i < size; i++)
            {
                switch (channelCode)
                {
                    case 8: b[i] = a[i] - b[i]; break;                // left-side
                    case 9: a[i] = a[i] + b[i]; break;                // side-right
                    default:                                          // mid-side
                        long mid = ((long)a[i] << 1) | (uint)(b[i] & 1);
                        long side = b[i];
                        a[i] = (int)((mid + side) >> 1);
                        b[i] = (int)((mid - side) >> 1);
                        break;
                }
            }
        }
        r.AlignToByte();
        r.ReadUInt(16);                                               // frame CRC-16
        return size;
    }

    private static void DecodeSubframe(BitReader r, int bits, int size, int[] output)
    {
        r.ReadUInt(1);
        var type = (int)r.ReadUInt(6);
        var wasted = 0;
        if (r.ReadUInt(1) == 1) { wasted = 1; while (r.ReadUInt(1) == 0) wasted++; }
        bits -= wasted;

        if (type == 0)
        {
            var v = r.ReadSigned(bits);
            for (var i = 0; i < size; i++) output[i] = v;
        }
        else if (type == 1)
        {
            for (var i = 0; i < size; i++) output[i] = r.ReadSigned(bits);
        }
        else if (type is >= 8 and <= 12)
        {
            var order = type - 8;
            for (var i = 0; i < order; i++) output[i] = r.ReadSigned(bits);
            ReadResidual(r, order, size, output);
            RestoreFixed(output, order, size);
        }
        else if (type >= 32)
        {
            var order = type - 31;
            for (var i = 0; i < order; i++) output[i] = r.ReadSigned(bits);
            var precision = (int)r.ReadUInt(4) + 1;
            var shift = r.ReadSigned(5);
            var coefs = new int[order];
            for (var i = 0; i < order; i++) coefs[i] = r.ReadSigned(precision);
            ReadResidual(r, order, size, output);
            for (var i = order; i < size; i++)
            {
                long sum = 0;
                for (var j = 0; j < order; j++) sum += (long)coefs[j] * output[i - 1 - j];
                output[i] += (int)(sum >> shift);
            }
        }
        else throw new InvalidDataException("reserved subframe type " + type);

        if (wasted > 0) for (var i = 0; i < size; i++) output[i] <<= wasted;
    }

    private static void RestoreFixed(int[] s, int order, int size)
    {
        for (var i = order; i < size; i++)
        {
            s[i] += order switch
            {
                1 => s[i - 1],
                2 => 2 * s[i - 1] - s[i - 2],
                3 => 3 * s[i - 1] - 3 * s[i - 2] + s[i - 3],
                4 => 4 * s[i - 1] - 6 * s[i - 2] + 4 * s[i - 3] - s[i - 4],
                _ => 0,
            };
        }
    }

    private static void ReadResidual(BitReader r, int warmup, int size, int[] output)
    {
        var method = (int)r.ReadUInt(2);
        if (method > 1) throw new InvalidDataException("reserved residual coding");
        var paramBits = method == 0 ? 4 : 5;
        var escape = method == 0 ? 15 : 31;
        var partitionOrder = (int)r.ReadUInt(4);
        var partitions = 1 << partitionOrder;
        var perPartition = size >> partitionOrder;
        var at = warmup;
        for (var p = 0; p < partitions; p++)
        {
            var count = p == 0 ? perPartition - warmup : perPartition;
            var param = (int)r.ReadUInt(paramBits);
            if (param == escape)
            {
                var raw = (int)r.ReadUInt(5);
                for (var i = 0; i < count; i++) output[at++] = raw == 0 ? 0 : r.ReadSigned(raw);
            }
            else
            {
                for (var i = 0; i < count; i++) output[at++] = r.ReadRice(param);
            }
        }
    }

    // ------------------------------------------------------------------ bits

    private sealed class BitReader(Stream stream)
    {
        private readonly byte[] _buffer = new byte[1 << 16];
        private int _length, _pos;
        private ulong _bits;
        private int _count;

        private int NextByte()
        {
            if (_pos == _length)
            {
                _length = stream.Read(_buffer, 0, _buffer.Length);
                _pos = 0;
                if (_length <= 0) return -1;
            }
            return _buffer[_pos++];
        }

        public uint ReadUInt(int n)
        {
            if (n == 0) return 0;
            while (_count < n)
            {
                var b = NextByte();
                if (b < 0) throw new EndOfStreamException();
                _bits = (_bits << 8) | (uint)b;
                _count += 8;
            }
            _count -= n;
            return (uint)((_bits >> _count) & ((1UL << n) - 1));
        }

        public int ReadSigned(int n)
        {
            if (n == 0) return 0;
            var v = ReadUInt(n);
            return (int)(v << (32 - n)) >> (32 - n);
        }

        public int ReadRice(int param)
        {
            uint q = 0;
            while (ReadUInt(1) == 0) q++;
            var v = (q << param) | ReadUInt(param);
            return (int)(v >> 1) ^ -(int)(v & 1);
        }

        public void AlignToByte() => _count -= _count % 8;

        public void Skip(int bytes)
        {
            AlignToByte();
            for (var i = 0; i < bytes; i++) ReadUInt(8);
        }

        /// <summary>Moves to the next frame sync code (0xFFF8 / 0xFFF9) and consumes it; false at the end of the file.</summary>
        public bool TryAlignToSync()
        {
            AlignToByte();
            try
            {
                var prev = ReadUInt(8);
                while (true)
                {
                    var cur = ReadUInt(8);
                    if (prev == 0xFF && (cur & 0xFE) == 0xF8) return true;
                    prev = cur;
                }
            }
            catch (EndOfStreamException)
            {
                return false;
            }
        }
    }
}
