# CloudStudio TTS + 远程主后端混合部署流程

这个流程对应当前项目最适合的推进方式：

- `IndexTTS` 继续直接部署在 CloudStudio
- 主 Python 后端部署在正式服务器
- Unity 测试前端只连接主后端
- 主后端的 `/tts` 继续作为统一入口，内部再转发到 CloudStudio 的 TTS 服务

这样可以先稳定聊天和播音闭环，不把前端、执行器和正式发布耦合在一起。

## 1. 拓扑约定

固定使用下面这条链路：

```text
Unity 测试前端
  -> 主后端（云服务器）
    -> DashScope / Qwen（聊天 + STT）
    -> CloudStudio TTS 服务（IndexTTS）
```

约束：

- Unity 不直连 CloudStudio
- CloudStudio 不承接 Unity 客户端入口
- 所有客户端统一调用主后端的 `/health`、`/chat`、`/tts`、`/one_shot`

## 2. 先准备 CloudStudio 上的 TTS 服务

这一步建议拆成两个端口：

- `7860`：IndexTTS 原生 WebUI，只用于人工验证模型是否正常
- `8001`：给主后端调用的 JSON API，只用于正式联调

先确认 `7860` 的 WebUI 能打开、能正常出音频。这个端口不要直接填给主后端。

然后把仓库里的 [cloudstudio_indextts_api.py](/C:/Users/asus/DesktopAIAssistant/Python/cloudstudio_indextts_api.py) 复制到 CloudStudio 的 `index-tts` 根目录，并启动 API 包装层：

```bash
cd /workspace/index-tts
cp /path/to/DesktopAIAssistant/Python/cloudstudio_indextts_api.py .
chmod +x ../nosleep
export CS_HEALTHZ_TOKEN=YOUR_CLOUDSTUDIO_ACCESS_TOKEN
export CLOUDSTUDIO_TTS_API_KEY=YOUR_CLOUDSTUDIO_TTS_API_KEY
nohup env PYTHONUNBUFFERED=1 ../nosleep \
  uv run cloudstudio_indextts_api.py \
    --host 0.0.0.0 \
    --port 8001 \
    --api-key "$CLOUDSTUDIO_TTS_API_KEY" \
    --default-spk-audio-prompt examples/voice_01.wav \
  > ../cloudstudio-tts-api.log 2>&1 &
tail -f ../cloudstudio-tts-api.log
```

如果 CloudStudio 里的服务需要长期运行，继续用仓库里的 `nosleep` 包住启动命令，避免空间空闲休眠。详细用法见：

- [cloudstudio-nosleep.md](/C:/Users/asus/DesktopAIAssistant/docs/cloudstudio-nosleep.md)

启动成功后先验证：

```bash
curl http://127.0.0.1:8001/health
curl -X POST http://127.0.0.1:8001/tts \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer YOUR_CLOUDSTUDIO_TTS_API_KEY" \
  -d '{
    "text":"你好，我是爱丽。",
    "voice":"aili-main",
    "spk_audio_prompt":"examples/voice_01.wav",
    "emotion":"gentle"
  }'
```

只要 `/tts` 返回 `audio_base64`，就说明给主后端用的正式 TTS 上游已经可用。

## 3. 再配置主后端

以 [backend.env.example](/C:/Users/asus/DesktopAIAssistant/Python/backend.env.example) 为模板，在服务器上创建真实的 `Python/backend.env`。

最关键的几项是：

```bash
DESKTOP_AI_DASHSCOPE_API_KEY=YOUR_DASHSCOPE_API_KEY
DESKTOP_AI_DEFAULT_CHAT_PROFILE=qwen-flash
DESKTOP_AI_DEFAULT_AGENT_CHAT_PROFILE=qwen-plus
DESKTOP_AI_TTS_PROVIDER=indextts
DESKTOP_AI_TTS_VOICE=aili-main
DESKTOP_AI_INDEXTTS_API_URL=https://YOUR-CLOUDSTUDIO-TTS-ENDPOINT/tts
DESKTOP_AI_INDEXTTS_API_KEY=YOUR_CLOUDSTUDIO_TTS_API_KEY
DESKTOP_AI_INDEXTTS_AUTH_SCHEME=bearer
```

同时更新服务器副本的 `Python/voice_profiles.json`：

```json
{
  "aili-main": {
    "name": "爱丽 Main",
    "output_format": "wav",
    "speed": 1.0,
    "emotion": "gentle",
    "extra_body": {
      "spk_audio_prompt": "/workspace/index-tts/examples/voice_01.wav",
      "emo_alpha": 0.65,
      "stream": false
    }
  }
}
```

这里的 `spk_audio_prompt` 是 CloudStudio 上的本地文件路径。主后端不会读取这个文件，只会把它原样转发给 CloudStudio 的 `/tts` API。

不要把真实密钥写回仓库里的模板文件。

## 4. 前端只指向主后端

测试前端保持单后端模式，修改 [settings.json](/C:/Users/asus/DesktopAIAssistant/settings.json)：

- `backend.mode=remote`
- `backend.url=https://你的主后端地址`
- `backend.clientToken=如启用则填真实值`

这一轮不要给 Unity 增加直连 CloudStudio 的逻辑。

## 5. 建议联调顺序

固定按这个顺序排查：

1. 先确认 CloudStudio 上的 TTS 服务本身能返回音频
2. 再启动主后端
3. 验证 `GET /health`
4. 验证 `GET /runtime/capabilities`
5. 验证 `POST /chat`
6. 验证 `POST /tts`
7. 最后再做 Unity 端到端联调

这样能把“聊天问题”和“TTS 上游问题”拆开。

## 6. 用仓库自带探针做验收

仓库里新增了一个远程联调探针：

```bash
python3 Python/probe_remote_runtime.py --base-url https://YOUR-BACKEND-PUBLIC-URL
```

它会依次检查：

- `/health`
- `/runtime/capabilities`
- `/chat`
- `/tts`

如果你有一段预录制的 WAV，再补一轮：

```bash
python3 Python/probe_remote_runtime.py \
  --base-url https://YOUR-BACKEND-PUBLIC-URL \
  --audio-file /path/to/sample.wav
```

这会额外验证 `/one_shot`。

## 7. 本轮成功标准

本轮只要求这些成立：

- `/health` 返回 `status=ok`
- `chat_configured=true`
- `/runtime/capabilities` 中 `tts.available=true`
- `/runtime/capabilities` 中 `tts.default_voice_ready=true`
- `POST /chat` 成功返回正常文本
- `POST /tts` 成功返回真实音频
- Unity 测试前端能完成一轮“问答 + 播音”

下面这些内容继续延后：

- 执行器完整联调
- 正式设置页
- HTTPS、备案、发布整理
