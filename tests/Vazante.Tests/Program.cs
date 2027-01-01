using System.Diagnostics;
using System.Text;
using Vazante.Core;

var tests = new List<(string Name, Action<Sandbox> Body)>();
void Test(string name, Action<Sandbox> body) => tests.Add((name, body));

CleanupTests.Register(Test);
OrganizeTests.Register(Test);
OtherTests.Register(Test);
RecoveryTests.Register(Test);
RecoveryV32Tests.Register(Test);
SecurityAndStressTests.Register(Test);
QuarantineDiskTests.Register(Test);

var failed = 0;
foreach (var (name, body) in tests)
{
    try
    {
        using var sandbox = new Sandbox();
        body(sandbox);
        Console.WriteLine("ok    " + name);
    }
    catch (Exception e)
    {
        failed++;
        Console.WriteLine($"FALHA {name}: {(e is AggregateException a ? a.InnerException : e)}");
    }
}
Console.WriteLine($"{tests.Count - failed}/{tests.Count} testes passaram");
return failed == 0 && tests.Count > 0 ? 0 : 1;
