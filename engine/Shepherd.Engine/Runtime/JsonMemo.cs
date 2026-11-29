using System.Reflection;
namespace Shepherd.Engine.Runtime;

/// <summary>Device kit 14.3, track boot (vita/notes/kit14-3-boot.md): JsonUtility.FromJson's answers for a known run of documents, made by the pack builder.
/// A boot step that reads thousands of small JSON objects (a catalog's per-entry data) spends most of its time in the document parser, which the device
/// runs interpreted. The pack builder's run records, for every FromJson (json, type) call of that step in order: the type, the document's length and
/// hash, and what the fill did -- which serialized fields the document set, in the fill's order, each with its final value. Replayed on the device, call
/// N of the same step makes its object the way FromJson does (the same constructor rule, FieldInfo.SetValue per recorded field in the same order with an
/// equal value of the field's own type, OnAfterDeserialize) without parsing. Only documents whose fields are strings, bools, enums and numbers are
/// recorded that way; any other (a nested object, an array, a field that threw) is marked and parsed as before. A call that is not the recorded one
/// (another type, length or hash) ends the replay: that call and every later one is parsed as before. The caller (K14Catalog.K143) arms it only while
/// its own inputs are proven the recording's.</summary>
public static class JsonMemo
{
    const int Rev = 1;
    [ThreadStatic] static Seq t_seq;
    [ThreadStatic] static Recorder t_rec;
    /// <summary>One test for FromJson: armed on this thread (a replay or a recording)?</summary>
    public static bool Active => t_seq != null || t_rec != null;

    static uint Hash(string s) { uint x = 2166136261; for (int k = 0; k < s.Length; k++) x = (x ^ s[k]) * 16777619; return x; }
    static string TypeLine(Type t) => t.FullName + ", " + t.Assembly.GetName().Name;
    static string FieldLine(FieldInfo f) => f.Name + ":" + f.FieldType.FullName;

    // ---------------------------------------------------------------- replay
    sealed class Seq
    {
        public byte[] D; public int Pos, Count, Next, Used, Live; public string Broken;
        public string[] TypeLines; public string[][] Schema; public FieldInfo[][] Fields; public bool[] Checked; public Type[] TypeObj;
        public int I32() { int v = D[Pos] | (D[Pos + 1] << 8) | (D[Pos + 2] << 16) | (D[Pos + 3] << 24); Pos += 4; return v; }
        public long I64() { uint lo = (uint)I32(), hi = (uint)I32(); return (long)(((ulong)hi << 32) | lo); }
        public string Str() { int n = I32(); var c = new char[n]; for (int k = 0; k < n; k++) c[k] = (char)(D[Pos + 2 * k] | (D[Pos + 2 * k + 1] << 8)); Pos += 2 * n; return new string(c); }
    }

    /// <summary>Arms a recorded run on this thread. A blob that is not one (another revision, a length that does not close) arms nothing: its reason.</summary>
    public static string Arm(byte[] blob)
    {
        t_seq = null;
        if (blob == null || blob.Length < 12) return "no recorded documents";
        var s = new Seq { D = blob };
        if (s.I32() != Rev) return "the recorded documents are of another revision";
        int nt = s.I32(); if (nt < 0 || nt > 4096) return "the recorded documents' head is malformed";
        s.TypeLines = new string[nt]; s.Schema = new string[nt][]; s.Fields = new FieldInfo[nt][]; s.Checked = new bool[nt]; s.TypeObj = new Type[nt];
        try
        {
            for (int i = 0; i < nt; i++)
            {
                s.TypeLines[i] = s.Str(); int nf = s.I32(); if (nf < 0 || nf > 255) return "the recorded documents' head is malformed";
                s.Schema[i] = new string[nf]; for (int k = 0; k < nf; k++) s.Schema[i][k] = s.Str();
            }
            s.Count = s.I32();
            // every record's length walked once: nothing is read past the blob later
            int p = s.Pos;
            for (int i = 0; i < s.Count; i++)
            {
                if (p + 16 > blob.Length) return "the recorded documents are cut short";
                int body = blob[p + 12] | (blob[p + 13] << 8) | (blob[p + 14] << 16) | (blob[p + 15] << 24);
                if (body < 0 || p + 16L + body > blob.Length) return "the recorded documents are cut short";
                p += 16 + body;
            }
            if (p != blob.Length || s.Count < 0) return "the recorded documents' length is not their count's";
        }
        catch (Exception e) when (e is IndexOutOfRangeException or OverflowException or ArgumentException) { return "the recorded documents' head is malformed"; }
        t_seq = s;
        return null;
    }

    /// <summary>Ends the replay on this thread: how many calls were filled from the recording, parsed as before (marked so by the recorder), and recorded in all; the reason it ended early, or null.</summary>
    public static string Disarm(out int used, out int live, out int total)
    {
        var s = t_seq; t_seq = null;
        used = s?.Used ?? 0; live = s?.Live ?? 0; total = s?.Count ?? 0;
        return s?.Broken;
    }

