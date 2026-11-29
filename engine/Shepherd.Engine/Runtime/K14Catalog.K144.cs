#if !SHEPHERD_NO_K14SMALL
using System.Globalization;
using System.Text;
namespace Shepherd.Engine.Runtime;

/// <summary>Device kit 14.4, track boot, row (b) (vita/notes/kit14-4-boot.md, "the catalog file trusted once checked"): kit 14.3's catalog file
/// (K14Catalog.K143.cs) is checked in full at every start -- the identity (a hash of every input string: 9.4 M chars, each hashed twice) and each of its
/// 19 sections hashed as it comes off the card: 14.3 STEP 1 (DEVICE) identity 748 ms, the sections read + checked 1,051 ms of the call's 4,848 ms.
/// Now the identity runs on the first start after an install (or after anything below changes) and leaves a STAMP (cache/k144/catbake.stamp, results
/// only); a later start whose stamp holds takes the file's identity without hashing the inputs. The sections are still hashed as they come off the card
/// (DERIVED from the same line: the identity's 748 ms window also holds the file's open and its 211 KiB head read + hashed -- both paths pay that part, the
/// [k144] line now shows it -- so the hash of 37.6 MB is ~650-700 ms, ~55 MB/s, and the sections' 3.6 MB cost ~65-70 ms of their 1,051 ms -- the rest is the
/// card -- and skipping them would trade ~0.07 s for a file changed in place going unseen: kept; =all is the test arm that skips them too).
///
/// What a stamp holds and what a later start compares (every item must be equal, else the identity runs as kit 14.3 and a new stamp is made):
/// - the file: its path, size, modification time and its head's own hash (the head carries every section's recorded hash);
/// - the inputs, without hashing them: the catalog object handed to the store is the one the jsonbake filled THIS start from catalog.json
///   bytes it read and hashed whole (JsonBake: every byte against the bake's content hash) -- the document's size and content hash; the engine's
///   build (its module id: the fill's code) and the owner-local reader's; the identity's cheap parts (the strings' lengths, the counts, the
///   locator, the modules the game's catalog code lives in -- Modules, as the full identity has it); the provider suffix (it comes from the
///   settings, not the catalog); and a short hash (XXH32 over the first and last 4,096 characters of each of the four data blocks and the first
///   and last 64 internal ids). The identity ran on exactly that file and those inputs and matched: the same code on the same verified bytes
///   makes the same strings, so this start's identity is that one (exact by construction; nothing of the store is made differently).
///
/// Switches (env file): SHEPHERD_K144_CATSTAMP=1 (default) | 0 = the identity every start, no stamp (kit 14.3) | check = the identity every start AND
/// the stamp's verdict beside it (a "[k144] catalog stamp CHECK" line) | all (TEST) = a holding stamp also skips the sections' hashes (their first and
/// last 4 KiB compared with the stamped file's instead: a change elsewhere in a section goes unseen -- the measurement arm only).
/// SHEPHERD_K144_BOOT=0 = kit 14.3 for this track's rows. SHEPHERD_K143_CATBAKE=check (14.3's field-by-field check) implies =check unless
/// SHEPHERD_K144_CATSTAMP is set to 1 / all (then the stamped load is the one compared with a Read).</summary>
public static partial class K14Catalog
{
    static readonly string StampSetting = Env("SHEPHERD_K144_CATSTAMP");
    static readonly bool K144Master = Env("SHEPHERD_K144_BOOT") is not ("0" or "off");
    /// <summary>0 = kit 14.3 (the identity every start, no stamp), 1 = the stamp takes the identity (the sections hashed as before), 2 = check (the
    /// identity + the stamp's verdict), 3 = all (TEST: the stamp also takes the sections' hashes).</summary>
    static readonly int StampMode = !K144Master || StampSetting is "0" or "off" ? 0
        : StampSetting == "check" || (Env("SHEPHERD_K143_CATBAKE") == "check" && StampSetting is not ("1" or "on" or "all")) ? 2   // (14.3's check + CATSTAMP=1/all: a stamped load compared with a Read)
        : StampSetting == "all" ? 3 : 1;
    /// <summary>A stamp refused after the sections were read (their sampled bytes): this start's second attempt runs the full check.</summary>
    static bool _stampRefused;
    const string StampTag = "k144cat1";
    static string StampPath() => Path.Combine(Program.Root, "cache", "k144", "catbake.stamp");
    /// <summary>The catalog object the store is being made for (Create sets it; the stamp asks the jsonbake whether it filled exactly this object).</summary>
    static object _k144Catalog;
    static string _stampNote;

