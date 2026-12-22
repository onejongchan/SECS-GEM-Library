# SECS-GEM-Library

SECS/GEM Host와 Equipment(Client) 프로그램이 같이 쓰는 C# 라이브러리 (.NET 7).

- **SECS-II (SEMI E5)**: 아이템·메시지 인코딩/디코딩, SML 텍스트 쓰기와 읽기(`Item.Parse`, `SecsMessage.Parse`)
- **HSMS-SS (SEMI E37.1)**: Active/Passive 접속, Select·Linktest·Separate·Reject, T3/T5/T6/T7/T8 타이머, 자동 재접속
- **설비 쪽 오류 보고**: `IsEquipment = true`면 S9F1(모르는 Device ID)·S9F7(깨진 데이터)·S9F9(T3 초과)를 자동으로 보낸다

## 구성

| 폴더 | 내용 |
|---|---|
| `SecsGem/` | 라이브러리 (의존성: log4net 3.3.1) |
| `SecsGem.Tests/` | 회귀 테스트 검사 모음(`SelfTest.cs`) — 코덱, SML 파서, 손으로 만든 HSMS 프레임과의 바이트 비교, 타이머, 재접속 |
| `SecsGem.SelfTest/` | 회귀 테스트 콘솔 실행기 — 실패가 있으면 종료 코드 1 |
| `SecsGem.Simulator/` | WPF 시뮬레이터 — **회귀 테스트** 탭(같은 검사를 화면으로)과 **시뮬레이터** 탭(Host·Equipment 역할로 SML 메시지 주고받기) |

## 개발 흐름

1. **기능을 고쳤으면** 회귀 테스트로 기존 기능이 그대로인지 확인한다: 시뮬레이터의 회귀 테스트 탭에서 **전체 실행**, 또는 콘솔에서 `dotnet run --project SecsGem.SelfTest`.
2. **기능을 새로 넣었으면** 시뮬레이터 탭에서 실제로 메시지를 주고받으며 눈으로 확인한다.
3. 확인한 새 기능은 `SecsGem.Tests/SelfTest.cs`에 검사로 남긴다. 그다음부터는 1번이 그 기능도 지켜 준다.

## 사용법

다른 프로젝트에서 `<ProjectReference Include="..\SecsGem\SecsGem.csproj" />`로 참조한다.

```csharp
// Equipment(Client) 쪽: 접속을 기다린다
var eq = new HsmsConnection(new HsmsOptions { Mode = HsmsMode.Passive, IpAddress = "0.0.0.0", Port = 5000, DeviceId = 1, IsEquipment = true });
eq.PrimaryMessageReceived += async (s, e) =>
{
    if (e.Message.Name == "S1F1")
        await e.ReplyAsync(new SecsMessage(1, 2, false, Item.L(Item.A("MDLN"), Item.A("1.0"))));
    else if (e.Message.ReplyExpected)
        await eq.SendAsync(new SecsMessage(9, 5, false, Item.B(e.Header))); // 모르는 메시지: S9F5
};
eq.Start();

// Host 쪽: 접속해서 보낸다
var host = new HsmsConnection(new HsmsOptions { Mode = HsmsMode.Active, IpAddress = "192.168.0.10", Port = 5000, DeviceId = 1 });
host.Start();
var reply = await host.SendAsync(new SecsMessage(1, 3, true, Item.L(Item.U4(1001))));
uint value = reply!.Item![0].GetValue<uint>(); // U2/U4 등 포맷이 달라도 변환해서 읽는다
```

- 이벤트(`StateChanged`, `PrimaryMessageReceived`)는 백그라운드 스레드에서 받은 순서대로 호출된다. WPF 화면 갱신은 Dispatcher로 한다.
- T3 초과는 `TimeoutException`, 미연결·끊김·거절은 `SecsException`.
- 로그는 log4net 로거 `SecsGem.HsmsConnection`. 주고받은 메시지의 SML은 DEBUG 레벨.

## SML 텍스트

`ToString()`이 쓴 SML은 `Item.Parse`·`SecsMessage.Parse`로 그대로 되돌아온다. 시뮬레이터의 보낼 메시지 창도 같은 문법이다.

```text
S1F3 W
<L [2]
  <U4 1001>
  <A "LOT01">
>.
```

- 메시지: `S1F3`(Stream 0~127, Function 0~255), W-bit면 `W`. 본문 아이템은 없어도 되고, 끝의 `.`은 생략할 수 있다.
- 포맷 이름은 대소문자를 가리지 않는다: `L B BOOLEAN A J I1 I2 I4 I8 U1 U2 U4 U8 F4 F8`. `[n]`은 생략할 수 있고, 쓰면 실제 개수와 맞아야 한다.
- 숫자는 10진수나 `0x` 16진수(`<I1 0xFF>`는 -1), 실수는 `1.5`, `-1e3`. BOOLEAN은 `T F TRUE FALSE 0 1`.
- A/J는 `"따옴표"` 문자열과 `0x0D` 같은 문자 코드를 이어 쓴다: `<A "line1" 0x0D 0x0A "line2">`. 1글자가 1바이트라서 한글은 바이트 코드로 쓴다.
- 틀리면 `FormatException`이고, 메시지에 줄·칸 번호가 들어 있다.

