using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
namespace Shepherd.Engine.Render;

/// <summary>Kit 14.2, track boot, row (c) (vita/notes/kit14-2-boot.md): THE SHADER CACHE PER PROGRAM. Kit #5's cache keeps one file per
/// program SET, all or nothing (GxpCache.cs): a kit that adds or changes one program of the 20 makes the next start compile all 20 (DEVICE
/// kit 14.1 STEP 1: 16.3 s) and the start after it compile all 20 again to verify the new file (16.5 s). This keeps the set's file and
/// key, but decides PER PROGRAM where its two compiled shaders come from:
/// - this set's own file (layout version 2: a verified flag per program): a verified program loads as before (a hit); an unverified one
///   is compiled and compared (verify), as kit #5 did for the whole set;
/// - when this set has no usable file of its own yet (the first start of a new set): ANOTHER set's file on the card (an earlier kit's, layout
///   1 or 2) whose key holds the SAME native identity line (the GL stack's builds, libshacccg by size + hash, vitaGL's live compiler options),
///   the SAME attribute bindings and this program's SAME name, vertex text and fragment text, and which says that program was verified on this
///   console: its two blobs load as a hit (no compile). Once the set has its own file, that file decides every program (review: an unverified
///   program there -- DIFFERENT on a verify start, refused at load -- is compiled and compared, never taken again from another file);
/// - else the program is compiled from source (a miss), as before.
/// Exact by construction: a reused blob is this console's own compiler output for exactly these inputs, checked byte for byte against a
/// second compile on this console when it was made (kit #5's verify), and passed through the same native check (shepgl_gxp_check) as any
/// cached blob. What it assumes, and the kit's device check tests: a program's compiled bytes do not depend on which other programs were
/// compiled before it in the same process (each glCompileShader is its own libshacccg call). <c>SHEPHERD_GXP_CACHE=verify</c> compiles
/// every program and compares it with whatever the file holds (reused ones included): the proof on the device.
/// Never in the kit: no compiled shader is shipped (the console's compiler output exists only on the card).
/// The written file: this set's key with the header "v2" (its own name: kit 14.1's v1 file of the same set is left as it is), every
/// program's two blobs (loaded or compiled) and its flag: verified = loaded as a hit, or compiled and identical to the file's blob;
/// unverified = compiled with nothing to compare (the next start compiles only those and compares). Written only when it changed.
/// <c>SHEPHERD_K142_GXP=0</c> (or <c>SHEPHERD_K142_BOOT=0</c>, the track's master) = kit 14.1's cache exactly (layout 1, all or nothing).</summary>
sealed partial class GxpCache
{
    static readonly bool ReuseOn = Environment.GetEnvironmentVariable("SHEPHERD_K142_GXP") != "0" && Environment.GetEnvironmentVariable("SHEPHERD_K142_BOOT") != "0";
    const int Version2 = 2;
    /// <summary>At most this many other files are read for reuse (newest first; ~29-78 KiB each on the device).</summary>
    const int MaxReuseFiles = 8;

    bool _v2;
    bool[] _hit;          // program i loads its source blobs (no compile)
    bool[] _srcVerified;  // program i's source blobs were verified on this console (for exactly its texts)
    string[] _from;       // the file program i's source blobs came from (null = none)
    bool _ownOk;          // this set's own v2 file was read and matches
    bool[] _ownVerified;  // its per-program flags as read (to know whether the file changed)
    bool[] _refusedAtLoad; // kit 14.2 review: program i's source blobs were refused at load (written unverified, whatever the compile gives)
    readonly List<string> _notes = new();
    int _filesRead;

    /// <summary>One file as read: its key text, layout version, and per program its name, verified flag, two blobs.</summary>
    sealed class FileSet { public string Key; public int Version; public string[] Names; public bool[] Verified; public byte[][] Blobs; }
    /// <summary>Another set's file in the cache folder (a class, not a value tuple: no AOT instantiation of its own in the eboot).</summary>
    sealed class OtherFile
    {
        public string Name, FilePath; public byte[] Data;
        public OtherFile(string name, string path, byte[] data) { Name = name; FilePath = path; Data = data; }
        public byte[] Read() => Data ?? File.ReadAllBytes(FilePath);
    }

    /// <summary>The key's head: the layout version, the native identity, the attribute bindings (Key's first three lines).</summary>
    static string Head(int version, string identity, (uint loc, string name)[] attributes)
    {
        var sb = new StringBuilder();
        sb.Append("shepherd gxp cache v").Append(version).Append('\n').Append(identity).Append('\n').Append("attributes");
        foreach (var (loc, name) in attributes) sb.Append(' ').Append(loc).Append('=').Append(name);
        sb.Append('\n');
        return sb.ToString();
    }
    /// <summary>The key's program list (Key's layout after the head).</summary>
    static string ProgramsText(List<Src> progs)
    {
        var sb = new StringBuilder();
        foreach (var p in progs)
            sb.Append("program ").Append(p.Name).Append('\n').Append("vertex ").Append(p.Vs.Length).Append('\n').Append(p.Vs).Append('\n')
              .Append("fragment ").Append(p.Fs.Length).Append('\n').Append(p.Fs).Append('\n');
        return sb.ToString();
    }
    static string FileName(string key) => "programs-" + IcallManifest.ContentHash(Encoding.UTF8.GetBytes(key)).ToString("x16") + ".gxpc";

