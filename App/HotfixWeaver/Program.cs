using System;
using EngineNS.Hotfix;

bool bind = args.Length == 4 && args[0] == "bind";
if (args.Length != 1 && !bind)
{
    Console.Error.WriteLine("Usage: HotfixWeaver <assembly.dll> | bind <patch.dll> <host-directory> <expected-mvid-or-empty>");
    return 2;
}
try
{
    int count = bind ? TtHotfixWeaver.BindPatch(args[1], args[2], args[3]) : TtHotfixWeaver.Weave(args[0]);
    if (bind && count == 0)
        throw new InvalidOperationException("No [TtHotfix] methods in patch.");
    if (count != 0)
        Console.WriteLine($"Titan hotfix: {count} methods in {(bind ? args[1] : args[0])}");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}
