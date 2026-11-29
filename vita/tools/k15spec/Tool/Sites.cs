// Kit 15 studies (verify round): `k15spec sites <managed dir> <assembly.dll> <callee part>[,<callee part>...]` -- which of the assembly's methods call
// a method outside it whose "Type::Name" contains one of the parts (e.g. the game's wall-clock readers: Stopwatch::get_Elapsed, DateTime::get_Now).
// One line per (caller, callee): sites, caller, callee. --il <n>: also each site with the n instructions before and after it. Output on stdout
// (owner-local: the game's names and code).
using Mono.Cecil; using Mono.Cecil.Cil;

public static class Sites
{
    public static int Run(string[] a)
    {
        string managed = a[0], file = a[1]; var parts = a[2].Split(',', StringSplitOptions.RemoveEmptyEntries); int il = a.Length > 4 && a[3] == "--il" ? int.Parse(a[4]) : -1;
        var resolver = new DefaultAssemblyResolver(); resolver.AddSearchDirectory(managed);
        var mod = AssemblyDefinition.ReadAssembly(Path.Combine(managed, file), new ReaderParameters { AssemblyResolver = resolver }).MainModule;
        var n = new Dictionary<(string, string), int>();
        foreach (var t in mod.GetTypes()) foreach (var m in t.Methods) if (m.HasBody)
                    foreach (var x in m.Body.Instructions)
                        if (x.Operand is MethodReference mr && x.OpCode.Code is Code.Call or Code.Callvirt or Code.Newobj or Code.Ldftn or Code.Ldvirtftn)
                        {
                            var k = mr.DeclaringType.GetElementType().FullName + "::" + mr.Name; if (!parts.Any(p => k.Contains(p, StringComparison.Ordinal))) continue;
                            var key = (m.DeclaringType.FullName + "::" + m.Name, k); n.TryGetValue(key, out var c); n[key] = c + 1;
                            if (il >= 0)
                            {
                                var ins = m.Body.Instructions; int at = ins.IndexOf(x); Console.WriteLine($"## {key.Item1} -> {k}");
                                for (int i = Math.Max(0, at - il); i <= Math.Min(ins.Count - 1, at + il); i++) Console.WriteLine((i == at ? "  > " : "    ") + ins[i]);
                            }
                        }
        foreach (var kv in n.OrderBy(k => k.Key.Item2, StringComparer.Ordinal).ThenBy(k => k.Key.Item1, StringComparer.Ordinal)) Console.WriteLine($"{kv.Value}\t{kv.Key.Item1}\t{kv.Key.Item2}");
        return 0;
    }
}
