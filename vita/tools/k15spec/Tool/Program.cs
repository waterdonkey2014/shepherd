// Kit 15 studies (Mac only; vita/notes/kit15-studies.md): k15spec instr | static | replay | sites
if (args.Length == 0) { Console.Error.WriteLine("usage: k15spec instr <managed dir> <assembly.dll> <out dir> [--entries <file>] | static <managed dir> <assembly.dll> <out dir> | replay <instr dir> <rec dir> [options] | sites <managed dir> <assembly.dll> <callee part>[,...]"); return 2; }
switch (args[0])
{
    case "instr": return Instr.Run(args[1..]);
    case "static": return StaticCensus.Run(args[1..]);
    case "replay": return Replay.Run(args[1..]);
    case "sites": return Sites.Run(args[1..]);
    default: Console.Error.WriteLine("unknown command " + args[0]); return 2;
}
