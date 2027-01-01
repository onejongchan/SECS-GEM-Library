# SECS-GEM-Library

SECS/GEM Host와 Equipment(Client) 프로그램이 같이 쓰는 C# 라이브러리 (.NET 7). 고객사 HOST가 준비되지 않았어도 사내와 현장에서 장비의 SECS/GEM 기능을 검증하는 것이 이 라이브러리와 두 프로그램의 목적이다.

- **SECS-II (SEMI E5)**: 모든 포맷(L, B, BOOLEAN, A, J, C2, I1~I8, U1~U8, F4, F8)의 아이템·메시지 인코딩/디코딩, SML 텍스트 쓰기와 읽기(`Item.Parse`, `SecsMessage.Parse`. 다른 도구와 장비 로그의 모양도 읽는다)
- **HSMS-SS (SEMI E37.1)**: Active/Passive 접속, Select·Linktest·Separate·Reject, T3/T5/T6/T7/T8 타이머, 자동 재접속
- **설비 쪽 오류 보고**: `IsEquipment = true`면 S9F1(모르는 Device ID)·S9F7(깨진 데이터)·S9F9(T3 초과)를 자동으로 보낸다

장비 사양서의 SV, DV, EC, 이벤트, 알람, 원격 명령, 레시피를 표로 적으면 그 장비처럼 움직이는 [가상 장비](#가상-장비)가 있고(SECS-GEM_Client가 쓴다), 표준 메시지 53개를 주고받는 시뮬레이터가 있다. 흐름도로 그린 시나리오를 실행해 단계마다 판정하는 시나리오 엔진이 있다(SECS-GEM_Host의 시나리오 시뮬레이터가 쓴다). 다른 현장의 [통신 로그로 시나리오를 만들](#통신-로그로-시나리오-만들기) 수 있고, 시나리오 여러 개를 이어 돌리는 [연속 실행](#연속-실행과-gem-기본-점검)에는 ID를 몰라도 어느 장비에나 쓸 수 있는 GEM 기본 점검이 들어 있다. 장비가 S14F1로 묻는 [스트립 맵(E142, G85)을 만들어 보내고 확인할](#맵-주고받기-s14-e142와-g85) 수 있다. 장비마다 다른 VID, 리포트(S2F33), 이벤트(S2F35, S2F37)와 진행 단계를 설정으로 적어 두고, 여러 Lot을 호스트 쪽과 장비 쪽 양쪽으로 돌리는 [장비 구성과 Lot 흐름](#장비-구성과-lot-흐름)도 있다.

## 구성

| 폴더 | 내용 |
|---|---|
| `SecsGem/` | 라이브러리 (의존성: log4net 3.3.1) |
| `SecsGem.Simulation/` | 표(`EquipmentModel`)에 적힌 대로 움직이는 GEM 가상 장비(`VirtualEquipment`)·가상 호스트(`VirtualHost`), 표준 메시지 목록(`MessageCatalog`), 시나리오 엔진, 연속 실행, 통신 로그 읽기(`Scenarios/`), 장비의 SV·DV·EC·CEID·알람 목록(`IdList`), 맵 XML(`SubstrateMap`)과 호스트가 두는 S14 오브젝트(`ObjectStore`), 고객사별 프로젝트 폴더(`ProjectFolders`), 장비 구성과 Lot 흐름(`Lots/`) — 시뮬레이터, 회귀 테스트, SECS-GEM_Host, SECS-GEM_Client가 쓴다 |
| `SecsGem.Tests/` | 회귀 테스트 검사 모음(`SelfTest.cs`와 `SelfTest.Equipment.cs`, `SelfTest.Lists.cs`, `SelfTest.Suites.cs`, `SelfTest.Logs.cs`, `SelfTest.Projects.cs`, `SelfTest.Maps.cs`, `SelfTest.Lots.cs`) — 코덱, SML 파서, 손으로 만든 HSMS 프레임과의 바이트 비교, 타이머, 재접속, 표준 메시지 전부 보내기, GEM 동작, 표로 적은 가상 장비, 장비의 목록, 시나리오 실행과 편집, 연속 실행, 통신 로그 읽기, 프로젝트, 맵, 장비 구성과 Lot 흐름 |
| `SecsGem.SelfTest/` | 회귀 테스트 콘솔 실행기 — 실패가 있으면 종료 코드 1 |
| `SecsGem.Simulator/` | WPF 시뮬레이터 (MVVM + DI) — **회귀 테스트** 탭(같은 검사를 화면으로)과 **시뮬레이터** 탭(Host·Equipment 역할로 표준 메시지 주고받기) |

## 개발 흐름

1. **기능을 고쳤으면** 회귀 테스트로 기존 기능이 그대로인지 확인한다: 시뮬레이터의 회귀 테스트 탭에서 **전체 실행**, 또는 콘솔에서 `dotnet run --project SecsGem.SelfTest`.
2. **기능을 새로 넣었으면** 시뮬레이터 탭에서 실제로 메시지를 주고받으며 눈으로 확인한다.
3. 확인한 새 기능은 `SecsGem.Tests/SelfTest.cs`에 검사로 남긴다. 그다음부터는 1번이 그 기능도 지켜 준다.

## 사용법

다른 프로젝트에서 `<ProjectReference Include="..\SecsGem\SecsGem.csproj" />`로 참조한다. SECS-GEM_Host·SECS-GEM_Client 프로그램은 `..\..\..\SECS-GEM_Library\SecsGem\SecsGem.csproj`로 참조하므로(시나리오 엔진·메시지 목록·Lot 흐름 때문에 `SecsGem.Simulation`도) 세 저장소를 같은 상위 폴더에 받는다.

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
- T3 초과는 `TimeoutException`, 미연결·끊김·거절은 `SecsException`. 설비가 회신 대신 S9F1·F3·F5·F7·F11을 보내면 T3를 기다리지 않고 바로 끝나고, `ErrorReport`가 그 S9이다.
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

- 메시지: `S1F3`(Stream 0~127, Function 0~255), W-bit면 `W`. `S1F3W`처럼 붙여 써도 된다. 본문 아이템은 없어도 되고, 끝의 `.`은 생략할 수 있다.
- 포맷 이름은 대소문자를 가리지 않는다: `L B BOOLEAN A J C2 I1 I2 I4 I8 U1 U2 U4 U8 F4 F8`. 다른 도구가 쓰는 이름도 읽는다: `BL`과 `BOOL`(BOOLEAN), `LIST`, `ASCII`, `BINARY`, `INT4`, `UINT4`, `FLOAT8` 등. 쓸 때는 앞의 이름으로 쓴다: `<BL T>`는 `<BOOLEAN T>`가 된다.
- `[n]`은 생략할 수 있고, 쓰면 실제 개수와 맞아야 한다. 글자(A, J, C2)의 개수는 따지지 않는다: 글자만 고치고 개수는 그대로 둔 SML이 흔하다.
- 숫자는 10진수나 `0x` 16진수(`<I1 0xFF>`는 -1), 실수는 `1.5`, `-1e3`. BOOLEAN은 `T F TRUE FALSE 0 1`.
- 문자열은 `"따옴표"` 문자열과 `0x0D` 같은 문자 코드를 이어 쓴다: `<A "line1" 0x0D 0x0A "line2">`. A는 1글자가 1바이트(0x00~0xFF), J는 JIS-8(1바이트, 반각 가타카나 `ｱ` = 0xB1)이다.
- 한글처럼 1바이트에 안 들어가는 글자는 C2로 쓴다: `<C2 "한글">`(앞 2바이트 문자 집합 코드 1 = UCS-2, 그 뒤 UTF-16BE). `GetString()`은 문자 집합 1 UCS-2, 2 UTF-8, 3 ASCII, 4 ISO 8859-1을 읽는다. 그 밖의 문자 집합이거나 UCS-2가 아닌 C2는 바이트 그대로 쓰고 읽는다: `<C2 0x00 0x02 0xED 0x95 0x9C>`.
- XML처럼 따옴표가 많은 글자는 따옴표와 줄바꿈까지 그대로 쓰고 읽는다: `<A [114] "<?xml version="1.0"?><MapData ...>...</MapData>">`. 끝은 XML이 닫힌 곳이나 적힌 글자 수로 안다.
- 틀리면 `FormatException`이고, 메시지에 줄·칸 번호가 들어 있다.

장비 드라이버의 로그에 흔한 모양도 그대로 읽는다: 이름에 붙은 W, 이름 아래의 `_` 줄, 개수 뒤에서 바로 닫고 자식을 그 뒤에 쓰는 목록.

```text
S14F1W
_
<L [2]>
  <A [8] "StripMap">
  <L [1]>
    <A [12] "STRIP-000001">
```

시각과 방향이 붙은 로그 한 토막(`23:06:50:166: [0] S14F1W Primary outgoing len=90 tkx=256`부터 본문 끝까지)은 `SecsGem.Simulation`의 `CommLog.ReadMessage`가 읽는다. 시뮬레이터, SECS-GEM_Host, SECS-GEM_Client에서 SML을 적는 칸은 모두 이것으로 읽으므로 로그에서 복사해 붙이면 된다.

## 시뮬레이터

```powershell
dotnet run --project SecsGem.Simulator
```

창에는 탭이 두 개 있다: **회귀 테스트**(아래 [회귀 테스트](#회귀-테스트) 참고)와 **시뮬레이터**. 아래는 시뮬레이터 탭 사용법이다.

1. 역할(Host/Equipment), 모드(Active/Passive), IP, Port, Device ID를 고르고 **시작**. 보통 Host는 Active, Equipment는 Passive다. Passive의 IP는 접속을 받을 내 IP다(`0.0.0.0` = 모든 네트워크).
2. 왼쪽 **표준 메시지** 목록에서 보낼 메시지를 고른다. 지금 역할이 보내는 메시지만 스트림별로 나오고, 검색 칸에 `S7`, `Trace`, `알람`처럼 SxFy·이름·설명으로 찾는다. 고르면 목록 아래에 설명(무엇을 하고 무엇으로 회신받는지)이 나오고 가운데 창에 SML이 채워진다.
3. SML을 그대로 또는 고쳐서 **보내기**. 목록에 없는 메시지도 직접 쓰면 된다. W-bit 메시지는 회신을 T3까지 기다린다.
4. 오른쪽 로그에는 라이브러리 로그가 그대로 나온다: 연결 상태, 주고받은 메시지의 SML(SEND/RECV, 같은 SystemBytes끼리 짝), 오류.

받은 메시지에는 역할에 따라 가상 장비나 가상 호스트가 회신한다(**자동 회신**, 기본 켜짐).

- **Equipment 역할 = [가상 장비](#시뮬레이터의-장비)**: 표준 메시지 목록의 Host → Equipment 메시지 전부에 회신한다. 연결되면 S1F13으로 통신을 확립하고(COMMACK 0을 받을 때까지 EC 201초마다 다시), 그 뒤 상태가 바뀔 때 S6F11·S5F1·S6F1을 스스로 보낸다. 아래 **가상 장비** 칸에 통신·제어·공정 상태와 알람, 트레이스, 리포트, PP가 나오고, 알람 **발생**/**해제**와 이벤트 **보고** 버튼으로 장비 쪽 보고를 일으킨다.
- **Host 역할 = 가상 호스트**: S1F1(빈 `<L>`), S1F13(COMMACK 0), S2F17(지금 시각), S5F1·S6F1·S6F11·S7F1(0), S7F3(PP 저장), S7F5(저장한 PP), S10F1(ACKC10 0), S12F1·F3·F5·F9·F15와 S14F1·F3(올린 Map을 두었다가 돌려준다)에 회신한다.

자동 회신이 모르는 W-bit 메시지와 자동 회신을 끈 동안 받은 W-bit 메시지는 "회신 대기"로 표시된다. 같은 Stream의 Function+1 메시지(또는 거절용 F0)를 써서 보내면 그 메시지의 회신으로 간다. 상대의 T3 안에 보내야 하고, 기다리는 메시지는 마지막 1건뿐이다.

PC 한 대에서 시험하려면 시뮬레이터를 두 개 띄워서 하나는 Equipment·Passive, 하나는 Host·Active로 같은 Port에서 시작한다.

### 구조 (MVVM + DI)

패키지: CommunityToolkit.Mvvm 8.4.2, Microsoft.Extensions.DependencyInjection 8.0.1.

| 위치 | 내용 |
|---|---|
| `App.xaml.cs` | 구성 루트: `Dispatcher`, 회귀 테스트 목록(`SelfTest.All`), 표준 메시지 목록, 뷰모델, 창, 로그 어펜더를 컨테이너에 싱글턴으로 등록하고 `MainWindow`를 꺼내 띄운다. 객체는 모두 생성자로 받는다 |
| `ViewModels/` | `MainViewModel` → `TestsViewModel`(회귀 테스트 탭, 섹션은 `TestSectionViewModel`)과 `SimulatorViewModel`(시뮬레이터 탭). 속성은 `[ObservableProperty]`, 버튼은 `[RelayCommand]`(실행 가능 여부 포함) |
| `Views/` | XAML 바인딩. 코드 비하인드는 `InitializeComponent`뿐이고, `MainWindow`만 닫을 때 연결을 정리한다. 로그 TextBox는 `LogBox.Source` 연결 속성으로 붙인다 |
| `Services/UiLogAppender.cs` | log4net 로그를 탭별 로그로 보낸다 (회귀 테스트가 만든 연결의 로그는 회귀 테스트 탭으로) |

## 표준 메시지

시뮬레이터 목록과 회귀 테스트가 같이 쓰는 목록은 `SecsGem.Simulation/MessageCatalog.cs` 한 곳에 있다. 메시지마다 보내는 쪽, 예제 SML, 설명(본문 구조와 회신 코드)이 있다.

| 스트림 | Host → Equipment | Equipment → Host |
|---|---|---|
| S1 Equipment Status | F1 Are You There, F3 SV 값, F11 SV 이름, F13 통신 확립, F15 OFF-LINE, F17 ON-LINE, F21 DV 이름, F23 CE 이름 | F1, F13 |
| S2 Equipment Control and Diagnostics | F13 EC 값, F15 EC 변경, F17 시계, F23 트레이스 시작, F25 루프백, F29 EC 이름, F31 시계 설정, F33 리포트 정의, F35 이벤트-리포트 연결, F37 이벤트 보고 켜기/끄기, F41 원격 명령, F49 확장 원격 명령 | F17 |
| S5 Exception (Alarm) Reporting | F3 알람 보고 켜기/끄기, F5 알람 목록, F7 켜진 알람 목록 | F1 알람 보고 |
| S6 Data Collection | F15 이벤트 리포트 요청, F19 리포트 요청 | F1 트레이스 데이터, F11 이벤트 보고 |
| S7 Process Program Management | F1 PP 보내도 되나, F3 PP 보내기, F5 PP 요청, F17 PP 삭제, F19 PP 목록, F23 형식 PP 보내기, F25 형식 PP 요청 | F1, F3, F5 |
| S10 Terminal Services | F3 한 줄 표시, F5 여러 줄 표시, F9 브로드캐스트 | F1 터미널 요청 |
| S12 Wafer Mapping (Type 2) | | F1 Map 크기 보내기, F3 Map 크기 요청, F5 Map 보내도 되나, F9 Map 보내기, F15 Map 요청 |
| S14 Object Services (E39) | F1 속성 읽기, F3 속성 쓰기, F5 종류 목록, F7 속성 이름, F9 생성, F11 삭제 | F1 맵 요청, F3 맵 올리기 (StripMap) |

- 시뮬레이터의 장비는 본문 형식이 틀리면(아이템 수·포맷·범위) SxF0으로 거절한다. 다른 가상 장비는 S9F7이고, `AbortsBadBody`를 켜면 SxF0이다. OFF-LINE에서는 S1F13·S1F17 말고 전부 SxF0이다.
- 메시지 추가: `MessageCatalog.All`에 한 줄 넣고 가상 장비(`VirtualEquipment.Respond`)나 가상 호스트에 회신을 만든다. 회귀 테스트의 catalog 섹션이 목록 전부를 보내 SxF(y+1) 회신을 확인하므로, 회신을 빠뜨리면 그 섹션이 실패한다.
- 회신은 시뮬레이터가 스스로 만들지만, 맵을 싣는 S14F2와 S14F4는 사람이 만들어 쓰므로 보기가 `MessageCatalog.Replies`에 있다.

## 가상 장비

`VirtualEquipment`는 `EquipmentModel`에 적힌 대로 움직이는 GEM 장비다(`SecsGem.Simulation/`). 장비 사양서에 있는 것을 표로 적으면 호스트에는 그 장비처럼 보인다. SECS-GEM_Client에서는 **장비** 화면에서 적고, 프로젝트의 `equipments` 폴더에 장비마다 JSON 파일 하나로 저장한다.

| 표 | 적는 것 | 메시지 |
|---|---|---|
| 연결과 이름 | HSMS 연결, MDLN, SOFTREV, ID 형식, 켰을 때의 Control State | S1F2, S1F13, S1F14 |
| 변수 `VariableModel` | SV, DV, EC의 VID, 이름, 형식, 처음 값, 단위, EC의 범위와 기본값. 시각이나 Control State처럼 장비가 스스로 채우는 값은 쓰임(`VariableUse`)으로 고르고, 숫자는 읽을 때마다 조금씩 흔들리게 할 수 있다 | S1F3, S1F11, S1F21, S2F13, S2F15, S2F23, S2F29 |
| 리포트 `ReportSetting`, 이벤트 `EventModel` | 호스트가 정하기 전에 싣는 리포트와, 이벤트가 저절로 나는 때(Control State, 알람, 레시피, 고른 변수가 바뀔 때) | S6F11, S6F15, S6F19, S1F23, S2F33, S2F35, S2F37 |
| 알람 `AlarmModel` | ALID, ALTX, 분류 | S5F1, S5F3, S5F5, S5F7 |
| 원격 명령 `CommandModel` | 받는 CPNAME, 하는 일(작업 시작, 일시 정지, 그만두기, 레시피 고르기)과 차례로 할 단계: 기다리기, 값 넣기, 이벤트 보내기, 알람 발생과 해제, 메시지 보내기(S14F1 등), 되풀이 | S2F41, S2F49 |
| 레시피 `RecipeModel` | PPID와 본문 | S7F1~F25 |
| 정해진 회신 `ReplyRule` | 받은 메시지마다 보낼 회신(SML)과 기다리는 시간. 고객사만의 메시지에 답하거나, 거절과 늦은 회신과 무응답에 호스트가 어떻게 하는지 볼 때 쓴다 | 정한 메시지 |

- **통신과 Control State (SEMI E30)**: 연결되면 S1F13을 COMMACK 0이 올 때까지 다시 보낸다. 통신이 확립되기 전에는 S1F13, OFF-LINE에서는 S1F13과 S1F17 말고 모두 SxF0으로 거절한다. 장비에서 ON-LINE을 누르면 S1F1을 보내 호스트의 S1F2를 기다린다. 장비에서 OFF-LINE으로 한 것은 호스트가 되돌릴 수 없고(ONLACK 1), LOCAL이면 원격 명령을 HCACK 2로 거절한다.
- **단계의 값**: `{LOTID}`는 명령의 파라미터, `{10}`이나 `{WaferCount}`는 변수의 지금 값, `{8:0.0}`은 그 모양의 숫자이고, `={10}+1`처럼 `=`로 시작하면 계산한다. 메시지를 보낸 단계의 뒤에서는 `{2.1}`처럼 점이 있는 번호가 그 회신의 항목이다.
- **표 가져오기**: `Add(IdList.Parse(...))`가 엑셀에서 복사한 사양서의 표나 SECS-GEM_Host가 실제 장비에서 읽어 내보낸 CSV를 넣는다. 이미 있는 ID면 표에 있는 칸만 바꾼다.
- **고치기**: `Problems()`가 잘못 적은 것을 켜기 전에 알린다. 연결한 채로 `Load`에 고친 모델을 주면 고치지 않은 것은 지금 값과 호스트가 정한 리포트가 그대로 있다. `Reset`은 전원을 껐다 켠 것처럼 모두 처음 상태로 한다.
- **시작하는 모델**: SECS-GEM_Host의 견본 시나리오를 그대로 돌려 볼 수 있는 `Sample()`, 시각과 Control State만 있는 `Blank()`, 장비 구성에 적힌 장비를 대신하는 `From(setting, line)`, 아래에 있는 `Simulator()`.
- **상태**는 메모리에만 있다. 연결이 끊겼다 다시 붙어도 남고, 프로그램을 끄면 없어진다.

```csharp
var model = EquipmentModel.Blank(); // 시각과 Control State만 있다. 견본은 EquipmentModel.Sample()
model.Name = "SAW";
model.Add(IdList.Parse(File.ReadAllText("svid.csv"))); // 사양서의 표나, 실제 장비에서 읽은 목록
model.Variables.Add(new() { Vid = 500, Name = "LotID" });
model.Reports.Add(new() { Rptid = 1, Vids = "500, 100" });
model.Events.Add(new() { Ceid = 1000, Name = "LotEnd", Rptids = "1" });
model.Commands.Add(new()
{
    Name = "START", Params = "LOTID", Effect = CommandEffect.Start,
    Steps =
    {
        new() { Action = EquipmentAction.Set, Target = 500, Value = "{LOTID}" },
        new() { Action = EquipmentAction.Wait, Value = "3" },
        new() { Action = EquipmentAction.Report, Target = 1000 },
    },
});
if (model.Problems() is { Count: > 0 } problems) throw new InvalidOperationException(string.Join("\n", problems));

var connection = new HsmsConnection(new HsmsOptions { Mode = HsmsMode.Passive, IpAddress = "0.0.0.0", Port = 5000, IsEquipment = true });
using var equipment = new VirtualEquipment(connection, model);
connection.PrimaryMessageReceived += async (_, e) =>
{
    if (!await equipment.HandleAsync(e)) await connection.SendAsync(VirtualEquipment.Refuse(e)); // 모르는 메시지: S9F5나 S9F3
};
connection.Start();
```

### 시뮬레이터의 장비

모델을 주지 않은 `VirtualEquipment`이고 시뮬레이터와 회귀 테스트가 쓴다. 가진 ID와 값은 아래가 전부다. 시뮬레이터에서 정지 → 시작하면 처음 값으로 돌아간다. SECS-GEM_Client의 "견본"은 여기에 Kerf 검사(CEID 8)와 처음부터 연결된 리포트 등을 더한 것이다.

**변수** (S1F3·S1F11·S1F21, 리포트의 VID)

| ID | 이름 | 값 |
|---|---|---|
| 1 | Clock | A, EC 200 형식의 지금 시각 (S2F31로 맞춘다) |
| 2 | ControlState | U1 5 = ONLINE REMOTE, 3 = HOST OFF-LINE |
| 3 | ProcessState | U1 1 = IDLE, 2 = EXECUTING, 3 = PAUSED |
| 4 | PPExecName | A, 선택된 PP (처음 PP001) |
| 5 / 6 / 7 | AlarmsEnabled / AlarmsSet / EventsEnabled | `<L <U4>...>` |
| 8 | ChamberTemperature | F4 degC, EC 202 ± 0.5 |
| 9 | ChamberPressure | F4 Torr, IDLE 760, 그 밖 0.05 |
| 10 | WaferCount | U4, 공정이 끝날 때마다 +1 |
| 100 (DV) | PPChangeName | A, 바뀐 PP |
| 101 (DV) | PPChangeStatus | U1 1 = 생성, 2 = 수정, 3 = 삭제 |
| 102 (DV) | AlarmID | U4, 발생·해제된 알람 |

**장비 상수** (S2F13·S2F15·S2F29)

| ID | 이름 | 포맷 | 범위 | 처음 값 |
|---|---|---|---|---|
| 200 | TimeFormat | U1 | 0~1 | 1 (0 = `YYMMDDhhmmss`, 1 = `YYYYMMDDhhmmsscc`) |
| 201 | EstablishCommunicationsTimeout | U2 | 1~120 | 10 s |
| 202 | TemperatureSetpoint | F4 | 0~400 | 25 degC |
| 203 | ProcessTime | U4 | 1~3600 | 5 s |

**수집 이벤트** (S6F11은 S2F35로 연결한 리포트만 싣는다. 처음에는 모든 이벤트가 켜져 있고 연결된 리포트는 없다)

| CEID | 이름 | 보고 시점 | 유효한 DV |
|---|---|---|---|
| 300 | ControlStateRemote | S1F17로 온라인이 될 때 | |
| 310~315 | ProcessStarted, Paused, Resumed, Stopped, Aborted, Completed | 원격 명령, 공정 끝 | |
| 320 | PPSelected | PP-SELECT | |
| 321 | ProcessProgramChanged | S7F3 저장, S7F17 삭제 | 100, 101 |
| 330 / 331 | AlarmSet / AlarmCleared | 알람 발생 / 해제 | 102 |

**알람** (처음에는 모두 보고 켜짐. ALCD = 발생이면 0x80 + 분류)

| ALID | 이름 | 분류 |
|---|---|---|
| 1 | Chamber temperature high | 4 공정 파라미터 오류 |
| 2 | Vacuum pump failure | 5 복구 불가 오류 |
| 3 | Door open | 1 인명 안전 |

**원격 명령** (S2F41·S2F49, HCACK 1 = 없는 명령, 2 = 지금은 불가, 5 = 이미 그 상태)

| 명령 | 될 때 | 회신 → 이벤트 |
|---|---|---|
| START | IDLE | 4 → 310, EC 203초 뒤 315 (WaferCount +1, 일시 정지한 시간은 빼고 센다) |
| PAUSE / RESUME | EXECUTING / PAUSED | 0 → 311 / 312 |
| STOP / ABORT | EXECUTING, PAUSED | 0 → 313 / 314 |
| PP-SELECT (파라미터 `PPID`) | IDLE | 0 → 320. 없는 PPID·파라미터 오류는 3 |

**PP와 오브젝트**

- PP: `PP001`(A, `STEP1 TEMP=25 TIME=60;STEP2 TEMP=30 TIME=120`), `PP002`(B `01 02 03 04`). S7F3의 PPBODY는 SEMI E5대로 B·A·정수 배열(I1~I8, U1~U8)만 받고, 그 밖(L, BOOLEAN, J, F4, F8)은 S7F0으로 거절한다(가상 호스트도 같다). 공정이 도는 동안(EXECUTING·PAUSED) 그 PP는 덮어쓰거나 지울 수 없다(ACKC7 1).
- S14 오브젝트(OBJSPEC `""`): Carrier `CARRIER-01`·`CARRIER-02`(Capacity, SubstrateCount, LocationID, **Usage**), Substrate `W01`~`W03`(**LotID**, SubstState, SubstProcState), ControlJob(S14F9로 만든다, **ProcessOrderMgmt**). 모든 종류에 ObjID·ObjType이 있다. 굵은 속성만 S14F3으로 바꿀 수 있다(그 밖은 ERRCODE 5).

## 시나리오 엔진

`SecsGem.Simulation/Scenarios/`. 흐름도로 그린 시나리오를 HSMS 연결 하나로 실행하고, 단계마다 판정 근거(조건, 실제값, 기준값, 차이)와 통신 로그를 `RunRecord`에 남긴다. 역할이 Host면 명령을 보내고 이벤트를 받고, Equipment면 명령에 회신하고 이벤트를 보내는 모의 장비가 된다.

| 단계 | 하는 일 | 경로 |
|---|---|---|
| 메시지 송신 | 메시지 설정(`MessagePreset`)에 {변수}를 채워 보낸다. 홀수 Function은 보내고 다음으로(W 회신은 뒤의 수신 대기가 받는다), 짝수 Function은 잡아 둔 1차 메시지에 회신 | 성공 → 다음, 보내기 실패 → 실패 |
| 수신 대기 | SxFy와 조건(AND/OR)에 맞는 메시지를 기다리고 항목 값을 변수에 넣는다 | 맞음 → 다음, 시간 초과·T3·SxF0·S9·조건 틀림 → 실패 |
| IF 조건 | 변수·항목 비교 (둘 다 숫자면 숫자로) | 참 → 다음, 거짓 → 거짓 경로 |
| 지연 · 변수 설정 | 쉬기 · 값 넣기 (`= {Count} + 1`은 계산) | 다음 |
| 종료 | PASS / FAIL | |

- 값 자리: `{LotId}` 변수, `{3.1.2.3}` 이 수신 단계가 받은 메시지의 항목(1부터, 점으로 L 안으로, `{0}`은 본문 전체), `{03:3.1.2.3}` 03단계 메시지의 항목. 회신을 보내는 단계의 메시지 설정에서 `{3.1}`은 회신할 메시지의 항목이다. 항목에 맵 XML이 들어 있으면 `{1.1.2.1.2.Good}`처럼 [맵의 값](#맵-주고받기-s14-e142와-g85)을 쓴다.
- 시나리오에 짝수 Function 송신 단계(예: S6F12)가 있으면 그 1차 메시지(S6F11 W)는 기다리는 수신 단계의 조건에 맞을 때 시나리오가 회신하려고 잡아 둔다. 나머지는 기본 회신(생성자에 넘긴 함수)이 바로 답하고, 끝날 때 회신 못 한 것도 기본 회신으로 답한다.
- FAIL로 끝나면 마지막으로 실패·거짓 경로를 탄 단계가 문제 단계다. 한 단계(`StepMode`)·중단점은 단계 앞에서 멈추고 `Resume`으로 잇고, `Stop`은 중지로 끝낸다.
- 회신 코드는 `ReplyCode`가 뜻을 붙여 로그와 판정에 쓴다 (예: `HCACK 2 (지금은 할 수 없음)`).
- 흐름도 편집은 `ScenarioEdit`: 단계를 넣기, 옮기기, 지우기, 복사, 붙여넣기 하면 앞뒤 선을 잇고 번호를 흐름 순서대로 다시 매기며 `{03:3.1.2.3}`의 번호도 함께 고친다. 번호가 바뀌어도 같은 단계는 `ScenarioStep.Key`로 찾는다.
- 실행 전 검사 `ScenarioCheck.Problems`, 저장 형식 `ScenarioJson`(enum 이름, 기본값 생략, 한글 그대로).
- 두 메시지의 다른 항목은 `ScenarioText.Differences`가 경로와 함께 준다. SECS-GEM_Host의 실행 이력이 두 실행을 견줄 때 쓴다.
- `MessagePreset.AutoReply`를 켠 회신 설정은 시나리오가 직접 회신하지 않는 메시지에 표준 회신 대신 쓴다. 값에 `{2.1}`을 쓰면 받은 메시지의 그 항목이 들어간다. 고르고 보내는 것은 프로그램이 한다(SECS-GEM_Host의 `SecsSession`).
- `ScenarioImport.Fit`은 다른 프로젝트의 시나리오를 거기서 쓰는 메시지와 함께 가져온다. 이름이 같고 내용이 다른 메시지에는 번호를 붙이고 단계가 가리키는 이름도 고친다.

```csharp
var runner = new ScenarioRunner(connection, scenario, name => presets.GetValueOrDefault(name), DefaultReplyAsync);
connection.PrimaryMessageReceived += (_, e) => runner.Receive(e); // 실행하는 동안 받은 1차 메시지
RunRecord record = await runner.RunAsync();                        // record.Outcome, ProblemStep, Summary, Steps[i].Judgements
```

### 연속 실행과 GEM 기본 점검

`Suite`는 시나리오 여러 개를 순서대로 돌린다. 몇 번 반복할지, 시나리오 사이에 몇 초 쉴지, FAIL이면 멈출지를 정하고, 줄마다 변수의 처음 값을 바꿔 쓸 수 있어서 같은 시나리오를 값만 달리해 여러 번 넣을 수 있다. 결과는 `SuiteRecord` 하나이고, 시나리오마다 결과와 문제 단계, 실행 이력의 번호가 들어 있다. 중단점은 건너뛴다.

`GemCheck`는 장비의 ID를 몰라도 돌릴 수 있는 시나리오 13개다. SVID와 CEID가 필요하면 장비가 알려 준 목록의 첫 번째 것을 쓴다. 공정과 레시피는 건드리지 않는다.

| 시나리오 | 보내는 것 |
|---|---|
| 01 통신 확립, 02 온라인 전환 | S1F13, S1F1, S1F17 |
| 03 SV, 04 EC, 05 이벤트와 DV 목록 | S1F11, S1F3, S2F29, S2F13, S1F23, S1F21 |
| 06 리포트와 이벤트 연결 | S2F33, S2F35, S2F37 (시험용 리포트 하나를 만들고 지운다) |
| 07 트레이스 | S2F23, S6F1 |
| 08 알람 목록, 09 레시피 목록 | S5F5, S5F7, S7F19 |
| 10 시각과 루프백, 11 단말 표시 | S2F17, S2F25, S10F3 |
| 12 없는 명령 거절, 13 없는 메시지 거절 | S2F41, S1F99 |

장비가 지원하지 않는 기능은 FAIL로 남는다. 고객사가 쓰지 않는 기능이면 그 줄을 뺀다.

### 통신 로그로 시나리오 만들기

`CommLog`는 통신 로그에서 메시지를 읽고, `LogScenario`는 그중 고른 메시지로 시나리오와 메시지 설정을 만든다. 다른 현장의 로그를 손으로 옮기지 않고 시험에 쓰려는 것이다. SECS-GEM_Host에서는 시나리오 화면의 **로그에서**이다.

- 이 라이브러리의 로그와, 본문을 SML로 쓰는 다른 프로그램의 로그를 읽는다. 메시지 이름은 `S6F11 W`, `'S6F11'W`, `S06F11 (W)`, `Stream=6 Function=11`을, 방향은 `SEND` `RECV`, `-->` `<--`, `EQ>>HOST`, `송신` `수신`을 알아본다. 본문은 `<L [2]`와 `<L,2`, 개수 뒤에서 닫는 `<L [2]>`, 항목 이름이나 줄마다 시각이 붙은 것도 읽는다. SECS-GEM_Host의 통신 로그 창에서 저장한 파일도 된다.
- 회신은 System Bytes나 트랜잭션 번호(`tkx=256`)로 짝을 맞추고, 없으면 먼저 보낸 것부터 맞춘다. 읽지 못한 본문은 까닭과 줄 번호를 알리고 다음 메시지부터 계속 읽는다.
- 이쪽이 보낸 메시지는 송신과 회신 확인이 되고, 상대가 보낸 메시지는 CEID, RCMD, ALID가 같은 것을 기다리는 단계가 된다. 기다리는 시간은 로그에서 걸린 시간으로 정한다. 같은 로그로 호스트 쪽도 장비 쪽도 만들 수 있다.
- 원격 명령의 파라미터, PPID, S14의 OBJID(Strip ID)는 변수가 된다. 다른 메시지에 같은 값이 있으면 그 변수와 견주므로 LOTID를 바꿔 실행해도 된다.
- 로그도 실행 기록(`LogScenario.Record`, 결과는 `Logged`)으로 남아서, 시험한 결과를 항목마다 로그와 비교할 수 있다.
- `LogScenario.Doubt`는 정상 흐름이 아니거나 다시 실행할 때 오지 않을 메시지(회신 없음, 거절, 알람, 트레이스, 연결할 때 오는 S1F13 등)를 까닭과 함께 알려 준다. 화면에서는 그런 줄이 처음에 체크되어 있지 않다.

```csharp
var log = CommLog.Read(new[] { File.ReadAllText("site.log") });
var writer = CommLog.GuessWriter(log.Primaries) ?? ScenarioRole.Host; // 로그를 쓴 쪽
var normal = log.Primaries.Where(m => LogScenario.Doubt(m, ScenarioRole.Host, writer).Length == 0).ToList();
var made = new LogScenario("현장 로그", ScenarioRole.Host, writer, normal, DefaultReply, log.EventNames, DateTime.Today);
// made.Scenario, made.Messages(메시지 설정), made.Record(로그를 같은 단계로 옮긴 실행 기록)
```

## 맵 주고받기 (S14, E142와 G85)

장비가 S14F1로 Strip의 맵을 물으면 호스트가 S14F2로 보내고, 작업한 맵은 장비가 S14F3으로 올린다. 이 절차가 SEMI G84다. 오브젝트의 종류는 `StripMap`이고, 맵은 `MapData` 속성에 글자로 든 XML이다. XML의 형식은 E142나 G85다.

| 클래스 | 하는 일 |
|---|---|
| `SubstrateMap` | 맵 XML 하나: 읽기, 새로 만들기, 칸에 Bin 넣기, 크기와 형식 바꾸기, 맞지 않는 것 찾기(`Problems`), 두 맵의 다른 칸 찾기(`Differences`). 읽은 XML에서 고친 곳만 바꾸므로 다루지 않는 부분은 그대로 남는다 |
| `ObjectStore` | 호스트가 두는 오브젝트. S14F3으로 받은 맵을 두었다가 S14F1에 돌려준다. 없는 ID면 OBJACK 1, ERRCODE 3이다. 가상 호스트와 SECS-GEM_Host의 표준 회신이 쓴다 |

```csharp
var map = SubstrateMap.Create(MapFormat.E142, "Integer2", "Strip", "STRIP-000001", rows: 5, columns: 20); // 모두 양품
map.SetBin("0002", "0002", "Fail", "Chipping");
map.Fill(0, 3, 0, 4, "0002");   // 1행 4열과 5열을 불량으로
Console.WriteLine(map.Summary); // E142 맵 5행 x 20열, 양품 98/100

var reply = new SecsMessage(14, 2, false, Item.L(
    Item.L(Item.L(Item.A(map.Id), Item.L(Item.L(Item.A("MapData"), Item.A(map.ToString()))))),
    Item.L(Item.U1(0), Item.L())));
int? good = SubstrateMap.In(reply.Item)[0].Good; // 98: 받은 메시지에서 다시 읽기
```

시나리오의 조건과 변수에는 맵의 값을 항목처럼 쓴다. S14F2의 맵은 `{1.1.2.1.2}`, S14F3의 맵은 `{4.1.2}`에 있다.

| 값 | 뜻 |
|---|---|
| `{1.1.2.1.2.Good}` | 양품의 수 (판정이 Pass인 Bin의 칸) |
| `.Units`, `.Rows`, `.Columns` | 빈 자리를 뺀 칸의 수, 행과 열 |
| `.Bin(0002)` | 그 Bin의 칸 수. 맵에 없는 Bin이면 0 |
| `.Id`, `.Type` | SubstrateId와 종류(Strip, Wafer 등) |

- **호스트 쪽**: S14F2의 메시지 설정에서 OBJID와 맵의 ID를 `{3.1}`로 두면 장비가 물은 Strip의 맵이 된다. SECS-GEM_Host에서는 **메시지** 화면에서 표준 메시지 `S14F2 GetAttr Data, StripMap E142`(또는 G85)를 고르고, 값 칸의 단추로 맵 창을 열어 칸을 고친다. 고객사가 준 XML 파일을 열거나, 로그에서 복사한 S14F2를 붙여 넣어도 된다. 새 프로젝트의 **스트립 맵** 시나리오가 보기다.
- **장비 쪽**: SECS-GEM_Client의 원격 명령에 [메시지 보내기 (SML)] 단계로 S14F1을 넣고, 뒤의 단계에서 `{1.1.2.1.2.Good}` 같은 회신의 값을 변수에 넣거나 이벤트에 싣는다. Host를 Equipment 역할로 열고 시나리오로 해도 된다.

## 장비의 목록과 기준 비교

`SecsGem.Simulation/IdList.cs`. 장비에 물어서 SV(S1F11, S1F3), DV(S1F21), EC(S2F29, S2F13), CEID와 딸린 VID(S1F23), 알람(S5F5)의 목록과 값을 받고, 고객사가 준 표(CSV, 엑셀에서 복사한 글자)와 견준다. 장비에 없는 ID, 이름, 단위, 형식, EC의 값과 범위, 딸린 VID가 다른 것, 최소와 최대를 벗어난 EC 값을 찾고, 기준에 없는 ID도 알린다. 표의 열은 이름으로 알아본다(`SVID`, `SV_NAME`, `ID`, `이름` 등).

```csharp
var list = new IdList();
await list.ReadAsync(host);                       // 목록. 답하지 않은 것은 list.Problems
await list.ReadValuesAsync(host, list.Rows);      // SV와 EC의 지금 값
foreach (var check in list.Check(IdList.Parse(File.ReadAllText("customer.csv"))).Where(c => c.Passed == false))
    Console.WriteLine($"{check.Row.Kind} {check.Row.Id}: {check.Note}");
```

목록을 주지 않는 장비(S1F0, S9F5)에는 ID를 적어서 묻는다. `ParseIds`는 적은 글(한 줄에 하나나 쉼표로, `10-20`은 그 사이 모두, 100,000개까지)을, `Parse(table, kind)`는 엑셀에서 복사한 표를 읽는다. `CheckValue`는 값을 기대값(`5`, `ON`, `!=0`, `>=10`, `10~20`)과 견준다.

```csharp
var rows = IdList.ParseIds("1-5, 8").Select(id => new IdRow { Kind = IdKind.SV, Id = id }).ToList();
rows[^1].Expected = "20~30";
await new IdList().ReadValuesAsync(host, rows);   // 적은 ID만
foreach (var row in rows) Console.WriteLine($"SV {row.Id}: {row.Value} {IdList.CheckValue(row).Note}");
```

값은 메시지 하나에 100개씩 묻고, `progress`를 주면 답을 받은 줄을 그때마다 알린다. 틀린 ID가 하나만 있어도 S1F3을 통째로 거절하는(S9F7) 장비에는 반씩 나눠 다시 물어서 그 ID만 가려낸다.

SECS-GEM_Host에서는 **SVID / ECID / CEID** 화면이다. [계속 읽기]를 켜면 몇 초마다 값을 다시 읽고, [바뀐 것만]으로 그동안 바뀐 줄만 본다. 그 화면의 [SV, EC 여러 개 확인]은 SVID와 ECID를 여러 개 적어 두고 값을 한 번에, 또는 몇 초마다 읽어서 기대값과 견주는 창이다. `1-10000`처럼 넓게 적고 읽은 뒤 SV만이나 EC만, 장비에 있는 것, 문제가 있는 것, 바뀐 것만 골라 볼 수 있다.

## 프로젝트

`ProjectFolders`는 고객사나 장비마다 따로 두는 폴더들이다. 바탕 폴더(`문서\SECS-GEM_Host`, 또는 `--data`로 준 폴더)가 첫 프로젝트 "기본"이고 나머지는 그 아래 `projects\이름`에 있다. SECS-GEM_Host가 만들고 열며, SECS-GEM_Client는 Host가 마지막으로 연 것을 함께 쓴다.

| 폴더, 파일 | 내용 |
|---|---|
| `messages`, `scenarios`, `suites` | 메시지 설정, 시나리오, 연속 실행 |
| `lines`, `jobs` | 장비 구성, Job |
| `equipments` | SECS-GEM_Client의 가상 장비 |
| `runs`, `suiteruns`, `jobruns` | 실행 결과 |
| `settings.json`, `*.csv` | 역할과 연결, 기준 목록 |

`Create`는 새 프로젝트를 만들면서 다른 프로젝트의 설정과 만든 것을 복사하고(결과는 빼고), `Export`와 `Import`는 프로젝트를 결과까지 zip 하나로 옮긴다. 사내에서 만든 것을 현장 PC로, 현장 결과를 사내로 옮길 때 쓴다.

## 장비 구성과 Lot 흐름

`SecsGem.Simulation/Lots/`. 호스트 없이 장비 프로그램을, 또는 장비 없이 호스트 프로그램을 시험한다. 장비가 몇 대이고 무엇을 어떤 순서로 주고받는지는 코드가 아니라 **장비 구성**(`LineProfile`)이라는 설정에 있다. 장비 사양서를 보고 적어 두면 호스트(`LineHost`)와 가상 장비(`VirtualLine`)가 같은 설정을 그대로 따라 한다. 호스트 쪽은 SECS-GEM_Host의 **장비 설정**과 **Job / Lot** 화면, 장비 쪽은 SECS-GEM_Client의 **Job / Lot** 화면이 쓴다. 일부 장비만 가상으로 두고 나머지 자리에 실제 장비를 붙일 수 있다.

| 설정 | 적는 것 | 메시지 |
|---|---|---|
| 장비 `EquipmentSetting` | 이름, HSMS 연결(`LinkSettings`), DATAID·RPTID·VID·CEID의 형식, 연결하면 보낼 것 | S1F13, S1F17 |
| VID `VariableSetting` | VID, 이름, 형식, 쓰임(`ValueRole`: Lot ID, Strip ID, 판정, 수량 등), 가상 장비가 실을 값 | S6F11의 값 |
| 리포트 `ReportSetting` | RPTID에 싣는 VID들 | S2F33 |
| 이벤트 `EventSetting` | CEID에 연결하는 RPTID들, 켤지 말지 | S2F35, S2F37 |
| 단계 `StepSetting` | 어느 장비가 무엇마다(Lot, Strip, Unit, Tray) 한 번 하는지, CEID 또는 RCMD와 파라미터 | 이벤트 S6F11, 명령 S2F41, Map 받기와 올리기 S12 |

장비와 단계는 몇 개든 더하고 지우고 순서를 바꿀 수 있다. Magazine, Strip, Tray라는 이름도 Cassette, Wafer, Reel처럼 바꿔 부를 수 있다. 잘못 적은 것은 `LineProfile.Problems()`가 연결하기 전에 알리고, 저장은 `ScenarioJson`으로 한다. 견본은 `LineTemplates`에 셋 있고 번호와 이름은 장비 사양서대로 고친다: 장비 둘(SAW + VISION), 장비 하나(PP-SELECT와 START로 시작), 빈 구성.

VID와 이벤트는 손으로 옮겨 적지 않고 장비에 물어서 넣을 수도 있다. `LineHost.ReadNamesAsync`가 S1F11(SV), S1F21(DV), S1F23(이벤트와 딸린 VID)으로 목록을 받고, `ReadFormatsAsync`가 고른 SV의 지금 값(S1F3)에서 형식을 알아내고, `NameList.AddTo`가 고른 것만 표에 더하면서 이벤트에 딸린 VID로 리포트를 만들어 연결한다. 장비의 설정은 바꾸지 않는다. 값의 쓰임, DV의 형식, 단계의 순서는 장비가 알려 주지 않아서 사람이 적는다. SECS-GEM_Host에서는 **장비 설정**의 [장비에서 읽기]다.

호스트는 S6F11의 값을 RPTID로 찾아 읽으므로 리포트의 순서나 VID가 달라도 된다. 쓰임이 있는 값으로 어느 Lot의 이벤트인지 찾고 수량을 맞추며, 쓰임이 없는 값은 기록에 보이기만 한다.

견본 SAW + VISION의 단계:

| 단위 | 단계 |
|---|---|
| Lot 시작 | SAW Magazine ID Read 1001 → 호스트가 LOT_REGISTER(S2F41)를 VISION, SAW 순으로 → SAW Lot Start 1002 |
| Strip마다, SAW | Strip ID Read 1101 → Strip Work Start 1102 → Strip Map Download(S12F3, F15) → SAW Start 1103 → SAW End 1104 → SAW Map Upload(S12F1, F5, F9) |
| Strip마다, VISION | Strip ID Read 2101 → SAW Map Download(S12F3, F15) → Vision P&P Start 2102 → Unit마다 Unit Sorted 2103 → Vision P&P End 2104 → 검사 결과 Map Upload(S12F1, F5, F9) → Strip End 2105 |
| Tray마다, VISION | Tray ID Read 2201 → 가득 차거나 Lot의 Strip이 끝나면 Tray Map Upload(S12F1, F5, F9) → Tray End 2202 |
| Lot 끝 | 모든 Strip을 처리했고 SAW 인계 수량 = OK Tray + NG Tray면 VISION Lot End 2001, 아니면 Lot 보류 |

| 클래스 | 하는 일 |
|---|---|
| `Job`, `Lot` | 시작할 Job: Lot마다 Lot ID, Magazine ID, Strip ID들, 그리고 Recipe와 처음 Map |
| `LineHost` | 호스트. 연결되면 S1F13, S1F17, 이벤트 보고 설정(S2F33, F35, F37)을 하고, 앞 단계가 끝난 명령(S2F41)을 보낸다. 통신 확립이나 ON-LINE 요청이 거절되면 10초마다, 또는 장비가 먼저 말을 걸면 바로 다시 한다. 연결한 채로 고친 설정은 `ApplyAsync`로 다시 보낸다. 일부러 틀리게 답하기는 `HostFault` |
| `NameList` | 장비에 물어서 받은 VID와 이벤트의 목록. 고른 것만 장비의 표에 더한다 |
| `LotTracker`, `LotCommand` | 받은 메시지를 Lot별로 따라가며 단계의 순서, ID, 수량이 다르면 문제로 남긴다. 결과는 `JobRecord` |
| `MapServer`, `StripMap` | S12 Type 2의 회신과 Map |
| `VirtualLine` | 가상 장비들. 단계 목록대로 보고하고 명령과 Map을 받는다. 단계를 빠뜨리거나 Unit을 잃어버리기는 `SkipStep`과 `LineFault` |

**한 Job에 여러 Lot.** Job은 호스트가 Lot을 묶어 세는 단위일 뿐이고 장비는 모른다. 장비에는 Lot마다 명령을 따로 보내고, Lot은 Magazine이 읽히는 순서대로 시작한다. Lot이 모두 끝나면 Job이 끝난다.

**앞 Lot이 도는 중에 다음 Lot.** 호스트는 "지금 Lot" 하나를 두지 않는다. Lot마다 상태를 따로 두고, 메시지에 실린 Strip ID, Tray ID, Lot ID로 주인 Lot을 찾는다. 그래서 앞 장비가 둘째 Lot을 다루는 동안 뒤 장비가 첫 Lot을 다뤄도 섞이지 않는다.

- 명령: 다음 Magazine이 읽히면 앞 Lot이 돌고 있어도 바로 등록한다. 장비가 HCACK 2(지금은 할 수 없음)로 거절하면 10초마다 다시 보낸다. 그 밖의 거절이면 멈추고, Magazine을 다시 읽거나 `Push`를 부르면 다시 보낸다.
- 섞임: 앞 Lot을 끝내지 않은 장비가 다음 Lot을 시작하거나, 앞 Lot의 Strip을 남기고 넘어가거나, 다른 Lot의 Tray에 담으면 문제로 남긴다.
- 수량: 넘겨받은 수량과 Tray 합계는 Lot마다 맞춘다. Map도 Unit도 없는 흐름이면 장비가 보고한 수량을 그대로 적는다.

S2F41의 CPVAL에는 L이 없어서(SEMI E5) {STRIP_IDS}는 쉼표로 이은 A 하나로 보내고, L로 받는 장비면 그 파라미터의 형식을 L로 바꾼다. 리포트가 장비에 정해져 있으면 `NoReportSetup`을 켜고 정해져 있는 대로 표에 적는다. 요청한 Map이 없으면 빈 L로 답한다.

```csharp
var line = LineTemplates.Single(); // 견본: 장비 하나. 처음부터 적으려면 LineTemplates.Empty()
var eqp = line.Equipments[0];
eqp.Variables.Add(new() { Vid = 3020, Name = "PRESSURE", Format = SecsFormat.F4, Value = "101.3" });
eqp.Reports.Add(new() { Rptid = 10, Vids = "3002, 3003, 3020" });          // S2F33
eqp.Events.Add(new() { Ceid = 1201, Name = "Pump Down", Rptids = "10" });  // S2F35, S2F37
line.Steps.Insert(5, new() { Id = "PumpDown", Equipment = eqp.Name, Title = "Pump Down", Scope = StepScope.Strip, Ceid = 1201 });
if (line.Problems() is { Count: > 0 } problems) throw new InvalidOperationException(string.Join("\n", problems));

var host = new LineHost(line, reply); // reply: 흐름에 없는 1차 메시지(S1F13, S5F1 등)의 회신
host.Finished += record => Console.WriteLine($"{record.Outcome} {record.Summary}");
await host.ConnectAsync();
host.Start(new Job
{
    Name = "JOB-001",
    Line = line.Name,
    Recipe = "RECIPE-01", // PP-SELECT의 {PPID}
    Lots =
    {
        new Lot { LotId = "LOT-001", MagazineId = "MAG-001", StripIds = { "S-001", "S-002" } },
        new Lot { LotId = "LOT-002", MagazineId = "MAG-002", StripIds = { "S-003", "S-004" } },
    },
});
```

## 회귀 테스트

```powershell
dotnet run --project SecsGem.SelfTest
```

- 검사는 `SecsGem.Tests/SelfTest.cs`에 있고, 가상 장비의 표, 목록, 연속 실행, 통신 로그, 프로젝트, 맵, Lot 흐름의 검사는 `SelfTest.*.cs`에 나누어 둔다. 콘솔 실행기와 시뮬레이터의 회귀 테스트 탭이 같은 검사를 돌린다.
- 콘솔은 모두 통과하면 `ALL PASSED`와 종료 코드 0, 실패가 있으면 `N FAILED`와 종료 코드 1로 끝난다.
- 회귀 테스트 탭은 **전체 실행**이나 섹션 앞의 **▶**(그 섹션만)로 돌린다. 끝나면 통과한 섹션은 접히고 실패한 섹션은 펼쳐져 ✘ 표시된 검사가 보인다. 오른쪽 실행 로그는 콘솔 출력과 같다.
- 시뮬레이터 탭이 접속 중이어도 돌릴 수 있다. 검사는 빈 포트를 쓰고, 검사가 만든 연결의 로그는 회귀 테스트 탭에만 나온다.
- 섹션끼리는 독립이다. 한 섹션이 1분을 넘기거나 예상 못 한 예외를 던지면 실패 하나로 보고하고 다음 섹션으로 넘어간다.
- HSMS 바이트 검사는 라이브러리 인코더를 쓰지 않고 손으로 만든 SEMI E37 프레임과 비교한다. 같은 코드끼리만 통신시키면 양쪽이 똑같이 틀려도 통과하기 때문이다.
- **Scenarios** 섹션은 시나리오 실행기를 가상 장비와 붙여 송신·수신 짝짓기, 판정과 분기, 반복, 시간 초과, 장비 역할 시나리오 ↔ 호스트 시나리오(Kerf 0.053 FAIL / 0.046 PASS), 중단점·중지, 실행 전 검사, JSON을 지킨다. 편집 섹션은 흐름도를 고친 뒤의 선과 번호를 본다. 연속 실행 섹션은 GEM 기본 점검을 가상 장비에 돌리고, 일부 메시지에 답하지 않는 장비에서는 그 시나리오만 FAIL인지 본다.
- **Equipment** 섹션 둘은 표에 잘못 적은 것 찾기와 사양서의 표 가져오기, 그리고 통신 확립과 Control State, 명령의 단계, 정해진 회신, 연결한 채로 표 고치기를 본다. 견본 장비는 GEM 기본 점검을 모두 통과해야 한다.
- 통신 로그 섹션 둘은 여러 모양의 로그를 읽는 것과, 가상 장비와 주고받은 로그로 만든 시나리오를 다시 실행하는 것을 본다. 한 로그로 만든 호스트 쪽과 장비 쪽을 서로 붙여도 PASS여야 한다.
- **Maps** 섹션 둘은 여러 모양의 E142와 G85 읽기, 고친 곳만 바뀌는지, 새 맵의 네 가지 코드, 호스트의 보관함과, 맵을 묻고 보내고 올리는 시나리오를 호스트 쪽과 장비 쪽으로 서로 붙여 본다.
- 목록 섹션은 장비의 목록 읽기와 기준 비교를, 프로젝트 섹션은 폴더 만들기, 복사, zip과 시나리오 가져오기를 본다.
- **Lots** 섹션 일곱은 S12 메시지의 구조, 장비 구성의 저장과 잘못 적은 것 찾기, 설정대로 나가는 S2F33, S2F35, S2F37을 본다. 그리고 `LineHost`와 `VirtualLine`을 붙여 Lot 하나의 처음부터 끝, 겹쳐 도는 두 Lot, 장비가 하나이거나 셋인 흐름과 단계를 고친 흐름, 거절과 재시도, 일부러 낸 오류를 알아채는지를 본다. 마지막 섹션은 장비에서 읽은 VID와 이벤트의 목록을 표에 넣는 것과, 목록을 주지 않거나 표준과 다르게 답하는 장비를 본다.
- 스트림·펑션은 두 섹션이 지킨다: **SxFy catalog**는 표준 메시지 전부를 보내는 쪽 역할로 보내 회신이 SxF(y+1)인지, **GEM: virtual equipment behavior**는 회신 값·ACK 코드, 이벤트·알람 보고와 그 순서, 트레이스, 원격 명령에 따른 상태 변화를 본다.

검사 추가: 기존 섹션이면 그 메서드에 `Check(...)` 한 줄, 새 섹션이면 `Checks`에 메서드를 만들고 `SelfTest.All`에 한 줄을 넣는다. 콘솔과 회귀 테스트 탭 양쪽에 바로 나온다.

```csharp
// SelfTest.All에 한 줄
new("S2F41 remote command", c => c.RemoteCommand()),

// Checks 클래스에 메서드 (연결 만들기는 Loopback 섹션, 가상 장비와 붙이기는 GemBehavior 참고)
public async Task RemoteCommand()
{
    var reply = await host.SendAsync(new SecsMessage(2, 41, true, Item.L(Item.A("START"), Item.L())));
    Check(reply?.Name == "S2F42", "S2F41 W -> S2F42");                               // Check(조건, 검사 이름)
    Throws<FormatException>(() => SecsMessage.Parse("S2F41 <X>"), "rejects bad SML"); // 그 예외가 나야 통과
}
```

## 포함하지 않은 것

- 라이브러리: GEM 상태 모델(통신·제어 상태, 이벤트·알람 리포트 관리)은 라이브러리에 없고 가상 장비에 시험용으로만 있다. SECS-I(RS-232), HSMS-GS. C2 문자 집합 5 이상(Shift-JIS, EUC-KR 등)은 글자로 읽지 않고 바이트로 둔다.
- 시나리오 엔진: 단계는 하나씩 차례로 실행한다(병렬 분기, 하위 시나리오 호출 없음). 조건은 글자·숫자 비교와 "포함"만 있다(정규식 없음). GEM 기본 점검은 ID를 U4로 보내므로 다른 형식을 쓰는 장비면 그 메시지 설정의 형식을 바꾼다. 스풀링, 리밋 모니터링, GEM300(E39, E40, E87, E90, E94) 점검은 없다.
- 통신 로그: 꺾쇠가 있는 SML로 적힌 글자 로그만 읽는다. 바이너리 로그, 메시지를 XML이나 JSON으로 적은 로그, 꺾쇠 없는 목록(`L,2`)은 읽지 않는다. 로그로 만든 시나리오에 지연과 실패했을 때의 갈래는 없다.
- 맵(S14): XML 하나에 맵 하나만 다룬다. XML의 첫 줄을 맨 위에 두고 원점과 방향(OriginLocation, AxisDirection, Orientation)대로 돌리지 않는다. 맵을 XML이 아니라 속성 하나하나로 주고받는 장비는 S14F1과 S14F2를 직접 적는다. Job / Lot 화면의 Map은 S12로만 주고받는다.
- Lot 흐름: 같은 일을 나눠 하는 병렬 장비, 여러 장비가 한 연결을 같이 쓰는 설비, CEID 하나를 여러 단계에 쓰기, Lot마다 다른 Recipe, S2F49, Map Type 1(행)·3(좌표), 단계마다의 제한 시간(화면에는 지금 기다리는 단계가 나온다).
- 가상 장비: S3 캐리어 관리(E87), S4, S12 Map(Lot 흐름에만 있다), S16 프로세스 잡(E40), 스풀링(S2F43·S6F23), 리밋 모니터링(S2F45), 멀티 블록 문의(S2F39·S6F5), 상태 저장. 이런 메시지에는 정해진 회신만 할 수 있다. 명령의 단계에 조건 갈래(IF)는 없다.
