// Kit 15 studies: `k15spec instr <managed dir> <assembly file name> <out dir> [--entries <file>]` -- an instrumented COPY of one of the game's
// assemblies (owner-local output: never in git, never on a Vita). Every method (but constructors) is wrapped in Rec.Enter / Rec.Exit (try / finally),
// every access to a class field, a static field or an array element and every call out of the assembly gets a recorder hook in front of it (Rec.cs).
// --entries <file> = the `time` variant: ONLY the methods whose numbers the file lists are wrapped, nothing else is touched (the unit's own time).
// No method, type or field is added, so the assembly's own tokens stay; the hooks only read (dup + a call), the game's values are untouched.
// NOT wrapped (verify round, finding 4): an Update / LateUpdate / FixedUpdate whose body is empty by the engine's own rule (Runtime/K8Speed.cs
// IsEmptyBody: an instance method, void, no parameters, not generic, no exception clauses, IL only nop's and a ret) -- the engine drops those
// from its message tables and never calls them; wrapped, they were no longer empty and the instrumented runs made ~4-5 calls a frame the
// game never makes ('empty messages skipped: 0' in their engine.log). Left as they are, the engine skips them in every variant.
using Mono.Cecil; using Mono.Cecil.Cil; using Mono.Cecil.Rocks;

public static class Instr
{
    static ModuleDefinition mod; static MethodReference mEnter, mExit, mR, mW, mWU, mRS, mWS, mRA, mWA, mXR, mXW, mTR, mSR, mSW, mLV, mGR, mGW, mLR, mLW, mAct, mAlloc, mCG;
    static readonly Dictionary<string, int> FieldIds = new(), LibTypeIds = new(); static readonly List<string> FieldNames = new() { "-" }, LibTypes = new() { "-" }, MethodNames = new();
    static readonly Dictionary<string, long> Stats = new();
    static void St(string k, long n = 1) { Stats.TryGetValue(k, out var v); Stats[k] = v + n; }
    static readonly Dictionary<string, long> ExtCalls = new();

    public static int Run(string[] a)
    {
        string managed = a[0], file = a[1], outDir = a[2]; HashSet<int> entries = null;
        for (int i = 3; i < a.Length; i++) if (a[i] == "--entries") entries = File.ReadLines(a[++i]).Where(l => l.Length > 0 && l[0] != '#').Select(l => int.Parse(l.Split('\t')[0])).ToHashSet();
        Directory.CreateDirectory(outDir);
        var resolver = new DefaultAssemblyResolver(); resolver.AddSearchDirectory(managed);
        var asm = AssemblyDefinition.ReadAssembly(Path.Combine(managed, file), new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate, ReadSymbols = false });
        mod = asm.MainModule; var ts = mod.TypeSystem;
        var recAsm = new AssemblyNameReference("K15Spec", new Version(1, 0, 0, 0)); mod.AssemblyReferences.Add(recAsm);
        var recT = new TypeReference("K15Spec", "Rec", mod, recAsm);
        MethodReference M(string n, params TypeReference[] ps) { var m = new MethodReference(n, ts.Void, recT) { HasThis = false }; foreach (var p in ps) m.Parameters.Add(new ParameterDefinition(p)); return m; }
        mEnter = M("Enter", ts.Int32, ts.Object); mExit = M("Exit"); mR = M("R", ts.Object, ts.Int32); mW = M("W", ts.Object, ts.Int32); mWU = M("WU", ts.Int32); mRS = M("RS", ts.Int32); mWS = M("WS", ts.Int32);
        mRA = M("RA", ts.Object); mWA = M("WA", ts.Object); mXR = M("XR", ts.Object); mXW = M("XW", ts.Object); mTR = M("TR", ts.Object); mSR = M("SR", ts.Object); mSW = M("SW", ts.Object); mLV = M("LV", ts.Object);
        mGR = M("GR", ts.Int32); mGW = M("GW", ts.Int32); mLR = M("LR", ts.Int32); mLW = M("LW", ts.Int32); mAct = M("Act", ts.Int32); mAlloc = M("Alloc"); mCG = M("CG", ts.Object, ts.Object);

