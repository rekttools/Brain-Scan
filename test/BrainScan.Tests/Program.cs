using System.Diagnostics;
using BrainScan.Tests;

// Minimal dependency-free test runner (no NuGet packages needed).
//   BrainScan.Tests                 run all tests
//   BrainScan.Tests --write-fixtures <dir>   write the committed fixture set
if (args.Length == 2 && args[0] == "--write-fixtures")
{
    Directory.CreateDirectory(args[1]);
    foreach (var (name, data) in Fixtures.All())
        File.WriteAllBytes(Path.Combine(args[1], name), data);
    Console.WriteLine($"Wrote {Fixtures.All().Count()} fixtures to {args[1]}");
    return 0;
}

if (args.Length == 2 && args[0] == "--dump-golden")
{
    // Dev helper: writes golden inputs and outputs so they can be checked against a reference decoder.
    Directory.CreateDirectory(args[1]);
    foreach (var id in Tests.GoldenScaleOffsets.Keys)
    {
        var name = BrainScan.Core.GgmlTypes.NameOf(id);
        var input = Tests.GoldenInput(id);
        File.WriteAllBytes(Path.Combine(args[1], name + ".bin"), input);
        var t = BrainScan.Core.GgmlTypes.Get(id)!;
        var o = new float[input.Length / t.TypeSize * t.BlockSize];
        BrainScan.Core.Dequant.Decode(id, input, o);
        var bytes = new byte[o.Length * 4];
        Buffer.BlockCopy(o, 0, bytes, 0, bytes.Length);
        File.WriteAllBytes(Path.Combine(args[1], name + ".f32"), bytes);
        Console.WriteLine($"[GgmlTypes.{name}] = \"{Tests.GoldenOutputHash(id)}\",");
    }
    return 0;
}

var tests = typeof(Tests).GetMethods()
    .Where(m => m.IsStatic && m.IsPublic && m.ReturnType == typeof(void) && m.GetParameters().Length == 0)
    .OrderBy(m => m.MetadataToken).ToList();
string? filter = args.FirstOrDefault();
int pass = 0, fail = 0, skip = 0;
var windowsOnly = new HashSet<string>(StringComparer.Ordinal)
{
    "ContextMenu_DryRunPrintsValuesAndDoesNotWrite",
    "Regression029_RT13_RT14_ContextMenuCommands",
};
var sw = Stopwatch.StartNew();
foreach (var t in tests)
{
    if (filter is not null && !t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
    if (windowsOnly.Contains(t.Name) && !OperatingSystem.IsWindows())
    {
        skip++;
        Console.WriteLine($"SKIP  {t.Name} (Windows only)");
        continue;
    }
    try { t.Invoke(null, null); pass++; Console.WriteLine($"PASS  {t.Name}"); }
    catch (System.Reflection.TargetInvocationException ex)
    { fail++; Console.WriteLine($"FAIL  {t.Name}: {ex.InnerException?.GetType().Name}: {ex.InnerException?.Message}"); }
}
Console.WriteLine($"\n{pass} passed, {fail} failed, {skip} skipped, {pass + fail + skip} total in {sw.Elapsed.TotalSeconds:F1}s");
return fail == 0 ? 0 : 1;
