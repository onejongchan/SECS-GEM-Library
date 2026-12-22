// SecsGem 셀프 테스트 (콘솔). 실행: dotnet run --project SecsGem.SelfTest  (실패가 있으면 종료 코드 1)
// 검사는 SecsGem.Tests/SelfTest.cs에 있다 — 시뮬레이터의 회귀 테스트 탭도 같은 검사를 돌린다.
using log4net.Appender;
using log4net.Config;
using log4net.Core;
using log4net.Layout;
using SecsGem.Tests;

BasicConfigurator.Configure(new ConsoleAppender { Layout = new PatternLayout("        %date{HH:mm:ss.fff} %-5level %message%newline"), Threshold = Level.Info });

int failures = 0;
foreach (var test in SelfTest.All)
{
    Console.WriteLine($"-- {test.Name}");
    await test.RunAsync((ok, name) =>
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}");
        if (!ok) Interlocked.Increment(ref failures);
    });
}
Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures == 0 ? 0 : 1;
