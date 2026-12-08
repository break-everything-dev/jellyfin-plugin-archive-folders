# T15 results: archives made by other tools

Source: `/tmp/t15/sharpcompress/tests/TestArchives/Archives` (see docs/TEST_DATA.md for origin, commit and licence).
Command: `python3 scripts/t15/run.py <dir> src/ArchiveFolders.Probe/bin/Release/net10.0/ArchiveFolders.Probe.dll docs/T15_RESULTS.md`

Library level (the archive library both modes use). The plugin's scan of the same archives as a library is checked separately by the acceptance suite's T15.

| Verdict | Count |
|---|---|
| PASS | 76 |
| not-supported-format | 50 |
| partly-unsupported | 42 |
| skipped | 2 |
| skipped-encrypted | 28 |

| Archive | Format | Reference | Verdict | Detail |
|---|---|---|---|---|
| 64bitstream.zip.7z | 7z | 7z | PASS | 1 entries equal (names, sizes, bytes); peak memory 18432 KiB |
| 7Zip.Copy.7z | 7z | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 2048 KiB |
| 7Zip.EmptyStream.7z | 7z | 7z | PASS | 4 entries equal (names, sizes, bytes); peak memory 2048 KiB |
| 7Zip.Tar.tar | tar | bsdtar | PASS | 1 entries equal (names, sizes, bytes); peak memory 0 KiB |
| 7Zip.Tar.tar.7z | 7z | 7z | PASS | 1 entries equal (names, sizes, bytes); peak memory 2058 KiB |
| 7Zip.solid.1block.7z | 7z | 7z | PASS | 2 entries equal (names, sizes, bytes); peak memory 2102 KiB |
| 7Zip.solid.Deflate.7z | 7z | 7z | PASS | 7 entries equal (names, sizes, bytes); peak memory 2048 KiB |
| Infozip.nocomp.multi.z01 (+1 pieces) | zip | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Issue_685.zip | zip | 7z | PASS | 4 entries equal (names, sizes, bytes); peak memory 160 KiB |
| PrePostHeaders.zip | zip | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 160 KiB |
| Rar.Audio_program.rar | rar | unrar | PASS | 1 entries equal (names, sizes, bytes); peak memory 8192 KiB |
| Rar.comment.rar | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4352 KiB |
| Rar.issue1050.rar | rar | unrar | PASS | 18 entries equal (names, sizes, bytes); peak memory 9956 KiB |
| Rar.multi.part01.rar (+5 pieces) | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4224 KiB |
| Rar.multi.solid.part01.rar (+5 pieces) | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4352 KiB |
| Rar.none.rar | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Rar.rar | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4224 KiB |
| Rar.solid.rar | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4352 KiB |
| Rar.test_invalid_exttime.rar | rar | unrar | PASS | 1 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Rar15.rar | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4160 KiB |
| Rar2.multi.rar (+6 pieces) | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4352 KiB |
| Rar2.rar | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4352 KiB |
| Rar4.multi.part01.rar (+6 pieces) | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4224 KiB |
| Rar4.rar | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4224 KiB |
| Rar4.split.001 (+5 pieces) | rar | unrar (joined pieces) | PASS | 3 entries equal (names, sizes, bytes); peak memory 4224 KiB |
| Rar5.comment.plain.rar | rar | unrar | PASS | 1 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Rar5.comment.rar | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4224 KiB |
| Rar5.crc_blake2.rar | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4224 KiB |
| Rar5.multi.part01.rar (+5 pieces) | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4224 KiB |
| Rar5.none.rar | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Rar5.rar | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4224 KiB |
| Rar5.solid.rar | rar | unrar | PASS | 3 entries equal (names, sizes, bytes); peak memory 4352 KiB |
| Tar.ContainsRar.tar | tar | bsdtar | PASS | 1 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Tar.ContainsTarGz.tar | tar | bsdtar | PASS | 1 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Tar.Empty.tar | tar | bsdtar | PASS | 0 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Tar.LongPathsWithLongNameExtension.tar | tar | bsdtar | PASS | 3 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Tar.PaxGlobalHeader.Link.tar | tar | bsdtar | PASS | 0 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Tar.PaxGlobalHeader.tar | tar | bsdtar | PASS | 3 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Tar.PaxLocalHeader.Link.tar | tar | bsdtar | PASS | 0 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Tar.PaxLocalHeader.tar | tar | bsdtar | PASS | 2 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Tar.mod.tar | tar | bsdtar | PASS | 2 entries equal (names, sizes, bytes); peak memory 0 KiB; 1 non-UTF-8 name(s) matched by raw bytes |
| Tar.noEmptyDirs.tar | tar | bsdtar | PASS | 3 entries equal (names, sizes, bytes); peak memory 0 KiB; 1 non-UTF-8 name(s) matched by raw bytes |
| Tar.noEmptyDirs.tar.bz2 | tar.bzip2 | bsdtar | PASS | 3 entries equal (names, sizes, bytes); peak memory 11058 KiB; 1 non-UTF-8 name(s) matched by raw bytes |
| Tar.oldgnu.tar.gz | tar.gzip | bsdtar | PASS | 3 entries equal (names, sizes, bytes); peak memory 333 KiB |
| Tar.tar | tar | bsdtar | PASS | 3 entries equal (names, sizes, bytes); peak memory 0 KiB; 1 non-UTF-8 name(s) matched by raw bytes |
| Tar.tar.bz2 | tar.bzip2 | bsdtar | PASS | 3 entries equal (names, sizes, bytes); peak memory 11058 KiB; 1 non-UTF-8 name(s) matched by raw bytes |
| Tar.tar.gz | tar.gzip | bsdtar | PASS | 3 entries equal (names, sizes, bytes); peak memory 352 KiB; 1 non-UTF-8 name(s) matched by raw bytes |
| Tar.tar.xz | tar.xz | bsdtar | PASS | 3 entries equal (names, sizes, bytes); peak memory 24704 KiB; 1 non-UTF-8 name(s) matched by raw bytes |
| Tar.tar.zst | tar.zstd | bsdtar | PASS | 3 entries equal (names, sizes, bytes); peak memory 8320 KiB; 1 non-UTF-8 name(s) matched by raw bytes |
| TarCorrupted.tar | tar | bsdtar | PASS | 571 entries equal (names, sizes, bytes); peak memory 0 KiB |
| TarWithSymlink.tar.gz | tar.gzip | bsdtar | PASS | 252 entries equal (names, sizes, bytes); peak memory 382 KiB |
| WinZip26.nocomp.multi.z01 (+1 pieces) | zip | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 0 KiB |
| WinZip26.zip | zip | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 182 KiB |
| Zip.644.zip | zip | 7z | PASS | 1 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Zip.EntryComment.zip | zip | 7z | PASS | 1 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Zip.LongComment.zip | zip | 7z | PASS | 1 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Zip.UnicodePathExtra.zip | zip | 7z | PASS | 1 entries equal (names, sizes, bytes); peak memory 160 KiB |
| Zip.badlocalextra.zip | zip | 7z | PASS | 1 entries equal (names, sizes, bytes); peak memory 160 KiB |
| Zip.deflate.dd-.zip | zip | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 177 KiB |
| Zip.deflate.dd.zip | zip | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 177 KiB |
| Zip.deflate.mod.zip | zip | 7z | PASS | 2 entries equal (names, sizes, bytes); peak memory 160 KiB |
| Zip.deflate.mod2.zip | zip | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 177 KiB |
| Zip.deflate.noEmptyDirs.zip | zip | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 177 KiB |
| Zip.deflate.split.001 (+5 pieces) | zip | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 186 KiB; 1 non-UTF-8 name(s) matched by raw bytes |
| Zip.deflate.zip | zip | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 186 KiB; 1 non-UTF-8 name(s) matched by raw bytes |
| Zip.none.datadescriptors.zip | zip | 7z | PASS | 2 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Zip.none.issue86.zip | zip | 7z | PASS | 5 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Zip.none.noEmptyDirs.zip | zip | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Zip.none.zip | zip | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 0 KiB; 1 non-UTF-8 name(s) matched by raw bytes |
| Zip.uncompressed.zip | zip | 7z | PASS | 4 entries equal (names, sizes, bytes); peak memory 0 KiB |
| Zip.zip64.compressedonly.zip | zip | 7z | PASS | 1 entries equal (names, sizes, bytes); peak memory 160 KiB; reference: exit 2: ERRORS:
Headers Error |
| Zip.zip64.zip | zip | 7z | PASS | 3 entries equal (names, sizes, bytes); peak memory 177 KiB |
| bad-1-lzma2-7.xz | xz | 7z | PASS | 1 entries equal (names, sizes, bytes); peak memory 4224 KiB; reference: exit 2: ERROR: Data Error : bad-1-lzma2-7 |
| test_477.zip | zip | 7z | PASS | 4 entries equal (names, sizes, bytes); peak memory 160 KiB |
| ustar with long names.tar | tar | bsdtar | PASS | 3 entries equal (names, sizes, bytes); peak memory 0 KiB |
| very long filename.tar | tar | bsdtar | PASS | 4 entries equal (names, sizes, bytes); peak memory 0 KiB |
| 7Zip.LZMA2.exe | - | - | not-supported-format | not claimed by the library (left alone) |
| Ace.encrypted.ace | - | - | not-supported-format | not claimed by the library (left alone) |
| Ace.method1-solid.ace | - | - | not-supported-format | not claimed by the library (left alone) |
| Ace.method1.ace | - | - | not-supported-format | not claimed by the library (left alone) |
| Ace.method2-solid.ace | - | - | not-supported-format | not claimed by the library (left alone) |
| Ace.method2.ace | - | - | not-supported-format | not claimed by the library (left alone) |
| Ace.store.ace | - | - | not-supported-format | not claimed by the library (left alone) |
| Ace.store.largefile.ace | - | - | not-supported-format | not claimed by the library (left alone) |
| Ace.store.split.ace | - | - | not-supported-format | not claimed by the library (left alone) |
| Ace.store.split.c00 | - | - | not-supported-format | not claimed by the library (left alone) |
| Arc.crunched.arc | - | - | not-supported-format | not claimed by the library (left alone) |
| Arc.crunched.largefile.arc | - | - | not-supported-format | not claimed by the library (left alone) |
| Arc.squashed.arc | - | - | not-supported-format | not claimed by the library (left alone) |
| Arc.squashed.largefile.arc | - | - | not-supported-format | not claimed by the library (left alone) |
| Arc.squeezed.arc | - | - | not-supported-format | not claimed by the library (left alone) |
| Arc.squeezed.largefile.arc | - | - | not-supported-format | not claimed by the library (left alone) |
| Arc.uncompressed.arc | - | - | not-supported-format | not claimed by the library (left alone) |
| Arc.uncompressed.largefile.arc | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.encrypted.arj | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.method1.arj | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.method1.largefile.arj | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.method2.arj | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.method2.largefile.arj | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.method3.arj | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.method3.largefile.arj | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.method4.arj | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.method4.largefile.arj | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.store.arj | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.store.largefile.arj | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.store.split.a01 | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.store.split.a02 | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.store.split.a03 | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.store.split.a04 | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.store.split.a05 | - | - | not-supported-format | not claimed by the library (left alone) |
| Arj.store.split.arj | - | - | not-supported-format | not claimed by the library (left alone) |
| DotNetZip-obhg3mhx.tmp | - | - | not-supported-format | not claimed by the library (left alone) |
| Rar.jpeg.jpg | - | - | not-supported-format | not claimed by the library (left alone) |
| Tar.noEmptyDirs.tar.lz | - | - | not-supported-format | not claimed by the library (left alone) |
| Tar.tar.Z | - | - | not-supported-format | not claimed by the library (left alone) |
| Tar.tar.lz | - | - | not-supported-format | not claimed by the library (left alone) |
| WinZip26.nocomp.multi.zipx | - | - | not-supported-format | not claimed by the library (left alone) |
| WinZip26.nocomp.multi.zx01 | - | - | not-supported-format | not claimed by the library (left alone) |
| WinZip26_BZip2.zipx | - | - | not-supported-format | not claimed by the library (left alone) |
| WinZip26_LZMA.zipx | - | - | not-supported-format | not claimed by the library (left alone) |
| WinZip27_XZ.zipx | - | - | not-supported-format | not claimed by the library (left alone) |
| WinZip27_ZSTD.zipx | - | - | not-supported-format | not claimed by the library (left alone) |
| Zip.zipx | - | - | not-supported-format | not claimed by the library (left alone) |
| adc_compressed.bin | - | - | not-supported-format | not claimed by the library (left alone) |
| adc_decompressed.bin | - | - | not-supported-format | not claimed by the library (left alone) |
| large_test.txt.Z | - | - | not-supported-format | not claimed by the library (left alone) |
| 7Zip.ARM.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 21+03030501 is not supported'] |
| 7Zip.ARM64.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 21+0A is not supported'] |
| 7Zip.ARMT.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 21+03030701 is not supported'] |
| 7Zip.BCJ.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 21+03030103 is not supported'] |
| 7Zip.BCJ2.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 21+0303011B is not supported'] |
| 7Zip.BZip2.7z | 7z | 7z | partly-unsupported | 2 entries equal; skipped: ['7z method 040202+03030103 is not supported'] |
| 7Zip.BZip2.split.001 (+6 pieces) | 7z | 7z | partly-unsupported | 2 entries equal; skipped: ['7z method 040202+03030103 is not supported'] |
| 7Zip.Filters.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 21+0B+0A+0303011B+03030103+03030805+03030205+03030401+03030701+03030501+03 is not supported'] |
| 7Zip.IA64.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 21+03030401 is not supported'] |
| 7Zip.LZMA.7z | 7z | 7z | partly-unsupported | 2 entries equal; skipped: ['7z method 030101+03030103 is not supported'] |
| 7Zip.LZMA2.7z | 7z | 7z | partly-unsupported | 2 entries equal; skipped: ['7z method 21+03030103 is not supported'] |
| 7Zip.PPC.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 21+03030205 is not supported'] |
| 7Zip.PPMd.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 030401 is not supported', '7z method 030401+03030103 is not supported'] |
| 7Zip.RISCV.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 21+0B is not supported'] |
| 7Zip.SPARC.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 21+03030805 is not supported'] |
| 7Zip.ZSTD.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 04F71101 is not supported', '7z method 04F71101+03030103 is not supported']; reference: exit 2: ERROR: Unsupported Method : jpg/test.jpg
ERROR: Unsupported Method : тест.txt
ERROR: Unsupported Method : exe/te |
| 7Zip.ZSTD.Split.7z.001 (+5 pieces) | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 04F71101 is not supported', '7z method 04F71101+03030103 is not supported']; reference: exit 2: ERROR: Unsupported Method : jpg/test.jpg
ERROR: Unsupported Method : тест.txt
ERROR: Unsupported Method : exe/te |
| 7Zip.delta.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 21+03 is not supported'] |
| 7Zip.delta.distance.7z | 7z | 7z | partly-unsupported | 0 entries equal; skipped: ['7z method 21+03 is not supported'] |
| 7Zip.eos.7z | 7z | 7z | partly-unsupported | 2 entries equal; skipped: ['7z method 030101+030101+030101+0303011B is not supported'] |
| 7Zip.nonsolid.7z | 7z | 7z | partly-unsupported | 2 entries equal; skipped: ['7z method 21+03030103 is not supported'] |
| 7Zip.solid.7z | 7z | 7z | partly-unsupported | 2 entries equal; skipped: ['7z method 21+03030103 is not supported'] |
| Original.7z.001 (+6 pieces) | 7z | 7z | partly-unsupported | 2 entries equal; skipped: ['7z method 040202+03030103 is not supported'] |
| Zip.Evil.zip | zip | 7z | partly-unsupported | 1 entries equal; skipped: ["unsafe path (absolute, drive letter or '..'): never exposed"] |
| Zip.bzip2.dd.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 12 is not supported'] |
| Zip.bzip2.noEmptyDirs.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 12 is not supported'] |
| Zip.bzip2.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 12 is not supported'] |
| Zip.deflate64.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 9 is not supported'] |
| Zip.implode.zip | zip | 7z | partly-unsupported | 1 entries equal; skipped: ['compression method 6 is not supported'] |
| Zip.lzma.dd.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 14 is not supported'] |
| Zip.lzma.empty.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 14 is not supported']; reference: exit 2: ERROR: Headers Error : empty_lzma.txt |
| Zip.lzma.noEmptyDirs.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 14 is not supported'] |
| Zip.lzma.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 14 is not supported'] |
| Zip.ppmd.dd.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 98 is not supported'] |
| Zip.ppmd.noEmptyDirs.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 98 is not supported'] |
| Zip.ppmd.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 98 is not supported'] |
| Zip.reduce1.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 1 is not supported', 'compression method 2 is not supported']; reference: exit 2: ERROR: Unsupported Method : TEST.EXE
ERROR: Unsupported Method : TEST.JPG |
| Zip.reduce2.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 1 is not supported', 'compression method 3 is not supported']; reference: exit 2: ERROR: Unsupported Method : TEST.EXE
ERROR: Unsupported Method : TEST.JPG |
| Zip.reduce3.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 1 is not supported', 'compression method 4 is not supported']; reference: exit 2: ERROR: Unsupported Method : TEST.EXE
ERROR: Unsupported Method : TEST.JPG |
| Zip.reduce4.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 1 is not supported', 'compression method 5 is not supported']; reference: exit 2: ERROR: Unsupported Method : TEST.EXE
ERROR: Unsupported Method : TEST.JPG |
| Zip.shrink.zip | zip | 7z | partly-unsupported | 1 entries equal; skipped: ['compression method 1 is not supported'] |
| Zip.zstd.WinzipAES.mixed.zip | zip | 7z | partly-unsupported | 0 entries equal; skipped: ['compression method 93 is not supported', 'encrypted']; reference: exit 2: ERROR: Wrong password : encrypted-zstd-entry.bin
ERROR: Wrong password : .signature |
| Rar.malformed_512byte.rar | rar | unrar | skipped | library: ArchiveFormatException: RAR entry 'dist/files/bin/res/common.pak' extends beyond the end of volume 1 (truncated or damaged).; reference: exit 3: dist/files/bin/res/common.pak - checksum error
Unexpected end of archive |
| false.positive.tar | tar | bsdtar | skipped | library: ArchiveFormatException: Tar header checksum mismatch at offset 0 (corrupt archive).; reference: exit 1: bsdtar: Error opening archive: Unrecognized archive format |
| 7Zip.LZMA.Aes.7z | 7z | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Data Error in encrypted file. Wrong password? : jpg/test.jpg
ERROR: Data Error in encrypted file. Wrong p |
| 7Zip.LZMA2.Aes.7z | 7z | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Data Error in encrypted file. Wrong password? : jpg/test.jpg
ERROR: Data Error in encrypted file. Wrong p |
| 7Zip.encryptedFiles.7z | 7z | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Data Error in encrypted file. Wrong password? : jpg/test.jpg
ERROR: Data Error in encrypted file. Wrong p |
| Rar.Encrypted.rar | rar | unrar | skipped-encrypted | library: ArchiveFormatException: RAR archive is password protected (encrypted headers).; reference: exit 3: Checksum error in the encrypted file /tmp/t15/sharpcompress/tests/TestArchives/Archives/Rar.Encrypted.rar. Corrupt file or wrong password. |
| Rar.EncryptedParts.part01.rar (+5 pieces) | rar | unrar | skipped-encrypted | library: ArchiveFormatException: RAR archive is password protected (encrypted headers).; reference: exit 3: Checksum error in the encrypted file /tmp/t15/sharpcompress/tests/TestArchives/Archives/Rar.EncryptedParts.part01.rar. Corrupt file or wrong password. |
| Rar.encrypted_filesAndHeader.rar | rar | unrar | skipped-encrypted | library: ArchiveFormatException: RAR archive is password protected (encrypted headers).; reference: exit 3: Checksum error in the encrypted file /tmp/t15/sharpcompress/tests/TestArchives/Archives/Rar.encrypted_filesAndHeader.rar. Corrupt file or wrong password. |
| Rar.encrypted_filesOnly.rar | rar | unrar | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 3: Checksum error in the encrypted file exe/test.exe. Corrupt file or wrong password.
Checksum error in the encrypt |
| Rar5.comment.encrypted15.rar | rar | unrar | skipped-encrypted | library: ArchiveFormatException: RAR archive is password protected (encrypted headers).; reference: exit 11: Incorrect password for /tmp/t15/sharpcompress/tests/TestArchives/Archives/Rar5.comment.encrypted15.rar |
| Rar5.comment.encrypted16.rar | rar | unrar | skipped-encrypted | library: ArchiveFormatException: RAR archive is password protected (encrypted headers).; reference: exit 11: Incorrect password for /tmp/t15/sharpcompress/tests/TestArchives/Archives/Rar5.comment.encrypted16.rar |
| Rar5.comment.encrypted17.rar | rar | unrar | skipped-encrypted | library: ArchiveFormatException: RAR archive is password protected (encrypted headers).; reference: exit 11: Incorrect password for /tmp/t15/sharpcompress/tests/TestArchives/Archives/Rar5.comment.encrypted17.rar |
| Rar5.comment.filesOnly.rar | rar | unrar | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 11: Incorrect password for payload.txt |
| Rar5.encrypted_filesAndHeader.rar | rar | unrar | skipped-encrypted | library: ArchiveFormatException: RAR archive is password protected (encrypted headers).; reference: exit 11: Incorrect password for /tmp/t15/sharpcompress/tests/TestArchives/Archives/Rar5.encrypted_filesAndHeader.rar |
| Rar5.encrypted_filesOnly.rar | rar | unrar | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 11: Incorrect password for exe/test.exe
Incorrect password for jpg/test.jpg
Incorrect password for тест.txt |
| Rar5.solid.encrypted_headers.rar | rar | unrar | skipped-encrypted | library: ArchiveFormatException: RAR archive is password protected (encrypted headers).; reference: exit 11: Incorrect password for /tmp/t15/sharpcompress/tests/TestArchives/Archives/Rar5.solid.encrypted_headers.rar |
| Zip.bzip2.pkware.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : exe/test.exe
ERROR: Wrong password : jpg/test.jpg
ERROR: Wrong password : тест.txt |
| Zip.deflate.WinzipAES.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : exe/test.exe
ERROR: Wrong password : jpg/test.jpg
ERROR: Wrong password : тест.txt |
| Zip.deflate.WinzipAES2.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : Zip.deflate.WinzipAES2/test.exe
ERROR: Wrong password : Zip.deflate.WinzipAES2/test.jpg
 |
