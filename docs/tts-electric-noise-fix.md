# TTS 电音问题排查与修复记录

日期：2026-04-26

## 问题

语音播放进入每段音频时会先出现电音；用户听感上也会在标点位置反复出现电音。用户要求保留流式断句，但不要让标点或每段开头产生电音。

## 音源链路

当前本地后端使用 `aili-main` 语音 profile：

- 本地配置：`Python/voice_profiles.json`
- TTS provider：GPT-SoVITS
- 远端接口：SeetaCloud `/tts`
- 参考音频：远端 `/workspace/voices/aili/*.wav`
- 默认输出格式：`wav`

API key 不记录在本文档中。

## 根因

排查时绕过 Unity，分别抓取了远端原始 WAV 和本地后端处理后的 WAV。结果显示：

- 标点已经不会作为标点字符直接送入 GPT-SoVITS provider；provider 收到的是清理后的文本。
- 带标点文本和去标点文本生成的音频高度一致，说明问题不是“标点被读出来”。
- 远端原始 WAV 在每段起音处自带削波/高频 burst，部分样本达到接近满幅。
- 流式播放时，每个 chunk 都是单独合成和播放的 clip，因此这个起音 burst 会在分段边界反复出现，听起来像“标点位置都有电音”。

结论：根因在远端 GPT-SoVITS 合成音频的起音伪影；本地后端原有 WAV 后处理只压低了它，没有彻底清掉。

## 修复

后端 `Python/tts_service.py` 新增强起音电音抑制逻辑：

- 在 `_normalize_wav_headroom` 中优先执行强起音 burst 检测。
- 新增 `_suppress_loud_leading_buzz_pcm`，识别开头扫描窗口内的高 RMS、高峰值、高过零率或近满幅削波片段。
- 对识别出的起音噪声置零，并对后续语音做短淡入，避免新点击声。
- 遇到正常低过零率语音起音时停止扫描，避免误切真实语音。

前一轮修复已经保留：

- 流式分段仍用原文标点做断句。
- 参考音频/语气 profile 仍按带标点原文选择。
- 只清理发给 provider 的 `payload["text"]`，不改变前端显示文本。

## 回归测试

新增 Python 回归测试：

- `test_normalize_wav_headroom_trims_loud_start_buzz_after_short_blank`
- `test_normalize_wav_headroom_trims_immediate_loud_start_buzz`

这些测试覆盖：

- 短静音后出现强起音电音，再进入正常语音。
- 音频一开始就是强起音电音，再进入正常语音。
- 正常语音起音、柔和起音、句中起音不能被误切。

## 验证

已通过：

- `python -m unittest test_gptsovits_tts test_cloud_runtime`
- `python -m compileall -q Python/tts_service.py Python/test_gptsovits_tts.py`
- `git diff --check`
- 后端重启后 `/health` 返回 `ready=true`，`tts_available=true`
- 实际 `/tts` 回测显示短句开头 100ms 已归零，复杂标点句开头高频削波消失

未完成：

- Unity 命令行 EditMode 测试未能运行。本机未找到项目要求的 Unity `2022.3.62f3c1`。
- Unity MCP 测试入口排队超时。

## 后续建议

如果远端可控，优先清理或重采样 `/workspace/voices/aili/*.wav` 参考音频，并检查 GPT-SoVITS 推理侧是否有起音截断、过强增益或削波问题。本地后端修复已经能保护播放链路，但源头音频越干净，最终音色越稳定。