        // method numbers: every method with a body, in metadata order (the same numbers in the rw and the time variant)
        var methods = new List<MethodDefinition>();
        foreach (var t in mod.GetTypes()) foreach (var m in t.Methods) if (m.HasBody) { methods.Add(m); MethodNames.Add(m.DeclaringType.FullName + "::" + m.Name + "\t" + Kind(m) + "\t" + OwnerType(m)); }
        for (int id = 0; id < methods.Count; id++)
        {
            var m = methods[id];
            try
            {
                if (entries == null) Accesses(m);
                bool skip = EngineSkips(m); if (skip) St("methods not wrapped: an empty Update / LateUpdate / FixedUpdate the engine never calls");
                bool wrap = !m.IsConstructor && !skip && (entries == null || entries.Contains(id));
                if (wrap) { Wrap(m, id); St("methods wrapped"); }
            }
            catch (Exception e) { Console.Error.WriteLine($"FAILED {m.FullName}: {e.Message}"); St("methods FAILED"); throw; }
        }
        asm.Write(Path.Combine(outDir, file));
        File.WriteAllLines(Path.Combine(outDir, "methods.tsv"), MethodNames.Select((n, i) => i + "\t" + n));
        File.WriteAllLines(Path.Combine(outDir, "fields.tsv"), FieldNames.Select((n, i) => i + "\t" + n));
        File.WriteAllLines(Path.Combine(outDir, "libtypes.tsv"), LibTypes.Select((n, i) => i + "\t" + n));
        File.WriteAllLines(Path.Combine(outDir, "extcalls.tsv"), ExtCalls.OrderByDescending(k => k.Value).Select(k => k.Value + "\t" + k.Key));
        File.WriteAllLines(Path.Combine(outDir, "instr-stats.txt"), Stats.OrderBy(k => k.Key).Select(k => k.Key + "\t" + k.Value));
        foreach (var k in Stats.OrderBy(k => k.Key)) Console.WriteLine($"{k.Value,10}  {k.Key}");
        return 0;
    }

    // ---- what kind of engine callback a method can be (by Unity's message names; the replay's phases) ----
    static readonly HashSet<string> Life = new() { "Awake", "Start", "OnEnable", "OnDisable", "OnDestroy" };
    public static string Kind(MethodDefinition m)
    {
        var n = m.Name; var dt = m.DeclaringType;
        if (n == "MoveNext" && dt.Interfaces.Any(i => i.InterfaceType.FullName == "System.Collections.IEnumerator")) return "coroutine";
        if (n == "MoveNext" && dt.Interfaces.Any(i => i.InterfaceType.FullName == "System.Runtime.CompilerServices.IAsyncStateMachine")) return "async";
        if (n is "Update" or "LateUpdate" or "FixedUpdate" && !m.IsStatic && m.Parameters.Count == 0) return n;
        if (Life.Contains(n) && m.Parameters.Count == 0) return "lifecycle";
        if (n.StartsWith("OnTrigger", StringComparison.Ordinal) || n.StartsWith("OnCollision", StringComparison.Ordinal)) return "physics";
        if (n.StartsWith("<", StringComparison.Ordinal) && n.Contains(">b__")) return "lambda";
        return "other";
    }
    /// <summary>The script type a unit belongs to: a coroutine's / lambda's nested class reports its outer class.</summary>
    public static string OwnerType(MethodDefinition m)
    {
        var t = m.DeclaringType; while (t.DeclaringType != null && t.Name.StartsWith("<", StringComparison.Ordinal)) t = t.DeclaringType;
        return t.FullName;
    }

    /// <summary>The engine's empty-message rule (Runtime/K8Speed.cs DropEmpty / IsEmptyBody), on the method as the game ships it.</summary>
    static bool EngineSkips(MethodDefinition m)
    {
        if (m.Name is not ("Update" or "LateUpdate" or "FixedUpdate") || m.IsStatic || m.IsAbstract || !m.HasBody || m.HasGenericParameters || m.Parameters.Count != 0) return false;
        if (m.ReturnType.FullName != "System.Void" || m.IsInternalCall || m.IsPInvokeImpl || m.IsRuntime || m.IsUnmanaged) return false;
        var b = m.Body; if (b.HasExceptionHandlers || b.Instructions.Count == 0) return false;
        var ins = b.Instructions; if (ins[ins.Count - 1].OpCode.Code != Code.Ret) return false;
        for (int i = 0; i < ins.Count - 1; i++) if (ins[i].OpCode.Code != Code.Nop) return false;
        return true;
    }
    /// <summary>The type derives from UnityEngine.Object (an engine object: it gets an instance id when made).</summary>
    public static bool EngineObject(TypeDefinition t)
    {
        for (int i = 0; i < 32 && t != null; i++) { if (t.FullName == "UnityEngine.Object") return true; var b = t.BaseType; if (b == null) return false; try { t = b.Resolve(); } catch { return false; } }
        return false;
    }

    // ---- Enter / Exit ----
    static void Wrap(MethodDefinition m, int id)
    {
        var body = m.Body; body.SimplifyMacros(); var il = body.GetILProcessor(); var ins = body.Instructions;
        if (ins.Count == 0) return;
        var first = ins[0]; bool isVoid = m.ReturnType.FullName == "System.Void";
        VariableDefinition rv = null; if (!isVoid) { rv = new VariableDefinition(m.ReturnType); body.Variables.Add(rv); }
        var fin = il.Create(OpCodes.Call, mExit); var endf = il.Create(OpCodes.Endfinally);
        var after = isVoid ? il.Create(OpCodes.Ret) : il.Create(OpCodes.Ldloc, rv);
        foreach (var i in ins.ToArray())
            if (i.OpCode == OpCodes.Ret)
            {
                if (isVoid) { i.OpCode = OpCodes.Leave; i.Operand = after; }
                else { i.OpCode = OpCodes.Stloc; i.Operand = rv; il.InsertAfter(i, il.Create(OpCodes.Leave, after)); }
            }
        il.Append(fin); il.Append(endf); il.Append(after); if (!isVoid) il.Append(il.Create(OpCodes.Ret));
        bool self = !m.IsStatic && !m.DeclaringType.IsValueType;
        il.InsertBefore(first, il.Create(OpCodes.Ldc_I4, id)); il.InsertBefore(first, self ? il.Create(OpCodes.Ldarg, body.ThisParameter) : il.Create(OpCodes.Ldnull)); il.InsertBefore(first, il.Create(OpCodes.Call, mEnter));
        body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally) { TryStart = first, TryEnd = fin, HandlerStart = fin, HandlerEnd = after });
        body.OptimizeMacros();
    }

    // ---- accesses ----
    sealed class Ctx { public MethodDefinition M; public ILProcessor Il; public Dictionary<string, VariableDefinition> Temps = new(); }
    static VariableDefinition Temp(Ctx c, TypeReference t, int slot)
    {
        var k = slot + ":" + t.FullName;
        if (!c.Temps.TryGetValue(k, out var v)) { v = new VariableDefinition(t); c.M.Body.Variables.Add(v); c.Temps[k] = v; }
        return v;
    }
    /// <summary>Puts `seq` in front of instruction x so that every branch to x reaches the hook first: x becomes seq[0] in place, the old x follows.</summary>
    static Instruction Front(Ctx c, Instruction x, List<Instruction> seq)
    {
        var old = Instruction.Create(OpCodes.Nop); old.OpCode = x.OpCode; old.Operand = x.Operand;
        x.OpCode = seq[0].OpCode; x.Operand = seq[0].Operand;
        var at = x; for (int i = 1; i < seq.Count; i++) { c.Il.InsertAfter(at, seq[i]); at = seq[i]; }
        c.Il.InsertAfter(at, old); return old;
    }
    static int FieldId(FieldReference f)
    {
        var k = f.DeclaringType.GetElementType().FullName + "::" + f.Name;
        if (!FieldIds.TryGetValue(k, out var id)) { id = FieldNames.Count; FieldIds[k] = id; FieldNames.Add(k); }
        return id;
    }
    static int LibType(string t) { if (!LibTypeIds.TryGetValue(t, out var id)) { id = LibTypes.Count; LibTypeIds[t] = id; LibTypes.Add(t); } return id; }
    static TypeReference Subst(TypeReference t, GenericInstanceType git, GenericInstanceMethod gim)
    {
        switch (t)
        {
            case GenericParameter gp:
                if (gp.Type == GenericParameterType.Type) return git != null && gp.Position < git.GenericArguments.Count ? git.GenericArguments[gp.Position] : null;
                return gim != null && gp.Position < gim.GenericArguments.Count ? gim.GenericArguments[gp.Position] : null;
            case ArrayType at: { var e = Subst(at.ElementType, git, gim); if (e == null) return null; var r = new ArrayType(e); if (!at.IsVector) { r.Dimensions.Clear(); foreach (var d in at.Dimensions) r.Dimensions.Add(d); } return r; }
            case ByReferenceType br: { var e = Subst(br.ElementType, git, gim); return e == null ? null : new ByReferenceType(e); }
            case PointerType pt: { var e = Subst(pt.ElementType, git, gim); return e == null ? null : new PointerType(e); }
            case GenericInstanceType g: { var r = new GenericInstanceType(g.ElementType); foreach (var x in g.GenericArguments) { var e = Subst(x, git, gim); if (e == null) return null; r.GenericArguments.Add(e); } return r; }
            case RequiredModifierType rm: { var e = Subst(rm.ElementType, git, gim); return e == null ? null : new RequiredModifierType(rm.ModifierType, e); }
            case OptionalModifierType om: { var e = Subst(om.ElementType, git, gim); return e == null ? null : new OptionalModifierType(om.ModifierType, e); }
            case FunctionPointerType: case SentinelType: case PinnedType: return null;
            default: return t;
        }
    }
    static readonly Dictionary<TypeReference, bool?> VtCache = new();
    static bool? IsValueType(TypeReference t)
    {
        if (t is GenericParameter) return null; if (t is ArrayType) return false; if (t is GenericInstanceType g) t = g.ElementType;
        try { var d = t.Resolve(); return d == null ? (bool?)null : d.IsValueType; } catch { return null; }
    }
    /// <summary>What happens to the address an ldflda / ldelema leaves: true = it may be written.</summary>
    static bool AddrWritten(Instruction x)
    {
        var n = x.Next; while (n != null && (n.OpCode == OpCodes.Ldflda || n.OpCode == OpCodes.Nop)) n = n.Next;
        if (n == null) return true;
        var c = n.OpCode.Code;
        if (c == Code.Ldfld || c == Code.Ldobj || (c >= Code.Ldind_I1 && c <= Code.Ldind_Ref)) return false;
        if ((c == Code.Call || c == Code.Callvirt) && n.Operand is MethodReference mr && mr.HasThis && mr.Parameters.Count == 0 && Model.ReadLike(mr.Name)) return false;
        if (c == Code.Constrained) return !(n.Next?.Operand is MethodReference m2 && Model.ReadLike(m2.Name));
        return true;
    }
    static void Accesses(MethodDefinition m)
    {
        var body = m.Body; body.SimplifyMacros(); var c = new Ctx { M = m, Il = body.GetILProcessor() };
        foreach (var x in body.Instructions.ToArray())
        {
            var code = x.OpCode.Code;
            switch (code)
            {
                case Code.Ldfld: case Code.Ldflda: case Code.Stfld:
                {
                    var f = (FieldReference)x.Operand; var vt = IsValueType(f.DeclaringType);
                    if (vt != false) { St(vt == null ? "field access skipped: declaring type unresolved" : "field access skipped: a struct's field"); break; }
                    var at = Prefixed(x); int id = FieldId(f);
                    if (code == Code.Stfld)
                    {
                        var ft = Subst(f.FieldType, f.DeclaringType as GenericInstanceType, null);
                        if (ft == null) { Front(c, at, new() { I(OpCodes.Ldc_I4, id), I(OpCodes.Call, mWU) }); St("field write: object not captured"); break; }
                        var tv = Temp(c, ft, 0);
                        Front(c, at, new() { I(OpCodes.Stloc, tv), I(OpCodes.Dup), I(OpCodes.Ldc_I4, id), I(OpCodes.Call, mW), I(OpCodes.Ldloc, tv) }); St("field write hooks");
                    }
                    else
                    {
                        bool w = code == Code.Ldflda && AddrWritten(x);
                        if (!w) { try { var fd = f.Resolve(); if (fd != null && fd.IsInitOnly) { St("field read skipped: readonly field"); break; } } catch { } }
                        var seq = new List<Instruction> { I(OpCodes.Dup), I(OpCodes.Ldc_I4, id), I(OpCodes.Call, mR) };
                        if (w) { seq.Add(I(OpCodes.Dup)); seq.Add(I(OpCodes.Ldc_I4, id)); seq.Add(I(OpCodes.Call, mW)); }
                        Front(c, at, seq); St(w ? "field address hooks (read + write)" : "field read hooks");
                    }
                    break;
                }
                case Code.Ldsfld: case Code.Ldsflda: case Code.Stsfld:
                {
                    var f = (FieldReference)x.Operand; var at = Prefixed(x); int id = FieldId(f);
                    bool w = code == Code.Stsfld || (code == Code.Ldsflda && AddrWritten(x));
                    if (!w) { try { var fd = f.Resolve(); if (fd != null && (fd.IsInitOnly || fd.IsLiteral)) { St("static read skipped: readonly field"); break; } } catch { } }
                    var seq = new List<Instruction>(); if (code != Code.Stsfld) { seq.Add(I(OpCodes.Ldc_I4, id)); seq.Add(I(OpCodes.Call, mRS)); }
                    if (w) { seq.Add(I(OpCodes.Ldc_I4, id)); seq.Add(I(OpCodes.Call, mWS)); }
                    Front(c, at, seq); St(w ? "static write hooks" : "static read hooks");
                    break;
                }
                case Code.Ldelem_I1: case Code.Ldelem_U1: case Code.Ldelem_I2: case Code.Ldelem_U2: case Code.Ldelem_I4: case Code.Ldelem_U4: case Code.Ldelem_I8: case Code.Ldelem_I:
                case Code.Ldelem_R4: case Code.Ldelem_R8: case Code.Ldelem_Ref: case Code.Ldelem_Any: case Code.Ldelema:
                {
                    var at = Prefixed(x); var ti = Temp(c, mod.TypeSystem.IntPtr, 9);
                    bool w = code == Code.Ldelema && AddrWritten(x);
                    var seq = new List<Instruction> { I(OpCodes.Conv_I), I(OpCodes.Stloc, ti), I(OpCodes.Dup), I(OpCodes.Call, mRA) };
                    if (w) { seq.Add(I(OpCodes.Dup)); seq.Add(I(OpCodes.Call, mWA)); }
                    seq.Add(I(OpCodes.Ldloc, ti)); Front(c, at, seq); St(w ? "array address hooks (read + write)" : "array read hooks");
                    break;
                }
                case Code.Stelem_I1: case Code.Stelem_I2: case Code.Stelem_I4: case Code.Stelem_I8: case Code.Stelem_I: case Code.Stelem_R4: case Code.Stelem_R8: case Code.Stelem_Ref: case Code.Stelem_Any:
                {
                    var ts = mod.TypeSystem;
                    TypeReference vt = code switch { Code.Stelem_I1 or Code.Stelem_I2 or Code.Stelem_I4 => ts.Int32, Code.Stelem_I8 => ts.Int64, Code.Stelem_I => ts.IntPtr, Code.Stelem_R4 => ts.Single, Code.Stelem_R8 => ts.Double, Code.Stelem_Ref => ts.Object, _ => (TypeReference)x.Operand };
                    var tv = Temp(c, vt, 8); var ti = Temp(c, ts.IntPtr, 9);
                    Front(c, x, new() { I(OpCodes.Stloc, tv), I(OpCodes.Conv_I), I(OpCodes.Stloc, ti), I(OpCodes.Dup), I(OpCodes.Call, mWA), I(OpCodes.Ldloc, ti), I(OpCodes.Ldloc, tv) }); St("array write hooks");
                    break;
                }
                case Code.Newarr: Front(c, x, new() { I(OpCodes.Call, mAlloc) }); St("allocation hooks"); break;
                case Code.Newobj: case Code.Call: case Code.Callvirt: CallSite(c, x); break;
            }
        }
        body.OptimizeMacros();
    }
    static Instruction I(OpCode o) => Instruction.Create(o);
    static Instruction I(OpCode o, int v) => Instruction.Create(o, v);
    static Instruction I(OpCode o, MethodReference v) => Instruction.Create(o, v);
    static Instruction I(OpCode o, VariableDefinition v) => Instruction.Create(o, v);
    /// <summary>The first instruction of x with its prefixes (volatile. / unaligned. / constrained. / readonly.): the hook goes in front of them.</summary>
    static Instruction Prefixed(Instruction x)
    {
        while (x.Previous != null && x.Previous.OpCode.OpCodeType == OpCodeType.Prefix) x = x.Previous;
        return x;
    }
    static void CallSite(Ctx c, Instruction x)
    {
        var mr = (MethodReference)x.Operand; bool isNew = x.OpCode.Code == Code.Newobj; VariableDefinition cgRecv = null;
        TypeDefinition td = null; try { td = mr.DeclaringType.Resolve(); } catch { }
        if (mr.DeclaringType is ArrayType) { if (isNew) { Front(c, x, new() { I(OpCodes.Call, mAlloc) }); } return; }   // (multi-dimensional array helpers: not recorded)
        if (td != null && td.BaseType?.FullName == "System.MulticastDelegate")
        {
            if (mr.Name == "Invoke") { Front(c, Prefixed(x), new() { I(OpCodes.Ldc_I4, Acts.DELEGATE), I(OpCodes.Call, mAct) }); St("delegate call hooks"); }
            else if (isNew) { Front(c, x, new() { I(OpCodes.Call, mAlloc) }); }
            return;
        }
        if (td != null && td.Module == mod)
        {
            if (isNew && !td.IsValueType)
            {
                if (EngineObject(td)) { Front(c, x, new() { I(OpCodes.Call, mAlloc), I(OpCodes.Ldc_I4, Acts.SPAWN), I(OpCodes.Call, mAct) }); St("spawn hooks: a game type that is an engine object made with new"); }
                else { Front(c, x, new() { I(OpCodes.Call, mAlloc) }); St("allocation hooks"); }
            }
            return;
        }
        string tname = (td?.FullName ?? mr.DeclaringType.GetElementType().FullName); bool vt = td?.IsValueType ?? false;
        var e = Model.Classify(tname, mr.Name, !mr.HasThis, vt, isNew || mr.Name == ".ctor", isNew, td != null && !vt && EngineObject(td));
        { var k = tname + "::" + mr.Name + "\t" + Describe(e); ExtCalls.TryGetValue(k, out var n); ExtCalls[k] = n + 1; }
        var at = Prefixed(x); bool constrained = at != x && at.OpCode.Code == Code.Constrained;
        var seq = new List<Instruction>();
        if (isNew && !vt) seq.Add(I(OpCodes.Call, mAlloc));
        if (e.Pure) { if (seq.Count > 0) Front(c, at, seq); St("calls out: no effect recorded (pure by the table)"); return; }
        if (e.Act >= 0) { seq.Add(I(OpCodes.Ldc_I4, e.Act)); seq.Add(I(OpCodes.Call, mAct)); }
        if (e.GlobalR != 0) { seq.Add(I(OpCodes.Ldc_I4, e.GlobalR)); seq.Add(I(OpCodes.Call, mGR)); }
        if (e.GlobalW != 0) { seq.Add(I(OpCodes.Ldc_I4, e.GlobalW)); seq.Add(I(OpCodes.Call, mGW)); }
        if (e.LibR) { seq.Add(I(OpCodes.Ldc_I4, LibType(tname))); seq.Add(I(OpCodes.Call, mLR)); }
        if (e.LibW) { seq.Add(I(OpCodes.Ldc_I4, LibType(tname))); seq.Add(I(OpCodes.Call, mLW)); }
        bool wantObj = e.Recv != Recv.None && !isNew && (mr.HasThis ? !vt : e.Arg0);
        if (wantObj)
        {
            // the receiver (or, for the listed static calls, the first argument) sits under the other arguments: move those to temps, dup, hook, move back
            int skip = mr.HasThis ? 0 : 1; var ps = mr.Parameters; int n = ps.Count - skip; bool ok = !constrained && mr.CallingConvention != MethodCallingConvention.VarArg && (mr.HasThis || ps.Count >= 1);
            var temps = new VariableDefinition[Math.Max(n, 0)];
            if (ok && !mr.HasThis) { var p0 = Subst(ps[0].ParameterType, mr.DeclaringType as GenericInstanceType, mr as GenericInstanceMethod); if (p0 == null || p0 is ByReferenceType || IsValueType(p0) != false) ok = false; }
            for (int i = 0; ok && i < n; i++)
            {
                var pt = Subst(ps[i + skip].ParameterType, mr.DeclaringType as GenericInstanceType, mr as GenericInstanceMethod);
                if (pt == null || pt.FullName == "System.TypedReference") { ok = false; break; }
                temps[i] = Temp(c, pt, 10 + i);
            }
            if (ok)
            {
                for (int i = n - 1; i >= 0; i--) seq.Add(I(OpCodes.Stloc, temps[i]));
                var hook = e.Recv switch { Recv.R => mXR, Recv.W => mXW, Recv.TR => mTR, Recv.StructR => mSR, Recv.StructW => mSW, Recv.LiveR => mLV, Recv.ArrR => mRA, Recv.ArrW => mWA, _ => mXR };
                seq.Add(I(OpCodes.Dup)); seq.Add(I(OpCodes.Call, hook));
                if (e.CopyGet && mr.HasThis && n == 0 && at == x && mr.ReturnType.FullName != "System.Void") { cgRecv = Temp(c, mod.TypeSystem.Object, 7); seq.Add(I(OpCodes.Dup)); seq.Add(I(OpCodes.Stloc, cgRecv)); }
                if (e.Recv is Recv.W or Recv.StructW or Recv.ArrW) { }   // (a write of a whole object is not also an input: the unit does not depend on what was there. Conservative enough: its reads are recorded by their own calls)
                for (int i = 0; i < n; i++)
                {
                    seq.Add(I(OpCodes.Ldloc, temps[i]));
                    if (e.Recv == Recv.LiveR && !mr.HasThis && i == 0 && IsValueType(temps[0].VariableType) == false) { seq.Add(I(OpCodes.Dup)); seq.Add(I(OpCodes.Call, mLV)); }   // (op_Equality's second object)
                }
                St("calls out: object captured");
            }
            else if (!mr.HasThis)
            {
                // a listed static call whose first argument is a value (an extension method on a struct): no shared object; the type's key is read
                seq.Add(I(OpCodes.Ldc_I4, LibType(tname))); seq.Add(I(OpCodes.Call, mLR)); St("calls out: first argument is a value -> the type's key read");
            }
            else
            {
                bool wr = e.Recv is Recv.W or Recv.StructW or Recv.ArrW;
                seq.Add(I(OpCodes.Ldc_I4, LibType(tname))); seq.Add(I(OpCodes.Call, wr ? mLW : mLR)); seq.Add(I(OpCodes.Ldc_I4, Acts.UNKRECV)); seq.Add(I(OpCodes.Call, mAct));
                St(constrained ? "calls out: object not captured (a constrained call) -> the type's key" : "calls out: object not captured (argument types) -> the type's key");
            }
        }
        else St("calls out: no object (static / struct / new)");
        if (seq.Count > 0)
        {
            var call = Front(c, at, seq);
            if (cgRecv != null)
            {   // after the getter: (its result, the receiver) to Rec.CG -- a spawn when this receiver returns an object not seen from it before
                var post = new[] { I(OpCodes.Dup), I(OpCodes.Ldloc, cgRecv), I(OpCodes.Call, mCG) }; var after = call;
                foreach (var p in post) { c.Il.InsertAfter(after, p); after = p; }
                St("copy getter hooks (Renderer.material / .materials, MeshFilter.mesh)");
            }
        }
    }
    static string Describe(Effect e) => e.Pure ? "pure" : $"recv={e.Recv}{(e.Arg0 ? "(arg0)" : "")} act={(e.Act >= 0 ? Acts.Names[e.Act] : "-")} gR={e.GlobalR} gW={e.GlobalW}{(e.LibR ? " libR" : "")}{(e.LibW ? " libW" : "")}{(e.CopyGet ? " copy-getter" : "")}";
}