| Zip.deflate.aes128.datadescriptor.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : data/readme.txt
ERROR: Wrong password : data/empty.txt
ERROR: Wrong password : data/sub/ |
| Zip.deflate.aes192.datadescriptor.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : data/readme.txt
ERROR: Wrong password : data/empty.txt
ERROR: Wrong password : data/sub/ |
| Zip.deflate.aes256.datadescriptor.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : data/readme.txt
ERROR: Wrong password : data/empty.txt
ERROR: Wrong password : data/sub/ |
| Zip.deflate.pkware.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : Folder/File.txt |
| Zip.deflate.zipcrypto.datadescriptor.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : data/readme.txt
ERROR: Wrong password : data/empty.txt
ERROR: Wrong password : data/sub/ |
| Zip.lzma.WinzipAES.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : exe/test.exe
ERROR: Wrong password : jpg/test.jpg
ERROR: Wrong password : тест.txt |
| Zip.many.aes256.datadescriptor.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : many/file02.bin
ERROR: Wrong password : many/file07.bin
ERROR: Wrong password : many/fil |
| Zip.none.encrypted.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : first.txt
ERROR: Wrong password : second.txt |
| Zip.store.aes256.datadescriptor.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : data/readme.txt
ERROR: Wrong password : data/empty.txt
ERROR: Wrong password : data/sub/ |
| Zip.store.zipcrypto.datadescriptor.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : data/readme.txt
ERROR: Wrong password : data/empty.txt
ERROR: Wrong password : data/sub/ |
| zipcrypto.zip | zip | 7z | skipped-encrypted | 0 entries equal; skipped: ['encrypted']; reference: exit 2: ERROR: Wrong password : brown.txt
ERROR: Wrong password : dog.txt
ERROR: Wrong password : fox.txt
ERROR: Wrong p |
