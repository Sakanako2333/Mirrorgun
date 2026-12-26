solid-lzma1.7z, solid-lzma2.7z, solid-ppmd.7z: real solid 7z archives, made on macOS with
  bsdtar --format 7zip --options 7zip:compression=<lzma1|lzma2|ppmd> -cf <out> Mods 说明 empty.txt
(the ppmd one holds only Mods/VO and 说明). The content is generated, see Fixture.cs for the same formulas:
  Mods/VO/line_NNN.ogg  (i = 0..59)  length 1000 + i*137, byte k = (i*31 + k*7) & 0xFF
  Mods/big.pak          160000 bytes, 40000 values of x = (x*1103515245 + 12345) & 0x7fffffff (start 12345),
                        each written as byte (x >> 16) four times
  说明/读我.txt           "中文内容\n" in UTF-8
  empty.txt             empty;  Mods/EmptyDir is an empty folder
All other test archives (zip, stored 7z, stored rar4/rar5) are built in code by the *Builder classes.
