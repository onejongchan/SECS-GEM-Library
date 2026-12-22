# SECS-GEM-Library

SECS/GEM Host와 Equipment(Client) 프로그램이 같이 쓰는 C# 라이브러리 (.NET 7).

- **SECS-II (SEMI E5)**: 아이템·메시지 인코딩/디코딩, 로그용 SML 출력
- **HSMS-SS (SEMI E37.1)**: Active/Passive 접속, Select·Linktest·Separate·Reject, T3/T5/T6/T7/T8 타이머, 자동 재접속
- **설비 쪽 오류 보고**: `IsEquipment = true`면 S9F1(모르는 Device ID)·S9F7(깨진 데이터)·S9F9(T3 초과)를 자동으로 보낸다

## 구성

| 폴더 | 내용 |
|---|---|
| `SecsGem/` | 라이브러리 (의존성: log4net 3.3.1) |
| `SecsGem.SelfTest/` | 셀프테스트 콘솔 — 코덱, 손으로 만든 HSMS 프레임과의 바이트 비교, 타이머, 재접속 |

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

## 셀프테스트

```powershell
dotnet run --project SecsGem.SelfTest
```

모두 통과하면 `ALL PASSED`를 출력하고 종료 코드 0으로 끝난다.

## 포함하지 않은 것

GEM 상태 모델(S1F13 통신 상태, Online/Offline 제어 상태, 이벤트·알람 리포트 관리), SML 텍스트 파서, SECS-I(RS-232), HSMS-GS.
