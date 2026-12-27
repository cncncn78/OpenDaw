# OpenDaw

> **GitHub `opendaw` 分支说明**：本分支 fork 自 [`openutau/OpenUtau`](https://github.com/openutau/OpenUtau) 的 tag `0.1.576`（commit `bc194b6`）。OpenDaw 的改动已应用到仓库根目录的 OpenUtau 源码（`OpenUtau/`、`OpenUtau.Core/`、`OpenUtau.Test/` 等）；上游原始 README 保存在 [`README-OpenUtau.md`](README-OpenUtau.md)。本分支是**纯源码分支**：不含 `demo/`、`docs/`、`dist/`、第三方音源/声库/测试夹具与发布压缩包。仓库根 `LICENSE` 为 OpenDaw 的 **MITNC-1.0**（MIT + No Claude）；上游 OpenUtau 的 MIT 许可与版权声明保留在 `LICENSE.txt`。构建：`dotnet build OpenUtau\OpenUtau.csproj`。

> **DAW × OpenUtau** —— 基于 OpenUtau 0.1.576.0 源码构建的音频 / 人声 / 乐器一体化工作站。
> 保留原版人声调教、音素器、resampler、曲线与 flags 工作流，并加入真正的乐器轨：10 个内置合成器 + **进程内 VST3 / VST2 / SoundFont 托管**，支持编曲、播放、导出，以及音块 pitch 与 PITD 曲线两种音高编辑。

**版本**：OpenDaw 1.4.0（OpenUtau 0.1.576 base）
**平台**：Windows x64（.NET 10，Avalonia 12）
**可直接运行**：[`dist/OpenDaw/OpenDaw.exe`](dist/OpenDaw/OpenDaw.exe)
**歌曲 Demo**：[`dist/OpenDaw/Demo/OpenDaw-Song.ustx`](dist/OpenDaw/Demo/OpenDaw-Song.ustx) · [`OpenDaw-Song.wav`](dist/OpenDaw/Demo/OpenDaw-Song.wav)（[说明](demo/OpenDaw-Song-README.md)）
**演示工程**：[`dist/OpenDaw/Demo/OpenDaw-Demo.ustx`](dist/OpenDaw/Demo/OpenDaw-Demo.ustx)

![OpenDaw 演示工程时间线](docs/screenshots/02-demo-timeline.png)

---

## 1. 反馈修正记录

### 1.4.0（本次）：Vocal ↔ Instrument“互换式”轨道类型修改

| 项目 | 实现 | 验证 |
|---|---|---|
| **在属性对话框中切换轨道类型** | Vocal 属性与 Instrument 属性的 **Track type** 现在是一个下拉框：`Vocal track` ↔ `Instrument track`；点 OK 即原地转换，不新建轨道、不移动/删除 part。轨头图标与徽标（`VOX` ↔ `INST`）、歌手/音素器/渲染器行、乐器名/来源/Flags 行、设置齿轮与“添加轨道”布局立即切换，并触发预渲染与钢琴卷帘刷新。 | UI 测试 `VocalPropertiesSwapToInstrumentKeepsNotesAndIsUndoable`、`InstrumentPropertiesSwapToVocalKeepsInstrumentSettingsAndIsUndoable`；[截图 13/14](docs/screenshots/) |
| **互换时数据保留** | **音符全部保留**（`UVoicePart`、时值、tone、歌词、曲线不变）；**Vocal 侧设置**（Singer、Phonemizer、Renderer、resampler/wavtool、表达式图）和 **Instrument 侧设置**（InstrumentId、InstrumentFlags）都留在轨道上，因此切回原类型会恢复之前的歌手/渲染器或乐器/Flags。Vocal→Instrument 时若尚未选过乐器，自动补 `builtin.velvet-ep`（撤销时恢复原空值）。 | 上述 UI 测试断言：音符/歌词保留；`UiTestSinger` 与 `WORLDLINE-R` 跨转换保留；`builtin.sub-bass` 与 `g-10` 跨转换保留；一次 `Undo` 恢复类型、默认音源与轨头布局 |
| **右键快捷转换** | 轨头右键新增 **`转换为乐器轨`**（Vocal 轨）与 **`转换为人声轨`**（Instrument 轨），一步完成、可撤销，不打开对话框；`转换为…` 对 Audio 轨隐藏且方法内部也拒绝。 | UI 测试 `HeaderConversionSwapsVocalAndInstrumentDirectly`（含 Audio 轨不被转换） |
| **保持既有行为** | 转换后转换为乐器的同一 part 可直接由 `InstrumentRenderer` 渲染（测试用默认 Velvet EP 验证非静音）；转换为 Vocal 后保留音符与乐器设置，选歌手/音素器即可按原版人声流程渲染。Audio 轨不参与转换。 | UI 测试 13 项全通过；Verify 51 / 集成 7 保持通过 |
| **版本** | 1.4.0；其余 1.3.0 的音轨属性、歌曲 Demo、立体声修复、MITNC-1.0、免费音源与 whisper 均保留。 | 见下方 1.3.0 与小节验证日志 |

> **注意**：转换不重写歌词。乐器轨中常见的音名歌词（如 `C4`）转成人声后需要像原版一样编辑为假名/歌词并选择歌手与音素器；Vocal→Instrument 时歌词保留但乐器不读取它。切换类型后对话框关闭，重新打开 `属性...` 即可编辑另一类的专属字段（歌手/渲染器或乐器/Flags）。

#### 附加安装：架子鼓音源（MuseScore General Drums）

- 文件：`dist/OpenDaw/Instruments/SoundFonts/MuseScore_General-Drums-0.2.sf2`（20.27 MB，取自 [gaumondp/drumpersona-kits 的 musescore-general-drums-0.2 发布](https://github.com/gaumondp/drumpersona-kits/releases/tag/musescore-general-drums-0.2)）；许可证 `Instruments/Licenses/MuseScore_General_License.md`（MIT，含 FluidR3 / FluidR3Mono / S. Christian Collins 等署名）。
- 选择器里显示为 **`MuseScore_General-Drums-0.2`**（`SF2 · hosted`），可直接放到 Instrument 轨。SF2 内含 37 个鼓组（Standard、Power、Room、Jazz、Brush、Electronic、TR-808、Marching 等）。
- **当前播放默认鼓组 = Standard**（bank 128 / program 0；实测默认输出与 program 0 的 RMS 一致）；与已有 SF2 一样，暂时没有预设切换器，37 个鼓组中只播放默认的 Standard。
- 使用 GM 鼓键位（测试过 36 Kick、38 Snare、42 Closed Hi-Hat、46 Open Hi-Hat、49 Crash、51 Ride；其余按 GM 标准：35/36 底鼓、38 军鼓、39 拍手、41–50 通鼓/踩镲/吊镲、54 铃鼓、56 牛铃、70 沙锤等）。
- 实测：OpenDaw 托管链渲染 **channels=2, peak=0.3245, nonzero=312,112, durMs=3679**；详见 [`drum-sf2-probe.log`](docs/verification/drum-sf2-probe.log)。该鼓组不在歌曲 Demo 中，只作为可选音源安装。

### 1.4.0 后续：`.odp` 工程扩展名 + 乐器轨界面精简

| 项目 | 实现 | 验证 |
|---|---|---|
| **工程扩展名改为 `.odp`** | 另存为默认使用 `OpenDaw Project (*.odp)`；未写扩展名时自动补 `.odp`。`prefs.json` 的最近文件、打开/导入/拖放、自动保存（`-autosave.odp`）、崩溃备份（`-backup.odp`）与恢复都识别 `.odp`。文件内容仍是**明文 YAML**（`ustx_version:` 等 USTX 字段），不是二进制。**旧 `.ustx` 仍可打开/导入**（打开对话框、拖放、最近文件），模板与旧 Demo 夹具保持 `.ustx`；`.ust` 导出中的 `Project=` 路径也会随扩展名正确生成。 | 核心测试 `OpenDawProjectExtensionTest`（保存 `.odp`、YAML 断言、格式检测、回读、旧 `.ustx` 兼容）；原有 13 项 UI 测试（打开 `.ustx` 工程）与 4 项表达式图测试通过 |
| **乐器轨去掉单声部整理工具（自动避让/锚点音高）** | 乐器轨（多声部/和弦）的钢琴卷帘音符菜单**隐藏**并禁止执行：`自动连奏`（Auto Legato）、`修复重叠音符`（Fix overlapping notes）、`将手绘音高转换为锚点音高`（Bake Pitch）。`人声轨` 完整保留这三项。规则集中在 `NoteBatchEditPolicy`；通过属性/右键把轨道互换成 Instrument 后菜单按当前类型刷新，键盘或旧菜单触发也会被核心拒绝。 | 核心测试 `NoteBatchEditPolicyTest`（4 项）；UI 回归 13 + 4 项通过 |
| **乐器轨只显示能用的表情/参数** | 钢琴卷帘表情选择器与音符属性按当前乐器音源过滤：**内置合成器**显示 `VEL/VOL/ATK/DEC/GEN/BRE/LPF/NORM/MOD/SHFT` 与曲线 `DYN/PITD/GENC/BREC/SHFC`；**VST3** 只显示 `VEL/SHFT` + `DYN`；**VST2/SF2** 只显示 `VEL` + `DYN`；`CLR/ENG/TENC/VOIC/XSY/...` 等不能用的表情不显示，自定义的未知表情也不显示。**人声轨保持全部表情**（渲染器自身过滤不变）。切换乐器音源/轨道类型后菜单与音符属性自动刷新；若当前选中的表情被隐藏会落到可用表情上。 | 核心测试 `InstrumentExpressionPolicyTest`（6 项）；UI 回归通过 |
| **`.odp` 自动文件关联，且不接管 `.ustx`** | Windows 下 OpenDaw 启动时把 `.odp` 关联到当前 `OpenDaw.exe`（HKCU，无需管理员；写入 `OpenDaw.Project` ProgID / DefaultIcon / open command、`RegisteredApplications` 与 `OpenDaw\Capabilities\FileAssociations` 并通知 shell）。安装器同样注册，卸载器**仅在 `.odp` 仍指向 `OpenDaw.Project` 时**移除；**应用、安装器与卸载器都不写、不改、不删 `.ustx`**，OpenUtau 的 `.ustx` 关联保持不变。便携版启动时会把 `.odp` 指向当前副本；也可用无界面入口 `OpenDaw.exe --register-odp` 只注册 `.odp` 后退出。 | `OpenUtauExportTest.OdpAssociationNeverClaimsUstx`；关联注册逻辑在启动/安装路径 |
| **另存为 OpenUtau 工程（`.ustx`，不含乐器轨）** | 文件菜单新增 `另存为 OpenUtau 工程（.ustx，不含乐器轨）...`：克隆工程，移除全部 Instrument 轨及其 part 并重排 trackNo；保留 Vocal 与 Audio 轨，以及 Vocal 的歌手、音素器、渲染器/resampler/wavtool、名称/颜色/音量/声像、TrackExpressions、表达式图、音符/歌词；文件名自动补 `.ustx`。内容仍是明文 YAML `.ustx`，原 `.odp` 工程不被修改；原版 OpenUtau 打开时会忽略 OpenDaw 额外字段。 | 核心测试 `OpenUtauExportTest.UstxExportDropsInstrumentTracksAndKeepsVocalSettings` |

### 1.3.0：音轨属性编辑 + 歌曲 Demo + 立体声修复 + MITNC-1.0

| 项目 | 实现 | 验证 |
|---|---|---|
| **Instrument / Vocal 属性编辑** | 轨头齿轮按钮与右键 **`属性...`** 现在打开完整属性对话框。**Vocal 属性**：音轨名称、颜色、音量（dB）、声像（L/R）、歌手、音素器、渲染器、resampler / wavtool（Classic 时）与表达式图；选择歌手会自动带入其保存/默认音素器与兼容渲染器，之后仍可覆盖。**Instrument 属性**：音轨名称、颜色、音量、声像、乐器音源（Built-in / VST3 / VST2 / SF2）、Flags 字符串 + 9 个滑杆。改动统一应用、更新轨头并触发重渲染；命令型改动可撤销。无歌手的 Vocal 轨也能打开属性；右键仍保留 `乐器属性与 Flags...` 入口。 | UI 测试 **10 项**（`InstrumentTrackUiTest`，含 Instrument 与 Vocal 属性编辑、歌手/音素器/渲染器切换、撤销恢复）+ **4 项** `ExpressionGraphEditorTest`；见 [`ui-tests.log`](docs/verification/ui-tests.log)、[`graph-ui-tests.log`](docs/verification/graph-ui-tests.log)；[截图 10/11](docs/screenshots/) |
| **立体声乐器混音修复** | 发现 1.2.0 的外部乐器在 `MixPlanner` 会话槽里被声明为单声道，导致立体声 PCM 被当作单声道复制 → 播放/导出时长翻倍、左右声道塌缩。新增 `InstrumentRenderer.GetChannels`（内置=1，托管 VST3/VST2/SF2=2），`InstrumentPartRequest.channels` 传入 `SlotSpec`；`RenderTracks` 分轨导出同时补上音频轨（wave part）并尊重真实通道数。 | 集成测试新增槽通道/数据长度断言；歌曲分轨时长正确（电吉他 32.21 s、钢琴 32.50 s、Pad 32.00 s），混音 33.61 s；Verify 51 项、集成 7 项通过 |
| **歌曲 Demo《夜明けのギター / Dawn Guitar》** | 120 BPM · 16 小节 · 33.61 s · C–Am–F–G，7 轨：自合成鼓循环（Audio）、whisper 日语人声（47 音符 / 82 音素 / 4 乐句，零错误，Worldline-R）、SONFORM Facet 0.4.0 电吉他 VST3、TimGM6mb SF2 钢琴、Dexed 1.1.1 VST3 Pad、内置 Sub Bass 与 Crystal Bell。混音 `OpenDaw-Song.wav`（peak 0.7902，RMS 0.0991，无削波）+ 7 条 pre-fader 分轨 + 鼓循环。 | `tools/SongBuilder` 构建；[`song-build.log`](docs/verification/song-build.log)；发布版实机打开与试听见 [`final-song-launch.log`](docs/verification/final-song-launch.log)；[说明](demo/OpenDaw-Song-README.md) |
| **免费音源与 whisper 安装** | 下载并安装到 `dist/OpenDaw/Instruments`：**SONFORM Facet 0.4.0**（电吉他 VST3，AGPL-3.0，随附许可证、README 与 0.4.0 `Source.zip`）、**Dexed 1.1.1**（VST3，GPLv3）、**TimGM6mb**（SF2，GPL）；许可文本在 `Instruments/Licenses/`。用户提供的 `whisper` 声库复制到 `dist/Singers/whisper`（仅显示名改为 `whisper`，音频/oto 未改），歌曲开箱可播放。 | 歌曲构建/试听；Instrument/Vocal 轨头显示 `VST3 · hosted` / `SF2 · hosted`、`whisper / JA CVVC / WORLDLINE-R` |
| **MIT + NO CLAUDE License（MITNC-1.0）** | 新增 [`LICENSE-MIT-NO-CLAUDE.md`](LICENSE-MIT-NO-CLAUDE.md)（全文，版权设为 OpenDaw contributors，文本取自 the-shop/mitnc）并放入 `dist/OpenDaw/`；歌曲另有 [`OpenDaw-Song-LICENSE.md`](demo/OpenDaw-Song-LICENSE.md)。**上游 OpenUtau 部分仍为 MIT**；第三方音源/声库/库保持各自许可，不纳入 MITNC。 | 文件与 `NOTICE.md`；详见第 11 节 |
| **版本与兼容性** | 版本 1.3.0；1.2.0 的 VST3/VST2/SF2 托管、PIT 规则、重叠不灰显、原版图标、独立数据目录均保留；`RenderTracks` 现在也能导出音频轨。 | Verify / 集成 / UI / 发布版冒烟 |

#### 歌曲与歌词

| 轨道 | 内容 |
|---|---|
| 1 Drums (Audio) | 合成鼓循环 `audio/opendaw-song-drums.wav`（32 s，底鼓/军鼓/踩镲/吊镲，第 5 小节起加军鼓） |
| 2 Vocal · whisper (日本語) | 日语 CVVC + Worldline-R，4 句、47 音符；第 5–12 小节 |
| 3 Guitar · SONFORM Facet | SONFORM Facet 0.4.0 VST3，八分音符分解和弦（C–Am–F–G，16 小节） |
| 4 Piano · TimGM6mb (SF2) | TimGM6mb bank 0 / program 0，前奏/尾奏分解、主歌柱式和弦 |
| 5 Pad · Dexed (VST3) | Dexed Pad，每小节四音长和弦 |
| 6 Bass · Sub Bass | 内置 Sub Bass，前奏/尾奏长根音、主歌根音—八度律动 |
| 7 Bell · Crystal Bell | 内置 Crystal Bell，前奏与尾奏高音钩子 |

歌词（假名）：`よあけのそらにうたがひびく` / `きみのこえがここにとどく` / `ほしがきえるまでうたうよ` / `わすれないでこのこえ`
（Yoake no sora ni uta ga hibiku / Kimi no koe ga koko ni todoku / Hoshi ga kieru made utau yo / Wasurenaide kono koe）
大意：黎明的天空里歌声回荡 / 你的声音传到这里 / 直到星辰消失我会继续歌唱 / 不要忘记这声音。完整编曲说明、分轨电平、来源与许可见 [`demo/OpenDaw-Song-README.md`](demo/OpenDaw-Song-README.md)。

### 1.2.0：VST2 与 SoundFont 也能托管

| 项目 | 实现 | 验证 |
|---|---|---|
| **VST2 乐器托管** | 使用 MIT 许可的 **PluginUI.Host + PluginUI.Host.Vst2**：`Instruments/VST` 里的 64 位 VST2 `.dll` 乐器被进程内加载、`Prepare(44100, 256)`、接收采样精确的 MIDI Note On/Off（含力度）并离线渲染立体声 PCM；`DYN` 曲线作用于输出；接入既有 `InstrumentManager` / `InstrumentRenderer` / `RenderEngine` / `MixPlanner` / 播放 / 导出 / 波形链。 | 集成测试与 Verify 使用 Dexed 0.9.1 VST2（`tools/vsttest/dexed-vst2`）：**channels=2, peak=0.262, duration=1554 ms**, 132,182 个非静音采样；`VST · hosted` |
| **SoundFont (SF2) 托管** | 使用 MIT 许可的 **MeltySynth**：`Instruments/SoundFonts` 里的 `.sf2` 被进程内合成；按 32 帧块发送 Note On/Off 与力度，立体声输出、`DYN` 曲线、混响/合唱与同一渲染/混音/导出/波形链。默认播放 **bank 0 / program 0**。 | 集成测试与 Verify 使用 TimGM6mb（`tools/vsttest/sf2`）：**channels=2, peak=0.147, duration=2243 ms**, 164,706 个非静音采样；`SF2 · hosted` |
| **统一安装入口** | 乐器选择器按钮改为 **Install...**：选择一个文件夹，OpenDaw 把其中的 `.vst3` 包、可加载的 64 位 VST2 `.dll`、`.sf2` 分别复制到 `Instruments/VST3`、`Instruments/VST`、`Instruments/SoundFonts`，随后自动重扫，不建立任何联接。仍可手动复制 + `Rescan`。 | UI 测试（8 项）与 Verify；安装结果会列出 VST3/VST2/SF2 与跳过的文件 |
| **来源与轨头标注** | VST3 / VST2 / SF2 都带来源徽标与状态：`VST3 · hosted`、`VST · hosted`、`SF2 · hosted`；效果器或 32 位/损坏文件为 `VST3 · not an instrument`、`VST · not an instrument` / `VST · unavailable`、`SF2 · unavailable`。 | 集成测试、Verify、UI 测试、[截图 05/08/09](docs/screenshots/) |
| **不改变既有规则** | 1.1.0 的 PIT 选择规则、重叠音符不灰显、原版图标、独立 Instruments 文件夹、无联接自包含数据目录全部保留。 | 见 1.1.0 小节与测试日志 |

> **边界**：VST2/SF2 目前只接收音符、力度（VEL）和 DYN 曲线；没有插件编辑器/预设浏览器/参数自动化，PITD、音块 pitch、颤音与 UTAU flags 只作用于内置合成器；32 位 VST2 不支持；SF2 固定 bank 0 / program 0；VST3/VST2/SF2 均为进程内托管。详见第 5 节。

### 1.1.0：上一轮反馈

| 反馈 | 实现 | 验证 |
|---|---|---|
| PIT 参数要先选音符再调单个音符；当前位置仅 1 个音符可免选 | `NotePitchEditPolicy`：同一时间多个音符（和弦/同音叠加/交叉）时音块 pitch point / pitch 曲线必须先选中目标音符；只有 1 个音符时可直接编辑并自动选中；音符边缘点击按该音符时间夹取；原版 “Lock editing of unselected notes / Pitch Points” 关闭后恢复自由编辑。 | `NotePitchEditPolicyTest` 6 项；UI/代码路径接入 |
| 乐器安装在独立的 Instrument 文件夹，与 Singer/Resampler 平级 | `PathManager.InstrumentsPath` = `<数据目录>/Instruments`，与 `Singers`、`Resamplers`、`Wavtools`、`Dependencies`、`Plugins` 同级；只扫描该目录；不再扫描系统 VST 目录，不再联接已安装 OpenUtau。 | VST3/VST2/SF2 测试与 Verify |
| 乐器轨重叠音符不要由粉色变灰 | Instrument 轨的 `OverlapError/Error` 不再因重叠置位；和弦/同音叠加/交叉长音用正常颜色；Vocal 轨保持单音重叠错误。 | 单元/集成/UI 测试 + 钢琴卷帘截图 |
| 软件图标用 OpenUTAU 原版 | `open-utau.ico` 恢复 OpenUtau 0.1.576 原版；删除生成的 OpenDaw 图标与 `opendaw.png`。 | 源码与实机截图 07 |
| 真正第三方插件托管；不联接复用；内置；插件用户自行安装 | 1.1.0 先实现 VST3；1.2.0 补齐 VST2/SF2。`dist` 无任何目录联接，`Singers`/`Resamplers`/`Wavtools`/`Dependencies`/`Plugins`/`Instruments` 均为独立目录，第三方内容由用户安装。 | 见第 4、5 节 |

---

## 2. 交付内容

| 路径 | 内容 |
|---|---|
| `dist/OpenDaw/` | 可直接运行的 OpenDaw 1.4.0，自包含数据目录（无目录联接）：`prefs.json`、`Instruments/{VST3,VST,SoundFonts}`（内含演示用免费音源、附加的 MuseScore General Drums 鼓组 SF2 + `Licenses/` + SONFORM 源码包）、`Singers/whisper`、`Singers/` 其余为空、`Resamplers/`、`Wavtools/`、`Dependencies/`、`Plugins/`、`Demo/`、`docs/`、`Vst3Pont.dll`、`Vst3HostSharp.dll`、`PluginUI.Host.dll`、`PluginUI.Host.Vst2.dll`、`MeltySynth.dll`、`LICENSE-MIT-NO-CLAUDE.md`。 |
| `dist/OpenDaw/Demo/OpenDaw-Song.ustx` / `.wav` | **歌曲 Demo**（1.3.0）：7 轨完整编曲；混音 + 鼓循环 + 7 条分轨、`OpenDaw-Song-README.md`、`OpenDaw-Song-LICENSE.md`。 |
| `dist/OpenDaw/Demo/OpenDaw-Demo.ustx` | 原演示工程：音频轨 + 空人声轨 + 3 条内置乐器轨；音频与内置乐器开箱即播。 |
| `dist/OpenDaw/Demo/OpenDaw-Live-Session*.ustx` | 保留自真实操作会话的备份工程。 |
| `` | 修改后的 OpenUtau 0.1.576.0 源码（OpenDaw、VST3/VST2/SF2 托管、音轨属性对话框与 Vocal↔Instrument 类型互换、立体声混音修复）。 |
| `tools/OpenDaw.Verify/` | 无界面验证 + 演示生成（**51 项**检查，含 VST3/VST2/SF2）。 |
| `tools/SongBuilder/` | 歌曲 Demo 的可复现构建器（生成工程、鼓循环、分轨、混音）。 |
| `tools/sonform-0.4.0/` | SONFORM Facet 0.4.0 原始下载内容（VST3、独立版、LICENSE、README、Source.zip）。 |
| `tools/vsttest/dexed/` | Dexed 1.1.1 VST3（GPLv3，带 LICENSE）：既是测试夹具，也是歌曲安装到 dist 的同一构建。 |
| `tools/vsttest/dexed-vst2/` | **仅测试用** Dexed 0.9.1 的 64 位 VST2 `Dexed.dll`（GPLv3，带 LICENSE）；不随 dist 分发。 |
| `tools/vsttest/sf2/` | TimGM6mb SoundFont 与 COPYING（GPL）：既是测试夹具，也是歌曲安装到 dist 的同一文件。 |
| `tools/drums/` | **MuseScore General Drums 0.2** 架子鼓 SF2 与许可证；同一文件已安装到 `dist/OpenDaw/Instruments/SoundFonts/`。 |
| `tools/installer/` | `OpenDaw.nsi`（NSIS 安装脚本）与 `prefs-installer.json`（首次安装的 prefs 模板）。 |
| `demo/`、`docs/screenshots/`、`docs/verification/` | 演示（含歌曲工程/音频/分轨）、截图、验证日志。 |
| `README.md`、`LICENSE`、`LICENSE-MIT-NO-CLAUDE.md`、`NOTICE.md` | 文档与许可。 |

### 验证结论（本轮实际执行）

| 验证 | 结果 | 日志 |
|---|---|---|
| 无界面核心验证：内置 10 乐器、pitch/tuning、flags/曲线、USTx、**VST3 / VST2 / SF2 安装+元数据+立体声+DYN**、demo | **51 项通过，0 失败** | [`verify.log`](docs/verification/verify.log) |
| 集成测试：混音/分轨/音频+乐器、**VST3 Dexed、VST2 Dexed、SF2 TimGM6mb** 托管并混音、空轨 | **7 项通过，0 失败** | [`integration-tests.log`](docs/verification/integration-tests.log) |
| PIT 选择 / 重叠规则单元测试 | **6 项通过，0 失败** | [`pitch-policy-tests.log`](docs/verification/pitch-policy-tests.log) |
| 无头 UI 测试：欢迎页、三类轨道、flyout、flags 对话框、demo 钢琴卷帘（和弦无错误）、表达式、VST3/VST2/SF2 安装选择渲染、Instrument/Vocal 属性编辑、**Vocal→Instrument 属性互换（保留音符/歌手/渲染器 + 可撤销）**、**Instrument→Vocal 属性互换（保留音源/Flags + 可撤销）**、**右键快捷互换（含 Audio 拒绝）** | **13 项通过，0 失败** | [`ui-tests.log`](docs/verification/ui-tests.log) |
| 表达式图 / 音轨设置 UI 测试（含 `TrackSettingsDialog` 表达式图选择） | **4 项通过，0 失败** | [`graph-ui-tests.log`](docs/verification/graph-ui-tests.log) |
| 歌曲 Demo 构建与渲染（`tools/SongBuilder`）：7 轨、47 音符、82 音素、4 乐句、0 错误；7 条分轨 + 混音 33.61 s / peak 0.7902 | **成功** | [`song-build.log`](docs/verification/song-build.log) |
| 架子鼓 SF2 托管探针（MuseScore General Drums 0.2）：`SF2 · hosted`，channels=2, peak=0.3245, nonzero=312,112, durMs=3679；默认 Standard 鼓组 | **通过** | [`drum-sf2-probe.log`](docs/verification/drum-sf2-probe.log) |
| 发布版实机：`OpenDaw.exe` + 歌曲 Demo（v1.4.0，含 Sonform/Dexed/TimGM6mb/whisper） | 加载工程、singer=whisper、预渲染；`Avatar can't be found` 为 whisper 无声库头像的既有提示（不影响发声） | [`final-song-launch.log`](docs/verification/final-song-launch.log) |
| 发布版实机：`OpenDaw.exe` + 原 demo（v1.4.0） | 标题 `OpenDaw v1.4.0`、启动/音频加载正常、0 ERR / 0 WRN | [`final-launch.log`](docs/verification/final-launch.log) |
| 发布版实机：VST3 临时安装冒烟（1.1.0 历史） | 原生宿主初始化/处理/释放；无 `ERR` | [`final-vst3-launch.log`](docs/verification/final-vst3-launch.log)、[`final-vst3-native.log`](docs/verification/final-vst3-native.log) |
| 发布版实机：VST2 / SF2 临时安装冒烟（1.2.0 历史） | 测试工程加载、预渲染无 `ERR` | [`final-vst2-sf2-launch.log`](docs/verification/final-vst2-sf2-launch.log) |
| 早前真实操作会话（1.0.0） | 选择 Crystal Bell、添加音符、播放 | [`real-app-session.log`](docs/verification/real-app-session.log) |

实测音频数据：
- VST3 Dexed 1.1.1：channels=2, peak=0.264, RMS=0.070, duration=1567 ms；DYN -12 dB：RMS 0.055 → 0.014。
- VST2 Dexed 0.9.1：channels=2, peak=0.262, duration=1554 ms, nonzero=132,182；通过 `MixPlanner` 混音非静音。
- SF2 TimGM6mb：channels=2, peak=0.147, duration=2243 ms, nonzero=164,706；通过 `MixPlanner` 混音非静音。
- 歌曲 Demo（1.3.0）：7 轨 / 47 人声音符 / 82 音素 / 0 音素错误；混音 33.61 s，peak 0.7902，RMS 0.0991（44.1 kHz 立体声）；分轨：鼓 32.00 s、人声 23.00 s、SONFORM 电吉他 32.21 s、TimGM6mb 钢琴 32.50 s、Dexed Pad 32.00 s、Bass 31.99 s、Bell 33.61 s。

> `final-launch.log` 是 1.4.0 原 demo 的干净启动日志（0 ERR / 0 WRN）；`final-song-launch.log` 是 1.4.0 歌曲 Demo 的启动日志，含 1 条 `Avatar can't be found`（whisper 无声库头像的既有提示）与 6 条 `Waveform rendered ... not on main thread`（预渲染完成通知的既有警告），不影响加载与发声。`final-vst3-*`、`final-vst2-sf2-*` 是 1.1.0 / 1.2.0 的历史冒烟日志；`real-app-session.log` 是 1.0.0 的真实交互记录（含上游 `No active undoGroup to end.`）。VST3 原生库 `Vst3HostSharp` 的日志写到 `Logs/output.log`。

---

## 3. 需求对照（原需求）

| 需求 | 实现 | 位置 / 证据 |
|---|---|---|
| 三类轨道：音频 / 人声 / 乐器 | `UTrackType { Vocal=0, Audio=1, Instrument=2 }`；新建工程为 `Audio 1`（绿）/ `Vocal 1`（蓝）/ `Instrument 1`（橙）；头像、`AUDIO / VOX / INST` 标签、专用图标；“添加轨道：音频 / 人声 / 乐器”及 `工程 > 添加轨道`。旧工程缺省 Vocal；仅 wave 的旧轨识别为 Audio。 | `Core/Ustx/UTrack.cs`、`TracksViewModel`、`TrackAdder.axaml`；[截图 04](docs/screenshots/04-three-track-kinds.png) |
| 音频轨播放 mp3/wav 等 | 保留原版导入、拖放、波形、fade/skip/trim、播放混音；导入/拖入创建 Audio 轨；空白点击不建音符。 | `MainWindowViewModel.ImportAudio`、`TracksViewModel.MaybeAddPart`；演示“Backing Loop” |
| 人声轨保留原版调教 | 原版 Singer/Phonemizer/Renderer、歌手 flyout、音素器/resampler、flags、pitch 工具、表达式曲线保留；不联接外部 OpenUtau 数据，用户自行安装歌手与 resampler/wavtool。 | 原版人声代码；`dist/OpenDaw/Singers/README.txt` 等 |
| 乐器轨用于 DAW 编曲 | 乐器轨复用 `UVoicePart`、时间线、钢琴卷帘、选择/复制/移动/缩放、BPM/拍号、播放导出；10 个内置合成器 + VST3/VST2/SF2 托管；MIDI 导入落到 Instrument 轨。 | `Core/Instruments/*`、`RenderEngine`；演示 3 条乐器轨 |
| 乐器选择逻辑类似歌手选择 | 乐器轨第 1 行打开 InstrumentFlyout：搜索、来源筛选（All/Built-in/VST3/VST/SF2）、计数、图块、`Install...`、`Instruments folder`、`Rescan`、回车首项、Esc 清空。 | `InstrumentFlyout.axaml(.cs)`、`InstrumentFlyoutViewModel.cs`；[截图 05](docs/screenshots/05-instrument-flyout.png) |
| 原版 Vocal 轨音素器/resampler 位置标注音源类型 | 同一三行：① 乐器名 ② 来源+状态（`BUILT-IN · Keys`、`VST3 · hosted`、`VST · hosted`、`SF2 · hosted`、`… · not an instrument`）③ `Flags: ...`。 | `TrackHeader.axaml`、`TrackHeaderViewModel`；[截图 08/09](docs/screenshots/) |
| 参数类似原版人声调教 | Note 表情 `VEL VOL ATK DEC GEN BRE LPF MOD SHFT NORM`；Flags（UTAU 字符串 + 9 滑杆）；Curve `PITD DYN VOL ATK DEC GEN/GENC BRE/BREC LPF MOD SHFT/SHFC`。**内置合成器全部生效**；外部托管见第 5 节。 | `NotePropertiesControl`、`InstrumentSettingsDialog`、`InstrumentRenderer`；[截图 03/06/10](docs/screenshots/) |
| **修改 Instrument / Vocal 属性**（1.3.0）+ **类型互换**（1.4.0） | 轨头齿轮或右键 `属性...`：Vocal 可改名称/颜色/音量/声像/歌手/音素器/渲染器/resampler/wavtool/表达式图；Instrument 可改名称/颜色/音量/声像/音源/Flags（字符串 + 滑杆）；一次应用，命令型改动可撤销，轨头立即刷新并重新预渲染。**Track type** 下拉框与右键 `转换为乐器轨/转换为人声轨` 可把 Vocal ↔ Instrument 原地互换，音符与两侧设置全部保留、可撤销。 | `TrackSettingsViewModel/Dialog`、`InstrumentSettingsViewModel/Dialog`、`TrackChangeTypeCommand`、`TrackHeaderViewModel.OpenProperties/ConvertToInstrument/ConvertToVocal`；UI 测试 13 项；[截图 10/11/13/14](docs/screenshots/) |
| 音高：音符块 + 绘制 pitch | 音块 tone/tuning/portamento/vibrato/pitch points；Pitch Point 工具（5）/ Draw Pitch（Shift+1）在 PITD / SHFC 绘制；内置合成器 `cents = tone*100 + tuning + pitch points + PITD + SHFT/SHFC + vibrato + (V+MOD)`。 | `InstrumentRenderer`、`PianoRoll.axaml.cs`、`NotesViewModelHitTest`；验证日志 |
| 是 DAW：编曲/播放/导出 | 乐器（内置或 VST3/VST2/SF2）→ `RenderEngine` → `MixPlanner` per-track slot（hash 0）→ fader/pan/MixFx → `WaveMix`；播放、`Export WAV`、`Export Mixdown`、分轨、预渲染、波形同一链。 | 集成测试 7 项 |
| 名称 OpenDaw / 原版图标 | 窗口标题 `OpenDaw v1.4.0`、欢迎页 OpenDaw 品牌、产品/程序集 `OpenDaw`、`OpenDaw.exe`；应用图标为 OpenUtau 原版 `open-utau.ico`。 | `OpenUtau.csproj`、`Assets/open-utau.ico`；[截图 01/07](docs/screenshots/) |

---

## 4. 安装与来源（用户自行安装，无联接复用）

`dist/OpenDaw/Instruments` 是唯一的新乐器来源目录，与 `Singers`、`Resamplers`、`Wavtools`、`Dependencies`、`Plugins` 平级。**不扫描系统 VST 目录，不链接已安装 OpenUtau。**

```
Instruments/
  VST3/         .vst3 包（如 Dexed.vst3）
  VST/          64 位 VST2 .dll（如 Dexed.dll）
  SoundFonts/   .sf2（如 TimGM6mb.sf2）
```

1. 自己获取乐器（VST3 / 64 位 VST2 / SF2）。`dist` 为了歌曲 Demo 已预装三款免费音源（`VST3/SONFORM Facet.vst3`、`VST3/Dexed.vst3`、`SoundFonts/TimGM6mb.sf2`，许可见 `Instruments/Licenses/`），可随时删除或替换；其余乐器由用户自行安装。**不扫描系统 VST 目录，不链接已安装 OpenUtau。**
2. 乐器轨第 1 行打开选择器 → **Install...** → 选择包含乐器文件的文件夹：
   - `.vst3` 包或文件 → `Instruments/VST3`
   - 能通过 VST2 探测的 64 位 `.dll` → `Instruments/VST`
   - `.sf2` → `Instruments/SoundFonts`
   - 不可用文件（如 32 位 DLL、非 VST DLL）会列在 `跳过` 提示中；
   - 安装后自动重扫；也可手动复制到对应子目录后 `Rescan`。
3. 选择图块；轨头显示 `VST3 · hosted` / `VST · hosted` / `SF2 · hosted`，第 2 行保留来源类型。
4. 想立刻试 VST2：点击 `Install...`，选 `D:\ec\OpenDaw\tools\vsttest\dexed-vst2`（64 位 VST2 `Dexed.dll`，仅测试夹具，不在 dist 中）。
5. 歌曲 Demo 需要的人声：`dist/OpenDaw/Singers/whisper` 已随包复制（用户提供的日语 CVVC 声库）；声库原路径 `D:\ec\AAAAAutau\OpenUtau\Singers\whisper` 不参与运行时加载，也没有联接。若要换成自己的歌手，在 Vocal 轨属性或轨头选择即可。歌曲使用内置 `WORLDLINE-R` 渲染器，无需外部 resampler/wavtool。
6. 架子鼓音源已安装：`dist/OpenDaw/Instruments/SoundFonts/MuseScore_General-Drums-0.2.sf2`（MuseScore General Drums 0.2，MIT）。在 Instrument 轨选择器里选 **`MuseScore_General-Drums-0.2`**（`SF2 · hosted`），按 GM 鼓键位写音符即可；默认播放 Standard 鼓组。详细键位与许可见 1.4.0 小节及 `Instruments/Licenses/MuseScore_General_License.md`。

> 目录结构、边界与安全说明也写在 `dist/OpenDaw/Instruments/README.txt`、`Instruments/Licenses/` 及 `VST3/`、`VST/`、`SoundFonts/` 的 README 中；歌曲来源与许可见 [`demo/OpenDaw-Song-README.md`](demo/OpenDaw-Song-README.md)。

---

## 5. 第三方乐器托管（VST3 / VST2 / SF2，真实发声）

### 5.1 实现概览

| 来源 | 库（许可） | 安装位置 | 送入宿主的内容 | 实测夹具 |
|---|---|---|---|---|
| **VST3** | Vst3HostSharp 1.0.568-r（MIT）+ `Vst3Pont.dll` | `Instruments/VST3` | Note On/Off、力度（VEL）、初始 tuning/SHFT、DYN | Dexed 1.1.1 → peak 0.264、1567 ms |
| **VST2** | PluginUI.Host + PluginUI.Host.Vst2 0.5.0（MIT） | `Instruments/VST`（64 位 DLL） | MIDI Note On/Off、力度（VEL）、DYN | Dexed 0.9.1 → peak 0.262、1554 ms |
| **SoundFont** | MeltySynth 2.4.1（MIT） | `Instruments/SoundFonts` | Note On/Off、力度（VEL）、DYN；bank 0 / program 0；32 帧块 | TimGM6mb → peak 0.147、2243 ms |

- **扫描**：`InstrumentManager.ScanVst3/ScanVst2/ScanSoundFonts` 只读 `Instruments` 下的对应子目录（及 VST3/SF2 根目录直接放置的文件）。
  - VST3：`Vst3BundleInspector` 读 `moduleinfo.json`（Audio Module 子类 Instrument/Synth/Sampler/… → hosted；纯效果器 → not an instrument）。
  - VST2：`Vst2BundleInspector` 调 `Vst2Hosting.Describe`；`Category` / `SubCategories` 含 Instrument/Synth/… 且状态 Ok → hosted；效果器/32 位/加载失败 → not an instrument / unavailable。
  - SF2：`SoundFontBundleInspector` 用 MeltySynth 加载并统计 presets；失败 → unavailable。
- **渲染**：`InstrumentRenderer.TryRenderPart` 按 `SourceType` 分派：Builtin 走原合成器；VST3→`Vst3InstrumentRenderer`；VST→`Vst2InstrumentRenderer`；SoundFont→`SoundFontInstrumentRenderer`。外部源输出统一为 44.1 kHz 立体声 `float32`，`InstrumentPartAudio.Channels=2`；`RenderEngine` 用实际通道数注册到 `MixPlanner`（hash 0），波形投影/播放/导出/分轨全部复用。**1.3.0 修复**：`InstrumentRenderer.GetChannels`（内置=1，托管源=2）写入 `InstrumentPartRequest.channels` → `SlotSpec`，立体声 PCM 以交织立体声混音，不再被当作单声道槽复制（旧行为会把时长拉长一倍并使左右声道塌缩）；`RenderTracks` 分轨导出也补上音频轨并按真实通道数处理。
- **事件**：VST3 按采样精确事件；VST2 在 256 帧块内用 `MidiEvent.SampleOffset` 精确下发；SF2 在 32 帧块边界下发（约 0.7 ms 精度）。Note-off 与 Note-on 同采样时先 off 后 on。
- **力度**：VEL 0..200，默认 100；VST3 映射到 0..1（/127），VST2/SF2 映射到 1..127 MIDI 力度。
- **DYN**：三种外部源都按 dB 曲线（值/10 dB，-40..+14 dB）作用于混合后的立体声输出；实测 VST3 -12 dB 时 RMS 0.055 → 0.014。
- **线程**：VST3/VST2 的宿主调用分别串行化（原生/模块状态可能进程级全局）；避免预渲染、播放缓存与直接渲染并发踩踏。SF2 也串行化合成器调用。
- **失败处理**：包缺失、效果器、32 位 DLL、无输出、加载失败、非 float32 等都会 warning/error 并让 `RenderEngine` 标记 part 失败，不会静默替代成别的乐器。VST3/VST2 在进程内加载，插件崩溃无法隔离。

### 5.2 声音与截图

![VST3/VST2/SF2 乐器选择器](docs/screenshots/05-instrument-flyout.png)

![VST2 轨头](docs/screenshots/09-vst2-instrument-track.png)

![VST3 轨头](docs/screenshots/08-vst3-instrument-track.png)

### 5.3 适用范围（诚实边界）

| 项目 | 状态 |
|---|---|
| VST3 乐器（立体声、Note On/Off、力度、初始 tuning/SHFT、DYN） | **已实现并实测** |
| VST2 乐器（64 位、立体声、MIDI Note On/Off、力度、DYN） | **已实现并实测** |
| SF2 音色库（立体声合成、力度、DYN；默认预设：TimGM6mb 为 bank 0 / program 0，MuseScore General Drums 为 Standard 鼓组） | **已实现并实测**（另见鼓组探针） |
| 统一 `Install...` / 来源标注 / `hosted` 轨头 | **已实现并实测** |
| 插件编辑器 / 预设浏览器 / 参数自动化 | **未实现**；VST3/VST2 使用默认/上次状态；SF2 暂无预设切换器：普通 SF2 播放 bank 0 / program 0，打击乐 SF2 播放其默认鼓组（MuseScore General Drums = Standard，37 个鼓组中仅默认） |
| PITD / 音块 pitch points / 颤音 / UTAU flags 作用于外部源 | **未实现**；只作用于内置合成器。外部源只接收 VEL 与 DYN（VST3 另有初始 tuning/SHFT）。音高编辑内容仍保存在工程中，切回内置合成器即生效 |
| VST2 32 位 / 非 64 位模块 | 不支持（64 位 OpenDaw 无法加载 32 位 DLL）；安装时会跳过并提示，扫描时标为 unavailable |
| VST2 shell 模块（一个 DLL 多个插件） | 只列出第一个插件；其余不列出 |
| VST2 / VST3 效果器 | 列出为 not an instrument，不能作为乐器轨音源 |
| 插件隔离 | 进程内，无沙箱；只安装可信插件 |
| 立体声混音（1.3.0） | **已修复**：托管乐器的 `SlotSpec.channels=2`，播放/混音/分轨时长与左右声道正确；内置合成器仍为单声道 |
| 第三方插件/音源分发 | 除歌曲 Demo 预装的三款免费音源与用户提供的 whisper 外，不附带第三方插件/SF2/声库；均可自行移除。`tools/vsttest/dexed-vst2` 仅开发测试夹具，不在 dist 中 |

---

## 6. PIT 规则与重叠音符（1.1.0 保留）

- **PIT 参数**（音块 pitch point / 音符 pitch 曲线）：
  - 当前时间有多个音符（和弦/同音叠加/交叉）→ **必须先选中目标音符**才可编辑；未选中时不会修改任何音符。
  - 当前时间只有 1 个音符 → 无需预选，直接编辑并自动选中该音符。
  - 边缘点击按该音符时间夹取判断。
  - 默认生效；`编辑 > Lock editing of unselected notes > Pitch Points` 关闭后恢复自由编辑。
  - 逻辑：`NotePitchEditPolicy`；接入 `NotesViewModelHitTest.HitTestPitchPoint` 与 `PianoRoll` 左右键；测试 `NotePitchEditPolicyTest` 6 项。
- **重叠/重合音符**：Instrument 轨不把 `Prev.End > position` 当作错误；`Error=false`、`OverlapError=false`，正常颜色；Vocal 轨仍是单音重叠错误。`snapFirst` 只在 `Prev.End == position` 时吸附。
- **Note properties** 的音高/调音/滑音/颤音字段只针对选中音符。

---

## 7. 内置乐器与参数（原有能力）

- 10 个内置乐器：Velvet EP、Nova Saw、Neon Square、Glass FM、Aurora Pad、Nylon Pluck、Drawbar Organ、Sub Bass、Soft Strings、Crystal Bell；预设参数在 `InstrumentManager.CreateBuiltins()`。
- Flags（内置）：`g`(-100..100,0)、`B`(0..100,0)、`H`(0..100,0)、`A`(0..200,100)、`D`(0..100,0)、`S`(0..100,100)、`R`(0..200,100)、`V`(0..200,0)、`P`(0..100,86)；支持 `g-20 B35`、`g-20B35` 等。
- Curves：`PITD DYN VOL ATK DEC GEN/GENC BRE/BREC LPF MOD SHFT/SHFC NORM`；Note 表情：`VEL VOL ATK DEC GEN BRE LPF MOD SHFT NORM`。
- 音高：`tone*100 + tuning + SHFT(SHFT/SHFC 曲线) + pitch points + PITD + vibrato + (V+MOD)`；实测 PITD +1200ct → ×1.976、音块 +120ct → ×1.072、tuning +50ct → ×1.025。
- 外部源（VST3/VST2/SF2）参数边界见 5.3。

---

## 8. 数据目录（自包含，无联接）

| 目录/文件 | 说明 |
|---|---|
| `Singers/` | `whisper/` 为歌曲 Demo 复制自用户安装的日语 CVVC 声库（`character.txt` 显示名设为 `whisper`；音频/oto 未改；原声库条款适用）；其余为空 + README。`Resamplers/`、`Wavtools/`、`Dependencies/`、`Plugins/` 为空 + README，用户自行安装。不含任何本机 OpenUtau 联接。 |
| `Instruments/` | `VST3/`：SONFORM Facet 0.4.0 与 Dexed 1.1.1；`SoundFonts/`：TimGM6mb、MuseScore_General-Drums-0.2（架子鼓）；`VST/` 为空；`Licenses/`：AGPL/GPL/MIT 文本与 SONFORM README；`SONFORM-Facet-0.4.0-Source.zip`；其余由用户安装。 |
| `Demo/` | `OpenDaw-Song.ustx/.wav`、`audio/opendaw-song-drums.wav`、`stems/`（7 条）、歌曲 README/许可；原 `OpenDaw-Demo.ustx` 与保留会话 `OpenDaw-Live-Session*.ustx`。 |
| `Logs/`、`Cache/`、`Backups/` | 运行期数据，发布版已清空；`Logs/output.log` 是 VST3 原生桥日志。 |
| `prefs.json` | 发行包中 `RecentFiles` 为空（避免绑定构建机绝对路径），首次打开工程后自动记录；`RecoveryPath` 空；`UseTrackColor=true`；`DetachPianoRoll=false`；语言 zh-CN。安装版首次安装使用 `tools/installer/prefs-installer.json`，升级时保留已有 prefs。 |

整包可拷贝；没有联接需要解除。`tools/vsttest`、`tools/sonform-0.4.0`、`tools/drums`、`tools/SongBuilder` 不在 dist 内。

---

## 9. 构建与复现验证

环境：Windows x64、.NET SDK 10（10.0.403）。命名空间仍为 `OpenUtau.*`；程序集/产品为 OpenDaw。

```powershell
# 发布
dotnet publish OpenUtau\OpenUtau.csproj -c Release -r win-x64 --self-contained false `
  -p:PublishReadyToRun=false -p:DebugType=None -o dist\OpenDaw

# 无界面验证（51 项；fixtures 存在时含 VST3/VST2/SF2 检查；会重建 demo）
dotnet run --project tools\OpenDaw.Verify\OpenDaw.Verify.csproj -c Release -- "D:\ec\OpenDaw"

# 集成测试（7 项）
dotnet build OpenUtau.Test\OpenUtau.Test.csproj -c Debug
OpenUtau.Test\bin\Debug\net10.0-windows\OpenUtau.Test.exe -class OpenUtau.Core.Instruments.InstrumentRenderIntegrationTest

# PIT / 重叠规则（6 项）
OpenUtau.Test\bin\Debug\net10.0-windows\OpenUtau.Test.exe -class OpenUtau.Core.Ustx.NotePitchEditPolicyTest

# 无头 UI 测试（13 项：含属性对话框与 Vocal <-> Instrument 类型互换）
dotnet build OpenUtau.UiTest\OpenUtau.UiTest.csproj -c Debug
OpenUtau.UiTest\bin\Debug\net10.0-windows\OpenUtau.UiTest.exe -class OpenUtau.UiTest.InstrumentTrackUiTest
# 表达式图 / 音轨设置（4 项）
OpenUtau.UiTest\bin\Debug\net10.0-windows\OpenUtau.UiTest.exe -class OpenUtau.UiTest.ExpressionGraphEditorTest

# 歌曲 Demo（生成 demo/OpenDaw-Song.ustx、鼓循环、分轨与混音）
dotnet run --project tools\SongBuilder\SongBuilder.csproj -c Debug
```

- **测试夹具**：
  - `tools/vsttest/dexed/` — Dexed 1.1.1 VST3（`asb2m10/dexed` v1.1.1，LICENSE 随附）；同一构建已为歌曲安装到 `dist/OpenDaw/Instruments/VST3/`。
  - `tools/vsttest/dexed-vst2/Dexed.dll` — Dexed 0.9.1 x64 VST2（`asb2m10/dexed` v0.9.1，GPLv3；LICENSE 同）；仅测试，不在 dist。
  - `tools/vsttest/sf2/TimGM6mb.sf2` — TimGM6mb SoundFont（GPL，COPYING 随附）；同一文件已为歌曲安装到 `dist/OpenDaw/Instruments/SoundFonts/`。
  - `tools/sonform-0.4.0/` — SONFORM Facet 0.4.0 下载包（VST3、独立版、LICENSE、README、Source.zip）；同一 VST3 已安装到 dist 并随附源码包。
  - `tools/drums/` — MuseScore General Drums 0.2 的 SF2 与 MIT 许可；同一文件已安装到 `dist/OpenDaw/Instruments/SoundFonts/`。
  - 任一夹具缺失时对应测试/检查会安全跳过或返回；不影响其他测试。
  - UI 测试会在自己的数据目录写入一个极小的合成歌手 `UiTestSinger`（`OpenUtau.UiTest/bin/.../Singers`），只用于测试 Vocal 属性中的歌手切换；不进入 dist 或 src。
- 本机受限沙箱中 `dotnet` 需要完全权限；普通终端直接执行。
- 源码 `` 未包含 `OpenUtau.Test/Files`、`cpp/`、`Misc/`、`Logo/`、`.github/` 与非 `win-x64` 的 `runtimes/`；完整上游测试需从 OpenUtau 0.1.576 补齐。
- 主机应用设置 `CETCompat=false`（PluginUI.Host 建议：部分 VST2 与 CET 影子栈不兼容）。

---

## 10. 已知限制与后续

- **外部源**：无插件编辑器、预设、参数自动化；SF2 无预设/音色库切换；VST2 仅 64 位、仅 shell 首个；外部源不响应 PITD/pitch points/颤音/flags；进程内托管有崩溃风险；每次渲染重建外部源实例（VST3/VST2 用默认/上次状态）。
- **VST2 32 位**：不支持；将来可接入 `VST.NET2-Host` 的 32 位桥或 PluginUI 的 `LoadAnyArchitecture`（需要额外 worker 与构建配置）。
- **SF2**：可扩展为按 track 选择 bank/program/preset（`Synthesizer.ProcessMidiMessage` 已可用）；当前普通 SF2 固定 bank 0 / program 0，MuseScore General Drums 只播放默认 Standard 鼓组（其 37 个鼓组和 TimGM6mb 的其它 GM 音色尚不能在界面选择）。
- **PIT**：规则仅在 “Lock editing of unselected notes / Pitch Points” 开启时生效；PITD 绘制工具是轨道级曲线，不受选择规则限制。
- **Vocal**：除歌曲 Demo 自带的 `whisper` 外不带其他歌手、resampler、wavtool；需自行安装。原 `OpenDaw-Demo.ustx` 的人声轨仍为空。歌曲使用内置 `WORLDLINE-R`，不需要外部工具。
- **属性对话框**：Vocal 属性包含歌手/音素器/渲染器/resampler/wavtool/表达式图与音轨通用字段；Instrument 属性包含音源/Flags 与通用字段。Audio 轨没有独立属性对话框（右键仍可重命名、改色；轨头可调音量/声像）。音量/声像在属性对话框中与轨头一样直接更新，不在撤销栈内；名称/颜色/歌手/音素器/渲染器/音源/Flags 通过命令应用，可一次撤销。外部音源（VST3/VST2/SF2）的 Flags 仍只对内置合成器生效。
- **类型互换**：仅 **Vocal ↔ Instrument**；Audio 轨既不显示转换菜单，也会被转换方法拒绝。转换只改 `track_type` 与（必要时）补默认 `instrument_id`，不创建/删除/移动轨道或 part；**歌词不重写**，乐器轨常见的音名歌词转成人声后需编辑为假名并选择歌手/音素器；Vocal→Instrument 的歌词保留但乐器不读取。切换后需重新打开属性编辑另一类专属字段（歌手/渲染器或乐器/Flags）。右键快捷转换与对话框类型切换都可撤销；音量/声像若在同一次 OK 中修改仍为直接更新。
- **whisper 头像**：该声库没有头像图片，日志会出现 `Avatar can't be found`（原 OpenUtau 行为），不影响发声；界面显示占位图。`whisper` 的 `character.txt` 仅把显示名设为 `whisper`。
- **音频轨**：点击空音频轨不会弹文件选择器（拖入或导入）；沿用原版。
- **更新检查**：关闭 OpenUtau 上游更新；日志中的 `No active undoGroup to end.` 与钢琴卷帘 transient 绑定警告为上游既有行为。

---

## 11. 许可与致谢

- OpenUtau 0.1.576.0（tag `0.1.576` / commit `bc194b6`，MIT，Copyright (c) 2014 StAkira）——源码与人声/音频/UI/渲染基础；[`LICENSE`](LICENSE)、[`NOTICE.md`](NOTICE.md)。
- **Vst3HostSharp 1.0.568-r**（MIT，cuip / cuikp，<https://github.com/cuikp/Vst3HostSharp>）——VST3 进程内托管；`Vst3Pont.dll` 为其原生桥。
- **PluginUI.Host 0.5.0 + PluginUI.Host.Vst2 0.5.0**（MIT，Copyright (c) 2026 asm8086，<https://asm8086.github.io/PluginUI/>）——VST2 进程内托管；基于公开 VST 2.4 接口描述实现，不含 Steinberg SDK 代码。
- **MeltySynth 2.4.1**（MIT，Copyright (C) 2021 Nobuaki Tanaka；含 TinySoundFont、SFZero、C# Synth 版权）——SoundFont 合成；<https://github.com/sinshu/meltysynth>。
- **SONFORM Facet 0.4.0**（AGPL-3.0，Copyright WTdusk，<https://github.com/WTdusk/sonform-facet>）——电吉他 VST3；随 dist 安装（`Instruments/VST3/SONFORM Facet.vst3`），附 AGPL 文本、README 与 `Instruments/SONFORM-Facet-0.4.0-Source.zip`（对应源码），`tools/sonform-0.4.0/` 保留原始下载内容。AGPL 义务由该源码包与上游仓库满足；OpenDaw 不修改 SONFORM 代码。
- **Dexed 1.1.1**（GPLv3，Digital Suburban / asb2m10，<https://github.com/asb2m10/dexed>）——FM 合成器；dist 安装 VST3，附 GPL 文本；`tools/vsttest/dexed-vst2` 的 0.9.1 VST2 模块仅为测试夹具、不在 dist。
- **TimGM6mb**（GPL，Copyright Tim Brechbill，<https://github.com/arbruijn/TimGM6mb>）——SoundFont；dist 安装 `.sf2`，附 COPYING。
- **MuseScore General Drums 0.2**（MIT；MuseScore_General 由 S. Christian Collins 改编，包含 FluidR3 by Frank Wen、FluidR3Mono by Michael Cowgill 等署名；发布：<https://github.com/gaumondp/drumpersona-kits/releases/tag/musescore-general-drums-0.2>）——架子鼓 SF2；dist 安装 `Instruments/SoundFonts/MuseScore_General-Drums-0.2.sf2`，许可证 `Instruments/Licenses/MuseScore_General_License.md`（含完整署名）。
- **whisper** 声库——用户提供（`D:\ec\AAAAAutau\OpenUtau\Singers\whisper`），无独立许可文件；仅复制到 `dist/Singers/whisper` 让歌曲可直接播放，遵循原声库条款；如无再分发授权请移除。
- **MIT + NO CLAUDE License（MITNC-1.0）**——[`LICENSE-MIT-NO-CLAUDE.md`](LICENSE-MIT-NO-CLAUDE.md)：文本取自 [the-shop/mitnc](https://github.com/the-shop/mitnc)（Copyright (c) 2026 The Shop），版权行改为 OpenDaw contributors；用于 OpenDaw 原创新增部分与原创歌曲 Demo。**上游 OpenUtau 代码（及派生部分）继续按 MIT 许可**；第三方音源/声库/库不纳入 MITNC。MIT 许可与上游版权声明继续保留在 `LICENSE.txt` 与 `NOTICE.md`；本分支根 `LICENSE` 为 MITNC-1.0。
- 用户安装的 VST3/VST2/SF2、歌手声库、resampler/wavtool 遵循各自许可；OpenDaw 不联接复用。

---

## 12. 截图索引

| 截图 | 内容 |
|---|---|
| [01-welcome.png](docs/screenshots/01-welcome.png) | OpenDaw 欢迎页 |
| [02-demo-timeline.png](docs/screenshots/02-demo-timeline.png) | 演示工程：Audio + Vocal + 3 条 Instrument、波形与音符片段 |
| [03-instrument-pianoroll.png](docs/screenshots/03-instrument-pianoroll.png) | 乐器钢琴卷帘：音名、pitch 弯音、PITD/DYN、note properties；和弦无错误态 |
| [04-three-track-kinds.png](docs/screenshots/04-three-track-kinds.png) | 新建工程三类轨道 + 音频/人声/乐器按钮 |
| [05-instrument-flyout.png](docs/screenshots/05-instrument-flyout.png) | 乐器选择器：Built-in + Dexed VST3/VST2 + TimGM6mb SF2、来源筛选、`Install...`（测试截图；最终 dist 预装歌曲所需的三款免费音源 + SONFORM Facet） |
| [06-instrument-settings-flags.png](docs/screenshots/06-instrument-settings-flags.png) | **乐器属性与 Flags**（1.4.0）：音轨类型、名称/颜色/音量/声像、乐器音源、Flags 字符串 + 9 滑杆、曲线说明 |
| [07-live-app-original-icon.png](docs/screenshots/07-live-app-original-icon.png) | 实机 `OpenDaw.exe`：原版 OpenUtau 图标（标题栏）与演示工程（1.1.0 历史截图） |
| [08-vst3-instrument-track.png](docs/screenshots/08-vst3-instrument-track.png) | 测试夹具 Dexed VST3：轨头 `Dexed / VST3 · hosted` |
| [09-vst2-instrument-track.png](docs/screenshots/09-vst2-instrument-track.png) | 测试夹具 Dexed VST2：轨头 `Dexed / VST · hosted` |
| [10-instrument-properties.png](docs/screenshots/10-instrument-properties.png) | **Instrument 属性**（1.4.0）：Track type 下拉框、改名、改色、音量/声像、切换到 Sub Bass、Flags 编辑 |
| [11-vocal-properties.png](docs/screenshots/11-vocal-properties.png) | **Vocal 属性**（1.4.0）：Track type 下拉框、名称/颜色/音量/声像、歌手、音素器、渲染器、resampler/wavtool、表达式图 |
| [12-song-timeline.png](docs/screenshots/12-song-timeline.png) | **歌曲 Demo**《夜明けのギター / Dawn Guitar》在 OpenDaw 中打开：7 轨、鼓波形、whisper 人声轨、SONFORM Facet 电吉他轨与 `VST3 · hosted` 等 |
| [13-vocal-to-instrument.png](docs/screenshots/13-vocal-to-instrument.png) | **Vocal → Instrument 互换**：原 `Vocal 1` 轨切换为 `INST`，轨头变为 Velvet EP / `BUILT-IN · Keys` / Flags 行；音符与歌手设置保留 |
| [14-instrument-to-vocal.png](docs/screenshots/14-instrument-to-vocal.png) | **Instrument → Vocal 互换**：原 `Instrument 1` 轨切换为 `VOX`，轨头变为歌手/音素器/渲染器行；音符与 Sub Bass / `g-10` 保留 |

> 截图来自本仓库构建产物与无头/实机运行；界面部分中文、部分英文。

---

## 13. 打包与安装（1.4.0）

交付包位于仓库根目录：

| 文件 | 内容 | 生成方式 |
|---|---|---|
| `source.zip` | **纯源码包**：``（应用与测试源码）、`tools/SongBuilder/`、`tools/OpenDaw.Verify/`、`tools/installer/`（NSIS 脚本与 prefs 模板）、根 `README.md`、`NOTICE.md`、`LICENSE`、`LICENSE-MIT-NO-CLAUDE.md`。**不含** `demo/`、`docs/`、第三方素材与测试夹具（`tools/drums/`、`tools/sonform-0.4.0/`、`tools/vsttest/`）、`dist/`、根交付包本身、`bin/obj`、`debug.log` 与本地 NSIS 工具链 `tools/nsis/`。 | Python `zipfile`（ZIP_DEFLATED） |
| `application.zip` | `dist/OpenDaw/` 的便携发行版，顶层目录为 `OpenDaw/`；解压后直接运行 `OpenDaw.exe`。 | Python `zipfile`（ZIP_DEFLATED） |
| `installer.exe` | **NSIS 3.10** 安装器（Modern UI 2，简体中文）。按用户安装到 `%LOCALAPPDATA%\Programs\OpenDaw`，**无需管理员权限**；开始菜单创建 OpenDaw、OpenDaw Song Demo、Uninstall OpenDaw，桌面创建 OpenDaw；提供卸载器；新装写入 `prefs.json`（`RecentFiles` 为空），升级时保留已有 `prefs.json`；LZMA 压缩。 | `tools\nsis\nsis-3.10\makensis.exe tools\installer\OpenDaw.nsi` |

> **关于 `source.zip`**：它是纯源码包，不包含演示工程、截图/日志和第三方乐器/声库/测试夹具。因此本 README 中指向 `demo/`、`docs/`、`tools/drums/`、`tools/sonform-0.4.0/`、`tools/vsttest/` 的链接在 `source.zip` 内不可用——这些内容在 `application.zip`、`installer.exe` 或完整工作目录中。`` 之外的工具源码（SongBuilder、OpenDaw.Verify、安装脚本）在包内；`tools/SongBuilder` 若要在没有第三方音源的情况下运行，需要自行准备/安装这些乐器。

安装器行为：

- 双击后可选安装目录（默认 `%LOCALAPPDATA%\Programs\OpenDaw`），安装完成页可勾选运行 OpenDaw。
- 静默安装：`installer.exe /S /D=D:\OpenDaw`（`/D=` 必须是最后一个参数且路径不加引号）。静默卸载：`<安装目录>\uninstall.exe /S`。
- 交互卸载会明确警告：将删除安装目录中的全部内容，包括用户放入的乐器、声库、工程与 prefs；取消则不做任何删除。
- 卸载器同时清理开始菜单、桌面快捷方式与 `HKCU` 卸载注册项。
- **未签名**：Windows SmartScreen 可能提示“未知发布者”，选择“仍要运行”即可；没有代码签名证书，因此不伪造签名。
- `tools/nsis/` 是本地下载的 NSIS 3.10 工具链，不属于交付物也不进入 `source.zip`；重建 `installer.exe` 需要 NSIS 3.10 与已发布的 `dist/OpenDaw/`。

验证（1.4.0 打包时）：

- `installer.exe /S /D=D:\ec\OpenDaw\install-test` 静默安装成功：639 个发行文件 + `uninstall.exe`（共 640 个文件）；`Logs/`、`Cache/`、`Backups/` 均为空（发行前已清理运行期数据）；`OpenDaw.exe` 产品版本 1.4.0；`prefs.json` 中 `RecentFiles` 为空、`RecoveryPath` 为空；鼓组 SF2 与许可存在；安装后的 `OpenDaw.exe` 启动原 demo 正常（标题 `OpenDaw v1.4.0`，0 ERR）。
- 静默卸载 `/S` 后安装目录被清空（命令内等待卸载器子进程完成后再检查；约 1 秒）；开始菜单/桌面快捷方式与 `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenDaw` 清理（本沙箱禁止写入用户目录与注册表时，快捷方式/注册表项在受限环境内无法验证，实际安装由 NSIS 标准命令创建）。
- `application.zip` 含 639 个文件（顶层 `OpenDaw/`，无运行期日志/Cache），`OpenDaw.exe` 哈希与 `dist/OpenDaw/` 一致；`source.zip` 为纯源码（`` + 工具源码 + 根文档；无 `demo/`、`docs/`、第三方二进制、`dist/`、`bin/obj`、`tools/nsis/`、`debug.log`），可通过 `dotnet build OpenUtau\OpenUtau.csproj` 重建（需 .NET 10 SDK 与 NuGet 还原）。