    /// <summary>What a stamp records (one line of text, its own XXH32 at the end).</summary>
    sealed class CatStamp
    {
        public string Path, Locator, Suffix; public long Len, MTime, DocBytes; public uint HeadHash, Short, Sample; public ulong DocHash, Inputs, Modules;
        public int LBucket, LKey, LEntry, LExtra, NIds, NPrefixes, NProviders, NTypes; public string Engine, Reader;
        public string Line()
        {
            var s = string.Join("\t", StampTag, Esc(Path), Len.ToString(CultureInfo.InvariantCulture), MTime.ToString(CultureInfo.InvariantCulture), HeadHash.ToString("x8"),
                DocBytes.ToString(CultureInfo.InvariantCulture), DocHash.ToString("x16"), Inputs.ToString("x16"), Modules.ToString("x16"),
                LBucket.ToString(CultureInfo.InvariantCulture), LKey.ToString(CultureInfo.InvariantCulture), LEntry.ToString(CultureInfo.InvariantCulture),
                LExtra.ToString(CultureInfo.InvariantCulture), NIds.ToString(CultureInfo.InvariantCulture), NPrefixes.ToString(CultureInfo.InvariantCulture),
                NProviders.ToString(CultureInfo.InvariantCulture), NTypes.ToString(CultureInfo.InvariantCulture), Esc(Locator), Esc(Suffix), Short.ToString("x8"), Engine, Reader,
                Sample.ToString("x8"));
            return s + "\t" + LineHash(s).ToString("x8");
        }
        public static CatStamp Parse(string line)
        {
            if (line == null) return null;
            int cut = line.LastIndexOf('\t'); if (cut < 0) return null;
            string body = line.Substring(0, cut);
            if (!uint.TryParse(line.Substring(cut + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint lh) || lh != LineHash(body)) return null;
            var f = body.Split('\t');
            if (f.Length != 23 || f[0] != StampTag) return null;
            try
            {
                var c = CultureInfo.InvariantCulture;
                return new CatStamp
                {
                    Path = Unesc(f[1]), Len = long.Parse(f[2], c), MTime = long.Parse(f[3], c), HeadHash = uint.Parse(f[4], NumberStyles.HexNumber, c),
                    DocBytes = long.Parse(f[5], c), DocHash = ulong.Parse(f[6], NumberStyles.HexNumber, c), Inputs = ulong.Parse(f[7], NumberStyles.HexNumber, c),
                    Modules = ulong.Parse(f[8], NumberStyles.HexNumber, c), LBucket = int.Parse(f[9], c), LKey = int.Parse(f[10], c), LEntry = int.Parse(f[11], c),
                    LExtra = int.Parse(f[12], c), NIds = int.Parse(f[13], c), NPrefixes = int.Parse(f[14], c), NProviders = int.Parse(f[15], c), NTypes = int.Parse(f[16], c),
                    Locator = Unesc(f[17]), Suffix = Unesc(f[18]), Short = uint.Parse(f[19], NumberStyles.HexNumber, c), Engine = f[20], Reader = f[21],
                    Sample = uint.Parse(f[22], NumberStyles.HexNumber, c),
                };
            }
            catch (FormatException) { return null; }
            catch (OverflowException) { return null; }
        }
        static string Esc(string s) => s == null ? "\u0001" : s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n");
        static string Unesc(string s)
        {
            if (s == "\u0001") return null;
            var b = new StringBuilder(s.Length);
            for (int k = 0; k < s.Length; k++)
            {
                char ch = s[k];
                if (ch == '\\' && k + 1 < s.Length) { char n = s[++k]; b.Append(n == 't' ? '\t' : n == 'n' ? '\n' : n); }
                else b.Append(ch);
            }
            return b.ToString();
        }
        static unsafe uint LineHash(string s) { fixed (char* p = s) return Xxh32((byte*)p, s.Length * 2, 0x4b313434u); }
    }

