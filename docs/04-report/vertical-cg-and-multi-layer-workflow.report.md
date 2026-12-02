# v1.6.1 기능 확장 및 협업 인수인계 보고 · 패널 리사이즈 / 세로방송 효과 / 다중 레이어 복사·그룹

작성일: 2026-12-03 KST · 기준 버전: `1.6.1` (제작자 표기 `SunjooAn` 유지) · 작업 브랜치: `resizable_timeline_preview_panes`

본 문서는 세로형 라이브커머스 CG 제작 생산성과 UI 반응성을 높이기 위해 적용한 **5대 기능 업데이트 내역**과, 다른 팀원이 본 브랜치를 이어받아 수정·보완할 때 참조할 **파일 구조 및 호환성 계약**을 정리한 문서입니다.

---

## 1. 업데이트 핵심 요약

| 구분 | 주요 변경 내용 | 단축키 / UI 위치 |
| :--- | :--- | :--- |
| **① 패널 크기 자유 조절** | 좌측(01)·중앙(02+타임라인)·우측(03) 좌우 폭 및 상하 타임라인·레이어 목록 높이 드래그 조절, 분리 창 리사이즈 허용, `workspace.json` 치수 자동 저장·복원 | 각 경계 분할선 드래그 / **분할선 더블클릭** 시 기본 크기 복원 |
| **② 2번 창 스페이스바 손바닥 이동** | 스페이스바 누르는 동안 **열린 손바닥** 커서 → 드래그 중 **움켜쥔 손바닥** 커서로 화면 패닝, 한글 IME·버튼 포커스 간섭 차단, 스페이스바 해제 후 그리기 모드 유지 및 빈 캔버스 드래그 영역 즉시 지정 | `Space` 유지 + 좌클릭 드래그 |
| **③ UI 경량화 및 세부 패널 개편** | 소프트 경계 `unsafe` 포인터 스캔·중복 Undo 직렬화 제거·단일 공유 타이머·프레임 비트맵 재사용, `▸ 정밀 입력` 접힘 제거 후 **한 줄 통합 수치 조절기**, **미세 강도(`20~250%`)**, 우측 하단 **빠른 조정 바(`QuickClipBar`)** 추가 | 수치 바 좌우 드래그 / `[−][＋]` / 마우스 휠 / 숫자 직접 입력 |
| **④ 세로방송 신규 효과 8종 + 프리셋 4종 + 실시간 미리보기** | 세로형 라이브커머스 특화 효과 8종(`C# Skia` ↔ `JS Canvas` 동기화) 및 번들 조합 프리셋 4종 추가, 3번 창 `NEW 효과` 탭 모션 프리셋 **컴팩트 가로형 실시간 미리보기 카드(`104×58`)** 적용 | 프리셋 카드 마우스 오버 시 실시간 재생 / **미리보기 더블클릭 시 즉시 삽입** |
| **⑤ 다중 레이어·이미지 복사/붙여넣기 & 그룹 묶기** | **1번 창** 전체 레이어·효과·구간 세트 복사 및 다중 이미지 일괄 교체/추가 붙여넣기(`일괄 적용` 시 기준 이미지 초기화 버그 수정 포함), **3번 창** 다중 레이어 선택(`Ctrl/Shift`)·선택 레이어만 타 이미지 붙여넣기·**그룹 묶기/해제** | 전체 복사 `Ctrl+Shift+C` · 일괄 붙여넣기 `Ctrl+Shift+V` / 그룹 묶기 `Ctrl+G` · 해제 `Ctrl+Shift+G` |

---

## 2. 영역별 상세 구현 및 관련 파일

### 2.1 패널 레이아웃 및 창 크기 조절
- **관련 파일:** [MainWindow.xaml](../../src/LiveCG.App/MainWindow.xaml), [MainWindow.LayerPanel.cs](../../src/LiveCG.App/MainWindow.LayerPanel.cs), [MainWindow.Workspace.cs](../../src/LiveCG.App/MainWindow.Workspace.cs), [WorkspaceState.cs](../../src/LiveCG.App/WorkspaceState.cs), [TimelineControl.cs](../../src/LiveCG.App/TimelineControl.cs)
- `LeftWidthSplitter`(`220~520px`), `EffectsWidthSplitter`(`280~700px`), `TimelineSplitter`(`180~700px`), `LayerHeightSplitter`(`110~480px`)에 마우스 오버/드래그 시각 피드백과 더블클릭 기본값 복원을 적용했습니다.
- 타임라인 가로 폭이 스크롤 뷰포트(`TimelineScroll.ViewportWidth`) 변화에 맞춰 즉시 확장되며, 분리 창(`FloatPanel`)도 `ResizeMode.CanResize`로 크기 조절이 가능합니다.

