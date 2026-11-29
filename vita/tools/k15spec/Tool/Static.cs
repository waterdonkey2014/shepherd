// Kit 15 studies (ledger row "Parallelism census", part 1): `k15spec static <managed dir> <assembly.dll> <out dir>` -- from the IL alone, an effect
// summary per behaviour type and per engine message (Update / LateUpdate / FixedUpdate / each coroutine): what the message's code CAN do on any path,
// followed through the calls it makes inside the assembly (a virtual call follows the declared method and every override in the assembly, up to 6;
// more = "wide"). Sorted into the four classes; conservative by construction (any path counts), which is what the route numbers of `replay` are
// compared with. Output (owner-local: the game's names): static-types.tsv + a summary on stdout.
using Mono.Cecil; using Mono.Cecil.Cil;

public static class StaticCensus
{
    sealed class Eff
    {
        public HashSet<string> StaticW = new(), StaticR = new(), OtherW = new(), OtherR = new(), OwnW = new();
        public int[] Acts = new int[global::Acts.N]; public bool EngineW, EngineR, Wide, Virtual; public int Methods;
    }
    static ModuleDefinition mod; static readonly Dictionary<MethodDefinition, List<MethodDefinition>> Overrides = new();
    static readonly int[] OrderActs = { Acts.RNG, Acts.SPAWN, Acts.DESTROY, Acts.SETACTIVE, Acts.SETPARENT, Acts.ENABLE, Acts.ADDCOMP, Acts.CORO_START, Acts.CORO_STOP, Acts.INVOKE, Acts.MESSAGE, Acts.EVENT, Acts.AUDIO, Acts.TWEEN, Acts.TIMESET, Acts.STATICW, Acts.WALL };

    public static int Run(string[] a)
    {
        string managed = a[0], file = a[1], outDir = a[2]; Directory.CreateDirectory(outDir);
        var resolver = new DefaultAssemblyResolver(); resolver.AddSearchDirectory(managed);
        var asm = AssemblyDefinition.ReadAssembly(Path.Combine(managed, file), new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate });
        mod = asm.MainModule;
        var all = mod.GetTypes().ToList();
        // overrides inside the assembly, by base method
        foreach (var t in all) foreach (var m in t.Methods) if (m.IsVirtual && !m.IsNewSlot)
                { var b = BaseMethod(m); if (b != null) { if (!Overrides.TryGetValue(b, out var l)) Overrides[b] = l = new(); l.Add(m); } }
        var ifaceImpl = new Dictionary<string, List<MethodDefinition>>();
        foreach (var t in all) if (!t.IsInterface) foreach (var i in t.Interfaces) { TypeDefinition id = null; try { id = i.InterfaceType.Resolve(); } catch { } if (id == null || id.Module != mod) continue; foreach (var im in id.Methods) { var impl = t.Methods.FirstOrDefault(x => x.Name == im.Name && x.Parameters.Count == im.Parameters.Count); if (impl != null) { var k = im.FullName; if (!ifaceImpl.TryGetValue(k, out var l)) ifaceImpl[k] = l = new(); l.Add(impl); } } }

