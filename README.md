# OpenDaw

> **GitHub `opendaw` 分支说明**：本分支 fork 自 [`openutau/OpenUtau`](https://github.com/openutau/OpenUtau) 的 tag `0.1.576`（commit `bc194b6`）。OpenDaw 的改动已应用到仓库根目录的 OpenUtau 源码（`OpenUtau/`、`OpenUtau.Core/`、`OpenUtau.Test/` 等）；上游原始 README 保存在 [`README-OpenUtau.md`](README-OpenUtau.md)。本分支是**纯源码分支**：不含 `demo/`、`docs/`、`dist/`、第三方音源/声库/测试夹具与发布压缩包（历史开发夹具与旧 Demo 不在仓库中）。仓库根 `LICENSE` 为 OpenDaw 的 **MITNC-1.0**（MIT + No Claude）；上游 OpenUtau 的 MIT 许可与版权声明保留在 `LICENSE.txt`。构建：`dotnet build OpenUtau\OpenUtau.csproj`。

> **DAW × OpenUtau** —— 基于 OpenUtau 0.1.576.0 源码构建的音频 / 人声 / 乐器一体化工作站。
> 保留原版人声调教、音素器、resampler、曲线与 flags 工作流，并加入真正的乐器轨：10 个内置合成器 + **进程内 VST3 / VST2 / SoundFont 托管**（乐器由你自行安装），支持编曲、播放、导出；人声保留音块 pitch 与 PITD 曲线编辑，乐器轨不提供锚点音高/PITD。

**版本**：OpenDaw 1.7.11（基于 OpenUtau 0.1.576）
**平台**：Windows x64（.NET 10，Avalonia 12）
**下载**：[GitHub Releases](https://github.com/cncncn78/OpenDaw/releases/tag/v1.7.11)（`win-x64.zip` 便携版 / `win-x64-setup.exe` 安装器 / `source.zip` 源码）
**许可**：OpenDaw 原创新增为 **MITNC-1.0**（MIT + No Claude）；上游 OpenUtau 及派生部分保持 MIT。

> **发布包是 clean 版本**：只包含 OpenDaw 应用、10 个内置合成器、运行所需库与许可/说明，以及空的 `Instruments/`、`Singers/` 等目录占位。**不附带任何第三方音源、VST 插件、SoundFont、人声库、Demo、文档或测试夹具**；这些需要你自行安装并遵守各自许可。

---

## 功能概览

### 轨道与编曲

- **Audio / Vocal / Instrument / Effects** 四种轨道；轨头图标、徽标（`VOX` / `INST`）、添加轨道与右键菜单均按类型区分。
- **Instrument 轨**：10 个内置合成器（Velvet EP、Nova Saw、Neon Square、Glass FM、Aurora Pad、Nylon Pluck、Drawbar Organ、Sub Bass、Soft Strings、Crystal Bell），以及用户安装的 VST3 / 64 位 VST2 / SF2 音源。
- **Vocal 轨**：沿用 OpenUtau 的歌手、音素器、渲染器、resampler / wavtool、表达式图、flags 与原版曲线流程。
- 人声轨保留音块 **pitch points / 调音 / 颤音 / 移调** 与钢琴卷帘 **PITD** 手绘曲线；乐器轨不提供锚点音高/PITD（音高由音高、调音与 SHFT 等音高表情决定），VEL 为可绘制曲线、DYN 为输出电平；外部托管音源按能力接收 VEL / DYN（VST3 另接收初始 tuning / SHFT）。
- 乐器轨可写和弦与重叠音符，重叠不会变灰报错；人声轨仍保持单声部重叠检查。
- PIT 选择规则：多个音符同时位置时需先选中目标音符再编辑音高参数；开启 “Lock editing of unselected notes / Pitch Points” 可关闭该规则。

### 乐器音源

- `Instruments/` 是 OpenDaw 自己的音源数据目录（与 `Singers/`、`Resamplers/`、`Wavtools/`、`Dependencies/`、`Plugins/` 平级），优先扫描。
- **本机音源自动识别（1.6.0）**：启动/Rescan 时自动扫描本机标准目录，识别已安装的乐器音源并直接列入选择器：
  - VST3：`C:\Program Files\Common Files\VST3`、`%APPDATA%\VST3`、`%LOCALAPPDATA%\Programs\Common\VST3`
  - VST2（64 位）：`Common Files\VST2`、`Common Files\VSTPlugins`、`Common Files\Steinberg\VstPlugins`、`Program Files\VSTPlugins`、`Program Files\Steinberg\VstPlugins`、`%USERPROFILE%\VSTPlugins`、`%APPDATA%\VSTPlugins` 等
  - SoundFont：`Common Files\SoundFonts`、`Program Files\SoundFonts`、`Documents\SoundFonts`、`ProgramData\SoundFonts`、`Music\SoundFonts`、`%APPDATA%\SoundFonts`
  - 也可用环境变量 `OPENDAW_SYSTEM_INSTRUMENT_ROOTS`（分号分隔多个目录）追加自定义位置。
  - 识别项只读引用原位置，**不复制**进 `Instruments/`；轨头/属性/选择器显示为 `system · hosted` 并注明自动识别；按完整路径去重；`Rescan` 重新扫描。效果器仍标 `not an instrument`；仅支持 64 位 VST2；首次扫描会加载 VST2 模块校验类型，可能需要几秒。
- 选择器内的 **Install...** 可安装 `.vst3`、64 位 VST2 `.dll`、`.sf2`；也可手动复制到 `Instruments/VST3`、`Instruments/VST`、`Instruments/SoundFonts` 后 **Rescan**。
- 轨头标注来源：`Built-in` / `VST3 · hosted` / `VST · hosted` / `SF2 · hosted`；效果器或不可用模块会标记并跳过。
- **乐器轨只显示当前音源能用的表情/参数**：内置合成器显示 `VEL/VOL/ATK/DEC/GEN/BRE/LPF/NORM/MOD/SHFT` 及 `DYN/GENC/BREC/SHFC`（VEL 为可绘制曲线、在音符起点采样）；VST3 显示 `VEL/SHFT` + `DYN`；VST2/SF2 显示 `VEL` + `DYN`；不提供 PITD/锚点音高；其他及自定义未知表情不显示。人声轨保持全部表情。
- **乐器参数（1.5.0）**：Instrument 属性对话框新增 **Instrument parameters** 面板。VST3/VST2 的原生参数（从插件枚举，跳过 hidden / read-only / program-change / bypass）以 0..1 滑杆显示，可逐个调整、Reset parameters；只把非默认值保存到工程的 `instrument_params`，渲染前按参数 id 调用 `SetParameterNormalized` / `SetParameter`，并计入乐器渲染缓存 hash（改参数只重渲染对应 part）。切换乐器会清空旧参数，撤销可恢复。内置合成器参数仍是 Flags 滑杆 + 表情/曲线；SF2 目前固定 bank 0 / program 0，没有连续参数。
- **参数自动化包络（1.6.1）**：Instrument 属性对话框 → **Edit automation...** 打开 **Instrument parameter automation** 编辑器。对 VST3/VST2 的任意原生参数：左键空白处添加包络点、拖动移动、右键点删除、`Clear lane` 清空当前参数；X 轴为工程时间（tick，网格按拍/小节，自动吸附到 1/4 拍），Y 轴为 0..1 归一化值。点之间线性插值，首尾值向外保持；没有点的 lane 使用静态参数值/插件默认值。OK 以一次可撤销命令写入轨道的 `instrument_automation`（只保存非空 lane，明文 YAML `.odpx`），并触发重渲染；渲染时在 256 采样块边界（约 5.8 ms）应用自动化值，因此自动化同样计入渲染缓存 hash。切换乐器会清空旧乐器的自动化，撤销可恢复。内置合成器（Flags/曲线）和 SF2（固定 bank 0/program 0）没有原生 VST 参数，自动化对话框会提示不可用；当前为块级分辨率，不是采样级自动化。
- **Ample Sound 和弦兼容（1.6.2）**：Ample Sound 吉他/贝斯插件（AGML、Ample Guitar M Lite 等，VST3 与 VST2）的 `Auto Legato` 参数默认值为 0.5；该默认值会让堆叠和弦只响一个音（本机实测三音和弦 `[55,59,62]` 与单音之和的相关度仅 ~0.88，中高音被吞），并额外增加和弦的 legato 处理开销。OpenDaw 现在对 Ample Sound 插件默认把 `Auto Legato` 置 0：Instrument parameters 中显示默认 0，状态栏会说明；渲染前若用户没有显式保存该参数也会自动关闭。用户显式设置/自动化 `Auto Legato` 时以用户值为准（设回 0.5 会恢复插件原行为，也可能重新出现只响一个音）。实测修复后三音和弦与单音之和相关度 VST2 0.878→0.960、VST3 AGML 0.885→0.956；420 音符三音和弦整段渲染从 11.9s 降到约 10.5s（单音整段约 10.6s）。注意：采样类插件整段渲染本身仍需数秒；内置合成器仍近乎即时。
- **分片间一键复制音符（1.6.3）**：在时间线/轨道区**右键一个分片** → **复制音符到分片...** 子菜单 → 选择目标分片（列出项目中其他所有分片，显示轨名、分片名与起始时间）。一键把源分片内的全部音符**深拷贝**到目标分片：源分片和源音符保留，目标分片已有音符保留；目标分片不够长时自动延长到能容纳副本；复制内容包括位置/时值/音高/歌词/tuning、pitch 点与颤音、音符表情、音素覆盖/索引；**不复制**分片级曲线、遮罩曲线或自动化包络；一次撤销会移除副本并恢复目标分片原时长；完成后选择自动切到目标分片。源分片没有音符或没有其他分片时子菜单给出禁用提示。
- **乐器选择器只保留乐器音源（1.6.4）**：用技术属性过滤 VST3/VST2 效果器、ARA-only 桥接和无法加载的模块，效果器不再出现在乐器选择器/本机自动识别列表中：
  - **VST3**：有 `moduleinfo.json` 时按 `Classes[].Sub Categories` 判断（`Instrument`/`Synth` 保留，`Fx` 丢弃）；没有 moduleinfo 时用 VST3 工厂类探测（`Vst3PluginInfo` 的 `PluginType == VstInstrument`、非 Fx-only、`CanLoadVst`），并行探测并设 **1.5 秒硬超时**，加载会卡死的插件不会拖住扫描；结果按 路径+时间戳 缓存。
  - **VST2**：按 VST2 category/subcategory 元数据（Instrument/Synth/Sampler/Piano/Organ/Drum/Guitar/Bass 等）判断，效果器类别直接过滤。
  - 内置合成器和 SoundFont 不受影响；选择器不再出现 `VST3 Effect` / `not an instrument` 条目；无法读取的 VST 模块进入 `ScanErrors` 并记日志，不再作为损坏的“乐器”显示。
  - 本机实测：系统自动识别从 10 项降到 **4 项**：`AGML`、`VOCALOID VSTi`、`XStudio Bridge`、`Ample Guitar M Lite`；`Auburn Sounds Graillon 3`（Fx）、`Vocoflex`、`VOCALOIDBridge`（OnlyARA）、SynthV 系列（加载失败/超时）均被过滤；扫描约 3.1 秒。`XStudio Bridge` 保留是因为其 VST3 工厂类报告 `VstInstrument`（桥接乐器，不是效果器）。
- **SoundFont 预设选择（1.6.5，摘取 PR #1 能力）**：SoundFont 乐器现在可在 Instrument 属性对话框的 **SoundFont preset (bank:patch)** 下拉框选择预设（bank 0–127 旋律、bank 128 GM 打击乐；MeltySynth 通过 MIDI Bank Select/Program Change 选择）。预设元数据与预设列表按 文件+时间戳 缓存，不再重复解析大 SF2；`instrument_preset` 存入轨道 `.odpx`，只保存非默认值也可（空 = 0:0）；预设计入乐器渲染缓存 hash；切换乐器会清空旧预设、撤销可恢复；预设修改可撤销（`TrackChangeInstrumentPresetCommand`）；渲染时按预设的 bank/program 选择通道音色（打击乐走 GM 通道 10）。
- **播放调度 + VST 状态/预设 + 录音（1.7.11）**：① **播放/渲染响应 Step 1**——播放 pass 先比较声乐短语与乐器分片的播放头优先级，先渲染覆盖/最近播放头的一组；乐器分片与缺失 chunk 按 `RenderPriority`（PlaybackBucket/Distance）排序，chunk 缓存按块保存；新增 `RenderMixdown`/`PreRender`/`Playback first audio ready` 计时日志；渲染线程的 `RealCurvesUpdated`/`RealCurveCoverage`/`PartRendered`/`WaveformReady` 通知统一投递到 UI 调度器并合并 WaveformReady（不再刷 `not on main thread` 警告）；被取消的整分片渲染在中断前先写缓存，已完成 PCM 不丢失。**Step 2（chunk 级 slot 提前开播/并行 worker）尚未做**。② **VST 插件状态/预设持久化**——`UTrack.InstrumentState`（base64）随 `.odpx` 保存并计入渲染 hash（`HashVersion` 4→5）；`Vst3InstrumentHost` 在渲染前 `SetState`，VST2 在渲染前 `SetState`（`.fxp`/`.fxb`）；属性对话框新增“载入预设/保存预设/清除状态”，支持 `.vstpreset`（VST3，`PluginUI.Host.Vst3.VstPreset` 读写 Comp 状态并按 moduleinfo CID 校验）与 `.fxp`/`.fxb`（VST2）；状态变更/换乐器清空与撤销通过 `TrackChangeInstrumentStateCommand`/`TrackChangeInstrumentCommand`；`InstrumentPresetService` 封装预设读写。**插件编辑器窗口仍未实现**。③ **录音→Audio 轨**——播放控制栏新增录音按钮：录制默认输入设备（44.1 kHz/16-bit/立体声 WAV，存 `<数据目录>/Recordings`）；再次点击停止并自动新建 Audio 轨 + `UWavePart`，起点为开始录音时的播放头 tick，可撤销；`AudioRecorder`/`RecordedAudioImporter` 在 Core，`MainWindowViewModel.ImportRecordedAudio` 入轨；**未做输入设备选择/录音监听**，低权限环境无硬件录音实测（入轨逻辑有单测）。
- **1.7.9 补漏（1.7.10）**- **1.7.9 补漏（1.7.10）**：① **真正修正 `InstrumentSettingsViewModel` 乐器属性提示**（1.7.9 因原文含损坏字符导致替换未生效；现已改为不再教用户在乐器轨画 PITD/锚点，说明 VEL 是可画曲线、在音符起点采样，DYN 为输出电平，三类托管音源提示同步更新）；② 顶部 **Batch** 菜单也按 `NoteBatchEditPolicy` 过滤（乐器轨不再显示 BakePitch/LoadRenderedPitch/ResetPitchBends/AutoLegato/FixOverlap 等；右键菜单此前已过滤）；③ 删除 `InstrumentRenderer.EvaluatePitchPoints` 死代码；更新 `InstrumentTrackUiTest` 过时注释。构建通过；未改渲染语义（缓存版本保持 4）。仍建议完成全量 UI/集成测试后再做 IX/A/B（见路线建议）。
- **1.7.8 回归修复（1.7.9）**：① **缓存版本号 3→4**——1.7.8 改变了渲染结果（乐器轨去掉 PITD/锚点、VEL 曲线生效），但 hash 版本仍是 3，旧 1.7.7/1.7.8 磁盘缓存可能复用旧音频导致“改完没效果”；现在版本升到 4，旧 3 版条目自动忽略/淘汰，并新增旧版本条目忽略测试；旧工程如仍听到旧弯音可先“清除缓存”。② 乐器轨 `IsExpSupported` 改为按乐器钢琴卷帘描述符判定，避免从人声轨转来的旧渲染器误报 VEL 不支持；③ 乐器轨隐藏 `R`/`I` 切换音高/最终音高快捷键与锚点 hover 手形光标；④ 修正 README 中仍教用户画 PITD/锚点、以及“三种轨道/旧测试清单”的过时表述（乐器属性提示的原文含损坏字符，1.7.9 未匹配成功，已在 1.7.10 真正补齐）。`InstrumentVelocityCurveTest` 3、`InstrumentExpressionPolicyTest` 7、`NoteBatchEditPolicyTest` 4、`InstrumentDiskCacheTest` 4、`InstrumentChunkTest` 5、`InstrumentXSupportTest` 5 通过。
- **乐器轨：删除锚点音高 + VEL 可绘制曲线（1.7.8）**：① **锚点音高/手绘音高从乐器轨移除**——`PITD` 曲线不再出现在乐器轨表达式列表；内置乐器渲染器不再应用 `PITD` 曲线和音符锚点（`EvaluatePitchPoints` 不再参与），音高只由 `tone + tuning + SHFT` 等音高表情决定；钢琴卷帘对乐器轨隐藏音高锚点工具/手绘音高工具、音高曲线显示/最终音高显示、Pitch Overwrite、音高锚点锁定、BakePitch/LoadRenderedPitch/ResetPitchBends；VST3/VST2/SF2 本来就不支持。② **VEL 变成可画曲线**——乐器轨的钢琴卷帘把 `VEL` 作为可绘制曲线通道（0–200，默认 100；`GetPianoRollDescriptor` 返回 Curve 描述符），Note Properties 仍保留每音符 VEL 数值属性；内置/VST3/VST2/SF2 渲染器在音符起点读取 VEL 曲线（有曲线点优先，否则回退每音符 VEL，否则 100），DYN 仍是后级电平曲线。`InstrumentVelocityCurveTest` 3、`InstrumentExpressionPolicyTest` 7、`NoteBatchEditPolicyTest` 4 通过；缓存/分块/隔离测试保持通过。
- **乐器渲染进一步加速（1.7.7，参考开源 DAW 的常驻插件/冻结缓存思路）**：① **常驻 worker daemon**——乐器渲染 worker 不再随每次渲染 pass 销毁，而由整个编辑器进程共享；每次 pass 的工程快照文件变化时 worker 只重新解析快照，进程不重启。② **VST3 插件实例缓存（worker 内）**——同一乐器/音色/参数/曲速/拍号状态下，VST3（含 IX）宿主实例在分块、分片、多次渲染 pass 之间复用（按状态 key 缓存，最多 8 个，LRU 淘汰），不再每次编辑/重放都重新初始化插件。③ **延迟快照**——全部分片/块命中内存或磁盘缓存时不再写工程快照、不启动 worker。④ 仍保留原生崩溃隔离：worker 崩溃只失败当前请求，下一个请求自动重启 worker。**参考**：Tracktion Engine 的常驻插件图/冻结缓存（`FreezePoint`）与离线 `Renderer`、Ardour 常驻 `Processor` 链、LMMS 常驻乐器实例、JUCE `ARAHostModel`/Tracktion `plugins/ARA` 的 ARA2 宿主实现。**ARA Bridge 未在本版完成**：OpenDaw 仍是纯 .NET/VST3 宿主，未实现 ARA2 宿主（文档控制器、音频访问、播放区间/transport 同步、ARA 插件加载）；Tracktion/JUCE/Ardour 的 ARA 宿主都是原生 C++ 大子系统，1.7.x 无法塞入；**IX 目前仍不出声**，需要后续专门做原生 ARA/transport 宿主（建议作为一个大版本计划）。
- **分片内部再切成音符组小块分别缓存（1.7.6，DiffSinger 风格）**：乐器分片（part）内部按**休止/间隙**再切成音符组小块（chunk）：任意空隙都会断开新块（与 DiffSinger phrase 类似；不做偏好合并，主进程与 worker 切分规则一致）；连续/密集片段按 **8 秒或 64 个音符**封顶继续切块；跨块的音符仍完整留在所属块，重叠尾巴在拼装时**相加**。每块有独立内容 hash 与缓存条目（内存 + `Cache\instrument-pcm\<hash>.f32/.json`，`HashVersion=3`）；修改某一块的音符只会让该块 hash 变化，其余块继续命中缓存；拼装后的 PCM 以分片 hash 发布给播放/导出。VST3（含 IX）在同一个 worker 请求里复用**一个插件实例**渲染同一分片的多个缺失块，避免每块重新初始化插件；其他音源逐块走原渲染器。**说明**：块 hash 仍包含整分片的 DYN/表情等曲线（改曲线会使该分片所有块失效，改音符只影响所属块）；单块分片仍走 1.7.5 的整分片磁盘缓存路径。新增 `InstrumentChunkTest` 5 项（休止切块/重叠合并、连续长段封顶、只失效被改块、拼装偏移/重叠、RenderMixdown 分块缓存）；`InstrumentDiskCacheTest` 3、`InstrumentRenderCacheTest` 3、`InstrumentXSupportTest` 5 通过。
- **乐器分片渲染结果写入磁盘缓存（1.7.5）**：乐器轨仍按**分片（part）**分别渲染（每个分片一个请求；内置合成器 / VST3 / VST2 / SF2 均同）；每个分片渲染完成后，除原有内存 LRU 外，还写入磁盘缓存 `Cache\instrument-pcm\<hash>.f32`（float32 PCM）与 `.json`（通道、偏移、时长、采样率、版本），缓存键是包含乐器/音色/参数/自动化/曲速/拍号/音符/曲线/源文件时间戳/工程末尾的分片内容 hash（`HashVersion=2`）。**重启应用或重新打开工程后，未改动的分片直接读磁盘缓存，不再启动 VST3/IX 等插件重渲染**；只改某个分片时仅该分片 hash 变化并重算；磁盘缓存上限默认 **1 GB**，按最近写入时间 LRU 淘汰；写缓存失败不影响播放/导出；在“清除缓存”/清空 Cache 目录时一并清除。**说明**：当前分片内部仍整体重算（改一个音符会使该分片 hash 变化并重算整个分片）；跨分片的重算隔离已生效。`InstrumentDiskCacheTest` 3 项（写盘/清内存后重启读取、损坏/过期条目忽略、磁盘上限淘汰）；`InstrumentRenderCacheTest` 3 项、`InstrumentXSupportTest` 5 项通过。
- **Instrument X（IX）音色/速度修复与渲染加速（1.7.4）**：**音色**——属性对话框为 Instrument X 增加“音色（已安装的乐器扩展）”下拉框，读取 `%APPDATA%\Dreamtonics\Instrument X\databases\meta` 中已安装的 19 个扩展，选择结果保存在 `instrument_preset`（参与渲染缓存 hash、可撤销）；渲染前由 `InstrumentXSupport` 把所选扩展（`mainRef.database`）、**工程 BPM/曲速表**（`time.tempo`，tick→blick 转换）、**拍号**（`time.meter`）、采样率（44100）和 `renderEnabled=true`、`araBridgeEnabled=false`（OpenDaw 非 ARA 宿主）写入 IX 插件状态，保留 JUCE 二进制后缀。**速度**——VST3 音符事件现在填写 `ppqPosition`（此前全为 0，导致 IX 等 tempo-aware 乐器内部 BPM 错乱），并对所有 VST3 乐器设置离线处理模式（`ProcessMode=2`）；Instrument X 的 2080 个 `MIDI CC` 伪参数不再出现在参数面板。**列出可靠性**——VST3 无 moduleinfo 插件的属性探测超时由 1500ms 提到 5000ms，IX 不再因探测偶发超时从乐器列表消失。**渲染速度**——乐器渲染 worker 由“每个分片新起进程并重新读快照”改为**每次渲染 pass 一个常驻 worker 服务**（`--instrument-worker-server`，快照只解析一次、进程复用；worker 崩溃仍只标记当前分片失败并在下一分片自动重启，隔离语义不变）。说明：IX 是预渲染乐器（不接受宿主 MIDI，谱面/项目在插件状态内）；本版同步其扩展与速度状态，未实现插件编辑器/ARA Bridge 宿主。
- **导出文件写入C盘修复（1.7.3）**：除工程保存外，**音频导出（整曲混音、分轨 WAV）与 MIDI 导出**此前仍由低完整性主进程直接写目标文件，因此导出到 C 盘桌面/文档/下载或其它受保护目录会失败。现在统一走“先写可写临时文件（`Backups\.export-*.wav` / `.export-midi-*.mid`）→ `Ustx.CopyFileToTarget` 尝试直接复制 → 被拒绝（`UnauthorizedAccessException`/`IOException`/缺目录）时用 `runas` 提权副本 `--elevated-save <temp> <目标>` 复制”的路径；自动创建目标目录（如工程的 `Export\`），提权副本会先清除目标只读属性再覆盖。工程保存/另存为/`.ustx` 导出继续使用同一提权复制；普通桌面/非受保护目录仍为直接复制。自动保存仍回退 `Backups`；DiffSinger 脚本导出（多文件）本次未纳入提权复制。
- **乐器渲染进程隔离（1.7.2）**：乐器渲染不再在主进程里直接加载/运行 VST3/VST2/SF2/内置合成器，而是每个乐器分片在**独立进程**中渲染：主进程写一份工程快照，启动 `OpenDaw.exe --instrument-worker <request>`（不初始化 Avalonia/音频/效果扫描/单实例），worker 渲染完把 float32 PCM + 结果 JSON 写到 Cache 后退出，主进程读取 PCM 交给播放/导出；同一渲染 pass 只写一次工程快照。若插件/worker 崩溃、超时（180 秒）或没有返回结果，主进程只把该分片标记失败并记录警告（其他分片各自使用独立 worker 继续），**编辑器/音频/工程不会跟着崩溃**；下一次渲染会重新启动 worker。主进程不再因为乐器渲染路径加载插件。测试/非 OpenDaw 宿主（`OPENDAW_INSTRUMENT_WORKER` 未设置且没有 OpenDaw.exe worker）保留原进进程渲染路径；`OPENDAW_DISABLE_INSTRUMENT_ISOLATION=1` 可强制进进程（调试用）。`InstrumentIsolationTest` 3 项：worker 分进程渲染、模拟 worker 崩溃后主进程存活且后续渲染恢复、`RenderMixdown` 使用 worker PCM。说明：乐器**扫描/参数面板/效果器处理**目前仍在主进程（本次只隔离乐器渲染）；第三方效果器宿主后续可同样隔离。
- **C盘/受保护目录保存修复（1.7.1）**：本机会话里的 OpenDaw 运行在低完整性/沙箱令牌下（Edge/QQ/OpenDaw 等都为 Low integrity），Windows 拒绝直接写入 `C:\Users\...`（桌面/文档/下载）或其它普通目录；此前只能写应用自己的 `Backups`。现在 `Ustx.Save` 先正常直接写；若被拒绝（`UnauthorizedAccessException`），先序列化到 `Backups\.elevated-save-*.tmp`，再通过 Windows `runas` 启动**提权副本**（同一 `OpenDaw.exe --elevated-save <temp> <目标>`，只负责复制并退出，不启动界面/单实例检查），把文件写到用户选择的位置（C盘桌面/文档/下载、D盘普通目录等），成功后正常标记工程已保存、路径与撤销状态；UAC 被取消时仍回退到原有恢复副本提示。直接写入被允许的环境（普通桌面会话/非受保护目录）完全不变。自动保存仍按原逻辑：目标不可写时回退 `Backups`，不会每 30 秒弹 UAC。`Save As`/`.ustx` 导出（内部调用 `Ustx.Save`）同样受益。
- **效果轨崩溃/卡死修复（1.7.0）**：效果轨对话框不再在 UI 线程同步扫描/加载第三方 VST（此前打开对话框时同步探测 VST3/VST2，可能卡死/闪退）。现在内置 EQ/压缩/混响立即显示，VST3/VST2 效果在**后台线程**扫描完成后异步追加到列表；探测慢/崩溃的 VST3 只影响独立探测进程，不阻塞界面。单实例检测同时忽略**已退出、无窗口或未响应**的残留进程，崩溃/卡死后可以直接重新打开，不会再被旧进程锁住。
- **单实例检测修复（1.7.0）**：修复旧进程被强制结束后仍残留在进程列表（已退出但句柄未释放）导致新版本启动时误报 `Process OpenDaw already open` 并退出的问题；现在只把仍存活的其他实例当作已打开，残留的已退出进程不会再阻止启动。
- **效果轨（1.7.0）**：新增第四种轨道 **Effects/效果轨**。新建时必须选择作用对象（仅音频/人声/乐器轨，不可作用于效果轨）；一条效果轨支持**多个效果器串联**（EQ → 压缩 → 混响等，按链条顺序），多条效果轨指向同一目标时按工程轨道顺序依次处理；效果轨本身不发声。效果器来源：**OpenDaw 内置效果器**（EQ、压缩器、混响，使用 SignalChain 的 BiquadEQ/SimpleCompressor/Freeverb 默认参数）和 **VST3/VST2 效果插件**（与乐器共用 Instruments/系统目录扫描，按 moduleinfo Fx / 工厂 VSTEffect / VST2 非乐器元数据过滤；VST3/VST2 音频输入输出在 ≤256 帧块上处理）。链路在播放（RenderMixdown 实时）和导出（RenderMixdown 导出、RenderTracks 分轨导出）中都会实际处理目标轨音频；未选目标、未启用效果、被静音的效果轨或非法目标自动旁路。效果链/作用对象编辑可撤销（`TrackChangeEffectSettingsCommand`），创建/编辑对话框（Effect Track）与轨道头 `FX → 目标 · N effects` 入口；`.odpx` 保存 `effect_target_track_no` 与 `effect_chain`。
- **新项目零轨道（1.7.0）**：新建工程不再默认建立音频/人声/乐器轨，四类轨道（音频/人声/乐器/效果）全部由用户点击轨道添加区手动建立；打开旧工程（`.odpx`/旧 `.odp`/`.ustx`）与模板保持原有轨道。测试用 `TestProject`/`MainWindowTest` helper 保留旧默认轨语义。
- **播放高亮所有当前位置音符（1.7.0）**：播放时不再只高亮单个音符，当前位置所有发声的音符（例如堆叠和弦/多个叠置音符）一起高亮，并一起淡出/弹跳；由 `NotesViewModel.FindVoiceNotesAtTick` + NotesCanvas 多音符集合实现。
- **工程后缀改为 `.odpx`（1.7.0）**：`.odp` 与演示文稿（OpenDocument/ PowerPoint）后缀冲突，默认工程格式、保存/另存为/自动保存/崩溃备份/恢复、文件关联（HKCU，安装器/卸载器）与文件对话框均改为 `.odpx`；**旧 `.odp` 仍可打开**（内容识别），旧 `.odp` 自动保存/备份仍可被恢复识别；`.ustx` 仍仅作为旧工程/导出，不接管关联。旧 `.odp` 关联若仍指向 OpenDaw 会在安装/卸载时清理（仅当指向 OpenDaw.Project）。
- **MIDI 导入自动映射 GM 乐器（1.6.6，摘取 PR #1 能力）**：通过“打开工程”导入 `.mid` 时，带 ProgramChange（以及 Bank Select CC0）的 MIDI 轨道会使用本机第一个可用的 SoundFont，并映射到对应 `bank:patch` 预设成为 Instrument 轨（GM 打击乐通道 10 → bank 128；只有预设存在时才映射），其余轨道仍按 Vocal 导入。`LoadProjectWithInstruments` 用于新工程导入，旧的 `LoadProject` 保持原样（测试/兼容）；`ReadTrackProgram` 可单独读取轨道的通道/银行/音色号。MIDI 曲速表导入主线本来已有。
- **乐器轨隐藏并禁止** 人声/音高锚点相关工具：`自动连奏`、`修复重叠音符`、`将手绘音高转换为锚点音高`（Bake Pitch）、`Load Rendered Pitch`、`Reset Pitch Bends`，以及音高锚点/手绘音高工具栏与快捷键；这些在人声轨保留。
- **乐器轨不再自动避让/缩短已有音符**（1.4.2）：在已有音符上画新音符不会缩短旧音符；拖动边缘进入相邻音符也不会自动裁剪/移动邻居。乐器轨可自由叠和弦与重叠音符；人声轨保留原来的单声部自动避让行为。
- 边界：无插件内嵌编辑器、预设浏览器；参数自动化仅支持 VST3/VST2 原生参数（1.6.1，块级 ~6 ms，非采样级；内置合成器/SF2 无原生参数自动化）；VST2 仅 64 位且 shell 模块只列第一个；SF2 支持 bank:patch 预设选择（bank 128 为 GM 鼓组）；VST 插件状态/预设持久化见 1.7.11；所有乐器源都不使用 PITD / 音块 pitch points；VST 音源不响应颤音 / flags；进程内托管，仅安装可信插件。

### 属性与轨道类型互换

- **Vocal / Instrument 属性对话框**（轨头齿轮或右键 `属性...`）：音轨名称、颜色、音量（dB）、声像，以及各自专属字段（Vocal：歌手/音素器/渲染器/resampler/wavtool/表达式图；Instrument：音源/Flags）。
- **原地 Vocal ↔ Instrument 互换**（属性对话框 Track type 下拉框，或轨头右键 `转换为乐器轨` / `转换为人声轨`）：不新建轨道，不移动/删除 part；音符、歌词、曲线、两侧的设置全部保留，可撤销。Audio 轨不参与转换。
- 歌词不重写：乐器轨常用的音名歌词转为人声后，需要像原版一样编辑为歌词/假名并选择歌手与音素器。

### 工程文件

- **`.odpx`**（1.7.0 起；旧 `.odp` 仍可打开）：新建/另存为默认格式。`.odp` 与演示文稿后缀冲突，因此工程格式改为 `.odpx`；旧 `.odp` 工程与旧自动保存/备份仍可打开和恢复。内容仍是**明文 YAML**（USTX schema），原版 OpenUtau 不会默认接管。
- 旧 `.ustx` 仍可打开/导入/拖放；模板与旧工程夹具保持 `.ustx` 兼容。自动保存（`-autosave.odpx`）、崩溃备份（`-backup.odpx`）与恢复也使用 `.odpx`。
- **文件关联**：OpenDaw 启动时把 `.odpx` 关联到当前 `OpenDaw.exe`（仅 HKCU，无需管理员；安装器同样注册，卸载器仅在 `.odpx` 仍指向 `OpenDaw.Project` 时清理）。**完全不接管 `.ustx`**：应用、安装器、卸载器都不写、不改、不删 `.ustx`。便携版启动时会把 `.odpx` 指向当前副本；`OpenDaw.exe --register-odp` 可只注册 `.odpx` 后退出。
- **保存失败保护与自动保存兜底（1.4.4）**：目标文件夹写入被拒绝时（例如 Windows 安全中心“受控文件夹访问/勒索软件防护”阻止写入桌面/文档），保存失败提示会说明原因并提示另存到其他文件夹或允许 `OpenDaw.exe`；同时自动把当前工程另存一份到应用自己的 `Backups\<工程名>-unsaved-时间.odpx` 并在提示中给出路径。自动保存（每 30 秒）若无法写到工程目录，会自动改写到 `Backups\<工程名>-autosave.odpx`，不再丢失进度；`DocManager` 只在真正写成功后才标记已自动保存。
- **崩溃恢复/自动保存的路径修复（1.4.3）**：从 `*-autosave.odpx` / `*-backup.odpx`（或旧 `.ustx` 备份）恢复时，工程会回到原工程路径；原工程不存在时作为未命名工程，保存时走另存为，不再把 `-autosave.odpx` 当作工程文件回写。恢复后的工程会标记为未保存并在关闭时提示保存。保存失败时不会改动工程的已保存状态或路径。
- **另存为 OpenUtau 工程（`.ustx`，不含乐器轨）**：文件菜单入口。导出副本中移除全部 Instrument 轨及其 part 并重排轨道号；保留 Vocal 与 Audio 轨，以及 Vocal 的歌手、音素器、渲染器/resampler/wavtool、名称/颜色/音量/声像、TrackExpressions、表达式图、音符/歌词；原 `.odpx` 工程不被修改。

### 混音与其他

- 立体声托管乐器按真实通道数进入混音与分轨导出；`RenderTracks` 同时导出音频轨。
- 沿用原版 OpenUtau 图标；界面语言、主题与快捷键沿用上游。
- 已关闭 OpenUtau 上游更新检查，避免把 OpenDaw 误更新成不兼容的原版。

### 性能：乐器渲染缓存（1.4.1 起）

- **内容寻址 hash**：乐器轨每个 part 的 PCM 由「乐器 id/来源/插件或 SF2 文件指纹 + Flags + 速度/拍号 + part 位置/时长 + 曲线 + 音符/表情/颤音/音高数据」共同决定；其中任一改变都会生成新 hash，只重渲染被修改的 part。音量/声像/FX/Mute/Solo 在渲染后由混音链处理，不会让缓存失效。
- **两层缓存**：`MixPlanner` 的会话缓存（预渲染 → 播放、重复导出）和共享 LRU 缓存（播放 → 导出、停止后再次播放、不同 `MixPlanner` 之间复用），默认上限 256 MB。命中时直接发布已有 PCM，不再实例化 VST3/VST2 插件或重新合成 SF2/内置合成器。
- **实测**（本机，Dexed VST3，16 音符 / 8 秒）：首次渲染约 **160 ms**；命中缓存后整轨混音约 **0–1 ms**。首次渲染未修改内容时仍走原路径，因此音质与时间线完全一致。
- 该缓存思路参考了 **DAWNOU** 参考实现中的内容寻址 PCM 槽/缓存与「取消但不释放旧 CTS」处理；本项目按其现有 USTX/`MixPlanner` 结构实现，未复制其代码。

---

## 使用

1. 解压 `OpenDaw-1.7.11-win-x64.zip` 并运行 `OpenDaw\OpenDaw.exe`；或运行安装器（简体中文、未签名；按用户安装到 `%LOCALAPPDATA%\Programs\OpenDaw`，无需管理员）。安装器参数：`/S /D=D:\OpenDaw`（`/D=` 必须在最后且路径不加引号）；静默卸载：`"<安装目录>\uninstall.exe" /S`。
2. 安装自己的音源：
   - 乐器：Instrument 轨第一行 **Install...**，或手动复制到 `Instruments/VST3`、`Instruments/VST`、`Instruments/SoundFonts`；
   - 人声：把声库放到 `Singers/`，resampler / wavtool 放到 `Resamplers/`、`Wavtools/`，然后在 Vocal 轨选择。
3. 新建或打开工程；默认另存为 `.odpx`。需要交给原版 OpenUtau 时，用文件菜单的 **另存为 OpenUtau 工程（.ustx，不含乐器轨）**。

> 安装目录同时是数据目录；卸载会移除安装目录中的全部内容（包括你添加的乐器、声库、工程与设置）。升级或保留数据请先备份。

---

## 构建与测试

需要 .NET 10 SDK；Windows x64。源码仓库是 OpenUtau 0.1.576 的 fork，OpenDaw 改动在仓库根目录的 `OpenUtau/`、`OpenUtau.Core/`、`OpenUtau.Test/` 等。

```powershell
dotnet build OpenUtau\OpenUtau.csproj -c Release
# 测试（Debug 构建后直接运行各测试可执行文件，-class 指定测试类）
dotnet build OpenUtau.Test\OpenUtau.Test.csproj -c Debug
dotnet build OpenUtau.UiTest\OpenUtau.UiTest.csproj -c Debug
OpenUtau.Test.exe -class OpenUtau.Core.Editing.OpenUtauExportTest
OpenUtau.UiTest.exe -class OpenUtau.UiTest.InstrumentTrackUiTest
```

- 无界面验证：`tools/OpenDaw.Verify`（内置合成器、PIT 规则、VST3 / VST2 / SF2 托管、混音/分轨等）。
- 安装器：`tools/installer/OpenDaw.nsi`（NSIS 3.10；本地 `makensis.exe` 构建；`prefs-installer.json` 为首次安装的 prefs 模板）。
- 测试需要外部音源/声库时使用本地测试夹具；这些夹具**不在发布包**内，缺失时会安全跳过或返回。
- 当前测试：核心 `NoteBatchEditPolicyTest` 4 项、`InstrumentExpressionPolicyTest` 6 项、`OpenDawProjectExtensionTest` 1 项、`OpenUtauExportTest` 2 项；UI `InstrumentTrackUiTest` 13 项、`ExpressionGraphEditorTest` 4 项。

---

## 目录

| 路径 | 内容 |
|---|---|
| `OpenUtau/`、`OpenUtau.Core/`、`OpenUtau.Test/`、`OpenUtau.UiTest/` | OpenDaw 修改后的 OpenUtau 源码与测试 |
| `tools/OpenDaw.Verify/` | 无界面核心验证工具 |
| `tools/installer/` | NSIS 安装脚本与首次安装 prefs 模板 |
| GitHub Releases | `OpenDaw-1.7.11-win-x64.zip`、`OpenDaw-1.7.11-win-x64-setup.exe`、`SHA256SUMS.txt`、发布说明 |
| Release `source` 资产 | 纯源码（源码、工具源码、README/NOTICE/许可）；不含 Demo、文档、第三方二进制或测试夹具 |

---

## 许可与致谢

- **OpenUtau 0.1.576.0**（tag `0.1.576` / commit `bc194b6`，MIT，Copyright (c) 2014 StAkira）——源码与人声/音频/UI/渲染基础；上游 MIT 文本见 `LICENSE.txt`，完整说明见 [NOTICE.md](NOTICE.md)。
- **Vst3HostSharp 1.0.568-r**（MIT，cuip / cuikp，<https://github.com/cuikp/Vst3HostSharp>）——VST3 进程内托管；`Vst3Pont.dll` 为其原生桥。
- **PluginUI.Host 0.5.0 + PluginUI.Host.Vst2 0.5.0**（MIT，Copyright (c) 2026 asm8086，<https://asm8086.github.io/PluginUI/>）——VST2 进程内托管；基于公开 VST 2.4 接口描述实现，不含 Steinberg SDK 代码。
- **MeltySynth 2.4.1**（MIT，Copyright (C) 2021 Nobuaki Tanaka；含 TinySoundFont、SFZero、C# Synth 版权）——SoundFont 合成；<https://github.com/sinshu/meltysynth>。
- **MIT + NO CLAUDE License（MITNC-1.0）**——[`LICENSE-MIT-NO-CLAUDE.md`](LICENSE-MIT-NO-CLAUDE.md)：文本取自 [the-shop/mitnc](https://github.com/the-shop/mitnc)（Copyright (c) 2026 The Shop），版权行改为 OpenDaw contributors。用于 OpenDaw 原创新增部分；**上游 OpenUtau 代码与派生部分继续按 MIT 许可**；第三方乐器、声库、resampler/wavtool、库不纳入 MITNC。GitHub 分支根 `LICENSE` 为 MITNC-1.0、上游 MIT 保留在 `LICENSE.txt`；应用包内同时附 `LICENSE`（MIT，含 OpenDaw modifications）与 MITNC 文本。
- 你自行安装的 VST3/VST2/SF2、歌手声库、resampler/wavtool 遵循各自许可；OpenDaw 不内置、不联接复用这些内容。