### 2.2 2번 창 스페이스바 손바닥 이동 및 영역 지정
- **관련 파일:** [PointerOverlay.cs](../../src/LiveCG.App/PointerOverlay.cs), [PreviewControl.cs](../../src/LiveCG.App/PreviewControl.cs), [PreviewControl.Paths.cs](../../src/LiveCG.App/PreviewControl.Paths.cs), [PreviewControl.Softness.cs](../../src/LiveCG.App/PreviewControl.Softness.cs), [MainWindow.Editor.cs](../../src/LiveCG.App/MainWindow.Editor.cs)
- 32×32 32bpp 커스텀 `.cur` 리소스(`OpenHandCursor`, `GrabHandCursor`)를 런타임 생성해 직관적인 패닝 상태를 표시합니다.
- 한글 IME 활성화 시 `Key.ImeProcessed` 언래핑 및 툴바 버튼 포커스 중 `Key.Space` 가로채기 방지로 오동작을 제거했으며, 스페이스바 해제 후 빈 캔버스에서 `4px` 이상 드래그하면 곧바로 새 영역을 지정합니다(`4px` 미만 클릭은 기존처럼 선택 해제).

### 2.3 UI 경량화 및 세부 속성 패널 직관화
- **관련 파일:** [RegionSoftness.cs](../../src/LiveCG.Core/RegionSoftness.cs), [MouseValueControl.cs](../../src/LiveCG.App/MouseValueControl.cs), [EffectThumbnail.cs](../../src/LiveCG.App/EffectThumbnail.cs), [MainWindow.Mouse.cs](../../src/LiveCG.App/MainWindow.Mouse.cs), [MainWindow.Softness.cs](../../src/LiveCG.App/MainWindow.Softness.cs), [MainWindow.Groups.cs](../../src/LiveCG.App/MainWindow.Groups.cs)
- **렌더링·편집 경량화:** 소프트 마스크/가이드 생성의 `GetPixel`/`SetPixel` 루프를 `unsafe` 포인터 직접 스캔으로 교체하고, 제스처 시작/종료 시 중복되던 `CaptureState()` 직렬화를 1회로 줄였으며, `EffectThumbnail` 및 `AssetPreview`의 개별 타이머를 정적 공유 타이머로 통합했습니다.
- **세부 컨트롤 통합:** 숨겨진 `▸ 정밀 입력` 확장기를 제거하고 `[드래그 스크럽 바] + [−]/[＋] + [숫자 직접 입력]` 한 줄 컨트롤로 개편했습니다. 또한 `EffectOptions.StrengthScale`(`20~250%` 미세 강도), `영역 세부 설정` 팝업 고정(`창 고정`), 우측 탭 하단 고정 `QuickClipBar`(강도·속도·반복 즉시 조절 및 값 변경 시 대표 프레임 자동 미리보기)를 추가했습니다.

### 2.4 세로방송 라이브커머스 신규 효과 8종 + 번들 프리셋 4종 + 실시간 프리셋 미리보기
- **관련 파일:** [Models.cs](../../src/LiveCG.Core/Models.cs), [EffectScene.cs](../../src/LiveCG.Core/EffectScene.cs), [EffectMotionRenderer.cs](../../src/LiveCG.Core/EffectMotionRenderer.cs), [player.js](../../src/LiveCG.Core/Browser/player.js), `effects/d401a1832fef46f9a2c13f2203ea2001~2004.lcgeffect.json`
- **신규 `EffectKind` 8종:**
  - 등장 계열: `StampImpact`(도장 쾅 임팩트), `SpringDigitDrop`(가격 착착 드롭), `SideTabSlide`(사이드 리본 탭)
  - 강조·장식 계열: `HeartbeatPulse`(심장박동 두근 강조), `MarkerSwipe`(형광 마커 밑줄), `NeonBorderChase`(네온 라인 체이서), `UrgencyGauge`(수량/타임 게이지), `StarTwinkle`(럭셔리 별빛 트윙클)
- **신규 번들 조합 프리셋 4종:**
  - `세로 라방 · 도장 쾅 + 빛 스윕` (`d401a1832fef46f9a2c13f2203ea2001.lcgeffect.json`)
  - `세로 라방 · 마감임박 심장박동` (`d401a1832fef46f9a2c13f2203ea2002.lcgeffect.json`)
  - `세로 라방 · 상단 공지 네온 체이서` (`d401a1832fef46f9a2c13f2203ea2003.lcgeffect.json`)
  - `세로 라방 · 뷰티 윤광 별빛` (`d401a1832fef46f9a2c13f2203ea2004.lcgeffect.json`)
- **모션 프리셋 가로형 실시간 미리보기:** `BundledPresets` 항목마다 좌측 `104×58` `AssetPreview`(공통 샘플 스테이지 1장 공유 + 단일 공유 타이머 + 재생 길이 배지)를 배치해 마우스 오버 시 실시간 재생, 더블클릭 시 즉시 삽입을 지원합니다.

