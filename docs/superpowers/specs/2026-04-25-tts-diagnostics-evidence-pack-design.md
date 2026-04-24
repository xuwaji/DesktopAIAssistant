# TTS 诊断证据包设计

日期：2026-04-25

## 目标

把当前“用户听到电流音后再靠描述追修”的方式，升级成“同一条 TTS 回复自动留下可定位证据”的诊断闭环。

下次再出现“句尾两下滋滋”“句中断句有电流”“后一句开头有电流”“位置变了”的问题时，能够直接判断异常来自：

- 后端原始音频
- 前端解析 / 边界处理
- Unity 输出设备恢复 / 播放链路

## 当前现状

当前 TTS 相关数据分散在几层：

- `Assets/Scripts/Core/BackendClient.cs`
  - 接收后端 TTS payload
  - 解码 `audio_base64`
  - 构建 `SpeechPresentationRequest`
- `Assets/Scripts/Pet/SpeechPresentationModels.cs`
  - 已有 `streamId`
  - 已有 `SpeechAudioBoundaryStyle`
- `Assets/Scripts/Pet/TextSpeechPresenter.cs`
  - 负责流式 chunk 续播
  - 负责文本 fallback
- `Assets/Scripts/Core/AudioManager.cs`
  - 负责 WAV 解析
  - 负责前端边界 fade
  - 负责播放与输出恢复
- `Assets/Scripts/Core/RuntimeDiagnosticLog.cs`
  - 统一落到 `RuntimeDiagnostics/unity-runtime.log`

现有问题不是“没有日志”，而是没有把同一条回复的关键信息串成一个可对比的证据包。

所以现在即使日志里看得到 warning，也很难回答下面这几个关键问题：

- 这次电流音是后端原始音频自带，还是前端处理带出来的？
- 问题发生在哪个 chunk、哪个边界类型、哪个 streamId？
- 当前听到的是句尾异常、续播边界异常，还是输出设备恢复后的随机脉冲？
- 本次异常和上一次是不是同一种模式？

## 范围

纳入范围：

- 为每条 TTS 回复建立统一诊断上下文
- 记录后端原始音频与前端处理后音频
- 记录 chunk / stream / 边界类型 / 时长 / 播放恢复信息
- 自动计算开头、句中、句尾的异常指标
- 异常触发时将证据包落盘到 `RuntimeDiagnostics`
- 提供有限滚动缓存，避免无限制写盘
- 增加 editor / Python 回归测试，保证诊断逻辑本身不反复

不纳入范围：

- 这次不直接再加一轮新的“猜测性去噪算法”
- 这次不改 TTS 模型服务协议
- 这次不做用户可视化波形界面
- 这次不把所有 TTS 永久全量保存

## 方案比较

### 方案 1：只增强日志

做法：

- 在 `BackendClient`、`TextSpeechPresenter`、`AudioManager` 增加更多文本日志

优点：

- 改动最小
- 风险最低

缺点：

- 仍然没有原始 / 前端处理后音频对照
- 无法对“位置变了”的问题做客观复盘
- 依然容易落回人工猜测

### 方案 2：异常触发式证据包

做法：

- 平时只保留轻量级滚动缓存
- 当异常评分超阈值，或播放链路触发恢复 / 解析失败 / 回退时，自动落盘完整证据包

优点：

- 证据完整
- 磁盘压力可控
- 能直接回答“问题来自哪一层”

缺点：

- 需要把几层数据流统一成同一个诊断上下文
- 需要新增少量音频导出和指标代码

### 方案 3：全量长期保存所有 TTS 音频

做法：

- 每条回复都永久保存原始音频和处理后音频

优点：

- 信息最完整

缺点：

- 写盘和目录膨胀太快
- 日常运行噪音太大
- 长期维护成本高

## 推荐方案

采用方案 2：异常触发式证据包。

理由：

- 比纯文本日志更能精准定位
- 比全量长期保存更可控
- 最符合当前“问题会换位置冒出来”的调试需要

## 架构

本次新增一个轻量诊断层，先作为现有运行时内部 helper 落地，不额外引入新进程。

建议拆成 4 层：

1. `TtsDiagnosticContext`
   - 为每条回复 / 每个 chunk 分配统一诊断上下文
   - 串联 `turnId`、`streamId`、chunk 序号、边界类型、文本片段

2. `TtsDiagnosticAnalyzer`
   - 计算开头 / 中部 / 结尾异常指标
   - 输出结构化 metrics

3. `TtsDiagnosticBuffer`
   - 维护最近若干条回复的滚动缓存
   - 暂存原始音频、处理后音频和事件记录

4. `TtsDiagnosticArtifactWriter`
   - 满足触发条件时将证据包落盘到 `RuntimeDiagnostics`
   - 写 `manifest.json`、音频预览、指标文件、事件日志

为了控制改动范围，这 4 层优先放在 Unity 运行时内实现：

- 推荐新文件放在 `Assets/Scripts/Core` 下
- 通过现有 `RuntimeDiagnosticLog` 记录简要入口
- 具体证据包由新 writer 负责

## 数据流

### 1. 接收阶段

`BackendClient.BuildSpeechPresentationRequest(...)` 负责：

- 创建或延续当前 TTS 诊断上下文
- 记录：
  - 回复文本
  - `streamId`
  - 是否 continuation
  - 是否 final chunk
  - 音频格式
  - 原始音频字节长度
- 将诊断上下文附着到 `SpeechPresentationRequest`

### 2. 准备阶段

`TextSpeechPresenter.PreparePresentationAsync(...)` 负责：

