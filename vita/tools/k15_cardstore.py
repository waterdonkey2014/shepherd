#!/usr/bin/env python3
"""SHEPHERD-VITA kit 15, track cardstore (vita/notes/kit15-cardstore.md): the card code store's Mac tool.

A JIT run with SHEPHERD_JIT_CARD_BAKE=1 (vlx, or any console run) writes a BAKE FILE: every trace its compiler made, as a record -- the code
with its address-dependent fields cleared, the relocation table, the reached-instruction bitmap, the trap sites, the hash of the IR it was
compiled from -- and an area mark at every scene load. This tool turns bake files into the per-area BLOBS the runtime attaches from
(vita/patches/k15-cardstore.patch, mono_shepjit_card_open): a sorted index (method key, IR offset, IR size, span, hash, file offset, length)
and the records.

  k15_cardstore.py info  <bake.sjb> [...]                      what a bake holds (per area)
  k15_cardstore.py blobs <out dir> <bake.sjb> [...]            one blob per area: <out dir>/<area>.sjc (+ sizes.tsv)
        --one <name>        everything in ONE blob <out dir>/<name>.sjc (vita/jit/sjtest's card modes)
        --negctl <n>        NEGATIVE CONTROL: one bit of an instruction's immediate flipped in every n-th record (the blobs must then FAIL
                            the runtime's VERIFY arm and a lockstep run) -- never for a kit
  k15_cardstore.py sizes <blob dir>                            per-area code size, relocations, file size, load cost; what areas share

An area's blob holds the LAST record of each entry point compiled while that area was current (a recompile's record has more of the trace's
paths compiled in than the first compile's). The area's name is the scene's file name without its folder and extension, every other
character than a letter or a digit an underscore (as the host builds it: vita/shepherd/k15_card.inc.c); the code compiled before the first
scene load is the area "_boot". The blobs are compiled game code: owner-local, never in git, never in a public kit.
"""
import struct, sys, os, re, collections

REC = struct.Struct('<6I2i11H2B2I')      # SjCardRec, 64 bytes (shepjit.c)
ENT = struct.Struct('<8I')               # SjCardEnt, 32 bytes
assert REC.size == 64 and ENT.size == 32
REL_NAMES = {1: 'data', 2: 'data', 3: 'helper', 4: 'helper', 5: 'ip', 6: 'ip', 7: 'bl'}
CARD_MB_S = 12.0                         # the card's read speed the ledger's row gives (DERIVED load costs)


class Rec:
    __slots__ = ('raw', 'key', 'ipoff', 'code_size', 'span', 'h1', 'h2', 'il', 'frame', 'kind', 'area', 'nops', 'abort_op', 'abort_slot', 'ncalls', 'seen_span',
                 'ntraps', 'code_len', 'nrel', 'cmap_len', 'recompiles', 'cflags', 'full_slots', 'seq', 'area_name')

    def __init__(self, raw, seq, area_name):
        (self.key, self.ipoff, self.code_size, self.span, self.h1, self.h2, self.il, self.frame, self.kind, self.area, self.nops, self.abort_op, self.abort_slot,
         self.ncalls, self.seen_span, self.ntraps, self.code_len, self.nrel, self.cmap_len, self.recompiles, self.cflags, self.full_slots, _pad) = REC.unpack_from(raw)
        self.raw, self.seq, self.area_name = raw, seq, area_name
        need = 64 + (self.seen_span + 7) // 8 + 2 * self.ntraps + self.cmap_len + self.code_len + 8 * self.nrel
        if need > len(raw):
            raise ValueError('a record is shorter than its own counts (%d > %d)' % (need, len(raw)))

    def code_off(self):
        return 64 + (self.seen_span + 7) // 8 + 2 * self.ntraps + self.cmap_len

    def rels(self):
        o = self.code_off() + self.code_len
        return [struct.unpack_from('<HBBI', self.raw, o + 8 * i) for i in range(self.nrel)]

    def ident(self):
        return (self.key, self.ipoff, self.code_size, self.span, self.h1, self.h2)


def area_file(name):
    """the host's rule (k15_card.inc.c k15_card_file): the scene's base name, [A-Za-z0-9] kept, the rest '_'"""
    if not name:
        return '_boot'
    b = name.replace('\\', '/').rsplit('/', 1)[-1]
    if '.' in b:
        b = b.rsplit('.', 1)[0]
    return re.sub(r'[^A-Za-z0-9]', '_', b)[:40] or '_boot'


def read_bake(path):
    d = open(path, 'rb').read()
    if d[:4] != b'SJB1':
        sys.exit('%s: not a bake file' % path)
    sl, = struct.unpack_from('<I', d, 4)
    sig = d[8:8 + sl].rstrip(b'\0').decode()
    o, recs, areas, cur, seq = 8 + sl, [], [(0, 0, '')], '', 0
    while o + 8 <= len(d):
        magic, ln = struct.unpack_from('<4sI', d, o)
        body = d[o + 8:o + 8 + ln]
        if len(body) < ln:
            print('%s: the last chunk is cut short (%d of %d bytes): the run ended inside a write -- dropped' % (path, len(body), ln), file=sys.stderr)
            break
        o += 8 + ln
        if magic == b'SJA1':
            frame, ordn = struct.unpack_from('<iI', body)
            cur = body[8:].rstrip(b'\0').decode('utf-8', 'replace')
            areas.append((ordn, frame, cur))
        elif magic == b'SJR1':
            seq += 1
            recs.append(Rec(body, seq, cur))
        else:
            sys.exit('%s: unknown chunk %r at %d' % (path, magic, o))
    return sig, areas, recs


