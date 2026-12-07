using System.Diagnostics;
using GgufHealthCheck.Tests;

// Minimal dependency-free test runner (no NuGet packages needed).
//   GgufHealthCheck.Tests                 run all tests
//   GgufHealthCheck.Tests --write-fixtures <dir>   write the QA fixture set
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
        var name = GgufHealthCheck.Core.GgmlTypes.NameOf(id);
        var input = Tests.GoldenInput(id);
        File.WriteAllBytes(Path.Combine(args[1], name + ".bin"), input);
        var t = GgufHealthCheck.Core.GgmlTypes.Get(id)!;
        var o = new float[input.Length / t.TypeSize * t.BlockSize];
        GgufHealthCheck.Core.Dequant.Decode(id, input, o);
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
int pass = 0, fail = 0;
var sw = Stopwatch.StartNew();
foreach (var t in tests)
{
    if (filter is not null && !t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
    try { t.Invoke(null, null); pass++; Console.WriteLine($"PASS  {t.Name}"); }
    catch (System.Reflection.TargetInvocationException ex)
    { fail++; Console.WriteLine($"FAIL  {t.Name}: {ex.InnerException?.GetType().Name}: {ex.InnerException?.Message}"); }
}
Console.WriteLine($"\n{pass} passed, {fail} failed, {pass + fail} total in {sw.Elapsed.TotalSeconds:F1}s");
return fail == 0 ? 0 : 1;