    /// <summary>Reads either layout: null = it is a whole, undamaged gxp cache file (its parts in <paramref name="f"/>), else why not.</summary>
    static string Parse(byte[] b, out FileSet f)
    {
        f = null;
        if (b.Length > MaxFile) return "the file is " + b.Length.ToString() + " bytes (more than " + MaxFile.ToString() + ")";
        if (b.Length < 8 + 4 * 4 + 8 || Encoding.ASCII.GetString(b, 0, 8) != Magic) return "not a gxp cache file";
        if (IcallManifest.ContentHash(b.AsSpan(0, b.Length - 8)) != BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(b.Length - 8))) return "its checksum does not match (damaged)";
        int pos = 8, end = b.Length - 8;
        bool Int(out int v) { v = 0; if (pos + 4 > end) return false; v = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(pos)); pos += 4; return true; }
        bool Bytes(out byte[] x) { x = null; if (!Int(out int n) || n < 0 || n > end - pos) return false; x = b.AsSpan(pos, n).ToArray(); pos += n; return true; }
        if (!Int(out int ver) || (ver != Version && ver != Version2)) return "layout version " + ver.ToString() + ", this engine reads " + Version.ToString() + " and " + Version2.ToString();
        if (!Int(out int flags)) return "truncated";
        if (!Bytes(out var k)) return "truncated key";
        if (!Int(out int count) || count < 0 || count > 4096) return "a bad program count";
        var r = new FileSet { Key = Encoding.UTF8.GetString(k), Version = ver, Names = new string[count], Verified = new bool[count], Blobs = new byte[count * 2][] };
        for (int i = 0; i < count; i++)
        {
            if (!Bytes(out var nb)) return "truncated program list";
            int pf = flags;
            if (ver == Version2 && !Int(out pf)) return "truncated program list";
            if (!Bytes(out r.Blobs[2 * i]) || !Bytes(out r.Blobs[2 * i + 1])) return "truncated program list";
            r.Names[i] = Encoding.UTF8.GetString(nb);
            r.Verified[i] = (pf & FlagVerified) != 0;
        }
        if (pos != end) return (end - pos).ToString() + " unexplained bytes before the checksum";
        f = r;
        return null;
    }

    /// <summary>The program texts a file's key holds, after its head: (name, vertex, fragment) in order, or null when the key's program list
    /// is not in Key's layout or does not name the file's programs in the file's order.</summary>
    static string[] KeyPrograms(string key, int at, FileSet f)
    {
        var res = new string[f.Names.Length * 3];
        int i = at;
        bool Line(string word, out string rest)
        {
            rest = null;
            if (string.CompareOrdinal(key, i, word, 0, word.Length) != 0) return false;
            int nl = key.IndexOf('\n', i + word.Length);
            if (nl < 0) return false;
            rest = key.Substring(i + word.Length, nl - i - word.Length); i = nl + 1; return true;
        }
        bool Text(string word, out string text)
        {
            text = null;
            if (!Line(word, out var len) || !int.TryParse(len, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) || n < 0 || i + n + 1 > key.Length || key[i + n] != '\n') return false;
            text = key.Substring(i, n); i += n + 1; return true;
        }
        for (int p = 0; p < f.Names.Length; p++)
        {
            if (!Line("program ", out var name) || name != f.Names[p] || !Text("vertex ", out res[3 * p + 1]) || !Text("fragment ", out res[3 * p + 2])) return null;
            res[3 * p] = name;
        }
        return i == key.Length ? res : null;
    }

    static bool CoreProgram(string name) => name is "sprite" or "sprite+SDF" or "copy";

    /// <summary>The planner (no native call: the Mac self-test runs it): for each program of <paramref name="progs"/>, the source blobs and
    /// whether they were verified on this console, from this set's own file (<paramref name="own"/>, may be null) or else the other files
    /// (newest first). Returns how many other files were looked at. A program with an empty slot (a refusal kit #13 kept) counts only
    /// when the refused-program rule is on and it is not a core program.
    /// Kit 14.2 review: when this set's own file is usable, every program comes from it or is compiled -- other sets' files are read only for a
    /// set that has no usable file of its own yet (the first start of a new set). The own file is this set's latest record on this console: a
    /// program it holds UNVERIFIED was compiled with nothing to compare, came out DIFFERENT on a verify start, or was refused at load -- so it is
    /// compiled and compared with the own file's blob (kit #5's verify, per program), never replaced by another file's copy (which could be the
    /// very blob a verify start just showed to differ, or the one the native side refused: such a copy would be loaded again on every start).</summary>
    static int Plan(string key2, string identity, (uint loc, string name)[] attributes, List<Src> progs, FileSet own, Func<List<OtherFile>> others,
        byte[][] blobs, bool[] verified, string[] from, List<string> notes, string ownName)
    {
        int n = progs.Count, looked = 0;
        bool Usable(int i, byte[] v, byte[] f) => v != null && f != null && (v.Length > 0 && f.Length > 0 || v.Length == 0 && f.Length == 0 && RefusedOn && !CoreProgram(progs[i].Name));
        if (own != null)
        {
            for (int i = 0; i < n; i++)
                if (Usable(i, own.Blobs[2 * i], own.Blobs[2 * i + 1])) { blobs[2 * i] = own.Blobs[2 * i]; blobs[2 * i + 1] = own.Blobs[2 * i + 1]; verified[i] = own.Verified[i]; from[i] = ownName; }
            return 0;   // (kit 14.2 review: the own file decides; the folder is not listed)
        }
        bool Wanted() { for (int i = 0; i < n; i++) if (!verified[i]) return true; return false; }
        if (others == null || !Wanted()) return 0;
        List<OtherFile> list;
        try { list = others(); } catch (Exception e) { notes.Add("the cache folder not listed (" + e.GetBaseException().Message + ")"); return 0; }
        var heads = new string[] { Head(Version, identity, attributes), Head(Version2, identity, attributes) };
        foreach (var o in list)
        {
            if (looked >= MaxReuseFiles || !Wanted()) break;
            looked++;
            string name = o.Name;
            byte[] b;
            try { b = o.Read(); } catch (Exception e) { notes.Add(name + " not read (" + e.GetBaseException().Message + ")"); continue; }
            var why = Parse(b, out var f);
            if (why != null) { notes.Add(name + ": " + why); continue; }
            if (f.Key == key2) continue;   // (this set's own key under another name: never written so; ignored)
            string head = heads[f.Version == Version2 ? 1 : 0];
            if (!f.Key.StartsWith(head, StringComparison.Ordinal)) continue;   // another identity (compiler / options / GL stack) or other bindings: nothing reusable
            var texts = KeyPrograms(f.Key, head.Length, f);
            if (texts == null) { notes.Add(name + ": its key's program list is not readable"); continue; }
            for (int i = 0; i < n; i++)
            {
                if (verified[i]) continue;
                for (int j = 0; j < f.Names.Length; j++)
                    if (f.Verified[j] && texts[3 * j] == progs[i].Name && texts[3 * j + 1] == progs[i].Vs && texts[3 * j + 2] == progs[i].Fs && Usable(i, f.Blobs[2 * j], f.Blobs[2 * j + 1]))
                    {
                        blobs[2 * i] = f.Blobs[2 * j]; blobs[2 * i + 1] = f.Blobs[2 * j + 1]; verified[i] = true; from[i] = name; break;
                    }
            }
        }
        return looked;
    }

    /// <summary>The other set files in the cache folder, newest first (this set's own file left out). (A plain insertion sort: a handful
    /// of files, and no generic sort instantiation in the eboot.)</summary>
    static List<OtherFile> OtherFiles(string ownPath)
    {
        var list = new List<OtherFile>();
        string[] files = Directory.Exists(Dir) ? Directory.GetFiles(Dir, "programs-*.gxpc") : Array.Empty<string>();
        var when = new long[files.Length];
        for (int i = 0; i < files.Length; i++) try { when[i] = File.GetLastWriteTimeUtc(files[i]).Ticks; } catch { when[i] = 0; }
        for (int i = 1; i < files.Length; i++)
            for (int j = i; j > 0 && (when[j] > when[j - 1] || when[j] == when[j - 1] && string.CompareOrdinal(files[j], files[j - 1]) < 0); j--)
            { (when[j], when[j - 1]) = (when[j - 1], when[j]); (files[j], files[j - 1]) = (files[j - 1], files[j]); }
        foreach (var p in files)
            if (!string.Equals(p, ownPath, StringComparison.Ordinal) && p.EndsWith(".gxpc", StringComparison.Ordinal)) list.Add(new OtherFile(Path.GetFileName(p), p, null));
        return list;
    }

    static GxpCache BeginV2(List<Src> progs, string identity, (uint loc, string name)[] attributes, int identityMs, Stopwatch sw)
    {
        string key2 = Head(Version2, identity, attributes) + ProgramsText(progs);
        string path2 = Path.Combine(Dir, FileName(key2));
        int n = progs.Count;
        var c = new GxpCache(progs, key2, path2, identityMs, sw) { _v2 = true };
        c._file = new byte[n * 2][]; c._hit = new bool[n]; c._srcVerified = new bool[n]; c._from = new string[n]; c._refusedAtLoad = new bool[n];
        FileSet own = null;
        try
        {
            if (!File.Exists(path2)) c._why = "no cache file for this set yet";
            else
            {
                c._why = Parse(File.ReadAllBytes(path2), out own);
                if (c._why == null && (own.Version != Version2 || own.Key != key2)) { c._why = "made for other shaders, another compiler or other options (its key differs)"; own = null; }
                if (c._why == null && own.Names.Length != n) { c._why = own.Names.Length.ToString() + " programs, this start builds " + n.ToString(); own = null; }
                for (int i = 0; own != null && i < n; i++) if (own.Names[i] != progs[i].Name) { c._why = "program " + i.ToString() + " is '" + own.Names[i] + "'"; own = null; }
                if (own == null) c._why ??= "not usable";
            }
        }
        catch (Exception e) { c._why = "the file could not be read (" + e.GetBaseException().Message + ")"; own = null; }
        if (own != null) { c._ownOk = true; c._ownVerified = (bool[])own.Verified.Clone(); }
        c._filesRead = Plan(key2, identity, attributes, progs, own, () => OtherFiles(path2), c._file, c._srcVerified, c._from, c._notes, Path.GetFileName(path2));
        // the native check of every blob a program would load or compare with (as kit #5's Begin does for the whole file)
        for (int i = 0; i < n; i++)
        {
            byte[] v = c._file[2 * i], f = c._file[2 * i + 1];
            if (v == null || v.Length == 0) continue;
            string bad = !ShepGl.GxpCheck(v, 0) ? "vertex" : !ShepGl.GxpCheck(f, 1) ? "fragment" : null;
            if (bad != null)
            {
                c._notes.Add(progs[i].Name + "'s " + bad + " shader from " + c._from[i] + " refused (" + ShepGl.GxpWhy() + "): compiled");
                c._file[2 * i] = c._file[2 * i + 1] = null; c._srcVerified[i] = false; c._from[i] = null;
            }
        }
        int hits = 0, withSrc = 0;
        for (int i = 0; i < n; i++)
        {
            c._hit[i] = c._file[2 * i] != null && c._srcVerified[i] && !AlwaysVerify;
            if (c._hit[i]) hits++;
            else if (c._file[2 * i] != null) withSrc++;
        }
        c.State = hits == n ? Kind.Hit : withSrc > 0 ? Kind.Verify : Kind.Miss;
        return c;
    }

    bool HitV2(string name) { int i = Index(name); return i >= 0 && _hit[i]; }
    bool BlobsV2(string name, out byte[] vs, out byte[] fs)
    {
        vs = fs = null;
        int i = Index(name);
        if (i < 0 || !_hit[i]) return false;
        vs = _file[2 * i]; fs = _file[2 * i + 1]; return true;
    }
    void LoadRefusedV2(string name, string why)
    {
        int i = Index(name);
        // (it is compiled from source now. Kit 14.2 review: whatever the compile gives, the program is written UNVERIFIED -- a blob the native side
        // refused is no proof, even when the compile's bytes are the same -- so the next start compiles it again and compares, as kit #5's dropped
        // file did for the whole set; with the own file deciding (Plan), the refused copy of another file is never taken again)
        if (i >= 0) { _hit[i] = false; _srcVerified[i] = false; _refusedAtLoad[i] = true; }
        _notes.Add(name + "'s cached shader refused at load (" + why + "): compiled, written unverified");
        Log.Warn("[gl] gxp cache: " + name + "'s cached shader refused at load (" + why + "): that program compiled from source");
    }
    void FailedV2(string name)
    {
        int i = Index(name);
        if (i < 0) { _problems.Add(name + ": not in the program set"); return; }
        if (_hit[i]) { if (_file[2 * i].Length == 0) return; _problems.Add(name + ": did not build"); return; }
        if (RefusedOn) { _compiled[2 * i] = _compiled[2 * i + 1] = Array.Empty<byte>(); return; }
        _problems.Add(name + ": did not build");
    }

    /// <summary>After the set (layout 2): the merged file, written when it changed, and one line.</summary>
    void EndV2()
    {
        int n = _progs.Count, hitOwn = 0, hitOther = 0, newOnes = 0, sameNow = 0, unread = 0, refusedNow = 0;
        var blobs = new byte[n * 2][]; var ver = new bool[n]; var diff = new List<string>(); var reusedFrom = new List<string>();
        for (int i = 0; i < n; i++)
        {
            if (_hit[i])
            {
                blobs[2 * i] = _file[2 * i]; blobs[2 * i + 1] = _file[2 * i + 1]; ver[i] = true;
                if (_from[i] == Path.GetFileName(_path)) hitOwn++;
                else { hitOther++; if (!reusedFrom.Contains(_from[i])) reusedFrom.Add(_from[i]); }
                continue;
            }
            byte[] cv = _compiled[2 * i], cf = _compiled[2 * i + 1];
            if (cv == null || cf == null) { unread++; continue; }
            blobs[2 * i] = cv; blobs[2 * i + 1] = cf;
            if (_refusedAtLoad[i]) { refusedNow++; continue; }   // (kit 14.2 review: unverified -- the next start compiles it and compares)
            if (_file[2 * i] != null)
            {
                bool v = cv.AsSpan().SequenceEqual(_file[2 * i]), f = cf.AsSpan().SequenceEqual(_file[2 * i + 1]);
                if (v && f) { ver[i] = true; sameNow++; }
                else diff.Add(_progs[i].Name + " (" + (v ? "" : "vertex " + cv.Length.ToString() + " vs " + _file[2 * i].Length.ToString() + " B") + (!v && !f ? ", " : "") + (f ? "" : "fragment " + cf.Length.ToString() + " vs " + _file[2 * i + 1].Length.ToString() + " B") + " from " + _from[i] + ")");
            }
            else newOnes++;
        }
        string file = Path.GetFileName(_path), of = " of " + n.ToString();
        var sb = new StringBuilder("[gl] gxp cache: ");
        sb.Append(State == Kind.Hit ? "hit" : State == Kind.Verify ? "verify" : "miss").Append(" (kit 14.2: per program; SHEPHERD_K142_GXP=0 = kit 14.1's whole-set file) -- ");
        sb.Append((hitOwn + hitOther).ToString()).Append(of).Append(" programs loaded (").Append(hitOwn.ToString()).Append(" from ").Append(file);
        if (!_ownOk) sb.Append(" [").Append(_why).Append(']');
        sb.Append(", ").Append(hitOther.ToString()).Append(" reused from ").Append(reusedFrom.Count == 0 ? "no other file" : string.Join(" + ", reusedFrom)).Append(": verified on this console for the same texts), ");
        sb.Append((n - hitOwn - hitOther).ToString()).Append(" compiled (").Append(newOnes.ToString()).Append(" with nothing to compare, ").Append(sameNow.ToString()).Append(" byte-identical to the file's -> verified, ")
          .Append(diff.Count.ToString()).Append(" DIFFERENT");
        if (refusedNow > 0) sb.Append(", ").Append(refusedNow.ToString()).Append(" refused at load -> written unverified");
        sb.Append(')');
        if (_filesRead > 0) sb.Append("; ").Append(_filesRead.ToString()).Append(" other set file(s) read");
        if (_notes.Count > 0) sb.Append("; notes: ").Append(string.Join("; ", _notes));
        if (_problems.Count > 0 || unread > 0)
        {
            sb.Append("; NOT written: ").Append(_problems.Count > 0 ? string.Join("; ", _problems) : unread.ToString() + " program(s) not read back").Append(" (").Append(_sw.ElapsedMilliseconds.ToString()).Append(" ms)");
            Log.Warn(sb.ToString());
            return;
        }
        bool changed = !_ownOk;
        for (int i = 0; i < n && !changed; i++) if (!_hit[i] || ver[i] != _ownVerified[i]) changed = true;
        if (changed)
        {
            string err;
            try { err = WriteAtomic(_path, EncodeV2(_key, _progs, blobs, ver)); } catch (Exception e) { err = e.GetBaseException().Message; }
            int unver = 0; for (int i = 0; i < n; i++) if (!ver[i]) unver++;
            if (err != null) sb.Append("; writing ").Append(file).Append(" failed: ").Append(err);
            else if (unver == 0) sb.Append("; written ").Append(file).Append(" (").Append(n.ToString()).Append(" verified: the next start loads every program)");
            else sb.Append("; written ").Append(file).Append(" (").Append((n - unver).ToString()).Append(" verified, ").Append(unver.ToString()).Append(" unverified: the next start compiles those ").Append(unver.ToString()).Append(" and compares)");
        }
        else sb.Append("; ").Append(file).Append(" unchanged");
        if (AlwaysVerify) sb.Append(" (SHEPHERD_GXP_CACHE=verify: every program compiled and compared)");
        sb.Append("; identity ").Append(_identityMs.ToString()).Append(" ms, ").Append(_sw.ElapsedMilliseconds.ToString()).Append(" ms in all");
        if (diff.Count > 0) { sb.Append("; the compiler's output DIFFERS for ").Append(string.Join(", ", diff)); Log.Warn(sb.ToString()); }
        else Log.Info(sb.ToString());
    }

    /// <summary>Layout 2: as layout 1 (Encode) with a u32 flags word per program after its name (1 = verified on this console).
    /// Kit 14.2 review: one 8-byte HEAP buffer for the words, no stackalloc -- this track found that an exception thrown inside a frame with
    /// stackalloc may never reach a caller's handler on the Vita build (the stale-pk2 crash, VitaPack2Format.CheckMadeFrom); EndV2's handler must
    /// see a MemoryStream that runs out of memory here. The bytes are the same (the Mac self-test compares them with the stackalloc form).</summary>
    static byte[] EncodeV2(string key, List<Src> progs, byte[][] blobs, bool[] verified)
    {
        var ms = new MemoryStream();
        var t = new byte[8];
        void U32(int v) { BinaryPrimitives.WriteInt32LittleEndian(t, v); ms.Write(t, 0, 4); }
        void Bytes(byte[] x) { U32(x.Length); ms.Write(x); }
        ms.Write(Encoding.ASCII.GetBytes(Magic)); U32(Version2); U32(0);
        Bytes(Encoding.UTF8.GetBytes(key)); U32(progs.Count);
        for (int i = 0; i < progs.Count; i++) { Bytes(Encoding.UTF8.GetBytes(progs[i].Name)); U32(verified[i] ? FlagVerified : 0); Bytes(blobs[2 * i]); Bytes(blobs[2 * i + 1]); }
        BinaryPrimitives.WriteUInt64LittleEndian(t, IcallManifest.ContentHash(ms.GetBuffer().AsSpan(0, (int)ms.Length))); ms.Write(t, 0, 8);
        return ms.ToArray();
    }