VARIANTS = 4   # records kept per entry point (the runtime's lookup reads at most 6 and takes the LAST whose IR hash is the method's IR now)


def pick(recs):
    """the last record of each (entry point, span, IR hash) -- a recompile reads further into the method, so one entry point can have records
    over several spans, each valid for the same IR -- and of those the newest VARIANTS, oldest first (the runtime takes the last that fits)"""
    last = {}
    for r in recs:
        last[r.ident()] = r
    by = collections.defaultdict(list)
    for r in sorted(last.values(), key=lambda r: r.seq):
        by[(r.key, r.ipoff)].append(r)
    out = []
    for k in sorted(by):
        out += by[k][-VARIANTS:]
    return out


def flip_bit(raw, r):
    """NEGATIVE CONTROL: one bit of the first MOVW's immediate that no relocation covers (a local's offset or a constant: the trace then
    computes something else). Returns the changed record, or None when it has no such instruction."""
    co, covered = r.code_off(), set()
    for off, kind, _p, _a in r.rels():
        covered.update(range(off, off + 4))
    b = bytearray(raw)
    for i in range(0, r.code_len - 3, 2):
        if i in covered or i + 2 in covered:
            continue
        h1, h2 = struct.unpack_from('<HH', b, co + i)
        if (h1 & 0xfbf0) == 0xf240 and (h2 & 0x8000) == 0:      # movw rd, #imm16 (T3)
            struct.pack_into('<H', b, co + i + 2, h2 ^ 0x0008)   # imm8 bit 3: the value is 8 off
            return bytes(b)
    return None


def write_blob(path, sig, name, recs, negctl=0):
    sigb = sig.encode() + b'\0'
    sigb += b'\0' * (-len(sigb) % 4)
    nb = name.encode()[:60] + b'\0'
    nb += b'\0' * (-len(nb) % 4)
    head = b'SJC1' + struct.pack('<I', len(sigb)) + sigb + struct.pack('<II', len(recs), len(nb)) + nb
    off = len(head) + ENT.size * len(recs)
    idx, body, flipped = [], [], 0
    for i, r in enumerate(recs):
        raw = r.raw
        if negctl and i % negctl == 0:
            f = flip_bit(raw, r)
            if f:
                raw, flipped = f, flipped + 1
        idx.append(ENT.pack(r.key, r.ipoff, r.code_size, r.span, r.h1, r.h2, off, len(raw)))
        body.append(raw)
        off += len(raw)
    with open(path, 'wb') as f:
        f.write(head)
        f.write(b''.join(idx))
        f.write(b''.join(body))
    return off, flipped


def read_blob(path):
    d = open(path, 'rb').read()
    if d[:4] != b'SJC1':
        sys.exit('%s: not a blob' % path)
    sl, = struct.unpack_from('<I', d, 4)
    sig = d[8:8 + sl].rstrip(b'\0').decode()
    n, nl = struct.unpack_from('<II', d, 8 + sl)
    name = d[16 + sl:16 + sl + nl].rstrip(b'\0').decode()
    o = 16 + sl + nl
    recs = []
    for i in range(n):
        key, ipoff, cs, span, h1, h2, off, ln = ENT.unpack_from(d, o + 32 * i)
        r = Rec(d[off:off + ln], i, name)
        assert r.ident() == (key, ipoff, cs, span, h1, h2), 'index and record disagree'
        recs.append(r)
    return sig, name, recs, len(d), o + 32 * n


def stats(recs):
    c = collections.Counter()
    for r in recs:
        c['entries'] += 1
        c['code'] += r.code_len
        c['rel'] += r.nrel
        c['rec'] += len(r.raw)
        c['traps'] += r.ntraps
        c['ops'] += r.nops
        c['framed'] += 1 if r.ncalls else 0
        c['recompiled'] += 1 if r.recompiles else 0
        for off, kind, _p, _a in r.rels():
            c['rel_' + REL_NAMES.get(kind, '?')] += 1
    return c


def cmd_info(paths):
    for p in paths:
        sig, areas, recs = read_bake(p)
        print('%s: %d records, %d area marks; made by: %s' % (p, len(recs), len(areas) - 1, sig))
        by = collections.OrderedDict()
        for r in recs:
            by.setdefault(r.area, []).append(r)
        names = {o: (f, n) for o, f, n in areas}
        print('  area\tfrom frame\trecords\tentry points\tcode B (last record each)\tscene')
        for a, rs in by.items():
            last = pick(rs)
            print('  %d\t%d\t%d\t%d\t%d\t%s' % (a, names.get(a, (0, ''))[0], len(rs), len(last), sum(r.code_len for r in last), names.get(a, (0, ''))[1] or '(before the first scene load)'))
        last = pick(recs)
        print('  all\t\t%d\t%d\t%d' % (len(recs), len(last), sum(r.code_len for r in last)))