### 2.5 다중 레이어·다중 이미지 복사/붙여넣기 및 레이어 그룹 묶기
- **관련 파일:** [MainWindow.LayerPanel.cs](../../src/LiveCG.App/MainWindow.LayerPanel.cs), [MainWindow.Workspace.cs](../../src/LiveCG.App/MainWindow.Workspace.cs), [MainWindow.xaml.cs](../../src/LiveCG.App/MainWindow.xaml.cs)
- **1번 창 전체 세트 복사·일괄 붙여넣기 (`CopyJobEffects` / `PasteJobEffects`):**
  - 1번 창 상단 `효과 복사`·`붙여넣기` 버튼, 파일 우클릭 컨텍스트 메뉴(`전체 레이어·효과 복사`, `레이어·효과 붙여넣기 (교체)`, `기존 레이어 유지 · 추가 붙여넣기`), 단축키 `Ctrl+Shift+C` / `Ctrl+Shift+V`를 지원합니다.
  - 다른 원본 이미지에 붙여넣을 때 이전 이미지 픽셀에 종속된 `ObjectCutout`(`Cutout`)을 자동 해제하여 대상 이미지 픽셀 기준으로 깨끗하게 분리되며, `BlurFocus`·`ParentId`·`AssetInstanceId`·`SequenceId`가 안전하게 재매핑됩니다.
  - 1번 창에서 작업한 이미지 위에 `Ctrl/Shift`로 대상 이미지를 추가 선택해도 활성 편집본(`_current`)이 바뀌지 않도록 보정하여 `3번 창 > 일괄 적용`도 정상 동작합니다.
- **3번 창 다중 레이어 선택·부분 복사·그룹 묶기 (`CopySelectedLayers` / `PasteLayers` / `GroupSelectedLayers` / `UngroupSelectedGroup`):**
  - `RegionList`에 `SelectionMode="Extended"`를 적용해 원하는 레이어들만 골라 다른 이미지(영역 0개인 새 이미지 포함)에 복사·붙여넣거나 일괄 복제/삭제할 수 있습니다.
  - 2개 이상의 선택 레이어를 합집합 경계(`+2%` 여유 패딩)의 `RegionRole.Group` 컨테이너로 묶는 `그룹 묶기`(`Ctrl+G`)와 개별 레이어로 다시 분리하는 `그룹 해제`(`Ctrl+Shift+G`)를 제공합니다.

---

## 3. 팀원 후속 작업 시 주의사항 및 검증 방법

1. **C# Skia ↔ JS Canvas 렌더링 동기화 필수:** 효과 수식·타이밍·알파 마스크 처리 변경 시 [EffectScene.cs](../../src/LiveCG.Core/EffectScene.cs) / [EffectMotionRenderer.cs](../../src/LiveCG.Core/EffectMotionRenderer.cs)와 [player.js](../../src/LiveCG.Core/Browser/player.js) 양쪽 결과를 반드시 일치시켜야 합니다.
2. **하위 호환성 보호:** [Models.cs](../../src/LiveCG.Core/Models.cs)의 기존 `EffectKind` 멤버명을 변경·삭제하지 말고, `SchemaVersion = 6` 문서 및 기존 `.lcgeffect.json` 로드 호환성을 유지합니다.
3. **권장 빌드·회귀 테스트 실행 절차 (PowerShell, 저장소 루트):**
   ```powershell
   . .\tools\bootstrap.ps1
   & $taskSdk build .\LiveCG-EFF.slnx --disable-build-servers -m:1 -v minimal
   & $taskSdk .\tests\LiveCG.Verify\bin\Debug\net10.0\LiveCG.Verify.dll $PWD.Path --new-effects
   & $taskSdk .\tests\LiveCG.Verify\bin\Debug\net10.0\LiveCG.Verify.dll $PWD.Path --playback-only
   & $taskSdk .\tests\LiveCG.UiVerify\bin\Debug\net10.0-windows10.0.19041.0\win-x64\LiveCG.UiVerify.dll $PWD.Path
   ```

---

## 4. 검증 요약
- **전체 빌드:** 경고 0개, 오류 0개 (`Debug` / `Release win-x64`)
- **코어 검증 (`LiveCG.Verify`):** `--new-effects` `427/427`, `--playback-only` `40/40`, `--linked-output` `16/16`, `--broadcast-updates` `16/16` 통과
- **WPF UI 검증 (`LiveCG.UiVerify`):** `539/540` 통과 (신규 기능 회귀 검증 전 항목 통과; 미통과 1건은 125% DPI 모니터 작업 영역 높이에 의한 `1920x1080` 창 높이 클램프 환경 항목)
