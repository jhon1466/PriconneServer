#!/usr/bin/env python3
"""Parser minimo de minidump (.dmp) para sacar la direccion de excepcion y modulos.
Calcula el RVA dentro de GameAssembly.dll del fallo."""
import struct, sys, glob, os

DUMP = sys.argv[1] if len(sys.argv) > 1 else None
if not DUMP:
    dumps = sorted(glob.glob(os.path.expandvars(r"%LOCALAPPDATA%\CrashDumps\PrincessConnectReDive*.dmp")),
                   key=os.path.getmtime)
    DUMP = dumps[-1] if dumps else None
print("dump:", DUMP)
data = open(DUMP, "rb").read()

# MINIDUMP_HEADER: Signature(4) Version(4) NumberOfStreams(4) StreamDirectoryRva(4) ...
sig, ver, nstreams, dir_rva = struct.unpack_from("<4sIII", data, 0)
assert sig == b"MDMP", "no es minidump"

streams = {}
for i in range(nstreams):
    off = dir_rva + i * 12
    stype, size, rva = struct.unpack_from("<III", data, off)
    streams[stype] = (size, rva)

# ExceptionStream = 6
exc_addr = None
if 6 in streams:
    _, rva = streams[6]
    # MINIDUMP_EXCEPTION_STREAM: ThreadId(4) __align(4) then MINIDUMP_EXCEPTION
    # MINIDUMP_EXCEPTION: ExceptionCode(4) ExceptionFlags(4) ExceptionRecord(8) ExceptionAddress(8) ...
    base = rva + 8
    code, flags, rec, addr = struct.unpack_from("<IIQQ", data, base)
    exc_addr = addr
    print(f"ExceptionCode: 0x{code:08X}  ExceptionAddress: 0x{addr:016X}")

# ModuleListStream = 4
modules = []
if 4 in streams:
    _, rva = streams[4]
    count = struct.unpack_from("<I", data, rva)[0]
    p = rva + 4
    for i in range(count):
        # MINIDUMP_MODULE: BaseOfImage(8) SizeOfImage(4) CheckSum(4) TimeDateStamp(4) ModuleNameRva(4) ...
        base_img, size_img, chk, tds, name_rva = struct.unpack_from("<QIIII", data, p)
        p += 108  # sizeof(MINIDUMP_MODULE)
        # name: MINIDUMP_STRING = Length(4) + UTF16
        nlen = struct.unpack_from("<I", data, name_rva)[0]
        name = data[name_rva+4:name_rva+4+nlen].decode("utf-16-le", "replace")
        modules.append((base_img, size_img, name))

ga = next((m for m in modules if m[2].lower().endswith("gameassembly.dll")), None)
up = next((m for m in modules if m[2].lower().endswith("unityplayer.dll")), None)
print("GameAssembly base:", hex(ga[0]) if ga else "?", "size:", hex(ga[1]) if ga else "?")
print("UnityPlayer base:", hex(up[0]) if up else "?")

if exc_addr and ga and ga[0] <= exc_addr < ga[0]+ga[1]:
    print(f"\n>>> FALLO en GameAssembly.dll  RVA = 0x{exc_addr-ga[0]:X}")
elif exc_addr and up and up[0] <= exc_addr < up[0]+up[1]:
    print(f"\n>>> FALLO en UnityPlayer.dll  RVA = 0x{exc_addr-up[0]:X}")
elif exc_addr:
    print("\n>>> FALLO fuera de GameAssembly/UnityPlayer. Modulo:")
    for b,s,n in modules:
        if b <= exc_addr < b+s: print("   ", n, "RVA", hex(exc_addr-b))
