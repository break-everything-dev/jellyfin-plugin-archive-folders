using System;
using System.Collections.Generic;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats.SevenZip;

/// <summary>
/// LZMA2 (7z) with seek points at dictionary resets. An LZMA2 stream is a list of chunks whose
/// headers give their packed and unpacked sizes, so the list can be walked without decoding.
/// A chunk that resets the dictionary (control byte 1 or 0xE0-0xFF) needs nothing before it: a
/// decoder can start there. 7-Zip writes such a chunk at every block boundary when it compresses
/// with several threads (every few dictionary sizes). Points are found lazily, only as far as a
/// read needs, and cost 16 bytes each; nothing decoded is kept.
/// </summary>
internal sealed class Lzma2ChunkCodec : ISeekableCodec
{
    private readonly IByteSource _packed;
    private readonly MemoryBudget _budget;
    private readonly long _sessionBytes;
    private readonly byte _props;
    private readonly long _packSize;
    private readonly long _unpackSize;
    private readonly List<(long Packed, long Unpacked)> _resets = [(0, 0)];
    private readonly object _walkLock = new();
    private long _walkPacked;
    private long _walkUnpacked;
    private bool _walkDone;

    public Lzma2ChunkCodec(IByteSource packed, MemoryBudget budget, long sessionBytes, byte props, long packSize, long unpackSize)
    {
        _packed = packed;
        _budget = budget;
        _sessionBytes = sessionBytes;
        _props = props;
        _packSize = packSize;
        _unpackSize = unpackSize;
    }

    public long? KnownLength => _unpackSize;

    /// <summary>Gets the dictionary resets found so far (for tests and diagnostics).</summary>
    public int ResetCount
    {
        get
        {
            lock (_walkLock)
            {
                return _resets.Count;
            }
        }
    }

    public IDecoderSession Open(long target)
    {
        (long Packed, long Unpacked) start;
        lock (_walkLock)
        {
            WalkTo(target);
            start = _resets[0];
            foreach (var reset in _resets)
            {
                if (reset.Unpacked > target)
                {
                    break;
                }

                start = reset;
            }
        }

        var reservation = _budget.ReserveFixed(_sessionBytes);
        try
        {
            var stream = HostDecoders.Lzma2From(_packed, _props, start.Packed, _packSize - start.Packed, _unpackSize - start.Unpacked);
            return new StreamCodec.Session(stream, reservation, start.Unpacked);
        }
        catch
        {
            reservation.Dispose();
            throw;
        }
    }

    public void Dispose() => _packed.Dispose();

    private void WalkTo(long target)
    {
        Span<byte> header = stackalloc byte[6];
        while (!_walkDone && _walkUnpacked <= target && _walkPacked < _packSize)
        {
            var read = _packed.ReadAtLeastAt(_walkPacked, header);
            if (read < 3 || (header[0] >= 0x80 && read < (header[0] >= 0xC0 ? 6 : 5)))
            {
                _walkDone = true;
                return;
            }

            var control = header[0];
            long unpacked;
            long next;
            bool reset;
            if (control is 1 or 2)
            {
                unpacked = ((header[1] << 8) | header[2]) + 1;
                next = _walkPacked + 3 + unpacked;
                reset = control == 1;
            }
            else if (control >= 0x80)
            {
                unpacked = (((control & 0x1F) << 16) | (header[1] << 8) | header[2]) + 1;
                var packed = ((header[3] << 8) | header[4]) + 1;
                next = _walkPacked + (control >= 0xC0 ? 6 : 5) + packed;
                reset = control >= 0xE0;
            }
            else
            {
                // End marker (0) or not a valid chunk: no further points. Damage is reported by the
                // decoder when it gets there.
                _walkDone = true;
                return;
            }

            if (reset && _walkPacked > 0)
            {
                _resets.Add((_walkPacked, _walkUnpacked));
            }

            _walkPacked = next;
            _walkUnpacked += unpacked;
        }
    }
}