def cmd_blobs(args):
    one, negctl, rest = None, 0, []
    i = 0
    while i < len(args):
        if args[i] == '--one':
            one = args[i + 1]; i += 2
        elif args[i] == '--negctl':
            negctl = int(args[i + 1]); i += 2
        else:
            rest.append(args[i]); i += 1
    if len(rest) < 2:
        sys.exit(__doc__)
    out, bakes = rest[0], rest[1:]
    os.makedirs(out, exist_ok=True)
    sig, recs = None, []
    for p in bakes:
        s, _areas, rs = read_bake(p)
        if sig is not None and s != sig:
            sys.exit('%s was made by another build / tier (%s) than the first bake (%s): not merged' % (p, s, sig))
        sig = s
        base = len(recs)
        for r in rs:
            r.seq += base
        recs += rs
    groups = collections.OrderedDict()
    if one:
        groups[one] = recs
    else:
        for r in recs:
            groups.setdefault(area_file(r.area_name), []).append(r)
    rows = []
    for name, rs in groups.items():
        last = pick(rs)
        path = os.path.join(out, name + '.sjc')
        size, flipped = write_blob(path, sig, name, last, negctl)
        c = stats(last)
        rows.append((name, c, size, 16 + ENT.size * len(last)))
        print('%s: %d entry points (%d records baked), code %d B, %d relocations, file %d B%s' % (path, len(last), len(rs), c['code'], c['rel'], size,
              '; NEGATIVE CONTROL: %d records changed -- NOT FOR A KIT' % flipped if negctl else ''))
    with open(os.path.join(out, 'sizes.tsv'), 'w') as f:
        f.write('#area\tentry_points\tops\tcode_B\trelocations\trecords_B\tfile_B\tindex_B\ttraps\tframed\trecompiled\n')
        for name, c, size, ix in rows:
            f.write('%s\t%d\t%d\t%d\t%d\t%d\t%d\t%d\t%d\t%d\t%d\n' % (name, c['entries'], c['ops'], c['code'], c['rel'], c['rec'], size, ix, c['traps'], c['framed'], c['recompiled']))
    if negctl:
        open(os.path.join(out, 'NOT-FOR-DEVICE.txt'), 'w').write('negative-control blobs (k15_cardstore.py --negctl %d): records changed on purpose\n' % negctl)


def cmd_sizes(d):
    blobs = sorted(p for p in os.listdir(d) if p.endswith('.sjc'))
    if not blobs:
        sys.exit('no .sjc in %s' % d)
    sets, tot = {}, collections.Counter()
    print('area\tentry points\tops\tcode KiB\trelocations (data / helper / ip / bl)\tfile KiB\tindex KiB (in memory while open)\tread whole file at %.0f MB/s (DERIVED)\tindex only' % CARD_MB_S)
    for b in blobs:
        sig, name, recs, size, ixend = read_blob(os.path.join(d, b))
        c = stats(recs)
        sets[name] = {r.ident(): r.code_len for r in recs}
        print('%s\t%d\t%d\t%.1f\t%d (%d / %d / %d / %d)\t%.1f\t%.1f\t%.0f ms\t%.1f ms' % (name, c['entries'], c['ops'], c['code'] / 1024, c['rel'], c['rel_data'], c['rel_helper'],
              c['rel_ip'], c['rel_bl'], size / 1024, 32 * c['entries'] / 1024, size / (CARD_MB_S * 1e6) * 1e3, ixend / (CARD_MB_S * 1e6) * 1e3))
        tot['entries'] += c['entries']; tot['code'] += c['code']; tot['file'] += size
    allid = {}
    for n, s in sets.items():
        for k, v in s.items():
            allid.setdefault(k, []).append((n, v))
    shared = {k: v for k, v in allid.items() if len(v) > 1}
    print('all areas\t%d\t\t%.1f\t\t%.1f' % (tot['entries'], tot['code'] / 1024, tot['file'] / 1024))
    print('distinct entry points (same method, IR offset and IR hash) %d, code %.1f KiB; in more than one area: %d (%.1f KiB of code each time it is stored again)' % (
          len(allid), sum(v[0][1] for v in allid.values()) / 1024, len(shared), sum(v[0][1] for v in shared.values()) / 1024))
    names = sorted(sets)
    print('shared entry points, area by area:')
    print('\t' + '\t'.join(names))
    for a in names:
        print(a + '\t' + '\t'.join(str(len(set(sets[a]) & set(sets[b]))) for b in names))


def main():
    a = sys.argv[1:]
    if len(a) >= 2 and a[0] == 'info':
        cmd_info(a[1:])
    elif len(a) >= 3 and a[0] == 'blobs':
        cmd_blobs(a[1:])
    elif len(a) == 2 and a[0] == 'sizes':
        cmd_sizes(a[1])
    else:
        sys.exit(__doc__)


if __name__ == '__main__':
    main()