    /// <summary>XXH32 over the first and last 4,096 characters of each data block and the first and last 64 internal ids (each string's own
    /// hash chained: order and boundaries count). Even char offsets only (4-byte aligned reads).</summary>
    static unsafe uint ShortHash(string bucketS, string keyS, string entryS, string extraS, string[] ids)
    {
        uint h = 0x53484f52u;
        foreach (var s in new[] { bucketS, keyS, entryS, extraS })
        {
            if (s == null) { h = Rotl(h, 7) * P4 + 0x6e756c6cu; continue; }
            int n = Math.Min(4096, s.Length), tail = (s.Length - n) & ~1;
            fixed (char* p = s) { h = Xxh32((byte*)p, n * 2, h); h = Xxh32((byte*)(p + tail), (s.Length - tail) * 2, h); }
            h = Rotl(h + (uint)s.Length * P2, 13) * P1;
        }
        if (ids != null)
            for (int k = 0; k < ids.Length; k++)
            {
                if (k == 64 && ids.Length > 128) k = ids.Length - 64;
                var s = ids[k];
                if (s == null) { h = Rotl(h, 7) * P4 + 0x6e756c6cu; continue; }
                fixed (char* p = s) h = Xxh32((byte*)p, s.Length * 2, h);
            }
        return h;
    }

    /// <summary>The stamp this start would write for a full check that passed, or null when the inputs have no cheap proof this start (the
    /// jsonbake did not fill this catalog object from a whole, hashed catalog.json) -- then no stamp is made or taken.</summary>
    static CatStamp StampNow(string path, Microsoft.Win32.SafeHandles.SafeFileHandle fh, long fileLen, uint headHash, BakeId fid, ICatalogReader reader, string bucketS, string keyS, string entryS, string extraS,
                             string[] ids, int typeCount, string locatorId, string providerSuffix, out string why)
    {
        why = null;
        if (!JsonBake.ServedFrom(_k144Catalog, out long docBytes, out ulong docHash)) { why = "the catalog was not filled from the whole, hashed catalog.json this start (jsonbake)"; return null; }
        long mtime;
        try { mtime = File.GetLastWriteTimeUtc(fh).Ticks; }   // (fix round: from the handle LoadOnce already holds -- no second look-up of the path on the card)
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { why = "the file's time cannot be read"; return null; }
        return new CatStamp
        {
            Path = path, Len = fileLen, MTime = mtime, HeadHash = headHash, DocBytes = docBytes, DocHash = docHash, Inputs = fid.Inputs,
            Modules = CatalogModules(),   // (fix round: THIS start's catalog modules from the live delegates, as the identity computes them -- it was the file's value, so a
                                          //  card catalog DLL of another build under the same file, stamp and catalog.json went unseen; negative control gb2-ng-modules)
            LBucket = bucketS?.Length ?? -1, LKey = keyS?.Length ?? -1, LEntry = entryS?.Length ?? -1, LExtra = extraS?.Length ?? -1, NIds = ids?.Length ?? -1,
            NPrefixes = fid.NPrefixes, NProviders = fid.NProviders, NTypes = typeCount, Locator = locatorId ?? "", Suffix = providerSuffix,
            Short = ShortHash(bucketS, keyS, entryS, extraS, ids), Engine = typeof(K14Catalog).Module.ModuleVersionId.ToString("N"),
            Reader = reader.GetType().Assembly.ManifestModule.ModuleVersionId.ToString("N"),
        };
    }