    /// <summary>FromJson (json, null, type)'s first step while armed: the object made from the recording, or false (parse as before).</summary>
    internal static bool TryFill(string json, Type type, Func<Type, object> make, out object result)
    {
        result = null;
        var s = t_seq; if (s == null || s.Broken != null) return false;
        if (s.Next >= s.Count) { s.Broken = "more documents here than recorded (document " + s.Next + ")"; return false; }
        int n = s.Next++, p = s.Pos;
        int ti = s.D[p] | (s.D[p + 1] << 8); int flags = s.D[p + 2], nsets = s.D[p + 3];
        s.Pos = p + 4; int len = s.I32(); uint hash = (uint)s.I32(); int body = s.I32(); int end = s.Pos + body;
        // (the type: its line compared once, then the Type object itself -- a Type has one object)
        if (ti >= s.TypeLines.Length || len != json.Length || hash != Hash(json) || !(ReferenceEquals(s.TypeObj[ti], type) || s.TypeLines[ti] == TypeLine(type))) { s.Broken = "document " + n + " is not the recorded one"; return false; }
        s.TypeObj[ti] = type;
        if ((flags & 1) != 0) { s.Live++; s.Pos = end; return false; }
        if (!s.Checked[ti])
        {   // the type's serialized fields here against the recording's (names, order, field types): any difference = this run is parsed as before
            var fs = SerRules.Fields(type); var want = s.Schema[ti];
            bool same = fs.Length == want.Length; for (int k = 0; same && k < fs.Length; k++) same = FieldLine(fs[k]) == want[k];
            if (!same) { s.Broken = "the serialized fields of " + type.Name + " are not the recorded ones"; return false; }
            s.Fields[ti] = fs; s.Checked[ti] = true;
        }
        var fields = s.Fields[ti];
        // every value decoded before the object is made: a damaged record makes nothing
        var fi = new int[nsets]; var vals = new object[nsets];
        try
        {
            for (int k = 0; k < nsets; k++)
            {
                int f = s.D[s.Pos], kind = s.D[s.Pos + 1]; s.Pos += 2;
                if (f >= fields.Length) { s.Broken = "document " + n + " names a field out of range"; return false; }
                fi[k] = f; Type ft = fields[f].FieldType;
                switch (kind)
                {
                    case 0: vals[k] = null; break;
                    case 1: vals[k] = s.Str(); break;   // (a new string per object, as the parser's)
                    case 2: vals[k] = s.D[s.Pos++] != 0; break;
                    case 3: vals[k] = Enum.ToObject(ft, s.I64()); break;
                    case 4:
                    {
                        var tc = (TypeCode)s.D[s.Pos++]; long v = s.I64();
                        if (tc != Type.GetTypeCode(ft)) { s.Broken = "document " + n + " holds a number of another type"; return false; }
                        vals[k] = tc switch
                        {
                            TypeCode.SByte => (sbyte)v, TypeCode.Byte => (byte)v, TypeCode.Int16 => (short)v, TypeCode.UInt16 => (ushort)v, TypeCode.Int32 => (int)v, TypeCode.UInt32 => (uint)v,
                            TypeCode.Int64 => v, TypeCode.UInt64 => (ulong)v, TypeCode.Char => (char)v, TypeCode.Single => BitConverter.Int32BitsToSingle((int)v), TypeCode.Double => BitConverter.Int64BitsToDouble(v),
                            _ => (object)null,
                        };
                        if (vals[k] == null) { s.Broken = "document " + n + " holds a number of an unknown type"; return false; }
                        break;
                    }
                    default: s.Broken = "document " + n + " holds a value of an unknown kind"; return false;
                }
            }
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException) { s.Broken = "document " + n + " is damaged"; return false; }
        if (s.Pos != end) { s.Broken = "document " + n + "'s record does not close"; return false; }
        if (typeof(UnityEngine.Object).IsAssignableFrom(type)) { s.Broken = "document " + n + " is of an engine object type"; return false; }
        object target = make(type);
        for (int k = 0; k < nsets; k++)
        {
            var f = fields[fi[k]];
            try { f.SetValue(target, vals[k]); } catch (Exception ex) { Log.Warn($"JsonUtility {type.Name}.{f.Name}: {ex.Message}"); }
        }
        if (target is UnityEngine.ISerializationCallbackReceiver r) r.OnAfterDeserialize();
        s.Used++; result = target;
        return true;
    }

    // ---------------------------------------------------------------- recording (the pack builder's run)
    sealed class Call { public int Type, Len; public uint Hash; public bool Live, Open = true; public int Sets; public List<byte> Body = new(); }
    sealed class Recorder
    {
        public List<string> TypeLines = new(); public List<string[]> Schema = new(); public Dictionary<Type, int> TypeIx = new();
        public List<Call> Calls = new(); public List<Call> Stack = new();
    }
    static void P32(List<byte> d, int v)
    {
        uint u = (uint)v;
        for (int k = 0; k < 4; k++, u >>= 8) d.Add((byte)u);
    }
    static void P64(List<byte> d, long v) { P32(d, (int)v); P32(d, (int)(v >> 32)); }
    static void PStr(List<byte> d, string s) { P32(d, s.Length); foreach (char c in s) { d.Add((byte)c); d.Add((byte)(c >> 8)); } }