        var rows = new List<string> { "type\tmessage\tclass\tmethods followed\twide / virtual\torder-sensitive acts (sites)\tstatics written\tother types' fields written\tengine objects written\tstatics read\tother types' fields read" };
        var count = new int[4, 4]; int behaviours = 0, withMsg = 0; string[] msgs = { "Update", "LateUpdate", "FixedUpdate" };
        var actTypes = new int[Acts.N];
        foreach (var t in all)
        {
            if (!IsBehaviour(t) || t.IsAbstract) continue; behaviours++; bool any = false;
            for (int mi = 0; mi < 3; mi++)
            {
                var m = FindMessage(t, msgs[mi]); if (m == null) continue; any = true;
                var e = Closure(m, t, ifaceImpl); int cls = Class(e); count[mi, cls]++;
                foreach (var x in OrderActs) if (e.Acts[x] > 0) actTypes[x]++;
                rows.Add(Row(t.FullName, msgs[mi], cls, e));
            }
            if (any) withMsg++;
            foreach (var n in t.NestedTypes) if (n.Name.StartsWith("<", StringComparison.Ordinal) && n.Interfaces.Any(i => i.InterfaceType.FullName == "System.Collections.IEnumerator"))
                { var mn = n.Methods.FirstOrDefault(x => x.Name == "MoveNext" && x.HasBody); if (mn == null) continue; var e = Closure(mn, t, ifaceImpl); int cls = Class(e); count[3, cls]++; rows.Add(Row(t.FullName, "coroutine " + n.Name, cls, e)); }
        }
        File.WriteAllLines(Path.Combine(outDir, "static-types.tsv"), rows);
        Console.WriteLine($"behaviour types (concrete): {behaviours}; with an Update / LateUpdate / FixedUpdate of the game's own: {withMsg}");
        Console.WriteLine("| message | types | A touches only itself | B reads shared state | C writes shared state | D order-sensitive |"); Console.WriteLine("|---|---|---|---|---|---|");
        string[] names = { "Update", "LateUpdate", "FixedUpdate", "coroutines (each)" };
        for (int i = 0; i < 4; i++) { int n = count[i, 0] + count[i, 1] + count[i, 2] + count[i, 3]; Console.WriteLine($"| {names[i]} | {n} | {count[i, 0]} | {count[i, 1]} | {count[i, 2]} | {count[i, 3]} |"); }
        Console.WriteLine("messages (Update / LateUpdate / FixedUpdate) that can reach each order-sensitive act: " + string.Join("; ", OrderActs.Where(x => actTypes[x] > 0).OrderByDescending(x => actTypes[x]).Select(x => $"{Acts.Names[x]} {actTypes[x]}")));
        return 0;
    }
    static string Row(string type, string msg, int cls, Eff e) => $"{type}\t{msg}\t{"ABCD"[cls]}\t{e.Methods}\t{(e.Wide ? "wide" : "")}{(e.Virtual ? " virtual" : "")}\t{string.Join(", ", OrderActs.Where(x => e.Acts[x] > 0).Select(x => $"{Acts.Names[x]} {e.Acts[x]}"))}\t{e.StaticW.Count}\t{e.OtherW.Count}\t{(e.EngineW ? "yes" : "")}\t{e.StaticR.Count}\t{e.OtherR.Count}";
    static int Class(Eff e)
    {
        foreach (var x in OrderActs) if (e.Acts[x] > 0) return 3;
        if (e.StaticW.Count > 0 || e.OtherW.Count > 0 || e.EngineW) return 2;
        if (e.StaticR.Count > 0 || e.OtherR.Count > 0 || e.EngineR) return 1;
        return 0;
    }
    static bool IsBehaviour(TypeDefinition t)
    {
        for (int i = 0; i < 32 && t != null; i++) { var b = t.BaseType; if (b == null) return false; if (b.FullName == "UnityEngine.MonoBehaviour") return true; try { t = b.Resolve(); } catch { return false; } }
        return false;
    }
    static MethodDefinition FindMessage(TypeDefinition t, string name)
    {
        for (int i = 0; i < 32 && t != null && t.Module == mod; i++)
        {
            var m = t.Methods.FirstOrDefault(x => x.Name == name && x.Parameters.Count == 0 && !x.IsStatic && x.HasBody); if (m != null) return m;
            try { t = t.BaseType?.Resolve(); } catch { return null; }
        }
        return null;
    }
    static MethodDefinition BaseMethod(MethodDefinition m)
    {
        var t = m.DeclaringType;
        for (int i = 0; i < 32; i++)
        {
            TypeDefinition b = null; try { b = t.BaseType?.Resolve(); } catch { } if (b == null || b.Module != mod) return null;
            var x = b.Methods.FirstOrDefault(y => y.Name == m.Name && y.IsVirtual && y.Parameters.Count == m.Parameters.Count); if (x != null) return x.IsNewSlot || BaseMethod(x) == null ? x : BaseMethod(x);
            t = b;
        }
        return null;
    }
    static bool InHierarchy(TypeDefinition owner, TypeReference declaring)
    {
        var n = declaring.GetElementType().FullName; var t = owner;
        for (int i = 0; i < 32 && t != null; i++) { if (t.FullName == n) return true; try { t = t.BaseType?.Resolve(); } catch { return false; } }
        // the message's own state machine / closure classes count as its own
        return n.StartsWith(owner.FullName + "/<", StringComparison.Ordinal);
    }
    static Eff Closure(MethodDefinition root, TypeDefinition owner, Dictionary<string, List<MethodDefinition>> ifaceImpl)
    {
        var e = new Eff(); var seen = new HashSet<MethodDefinition>(); var todo = new Stack<MethodDefinition>(); todo.Push(root);
        while (todo.Count > 0)
        {
            var m = todo.Pop(); if (!seen.Add(m) || !m.HasBody) continue;
            if (seen.Count > 600) { e.Wide = true; break; }
            foreach (var x in m.Body.Instructions)
            {
                switch (x.OpCode.Code)
                {
                    case Code.Stfld: case Code.Ldfld: case Code.Ldflda:
                    {
                        var f = (FieldReference)x.Operand; TypeDefinition d = null; try { d = f.DeclaringType.Resolve(); } catch { } if (d == null || d.IsValueType) break;
                        bool own = InHierarchy(owner, f.DeclaringType); string k = f.DeclaringType.GetElementType().FullName + "::" + f.Name;
                        if (x.OpCode.Code == Code.Stfld) { if (own) e.OwnW.Add(k); else e.OtherW.Add(k); }
                        else if (!own) { FieldDefinition fd = null; try { fd = f.Resolve(); } catch { } if (fd == null || !fd.IsInitOnly) e.OtherR.Add(k); }
                        break;
                    }
                    case Code.Stsfld: { var f = (FieldReference)x.Operand; e.StaticW.Add(f.DeclaringType.GetElementType().FullName + "::" + f.Name); break; }
                    case Code.Ldsfld: case Code.Ldsflda:
                    { var f = (FieldReference)x.Operand; FieldDefinition fd = null; try { fd = f.Resolve(); } catch { } if (fd != null && (fd.IsInitOnly || fd.IsLiteral)) break; e.StaticR.Add(f.DeclaringType.GetElementType().FullName + "::" + f.Name); break; }
                    case Code.Call: case Code.Callvirt: case Code.Newobj:
                    {
                        var mr = (MethodReference)x.Operand; TypeDefinition td = null; try { td = mr.DeclaringType.Resolve(); } catch { }
                        if (mr.DeclaringType is ArrayType) break;
                        if (td != null && td.BaseType?.FullName == "System.MulticastDelegate") { if (mr.Name == "Invoke") { e.Acts[Acts.DELEGATE]++; e.Virtual = true; } break; }
                        if (td != null && td.Module == mod)
                        {
                            if (x.OpCode.Code == Code.Newobj && !td.IsValueType && Instr.EngineObject(td)) e.Acts[Acts.SPAWN]++;   // (a game type that is an engine object, made with new)
                            MethodDefinition md = null; try { md = mr.Resolve(); } catch { } if (md == null) break;
                            todo.Push(md);
                            if (x.OpCode.Code == Code.Callvirt && (md.IsVirtual || md.IsAbstract))
                            {
                                List<MethodDefinition> ov = null;
                                if (td.IsInterface) ifaceImpl.TryGetValue(md.FullName, out ov); else Overrides.TryGetValue(BaseMethod(md) ?? md, out ov);
                                if (ov != null) { if (ov.Count > 6) { e.Wide = true; e.Virtual = true; } else foreach (var o in ov) todo.Push(o); }
                            }
                            break;
                        }
                        string tname = td?.FullName ?? mr.DeclaringType.GetElementType().FullName; bool vt = td?.IsValueType ?? false; bool isNew = x.OpCode.Code == Code.Newobj || mr.Name == ".ctor";
                        var ef = Model.Classify(tname, mr.Name, !mr.HasThis, vt, isNew, x.OpCode.Code == Code.Newobj, td != null && !vt && Instr.EngineObject(td));
                        if (ef.Pure) break;
                        if (ef.Act >= 0) e.Acts[ef.Act]++;
                        if (ef.CopyGet) e.Acts[Acts.SPAWN]++;   // (a copy getter can make the receiver its copy on this path)
                        if (ef.LibW) e.Acts[Acts.STATICW]++;
                        if (ef.GlobalW != 0 || ef.Recv is Recv.W or Recv.StructW or Recv.ArrW) e.EngineW = true;
                        if (ef.GlobalR != 0 || ef.LibR || ef.Recv is Recv.R or Recv.TR or Recv.StructR or Recv.LiveR or Recv.ArrR) e.EngineR = true;
                        break;
                    }
                }
            }
        }
        e.Methods = seen.Count; return e;
    }
}
