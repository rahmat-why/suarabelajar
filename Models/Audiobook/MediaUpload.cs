namespace suara_belajar.Models;

internal static class MediaUpload
{
    public static bool IsSafeId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 100 &&
        id == id.Trim() && id is not "." and not ".." && !id.EndsWith('.') &&
        !id.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c));

    public static bool IsImage(IFormFile file, bool jpegOnly = false)
    {
        if (file.Length < 12 || file.Length > 10 * 1024 * 1024) return false;
        using var stream = file.OpenReadStream();
        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        return ext switch
        {
            ".jpeg" or ".jpg" => header[0] == 0xff && header[1] == 0xd8 && header[2] == 0xff,
            ".png" when !jpegOnly => header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
            ".webp" when !jpegOnly => header[..4].SequenceEqual("RIFF"u8) && header[8..].SequenceEqual("WEBP"u8),
            _ => false
        };
    }

    public const int MaxTrialAudioBytes = 100 * 1024 * 1024;

    public static string? TrialMp3Error(IFormFile file)
    {
        if (file.Length > MaxTrialAudioBytes) return "Trial audio exceeds the 100 MB limit.";
        if (file.Length == 0) return "The trial audio file is empty.";
        if (!Path.GetExtension(file.FileName).Equals(".mp3", StringComparison.OrdinalIgnoreCase))
            return "Choose a file with the .mp3 extension.";

        using var stream = file.OpenReadStream();
        Span<byte> tag = stackalloc byte[10];
        long start = 0;
        if (stream.ReadAtLeast(tag, tag.Length, false) == tag.Length &&
            tag[..3].SequenceEqual("ID3"u8) && tag[3] is >= 2 and <= 4 &&
            ((tag[6] | tag[7] | tag[8] | tag[9]) & 0x80) == 0)
        {
            int tagLength = (tag[6] << 21) | (tag[7] << 14) | (tag[8] << 7) | tag[9];
            long afterTag = 10L + tagLength + (tag[3] == 4 && (tag[5] & 0x10) != 0 ? 10 : 0);
            if (afterTag <= file.Length) start = afterTag;
        }

        // Allow encoder padding or metadata before the first audio frame without scanning the whole upload.
        stream.Position = start;
        var bytes = new byte[(int)Math.Min(file.Length - start, 256 * 1024)];
        int read = stream.ReadAtLeast(bytes, bytes.Length, false);
        for (int offset = 0; offset <= read - 4; offset++)
        {
            var header = bytes.AsSpan(offset, 4);
            int frameLength = Mp3FrameLength(header);
            if (frameLength == 0) continue;

            int next = offset + frameLength;
            if (start + next == file.Length) return null;
            if (next > read - 4) continue;
            var nextHeader = bytes.AsSpan(next, 4);
            // Version and sample rate must agree; bitrate may change for VBR.
            if (Mp3FrameLength(nextHeader) > 0 && (header[1] & 0x18) == (nextHeader[1] & 0x18) &&
                (header[2] & 0x0c) == (nextHeader[2] & 0x0c)) return null;
        }

        return "No valid MP3 audio was found in this file. Export it as MP3 and try again.";
    }

    private static int Mp3FrameLength(ReadOnlySpan<byte> header)
    {
        int version = (header[1] >> 3) & 3;
        int bitrateIndex = header[2] >> 4;
        int sampleRateIndex = (header[2] >> 2) & 3;
        if (header[0] != 0xff || (header[1] & 0xe6) != 0xe2 || version == 1 ||
            bitrateIndex is 0 or 15 || sampleRateIndex == 3) return 0;

        ReadOnlySpan<int> mpeg1Bitrates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        ReadOnlySpan<int> mpeg2Bitrates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        ReadOnlySpan<int> sampleRates = [44100, 48000, 32000];
        int sampleRate = sampleRates[sampleRateIndex] / (version == 3 ? 1 : version == 2 ? 2 : 4);
        int bitrate = version == 3 ? mpeg1Bitrates[bitrateIndex] : mpeg2Bitrates[bitrateIndex];
        return (version == 3 ? 144000 : 72000) * bitrate / sampleRate + ((header[2] >> 1) & 1);
    }
}

// Stage uploads beside the destination so publication is atomic on the same volume.
internal sealed class StagedMedia : IDisposable
{
    private readonly string _path;
    private readonly string _temporary;
    private readonly string _backup;
    private bool _published;
    private bool _committed;

    public StagedMedia(IFormFile file, string path)
    {
        _path = path;
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        _temporary = Path.Combine(folder, $".{Guid.NewGuid():N}.upload");
        _backup = _temporary + ".bak";
        try
        {
            using var stream = new FileStream(_temporary, FileMode.CreateNew);
            file.CopyTo(stream);
        }
        catch
        {
            File.Delete(_temporary);
            throw;
        }
    }

    public void Publish(bool replace = false)
    {
        if (replace && File.Exists(_path)) File.Replace(_temporary, _path, _backup);
        else File.Move(_temporary, _path);
        _published = true;
    }

    public void Commit() => _committed = true;

    public void Dispose()
    {
        if (_published && !_committed)
        {
            if (File.Exists(_backup)) File.Move(_backup, _path, overwrite: true);
            else File.Delete(_path);
        }
        File.Delete(_temporary);
        File.Delete(_backup);
    }
}