    public static void RecordBegin() { t_rec = new Recorder(); }
    /// <summary>The recorded run (null when nothing was recorded), its call count and how many of them are marked "parse as before".</summary>
    public static byte[] RecordEnd(out int calls, out int live)
    {
        var r = t_rec; t_rec = null; calls = r?.Calls.Count ?? 0; live = 0;
        if (r == null) return null;
        var d = new List<byte>();
        P32(d, Rev); P32(d, r.TypeLines.Count);
        for (int i = 0; i < r.TypeLines.Count; i++) { PStr(d, r.TypeLines[i]); P32(d, r.Schema[i].Length); foreach (var f in r.Schema[i]) PStr(d, f); }
        P32(d, r.Calls.Count);
        foreach (var c in r.Calls)
        {
            bool lv = c.Live || c.Open || c.Sets > 255; if (lv) live++;
            d.Add((byte)c.Type); d.Add((byte)(c.Type >> 8)); d.Add((byte)(lv ? 1 : 0)); d.Add((byte)(lv ? 0 : c.Sets));
            P32(d, c.Len); P32(d, (int)c.Hash); P32(d, lv ? 0 : c.Body.Count);
            if (!lv) d.AddRange(c.Body);
        }
        return d.ToArray();
    }

    /// <summary>FromJson (json, null, type) begins while recording (in the calls' order; a call inside another marks the outer one "parse as before").</summary>
    internal static void CallBegin(string json, Type type)
    {
        var r = t_rec; if (r == null) return;
        if (!r.TypeIx.TryGetValue(type, out int ti))
        {
            ti = r.TypeLines.Count; r.TypeIx[type] = ti; r.TypeLines.Add(TypeLine(type));
            var fs = SerRules.Fields(type); var sc = new string[fs.Length]; for (int k = 0; k < fs.Length; k++) sc[k] = FieldLine(fs[k]);
            r.Schema.Add(sc);
        }
        foreach (var o in r.Stack) o.Live = true;
        var c = new Call { Type = ti, Len = json.Length, Hash = Hash(json) };
        if (ti > ushort.MaxValue || SerRules.Fields(type).Length > 255) c.Live = true;
        r.Calls.Add(c); r.Stack.Add(c);
    }
    /// <summary>The root fill set a field (its index in the type's serialized fields, the value handed to SetValue).</summary>
    internal static void Set(int fieldIndex, FieldInfo f, object value)
    {
        var r = t_rec; if (r == null || r.Stack.Count == 0) return;
        var c = r.Stack[r.Stack.Count - 1]; if (c.Live) return;
        Type ft = f.FieldType; var b = c.Body;
        if (value == null) { if (ft.IsValueType) { c.Live = true; return; } b.Add((byte)fieldIndex); b.Add(0); }
        else if (ft == typeof(string) && value is string s) { b.Add((byte)fieldIndex); b.Add(1); PStr(b, s); }
        else if (ft == typeof(bool) && value is bool bo) { b.Add((byte)fieldIndex); b.Add(2); b.Add((byte)(bo ? 1 : 0)); }
        else if (ft.IsEnum && value.GetType() == ft) { b.Add((byte)fieldIndex); b.Add(3); P64(b, Enum.GetUnderlyingType(ft) == typeof(ulong) ? unchecked((long)Convert.ToUInt64(value)) : Convert.ToInt64(value)); }
        else if (ft.IsPrimitive && value.GetType() == ft)
        {
            long v;
            switch (value)
            {
                case sbyte x: v = x; break; case byte x: v = x; break; case short x: v = x; break; case ushort x: v = x; break; case int x: v = x; break; case uint x: v = x; break;
                case long x: v = x; break; case ulong x: v = unchecked((long)x); break; case char x: v = x; break;
                case float x: v = BitConverter.SingleToInt32Bits(x); break; case double x: v = BitConverter.DoubleToInt64Bits(x); break;
                default: c.Live = true; return;   // (IntPtr / UIntPtr)
            }
            b.Add((byte)fieldIndex); b.Add(4); b.Add((byte)Type.GetTypeCode(ft)); P64(b, v);
        }
        else { c.Live = true; return; }
        c.Sets++;
    }
    /// <summary>A field of the open call could not be set as the fill does it (an exception): the call is parsed as before on the device.</summary>
    internal static void Fail() { var r = t_rec; if (r != null && r.Stack.Count > 0) r.Stack[r.Stack.Count - 1].Live = true; }
    internal static void CallEnd(bool ok)
    {
        var r = t_rec; if (r == null || r.Stack.Count == 0) return;
        var c = r.Stack[r.Stack.Count - 1]; r.Stack.RemoveAt(r.Stack.Count - 1);
        c.Open = false; if (!ok) c.Live = true;
    }
}