    /// <summary>Does the card's stamp hold for <paramref name="now"/> (this start's values) and the file's head (<paramref name="fid"/>)? null = yes (the stamp out:
    /// its sampled section bytes are compared after the reads, <see cref="SampleAt"/>).</summary>
    static string StampHolds(CatStamp now, BakeId fid, string[] prefixes, string[] providers, out CatStamp s)
    {
        s = null;
        if (now == null) return "no stamp this start";
        if (_stampRefused) return "refused earlier this start: the sections' sampled bytes differed";
        try { s = CatStamp.Parse(File.ReadAllText(StampPath()).TrimEnd('\n', '\r')); }   // (fix round: one open, no File.Exists before it -- a card operation less)
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return "no stamp yet (the first start with this file)"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "the stamp cannot be read"; }
        if (s == null) return "the stamp is damaged";
        if (s.Path != now.Path || s.Len != now.Len || s.MTime != now.MTime || s.HeadHash != now.HeadHash) return "the file is not the one stamped (path / size / time / head)";
        if (s.DocBytes != now.DocBytes || s.DocHash != now.DocHash) return "catalog.json is not the one stamped";
        if (s.Engine != now.Engine || s.Reader != now.Reader) return "another engine or reader build";
        if (s.Inputs != fid.Inputs || s.Modules != fid.Modules) return "the file's identity is not the one stamped";
        if (now.Modules != s.Modules) return "the game's catalog code is another build than the stamped start's (its modules' ids)";
        // the cheap parts of this start's identity against the stamp's (and so against the file's head: the full check proved them equal)
        if (s.LBucket != now.LBucket || s.LKey != now.LKey || s.LEntry != now.LEntry || s.LExtra != now.LExtra || s.NIds != now.NIds || s.NTypes != now.NTypes
            || s.NPrefixes != (prefixes?.Length ?? -1) || s.NProviders != (providers?.Length ?? -1)) return "the catalog's sizes differ from the stamped ones";
        if (s.Locator != now.Locator || !string.Equals(s.Suffix, now.Suffix, StringComparison.Ordinal)) return "another locator / provider suffix";
        if (s.Short != now.Short) return "the strings' short hash differs";
        if (fid.LBucket != now.LBucket || fid.LKey != now.LKey || fid.LEntry != now.LEntry || fid.LExtra != now.LExtra || fid.NIds != now.NIds || fid.NTypes != now.NTypes)
            return "the file's head disagrees with this catalog's sizes";
        return null;
    }

    /// <summary>The sections' sampled bytes as they came off the card: the first and the last 4 KiB of each section (XXH32 chained over the sections in
    /// order) -- in a stamped start the one content check of the file besides its head (a file changed under the same path, size, time and head).</summary>
    static uint SampleAt(byte[] buf, int n, bool first, bool last, uint sample)
    {
        if (first) sample = HashBytes(buf, Math.Min(n, 4096), sample);
        if (last) { int off = Math.Max(0, n - 4096) & ~3; sample = HashFrom(buf, off, n - off, sample); }
        return sample;
    }
    static unsafe uint HashFrom(byte[] b, int off, int n, uint seed) { if (n == 0) return Xxh32(null, 0, seed); fixed (byte* p = b) return Xxh32(p + off, n, seed); }

    static void StampWrite(CatStamp now)
    {
        try
        {
            var err = Render.GxpCache.WriteAtomic(StampPath(), Encoding.UTF8.GetBytes(now.Line() + "\n"));
            if (err != null) Log.Warn("[k144] catalog stamp: not written (" + err + "): the next start checks the file in full again");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("[k144] catalog stamp: not written (" + e.GetType().Name + ")"); }
    }
}
#endif
