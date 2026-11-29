#!/usr/bin/env python3
"""k144_guids.py -- SHEPHERD-VITA device kit 14.4, track boot (vita/notes/kit14-4-boot.md, row d): the GUID Mono checks an AOT image against.

Mono (metadata/image.c) takes an image's GUID from the FIRST 16 bytes of its #GUID metadata stream and spells it with mono_guid_to_string
(bytes 3 2 1 0 - 5 4 - 7 6 - 8 9 - 10..15, upper-case hex); in aot-only mode an AOT image whose recorded assembly_guid is not that string is
a fatal error ("Failed to load AOT module '...' while running in aot-only mode: doesn't match assembly"). build.sh writes the GUIDs of the
card's DLLs each eboot was compiled against into its generated tables (shepherd_k144_card_guids), and the host compares the card's files with
them before Mono loads one (vita/shepherd/k144_boot.inc.c) -- a plain message instead of the fatal error.

  k144_guids.py <dll> ...        one line per DLL: "<file name without .dll><TAB><GUID>" (exit 1 if one is not a readable assembly)
  k144_guids.py --c <name>=<dll> ...   C initialiser lines: "\t\"<name>\", \"<GUID>\","

The tool reads metadata only (no game content is printed but the GUID)."""
import struct, sys, os


class BadImage(Exception):
    pass


def first_guid(data):
    """Mono's image->guid for this PE file's bytes (the first 16 bytes of #GUID), as mono_guid_to_string spells it."""
    def u16(o): return struct.unpack_from('<H', data, o)[0]
    def u32(o): return struct.unpack_from('<I', data, o)[0]
    if len(data) < 0x40 or data[:2] != b'MZ':
        raise BadImage('not a PE file')
    pe = u32(0x3c)
    if pe + 24 > len(data) or data[pe:pe + 4] != b'PE\0\0':
        raise BadImage('no PE signature')
    coff = pe + 4
    nsec, optsz = u16(coff + 2), u16(coff + 16)
    opt = coff + 20
    magic = u16(opt)
    dirs = opt + (96 if magic == 0x10b else 112 if magic == 0x20b else -1)
    if dirs < opt:
        raise BadImage('unknown optional header')
    cli_rva = u32(dirs + 14 * 8)
    secs = []
    for i in range(nsec):
        e = opt + optsz + 40 * i
        vsize, va, rsize, rptr = u32(e + 8), u32(e + 12), u32(e + 16), u32(e + 20)
        secs.append((va, max(vsize, rsize), rptr))

    def off(rva):
        for va, n, rp in secs:
            if va <= rva < va + n:
                return rp + rva - va
        raise BadImage('RVA 0x%x in no section' % rva)
    cli = off(cli_rva)
    md = off(u32(cli + 8))
    if u32(md) != 0x424A5342:
        raise BadImage('no BSJB metadata root')
    vlen = u32(md + 12)
    p = md + 16 + vlen
    nstreams = u16(p + 2)
    p += 4
    for _ in range(nstreams):
        so, ss = u32(p), u32(p + 4)
        q = p + 8
        e = data.index(b'\0', q)
        name = data[q:e].decode('ascii', 'replace')
        p = q + ((e - q + 1 + 3) & ~3)
        if name == '#GUID':
            if ss < 16:
                raise BadImage('#GUID shorter than 16 bytes')
            g = data[md + so:md + so + 16]
            return '%02X%02X%02X%02X-%02X%02X-%02X%02X-%02X%02X-%02X%02X%02X%02X%02X%02X' % (
                g[3], g[2], g[1], g[0], g[5], g[4], g[7], g[6], g[8], g[9], g[10], g[11], g[12], g[13], g[14], g[15])
    raise BadImage('no #GUID stream')


def main(argv):
    c_mode = len(argv) > 1 and argv[1] == '--c'
    args = argv[2:] if c_mode else argv[1:]
    if not args:
        print(__doc__)
        return 2
    rc = 0
    for a in args:
        if c_mode:
            name, _, path = a.partition('=')
        else:
            path = a
            name = os.path.basename(a)[:-4] if a.lower().endswith('.dll') else os.path.basename(a)
        try:
            g = first_guid(open(path, 'rb').read())
        except (OSError, BadImage, struct.error, ValueError) as e:
            print('k144_guids.py: %s: %s' % (path, e), file=sys.stderr)
            rc = 1
            continue
        print('\t"%s", "%s",' % (name, g) if c_mode else '%s\t%s' % (name, g))
    return rc


if __name__ == '__main__':
    sys.exit(main(sys.argv))