#if !SHEPHERD_EBOOT
    /// <summary>The Mac self-test's layout-2 cases (boot gxpcachetest): the key's layout = kit #5's, the round trip with per-program flags,
    /// every single-bit change / truncation refused, and the planner: reuse from a layout-1 and a layout-2 file of another set (same texts),
    /// never from another identity / other bindings / one changed character / an unverified program, the own file's unverified program
    /// left to verify, a newer file preferred, empty slots by the kit #13 rule, a negative control (the text compare dropped reuses the
    /// wrong program: the case that must fail does).</summary>
    static void SelfTestV2(Action<bool, string> Check, Func<int, byte[]> Blob, List<Src> set, (uint, string)[] attrs, byte[][] blobs)
    {
        const string id = "identity line";
        Check(Head(Version, id, attrs) + ProgramsText(set) == Key(id, set, attrs), "v2: the key's head + program list = kit #5's key (layout 1)");
        var ver = new[] { true, false, true };
        string key2 = Head(Version2, id, attrs) + ProgramsText(set);
        var f2 = EncodeV2(key2, set, blobs, ver);
        bool Same(byte[][] a, byte[][] b) { if (a == null || a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] == null || !a[i].AsSpan().SequenceEqual(b[i])) return false; return true; }
        Check(Parse(f2, out var p2) == null && p2.Version == 2 && p2.Key == key2 && Same(p2.Blobs, blobs) && p2.Verified[0] && !p2.Verified[1] && p2.Verified[2], "v2: round trip with per-program flags");
        int bad = 0, flips = 0;
        for (int i = 0; i < f2.Length; i++) { var c = (byte[])f2.Clone(); c[i] ^= 0x10; flips++; try { if (Parse(c, out _) == null) bad++; } catch { bad++; } }
        Check(bad == 0, "v2: every single-bit change refused without an exception (" + (flips - bad).ToString() + " of " + flips.ToString() + ")");
        bad = 0; for (int k = 0; k < f2.Length; k++) try { if (Parse(f2[..k], out _) == null) bad++; } catch { bad++; }
        Check(bad == 0, "v2: every truncation refused (" + f2.Length.ToString() + ")");
        // a layout-1 file of a set WITHOUT the third program (an earlier kit), verified: the new set reuses the two, compiles the third
        var old = set.GetRange(0, 2); var oldBlobs = blobs[..4];
        var f1 = Encode(Key(id, old, attrs), old, oldBlobs, true);
        var nb = new byte[6][]; var nv = new bool[3]; var nf = new string[3]; var notes = new List<string>();
        var bigger = new List<Src>(set);
        int looked = Plan(key2, id, attrs, bigger, null, L(("old-v1.gxpc", f1)), nb, nv, nf, notes, "own");
        Check(looked == 1 && nv[0] && nv[1] && !nv[2] && nb[4] == null && nb[0].AsSpan().SequenceEqual(blobs[0]) && nb[3].AsSpan().SequenceEqual(blobs[3]) && nf[0] == "old-v1.gxpc",
            "plan: a verified layout-1 file of another set lends its two programs (same texts), the new one is left to compile");
        // the same file unverified: nothing reused
        var f1u = Encode(Key(id, old, attrs), old, oldBlobs, false);
        nb = new byte[6][]; nv = new bool[3]; nf = new string[3];
        Plan(key2, id, attrs, bigger, null, L(("old-u.gxpc", f1u)), nb, nv, nf, notes, "own");
        Check(!nv[0] && !nv[1] && nb[0] == null, "plan: an UNVERIFIED file lends nothing");
        // another identity / other bindings / one character of one text changed: nothing reused for it
        var fo = Encode(Key("identity line 2", old, attrs), old, oldBlobs, true);
        var fa = Encode(Key(id, old, new[] { (0u, "a_pos"), (2u, "a_color") }), old, oldBlobs, true);
        var changed = new List<Src> { set[0], new(set[1].Name, set[1].Vs, set[1].Fs + " "), set[2] };
        nb = new byte[6][]; nv = new bool[3]; nf = new string[3];
        Plan(Head(Version2, id, attrs) + ProgramsText(changed), id, attrs, changed, null, L(("other-id.gxpc", fo), ("other-attr.gxpc", fa), ("old-v1.gxpc", f1)), nb, nv, nf, notes, "own");
        Check(nv[0] && nf[0] == "old-v1.gxpc" && !nv[1] && nb[2] == null && !nv[2], "plan: another identity and other bindings lend nothing; a program whose fragment text changed by ONE character is compiled");
        // own layout-2 file: the verified programs load, the unverified one is left to verify (its blob kept as the comparison)
        Parse(f2, out var ownSet);
        nb = new byte[6][]; nv = new bool[3]; nf = new string[3];
        Plan(key2, id, attrs, set, ownSet, null, nb, nv, nf, notes, "own");
        Check(nv[0] && !nv[1] && nv[2] && nb[2] != null && nf[1] == "own", "plan: this set's own file -- verified programs load, the unverified one keeps its blob to compare with");
        // kit 14.2 review: ... and a verified copy of that program (other bytes) in ANOTHER file does NOT replace it -- the own file decides, the
        // folder is not read (WIP 5's planner took the copy: a program a verify start had shown DIFFERENT was loaded from the old file every start)
        var contra = (byte[][])blobs.Clone(); contra[2] = Blob(91); contra[3] = Blob(92);
        var f1all = Encode(Key(id, set, attrs), set, contra, true);
        nb = new byte[6][]; nv = new bool[3]; nf = new string[3];
        int lk = Plan(key2, id, attrs, set, ownSet, L(("full-v1.gxpc", f1all)), nb, nv, nf, notes, "own");
        Check(lk == 0 && nv[0] && !nv[1] && nv[2] && nf[1] == "own" && nb[2].AsSpan().SequenceEqual(blobs[2]) && nb[3].AsSpan().SequenceEqual(blobs[3]),
            "plan (review): the own file's unverified program is compiled and compared with the OWN blob even when another file holds a verified copy of the same texts (that file not read)");
        SelfTestV2Heal(Check, Blob, set, blobs, key2, id, attrs);
        // EncodeV2 (heap buffers, kit 14.2 review) writes the same bytes as WIP 5's stackalloc form
        var ebl = (byte[][])blobs.Clone(); ebl[4] = ebl[5] = Array.Empty<byte>();
        var ver2 = new[] { false, false, true };
        Check(EncodeV2(key2, set, blobs, ver).AsSpan().SequenceEqual(EncodeV2Stackalloc(key2, set, blobs, ver)) && EncodeV2(key2, set, ebl, ver2).AsSpan().SequenceEqual(EncodeV2Stackalloc(key2, set, ebl, ver2)),
            "v2 (review): EncodeV2 without stackalloc = the stackalloc form, byte for byte (two files, one with an empty slot)");
        // a layout-2 file of another set lends only its VERIFIED programs
        var other2 = EncodeV2(Head(Version2, id, attrs) + ProgramsText(old), old, oldBlobs, new[] { false, true });
        nb = new byte[6][]; nv = new bool[3]; nf = new string[3];
        Plan(key2, id, attrs, set, null, L(("other-v2.gxpc", other2)), nb, nv, nf, notes, "own");
        Check(!nv[0] && nv[1] && nb[0] == null && nf[1] == "other-v2.gxpc", "plan: a layout-2 file of another set lends its verified program only");
        // two files hold the same program: the first in the list (the newest) is taken; a damaged file is skipped with a note
        var alt = (byte[][])oldBlobs.Clone(); alt[0] = Blob(77); alt[1] = Blob(88);
        var fnew = Encode(Key(id, old, attrs), old, alt, true);
        var damaged = (byte[])f1.Clone(); damaged[40] ^= 1;
        nb = new byte[6][]; nv = new bool[3]; nf = new string[3]; notes.Clear();
        Plan(key2, id, attrs, set, null, L(("damaged.gxpc", damaged), ("newer.gxpc", fnew), ("older.gxpc", f1)), nb, nv, nf, notes, "own");
        Check(nv[0] && nb[0].AsSpan().SequenceEqual(alt[0]) && nf[0] == "newer.gxpc" && nf[1] == "newer.gxpc" && notes.Count == 1 && notes[0].StartsWith("damaged.gxpc"), "plan: the newest file holding the program wins; a damaged file is skipped with a note");
        // kit #13's empty slot: an optional program's refusal is reused (the console refused exactly these texts), a core program's never
        var coreSet = new List<Src> { new("sprite", set[0].Vs, set[0].Fs), set[2] };   // (set[2] = "grab": optional; "copy" is a core program)
        var fe = Encode(Key(id, coreSet, attrs), coreSet, new[] { Array.Empty<byte>(), Array.Empty<byte>(), Array.Empty<byte>(), Array.Empty<byte>() }, true);
        nb = new byte[4][]; nv = new bool[2]; nf = new string[2];
        Plan(Head(Version2, id, attrs) + ProgramsText(coreSet), id, attrs, coreSet, null, L(("empty.gxpc", fe)), nb, nv, nf, notes, "own");
        Check(!nv[0] && nv[1] == RefusedOn && (!RefusedOn || nb[2].Length == 0), "plan: an optional program's empty slot is reused (kit #13 rule), a core program's empty slot never");
        // negative control: a planner that ignores the fragment text would reuse the changed program -- the case above must then fail
        var neg = new List<Src> { set[0], new(set[1].Name, set[1].Vs, set[1].Fs + " "), set[2] };
        var ft = KeyPrograms(Key(id, old, attrs), Head(Version, id, attrs).Length, ParseOk(f1));
        bool wouldReuse = ft != null && ft[3] == neg[1].Name && ft[4] == neg[1].Vs;   // (name + vertex alone match)
        Check(wouldReuse && ft[5] != neg[1].Fs, "negative control: name + vertex text alone would match the changed program (the fragment compare is what refuses it)");
        // the same Mac self-test runs the boot track's catalog worker cases (kit 14.2 (d), Runtime/JsonBake.cs)
        var dir = Path.Combine(Path.GetTempPath(), "shepherd-k142-catalog-" + Environment.ProcessId.ToString());
        try { Runtime.JsonBake.SelfTestAhead(Check, dir); } finally { try { Directory.Delete(dir, true); } catch { } }
    }
    static FileSet ParseOk(byte[] b) { Parse(b, out var f); return f; }

    /// <summary>Kit 14.2 review (boot gxpcachetest): the per-program file heals as kit #5's does -- EndV2 run for real on a temp path.
    /// (1) A verify start (every program compiled) where program 1 -- reused from an older file -- comes out DIFFERENT: written with the new
    /// compile, unverified; the next start (the own file + that older file, which still says verified) compiles program 1 and compares with the
    /// OWN blob (WIP 5's planner took the older copy and loaded it on every later start); identical there -> verified. (2) A program reused from
    /// another file and refused at load, its compile byte-identical to the refused blob: written UNVERIFIED (WIP 5 wrote it verified: loaded and
    /// refused on every start); the next start compiles it again.</summary>
    static void SelfTestV2Heal(Action<bool, string> Check, Func<int, byte[]> Blob, List<Src> set, byte[][] blobs, string key2, string id, (uint, string)[] attrs)
    {
        int n = set.Count;
        var dir = Path.Combine(Path.GetTempPath(), "shepherd-k142-gxpheal-" + Environment.ProcessId.ToString());
        try
        {
            string path = Path.Combine(dir, FileName(key2)), own = Path.GetFileName(path);
            GxpCache Make(byte[][] src, bool[] srcVer, string[] from, bool[] hit, bool[] ownVer)
            {
                var c = new GxpCache(set, key2, path, 0, Stopwatch.StartNew()) { _v2 = true };
                c._file = src; c._srcVerified = srcVer; c._from = from; c._hit = hit; c._refusedAtLoad = new bool[n];
                c._ownOk = ownVer != null; c._ownVerified = ownVer;
                int h = 0, w = 0; for (int i = 0; i < n; i++) { if (hit[i]) h++; else if (src[2 * i] != null) w++; }
                c.State = h == n ? Kind.Hit : w > 0 ? Kind.Verify : Kind.Miss;
                return c;
            }
            FileSet Written() => File.Exists(path) && Parse(File.ReadAllBytes(path), out var f) == null ? f : null;
            var old = Encode(Key(id, set, attrs), set, blobs, true);   // an older kit's file of the same texts, verified (layout 1)
            var newer = (byte[][])blobs.Clone(); newer[2] = Blob(61); newer[3] = Blob(62);   // program 1's compile on the verify start: DIFFERENT
            // (1a) the verify start: every program compiled; the sources = the own file (all verified), program 1's being the reused older blob
            var c1 = Make((byte[][])blobs.Clone(), new[] { true, true, true }, new[] { own, "old-v1.gxpc", own }, new bool[n], new[] { true, true, true });
            for (int i = 0; i < 2 * n; i++) c1._compiled[i] = newer[i];
            c1.EndV2();
            var w1 = Written();
            Check(w1 != null && w1.Verified[0] && !w1.Verified[1] && w1.Verified[2] && w1.Blobs[2].AsSpan().SequenceEqual(newer[2]) && w1.Blobs[3].AsSpan().SequenceEqual(newer[3]),
                "heal (review): a verify start's DIFFERENT program is written with the new compile, unverified");
            // (1b) the next start: the own file + the older file (still 'verified' for program 1's old bytes)
            var nb = new byte[2 * n][]; var nv = new bool[n]; var nf = new string[n]; var notes = new List<string>();
            int looked = w1 == null ? -1 : Plan(key2, id, attrs, set, w1, L(("old-v1.gxpc", old)), nb, nv, nf, notes, own);
            Check(looked == 0 && nv[0] && !nv[1] && nv[2] && nf[1] == own && nb[2] != null && nb[2].AsSpan().SequenceEqual(newer[2]),
                "heal (review): the next start compiles that program and compares with the own file's blob -- the older file's copy (shown DIFFERENT) is not taken");
            // (1c) that start: programs 0 / 2 load, program 1 compiles to the own blob -> verified (the new bytes)
            if (looked == 0)
            {
                var c2 = Make(nb, nv, nf, new[] { true, false, true }, (bool[])w1.Verified.Clone());
                c2._compiled[2] = newer[2]; c2._compiled[3] = newer[3];
                c2.EndV2();
            }
            var w2 = Written();
            Check(w2 != null && w2.Verified[0] && w2.Verified[1] && w2.Verified[2] && w2.Blobs[2].AsSpan().SequenceEqual(newer[2]),
                "heal (review): ... byte-identical there -> verified, with the new bytes (kit #5's verify, per program)");
            // (2) a program reused from another file, refused at load, compiled to the SAME bytes as the refused blob
            try { File.Delete(path); } catch { }
            var c3 = Make((byte[][])blobs.Clone(), new[] { true, true, true }, new[] { "old-v1.gxpc", "old-v1.gxpc", "old-v1.gxpc" }, new[] { true, true, true }, null);
            c3.LoadRefusedV2(set[1].Name, "a self-test refusal");
            c3._compiled[2] = blobs[2]; c3._compiled[3] = blobs[3];
            c3.EndV2();
            var w3 = Written();
            Check(w3 != null && w3.Verified[0] && !w3.Verified[1] && w3.Verified[2] && w3.Blobs[2].AsSpan().SequenceEqual(blobs[2]),
                "heal (review): a program refused at load is written UNVERIFIED even when its compile equals the refused blob");
            nb = new byte[2 * n][]; nv = new bool[n]; nf = new string[n];
            looked = w3 == null ? -1 : Plan(key2, id, attrs, set, w3, L(("old-v1.gxpc", old)), nb, nv, nf, notes, own);
            Check(looked == 0 && !nv[1] && nf[1] == own, "heal (review): ... and the next start compiles it again (the other file's refused copy is not taken)");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
    /// <summary>WIP 5's EncodeV2 (stackalloc), kept for the Mac self-test's byte-for-byte comparison only.</summary>
    static byte[] EncodeV2Stackalloc(string key, List<Src> progs, byte[][] blobs, bool[] verified)
    {
        var ms = new MemoryStream();
        void U32(int v) { Span<byte> t = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(t, v); ms.Write(t); }
        void Bytes(byte[] x) { U32(x.Length); ms.Write(x); }
        ms.Write(Encoding.ASCII.GetBytes(Magic)); U32(Version2); U32(0);
        Bytes(Encoding.UTF8.GetBytes(key)); U32(progs.Count);
        for (int i = 0; i < progs.Count; i++) { Bytes(Encoding.UTF8.GetBytes(progs[i].Name)); U32(verified[i] ? FlagVerified : 0); Bytes(blobs[2 * i]); Bytes(blobs[2 * i + 1]); }
        Span<byte> h = stackalloc byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(h, IcallManifest.ContentHash(ms.GetBuffer().AsSpan(0, (int)ms.Length))); ms.Write(h);
        return ms.ToArray();
    }
    static Func<List<OtherFile>> L(params (string name, byte[] data)[] files) => () => { var l = new List<OtherFile>(); foreach (var (n, d) in files) l.Add(new OtherFile(n, null, d)); return l; };
#endif
}
