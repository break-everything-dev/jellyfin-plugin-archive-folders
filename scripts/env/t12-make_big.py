"""Sparse >4 GiB test data: a 4.5 GiB 'movie' (holes plus markers past 4 GiB) and a stored ZIP64 around it."""
import os, struct, zlib
d = "/var/tmp/t12"
src = os.path.join(d, "Big (2020).mkv")
size = 4 * 1024**3 + 512 * 1024**2
with open(src, "wb") as f:
    f.truncate(size)
    for off in (0, 1 << 20, (4 << 30) - 3, (4 << 30) + 12345, size - 4096):
        f.seek(off); f.write(os.urandom(4096) if off + 4096 <= size else os.urandom(size - off))
crc = 0
with open(src, "rb") as f:
    for block in iter(lambda: f.read(16 << 20), b""):
        crc = zlib.crc32(block, crc)
name = b"Big (2020).mkv"
z64_local = struct.pack("<HHQQ", 0x0001, 16, size, size)
local = struct.pack("<IHHHHHIIIHH", 0x04034B50, 45, 0, 0, 0, 0, crc, 0xFFFFFFFF, 0xFFFFFFFF, len(name), len(z64_local)) + name + z64_local
arc = os.path.join(d, "Big (2020).zip")
with open(arc, "wb") as out:
    out.write(local)
    data_off = out.tell()
    out.truncate(data_off + size)
    with open(src, "rb") as f:
        for off in (0, 1 << 20, (4 << 30) - 3, (4 << 30) + 12345, size - 4096):
            f.seek(off); chunk = f.read(4096); out.seek(data_off + off); out.write(chunk)
    out.seek(data_off + size)
    cd_off = out.tell()
    z64_cd = struct.pack("<HHQQQ", 0x0001, 24, size, size, 0)
    cd = struct.pack("<IHHHHHHIIIHHHHHII", 0x02014B50, 45, 45, 0, 0, 0, 0, crc, 0xFFFFFFFF, 0xFFFFFFFF, len(name), len(z64_cd), 0, 0, 0, 0, 0xFFFFFFFF) + name + z64_cd
    out.write(cd)
    cd_end = out.tell()
    out.write(struct.pack("<IQHHIIQQQQ", 0x06064B50, 44, 45, 45, 0, 0, 1, 1, len(cd), cd_off))
    out.write(struct.pack("<IIQI", 0x07064B50, 0, cd_end, 1))
    out.write(struct.pack("<IHHHHIIH", 0x06054B50, 0, 0, 0xFFFF, 0xFFFF, 0xFFFFFFFF, 0xFFFFFFFF, 0))
print("crc", hex(crc), "size", size)
