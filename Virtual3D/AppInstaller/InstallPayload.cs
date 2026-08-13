using System.Diagnostics;

namespace AppInstaller;

/// <summary>
/// Locates the install payload zip without loading it at startup.
/// Production publishes append the zip to the end of the EXE (see tools/append-install-payload.ps1).
/// Dev builds can use a loose payload\Virtual3DAppInstaller.zip beside the exe.
/// </summary>
internal static class InstallPayload
{
    // ASCII "V3DP" stored little-endian.
    private const uint FooterMagic = 0x50334456;
    private const int FooterSize = 20;

    public static bool IsAvailable =>
        TryGetAppendedRange(out _, out _) ||
        TryGetLoosePayloadPath(out _) ||
        InstallerResources.HasEmbeddedPayloadZip;

    public static Stream? Open()
    {
        if (TryGetAppendedRange(out long offset, out long length))
        {
            string exePath = GetExePath();
            var baseStream = new FileStream(
                exePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 1 << 20,
                FileOptions.SequentialScan);
            return new BoundedStream(baseStream, offset, length);
        }

        if (TryGetLoosePayloadPath(out string? loosePath))
            return File.OpenRead(loosePath);

        return InstallerResources.OpenEmbeddedPayloadZip();
    }

    private static string GetExePath()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
            return processPath;

        return Process.GetCurrentProcess().MainModule?.FileName
            ?? throw new InvalidOperationException("Unable to resolve the installer executable path.");
    }

    private static bool TryGetLoosePayloadPath(out string? path)
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "payload", "Virtual3DAppInstaller.zip"),
            Path.Combine(baseDir, "Virtual3DAppInstaller.zip"),
        ];

        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                path = candidate;
                return true;
            }
        }

        path = null;
        return false;
    }

    private static bool TryGetAppendedRange(out long offset, out long length)
    {
        offset = 0;
        length = 0;

        string exePath = GetExePath();
        if (!File.Exists(exePath))
            return false;

        using var stream = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < FooterSize)
            return false;

        stream.Position = stream.Length - FooterSize;
        Span<byte> footer = stackalloc byte[FooterSize];
        if (stream.Read(footer) != FooterSize)
            return false;

        uint magic = BitConverter.ToUInt32(footer[..4]);
        if (magic != FooterMagic)
            return false;

        offset = BitConverter.ToInt64(footer[4..12]);
        length = BitConverter.ToInt64(footer[12..20]);

        if (offset < 0 || length <= 0 || offset + length > stream.Length - FooterSize)
            return false;

        return true;
    }
}

/// <summary>Exposes a byte range inside a larger seekable stream.</summary>
internal sealed class BoundedStream : Stream
{
    private readonly Stream _base;
    private readonly long _offset;
    private readonly long _length;

    public BoundedStream(Stream baseStream, long offset, long length)
    {
        if (!baseStream.CanSeek)
            throw new ArgumentException("Base stream must be seekable.", nameof(baseStream));

        _base = baseStream;
        _offset = offset;
        _length = length;
        _base.Position = offset;
    }

    public override bool CanRead => _base.CanRead;
    public override bool CanSeek => _base.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _base.Position - _offset;
        set => _base.Position = _offset + value;
    }

    public override void Flush() => _base.Flush();

    public override int Read(byte[] buffer, int offset, int count)
    {
        long remaining = _length - Position;
        if (remaining <= 0)
            return 0;

        return _base.Read(buffer, offset, (int)Math.Min(count, remaining));
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };

        if (target < 0 || target > _length)
            throw new IOException("Attempted to seek outside the bounded stream.");

        _base.Position = _offset + target;
        return target;
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _base.Dispose();
        base.Dispose(disposing);
    }
}