## 시뮬레이터

```powershell
dotnet run --project SecsGem.Simulator
```

창에는 탭이 두 개 있다: **회귀 테스트**(아래 [회귀 테스트](#회귀-테스트) 참고)와 **시뮬레이터**. 아래는 시뮬레이터 탭 사용법이다.

1. 역할(Host/Equipment), 모드(Active/Passive), IP, Port, Device ID를 고르고 **시작**. 보통 Host는 Active, Equipment는 Passive다. Passive의 IP는 접속을 받을 내 IP다(`0.0.0.0` = 모든 네트워크).
2. 보낼 메시지 창에 SML을 쓰고 **보내기**. W-bit 메시지는 회신을 T3까지 기다린다.
3. 로그 창에는 라이브러리 로그가 그대로 나온다: 연결 상태, 주고받은 메시지의 SML(SEND/RECV, 같은 SystemBytes끼리 짝), 오류.

받은 W-bit 메시지 중 아래는 자동으로 회신한다.

| 받은 메시지 | 역할 | 자동 회신 |
|---|---|---|
| S1F1 Are You There | 둘 다 | S1F2 — Equipment는 `<L <A "SIMULATOR"> <A "1.0">>`, Host는 `<L>` |
| S1F13 Establish Communications | 둘 다 | S1F14 — COMMACK 0 |
| S5F1 Alarm Report | Host | S5F2 — ACKC5 0 |
| S6F11 Event Report | Host | S6F12 — ACKC6 0 |

그 밖의 W-bit 메시지는 화면에 "회신 대기"로 표시된다. 같은 Stream의 Function+1 메시지(또는 거절용 F0)를 써서 보내면 그 메시지의 회신으로 간다. 상대의 T3 안에 보내야 하고, 기다리는 메시지는 마지막 1건뿐이다.

PC 한 대에서 시험하려면 시뮬레이터를 두 개 띄워서 하나는 Equipment·Passive, 하나는 Host·Active로 같은 Port에서 시작한다.

## 회귀 테스트

```powershell
dotnet run --project SecsGem.SelfTest
```

- 검사는 `SecsGem.Tests/SelfTest.cs` 한 곳에 있다. 콘솔 실행기와 시뮬레이터의 회귀 테스트 탭이 같은 검사를 돌린다.
- 콘솔은 모두 통과하면 `ALL PASSED`와 종료 코드 0, 실패가 있으면 `N FAILED`와 종료 코드 1로 끝난다.
- 회귀 테스트 탭은 **전체 실행**이나 섹션 앞의 **▶**(그 섹션만)로 돌린다. 끝나면 통과한 섹션은 접히고 실패한 섹션은 펼쳐져 ✘ 표시된 검사가 보인다. 오른쪽 실행 로그는 콘솔 출력과 같다.
- 시뮬레이터 탭이 접속 중이어도 돌릴 수 있다. 검사는 빈 포트를 쓰고, 검사가 만든 연결의 로그는 회귀 테스트 탭에만 나온다.
- 섹션끼리는 독립이다. 한 섹션이 1분을 넘기거나 예상 못 한 예외를 던지면 실패 하나로 보고하고 다음 섹션으로 넘어간다.
- HSMS 바이트 검사는 라이브러리 인코더를 쓰지 않고 손으로 만든 SEMI E37 프레임과 비교한다. 같은 코드끼리만 통신시키면 양쪽이 똑같이 틀려도 통과하기 때문이다.

검사 추가: 기존 섹션이면 그 메서드에 `Check(...)` 한 줄, 새 섹션이면 `Checks`에 메서드를 만들고 `SelfTest.All`에 한 줄을 넣는다. 콘솔과 회귀 테스트 탭 양쪽에 바로 나온다.

```csharp
// SelfTest.All에 한 줄
new("S2F41 remote command", c => c.RemoteCommand()),

// Checks 클래스에 메서드 (연결 만들기는 Loopback 섹션 참고)
public async Task RemoteCommand()
{
    var reply = await host.SendAsync(new SecsMessage(2, 41, true, Item.L(Item.A("START"), Item.L())));
    Check(reply?.Name == "S2F42", "S2F41 W -> S2F42");                               // Check(조건, 검사 이름)
    Throws<FormatException>(() => SecsMessage.Parse("S2F41 <X>"), "rejects bad SML"); // 그 예외가 나야 통과
}
```

## 포함하지 않은 것

GEM 상태 모델(S1F13 통신 상태, Online/Offline 제어 상태, 이벤트·알람 리포트 관리), SECS-I(RS-232), HSMS-GS.