- 记录本次请求是否走音频播放还是文本 fallback
- 如果 fallback，记录 fallback 原因
- 将上下文继续传给 `AudioManager`

### 3. 解析 / 处理阶段

`AudioManager.CreateClipAsync(...)` 负责：

- 在解析前记录“后端原始音频”
- 在 `CreateAudioClip(...)` 之后记录“前端处理后音频”
- 对两份音频分别计算结构化指标：
  - 总时长
  - 采样率 / 声道数
  - 开头窗口 RMS / 峰值
  - 结尾窗口 RMS / 峰值
  - 零交叉率
  - DC 偏移
  - 短脉冲计数
  - 双击尾噪评分
  - 边界异常评分

### 4. 播放阶段

`AudioManager.PlayAudioClipAsync(...)` 负责：

- 记录是否成功进入 `isPlaying`
- 记录是否触发 `RuntimeAudioRecovery`
- 记录 clip 时长
- 记录是否中途取消

### 5. 决策阶段

`TtsDiagnosticBuffer` 根据规则决定：

- 仅保留在内存滚动缓存
- 或提升为持久证据包

## 证据包目录结构

建议落盘到：

- `C:\\Users\\asus\\DesktopAIAssistant\\RuntimeDiagnostics\\tts-artifacts\\YYYYMMDD-HHMMSS-<stream-or-turn-id>\\`

目录内容：

- `manifest.json`
  - 基础元数据
  - 触发原因
  - chunk / stream / 边界信息
- `backend_raw.wav`
  - 后端原始音频
- `frontend_prepared.wav`
  - 前端处理后音频
- `metrics.json`
  - 原始音频与处理后音频的边界指标
- `events.log`
  - 本条回复的关键事件时间线
- `tail_preview.wav`
  - 句尾短预览，便于快速复听
- `head_preview.wav`
  - 开头短预览，便于快速复听

## 触发条件

满足任一条件即落盘：

1. 句尾异常评分超阈值
2. 开头异常评分超阈值
3. 中间边界异常评分超阈值
4. 检测到双击尾噪特征
5. `AudioManager` 解析失败
6. `TextSpeechPresenter` 退回文本 fallback
7. `AudioManager` 触发输出恢复
8. 播放开始探测失败

为了避免每条都落盘，阈值默认应偏保守。

## 异常指标

第一版先做可解释、低风险的规则型指标，不引入复杂模型。

建议至少包含：

- `head_rms`
- `head_peak`
- `head_zero_crossing_ratio`
- `mid_boundary_rms`
- `mid_boundary_peak`
- `tail_rms`
- `tail_peak`
- `tail_zero_crossing_ratio`
- `tail_impulse_count`
- `tail_double_tap_score`
- `dc_offset`
- `duration_seconds`
- `playback_recovery_triggered`
- `fallback_to_text`

评分原则：

- 不要求一次就完全判断“是否用户一定能听见”
- 但要保证下一次异常发生时能明显区分：
  - 后端原音已脏
  - 前端处理后才脏
  - 播放恢复链路介入

## 缓存与保留策略

默认策略：

- 内存滚动缓存最近 `8` 条 TTS 回复
- 持久化最多保留最近 `40` 个证据包目录
- 超出上限时删除最旧目录

这样做的目的：

- 保留足够多的最近样本
- 不让 `RuntimeDiagnostics` 无限膨胀

## 数据模型调整

`SpeechPresentationRequest` 需要增加轻量诊断字段，例如：

- `DiagnosticId`
- `ChunkIndex`
- `TriggerReason`

也可以把这些打包为单独的 `SpeechDiagnosticContext`，避免继续膨胀已有构造器。

推荐采用单独 context 对象，原因：

- 更清晰
- 更适合后续继续扩展
- 不会让 `SpeechPresentationRequest` 的参数表继续变长

## 错误处理

- 诊断失败绝不能阻塞正常 TTS 播放
- 任一证据包写入失败，只写 warning，不中断主流程
- 指标计算失败时：
  - 保留基础日志
  - 跳过对应指标
- 音频预览导出失败时：
  - 不影响 manifest 和 events 写入

## 测试

新增 editor tests，至少覆盖：

1. 同一 `streamId` 的多个 chunk 共享同一诊断上下文
2. 句尾双击尾噪命中时触发证据包持久化
3. 正常 clip 不会因为普通尾 fade 就误触发
4. 输出恢复触发时会写入 recovery 事件
5. fallback 到文本时会记录失败原因
6. 证据包保留上限生效，旧目录会被清理

新增 Python / 运行时回归辅助验证：

1. 句尾双击尾噪样本能产出高 `tail_double_tap_score`
2. 正常尾音样本不会被诊断成双击尾噪
3. 句中边界样本与句尾样本的分类指标可区分

## 兼容性

- Windows 桌面环境优先支持
- 不要求 Unity Editor 才能工作
- 在缺少 Unity Editor 的机器上，运行时证据包仍然可用

## 落地顺序

1. 新增 `SpeechDiagnosticContext` 与基础 writer
2. 在 `BackendClient` 建立诊断上下文并附着到请求
3. 在 `AudioManager` 导出原始 / 处理后音频与基础指标
4. 在 `TextSpeechPresenter` / 播放链路补齐 fallback 与 recovery 事件
5. 加入异常触发策略与目录清理
6. 补 editor tests 与 Python 回归

## 成功标准

这套设计完成后，下次用户反馈“电流音位置变了”时，能够不依赖主观猜测，直接回答：

- 问题发生在哪条回复、哪个 chunk、哪个边界
- 是后端原始音频问题，还是前端处理 / 播放问题
- 本次异常和历史异常是不是同一模式
- 修复后对应模式是否已经被测试锁住
