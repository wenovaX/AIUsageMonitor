# AI Deck 색상 테마

[개발 가이드](../../DEVELOPMENT.kr.md) · [기본 색상](base.json) · [Mac 색상](mac.json)

앱은 시작할 때와 설정에서 테마 버튼을 누를 때 색상을 적용한다. 현재 선택된 버튼을 다시 눌러도 파일을 다시 읽는다.

1. 공통 색상은 `base.json`에서 읽는다.
2. Mac Catalyst는 `mac.json`의 같은 키를 우선 적용한다.
3. 사용자 데이터 폴더의 `theme.json`이 있으면 해당 모드에서 지정한 키만 바꾼다. 파일을 삭제하고 테마를 다시 선택하면 기본 색상으로 돌아간다.

두 기본 파일은 빌드에 포함된다. 설치한 앱에서 색상을 바꿀 때는 앱 번들 밖의 `userdata/theme.json`을 사용한다. Mac에서는 [배포 방식](../../MAC_PORT.kr.md#저장-및-이전)에 따라 경로가 달라진다.

- Personal은 설정에서 선택한 저장 위치의 `userdata/theme.json`을 읽는다. 기본 위치는 `~/Library/Application Support/AIUsageMonitor/`이다.
- 샌드박스 빌드는 `~/Library/Containers/com.wenovax.aiusagemonitor/Data/Library/Application Support/AIUsageMonitor/userdata/theme.json`을 읽는다.

예를 들어 아래 내용은 라이트 모드의 선택된 중간 잔량과 다크 모드의 일반 텍스트만 변경한다.

```json
{
  "light": { "SelectedGaugeMedium": "#563394" },
  "dark": { "TextPrimary": "#F6F7FB" }
}
```

- UTF-8 JSON, 최대 64 KiB. 색상은 `#RRGGBB` 또는 `#AARRGGBB`로 입력한다. 키는 대소문자를 구분한다.
- 두 모드 중 하나만 작성해도 된다. 지원하지 않는 키나 모드, 중복 키, 잘못된 색상이 있으면 사용자 파일 전체를 무시한다. 설정에서 적용 상태를 확인할 수 있다.
- `GaugeFill*`은 일반 잔량, `SelectedGauge*`는 선택된 잔량과 빈 트랙, `GaugeExhaustedTrack`과 `GaugeResetTrack`은 소진과 초기화 확인 상태다. 글자 색상은 그래프와 독립적으로 지정한다.
- `Plan*Surface`와 `Plan*Text`는 플랜 배경과 글자색이다.
- `Plan*Short`와 `Plan*Long`은 짧은 한도와 긴 한도의 게이지 색상이다. 잔량이 줄면 경고색이 우선한다.
- `*Drawer`와 `*Accent`는 서비스별 상세 패널과 선택 카드에 쓰인다.
- Windows와 Mac의 `CodexLaunch*`와 `AgyLaunch*`는 상세 버튼과 우클릭 메뉴의 그라데이션 및 기호 색상입니다. `AgentLaunchText`는 공통 글자색입니다.
- 색상 외의 글꼴, 여백, 그라데이션 배치와 애니메이션은 XAML 또는 렌더링 코드에서 정의한다. 새 모드를 추가하려면 설정 모델과 테마 선택 UI도 변경해야 한다. macOS 메뉴바는 시스템 색상을 따른다.

기본 팔레트의 키 누락과 주요 대비는 `dotnet run --project tests/Theme.Tests`로 점검한다. 사용자 지정 색상은 자동 보정하지 않는다.
