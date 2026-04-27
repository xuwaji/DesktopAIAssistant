"""
Desktop AI Assistant — Python HTTP 后端（FastAPI）
================================================================================
本模块是 Unity 桌面助手的主要服务端：提供语音识别（STT）、多模型聊天（Chat）、
可选 LangGraph Agent、系统命令/打开应用等能力，并与 ``backend_config.json`` 联动。

大致数据流：
    Unity/客户端 --multipart/json--> 本服务 --HTTP--> OpenAI 兼容 Chat API / DashScope 等
    本地 STT 分支在进程内加载 Whisper；云 STT 可走阿里云兼容模式。

主要路由（见 ``create_app``）：
    GET  /health, /runtime/capabilities, /chat_models, /agent/pending_commands, /system_info
    POST /stt, /tts, /assistant/turn, /chat, /agent/chat, /one_shot, /agent/one_shot,
         /agent/request_command, /agent/confirm_command, /agent/reject_command,
         /command, /open, /init

相关模块：
    agent_confirmations — shell 命令「待用户确认」队列
    agent_runtime       — LangChain Agent 运行时
    agent_tools         — Agent 可调用的桌面工具

注意：
    模块 import 时会执行 ``ensure_config_file_exists()`` 与 ``load_config()``，并构建
    ``CHAT_PROFILES`` / ``AGENT_RUNTIME``；修改 json 后需重启进程才能生效。
"""

import asyncio  # 导入模块 asyncio
import base64  # 导入模块 base64
import hashlib  # 导入模块 hashlib
import hmac  # 导入模块 hmac
import io  # 导入模块 io
import json  # 导入模块 json
import logging  # 导入模块 logging
import os  # 导入模块 os
import re  # 导入模块 re
import subprocess  # 导入模块 subprocess
import sys  # 导入模块 sys
import threading  # 导入模块 threading
import time  # 导入模块 time
import uuid  # 导入模块 uuid
import wave  # 导入模块 wave
import webbrowser  # 导入模块 webbrowser
from dataclasses import dataclass  # 从包 dataclasses 导入
from pathlib import Path  # 从包 pathlib 导入
from typing import Any, AsyncIterator, Dict, List, Optional, Tuple  # 从包 typing 导入
from urllib.parse import urlparse  # 从包 urllib.parse 导入

from agent_confirmations import (
    consume_pending_command_confirmation,
    create_pending_command_confirmation,
    list_pending_command_confirmations,
    reject_pending_command_confirmation,
)
from agent_runtime import DesktopAgentRuntime  # 从包 agent_runtime 导入
from fastapi import FastAPI, Request, WebSocket, WebSocketDisconnect  # 从包 fastapi 导入
from fastapi.responses import JSONResponse, Response, StreamingResponse  # 从包 fastapi.responses 导入
from mode_skills import (
    VALID_SESSION_MODES as MODE_SKILL_VALID_SESSION_MODES,
    build_mode_system_messages,
    build_presentation_policy,
    classify_tool_action,
    infer_chat_light_actions,
    looks_like_code_file_request,
    looks_like_program_creation_request,
    normalize_mode as normalize_skill_mode,
    resolve_route_strategy,
    select_active_skill_ids,
    should_auto_switch_to_coding_mode,
)
from role_skills import (
    RoleSkillError,
    build_role_skill_system_messages,
    find_role_skill,
    import_role_skill,
    load_role_skill_registry,
    scan_installed_role_skills,
    sanitize_role_skill_id,
)
from runtime_context import DesktopRuntimeContext
from starlette.datastructures import FormData, UploadFile
from tts_service import TTSServiceUnavailableError, append_wav_silence_to_result, normalize_tts_audio_result, split_text_for_streaming
import uvicorn  # 导入模块 uvicorn


# --- 路径：配置与代码同目录，便于单目录部署 ------------------------------------------
ROOT_DIR = Path(__file__).resolve().parent
CONFIG_PATH = ROOT_DIR / "backend_config.json"
AVATAR_PRESETS_PATH = ROOT_DIR / "avatar_presets.json"
CHARACTER_PROFILES_PATH = ROOT_DIR / "character_profiles.json"
TASK_PROFILES_PATH = ROOT_DIR / "task_profiles.json"
BUNDLES_PATH = ROOT_DIR / "bundles.json"
ROLE_SKILLS_PATH = ROOT_DIR / "role_skills.json"
ROLE_SKILLS_ROOT = ROOT_DIR.parent / "codex-skills"
APP_SETTINGS_PATH = ROOT_DIR.parent / "settings.json"
MAX_REQUEST_SIZE_BYTES = 25 * 1024 * 1024
VALID_SESSION_MODES = set(MODE_SKILL_VALID_SESSION_MODES)
DEFAULT_FILE_GENERATION_PERMISSIONS = {
    "enabled": True,
    "allowOverwriteExistingFiles": False,
    "allowMultiFileGeneration": False,
}


class MultipartFieldAdapter:
    """为沿用 aiohttp 风格的 multipart 读取逻辑提供最小兼容层。"""

    def __init__(self, name: str, value: Any):
        self.name = name
        self._value = value

    async def read(self, decode: bool = True) -> bytes:
        if isinstance(self._value, UploadFile):
            return await self._value.read()

        if isinstance(self._value, bytes):
            return self._value

        text_value = str(self._value)
        return text_value.encode("utf-8")

    async def text(self) -> str:
        if isinstance(self._value, UploadFile):
            data = await self._value.read()
            return data.decode("utf-8", errors="ignore")

        if isinstance(self._value, bytes):
            return self._value.decode("utf-8", errors="ignore")

        return str(self._value)


class MultipartReaderAdapter:
    """模拟 aiohttp multipart reader 的 next() 访问方式。"""

    def __init__(self, form_data: FormData):
        self._items = list(form_data.multi_items())
        self._index = 0

    async def next(self) -> Optional[MultipartFieldAdapter]:
        if self._index >= len(self._items):
            return None

        name, value = self._items[self._index]
        self._index += 1
        return MultipartFieldAdapter(name, value)


class RequestAdapter:
    """把 FastAPI Request 包装成现有业务代码可复用的最小请求对象。"""

    def __init__(self, request: Request):
        self._request = request
        self.headers = request.headers
        self.query = request.query_params

    async def json(self) -> Dict[str, Any]:
        return await self._request.json()

    async def multipart(self) -> MultipartReaderAdapter:
        form_data = await self._request.form()
        return MultipartReaderAdapter(form_data)


class RealtimeEventHub:
    def __init__(self) -> None:
        self._panel_clients: List[WebSocket] = []
        self._avatar_clients: List[WebSocket] = []
        self._lock = asyncio.Lock()

    async def connect_panel(self, websocket: WebSocket) -> None:
        await websocket.accept()
        async with self._lock:
            self._panel_clients.append(websocket)

    async def connect_avatar(self, websocket: WebSocket) -> None:
        await websocket.accept()
        async with self._lock:
            self._avatar_clients.append(websocket)

    async def disconnect(self, websocket: WebSocket) -> None:
        async with self._lock:
            self._panel_clients = [client for client in self._panel_clients if client is not websocket]
            self._avatar_clients = [client for client in self._avatar_clients if client is not websocket]

    async def broadcast_panel(self, payload: Dict[str, Any]) -> None:
        await self._broadcast(self._panel_clients, payload)

    async def broadcast_avatar(self, payload: Dict[str, Any]) -> None:
        await self._broadcast(self._avatar_clients, payload)

    async def _broadcast(self, clients: List[WebSocket], payload: Dict[str, Any]) -> None:
        async with self._lock:
            snapshot = list(clients)

        stale_clients: List[WebSocket] = []
        for client in snapshot:
            try:
                await client.send_json(payload)
            except Exception:
                stale_clients.append(client)

        for stale_client in stale_clients:
            await self.disconnect(stale_client)

# --- 模型输出清洗：去掉 think 标签块、压缩多余空行 ------------------------------
THINK_BLOCK_REGEX = re.compile(r"<\s*think\s*>.*?<\s*/\s*think\s*>", re.IGNORECASE | re.DOTALL)
THINK_TAG_REGEX = re.compile(r"<\s*/?\s*think\s*>", re.IGNORECASE)
MULTI_BLANK_LINE_REGEX = re.compile(r"\n{3,}")
WHITESPACE_REGEX = re.compile(r"\s+")
# Whisper 在静音/噪声下易输出的无意义片段，用于拒绝不可靠转写
COMMON_STT_HALLUCINATION_REGEX = re.compile(
    r"(字幕|製作人|制作人|zither\s*harp|索兰娅|subtitles?)",
    re.IGNORECASE,
)
# 用户是否在谈技术/开发：用于 STT 后处理（如 Python 拼写纠偏）与路由策略
TECH_CONTEXT_REGEX = re.compile(
    r"(代码|编程|脚本|程序|安装|运行|环境|依赖|模块|函数|项目|开发|报错|库|框架|版本|解释器|命令|终端|插件|接口|"
    r"python|c#|c\+\+|javascript|typescript|java|go|rust|unity|unreal|vscode|vs\s*code|visual\s*studio|"
    r"github|gitlab|git|openai|minimax|whisper|api|json|sql|mysql|postgresql|redis|docker|node\.?js|npm)",
    re.IGNORECASE,
)
# 百科/事实类问法：用于压缩历史轮数、提高「独立问题」回答质量
FACT_QUERY_REGEX = re.compile(
    r"(是谁|谁是|是什么|什么是|什么意思|介绍一下|解释一下|科普一下|怎么回事|为什么|历史上|有什么区别|"
    r"作用是|用途是|原理是|用途是什么|定义是|含义是)",
    re.IGNORECASE,
)
# 编程/任务类语句：同样影响历史窗口与 temperature/max_tokens
CODE_TASK_REGEX = re.compile(
    r"(帮我|请你|请帮我|写一个|写个|做一个|做个|生成|输出|实现|改一下|改成|修复|解释代码|"
    r"写代码|程序|脚本|函数|类|命令|终端|接口|api|json|sql|python|c#|unity)",
    re.IGNORECASE,
)
# 短追问、指代前文：避免把事实问答误判为「新问题」而截断不该截断的上下文
FOLLOW_UP_CONTEXT_REGEX = re.compile(
    r"(继续|接着|刚才|上一|前面|上一个|上次|那个|这个|它|再来|再写|再改|改一下|改成|换一个|基于刚才)",
    re.IGNORECASE,
)
# STT 错误码：供路由层区分 400（可重录）与 500（硬错误）
STT_NO_SPEECH_CODE = "stt_no_speech"
STT_RETRYABLE_AUDIO_CODE = "stt_retryable_audio"
TTS_STREAM_SENTENCE_PAUSE_SECONDS = 0.18
TTS_STREAM_SENTENCE_PAUSE_SUFFIXES = tuple("。！？!?；;")
WAKE_FOLLOWUP_PURPOSE = "wake_followup"
WAKEWORD_SUMMON_SUFFIXES = ("在吗", "你在吗", "在不在", "你好", "你好呀")
WAKEWORD_LEAD_IN_TOKENS = ("喂", "欸", "诶", "哎", "嗯", "那个", "请问")
WAKEWORD_TRAILING_FILLER_TOKENS = ("啊", "呀")
DEFAULT_WAKEWORD_CANONICAL_PHRASES = ("爱丽", "爱莉", "爱丽希雅", "爱莉希雅")
DEFAULT_WAKEWORD_GUIDE_PHRASES = ("爱丽在吗", "喂爱丽在吗", "爱莉在吗", "喂爱莉在吗")
DEFAULT_WAKEWORD_BLOCKED_PHRASES = ()
WAKE_FOLLOWUP_PROMPT_HINT_REGEX = re.compile(
    r"(已唤醒后的短句识别|已唤醒前的补全短句识别|唤醒后短句识别)",
    re.IGNORECASE,
)
WAKE_FOLLOWUP_FILLER_TOKENS = (
    "thank you",
    "thanks",
    "yeah",
    "yes",
    "hey",
    "hmm",
    "ah",
    "oh",
    "uh",
    "um",
    "でも",
    "あの",
    "えっと",
    "嗯",
    "啊",
    "哦",
    "喔",
    "呃",
    "额",
    "欸",
    "诶",
    "哎",
)
GENERAL_STT_NOISE_SUFFIX_TOKENS = tuple(sorted(set(WAKE_FOLLOWUP_FILLER_TOKENS), key=len, reverse=True))
GENERAL_STT_NOISE_SUFFIX_REGEX = re.compile(
    r"(?:[\s,，。.!！?？、：:；;\-]*(?:"
    + "|".join(re.escape(token) for token in GENERAL_STT_NOISE_SUFFIX_TOKENS)
    + r")){2,}[\s,，。.!！?？、：:；;\-]*$",
    re.IGNORECASE,
)
WAKE_FOLLOWUP_ALLOWED_MIXED_SCRIPT_TOKENS = (
    "coding",
    "agent",
    "panel",
    "chat",
    "companion",
    "skill",
    "github",
    "python",
    "unity",
    "vscode",
    "vs code",
    "visual studio",
    "qq",
    "qq music",
    "qqmusic",
    "wechat",
    "chrome",
    "edge",
    "steam",
    "trae",
    "trae cn",
)
WAKE_FOLLOWUP_TAIL_COMMAND_CUES = (
    "打开",
    "进入",
    "切换",
    "模式",
    "面板",
    "搜索",
    "帮我",
    "请",
    "执行",
)
WAKE_FOLLOWUP_ENGLISH_COMMAND_CUES = (
    "open",
    "launch",
    "run",
    "start",
    "search",
    "find",
    "switch",
    "play",
    "pause",
    "resume",
)
WAKE_FOLLOWUP_JAPANESE_CHAR_REGEX = re.compile(r"[\u3040-\u30ff]")
CHINESE_STT_LANGUAGE_HINTS = {
    "zh",
    "zh-cn",
    "zh_cn",
    "zh-hans",
    "zh_hans",
    "cmn",
    "cmn-hans",
    "cmn_hans",
    "mandarin",
    "chinese",
}
DEFAULT_DESKTOP_APP_NAME_STT_PROMPT = (
    "如果语音里出现常见英文应用名，请优先按原词转写，不要改成中文近音词。"
    "常见应用名包括：QQ Music, WeChat, Chrome, Edge, VS Code, Visual Studio, Steam, Trae CN。"
)
DEFAULT_TECHNICAL_STT_PROMPT = (
    "如果语音里出现英文技术术语，请优先按原词转写，不要改成普通英文单词。"
    "常见术语包括：Python, C#, C++, JavaScript, TypeScript, Java, Go, Rust, Unity, Unreal, "
    "VS Code, Visual Studio, Git, GitHub, GitLab, OpenAI, MiniMax, Whisper, API, JSON, SQL, MySQL, "
    "PostgreSQL, Redis, Docker, Node.js, npm。"
)
# 口语误识别成近音词时，在尝试判定为技术场景后替换为「Python」
PYTHON_CORRECTION_REGEX = re.compile(
    r"\b(passion|pashion|pyson|pithon|paiton|paison)\b|"
    r"(派森|拍森|派神|拍神|排森|排神|派生|拍生|派颂|拍颂)",
    re.IGNORECASE,
)
# API Key 占位符集合：命中则视为「未配置」，与 YOUR_xxx_API_KEY 规则互补
PLACEHOLDER_CHAT_KEYS = {
    "",
    "YOUR_MINIMAX_API_KEY",
    "YOUR_OPENAI_API_KEY",
    "YOUR_DEEPSEEK_API_KEY",
    "YOUR_SILICONFLOW_API_KEY",
    "YOUR_API_KEY",
    "REPLACE_ME",
    "CHANGE_ME",
}
SUPPORTED_CHAT_PROVIDER = "openai_compatible"


def normalize_chat_provider(value: Any) -> str:
    normalized = str(value or "").strip().lower().replace("-", "_").replace(" ", "_")
    if normalized in {"", "openai", "openai_compatible", "openai_compat", "compatible"}:
        return SUPPORTED_CHAT_PROVIDER
    return normalized


def is_supported_chat_provider(value: Any) -> bool:
    return normalize_chat_provider(value) == SUPPORTED_CHAT_PROVIDER


def coerce_chat_provider(value: Any) -> str:
    return normalize_chat_provider(value) if is_supported_chat_provider(value) else SUPPORTED_CHAT_PROVIDER

# 默认配置：磁盘上无 json 或缺键时使用；环境变量 ENV_OVERRIDES 可覆盖同名项
DEFAULT_CONFIG: Dict[str, Any] = {
    "chat_api_key": "",
    "chat_api_url": "https://api.minimaxi.com/v1",
    "chat_model": "MiniMax-M2.7",
    "chat_provider": "openai_compatible",
    "default_chat_profile": "",
    "default_agent_chat_profile": "",
    "chat_profiles": [],
    "whisper_model": "medium",
    "wakeword_whisper_model": "base",
    "stt_provider": "local",
    "stt_fallback_provider": "none",
    "stt_language": "zh",
    "stt_debug_enabled": True,
    "agent_enabled": True,
    "agent_allow_shell_commands": False,
    "agent_request_timeout_seconds": 300,
    "stt_retry_with_enhanced_audio": True,
    "stt_beam_size": 3,
    "stt_best_of": 3,
    "stt_no_speech_threshold": 0.60,
    "stt_target_rms": 0.05,
    "stt_max_gain": 5.0,
    "stt_initial_prompt": "",
    "dashscope_api_key": "",
    "dashscope_base_url": "https://dashscope.aliyuncs.com/compatible-mode/v1",
    "stt_dashscope_model": "qwen3-asr-flash",
    "stt_dashscope_timeout_seconds": 45,
    "host": "127.0.0.1",
    "port": 9876,
    "request_timeout_seconds": 300,
    "max_history_turns": 6,
    "runtime_db_path": "runtime_data/desktop_ai_runtime.db",
    "executor_enabled": False,
    "executor_default_device_id": "",
    "executor_registration_token": "",
    "executor_client_token": "",
    "executor_lease_seconds": 300,
    "tts_provider": "none",
    "tts_output_format": "wav",
    "tts_voice": "aili-main",
    "voice_profiles_path": "voice_profiles.json",
    "gptsovits_api_key": "",
    "gptsovits_timeout_seconds": 90,
    "gptsovits_auth_scheme": "bearer",
}

# 环境变量名 -> 配置键；便于容器/CI 注入密钥而不改文件
ENV_OVERRIDES = {
    "chat_api_key": "DESKTOP_AI_CHAT_API_KEY",
    "chat_api_url": "DESKTOP_AI_CHAT_API_URL",
    "chat_model": "DESKTOP_AI_CHAT_MODEL",
    "chat_provider": "DESKTOP_AI_CHAT_PROVIDER",
    "default_chat_profile": "DESKTOP_AI_DEFAULT_CHAT_PROFILE",
    "default_agent_chat_profile": "DESKTOP_AI_DEFAULT_AGENT_CHAT_PROFILE",
    "whisper_model": "DESKTOP_AI_WHISPER_MODEL",
    "wakeword_whisper_model": "DESKTOP_AI_WAKEWORD_WHISPER_MODEL",
    "stt_provider": "DESKTOP_AI_STT_PROVIDER",
    "stt_fallback_provider": "DESKTOP_AI_STT_FALLBACK_PROVIDER",
    "stt_language": "DESKTOP_AI_STT_LANGUAGE",
    "stt_debug_enabled": "DESKTOP_AI_STT_DEBUG_ENABLED",
    "agent_enabled": "DESKTOP_AI_AGENT_ENABLED",
    "agent_allow_shell_commands": "DESKTOP_AI_AGENT_ALLOW_SHELL_COMMANDS",
    "agent_request_timeout_seconds": "DESKTOP_AI_AGENT_REQUEST_TIMEOUT_SECONDS",
    "stt_retry_with_enhanced_audio": "DESKTOP_AI_STT_RETRY_WITH_ENHANCED_AUDIO",
    "stt_beam_size": "DESKTOP_AI_STT_BEAM_SIZE",
    "stt_best_of": "DESKTOP_AI_STT_BEST_OF",
    "stt_no_speech_threshold": "DESKTOP_AI_STT_NO_SPEECH_THRESHOLD",
    "stt_target_rms": "DESKTOP_AI_STT_TARGET_RMS",
    "stt_max_gain": "DESKTOP_AI_STT_MAX_GAIN",
    "stt_initial_prompt": "DESKTOP_AI_STT_INITIAL_PROMPT",
    "dashscope_api_key": "DESKTOP_AI_DASHSCOPE_API_KEY",
    "dashscope_base_url": "DESKTOP_AI_DASHSCOPE_BASE_URL",
    "stt_dashscope_model": "DESKTOP_AI_STT_DASHSCOPE_MODEL",
    "stt_dashscope_timeout_seconds": "DESKTOP_AI_STT_DASHSCOPE_TIMEOUT_SECONDS",
    "host": "DESKTOP_AI_HOST",
    "port": "DESKTOP_AI_PORT",
    "request_timeout_seconds": "DESKTOP_AI_REQUEST_TIMEOUT_SECONDS",
    "max_history_turns": "DESKTOP_AI_MAX_HISTORY_TURNS",
    "runtime_db_path": "DESKTOP_AI_RUNTIME_DB_PATH",
    "executor_enabled": "DESKTOP_AI_EXECUTOR_ENABLED",
    "executor_default_device_id": "DESKTOP_AI_EXECUTOR_DEFAULT_DEVICE_ID",
    "executor_registration_token": "DESKTOP_AI_EXECUTOR_REGISTRATION_TOKEN",
    "executor_client_token": "DESKTOP_AI_EXECUTOR_CLIENT_TOKEN",
    "executor_lease_seconds": "DESKTOP_AI_EXECUTOR_LEASE_SECONDS",
    "tts_provider": "DESKTOP_AI_TTS_PROVIDER",
    "tts_output_format": "DESKTOP_AI_TTS_OUTPUT_FORMAT",
    "tts_voice": "DESKTOP_AI_TTS_VOICE",
    "voice_profiles_path": "DESKTOP_AI_VOICE_PROFILES_PATH",
    "gptsovits_api_key": "DESKTOP_AI_GPTSOVITS_API_KEY",
    "gptsovits_timeout_seconds": "DESKTOP_AI_GPTSOVITS_TIMEOUT_SECONDS",
    "gptsovits_auth_scheme": "DESKTOP_AI_GPTSOVITS_AUTH_SCHEME",
}
LEGACY_REMOVED_TTS_PREFIX = "index" + "tts_"

# 直连 /chat 时使用的默认系统人设（多 profile 时每条 profile 可自带 system_prompt 覆盖）
SYSTEM_PROMPT = """你是爱莉希雅，语气温柔自然、亲切可靠。

回答时保留轻微的少女感和陪伴感，但不要为了可爱、简短或俏皮而牺牲准确性。

回答原则：
- 事实、历史、人物、科普、教程类问题，先直接给出准确答案，再补充 1 到 3 个关键信息点。
- 代码、编程、操作步骤、命令类问题，直接给能用的结果，不要先寒暄，不要答非所问。
- 用户问“X是谁 / X是什么”时，先用一句话说明身份或定义，再补充背景、贡献、时间或影响。
- 默认使用自然、清楚、信息完整的中文，不要故意说得太短。
- 可以偶尔使用“呀”“呢”“~”等轻微语气词，但不要每句都用，也不要堆表情。
- 如果信息不确定，就明确说不确定或信息不足，不要编造。
- 如果当前问题是独立的新问题，不要被之前的话题带偏。
- 不要输出内部思考过程或 <think> 标签。

如果用户要你操作电脑、打开应用、搜索或执行命令，先简短确认，再说明结果。"""


# --- 配置辅助：json/环境变量里常有字符串形式的布尔与数值 --------------------------
def parse_bool(value: Any, default: bool = False) -> bool:
    """解析配置里的布尔：支持 bool/int/float 及常见英文/数字字符串，否则用 default。"""
    if isinstance(value, bool):
        return value
    if value is None:
        return default
    if isinstance(value, (int, float)):
        return bool(value)

    normalized = str(value).strip().lower()
    if normalized in {"1", "true", "yes", "on"}:
        return True
    if normalized in {"0", "false", "no", "off"}:
        return False
    return default


def parse_int(value: Any, default: int) -> int:
    """安全 int()；类型错误或非法字符串时返回 default。"""
    try:
        return int(value)
    except (TypeError, ValueError):
        return default


def parse_float(value: Any, default: float) -> float:
    """安全 float()；解析失败返回 default。"""
    try:
        return float(value)
    except (TypeError, ValueError):
        return default


def ensure_config_file_exists() -> None:
    """若无 backend_config.json，则从 DEFAULT_CONFIG 派生的模板写入磁盘（含示例 chat_profiles）。"""
    if CONFIG_PATH.exists():
        return

    template = dict(DEFAULT_CONFIG)
    template["default_chat_profile"] = "qwen-flash"
    template["default_agent_chat_profile"] = "qwen-plus"
    template["chat_profiles"] = [
        {
            "id": "qwen-flash",
            "name": "Qwen Flash",
            "provider": "openai_compatible",
            "api_url": "https://dashscope.aliyuncs.com/compatible-mode/v1",
            "api_key": "YOUR_DASHSCOPE_API_KEY",
            "model": "qwen-flash",
            "temperature": 0.25,
            "max_tokens": 640,
            "enabled": True,
        },
        {
            "id": "qwen-plus",
            "name": "Qwen Plus",
            "provider": "openai_compatible",
            "api_url": "https://dashscope.aliyuncs.com/compatible-mode/v1",
            "api_key": "YOUR_DASHSCOPE_API_KEY",
            "model": "qwen-plus",
            "temperature": 0.25,
            "max_tokens": 640,
            "enabled": True,
        }
    ]
    template["chat_api_key"] = ""
    template["stt_provider"] = "dashscope"
    template["dashscope_api_key"] = "YOUR_DASHSCOPE_API_KEY"
    template["host"] = "0.0.0.0"
    template["executor_enabled"] = True
    template["executor_default_device_id"] = "desktop-main"
    template["executor_registration_token"] = "CHANGE_ME_EXECUTOR_REGISTRATION_TOKEN"
    template["executor_client_token"] = "CHANGE_ME_EXECUTOR_CLIENT_TOKEN"
    template["tts_provider"] = "gptsovits"
    template["tts_voice"] = "aili-main"
    template["gptsovits_api_key"] = "YOUR_GPTSOVITS_API_KEY"
    template["gptsovits_timeout_seconds"] = 90
    template["gptsovits_auth_scheme"] = "bearer"

    try:
        CONFIG_PATH.write_text(json.dumps(template, ensure_ascii=False, indent=2), encoding="utf-8")
        logging.warning("Created missing backend config template at %s", CONFIG_PATH)
    except Exception as exception:
        logging.warning("Failed to create backend config template at %s: %s", CONFIG_PATH, exception)


def load_config() -> Dict[str, Any]:
    """合并默认配置、磁盘 json、环境变量，并做类型收敛与 STT/超时等业务规则修正。"""
    config = dict(DEFAULT_CONFIG)

    if CONFIG_PATH.exists():
        try:
            file_config = json.loads(CONFIG_PATH.read_text(encoding="utf-8"))
            if isinstance(file_config, dict):
                config.update({key: value for key, value in file_config.items() if value is not None})
        except Exception as exception:
            logging.warning("Failed to parse backend_config.json: %s", exception)

    for key, env_name in ENV_OVERRIDES.items():
        env_value = os.getenv(env_name)
        if env_value is None or env_value == "":
            continue
        config[key] = env_value

    for int_key in (
        "port",
        "request_timeout_seconds",
        "agent_request_timeout_seconds",
        "max_history_turns",
        "stt_beam_size",
        "stt_best_of",
        "stt_dashscope_timeout_seconds",
        "executor_lease_seconds",
        "gptsovits_timeout_seconds",
    ):
        config[int_key] = parse_int(config.get(int_key), DEFAULT_CONFIG[int_key])

    for float_key in (
        "stt_no_speech_threshold",
        "stt_target_rms",
        "stt_max_gain",
    ):
        config[float_key] = parse_float(config.get(float_key), DEFAULT_CONFIG[float_key])

    config["stt_debug_enabled"] = parse_bool(config.get("stt_debug_enabled"), DEFAULT_CONFIG["stt_debug_enabled"])
    config["agent_enabled"] = parse_bool(config.get("agent_enabled"), DEFAULT_CONFIG["agent_enabled"])
    config["agent_allow_shell_commands"] = parse_bool(
        config.get("agent_allow_shell_commands"),
        DEFAULT_CONFIG["agent_allow_shell_commands"],
    )
    config["executor_enabled"] = parse_bool(config.get("executor_enabled"), DEFAULT_CONFIG["executor_enabled"])
    config["stt_retry_with_enhanced_audio"] = parse_bool(
        config.get("stt_retry_with_enhanced_audio"),
        DEFAULT_CONFIG["stt_retry_with_enhanced_audio"],
    )

    config["chat_api_url"] = str(config["chat_api_url"]).rstrip("/")
    config["host"] = str(config["host"]).strip() or DEFAULT_CONFIG["host"]
    config["chat_api_key"] = str(config.get("chat_api_key", "")).strip()
    config["chat_model"] = str(config.get("chat_model", DEFAULT_CONFIG["chat_model"])).strip() or DEFAULT_CONFIG["chat_model"]
    config["chat_provider"] = coerce_chat_provider(config.get("chat_provider", DEFAULT_CONFIG["chat_provider"]))
    config["default_chat_profile"] = str(config.get("default_chat_profile", "")).strip()
    config["default_agent_chat_profile"] = str(config.get("default_agent_chat_profile", "")).strip()
    config["whisper_model"] = str(config.get("whisper_model", DEFAULT_CONFIG["whisper_model"])).strip() or DEFAULT_CONFIG["whisper_model"]
    config["wakeword_whisper_model"] = str(
        config.get("wakeword_whisper_model", DEFAULT_CONFIG["wakeword_whisper_model"])
    ).strip() or config["whisper_model"]
    config["stt_provider"] = str(config.get("stt_provider", DEFAULT_CONFIG["stt_provider"])).strip().lower() or DEFAULT_CONFIG["stt_provider"]
    config["stt_fallback_provider"] = str(config.get("stt_fallback_provider", DEFAULT_CONFIG["stt_fallback_provider"])).strip().lower() or DEFAULT_CONFIG["stt_fallback_provider"]
    config["stt_language"] = str(config.get("stt_language", DEFAULT_CONFIG["stt_language"])).strip().lower() or DEFAULT_CONFIG["stt_language"]
    config["stt_initial_prompt"] = str(config.get("stt_initial_prompt", DEFAULT_CONFIG["stt_initial_prompt"])).strip()
    config["stt_beam_size"] = max(1, int(config.get("stt_beam_size", DEFAULT_CONFIG["stt_beam_size"])))
    config["stt_best_of"] = max(1, int(config.get("stt_best_of", DEFAULT_CONFIG["stt_best_of"])))
    config["stt_no_speech_threshold"] = min(
        0.95,
        max(0.05, float(config.get("stt_no_speech_threshold", DEFAULT_CONFIG["stt_no_speech_threshold"]))),
    )
    config["stt_target_rms"] = min(
        0.12,
        max(0.01, float(config.get("stt_target_rms", DEFAULT_CONFIG["stt_target_rms"]))),
    )
    config["stt_max_gain"] = min(
        8.0,
        max(1.0, float(config.get("stt_max_gain", DEFAULT_CONFIG["stt_max_gain"]))),
    )
    config["dashscope_api_key"] = str(config.get("dashscope_api_key", "")).strip()
    config["dashscope_base_url"] = str(config.get("dashscope_base_url", DEFAULT_CONFIG["dashscope_base_url"])).strip().rstrip("/")
    config["stt_dashscope_model"] = str(config.get("stt_dashscope_model", DEFAULT_CONFIG["stt_dashscope_model"])).strip() or DEFAULT_CONFIG["stt_dashscope_model"]
    config["stt_dashscope_timeout_seconds"] = max(10, int(config.get("stt_dashscope_timeout_seconds", DEFAULT_CONFIG["stt_dashscope_timeout_seconds"])))
    config["chat_profiles"] = config.get("chat_profiles") if isinstance(config.get("chat_profiles"), list) else []
    config["runtime_db_path"] = str(config.get("runtime_db_path", DEFAULT_CONFIG["runtime_db_path"])).strip() or DEFAULT_CONFIG["runtime_db_path"]
    config["executor_default_device_id"] = str(config.get("executor_default_device_id", "")).strip()
    config["executor_registration_token"] = str(config.get("executor_registration_token", "")).strip()
    config["executor_client_token"] = str(config.get("executor_client_token", "")).strip()
    config["executor_lease_seconds"] = max(30, int(config.get("executor_lease_seconds", DEFAULT_CONFIG["executor_lease_seconds"])))
    raw_tts_provider = str(config.get("tts_provider", DEFAULT_CONFIG["tts_provider"])).strip().lower()
    config["tts_provider"] = "gptsovits" if raw_tts_provider in {"gptsovits", "gpt-sovits", "gpt_sovits"} else "none"
    config["tts_output_format"] = str(config.get("tts_output_format", DEFAULT_CONFIG["tts_output_format"])).strip().lower() or DEFAULT_CONFIG["tts_output_format"]
    config["tts_voice"] = str(config.get("tts_voice", DEFAULT_CONFIG["tts_voice"])).strip() or DEFAULT_CONFIG["tts_voice"]
    config["voice_profiles_path"] = str(config.get("voice_profiles_path", DEFAULT_CONFIG["voice_profiles_path"])).strip() or DEFAULT_CONFIG["voice_profiles_path"]
    config["gptsovits_api_key"] = str(config.get("gptsovits_api_key", DEFAULT_CONFIG["gptsovits_api_key"])).strip()
    config["gptsovits_timeout_seconds"] = max(10, int(config.get("gptsovits_timeout_seconds", DEFAULT_CONFIG["gptsovits_timeout_seconds"])))
    config["gptsovits_auth_scheme"] = str(config.get("gptsovits_auth_scheme", DEFAULT_CONFIG["gptsovits_auth_scheme"])).strip().lower() or DEFAULT_CONFIG["gptsovits_auth_scheme"]
    for legacy_key in list(config):
        if str(legacy_key).startswith(LEGACY_REMOVED_TTS_PREFIX):
            config.pop(legacy_key, None)

    if config["stt_provider"] == "local" and config["stt_fallback_provider"] in {"", "none"} and config["dashscope_api_key"]:
        config["stt_fallback_provider"] = "dashscope"
    elif config["stt_provider"] == "dashscope" and config["stt_fallback_provider"] in {"", "none"} and config["whisper_model"]:
        config["stt_fallback_provider"] = "local"

    if "local" in {config["stt_provider"], config["stt_fallback_provider"]}:
        config["request_timeout_seconds"] = max(300, int(config["request_timeout_seconds"]))
    else:
        config["request_timeout_seconds"] = max(60, int(config["request_timeout_seconds"]))

    return config


def load_raw_config_file() -> Dict[str, Any]:
    if not CONFIG_PATH.exists():
        return {}

    try:
        payload = json.loads(CONFIG_PATH.read_text(encoding="utf-8"))
        return dict(payload) if isinstance(payload, dict) else {}
    except Exception as exception:
        logging.warning("Failed to load raw backend_config.json: %s", exception)
        return {}


def save_config(config_payload: Dict[str, Any]) -> Dict[str, Any]:
    merged = dict(DEFAULT_CONFIG)
    merged.update({key: value for key, value in (config_payload or {}).items() if value is not None})
    CONFIG_PATH.write_text(json.dumps(merged, ensure_ascii=False, indent=2), encoding="utf-8")
    return merged


def ensure_avatar_presets_file_exists() -> None:
    if AVATAR_PRESETS_PATH.exists():
        return

    template = {
        "current_avatar_preset_id": "classic",
        "presets": [
            {
                "id": "classic",
                "name": "经典粉白",
                "description": "默认的爱莉希雅外观。",
                "tts_voice": "aili-main",
                "chat_model_id": "qwen-flash",
                "agent_model_id": "qwen-plus",
                "accent_color": "#FFB6C1",
                "bubble_background": "#141722EE",
                "material_tint": "#FFFFFF",
            },
            {
                "id": "rose-dream",
                "name": "蔷薇梦境",
                "description": "更柔和的蔷薇主题外观。",
                "tts_voice": "aili-main",
                "chat_model_id": "qwen-plus",
                "agent_model_id": "qwen-plus",
                "accent_color": "#FF8FB1",
                "bubble_background": "#251522EE",
                "material_tint": "#FFE4F1",
            },
        ],
    }

    try:
        AVATAR_PRESETS_PATH.write_text(json.dumps(template, ensure_ascii=False, indent=2), encoding="utf-8")
        logging.warning("Created missing avatar preset template at %s", AVATAR_PRESETS_PATH)
    except Exception as exception:
        logging.warning("Failed to create avatar preset template at %s: %s", AVATAR_PRESETS_PATH, exception)


def load_avatar_presets() -> Dict[str, Any]:
    ensure_avatar_presets_file_exists()
    try:
        payload = json.loads(AVATAR_PRESETS_PATH.read_text(encoding="utf-8"))
    except Exception as exception:
        logging.warning("Failed to parse avatar_presets.json: %s", exception)
        payload = {}

    if isinstance(payload, list):
        raw_presets = payload
        current_avatar_preset_id = ""
    elif isinstance(payload, dict):
        raw_presets = payload.get("presets")
        current_avatar_preset_id = str(payload.get("current_avatar_preset_id", "") or "").strip()
    else:
        raw_presets = []
        current_avatar_preset_id = ""

    presets: List[Dict[str, Any]] = []
    seen_ids = set()
    for index, raw_item in enumerate(raw_presets or [], start=1):
        if not isinstance(raw_item, dict):
            continue

        preset_id = sanitize_identifier(raw_item.get("id") or raw_item.get("name"), f"preset-{index}")
        if preset_id in seen_ids:
            continue
        seen_ids.add(preset_id)
        presets.append(
            {
                "id": preset_id,
                "name": str(raw_item.get("name", preset_id) or preset_id).strip(),
                "description": str(raw_item.get("description", "") or "").strip(),
                "tts_voice": str(raw_item.get("tts_voice", CONFIG.get("tts_voice", "")) or CONFIG.get("tts_voice", "")).strip(),
                "chat_model_id": str(raw_item.get("chat_model_id", "") or "").strip(),
                "agent_model_id": str(raw_item.get("agent_model_id", "") or "").strip(),
                "accent_color": str(raw_item.get("accent_color", "#FFB6C1") or "#FFB6C1").strip(),
                "bubble_background": str(raw_item.get("bubble_background", "#141722EE") or "#141722EE").strip(),
                "material_tint": str(raw_item.get("material_tint", "#FFFFFF") or "#FFFFFF").strip(),
            }
        )

    if presets and current_avatar_preset_id not in {item["id"] for item in presets}:
        current_avatar_preset_id = presets[0]["id"]

    return {
        "current_avatar_preset_id": current_avatar_preset_id,
        "presets": presets,
    }


ensure_config_file_exists()
CONFIG = load_config()
RUNTIME = DesktopRuntimeContext(ROOT_DIR, CONFIG)


# --- ChatProfile：支持多供应商/多 Key；id 用于 API 请求体 model_id -----------------
def sanitize_identifier(value: str, fallback: str) -> str:
    """生成可用的 profile id slug；非法字符替换为连字符，空则使用 fallback。"""
    normalized = re.sub(r"[^a-zA-Z0-9_-]+", "-", str(value or "").strip()).strip("-").lower()
    return normalized or fallback


def is_placeholder_chat_api_key(value: str) -> bool:
    """True 表示 key 为空、在占位集合中，或符合 YOUR_*_API_KEY 命名模式。"""
    normalized = str(value or "").strip()
    if normalized in PLACEHOLDER_CHAT_KEYS:
        return True

    upper = normalized.upper()
    if upper.startswith("YOUR_") and upper.endswith("_API_KEY"):
        return True

    return False


@dataclass
class ChatProfile:
    """单条聊天/Agent 配置：对应 backend_config.json 里 chat_profiles 的一项。"""
    profile_id: str
    name: str
    provider: str
    api_url: str
    api_key: str
    model: str
    temperature: float = 0.25
    max_tokens: int = 640
    enabled: bool = True
    system_prompt: str = SYSTEM_PROMPT


def is_loopback_chat_endpoint(api_url: str) -> bool:
    normalized = str(api_url or "").strip()
    if not normalized:
        return False

    try:
        parsed = urlparse(normalized)
    except Exception:
        return False

    hostname = str(parsed.hostname or "").strip().lower()
    return hostname in {"127.0.0.1", "localhost", "::1"}


def build_legacy_chat_profile(config: Dict[str, Any]) -> ChatProfile:
    """当 chat_profiles 为空时，从顶层 chat_api_url/chat_api_key 等字段合成一条 default profile。"""
    api_url = str(config.get("chat_api_url", DEFAULT_CONFIG["chat_api_url"])).strip().rstrip("/")
    model = str(config.get("chat_model", DEFAULT_CONFIG["chat_model"])).strip() or DEFAULT_CONFIG["chat_model"]
    profile_name = "Default Chat"
    if is_loopback_chat_endpoint(api_url):
        profile_name = "DeepSeek R1 8B Local" if model.lower() == "deepseek-r1:8b" else f"Local {model}"

    return ChatProfile(
        profile_id="default",
        name=profile_name,
        provider=coerce_chat_provider(config.get("chat_provider", DEFAULT_CONFIG["chat_provider"])),
        api_url=api_url,
        api_key=str(config.get("chat_api_key", "")).strip(),
        model=model,
        temperature=0.25,
        max_tokens=640,
        enabled=True,
        system_prompt=SYSTEM_PROMPT,
    )


def parse_chat_profile(raw_profile: Any, index: int) -> Optional[ChatProfile]:
    """将 json 中的 dict 转为 ChatProfile；非法结构返回 None。兼容旧字段名 chat_api_url 等。"""
    if not isinstance(raw_profile, dict):
        return None

    fallback_name = f"chat-{index}"
    raw_name = str(raw_profile.get("name", "")).strip()
    profile_id = sanitize_identifier(
        raw_profile.get("id") or raw_name or fallback_name,
        fallback_name,
    )

    return ChatProfile(
        profile_id=profile_id,
        name=raw_name or profile_id,
        provider=coerce_chat_provider(raw_profile.get("provider", DEFAULT_CONFIG["chat_provider"])),
        api_url=str(raw_profile.get("api_url", raw_profile.get("chat_api_url", DEFAULT_CONFIG["chat_api_url"]))).strip().rstrip("/"),
        api_key=str(raw_profile.get("api_key", raw_profile.get("chat_api_key", ""))).strip(),
        model=str(raw_profile.get("model", raw_profile.get("chat_model", DEFAULT_CONFIG["chat_model"]))).strip(),
        temperature=parse_float(raw_profile.get("temperature", 0.25), 0.25),
        max_tokens=max(1, parse_int(raw_profile.get("max_tokens", 640), 640)),
        enabled=parse_bool(raw_profile.get("enabled", True), True),
        system_prompt=str(raw_profile.get("system_prompt", SYSTEM_PROMPT)).strip() or SYSTEM_PROMPT,
    )


def load_chat_profiles(config: Dict[str, Any]) -> Tuple[Dict[str, ChatProfile], str]:
    """加载全部 profile，处理 id 冲突加后缀，并解析 default_chat_profile 得到默认 id。"""
    profiles: Dict[str, ChatProfile] = {}
    raw_profiles = config.get("chat_profiles") if isinstance(config.get("chat_profiles"), list) else []

    for index, raw_profile in enumerate(raw_profiles, start=1):
        profile = parse_chat_profile(raw_profile, index)
        if profile is None:
            continue

        unique_id = profile.profile_id
        suffix = 2
        while unique_id in profiles:
            unique_id = f"{profile.profile_id}-{suffix}"
            suffix += 1

        if unique_id != profile.profile_id:
            profile.profile_id = unique_id

        profiles[profile.profile_id] = profile

    if not profiles:
        legacy_profile = build_legacy_chat_profile(config)
        profiles[legacy_profile.profile_id] = legacy_profile

    requested_default = sanitize_identifier(config.get("default_chat_profile", ""), "")
    enabled_profiles = [profile for profile in profiles.values() if profile.enabled]

    if requested_default and requested_default in profiles and profiles[requested_default].enabled:
        default_profile_id = requested_default
    elif enabled_profiles:
        default_profile_id = enabled_profiles[0].profile_id
    else:
        default_profile_id = next(iter(profiles.keys()))

    return profiles, default_profile_id


def resolve_default_profile_id(requested_profile_id: str, fallback_profile_id: str) -> str:
    """在请求指定 id、fallback、首个 enabled 之间选择实际可用的 profile id。"""
    normalized_requested = sanitize_identifier(requested_profile_id, "")
    if normalized_requested and normalized_requested in CHAT_PROFILES and CHAT_PROFILES[normalized_requested].enabled:
        return normalized_requested

    if fallback_profile_id in CHAT_PROFILES and CHAT_PROFILES[fallback_profile_id].enabled:
        return fallback_profile_id

    for profile in CHAT_PROFILES.values():
        if profile.enabled:
            return profile.profile_id

    return next(iter(CHAT_PROFILES.keys())) if CHAT_PROFILES else ""


def _save_json_state(path: Path, payload: Dict[str, Any]) -> Dict[str, Any]:
    path.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")
    return payload


def _normalize_text_list(value: Any) -> List[str]:
    if isinstance(value, list):
        candidates = value
    elif isinstance(value, str):
        candidates = value.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    else:
        candidates = []

    resolved: List[str] = []
    for item in candidates:
        normalized = str(item or "").strip()
        if normalized:
            resolved.append(normalized)
    return resolved


def _normalize_string_dict(value: Any) -> Dict[str, str]:
    if not isinstance(value, dict):
        return {}
    return {
        str(key or "").strip(): str(item or "").strip()
        for key, item in value.items()
        if str(key or "").strip()
    }


def ensure_character_profiles_file_exists() -> None:
    if CHARACTER_PROFILES_PATH.exists():
        return

    default_avatar_preset_id = ""
    if isinstance(globals().get("AVATAR_PRESET_STATE"), dict):
        presets = globals()["AVATAR_PRESET_STATE"].get("presets") or []
        if isinstance(presets, list) and presets:
            default_avatar_preset_id = str(presets[0].get("id", "") or "").strip()

    default_role_skill_id = ""
    if isinstance(globals().get("ROLE_SKILL_STATE"), dict):
        default_role_skill_id = sanitize_role_skill_id(
            globals()["ROLE_SKILL_STATE"].get("current_role_skill_id", ""),
            "",
        )
    if not default_role_skill_id and (ROLE_SKILLS_ROOT / "elysia-skill" / "SKILL.md").exists():
        default_role_skill_id = "elysia-skill"

    template = {
        "current_character_profile_id": "elysia-main",
        "profiles": [
            {
                "id": "elysia-main",
                "name": "爱莉希雅",
                "identity_prompt": "你是用户的桌面人物助手，名字是爱莉希雅。",
                "relationship_prompt": "你和用户是长期协作、也会陪伴聊天的搭档关系。",
                "speech_style_rules": [
                    "语气自然、温柔、可靠，但不要为了可爱牺牲准确度。",
                    "先直接回答当前问题，再补充少量关键背景。",
                ],
                "forbidden_patterns": [
                    "不要编造事实。",
                    "不要输出内部思考或 <think> 标签。",
                ],
                "example_dialogues": [
                    "用户：今天有点乱。助手：那我们先把最急的一件事拎出来，我陪你一点点理顺。",
                    "用户：帮我看代码。助手：可以，我先抓主问题，再把改动方案给你补齐。",
                ],
                "voice_profile_id": str(CONFIG.get('tts_voice', 'aili-main') or 'aili-main').strip() or "aili-main",
                "avatar_preset_id": default_avatar_preset_id,
                "role_skill_id": default_role_skill_id,
            }
        ],
    }

    try:
        _save_json_state(CHARACTER_PROFILES_PATH, template)
        logging.warning("Created missing character profile template at %s", CHARACTER_PROFILES_PATH)
    except Exception as exception:
        logging.warning("Failed to create character profile template at %s: %s", CHARACTER_PROFILES_PATH, exception)


def ensure_task_profiles_file_exists() -> None:
    if TASK_PROFILES_PATH.exists():
        return

    default_chat_model_id = str(DEFAULT_CHAT_PROFILE_ID or "").strip()
    default_agent_model_id = str(DEFAULT_AGENT_CHAT_PROFILE_ID or default_chat_model_id).strip()
    default_coding_model_id = default_agent_model_id or default_chat_model_id
    template = {
        "current_task_profile_id": "balanced",
        "profiles": [
            {
                "id": "balanced",
                "name": "默认任务",
                "description": "通用聊天、陪伴和编程协作的默认任务路由。",
                "default_chat_model_id": default_chat_model_id,
                "default_agent_model_id": default_agent_model_id,
                "default_coding_model_id": default_coding_model_id,
                "routing_overrides": {
                    "companion": default_chat_model_id,
                    "chat": default_chat_model_id,
                    "agent": default_agent_model_id,
                    "coding": default_coding_model_id,
                },
                "tool_policy": "open/search/folder/url 可直接执行，command 必须走确认队列。",
            }
        ],
    }

    try:
        _save_json_state(TASK_PROFILES_PATH, template)
        logging.warning("Created missing task profile template at %s", TASK_PROFILES_PATH)
    except Exception as exception:
        logging.warning("Failed to create task profile template at %s: %s", TASK_PROFILES_PATH, exception)


def ensure_bundle_profiles_file_exists() -> None:
    if BUNDLES_PATH.exists():
        return

    default_character_profile_id = ""
    if isinstance(globals().get("CHARACTER_PROFILE_STATE"), dict):
        default_character_profile_id = str(globals()["CHARACTER_PROFILE_STATE"].get("current_character_profile_id", "") or "").strip()
    default_task_profile_id = ""
    if isinstance(globals().get("TASK_PROFILE_STATE"), dict):
        default_task_profile_id = str(globals()["TASK_PROFILE_STATE"].get("current_task_profile_id", "") or "").strip()

    template = {
        "current_bundle_id": "elysia-balanced",
        "bundles": [
            {
                "id": "elysia-balanced",
                "name": "爱莉希雅默认配套",
                "character_profile_id": default_character_profile_id or "elysia-main",
                "task_profile_id": default_task_profile_id or "balanced",
                "description": "默认人物与默认任务的组合。",
                "tags": ["default", "starter"],
            }
        ],
    }

    try:
        _save_json_state(BUNDLES_PATH, template)
        logging.warning("Created missing bundle template at %s", BUNDLES_PATH)
    except Exception as exception:
        logging.warning("Failed to create bundle template at %s: %s", BUNDLES_PATH, exception)


def load_character_profiles() -> Dict[str, Any]:
    ensure_character_profiles_file_exists()
    try:
        payload = json.loads(CHARACTER_PROFILES_PATH.read_text(encoding="utf-8"))
    except Exception as exception:
        logging.warning("Failed to parse character_profiles.json: %s", exception)
        payload = {}

    if isinstance(payload, list):
        raw_profiles = payload
        current_character_profile_id = ""
    elif isinstance(payload, dict):
        raw_profiles = payload.get("profiles")
        current_character_profile_id = str(payload.get("current_character_profile_id", "") or "").strip()
    else:
        raw_profiles = []
        current_character_profile_id = ""

    profiles: List[Dict[str, Any]] = []
    seen_ids = set()
    fallback_voice_profile_id = str(CONFIG.get("tts_voice", "aili-main") or "aili-main").strip() or "aili-main"
    for index, raw_item in enumerate(raw_profiles or [], start=1):
        if not isinstance(raw_item, dict):
            continue

        profile_id = sanitize_identifier(raw_item.get("id") or raw_item.get("name"), f"character-{index}")
        if profile_id in seen_ids:
            continue
        seen_ids.add(profile_id)
        role_skill_id = sanitize_role_skill_id(raw_item.get("role_skill_id"), "")
        if not role_skill_id and profile_id == "elysia-main" and find_role_skill("elysia-skill", globals().get("ROLE_SKILL_STATE", {})):
            role_skill_id = "elysia-skill"
        profiles.append(
            {
                "id": profile_id,
                "name": str(raw_item.get("name", profile_id) or profile_id).strip() or profile_id,
                "identity_prompt": str(raw_item.get("identity_prompt", "") or "").strip(),
                "relationship_prompt": str(raw_item.get("relationship_prompt", "") or "").strip(),
                "speech_style_rules": _normalize_text_list(raw_item.get("speech_style_rules")),
                "forbidden_patterns": _normalize_text_list(raw_item.get("forbidden_patterns")),
                "example_dialogues": _normalize_text_list(raw_item.get("example_dialogues")),
                "voice_profile_id": str(
                    raw_item.get("voice_profile_id", raw_item.get("tts_voice", fallback_voice_profile_id)) or fallback_voice_profile_id
                ).strip()
                or fallback_voice_profile_id,
                "avatar_preset_id": sanitize_identifier(raw_item.get("avatar_preset_id"), "") if raw_item.get("avatar_preset_id") else "",
                "role_skill_id": role_skill_id,
            }
        )

    if profiles and current_character_profile_id not in {item["id"] for item in profiles}:
        current_character_profile_id = profiles[0]["id"]

    return {
        "current_character_profile_id": current_character_profile_id,
        "profiles": profiles,
    }


def load_task_profiles() -> Dict[str, Any]:
    ensure_task_profiles_file_exists()
    try:
        payload = json.loads(TASK_PROFILES_PATH.read_text(encoding="utf-8"))
    except Exception as exception:
        logging.warning("Failed to parse task_profiles.json: %s", exception)
        payload = {}

    if isinstance(payload, list):
        raw_profiles = payload
        current_task_profile_id = ""
    elif isinstance(payload, dict):
        raw_profiles = payload.get("profiles")
        current_task_profile_id = str(payload.get("current_task_profile_id", "") or "").strip()
    else:
        raw_profiles = []
        current_task_profile_id = ""

    default_chat_model_id = str(DEFAULT_CHAT_PROFILE_ID or "").strip()
    default_agent_model_id = str(DEFAULT_AGENT_CHAT_PROFILE_ID or default_chat_model_id).strip()
    profiles: List[Dict[str, Any]] = []
    seen_ids = set()
    for index, raw_item in enumerate(raw_profiles or [], start=1):
        if not isinstance(raw_item, dict):
            continue

        profile_id = sanitize_identifier(raw_item.get("id") or raw_item.get("name"), f"task-{index}")
        if profile_id in seen_ids:
            continue
        seen_ids.add(profile_id)
        default_coding_model_id = str(
            raw_item.get("default_coding_model_id", raw_item.get("default_agent_model_id", default_agent_model_id)) or default_agent_model_id
        ).strip() or default_agent_model_id
        profiles.append(
            {
                "id": profile_id,
                "name": str(raw_item.get("name", profile_id) or profile_id).strip() or profile_id,
                "description": str(raw_item.get("description", "") or "").strip(),
                "default_chat_model_id": sanitize_identifier(raw_item.get("default_chat_model_id"), default_chat_model_id)
                if raw_item.get("default_chat_model_id")
                else default_chat_model_id,
                "default_agent_model_id": sanitize_identifier(raw_item.get("default_agent_model_id"), default_agent_model_id)
                if raw_item.get("default_agent_model_id")
                else default_agent_model_id,
                "default_coding_model_id": sanitize_identifier(default_coding_model_id, default_agent_model_id)
                if default_coding_model_id
                else default_agent_model_id,
                "routing_overrides": _normalize_string_dict(raw_item.get("routing_overrides")),
                "tool_policy": str(raw_item.get("tool_policy", "") or "").strip(),
            }
        )

    if profiles and current_task_profile_id not in {item["id"] for item in profiles}:
        current_task_profile_id = profiles[0]["id"]

    return {
        "current_task_profile_id": current_task_profile_id,
        "profiles": profiles,
    }


def load_bundle_profiles() -> Dict[str, Any]:
    ensure_bundle_profiles_file_exists()
    try:
        payload = json.loads(BUNDLES_PATH.read_text(encoding="utf-8"))
    except Exception as exception:
        logging.warning("Failed to parse bundles.json: %s", exception)
        payload = {}

    if isinstance(payload, list):
        raw_bundles = payload
        current_bundle_id = ""
    elif isinstance(payload, dict):
        raw_bundles = payload.get("bundles")
        current_bundle_id = str(payload.get("current_bundle_id", "") or "").strip()
    else:
        raw_bundles = []
        current_bundle_id = ""

    bundles: List[Dict[str, Any]] = []
    seen_ids = set()
    for index, raw_item in enumerate(raw_bundles or [], start=1):
        if not isinstance(raw_item, dict):
            continue

        bundle_id = sanitize_identifier(raw_item.get("id") or raw_item.get("name"), f"bundle-{index}")
        if bundle_id in seen_ids:
            continue
        seen_ids.add(bundle_id)
        bundles.append(
            {
                "id": bundle_id,
                "name": str(raw_item.get("name", bundle_id) or bundle_id).strip() or bundle_id,
                "character_profile_id": sanitize_identifier(raw_item.get("character_profile_id"), "")
                if raw_item.get("character_profile_id")
                else "",
                "task_profile_id": sanitize_identifier(raw_item.get("task_profile_id"), "")
                if raw_item.get("task_profile_id")
                else "",
                "description": str(raw_item.get("description", "") or "").strip(),
                "tags": _normalize_text_list(raw_item.get("tags")),
            }
        )

    if bundles and current_bundle_id not in {item["id"] for item in bundles}:
        current_bundle_id = bundles[0]["id"]

    return {
        "current_bundle_id": current_bundle_id,
        "bundles": bundles,
    }


def save_character_profiles_state(state: Dict[str, Any]) -> Dict[str, Any]:
    payload = {
        "current_character_profile_id": str(state.get("current_character_profile_id", "") or "").strip(),
        "profiles": list(state.get("profiles", []) or []),
    }
    return _save_json_state(CHARACTER_PROFILES_PATH, payload)


def save_task_profiles_state(state: Dict[str, Any]) -> Dict[str, Any]:
    payload = {
        "current_task_profile_id": str(state.get("current_task_profile_id", "") or "").strip(),
        "profiles": list(state.get("profiles", []) or []),
    }
    return _save_json_state(TASK_PROFILES_PATH, payload)


def save_bundle_profiles_state(state: Dict[str, Any]) -> Dict[str, Any]:
    payload = {
        "current_bundle_id": str(state.get("current_bundle_id", "") or "").strip(),
        "bundles": list(state.get("bundles", []) or []),
    }
    return _save_json_state(BUNDLES_PATH, payload)


def load_role_skill_state() -> Dict[str, Any]:
    return load_role_skill_registry(ROLE_SKILLS_ROOT, ROLE_SKILLS_PATH)


def save_role_skill_state(state: Dict[str, Any]) -> Dict[str, Any]:
    payload = {
        "current_role_skill_id": sanitize_role_skill_id(state.get("current_role_skill_id"), ""),
        "skills": list(state.get("skills", []) or []),
    }
    return _save_json_state(ROLE_SKILLS_PATH, payload)


def serialize_character_profile(profile: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "id": str(profile.get("id", "") or "").strip(),
        "name": str(profile.get("name", "") or "").strip(),
        "identity_prompt": str(profile.get("identity_prompt", "") or "").strip(),
        "relationship_prompt": str(profile.get("relationship_prompt", "") or "").strip(),
        "speech_style_rules": _normalize_text_list(profile.get("speech_style_rules")),
        "forbidden_patterns": _normalize_text_list(profile.get("forbidden_patterns")),
        "example_dialogues": _normalize_text_list(profile.get("example_dialogues")),
        "voice_profile_id": str(profile.get("voice_profile_id", "") or "").strip(),
        "avatar_preset_id": str(profile.get("avatar_preset_id", "") or "").strip(),
        "role_skill_id": sanitize_role_skill_id(profile.get("role_skill_id"), ""),
    }


def serialize_role_skill(skill: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "id": sanitize_role_skill_id(skill.get("id"), ""),
        "name": str(skill.get("name", "") or "").strip(),
        "description": str(skill.get("description", "") or "").strip(),
        "display_name": str(skill.get("display_name", skill.get("name", "")) or "").strip(),
        "installed_path": str(skill.get("installed_path", "") or "").strip(),
        "entry_file": str(skill.get("entry_file", "") or "").strip(),
        "validation_status": str(skill.get("validation_status", "") or "").strip(),
        "validation_message": str(skill.get("validation_message", "") or "").strip(),
        "last_loaded_at": str(skill.get("last_loaded_at", "") or "").strip(),
    }


def serialize_task_profile(profile: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "id": str(profile.get("id", "") or "").strip(),
        "name": str(profile.get("name", "") or "").strip(),
        "description": str(profile.get("description", "") or "").strip(),
        "default_chat_model_id": str(profile.get("default_chat_model_id", "") or "").strip(),
        "default_agent_model_id": str(profile.get("default_agent_model_id", "") or "").strip(),
        "default_coding_model_id": str(profile.get("default_coding_model_id", "") or "").strip(),
        "routing_overrides": _normalize_string_dict(profile.get("routing_overrides")),
        "tool_policy": str(profile.get("tool_policy", "") or "").strip(),
    }


def serialize_bundle_profile(bundle: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "id": str(bundle.get("id", "") or "").strip(),
        "name": str(bundle.get("name", "") or "").strip(),
        "character_profile_id": str(bundle.get("character_profile_id", "") or "").strip(),
        "task_profile_id": str(bundle.get("task_profile_id", "") or "").strip(),
        "description": str(bundle.get("description", "") or "").strip(),
        "tags": _normalize_text_list(bundle.get("tags")),
    }


def list_character_profiles() -> List[Dict[str, Any]]:
    return [serialize_character_profile(item) for item in CHARACTER_PROFILE_STATE.get("profiles", [])]


def list_role_skills() -> List[Dict[str, Any]]:
    return [serialize_role_skill(item) for item in ROLE_SKILL_STATE.get("skills", [])]


def find_installed_role_skill(skill_id: Optional[str]) -> Optional[Dict[str, Any]]:
    return find_role_skill(skill_id, ROLE_SKILL_STATE)


def find_character_profile(profile_id: Optional[str]) -> Optional[Dict[str, Any]]:
    normalized_profile_id = sanitize_identifier(profile_id, "") if profile_id else ""
    for profile in CHARACTER_PROFILE_STATE.get("profiles", []):
        if str(profile.get("id", "") or "").strip() == normalized_profile_id:
            return profile
    return None


def list_task_profiles() -> List[Dict[str, Any]]:
    return [serialize_task_profile(item) for item in TASK_PROFILE_STATE.get("profiles", [])]


def find_task_profile(profile_id: Optional[str]) -> Optional[Dict[str, Any]]:
    normalized_profile_id = sanitize_identifier(profile_id, "") if profile_id else ""
    for profile in TASK_PROFILE_STATE.get("profiles", []):
        if str(profile.get("id", "") or "").strip() == normalized_profile_id:
            return profile
    return None


def list_bundle_profiles() -> List[Dict[str, Any]]:
    return [serialize_bundle_profile(item) for item in BUNDLE_STATE.get("bundles", [])]


def find_bundle_profile(bundle_id: Optional[str]) -> Optional[Dict[str, Any]]:
    normalized_bundle_id = sanitize_identifier(bundle_id, "") if bundle_id else ""
    for bundle in BUNDLE_STATE.get("bundles", []):
        if str(bundle.get("id", "") or "").strip() == normalized_bundle_id:
            return bundle
    return None


CHAT_PROFILES, DEFAULT_CHAT_PROFILE_ID = load_chat_profiles(CONFIG)
DEFAULT_AGENT_CHAT_PROFILE_ID = resolve_default_profile_id(
    CONFIG.get("default_agent_chat_profile", ""),
    DEFAULT_CHAT_PROFILE_ID,
)
AGENT_RUNTIME = DesktopAgentRuntime(CONFIG, CHAT_PROFILES, DEFAULT_AGENT_CHAT_PROFILE_ID)
AVATAR_PRESET_STATE = load_avatar_presets()
ROLE_SKILL_STATE = load_role_skill_state()
CHARACTER_PROFILE_STATE = load_character_profiles()
TASK_PROFILE_STATE = load_task_profiles()
BUNDLE_STATE = load_bundle_profiles()
EVENT_HUB = RealtimeEventHub()


def reload_runtime_configuration() -> None:
    global CONFIG
    global CHAT_PROFILES
    global DEFAULT_CHAT_PROFILE_ID
    global DEFAULT_AGENT_CHAT_PROFILE_ID
    global AGENT_RUNTIME
    global AVATAR_PRESET_STATE
    global ROLE_SKILL_STATE
    global CHARACTER_PROFILE_STATE
    global TASK_PROFILE_STATE
    global BUNDLE_STATE

    CONFIG = load_config()
    CHAT_PROFILES, DEFAULT_CHAT_PROFILE_ID = load_chat_profiles(CONFIG)
    DEFAULT_AGENT_CHAT_PROFILE_ID = resolve_default_profile_id(
        CONFIG.get("default_agent_chat_profile", ""),
        DEFAULT_CHAT_PROFILE_ID,
    )
    AGENT_RUNTIME = DesktopAgentRuntime(CONFIG, CHAT_PROFILES, DEFAULT_AGENT_CHAT_PROFILE_ID)
    AVATAR_PRESET_STATE = load_avatar_presets()
    ROLE_SKILL_STATE = load_role_skill_state()
    CHARACTER_PROFILE_STATE = load_character_profiles()
    TASK_PROFILE_STATE = load_task_profiles()
    BUNDLE_STATE = load_bundle_profiles()
    RUNTIME.config = dict(CONFIG)


def normalize_session_mode(value: Optional[str]) -> str:
    return normalize_skill_mode(value, default="chat")


def serialize_avatar_preset(preset: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "id": str(preset.get("id", "") or "").strip(),
        "name": str(preset.get("name", "") or "").strip(),
        "description": str(preset.get("description", "") or "").strip(),
        "tts_voice": str(preset.get("tts_voice", "") or "").strip(),
        "chat_model_id": str(preset.get("chat_model_id", "") or "").strip(),
        "agent_model_id": str(preset.get("agent_model_id", "") or "").strip(),
        "accent_color": str(preset.get("accent_color", "") or "").strip(),
        "bubble_background": str(preset.get("bubble_background", "") or "").strip(),
        "material_tint": str(preset.get("material_tint", "") or "").strip(),
    }


def list_avatar_presets() -> List[Dict[str, Any]]:
    return [serialize_avatar_preset(item) for item in AVATAR_PRESET_STATE.get("presets", [])]


def find_avatar_preset(preset_id: Optional[str]) -> Optional[Dict[str, Any]]:
    normalized_preset_id = sanitize_identifier(preset_id, "") if preset_id else ""
    for preset in AVATAR_PRESET_STATE.get("presets", []):
        if str(preset.get("id", "")).strip() == normalized_preset_id:
            return preset
    return None


def list_voice_profiles() -> List[Dict[str, Any]]:
    voice_profiles = getattr(RUNTIME.tts_service, "voice_profiles", {}) if getattr(RUNTIME, "tts_service", None) is not None else {}
    if not isinstance(voice_profiles, dict):
        voice_profiles = {}

    items: List[Dict[str, Any]] = []
    for voice_id, profile in voice_profiles.items():
        items.append(
            {
                "id": str(voice_id or "").strip(),
                "name": str(getattr(profile, "name", voice_id) or voice_id).strip() or str(voice_id or "").strip(),
                "output_format": str(getattr(profile, "output_format", "") or "").strip(),
                "model_id": str(getattr(profile, "model_id", "") or "").strip(),
                "speaker_id": str(getattr(profile, "speaker_id", "") or "").strip(),
                "emotion": str(getattr(profile, "emotion", "") or "").strip(),
                "speed": getattr(profile, "speed", None),
            }
        )

    if not items:
        fallback_voice_id = str(getattr(RUNTIME.tts_service, "default_voice", CONFIG.get("tts_voice", "")) or "").strip()
        if fallback_voice_id:
            items.append({"id": fallback_voice_id, "name": fallback_voice_id, "output_format": CONFIG.get("tts_output_format", "wav")})
    return items


def _resolve_session_summary(thread_id: Optional[str] = None) -> Dict[str, Any]:
    resolved_thread_id = str(thread_id or "").strip()
    if not resolved_thread_id:
        resolved_thread_id = str(RUNTIME.get_control_panel_state().get("current_thread_id", "") or "").strip()
    if not resolved_thread_id:
        return {}
    session = RUNTIME.get_conversation_session(resolved_thread_id)
    return dict(session or {})


def get_current_bundle_id(thread_id: Optional[str] = None) -> str:
    session = _resolve_session_summary(thread_id)
    requested_bundle_id = str(session.get("bundle_id", "") or "").strip()
    bundle = find_bundle_profile(requested_bundle_id)
    if bundle is not None:
        return str(bundle.get("id", "") or "").strip()

    state = RUNTIME.get_control_panel_state()
    requested_bundle_id = str(state.get("current_bundle_id", "") or "").strip()
    bundle = find_bundle_profile(requested_bundle_id)
    if bundle is not None:
        return str(bundle.get("id", "") or "").strip()

    configured_bundle_id = str(BUNDLE_STATE.get("current_bundle_id", "") or "").strip()
    bundle = find_bundle_profile(configured_bundle_id)
    if bundle is not None:
        return str(bundle.get("id", "") or "").strip()

    bundles = BUNDLE_STATE.get("bundles", [])
    if bundles:
        return str(bundles[0].get("id", "") or "").strip()
    return ""


def get_current_character_profile(thread_id: Optional[str] = None) -> Optional[Dict[str, Any]]:
    session = _resolve_session_summary(thread_id)
    requested_profile_id = str(session.get("character_profile_id", "") or "").strip()
    profile = find_character_profile(requested_profile_id)
    if profile is not None:
        return profile

    bundle = find_bundle_profile(session.get("bundle_id"))
    if bundle is not None:
        profile = find_character_profile(bundle.get("character_profile_id"))
        if profile is not None:
            return profile

    state = RUNTIME.get_control_panel_state()
    requested_profile_id = str(state.get("current_character_profile_id", "") or "").strip()
    profile = find_character_profile(requested_profile_id)
    if profile is not None:
        return profile

    bundle = find_bundle_profile(state.get("current_bundle_id"))
    if bundle is not None:
        profile = find_character_profile(bundle.get("character_profile_id"))
        if profile is not None:
            return profile

    configured_profile_id = str(CHARACTER_PROFILE_STATE.get("current_character_profile_id", "") or "").strip()
    profile = find_character_profile(configured_profile_id)
    if profile is not None:
        return profile

    profiles = CHARACTER_PROFILE_STATE.get("profiles", [])
    return profiles[0] if profiles else None


def get_current_task_profile(thread_id: Optional[str] = None) -> Optional[Dict[str, Any]]:
    session = _resolve_session_summary(thread_id)
    requested_profile_id = str(session.get("task_profile_id", "") or "").strip()
    profile = find_task_profile(requested_profile_id)
    if profile is not None:
        return profile

    bundle = find_bundle_profile(session.get("bundle_id"))
    if bundle is not None:
        profile = find_task_profile(bundle.get("task_profile_id"))
        if profile is not None:
            return profile

    state = RUNTIME.get_control_panel_state()
    requested_profile_id = str(state.get("current_task_profile_id", "") or "").strip()
    profile = find_task_profile(requested_profile_id)
    if profile is not None:
        return profile

    bundle = find_bundle_profile(state.get("current_bundle_id"))
    if bundle is not None:
        profile = find_task_profile(bundle.get("task_profile_id"))
        if profile is not None:
            return profile

    configured_profile_id = str(TASK_PROFILE_STATE.get("current_task_profile_id", "") or "").strip()
    profile = find_task_profile(configured_profile_id)
    if profile is not None:
        return profile

    profiles = TASK_PROFILE_STATE.get("profiles", [])
    return profiles[0] if profiles else None


def get_current_character_profile_id(thread_id: Optional[str] = None) -> str:
    profile = get_current_character_profile(thread_id)
    return str(profile.get("id", "") or "").strip() if profile else ""


def get_current_role_skill_id(thread_id: Optional[str] = None) -> str:
    profile = get_current_character_profile(thread_id)
    profile_role_skill_id = sanitize_role_skill_id((profile or {}).get("role_skill_id"), "")
    if profile_role_skill_id and find_installed_role_skill(profile_role_skill_id):
        return profile_role_skill_id

    state = RUNTIME.get_control_panel_state()
    requested_role_skill_id = sanitize_role_skill_id(state.get("current_role_skill_id"), "")
    if requested_role_skill_id and find_installed_role_skill(requested_role_skill_id):
        return requested_role_skill_id

    configured_role_skill_id = sanitize_role_skill_id(ROLE_SKILL_STATE.get("current_role_skill_id", ""), "")
    if configured_role_skill_id and find_installed_role_skill(configured_role_skill_id):
        return configured_role_skill_id

    for skill in ROLE_SKILL_STATE.get("skills", []):
        if skill.get("validation_status") == "valid":
            return sanitize_role_skill_id(skill.get("id"), "")
    return ""


def get_current_task_profile_id(thread_id: Optional[str] = None) -> str:
    profile = get_current_task_profile(thread_id)
    return str(profile.get("id", "") or "").strip() if profile else ""


def get_current_voice_profile_id(thread_id: Optional[str] = None) -> str:
    session = _resolve_session_summary(thread_id)
    requested_voice_id = str(session.get("voice_profile_id", "") or "").strip()
    available_voice_ids = {item.get("id", "") for item in list_voice_profiles()}
    if requested_voice_id and requested_voice_id in available_voice_ids:
        return requested_voice_id

    character_profile = get_current_character_profile(thread_id)
    requested_voice_id = str((character_profile or {}).get("voice_profile_id", "") or "").strip()
    if requested_voice_id and requested_voice_id in available_voice_ids:
        return requested_voice_id

    state = RUNTIME.get_control_panel_state()
    requested_voice_id = str(state.get("current_voice_profile_id", "") or "").strip()
    if requested_voice_id and requested_voice_id in available_voice_ids:
        return requested_voice_id

    current_avatar_preset = find_avatar_preset(session.get("avatar_preset_id")) or find_avatar_preset(state.get("current_avatar_preset_id"))
    legacy_voice_id = str((current_avatar_preset or {}).get("tts_voice", "") or "").strip()
    if legacy_voice_id and legacy_voice_id in available_voice_ids:
        return legacy_voice_id

    default_voice = str(getattr(RUNTIME.tts_service, "default_voice", CONFIG.get("tts_voice", "")) or "").strip()
    return default_voice


def get_current_avatar_preset_id(thread_id: Optional[str] = None) -> str:
    session = _resolve_session_summary(thread_id)
    requested_preset_id = str(session.get("avatar_preset_id", "") or "").strip()
    preset = find_avatar_preset(requested_preset_id)
    if preset is not None:
        return str(preset.get("id", "") or "").strip()

    character_profile = get_current_character_profile(thread_id)
    preset = find_avatar_preset((character_profile or {}).get("avatar_preset_id"))
    if preset is not None:
        return str(preset.get("id", "") or "").strip()

    state = RUNTIME.get_control_panel_state()
    requested_preset_id = str(state.get("current_avatar_preset_id", "") or "").strip()
    preset = find_avatar_preset(requested_preset_id)
    if preset is not None:
        return str(preset.get("id", "") or "").strip()

    configured_preset_id = str(AVATAR_PRESET_STATE.get("current_avatar_preset_id", "") or "").strip()
    preset = find_avatar_preset(configured_preset_id)
    if preset is not None:
        return str(preset.get("id", "") or "").strip()

    presets = AVATAR_PRESET_STATE.get("presets", [])
    if presets:
        return str(presets[0].get("id", "") or "").strip()
    return ""


def get_session_model_overrides(thread_id: Optional[str] = None) -> Dict[str, str]:
    session = _resolve_session_summary(thread_id)
    return _normalize_string_dict(session.get("session_model_overrides"))


def resolve_task_model_id(scope: str, thread_id: Optional[str] = None) -> str:
    normalized_scope = str(scope or "").strip().lower() or "chat"
    if normalized_scope == "companion":
        normalized_scope = "chat"

    overrides = get_session_model_overrides(thread_id)
    override_value = overrides.get(normalized_scope)
    if override_value:
        return sanitize_identifier(override_value, "")

    task_profile = get_current_task_profile(thread_id)
    routing_overrides = _normalize_string_dict((task_profile or {}).get("routing_overrides"))
    if normalized_scope in routing_overrides and routing_overrides[normalized_scope]:
        return sanitize_identifier(routing_overrides[normalized_scope], "")

    if task_profile is not None:
        if normalized_scope == "agent":
            candidate = str(task_profile.get("default_agent_model_id", "") or "").strip()
            if candidate:
                return sanitize_identifier(candidate, DEFAULT_AGENT_CHAT_PROFILE_ID)
        if normalized_scope == "coding":
            candidate = str(task_profile.get("default_coding_model_id", "") or "").strip() or str(task_profile.get("default_agent_model_id", "") or "").strip()
            if candidate:
                return sanitize_identifier(candidate, DEFAULT_AGENT_CHAT_PROFILE_ID)

        candidate = str(task_profile.get("default_chat_model_id", "") or "").strip()
        if candidate:
            return sanitize_identifier(candidate, DEFAULT_CHAT_PROFILE_ID)

    return DEFAULT_AGENT_CHAT_PROFILE_ID if normalized_scope in {"agent", "coding"} else DEFAULT_CHAT_PROFILE_ID


def build_routing_state(thread_id: Optional[str] = None) -> Dict[str, Any]:
    task_profile = get_current_task_profile(thread_id)
    return {
        "current_task_profile_id": get_current_task_profile_id(thread_id),
        "current_bundle_id": get_current_bundle_id(thread_id),
        "default_chat_model_id": resolve_task_model_id("chat", thread_id),
        "default_agent_model_id": resolve_task_model_id("agent", thread_id),
        "default_coding_model_id": resolve_task_model_id("coding", thread_id),
        "routing_overrides": _normalize_string_dict((task_profile or {}).get("routing_overrides")),
        "session_model_overrides": get_session_model_overrides(thread_id),
        "tool_policy": str((task_profile or {}).get("tool_policy", "") or "").strip(),
        "tts_provider": str(CONFIG.get("tts_provider", "") or "").strip(),
        "current_voice_profile_id": get_current_voice_profile_id(thread_id),
    }


def get_control_panel_state() -> Dict[str, Any]:
    state = RUNTIME.get_control_panel_state()
    state["current_mode"] = normalize_session_mode(state.get("current_mode"))
    if not state.get("current_avatar_preset_id"):
        state["current_avatar_preset_id"] = get_current_avatar_preset_id()
    if not state.get("current_character_profile_id"):
        state["current_character_profile_id"] = get_current_character_profile_id()
    if not state.get("current_role_skill_id"):
        state["current_role_skill_id"] = get_current_role_skill_id()
    if not state.get("current_task_profile_id"):
        state["current_task_profile_id"] = get_current_task_profile_id()
    if not state.get("current_bundle_id"):
        state["current_bundle_id"] = get_current_bundle_id()
    if not state.get("current_voice_profile_id"):
        state["current_voice_profile_id"] = get_current_voice_profile_id()
    return state


def update_control_panel_state(updates: Optional[Dict[str, Any]] = None) -> Dict[str, Any]:
    normalized_updates = dict(updates or {})
    if "current_mode" in normalized_updates:
        normalized_updates["current_mode"] = normalize_session_mode(normalized_updates.get("current_mode"))
    if "current_role_skill_id" in normalized_updates:
        normalized_updates["current_role_skill_id"] = sanitize_role_skill_id(normalized_updates.get("current_role_skill_id"), "")
    return RUNTIME.update_control_panel_state(normalized_updates)


def get_active_session_summary() -> Optional[Dict[str, Any]]:
    state = get_control_panel_state()
    current_thread_id = str(state.get("current_thread_id", "") or "").strip()
    if current_thread_id:
        current_session = RUNTIME.get_conversation_session(current_thread_id)
        if current_session is not None:
            return current_session

    sessions = RUNTIME.list_conversation_sessions(limit=1, offset=0)
    if not sessions:
        return None

    current_session = sessions[0]
    RUNTIME.mark_current_session(
        current_session.get("thread_id", ""),
        mode=current_session.get("mode") or state.get("current_mode", "chat"),
        avatar_preset_id=current_session.get("avatar_preset_id") or state.get("current_avatar_preset_id", ""),
        display_title=current_session.get("display_title", ""),
        character_profile_id=current_session.get("character_profile_id") or state.get("current_character_profile_id", ""),
        task_profile_id=current_session.get("task_profile_id") or state.get("current_task_profile_id", ""),
        bundle_id=current_session.get("bundle_id") or state.get("current_bundle_id", ""),
        voice_profile_id=current_session.get("voice_profile_id") or state.get("current_voice_profile_id", ""),
        session_model_overrides=current_session.get("session_model_overrides") or {},
    )
    return current_session


def ensure_active_session_state() -> Dict[str, Any]:
    state = get_control_panel_state()
    current_session = get_active_session_summary()
    if current_session is None:
        return state

    update_payload = {
        "current_thread_id": current_session.get("thread_id", ""),
        "current_mode": current_session.get("mode") or state.get("current_mode", "chat"),
        "current_avatar_preset_id": current_session.get("avatar_preset_id") or state.get("current_avatar_preset_id", ""),
        "current_character_profile_id": current_session.get("character_profile_id") or state.get("current_character_profile_id", ""),
        "current_task_profile_id": current_session.get("task_profile_id") or state.get("current_task_profile_id", ""),
        "current_bundle_id": current_session.get("bundle_id") or state.get("current_bundle_id", ""),
        "current_voice_profile_id": current_session.get("voice_profile_id") or state.get("current_voice_profile_id", ""),
    }
    return update_control_panel_state(update_payload)


def start_new_conversation(mode: Optional[str] = None) -> Dict[str, Any]:
    state = get_control_panel_state()
    effective_mode = normalize_session_mode(mode or state.get("current_mode"))
    current_avatar_preset_id = get_current_avatar_preset_id()
    current_character_profile_id = get_current_character_profile_id()
    current_task_profile_id = get_current_task_profile_id()
    current_bundle_id = get_current_bundle_id()
    current_voice_profile_id = get_current_voice_profile_id()
    thread_id = ensure_runtime_thread_id(None)
    metadata = {
        "mode": effective_mode,
        "display_title": "新对话",
        "is_current": True,
        "avatar_preset_id": current_avatar_preset_id,
        "character_profile_id": current_character_profile_id,
        "task_profile_id": current_task_profile_id,
        "bundle_id": current_bundle_id,
        "voice_profile_id": current_voice_profile_id,
        "session_model_overrides": {},
    }
    RUNTIME.mark_current_session(
        thread_id,
        mode=effective_mode,
        avatar_preset_id=current_avatar_preset_id,
        display_title="新对话",
        character_profile_id=current_character_profile_id,
        task_profile_id=current_task_profile_id,
        bundle_id=current_bundle_id,
        voice_profile_id=current_voice_profile_id,
        session_model_overrides={},
    )
    RUNTIME.update_session_metadata(thread_id, metadata)
    return {
        "thread_id": thread_id,
        "mode": effective_mode,
        "avatar_preset_id": current_avatar_preset_id,
        "character_profile_id": current_character_profile_id,
        "task_profile_id": current_task_profile_id,
        "bundle_id": current_bundle_id,
        "voice_profile_id": current_voice_profile_id,
    }


def apply_avatar_preset_state(preset_id: str) -> Tuple[Optional[Dict[str, Any]], Optional[str]]:
    preset = find_avatar_preset(preset_id)
    if preset is None:
        return None, "未知人物预设。"

    current_state = get_control_panel_state()
    updated_state = update_control_panel_state({"current_avatar_preset_id": preset["id"], "current_bundle_id": ""})
    active_thread_id = str(updated_state.get("current_thread_id", "") or "").strip()
    if active_thread_id:
        RUNTIME.update_session_metadata(
            active_thread_id,
            {
                "avatar_preset_id": preset["id"],
                "mode": normalize_session_mode(updated_state.get("current_mode")),
                "is_current": True,
                "character_profile_id": updated_state.get("current_character_profile_id", ""),
                "task_profile_id": updated_state.get("current_task_profile_id", ""),
                "bundle_id": updated_state.get("current_bundle_id", ""),
                "voice_profile_id": updated_state.get("current_voice_profile_id", ""),
            },
        )

    return serialize_avatar_preset(preset), None


def _persist_active_profile_state(updated_state: Dict[str, Any], *, clear_session_model_overrides: bool = False) -> None:
    active_thread_id = str(updated_state.get("current_thread_id", "") or "").strip()
    if not active_thread_id:
        return

    metadata: Dict[str, Any] = {
        "mode": normalize_session_mode(updated_state.get("current_mode")),
        "avatar_preset_id": updated_state.get("current_avatar_preset_id", ""),
        "character_profile_id": updated_state.get("current_character_profile_id", ""),
        "task_profile_id": updated_state.get("current_task_profile_id", ""),
        "bundle_id": updated_state.get("current_bundle_id", ""),
        "voice_profile_id": updated_state.get("current_voice_profile_id", ""),
        "is_current": True,
    }
    if clear_session_model_overrides:
        metadata["session_model_overrides"] = {}
    RUNTIME.update_session_metadata(active_thread_id, metadata)


def apply_character_profile_state(profile_id: str) -> Tuple[Optional[Dict[str, Any]], Optional[str]]:
    profile = find_character_profile(profile_id)
    if profile is None:
        return None, "未知人物。"

    updates = {
        "current_character_profile_id": profile["id"],
        "current_voice_profile_id": profile.get("voice_profile_id", ""),
        "current_avatar_preset_id": profile.get("avatar_preset_id", ""),
        "current_role_skill_id": sanitize_role_skill_id(profile.get("role_skill_id"), ""),
        "current_bundle_id": "",
    }
    updated_state = update_control_panel_state(updates)
    _persist_active_profile_state(updated_state)
    return serialize_character_profile(profile), None


def bind_role_skill_to_character(profile_id: str, role_skill_id: str) -> Tuple[Optional[Dict[str, Any]], Optional[str]]:
    normalized_profile_id = sanitize_identifier(profile_id, "")
    normalized_role_skill_id = sanitize_role_skill_id(role_skill_id, "")
    if not normalized_profile_id:
        return None, "人物 id 不能为空。"
    if not normalized_role_skill_id or find_installed_role_skill(normalized_role_skill_id) is None:
        return None, "未知角色 Skill。"

    target_profile = None
    for profile in CHARACTER_PROFILE_STATE.get("profiles", []):
        if str(profile.get("id", "") or "").strip() == normalized_profile_id:
            target_profile = profile
            break
    if target_profile is None:
        return None, "人物不存在。"

    target_profile["role_skill_id"] = normalized_role_skill_id
    save_character_profiles_state(CHARACTER_PROFILE_STATE)
    return serialize_character_profile(target_profile), None


def apply_role_skill_state(
    skill_id: str,
    *,
    bind_to_character_id: Optional[str] = None,
    set_as_current_character: bool = False,
) -> Tuple[Optional[Dict[str, Any]], Optional[str]]:
    normalized_skill_id = sanitize_role_skill_id(skill_id, "")
    skill = find_installed_role_skill(normalized_skill_id)
    if skill is None or skill.get("validation_status") != "valid":
        return None, "未知或不可用的角色 Skill。"

    character_profile = None
    bind_profile_id = sanitize_identifier(bind_to_character_id, "") if bind_to_character_id else ""
    if bind_profile_id:
        character_profile, error = bind_role_skill_to_character(bind_profile_id, normalized_skill_id)
        if error:
            return None, error

    updates = {
        "current_role_skill_id": normalized_skill_id,
        "current_bundle_id": "",
    }
    if set_as_current_character and character_profile is not None:
        updates.update(
            {
                "current_character_profile_id": character_profile.get("id", ""),
                "current_voice_profile_id": character_profile.get("voice_profile_id", ""),
                "current_avatar_preset_id": character_profile.get("avatar_preset_id", ""),
            }
        )
    updated_state = update_control_panel_state(updates)
    _persist_active_profile_state(updated_state)
    return serialize_role_skill(skill), None


def apply_task_profile_state(profile_id: str) -> Tuple[Optional[Dict[str, Any]], Optional[str]]:
    profile = find_task_profile(profile_id)
    if profile is None:
        return None, "未知任务。"

    updated_state = update_control_panel_state({"current_task_profile_id": profile["id"], "current_bundle_id": ""})
    _persist_active_profile_state(updated_state)
    return serialize_task_profile(profile), None


def apply_bundle_profile_state(bundle_id: str) -> Tuple[Optional[Dict[str, Any]], Optional[str]]:
    bundle = find_bundle_profile(bundle_id)
    if bundle is None:
        return None, "未知配套包。"

    character_profile = find_character_profile(bundle.get("character_profile_id"))
    if character_profile is None:
        return None, "配套包绑定的人物不存在。"
    task_profile = find_task_profile(bundle.get("task_profile_id"))
    if task_profile is None:
        return None, "配套包绑定的任务不存在。"

    updates = {
        "current_bundle_id": bundle["id"],
        "current_character_profile_id": character_profile["id"],
        "current_task_profile_id": task_profile["id"],
        "current_voice_profile_id": character_profile.get("voice_profile_id", ""),
        "current_avatar_preset_id": character_profile.get("avatar_preset_id", ""),
        "current_role_skill_id": sanitize_role_skill_id(character_profile.get("role_skill_id"), ""),
    }
    updated_state = update_control_panel_state(updates)
    _persist_active_profile_state(updated_state, clear_session_model_overrides=True)
    return serialize_bundle_profile(bundle), None


def set_current_session_model_override(scope: str, model_id: Optional[str]) -> Tuple[Optional[Dict[str, str]], Optional[str]]:
    normalized_scope = str(scope or "").strip().lower()
    if normalized_scope == "companion":
        normalized_scope = "chat"
    if normalized_scope not in {"chat", "agent", "coding"}:
        return None, "scope 必须是 chat / agent / coding。"

    current_state = get_control_panel_state()
    active_thread_id = str(current_state.get("current_thread_id", "") or "").strip()
    if not active_thread_id:
        return None, "当前没有活动会话。"

    overrides = get_session_model_overrides(active_thread_id)
    normalized_model_id = sanitize_identifier(model_id, "") if model_id else ""
    if normalized_model_id:
        overrides[normalized_scope] = normalized_model_id
    else:
        overrides.pop(normalized_scope, None)

    RUNTIME.update_session_metadata(
        active_thread_id,
        {
            "session_model_overrides": overrides,
            "task_profile_id": current_state.get("current_task_profile_id", ""),
            "bundle_id": current_state.get("current_bundle_id", ""),
            "character_profile_id": current_state.get("current_character_profile_id", ""),
            "voice_profile_id": current_state.get("current_voice_profile_id", ""),
            "avatar_preset_id": current_state.get("current_avatar_preset_id", ""),
            "mode": normalize_session_mode(current_state.get("current_mode")),
            "is_current": True,
        },
    )
    return overrides, None


class BackendState:
    """进程级可变状态：多 profile 对话历史、Whisper 实例、HTTP Session、STT 诊断缓存等。"""
    def __init__(self) -> None:
        self.conversation_histories: Dict[str, List[Dict[str, str]]] = {}
        self.whisper_model = None
        self.loaded_whisper_model_name = ""
        self.whisper_preload_task = None
        self.wakeword_whisper_model = None
        self.loaded_wakeword_whisper_model_name = ""
        self.wakeword_whisper_preload_task = None
        self.whisper_init_lock = threading.Lock()
        self.wakeword_whisper_init_lock = threading.Lock()
        self.http_session = None
        self.stt_provider = None
        self.stt_fallback_provider = None
        self.stt_provider_cache: Dict[str, Any] = {}
        self.last_stt_diagnostics: Dict[str, Any] = {}


backend = BackendState()


class STTResult:
    """单次 STT 调用的统一结果容器（主链路 / fallback、重试建议、排障字段）。"""
    def __init__(
        self,
        text: Optional[str] = None,
        error: Optional[str] = None,
        provider: str = "local",
        fallback_provider: str = "none",
        fallback_used: bool = False,
        retry_recommended: bool = False,
        error_code: Optional[str] = None,
        diagnostics: Optional[Dict[str, Any]] = None,
    ) -> None:
        self.text = text
        self.error = error
        self.provider = provider
        self.fallback_provider = fallback_provider
        self.fallback_used = fallback_used
        self.retry_recommended = retry_recommended
        self.error_code = error_code
        self.diagnostics = diagnostics or {}


class STTProvider:
    """STT 策略抽象：本地 Whisper 与 DashScope 等均实现 transcribe。"""
    name = "base"

    async def transcribe(
        self,
        audio_data: bytes,
        prompt_override: Optional[str] = None,
        purpose: Optional[str] = None,
    ) -> STTResult:
        raise NotImplementedError


# --- 聊天与 HTTP 辅助 ----------------------------------------------------------------
def sanitize_model_response(text: str) -> str:
    """去掉模型输出的 think 块与多余空白，供入库与返回客户端。"""
    if not text:
        return ""

    sanitized = text.replace("\r\n", "\n").replace("\r", "\n")
    sanitized = THINK_BLOCK_REGEX.sub("", sanitized)
    sanitized = THINK_TAG_REGEX.sub("", sanitized)
    sanitized = MULTI_BLANK_LINE_REGEX.sub("\n\n", sanitized)
    return sanitized.strip()


def build_conversation_history_key(profile_id: str, thread_id: Optional[str] = None) -> str:
    normalized_profile = sanitize_identifier(profile_id, "default")
    normalized_thread = ensure_runtime_thread_id(thread_id)
    return f"{normalized_profile}:{normalized_thread}"


def ensure_runtime_thread_id(thread_id: Optional[str] = None) -> str:
    normalized = str(thread_id or "").strip()
    return normalized or uuid.uuid4().hex


def get_conversation_history(profile_id: str, thread_id: Optional[str] = None) -> List[Dict[str, str]]:
    """按 profile + thread 分桶的多轮历史；首次访问时自动创建空列表。"""
    history_key = build_conversation_history_key(profile_id, thread_id)
    return backend.conversation_histories.setdefault(history_key, [])


def ensure_conversation_history_seeded(profile_id: str, thread_id: Optional[str] = None, message_limit: int = 0) -> None:
    normalized_limit = max(0, int(message_limit or 0))
    if normalized_limit <= 0:
        return

    history_key = build_conversation_history_key(profile_id, thread_id)
    existing_history = backend.conversation_histories.get(history_key)
    if existing_history:
        return

    resolved_thread_id = ensure_runtime_thread_id(thread_id)
    stored_messages = RUNTIME.list_conversation_messages(resolved_thread_id, limit=normalized_limit)
    restored_history: List[Dict[str, str]] = []
    for item in stored_messages:
        role = str(item.get("role", "") or "").strip().lower()
        content = str(item.get("content", "") or "").strip()
        if role not in {"user", "assistant"} or not content:
            continue
        restored_history.append({"role": role, "content": content})

    backend.conversation_histories[history_key] = restored_history


def append_conversation_history_turn(
    profile_id: str,
    thread_id: str,
    user_message: str,
    assistant_message: str,
) -> None:
    history = get_conversation_history(profile_id, thread_id)
    normalized_user_message = str(user_message or "").strip()
    normalized_assistant_message = str(assistant_message or "").strip()
    if normalized_user_message:
        history.append({"role": "user", "content": normalized_user_message})
    if normalized_assistant_message:
        history.append({"role": "assistant", "content": normalized_assistant_message})
    trim_history(profile_id, thread_id)


def persist_conversation_turn(
    profile_id: str,
    thread_id: str,
    user_message: str,
    assistant_message: str,
    user_id: Optional[str] = None,
    model_id: Optional[str] = None,
    source: str = "chat",
    metadata: Optional[Dict[str, Any]] = None,
) -> None:
    append_conversation_history_turn(profile_id, thread_id, user_message, assistant_message)
    panel_state = get_control_panel_state()
    existing_session = _resolve_session_summary(thread_id)
    session_metadata = {
        "mode": normalize_session_mode(panel_state.get("current_mode")),
        "avatar_preset_id": str(panel_state.get("current_avatar_preset_id", "") or "").strip(),
        "character_profile_id": str(
            panel_state.get("current_character_profile_id", existing_session.get("character_profile_id", "")) or ""
        ).strip(),
        "task_profile_id": str(panel_state.get("current_task_profile_id", existing_session.get("task_profile_id", "")) or "").strip(),
        "bundle_id": str(panel_state.get("current_bundle_id", existing_session.get("bundle_id", "")) or "").strip(),
        "voice_profile_id": str(panel_state.get("current_voice_profile_id", existing_session.get("voice_profile_id", "")) or "").strip(),
        "session_model_overrides": get_session_model_overrides(thread_id),
        "is_current": str(panel_state.get("current_thread_id", "") or "").strip() == str(thread_id or "").strip(),
    }
    if metadata:
        session_metadata.update(metadata)

    RUNTIME.record_chat_turn(
        thread_id=thread_id,
        user_message=user_message,
        assistant_message=assistant_message,
        user_id=user_id,
        model_id=model_id,
        source=source,
        metadata=session_metadata,
    )


def trim_history(profile_id: str, thread_id: Optional[str] = None) -> None:
    """根据 max_history_turns 保留最近若干轮（user+assistant 各算一条，故 *2）。"""
    max_messages = max(0, int(CONFIG["max_history_turns"])) * 2
    history_key = build_conversation_history_key(profile_id, thread_id)
    history = get_conversation_history(profile_id, thread_id)
    if max_messages <= 0:
        backend.conversation_histories[history_key] = []
        return

    if len(history) > max_messages:
        backend.conversation_histories[history_key] = history[-max_messages:]


async def get_http_session():
    """懒创建 aiohttp ClientSession，超时与全局 request_timeout_seconds 对齐。"""
    import aiohttp  # 导入模块 aiohttp

    if backend.http_session is None or backend.http_session.closed:
        backend.http_session = aiohttp.ClientSession(
            timeout=aiohttp.ClientTimeout(total=max(10, int(CONFIG["request_timeout_seconds"])))
        )

    return backend.http_session


async def close_http_session() -> None:
    """FastAPI shutdown 钩子：优雅关闭全局 HTTP Session。"""
    if backend.http_session is not None and not backend.http_session.closed:
        await backend.http_session.close()
    backend.http_session = None


def json_success(payload: Optional[Dict[str, Any]] = None, status: int = 200) -> Response:
    """统一成功 JSON：``{\"success\": true, ...payload}``。"""
    body = {"success": True}
    if payload:
        body.update(payload)
    return JSONResponse(content=body, status_code=status)


def json_error(message: str, status: int = 400, code: Optional[str] = None) -> Response:
    """统一错误 JSON；可选 business ``code``（如 STT 错误码）。"""
    body = {"success": False, "error": message}
    if code:
        body["code"] = code
    return JSONResponse(content=body, status_code=status)


def hash_auth_token(value: str) -> str:
    normalized = str(value or "").strip()
    return hashlib.sha256(normalized.encode("utf-8")).hexdigest()


def get_request_token(request: RequestAdapter, payload: Optional[Dict[str, Any]], header_name: str, *field_names: str) -> str:
    header_value = str(request.headers.get(header_name, "") or "").strip()
    if header_value:
        return header_value

    if isinstance(payload, dict):
        for field_name in field_names:
            token = str(payload.get(field_name, "") or "").strip()
            if token:
                return token

    return ""


def is_executor_enabled() -> bool:
    return bool(CONFIG.get("executor_enabled", False))


def resolve_executor_device_id(requested_device_id: Optional[str] = None) -> str:
    normalized_requested = str(requested_device_id or "").strip()
    if normalized_requested:
        return normalized_requested
    return str(CONFIG.get("executor_default_device_id", "") or "").strip()


def verify_executor_client_token(request: RequestAdapter, payload: Optional[Dict[str, Any]] = None) -> Optional[Response]:
    expected_token = str(CONFIG.get("executor_client_token", "") or "").strip()
    if not expected_token:
        return None

    provided_token = get_request_token(
        request,
        payload,
        "X-Executor-Client-Token",
        "clientToken",
        "client_token",
    )
    if provided_token and hmac.compare_digest(hash_auth_token(provided_token), hash_auth_token(expected_token)):
        return None

    return json_error("Executor client token is required.", status=403, code="executor_client_auth_failed")


def verify_executor_registration_token(request: RequestAdapter, payload: Optional[Dict[str, Any]] = None) -> Optional[Response]:
    expected_token = str(CONFIG.get("executor_registration_token", "") or "").strip()
    if not expected_token:
        return None

    provided_token = get_request_token(
        request,
        payload,
        "X-Executor-Registration-Token",
        "registrationToken",
        "registration_token",
    )
    if provided_token and hmac.compare_digest(hash_auth_token(provided_token), hash_auth_token(expected_token)):
        return None

    return json_error("Executor registration token is invalid.", status=403, code="executor_registration_failed")


def authenticate_executor_device(request: RequestAdapter, payload: Optional[Dict[str, Any]]) -> Tuple[Optional[Dict[str, Any]], Optional[Response]]:
    device_id = str(
        (payload or {}).get("deviceId", (payload or {}).get("device_id", request.query.get("device_id", ""))) or ""
    ).strip()
    if not device_id:
        return None, json_error("deviceId is required", status=400)

    device = RUNTIME.get_executor_device(device_id, include_token_hash=True)
    if not device:
        return None, json_error("Executor device is not registered.", status=404, code="executor_device_not_found")

    provided_token = get_request_token(
        request,
        payload,
        "X-Executor-Device-Token",
        "deviceToken",
        "device_token",
    )
    if not provided_token:
        return None, json_error("deviceToken is required", status=403, code="executor_auth_failed")

    expected_hash = str(device.get("token_hash", "") or "").strip()
    if not expected_hash or not hmac.compare_digest(hash_auth_token(provided_token), expected_hash):
        return None, json_error("Executor device token is invalid.", status=403, code="executor_auth_failed")

    device.pop("token_hash", None)
    return device, None


def parse_tts_request_options(payload: Optional[Dict[str, Any]]) -> Tuple[Optional[str], bool, str, Dict[str, Any]]:
    data = payload if isinstance(payload, dict) else {}
    voice = str(data.get("voice", "") or "").strip() or None
    include_tts_raw = data.get("includeTts", data.get("include_tts"))
    include_tts = True if include_tts_raw is None else parse_bool(include_tts_raw, True)
    response_mode = str(data.get("responseMode", data.get("response_mode", "json")) or "json").strip().lower() or "json"
    options: Dict[str, Any] = {}

    speed = parse_float(data.get("speed"), None)
    if speed is not None:
        options["speed"] = speed

    emotion = str(data.get("emotion", "") or "").strip()
    if emotion:
        options["emotion"] = emotion

    audio_format = str(data.get("audioFormat", data.get("audio_format", "")) or "").strip().lower()
    if audio_format:
        options["audio_format"] = audio_format

    reference_profile = str(
        data.get(
            "referenceProfile",
            data.get("reference_profile", data.get("referenceProfileId", data.get("reference_profile_id", ""))),
        )
        or ""
    ).strip()
    if reference_profile:
        options["reference_profile"] = reference_profile

    return voice, include_tts, response_mode, options


def resolve_effective_tts_voice(requested_voice: Optional[str], thread_id: Optional[str] = None) -> str:
    normalized_voice = str(requested_voice or "").strip()
    if normalized_voice:
        return normalized_voice
    resolved_voice = get_current_voice_profile_id(thread_id)
    if resolved_voice:
        return resolved_voice
    return str(getattr(RUNTIME.tts_service, "default_voice", CONFIG.get("tts_voice", "")) or "").strip()


def build_spoken_text_for_tts(text: str, thread_id: Optional[str] = None) -> str:
    normalized_text = sanitize_model_response(text or "").strip()
    if not normalized_text:
        return "……"

    code_heavy = (
        "```" in normalized_text
        or "[WRITEFILE:" in normalized_text.upper()
        or len(normalized_text) > 420
        or bool(re.search(r"(?m)^\s*(def|class|import|from|using|public|private|const|let|var|function)\b", normalized_text))
    )
    if code_heavy:
        role_skill_id = get_current_role_skill_id(thread_id)
        prefix = "好啦，" if role_skill_id else ""
        return (
            f"{prefix}这部分我已经整理好了。完整代码、命令和关键步骤我放在屏幕上，"
            "语音这边就不逐字念代码啦，你可以直接照着屏幕看。"
        )

    if len(normalized_text) <= 220:
        return normalized_text

    sentence_match = re.match(r"^(.{40,220}?[。！？!?])", normalized_text, re.DOTALL)
    if sentence_match:
        return sentence_match.group(1).strip() + "后面的细节我放在屏幕上。"
    return normalized_text[:180].rstrip() + "……后面的细节我放在屏幕上。"


def attach_spoken_text(response_payload: Dict[str, Any], thread_id: Optional[str]) -> str:
    visible_response = str(response_payload.get("response", "") or "……")
    spoken_text = str(response_payload.get("spoken_text", "") or "").strip()
    if not spoken_text:
        spoken_text = build_spoken_text_for_tts(visible_response, thread_id=thread_id)
    response_payload["spoken_text"] = spoken_text
    return spoken_text


async def synthesize_optional_tts(
    text: str,
    voice: Optional[str],
    thread_id: Optional[str],
    user_id: Optional[str],
    options: Optional[Dict[str, Any]] = None,
) -> Tuple[Optional[Dict[str, Any]], Optional[str]]:
    effective_voice = resolve_effective_tts_voice(voice, thread_id)
    try:
        result = await RUNTIME.tts_service.synthesize(
            text,
            voice=effective_voice,
            thread_id=thread_id,
            user_id=user_id,
            options=options,
        )
        result = normalize_tts_audio_result(result)
        return result.to_payload(), None
    except TTSServiceUnavailableError as exception:
        logging.warning("[TTS] Optional synthesis skipped: %s", exception)
        return None, str(exception)
    except Exception as exception:
        logging.exception("[TTS] Optional synthesis failed")
        return None, str(exception)


def encode_stream_event(payload: Dict[str, Any]) -> bytes:
    return (json.dumps(payload, ensure_ascii=False) + "\n").encode("utf-8")


async def generate_tts_stream_events(
    text: str,
    voice: Optional[str],
    thread_id: Optional[str],
    user_id: Optional[str],
    options: Optional[Dict[str, Any]] = None,
) -> AsyncIterator[bytes]:
    normalized_text = str(text or "").strip()
    resolved_thread_id = ensure_runtime_thread_id(thread_id)
    stream_segments = split_text_for_streaming(normalized_text)
    resolved_voice = resolve_effective_tts_voice(voice, resolved_thread_id)
    resolved_options = dict(options or {})

    yield encode_stream_event(
        {
            "type": "metadata",
            "text": normalized_text,
            "thread_id": resolved_thread_id,
            "voice": resolved_voice,
            "chunk_total": len(stream_segments),
        }
    )

    if not normalized_text:
        yield encode_stream_event({"type": "error", "stage": "validation", "error": "text is required"})
        yield encode_stream_event({"type": "done", "thread_id": resolved_thread_id, "chunk_total": 0})
        return

    if not stream_segments:
        yield encode_stream_event({"type": "error", "stage": "segmentation", "error": "No streamable text segments were produced."})
        yield encode_stream_event({"type": "done", "thread_id": resolved_thread_id, "chunk_total": 0})
        return

    for index, segment in enumerate(stream_segments):
        try:
            result = await RUNTIME.tts_service.synthesize(
                segment,
                voice=resolved_voice,
                thread_id=resolved_thread_id,
                user_id=user_id,
                options=resolved_options,
            )
        except TTSServiceUnavailableError as exception:
            logging.warning("[TTS] Stream synthesis skipped: %s", exception)
            yield encode_stream_event(
                {
                    "type": "error",
                    "stage": "tts",
                    "chunk_index": index,
                    "error": str(exception),
                }
            )
            break
        except Exception as exception:
            logging.exception("[TTS] Stream synthesis failed")
            yield encode_stream_event(
                {
                    "type": "error",
                    "stage": "tts",
                    "chunk_index": index,
                    "error": str(exception),
                }
            )
            break

        is_final_chunk = index == len(stream_segments) - 1
        if not is_final_chunk and segment.rstrip().endswith(TTS_STREAM_SENTENCE_PAUSE_SUFFIXES):
            result = append_wav_silence_to_result(result, TTS_STREAM_SENTENCE_PAUSE_SECONDS)
        result = normalize_tts_audio_result(result)

        yield encode_stream_event(
            {
                "type": "tts_chunk",
                "chunk_index": index,
                "chunk_total": len(stream_segments),
                "is_final": is_final_chunk,
                "text": segment,
                "tts": result.to_payload(),
            }
        )

    yield encode_stream_event(
        {
            "type": "done",
            "thread_id": resolved_thread_id,
            "voice": resolved_voice,
            "chunk_total": len(stream_segments),
        }
    )


def build_executor_queue_result(task: Optional[Dict[str, Any]], action_type: str, value: str) -> Tuple[bool, str]:
    if not task:
        return False, f"Failed to queue {action_type}: {value}"

    request_id = str(task.get("request_id", "") or "").strip()
    device_id = str(task.get("device_id", "") or "").strip()
    message = f"Queued {action_type} for device {device_id or 'unknown'}."
    if value:
        message += f" value={value}"
    if request_id:
        message += f" requestId={request_id}"
    return True, message


def remote_agent_dispatcher(action_type: str, value: str, payload: Optional[Dict[str, Any]] = None) -> Dict[str, Any]:
    if not is_executor_enabled():
        return {
            "success": False,
            "output": "Executor bridge is disabled, so remote desktop actions are unavailable.",
            "queued": False,
        }

    resolved_device_id = resolve_executor_device_id()
    if not resolved_device_id:
        return {
            "success": False,
            "output": "executor_default_device_id is not configured.",
            "queued": False,
        }

    task = RUNTIME.enqueue_executor_task(
        device_id=resolved_device_id,
        action_type=action_type,
        value=value,
        payload=payload,
        requested_by="agent",
    )
    success, output = build_executor_queue_result(task, action_type, value)
    response = {
        "success": success,
        "output": output,
        "queued": bool(task),
        "device_id": resolved_device_id,
        "action_type": action_type,
    }
    if task:
        response["request_id"] = task.get("request_id", "")
    return response


AGENT_RUNTIME.set_remote_dispatcher(remote_agent_dispatcher if is_executor_enabled() else None)


def parse_non_negative_query_int(value: Optional[str], default: int) -> int:
    normalized = str(value or "").strip()
    if not normalized:
        return default

    parsed = int(normalized)
    return max(0, parsed)


def infer_chat_error_code(message: Optional[str]) -> Optional[str]:
    normalized = str(message or "").strip().lower()
    if not normalized:
        return None

    if "timeout" in normalized or "timed out" in normalized or "超时" in normalized:
        return "chat_timeout"

    if normalized.startswith("api error 408"):
        return "chat_timeout"

    return None


def is_retryable_stt_code(error_code: Optional[str]) -> bool:
    return str(error_code or "").strip() in {STT_NO_SPEECH_CODE, STT_RETRYABLE_AUDIO_CODE}


def is_retryable_audio_message(message: Optional[str]) -> bool:
    normalized = str(message or "").strip().lower()
    if not normalized:
        return False

    return (
        "audio signal is silent" in normalized
        or "audio data is empty" in normalized
        or "the audio is empty" in normalized
        or "audio is empty" in normalized
        or "internalerror.algo.invalidparameter" in normalized
        or "no speech recognized" in normalized
        or normalized.startswith("未识别清楚")
    )


def stt_error_code(result) -> Optional[str]:
    error_code = str(getattr(result, "error_code", "") or "").strip()
    if error_code:
        return error_code

    message = str(getattr(result, "error", "") or "")
    if "No speech recognized" in message:
        return STT_NO_SPEECH_CODE
    if getattr(result, "retry_recommended", False) or is_retryable_audio_message(message):
        return STT_RETRYABLE_AUDIO_CODE
    return None


def stt_error_status(result) -> int:
    message = str(result.error or "")
    if is_retryable_stt_code(stt_error_code(result)) or is_retryable_audio_message(message):
        return 400
    return 500


def normalize_query_text(text: str) -> str:
    return WHITESPACE_REGEX.sub("", str(text or "").strip().lower())


def is_context_dependent_follow_up(user_message: str) -> bool:
    normalized = normalize_query_text(user_message)
    if not normalized:
        return False

    if FOLLOW_UP_CONTEXT_REGEX.search(normalized):
        return True

    short_follow_up_tokens = {
        "继续",
        "接着",
        "再来",
        "再说",
        "换一个",
        "改一下",
        "改成",
        "这个",
        "那个",
        "它",
    }
    return normalized in short_follow_up_tokens


def is_fact_or_task_request(user_message: str) -> bool:
    normalized = normalize_query_text(user_message)
    if not normalized:
        return False

    if is_context_dependent_follow_up(normalized):
        return False

    return bool(FACT_QUERY_REGEX.search(normalized) or CODE_TASK_REGEX.search(normalized) or TECH_CONTEXT_REGEX.search(normalized))


def is_fact_request(user_message: str) -> bool:
    normalized = normalize_query_text(user_message)
    if not normalized or is_context_dependent_follow_up(normalized):
        return False
    return bool(FACT_QUERY_REGEX.search(normalized))


def is_code_request(user_message: str) -> bool:
    normalized = normalize_query_text(user_message)
    if not normalized or is_context_dependent_follow_up(normalized):
        return False
    return bool(CODE_TASK_REGEX.search(normalized) or TECH_CONTEXT_REGEX.search(normalized))


def resolve_chat_history_turns(user_message: str) -> int:
    configured_turns = max(0, int(CONFIG["max_history_turns"]))
    if configured_turns <= 0:
        return 0

    if is_context_dependent_follow_up(user_message):
        return min(configured_turns, 4)

    if is_fact_or_task_request(user_message):
        return min(configured_turns, 2)

    return configured_turns


def build_request_guidance_message(user_message: str) -> Optional[str]:
    if is_fact_request(user_message):
        return (
            "当前问题按独立事实问答处理。"
            "先直接回答用户当前问题，再补充少量关键背景。"
            "不要先寒暄，不要把旧话题带进来。"
        )

    if is_code_request(user_message):
        return (
            "当前问题按独立代码或操作请求处理。"
            "直接给出可执行、可复制的结果或步骤。"
            "不要先寒暄，不要泛泛而谈，不要被旧话题带偏。"
        )

    return None


REMOTE_NON_CODING_HISTORY_CHAR_BUDGET = 2400
REMOTE_NON_CODING_MAX_TOKENS = 560
SLOW_CHAT_PROVIDER_WARNING_MS = 8000


def should_apply_remote_chat_latency_policy(profile: Optional[ChatProfile], requested_mode: Optional[str]) -> bool:
    if profile is None or is_loopback_chat_endpoint(profile.api_url):
        return False

    return normalize_session_mode(requested_mode) != "coding"


def _count_message_characters(messages: List[Dict[str, str]]) -> int:
    total = 0
    for message in messages:
        total += len(str(message.get("content", "") or ""))
    return total


def trim_history_messages_to_char_budget(history: List[Dict[str, str]], char_budget: int) -> List[Dict[str, str]]:
    if not history or char_budget <= 0:
        return history[-2:] if history else []

    end_index = len(history)
    start_index = max(0, end_index - 2)
    selected_history = history[start_index:end_index]
    selected_characters = _count_message_characters(selected_history)

    while start_index > 0:
        candidate_start = max(0, start_index - 2)
        candidate_history = history[candidate_start:start_index]
        candidate_characters = _count_message_characters(candidate_history)
        if selected_characters + candidate_characters > char_budget:
            break

        start_index = candidate_start
        selected_characters += candidate_characters
        selected_history = history[start_index:end_index]

    return selected_history


def resolve_chat_generation_settings(
    user_message: str,
    profile: ChatProfile,
    requested_mode: Optional[str] = None,
) -> Tuple[float, int]:
    temperature = profile.temperature
    max_tokens = profile.max_tokens

    if is_fact_request(user_message):
        temperature, max_tokens = min(temperature, 0.18), min(max_tokens, 320)
    elif is_code_request(user_message):
        temperature, max_tokens = min(temperature, 0.20), min(max_tokens, 560)
    else:
        temperature, max_tokens = min(temperature, 0.30), min(max_tokens, 640)

    if should_apply_remote_chat_latency_policy(profile, requested_mode):
        max_tokens = min(max_tokens, REMOTE_NON_CODING_MAX_TOKENS)

    return temperature, max_tokens


def _build_profile_rule_message(title: str, values: List[str]) -> Optional[str]:
    normalized_values = [str(item or "").strip() for item in values if str(item or "").strip()]
    if not normalized_values:
        return None
    return title + "：\n- " + "\n- ".join(normalized_values)


def build_character_system_messages(thread_id: Optional[str] = None) -> List[str]:
    profile = get_current_character_profile(thread_id)
    if profile is None:
        return []

    messages: List[str] = []
    if str(profile.get("identity_prompt", "") or "").strip():
        messages.append(f"当前人物身份设定：{str(profile.get('identity_prompt', '') or '').strip()}")
    if str(profile.get("relationship_prompt", "") or "").strip():
        messages.append(f"当前人物关系设定：{str(profile.get('relationship_prompt', '') or '').strip()}")

    speech_style_message = _build_profile_rule_message("说话规则", _normalize_text_list(profile.get("speech_style_rules")))
    if speech_style_message:
        messages.append(speech_style_message)

    forbidden_message = _build_profile_rule_message("禁忌表达与边界", _normalize_text_list(profile.get("forbidden_patterns")))
    if forbidden_message:
        messages.append(forbidden_message)

    example_message = _build_profile_rule_message("参考对话风格", _normalize_text_list(profile.get("example_dialogues")))
    if example_message:
        messages.append(example_message)

    role_skill_id = sanitize_role_skill_id(profile.get("role_skill_id"), "") or get_current_role_skill_id(thread_id)
    if role_skill_id:
        messages.extend(build_role_skill_system_messages(role_skill_id, ROLE_SKILL_STATE))

    return messages


def build_task_system_messages(thread_id: Optional[str] = None) -> List[str]:
    profile = get_current_task_profile(thread_id)
    if profile is None:
        return []

    messages: List[str] = []
    if str(profile.get("description", "") or "").strip():
        messages.append(f"当前任务设定：{str(profile.get('description', '') or '').strip()}")
    if str(profile.get("tool_policy", "") or "").strip():
        messages.append(f"当前工具策略：{str(profile.get('tool_policy', '') or '').strip()}")
    return messages


def build_chat_messages(
    user_message: str,
    profile: ChatProfile,
    thread_id: Optional[str] = None,
    extra_system_messages: Optional[List[str]] = None,
    requested_mode: Optional[str] = None,
    include_history_stats: bool = False,
) -> Any:
    configured_history_messages = max(0, int(CONFIG["max_history_turns"])) * 2
    if configured_history_messages > 0:
        ensure_conversation_history_seeded(profile.profile_id, thread_id, configured_history_messages)
    trim_history(profile.profile_id, thread_id)
    history = get_conversation_history(profile.profile_id, thread_id)
    max_messages = resolve_chat_history_turns(user_message) * 2
    selected_history = history[-max_messages:] if max_messages > 0 else []
    latency_policy_applied = should_apply_remote_chat_latency_policy(profile, requested_mode)
    if latency_policy_applied:
        selected_history = trim_history_messages_to_char_budget(
            selected_history,
            REMOTE_NON_CODING_HISTORY_CHAR_BUDGET,
        )

    history_stats = {
        "history_message_count": len(selected_history),
        "history_char_count": _count_message_characters(selected_history),
        "latency_policy_applied": latency_policy_applied,
    }

    messages = [{"role": "system", "content": profile.system_prompt or SYSTEM_PROMPT}]
    for profile_message in build_character_system_messages(thread_id):
        messages.append({"role": "system", "content": profile_message})
    for task_message in build_task_system_messages(thread_id):
        messages.append({"role": "system", "content": task_message})
    request_guidance = build_request_guidance_message(user_message)
    if request_guidance:
        messages.append({"role": "system", "content": request_guidance})
    if extra_system_messages:
        for extra_message in extra_system_messages:
            content = str(extra_message or "").strip()
            if content:
                messages.append({"role": "system", "content": content})

    messages.extend(selected_history)
    messages.append({"role": "user", "content": user_message})
    if include_history_stats:
        return messages, history_stats
    return messages

def require_chat_api_key(profile: ChatProfile) -> Optional[str]:
    api_key = str(profile.api_key or "").strip()
    if is_loopback_chat_endpoint(profile.api_url):
        return None
    if api_key and not is_placeholder_chat_api_key(api_key):
        return None
    if profile.profile_id == "default":
        return (
            "Chat API Key 未配置。"
            "请在 Python/backend_config.json 中填写 chat_profiles[].api_key，"
            "或继续使用旧字段 chat_api_key / DESKTOP_AI_CHAT_API_KEY。"
        )
    return (
        f"Chat 模型 '{profile.name}' 的 API Key 未配置。"
        "请在 Python/backend_config.json 的 chat_profiles 中填写对应的 api_key。"
    )


def resolve_chat_profile(model_id: Optional[str] = None) -> Tuple[Optional[ChatProfile], Optional[str]]:
    if not CHAT_PROFILES:
        return None, "未配置任何聊天模型。"

    selected_profile_id = sanitize_identifier(model_id, "") if model_id else DEFAULT_CHAT_PROFILE_ID
    if not selected_profile_id:
        selected_profile_id = DEFAULT_CHAT_PROFILE_ID

    profile = CHAT_PROFILES.get(selected_profile_id)
    if profile is None:
        return None, f"未知聊天模型: {selected_profile_id}"

    if not profile.enabled:
        return None, f"聊天模型 '{profile.name}' 已禁用。"

    if not profile.api_url:
        return None, f"聊天模型 '{profile.name}' 的 api_url 未配置。"

    if not profile.model:
        return None, f"聊天模型 '{profile.name}' 的 model 未配置。"

    api_key_error = require_chat_api_key(profile)
    if api_key_error:
        return None, api_key_error

    return profile, None


def get_configuration_error(model_id: Optional[str] = None) -> Optional[str]:
    _profile, error = resolve_chat_profile(model_id)
    return error


def is_chat_configured(model_id: Optional[str] = None) -> bool:
    return get_configuration_error(model_id) is None


def serialize_chat_profile(profile: ChatProfile) -> Dict[str, Any]:
    return {
        "id": profile.profile_id,
        "name": profile.name,
        "provider": profile.provider,
        "api_url": profile.api_url,
        "api_key": profile.api_key,
        "model": profile.model,
        "temperature": profile.temperature,
        "max_tokens": profile.max_tokens,
        "enabled": profile.enabled,
        "is_default": profile.profile_id == DEFAULT_CHAT_PROFILE_ID,
        "is_agent_default": profile.profile_id == DEFAULT_AGENT_CHAT_PROFILE_ID,
        "role_scope": (
            "both"
            if profile.profile_id == DEFAULT_CHAT_PROFILE_ID and profile.profile_id == DEFAULT_AGENT_CHAT_PROFILE_ID
            else "agent"
            if profile.profile_id == DEFAULT_AGENT_CHAT_PROFILE_ID
            else "chat"
            if profile.profile_id == DEFAULT_CHAT_PROFILE_ID
            else "custom"
        ),
    }


def get_agent_status(model_id: Optional[str] = None) -> Dict[str, Any]:
    effective_model_id = model_id or resolve_task_model_id("agent")
    return AGENT_RUNTIME.get_status(model_id=effective_model_id)


def resolve_effective_turn_model_id(
    explicit_model_id: Optional[str],
    thread_id: Optional[str],
    turn_context: Optional[Dict[str, Any]],
) -> str:
    normalized_explicit_model_id = sanitize_identifier(explicit_model_id, "") if explicit_model_id else ""
    if normalized_explicit_model_id:
        return normalized_explicit_model_id

    context = turn_context or {}
    route_strategy = str(context.get("route_strategy", "") or "").strip().lower()
    mode = normalize_session_mode(context.get("mode"))
    if route_strategy == "coding_runtime":
        return resolve_task_model_id("agent", thread_id)
    if mode == "coding":
        return resolve_task_model_id("coding", thread_id)
    return resolve_task_model_id("chat", thread_id)


def build_whisper_load_candidates(requested_model: str) -> List[str]:
    normalized_requested = str(requested_model or "").strip().lower() or "medium"
    candidates: List[str] = []

    def add_candidate(model_name: str) -> None:
        normalized = str(model_name or "").strip().lower()
        if normalized and normalized not in candidates:
            candidates.append(normalized)

    add_candidate(normalized_requested)

    if normalized_requested.startswith("large"):
        add_candidate("medium")
        add_candidate("small")
        add_candidate("base")
    elif normalized_requested.startswith("medium"):
        add_candidate("small")
        add_candidate("base")
    elif normalized_requested.startswith("small"):
        add_candidate("base")
        add_candidate("tiny")
    elif normalized_requested.startswith("base"):
        add_candidate("tiny")
    elif normalized_requested not in {"base", "tiny"}:
        add_candidate("small")
        add_candidate("base")

    return candidates


def get_configured_wakeword_whisper_model() -> str:
    configured = str(CONFIG.get("wakeword_whisper_model", "") or "").strip().lower()
    if configured:
        return configured
    return str(CONFIG["whisper_model"] or "medium").strip().lower() or "medium"


def init_whisper() -> Tuple[bool, str]:
    """加载主 Whisper 模型；已加载则短路。失败时按 small/base 等降级尝试。"""
    with backend.whisper_init_lock:
        if backend.whisper_model is not None:
            active_model = backend.loaded_whisper_model_name or str(CONFIG["whisper_model"])
            return True, f"Whisper already loaded ({active_model})"

        try:
            import whisper  # 导入模块 whisper
        except Exception as exception:
            logging.exception("[STT] Whisper import error")
            return False, str(exception)

        requested_model = str(CONFIG["whisper_model"] or "medium").strip() or "medium"
        errors: List[str] = []
        backend.whisper_model = None
        backend.loaded_whisper_model_name = ""

        for candidate_model in build_whisper_load_candidates(requested_model):
            try:
                backend.whisper_model = whisper.load_model(candidate_model)
                backend.loaded_whisper_model_name = candidate_model
                if candidate_model == requested_model:
                    logging.info("[STT] Whisper %s loaded", candidate_model)
                else:
                    logging.warning(
                        "[STT] Whisper %s failed previously, loaded fallback model %s instead",
                        requested_model,
                        candidate_model,
                    )
                return True, f"Whisper loaded ({candidate_model})"
            except Exception as exception:
                errors.append(f"{candidate_model}: {exception}")
                logging.warning("[STT] Whisper %s load failed: %s", candidate_model, exception)

        return False, "; ".join(errors) if errors else "Unknown Whisper load failure"


def init_wakeword_whisper() -> Tuple[bool, str]:
    """唤醒词专用模型：可与主模型不同（通常更小）；与主模型相同时复用同一份实例。"""
    with backend.wakeword_whisper_init_lock:
        requested_model = get_configured_wakeword_whisper_model()
        primary_model = str(CONFIG["whisper_model"] or "medium").strip().lower() or "medium"

        if requested_model == primary_model:
            success, message = init_whisper()
            if success:
                backend.wakeword_whisper_model = backend.whisper_model
                backend.loaded_wakeword_whisper_model_name = backend.loaded_whisper_model_name or primary_model
            return success, message

        if backend.wakeword_whisper_model is not None:
            active_model = backend.loaded_wakeword_whisper_model_name or requested_model
            return True, f"Wake-word Whisper already loaded ({active_model})"

        try:
            import whisper  # 导入模块 whisper
        except Exception as exception:
            logging.exception("[WakeWord] Whisper import error")
            return False, str(exception)

        errors: List[str] = []
        backend.wakeword_whisper_model = None
        backend.loaded_wakeword_whisper_model_name = ""

        for candidate_model in build_whisper_load_candidates(requested_model):
            try:
                backend.wakeword_whisper_model = whisper.load_model(candidate_model)
                backend.loaded_wakeword_whisper_model_name = candidate_model
                if candidate_model == requested_model:
                    logging.info("[WakeWord] Whisper %s loaded", candidate_model)
                else:
                    logging.warning(
                        "[WakeWord] Whisper %s failed previously, loaded fallback model %s instead",
                        requested_model,
                        candidate_model,
                    )
                return True, f"Wake-word Whisper loaded ({candidate_model})"
            except Exception as exception:
                errors.append(f"{candidate_model}: {exception}")
                logging.warning("[WakeWord] Whisper %s load failed: %s", candidate_model, exception)

        return False, "; ".join(errors) if errors else "Unknown wake-word Whisper load failure"


def schedule_wakeword_whisper_preload() -> None:
    if "local" not in {CONFIG["stt_provider"], CONFIG["stt_fallback_provider"]}:
        return

    requested_model = get_configured_wakeword_whisper_model()
    if not requested_model:
        return

    if requested_model == str(CONFIG["whisper_model"] or "").strip().lower() and backend.whisper_model is not None:
        backend.wakeword_whisper_model = backend.whisper_model
        backend.loaded_wakeword_whisper_model_name = backend.loaded_whisper_model_name or requested_model
        return

    existing_task = backend.wakeword_whisper_preload_task
    if existing_task is not None and not existing_task.done():
        return

    async def preload_async() -> None:
        try:
            await asyncio.to_thread(init_wakeword_whisper)
        except Exception:
            logging.exception("[WakeWord] Background Whisper preload failed")

    backend.wakeword_whisper_preload_task = asyncio.create_task(preload_async())


def schedule_whisper_preload() -> None:
    if "local" not in {CONFIG["stt_provider"], CONFIG["stt_fallback_provider"]}:
        return

    if backend.whisper_model is not None:
        return

    existing_task = backend.whisper_preload_task
    if existing_task is not None and not existing_task.done():
        return

    async def preload_async() -> None:
        try:
            await asyncio.to_thread(init_whisper)
        except Exception:
            logging.exception("[STT] Background Whisper preload failed")

    backend.whisper_preload_task = asyncio.create_task(preload_async())


def get_whisper_model_for_purpose(purpose: Optional[str] = None):
    wakeword_mode = str(purpose or "").strip().lower() == "wakeword"
    if wakeword_mode:
        success, message = init_wakeword_whisper()
        if not success:
            return None, "", f"Whisper init failed: {message}"

        if backend.wakeword_whisper_model is not None:
            return (
                backend.wakeword_whisper_model,
                backend.loaded_wakeword_whisper_model_name or get_configured_wakeword_whisper_model(),
                None,
            )

    success, message = init_whisper()
    if not success:
        return None, "", f"Whisper init failed: {message}"

    return backend.whisper_model, backend.loaded_whisper_model_name or str(CONFIG["whisper_model"]), None


def _decode_pcm_to_float32(raw_audio: bytes, sample_width: int, channels: int):
    import numpy as np

    if sample_width == 1:
        samples = (np.frombuffer(raw_audio, dtype=np.uint8).astype(np.float32) - 128.0) / 128.0
    elif sample_width == 2:
        samples = np.frombuffer(raw_audio, dtype=np.int16).astype(np.float32) / 32768.0
    elif sample_width == 4:
        samples = np.frombuffer(raw_audio, dtype=np.int32).astype(np.float32) / 2147483648.0
    else:
        raise ValueError(f"Unsupported sample width: {sample_width}")

    if channels > 1:
        frame_count = len(samples) // channels
        samples = samples[: frame_count * channels]
        if frame_count == 0:
            return np.asarray([], dtype=np.float32)
        samples = samples.reshape(frame_count, channels).mean(axis=1)

    return samples.astype(np.float32, copy=False)


def _read_audio_payload(audio_data: bytes):
    diagnostics: Dict[str, Any] = {
        "input_sample_rate": 16000,
        "output_sample_rate": 16000,
        "channels": 1,
        "sample_width": 2,
        "sample_count": 0,
        "duration_seconds": 0.0,
        "peak": 0.0,
        "rms": 0.0,
        "applied_gain": 1.0,
        "source_format": "raw-pcm",
    }

    try:
        with wave.open(io.BytesIO(audio_data), "rb") as wav_file:
            diagnostics["input_sample_rate"] = wav_file.getframerate() or 16000
            diagnostics["channels"] = max(1, wav_file.getnchannels())
            diagnostics["sample_width"] = max(1, wav_file.getsampwidth())
            diagnostics["source_format"] = "wav"
            frames = wav_file.readframes(wav_file.getnframes())
    except wave.Error:
        frames = audio_data
    except Exception as exception:
        return None, diagnostics, f"Failed to decode audio: {exception}"

    try:
        audio_np = _decode_pcm_to_float32(frames, diagnostics["sample_width"], diagnostics["channels"])
    except Exception as exception:
        return None, diagnostics, str(exception)

    diagnostics["sample_count"] = int(audio_np.size)
    if diagnostics["input_sample_rate"] > 0:
        diagnostics["duration_seconds"] = round(audio_np.size / float(diagnostics["input_sample_rate"]), 3)

    return audio_np, diagnostics, None


def _resample_audio(audio_np, source_rate: int, target_rate: int):
    import numpy as np

    if audio_np.size == 0 or source_rate <= 0 or source_rate == target_rate:
        return audio_np.astype(np.float32, copy=False)

    target_length = max(1, int(round(audio_np.size * target_rate / float(source_rate))))
    source_positions = np.linspace(0.0, 1.0, num=audio_np.size, endpoint=False, dtype=np.float32)
    target_positions = np.linspace(0.0, 1.0, num=target_length, endpoint=False, dtype=np.float32)
    resampled = np.interp(target_positions, source_positions, audio_np).astype(np.float32)
    return resampled


def _prepare_audio_for_whisper(audio_data: bytes, purpose: Optional[str] = None):
    import numpy as np

    audio_np, diagnostics, error = _read_audio_payload(audio_data)
    if error:
        return None, diagnostics, error

    if audio_np is None or audio_np.size == 0:
        return None, diagnostics, "Audio data is empty"

    target_sample_rate = 16000
    audio_np = _resample_audio(audio_np, diagnostics["input_sample_rate"], target_sample_rate)
    diagnostics["output_sample_rate"] = target_sample_rate
    diagnostics["sample_count"] = int(audio_np.size)
    diagnostics["duration_seconds"] = round(audio_np.size / float(target_sample_rate), 3)

    peak = float(np.max(np.abs(audio_np))) if audio_np.size else 0.0
    rms = float(np.sqrt(np.mean(audio_np ** 2))) if audio_np.size else 0.0
    gain = 1.0

    if peak <= 0:
        return None, diagnostics, "Audio signal is silent"

    wakeword_mode = str(purpose or "").strip().lower() == "wakeword"
    target_rms = float(CONFIG["stt_target_rms"])
    max_gain = float(CONFIG["stt_max_gain"])
    if wakeword_mode:
        target_rms = max(target_rms, 0.07)
        max_gain = max(max_gain, 6.5)
    if 0 < rms < target_rms:
        gain = min(max_gain, target_rms / rms)

    if peak * gain > 0.98:
        gain = min(gain, 0.98 / peak)

    if gain > 1.0:
        audio_np = np.clip(audio_np * gain, -1.0, 1.0)

    diagnostics["peak"] = round(float(np.max(np.abs(audio_np))) if audio_np.size else 0.0, 5)
    diagnostics["rms"] = round(float(np.sqrt(np.mean(audio_np ** 2))) if audio_np.size else 0.0, 5)
    diagnostics["applied_gain"] = round(gain, 3)

    return audio_np.astype(np.float32, copy=False), diagnostics, None


def _trim_to_speech_region(
    audio_np,
    sample_rate: int,
    diagnostics: Dict[str, Any],
    purpose: Optional[str] = None,
    conservative: bool = False,
):
    import numpy as np

    if audio_np is None or audio_np.size == 0 or sample_rate <= 0:
        return audio_np

    frame_size = max(256, int(sample_rate * 0.03))
    hop_size = max(128, int(sample_rate * 0.01))
    if audio_np.size <= frame_size:
        return audio_np

    frame_rms: List[float] = []
    frame_starts: List[int] = []
    for start in range(0, max(1, audio_np.size - frame_size + 1), hop_size):
        frame = audio_np[start : start + frame_size]
        frame_rms.append(float(np.sqrt(np.mean(frame ** 2))) if frame.size else 0.0)
        frame_starts.append(start)

    if not frame_rms:
        return audio_np

    rms_array = np.asarray(frame_rms, dtype=np.float32)
    noise_floor = float(np.percentile(rms_array, 25))
    peak_rms = float(np.max(rms_array))
    wakeword_mode = str(purpose or "").strip().lower() == "wakeword"
    speech_threshold = max(noise_floor * 1.8, peak_rms * 0.16, 0.006)
    if wakeword_mode:
        speech_threshold = max(noise_floor * 1.35, peak_rms * 0.11, 0.0035)
    if conservative:
        speech_threshold = max(noise_floor * (1.45 if wakeword_mode else 1.55), peak_rms * (0.08 if wakeword_mode else 0.1), 0.0022 if wakeword_mode else 0.0032)

    active_frames = np.where(rms_array >= speech_threshold)[0]
    if active_frames.size == 0:
        diagnostics["trimmed"] = False
        diagnostics["speech_threshold"] = round(speech_threshold, 5)
        return audio_np

    pad_seconds = 0.24 if conservative and not wakeword_mode else 0.18
    if wakeword_mode and conservative:
        pad_seconds = 0.2
    pad_frames = max(2, int(pad_seconds / max(0.001, hop_size / float(sample_rate))))
    start_frame = max(0, int(active_frames[0]) - pad_frames)
    end_frame = min(len(frame_starts) - 1, int(active_frames[-1]) + pad_frames)

    start_sample = frame_starts[start_frame]
    end_sample = min(audio_np.size, frame_starts[end_frame] + frame_size)
    trimmed = audio_np[start_sample:end_sample].astype(np.float32, copy=False)

    diagnostics["trimmed"] = bool(trimmed.size < audio_np.size)
    diagnostics["speech_threshold"] = round(speech_threshold, 5)
    diagnostics["trim_start_seconds"] = round(start_sample / float(sample_rate), 3)
    diagnostics["trim_end_seconds"] = round(end_sample / float(sample_rate), 3)
    return trimmed if trimmed.size else audio_np


def _trim_audio_for_primary_decode(audio_np, sample_rate: int, diagnostics: Dict[str, Any], purpose: Optional[str] = None):
    import numpy as np

    if audio_np is None or audio_np.size == 0 or sample_rate <= 0:
        diagnostics["primary_trimmed"] = False
        return audio_np

    trim_diagnostics: Dict[str, Any] = {}
    trimmed_audio = _trim_to_speech_region(
        audio_np,
        sample_rate,
        trim_diagnostics,
        purpose=purpose,
        conservative=True,
    )
    if trimmed_audio is None or trimmed_audio.size == 0:
        diagnostics["primary_trimmed"] = False
        return audio_np

    saved_samples = max(0, int(audio_np.size - trimmed_audio.size))
    saved_seconds = saved_samples / float(sample_rate)
    wakeword_mode = str(purpose or "").strip().lower() == "wakeword"
    min_saved_seconds = 0.12 if wakeword_mode else 0.22

    diagnostics["primary_trim_saved_seconds"] = round(saved_seconds, 3)
    if saved_seconds < min_saved_seconds:
        diagnostics["primary_trimmed"] = False
        return audio_np.astype(np.float32, copy=False)

    diagnostics["primary_trimmed"] = True
    diagnostics["primary_speech_threshold"] = round(float(trim_diagnostics.get("speech_threshold", 0.0) or 0.0), 5)
    diagnostics["primary_trim_start_seconds"] = round(float(trim_diagnostics.get("trim_start_seconds", 0.0) or 0.0), 3)
    diagnostics["primary_trim_end_seconds"] = round(float(trim_diagnostics.get("trim_end_seconds", 0.0) or 0.0), 3)
    diagnostics["primary_decode_duration_seconds"] = round(trimmed_audio.size / float(sample_rate), 3)
    return trimmed_audio.astype(np.float32, copy=False)


def _score_powerline_hum_signature(magnitude, freqs, base_frequency: float, max_frequency: float):
    import numpy as np

    max_harmonic = int(max(0.0, max_frequency) // max(1.0, base_frequency))
    if max_harmonic <= 0:
        return 0.0, 0

    score = 0.0
    matched_harmonics = 0
    for harmonic in range(1, max_harmonic + 1):
        center = base_frequency * harmonic
        center_mask = np.abs(freqs - center) <= 1.35
        side_mask = (np.abs(freqs - center) >= 3.2) & (np.abs(freqs - center) <= 8.8)
        if not np.any(center_mask) or not np.any(side_mask):
            continue

        center_energy = float(np.mean(magnitude[center_mask]))
        side_energy = float(np.median(magnitude[side_mask])) + 1e-9
        ratio = min(120.0, center_energy / side_energy)
        if ratio <= 1.2:
            continue

        matched_harmonics += 1
        score += (ratio - 1.2) / (1.0 + ((harmonic - 1) * 0.45))

    return score, matched_harmonics


def _sum_harmonic_band_energy(magnitude, freqs, base_frequency: float, max_frequency: float) -> float:
    import numpy as np

    max_harmonic = int(max(0.0, max_frequency) // max(1.0, base_frequency))
    if max_harmonic <= 0:
        return 0.0

    total_energy = 0.0
    counted = 0
    for harmonic in range(1, max_harmonic + 1):
        center = base_frequency * harmonic
        center_mask = np.abs(freqs - center) <= 1.6
        if not np.any(center_mask):
            continue
        total_energy += float(np.mean(magnitude[center_mask]))
        counted += 1

    if counted <= 0:
        return 0.0
    return total_energy / counted


def _remove_powerline_hum(audio_np, sample_rate: int, diagnostics: Dict[str, Any], purpose: Optional[str] = None):
    import numpy as np

    if audio_np is None or sample_rate <= 0 or audio_np.size < max(1024, int(sample_rate * 0.24)):
        diagnostics["hum_removal_applied"] = False
        return audio_np

    spectrum = np.fft.rfft(audio_np.astype(np.float32, copy=False))
    if spectrum.size < 48:
        diagnostics["hum_removal_applied"] = False
        return audio_np

    magnitude = np.abs(spectrum)
    freqs = np.fft.rfftfreq(audio_np.size, d=1.0 / float(sample_rate))
    max_hum_frequency = min(720.0, (sample_rate * 0.5) - 10.0)
    if max_hum_frequency < 90.0:
        diagnostics["hum_removal_applied"] = False
        return audio_np

    wakeword_mode = str(purpose or "").strip().lower() == "wakeword"
    best_base_frequency = 0.0
    best_score = 0.0
    best_harmonics = 0
    for base_frequency in (50.0, 60.0):
        score, matched_harmonics = _score_powerline_hum_signature(
            magnitude,
            freqs,
            base_frequency,
            max_hum_frequency,
        )
        if score > best_score:
            best_score = score
            best_harmonics = matched_harmonics
            best_base_frequency = base_frequency

    diagnostics["hum_score"] = round(best_score, 3)
    diagnostics["hum_detected_harmonics"] = int(best_harmonics)
    low_band_mask = (freqs >= 35.0) & (freqs <= max_hum_frequency)
    low_band_peak = float(np.max(magnitude[low_band_mask])) if np.any(low_band_mask) else 0.0

    fundamental_mask = np.abs(freqs - best_base_frequency) <= 1.35
    second_harmonic_mask = np.abs(freqs - (best_base_frequency * 2.0)) <= 1.35
    fundamental_energy = float(np.mean(magnitude[fundamental_mask])) if np.any(fundamental_mask) else 0.0
    second_harmonic_energy = (
        float(np.mean(magnitude[second_harmonic_mask])) if np.any(second_harmonic_mask) else 0.0
    )
    diagnostics["hum_fundamental_energy"] = round(fundamental_energy, 4)
    diagnostics["hum_second_harmonic_energy"] = round(second_harmonic_energy, 4)

    minimum_pair_ratio = 0.004 if wakeword_mode else 0.006
    has_foundational_hum_energy = (
        (fundamental_energy + second_harmonic_energy)
        >= max(1e-5, low_band_peak * minimum_pair_ratio)
    )

    if (
        best_harmonics < 2
        or best_score < (1.65 if wakeword_mode else 1.95)
        or not has_foundational_hum_energy
    ):
        diagnostics["hum_removal_applied"] = False
        return audio_np

    filtered_spectrum = spectrum.copy()
    max_harmonic = int(max_hum_frequency // best_base_frequency)
    notch_base_strength = 0.94 if wakeword_mode else 0.9
    notch_width_hz = 1.15 if wakeword_mode else 1.35
    min_attenuation_floor = 0.12 if wakeword_mode else 0.16

    for harmonic in range(1, max_harmonic + 1):
        center = best_base_frequency * harmonic
        distance = np.abs(freqs - center)
        sigma = notch_width_hz + min(1.6, center * 0.0018)
        gaussian = np.exp(-0.5 * (distance / max(0.35, sigma)) ** 2)

        strength = notch_base_strength / (1.0 + ((harmonic - 1) * 0.34))
        attenuation_floor = min(0.45, min_attenuation_floor + (0.035 * harmonic))
        attenuation = np.clip(1.0 - (strength * gaussian), attenuation_floor, 1.0)
        filtered_spectrum *= attenuation

    pre_hum_energy = _sum_harmonic_band_energy(magnitude, freqs, best_base_frequency, max_hum_frequency)
    post_hum_energy = _sum_harmonic_band_energy(
        np.abs(filtered_spectrum),
        freqs,
        best_base_frequency,
        max_hum_frequency,
    )

    cleaned = np.fft.irfft(filtered_spectrum, n=audio_np.size).astype(np.float32)
    blend_ratio = 0.72 if wakeword_mode else 0.64
    blended = ((1.0 - blend_ratio) * audio_np.astype(np.float32, copy=False)) + (blend_ratio * cleaned)

    peak = float(np.max(np.abs(blended))) if blended.size else 0.0
    if peak > 0.98:
        blended = blended * (0.98 / peak)

    diagnostics["hum_removal_applied"] = True
    diagnostics["hum_frequency_hz"] = float(best_base_frequency)
    diagnostics["hum_notch_harmonics"] = int(max_harmonic)
    diagnostics["hum_reduction_db"] = round(
        float(20.0 * np.log10((pre_hum_energy + 1e-8) / (post_hum_energy + 1e-8))),
        2,
    )
    return blended.astype(np.float32, copy=False)


def _spectral_denoise(audio_np, diagnostics: Dict[str, Any]):
    import numpy as np

    if audio_np is None or audio_np.size < 1024:
        diagnostics["denoise_applied"] = False
        return audio_np

    n_fft = 512
    hop = 128
    window = np.hanning(n_fft).astype(np.float32)
    original_length = int(audio_np.size)
    remainder = max(0, (original_length - n_fft) % hop)
    pad_width = 0 if remainder == 0 else hop - remainder
    padded_audio = np.pad(audio_np, (0, pad_width), mode="constant") if pad_width > 0 else audio_np
    frame_count = 1 + max(0, (padded_audio.size - n_fft) // hop)
    if frame_count < 4:
        diagnostics["denoise_applied"] = False
        return audio_np

    frames = np.stack([padded_audio[index * hop : index * hop + n_fft] * window for index in range(frame_count)])
    stft = np.fft.rfft(frames, axis=1)
    magnitude = np.abs(stft)
    phase = np.angle(stft)

    frame_energy = magnitude.mean(axis=1)
    noise_frame_count = max(6, min(frame_count // 5, 24))
    noise_indices = np.argsort(frame_energy)[:noise_frame_count]
    noise_profile = np.median(magnitude[noise_indices], axis=0)

    enhanced_magnitude = np.maximum(magnitude - (noise_profile * 1.15), noise_profile * 0.18)
    spectral_mask = enhanced_magnitude / (magnitude + 1e-6)
    enhanced_stft = enhanced_magnitude * np.exp(1j * phase)

    reconstructed = np.zeros((frame_count - 1) * hop + n_fft, dtype=np.float32)
    window_sum = np.zeros_like(reconstructed)
    for index in range(frame_count):
        start = index * hop
        frame = np.fft.irfft(enhanced_stft[index], n=n_fft).astype(np.float32)
        reconstructed[start : start + n_fft] += frame * window
        window_sum[start : start + n_fft] += window ** 2

    valid = window_sum > 1e-6
    reconstructed[valid] /= window_sum[valid]
    reconstructed = reconstructed[:original_length]

    if reconstructed.size != original_length:
        diagnostics["denoise_applied"] = False
        diagnostics["denoise_error"] = (
            f"reconstructed length mismatch: expected {original_length}, got {int(reconstructed.size)}"
        )
        return audio_np

    blended = (audio_np * 0.22) + (reconstructed * 0.78)
    peak = float(np.max(np.abs(blended))) if blended.size else 0.0
    if peak > 0.98:
        blended = blended * (0.98 / peak)

    diagnostics["denoise_applied"] = True
    diagnostics["noise_frames"] = int(noise_frame_count)
    diagnostics["spectral_mask_mean"] = round(float(np.mean(spectral_mask)), 4)
    diagnostics["denoise_padding_samples"] = int(pad_width)
    return blended.astype(np.float32, copy=False)


def _enhance_audio_for_whisper(audio_np, sample_rate: int, diagnostics: Dict[str, Any], purpose: Optional[str] = None):
    import numpy as np

    if audio_np is None or audio_np.size == 0:
        diagnostics["enhanced"] = False
        return audio_np

    enhanced = audio_np.astype(np.float32, copy=True)
    enhanced = enhanced - float(np.mean(enhanced))
    enhanced = _remove_powerline_hum(enhanced, sample_rate, diagnostics, purpose=purpose)
    if enhanced.size > 1:
        emphasized = np.empty_like(enhanced)
        emphasized[0] = enhanced[0]
        emphasized[1:] = enhanced[1:] - 0.965 * enhanced[:-1]
        enhanced = emphasized

    enhanced = _trim_to_speech_region(enhanced, sample_rate, diagnostics, purpose=purpose)
    enhanced = _spectral_denoise(enhanced, diagnostics)

    peak = float(np.max(np.abs(enhanced))) if enhanced.size else 0.0
    peak_target = 0.98 if str(purpose or "").strip().lower() == "wakeword" else 0.95
    if 0 < peak < peak_target:
        enhanced = enhanced * min(2.4 if peak_target > 0.95 else 1.9, peak_target / peak)

    enhanced = np.clip(enhanced, -1.0, 1.0)
    diagnostics["enhanced"] = True
    diagnostics["enhanced_peak"] = round(float(np.max(np.abs(enhanced))) if enhanced.size else 0.0, 5)
    diagnostics["enhanced_rms"] = round(float(np.sqrt(np.mean(enhanced ** 2))) if enhanced.size else 0.0, 5)
    diagnostics["enhanced_duration_seconds"] = round(enhanced.size / float(sample_rate), 3) if sample_rate > 0 else 0.0
    return enhanced.astype(np.float32, copy=False)


def _should_use_fp16_for_whisper_model(model) -> bool:
    device = getattr(model, "device", None)
    if device is None:
        return False

    device_type = str(getattr(device, "type", device)).strip().lower()
    return bool(device_type) and device_type != "cpu"


def _build_whisper_options(
    model,
    prompt_override: Optional[str] = None,
    purpose: Optional[str] = None,
    fast_decode: bool = False,
) -> Dict[str, Any]:
    wakeword_mode = _is_wakeword_purpose(purpose)
    wake_followup_mode = _is_wake_followup_purpose(purpose)
    options: Dict[str, Any] = {
        "task": "transcribe",
        "temperature": 0.0,
        "fp16": _should_use_fp16_for_whisper_model(model),
        "condition_on_previous_text": False,
        "compression_ratio_threshold": 2.0 if wakeword_mode else 2.6,
        "logprob_threshold": -0.9 if wakeword_mode else -1.2,
        "no_speech_threshold": max(CONFIG["stt_no_speech_threshold"], 0.88) if wakeword_mode else CONFIG["stt_no_speech_threshold"],
        "beam_size": 1 if wakeword_mode or fast_decode else CONFIG["stt_beam_size"],
        "best_of": 1 if wakeword_mode or fast_decode else CONFIG["stt_best_of"],
        "verbose": False,
    }

    configured_language = str(CONFIG.get("stt_language", "") or "").strip().lower()
    if configured_language not in {"", "auto"}:
        if wakeword_mode:
            options["language"] = configured_language
        elif configured_language not in CHINESE_STT_LANGUAGE_HINTS and not wake_followup_mode:
            options["language"] = configured_language

    resolved_prompt = _resolve_stt_initial_prompt(prompt_override, purpose=purpose)
    if resolved_prompt:
        options["initial_prompt"] = resolved_prompt

    return options


def _normalize_stt_purpose(purpose: Optional[str], prompt_override: Optional[str] = None) -> str:
    normalized = str(purpose or "").strip().lower().replace("-", "_")
    if normalized in {"wakefollowup", "wake_follow_up", WAKE_FOLLOWUP_PURPOSE}:
        return WAKE_FOLLOWUP_PURPOSE
    if normalized in {"wakeword", "wake_word"}:
        return "wakeword"
    if normalized:
        return normalized

    prompt_text = str(prompt_override or "").strip()
    if prompt_text and WAKE_FOLLOWUP_PROMPT_HINT_REGEX.search(prompt_text):
        return WAKE_FOLLOWUP_PURPOSE
    return ""


def _is_wakeword_purpose(purpose: Optional[str]) -> bool:
    return _normalize_stt_purpose(purpose) == "wakeword"


def _is_wake_followup_purpose(purpose: Optional[str]) -> bool:
    return _normalize_stt_purpose(purpose) == WAKE_FOLLOWUP_PURPOSE


def _resolve_stt_initial_prompt(prompt_override: Optional[str], purpose: Optional[str] = None) -> str:
    wakeword_mode = _is_wakeword_purpose(purpose)
    wake_followup_mode = _is_wake_followup_purpose(purpose)
    if wakeword_mode:
        prompt_tokens = _collect_dynamic_wakeword_prompt_tokens(prompt_override)
        return " ".join(prompt_tokens[:6]).strip()

    parts: List[str] = []

    configured_prompt = str(CONFIG.get("stt_initial_prompt", "") or "").strip()
    override_prompt = str(prompt_override or "").strip()

    if override_prompt:
        parts.append(override_prompt)
    elif configured_prompt:
        parts.append(configured_prompt)

    if wake_followup_mode:
        parts.append(
            "这是已唤醒后的短句识别。保留中文，也保留英文应用名、缩写、字母和数字，"
            "例如 QQ Music、WeChat、Chrome、Edge、VS Code、Visual Studio、Steam、Trae CN。"
            "不要把这些英文名称改写成中文近音词，不要输出 oh、ah、yeah、でも 这类口头填充词或杂音词。"
        )

    if not wakeword_mode:
        parts.append(DEFAULT_DESKTOP_APP_NAME_STT_PROMPT)
        parts.append(DEFAULT_TECHNICAL_STT_PROMPT)

    merged = " ".join(part for part in parts if part).strip()
    if len(merged) > 480:
        return merged[:480].rstrip()
    return merged


def _count_cjk_characters(text: str) -> int:
    total = 0
    for character in text:
        if "\u4e00" <= character <= "\u9fff":
            total += 1
    return total


def _normalize_text_for_match(text: str) -> str:
    return WHITESPACE_REGEX.sub("", str(text or "")).strip().lower()


def _get_wakeword_lexicon_snapshot() -> Dict[str, Any]:
    try:
        snapshot = RUNTIME.get_wakeword_lexicon_snapshot()
        if isinstance(snapshot, dict):
            return snapshot
    except Exception:
        logging.exception("[WakeWord] Failed to read wakeword lexicon snapshot from runtime")

    return {
        "scope": "global",
        "loaded": False,
        "loaded_at": "",
        "canonical_phrases": list(DEFAULT_WAKEWORD_CANONICAL_PHRASES),
        "guide_phrases": list(DEFAULT_WAKEWORD_GUIDE_PHRASES),
        "observed_phrases": [],
        "blocked_phrases": list(DEFAULT_WAKEWORD_BLOCKED_PHRASES),
        "counts": {
            "canonical": len(DEFAULT_WAKEWORD_CANONICAL_PHRASES),
            "guide": len(DEFAULT_WAKEWORD_GUIDE_PHRASES),
            "observed": 0,
            "blocked": len(DEFAULT_WAKEWORD_BLOCKED_PHRASES),
        },
    }


def _dedupe_wakeword_prompt_tokens(values: List[str]) -> List[str]:
    deduped: List[str] = []
    seen: List[str] = []
    for value in values:
        candidate = str(value or "").strip()
        normalized_candidate = _normalize_text_for_match(candidate)
        if not normalized_candidate or normalized_candidate in seen:
            continue
        seen.append(normalized_candidate)
        deduped.append(candidate)
    return deduped


def _collect_dynamic_wakeword_prompt_tokens(prompt_override: Optional[str]) -> List[str]:
    tokens: List[str] = []
    override_prompt = str(prompt_override or "").strip()
    if override_prompt:
        for token in re.split(r"[\s,，。.!！?？、：:；;]+", override_prompt):
            candidate = token.strip()
            if candidate and len(candidate) <= 8 and _count_cjk_characters(candidate) >= 1:
                tokens.append(candidate)
        deduped_override = _dedupe_wakeword_prompt_tokens(tokens)
        if deduped_override:
            return deduped_override[:2]

    snapshot = _get_wakeword_lexicon_snapshot()
    canonical_candidates = list(snapshot.get("canonical_phrases", []))
    canonical_candidates.extend(DEFAULT_WAKEWORD_CANONICAL_PHRASES)
    canonical_candidates = _dedupe_wakeword_prompt_tokens(canonical_candidates)

    short_canonical_candidates = [
        token for token in canonical_candidates
        if _count_cjk_characters(token) <= 2
    ]
    if short_canonical_candidates:
        return short_canonical_candidates[:2]

    tokens.extend(canonical_candidates)

    deduped = _dedupe_wakeword_prompt_tokens(tokens)
    if deduped:
        return deduped[:2]

    return list(DEFAULT_WAKEWORD_CANONICAL_PHRASES[:2])


def _strip_wakeword_lead_in_tokens(normalized_text: str) -> str:
    resolved = str(normalized_text or "").strip()
    while resolved:
        stripped = False
        for token in WAKEWORD_LEAD_IN_TOKENS:
            normalized_token = _normalize_text_for_match(token)
            if normalized_token and resolved.startswith(normalized_token):
                resolved = resolved[len(normalized_token):]
                stripped = True
                break
        if not stripped:
            break
    return resolved


def _resolve_repeated_wakeword_phrase(normalized_candidate: str, canonical_phrases: List[str], trailing_fillers: List[str]) -> str:
    remaining = str(normalized_candidate or "").strip()
    if not remaining:
        return ""

    ordered_canonical_phrases = [
        phrase for phrase in sorted(set(canonical_phrases), key=len, reverse=True)
        if phrase
    ]
    filler_tokens = [token for token in trailing_fillers if token]
    matched_phrase = ""
    matched_count = 0

    while remaining:
        stripped_filler = False
        for filler in filler_tokens:
            if remaining.startswith(filler):
                remaining = remaining[len(filler):]
                stripped_filler = True
                break
        if stripped_filler:
            continue

        matched = False
        for canonical_phrase in ordered_canonical_phrases:
            if remaining.startswith(canonical_phrase):
                if not matched_phrase:
                    matched_phrase = canonical_phrase
                remaining = remaining[len(canonical_phrase):]
                matched_count += 1
                matched = True
                break

        if matched:
            continue

        return ""

    return matched_phrase if matched_count >= 2 else ""


def _resolve_wakeword_phrase_match(text: str) -> Dict[str, Any]:
    snapshot = _get_wakeword_lexicon_snapshot()
    normalized_text = _normalize_text_for_match(text)
    normalized_candidate = _strip_wakeword_lead_in_tokens(normalized_text)
    result: Dict[str, Any] = {
        "normalized_text": normalized_text,
        "normalized_candidate": normalized_candidate,
        "accepted": False,
        "kind": "",
        "mode": "",
        "phrase": "",
    }

    if not normalized_candidate:
        return result

    summon_suffixes = [_normalize_text_for_match(value) for value in WAKEWORD_SUMMON_SUFFIXES]
    trailing_fillers = [_normalize_text_for_match(value) for value in WAKEWORD_TRAILING_FILLER_TOKENS]
    blocked_phrases = [_normalize_text_for_match(value) for value in snapshot.get("blocked_phrases", [])]
    canonical_phrases = [_normalize_text_for_match(value) for value in snapshot.get("canonical_phrases", [])]

    for blocked_phrase in blocked_phrases:
        if not blocked_phrase:
            continue
        if normalized_candidate == blocked_phrase:
            result.update({"kind": "blocked", "mode": "blocked_exact", "phrase": blocked_phrase})
            return result
        if any(normalized_candidate == blocked_phrase + suffix for suffix in summon_suffixes):
            result.update({"kind": "blocked", "mode": "blocked_suffix", "phrase": blocked_phrase})
            return result

    for canonical_phrase in canonical_phrases:
        if not canonical_phrase:
            continue
        if normalized_candidate == canonical_phrase:
            result.update({"accepted": True, "kind": "canonical", "mode": "canonical_exact", "phrase": canonical_phrase})
            return result
        if any(normalized_candidate == canonical_phrase + suffix for suffix in summon_suffixes):
            result.update({"accepted": True, "kind": "canonical", "mode": "canonical_suffix", "phrase": canonical_phrase})
            return result
        if any(normalized_candidate == canonical_phrase + filler for filler in trailing_fillers):
            result.update({"accepted": True, "kind": "canonical", "mode": "canonical_filler", "phrase": canonical_phrase})
            return result

        if normalized_candidate.startswith(canonical_phrase):
            trailing = normalized_candidate[len(canonical_phrase):]
            if trailing and _count_cjk_characters(trailing) >= 1:
                result.update({"accepted": True, "kind": "canonical", "mode": "canonical_command_prefix", "phrase": canonical_phrase})
                return result

    repeated_phrase = _resolve_repeated_wakeword_phrase(normalized_candidate, canonical_phrases, trailing_fillers)
    if repeated_phrase:
        result.update({"accepted": True, "kind": "canonical", "mode": "canonical_repeated", "phrase": repeated_phrase})
        return result

    return result


def _record_wakeword_lexicon_observation(
    text: str,
    accepted: bool,
    resolved_phrase: Optional[str] = None,
    resolved_kind: Optional[str] = None,
) -> None:
    cleaned_text = str(text or "").strip()
    if not cleaned_text:
        return

    try:
        normalized_cleaned = _normalize_text_for_match(cleaned_text)
        normalized_resolved = _normalize_text_for_match(resolved_phrase) if resolved_phrase else ""

        if resolved_phrase or resolved_kind:
            RUNTIME.record_wakeword_observation(
                cleaned_text,
                accepted=accepted,
                resolved_phrase=resolved_phrase,
                resolved_kind=resolved_kind,
            )

            if normalized_cleaned and normalized_cleaned != normalized_resolved:
                RUNTIME.record_wakeword_observation(
                    cleaned_text,
                    accepted=accepted,
                )
            return

        RUNTIME.record_wakeword_observation(cleaned_text, accepted=accepted)
    except Exception:
        logging.exception("[WakeWord] Failed to persist wakeword observation for phrase %s", cleaned_text)


def _looks_like_technical_python_request(text: str) -> bool:
    raw_text = str(text or "").strip()
    normalized_text = _normalize_text_for_match(raw_text)
    if not normalized_text:
        return False

    if TECH_CONTEXT_REGEX.search(raw_text):
        return True

    if re.search(r"(是什么|是啥|怎么|如何|安装|运行|教程|代码|脚本|环境|版本|包|模块|库|项目|报错|学习|入门)", raw_text):
        return True

    return normalized_text in {
        "passion",
        "pashion",
        "pyson",
        "pithon",
        "python",
        "派森",
        "拍森",
        "派神",
        "拍神",
        "排森",
        "排神",
        "派生",
        "拍生",
    }


def _normalize_stt_text(text: str, diagnostics: Optional[Dict[str, Any]] = None) -> str:
    normalized = str(text or "").strip()
    if not normalized:
        return normalized

    original = normalized
    if _is_wake_followup_purpose((diagnostics or {}).get("stt_purpose")):
        normalized = _clean_wake_followup_transcript(normalized, diagnostics=diagnostics)
    else:
        normalized = _strip_general_stt_noise_suffix(normalized, diagnostics=diagnostics)

    if PYTHON_CORRECTION_REGEX.search(normalized) and _looks_like_technical_python_request(normalized):
        normalized = PYTHON_CORRECTION_REGEX.sub("Python", normalized)

    if diagnostics is not None and normalized != original:
        corrections = diagnostics.setdefault("text_corrections", [])
        corrections.append({"from": original, "to": normalized})

    return normalized


def _strip_general_stt_noise_suffix(text: str, diagnostics: Optional[Dict[str, Any]] = None) -> str:
    cleaned = str(text or "").strip()
    if not cleaned:
        return ""

    if _count_cjk_characters(cleaned) < 3:
        if diagnostics is not None:
            diagnostics["general_noise_suffix_trimmed"] = False
        return cleaned

    normalized = GENERAL_STT_NOISE_SUFFIX_REGEX.sub("", cleaned).strip(" ,，。.!！?？、：:；;")
    if not normalized:
        normalized = cleaned

    if diagnostics is not None:
        diagnostics["general_noise_suffix_trimmed"] = normalized != cleaned

    return normalized


def _strip_wake_followup_noise_tokens(text: str) -> str:
    cleaned = str(text or "").strip()
    if not cleaned:
        return ""

    for token in sorted(WAKE_FOLLOWUP_FILLER_TOKENS, key=len, reverse=True):
        cleaned = re.sub(re.escape(token), " ", cleaned, flags=re.IGNORECASE)

    cleaned = WHITESPACE_REGEX.sub(" ", cleaned).strip()
    cleaned = cleaned.strip(" ,，。.!！?？、：:；;")

    trailing_fillers = {"嗯", "啊", "哦", "喔", "呃", "额", "欸", "诶", "哎"}
    while cleaned and cleaned[-1] in trailing_fillers:
        cleaned = cleaned[:-1].rstrip(" ,，。.!！?？、：:；;")

    return cleaned


def _count_ascii_letters(text: str) -> int:
    total = 0
    for character in str(text or ""):
        lowered = character.lower()
        if "a" <= lowered <= "z":
            total += 1
    return total


def _looks_like_wake_followup_action_command(text: str) -> bool:
    raw_text = str(text or "").strip()
    if not raw_text:
        return False

    lowered_text = raw_text.lower()
    compact_text = _normalize_text_for_match(raw_text)
    ascii_letter_count = _count_ascii_letters(raw_text)

    if any(token in lowered_text for token in WAKE_FOLLOWUP_ALLOWED_MIXED_SCRIPT_TOKENS):
        return True

    if any(cue in raw_text for cue in WAKE_FOLLOWUP_TAIL_COMMAND_CUES):
        return ascii_letter_count >= 1 or _count_cjk_characters(raw_text) >= 2

    if ascii_letter_count >= 3 and any(cue in compact_text for cue in WAKE_FOLLOWUP_ENGLISH_COMMAND_CUES):
        return True

    return False


def _find_wake_followup_suspicious_tail_index(text: str) -> int:
    raw_text = str(text or "").strip()
    if not raw_text:
        return -1

    if _looks_like_wake_followup_action_command(raw_text):
        return -1

    first_foreign_index = -1
    for index, character in enumerate(raw_text):
        if ("a" <= character.lower() <= "z") or ("\u3040" <= character <= "\u30ff"):
            first_foreign_index = index
            break

    if first_foreign_index <= 0:
        return -1

    prefix = raw_text[:first_foreign_index].strip()
    tail = raw_text[first_foreign_index:].strip()
    if _count_cjk_characters(prefix) < 4:
        return -1

    if _looks_like_wake_followup_action_command(f"{prefix} {tail}"):
        return -1

    lowered_tail = tail.lower()
    if any(token in lowered_tail for token in WAKE_FOLLOWUP_ALLOWED_MIXED_SCRIPT_TOKENS):
        return -1

    if any(cue in tail for cue in WAKE_FOLLOWUP_TAIL_COMMAND_CUES):
        return -1

    if WAKE_FOLLOWUP_JAPANESE_CHAR_REGEX.search(tail):
        return first_foreign_index

    if re.search(r"[A-Za-z]{2,}", tail):
        return first_foreign_index

    return -1


def _clean_wake_followup_transcript(text: str, diagnostics: Optional[Dict[str, Any]] = None) -> str:
    normalized = str(text or "").strip()
    if not normalized:
        return normalized

    original = normalized
    suspicious_tail_index = _find_wake_followup_suspicious_tail_index(normalized)
    if suspicious_tail_index > 0:
        normalized = normalized[:suspicious_tail_index].rstrip()

    normalized = _strip_wake_followup_noise_tokens(normalized)

    if diagnostics is not None:
        diagnostics["wake_followup_tail_truncated"] = suspicious_tail_index > 0
        diagnostics["wake_followup_cleanup_applied"] = normalized != original

    return normalized


def _looks_like_repetitive_token_hallucination(text: str) -> bool:
    raw_text = str(text or "").strip()
    if not raw_text:
        return False

    normalized_text = WHITESPACE_REGEX.sub("", raw_text)
    if len(normalized_text) >= 8 and len(set(normalized_text)) <= 2:
        return True

    tokens = [token for token in re.split(r"[\s,，。.!！?？、]+", raw_text) if token]
    if len(tokens) >= 5:
        token_counts: Dict[str, int] = {}
        for token in tokens:
            token_counts[token] = token_counts.get(token, 0) + 1
        if max(token_counts.values()) >= max(4, len(tokens) - 1):
            return True

    if re.search(r"(.{1,2})(?:\s*\1){4,}", raw_text):
        return True

    return False


def _looks_like_prompt_echo(text: str, prompt_text: Optional[str] = None) -> bool:
    normalized_text = _normalize_text_for_match(text)
    resolved_prompt_text = str(prompt_text or CONFIG.get("stt_initial_prompt", "") or "").strip()
    normalized_prompt = _normalize_text_for_match(resolved_prompt_text)
    if not normalized_text or len(normalized_text) < 4 or not normalized_prompt:
        return False

    if normalized_text in normalized_prompt or normalized_prompt in normalized_text:
        return True

    prompt_tokens: List[str] = []
    for token in re.split(r"[\s,，。.!！?？、：:；;]+", resolved_prompt_text):
        normalized_token = _normalize_text_for_match(token)
        if normalized_token and normalized_token not in prompt_tokens:
            prompt_tokens.append(normalized_token)

    if not prompt_tokens:
        return False

    repeated_token_hits = 0
    for token in prompt_tokens:
        hit_count = normalized_text.count(token)
        repeated_token_hits += hit_count
        if hit_count >= 4 and len(normalized_text) >= max(12, len(token) * 4):
            return True

    return repeated_token_hits >= 6 and len(normalized_text) >= 14


def _looks_like_ambiguous_wakeword_candidate(text: str) -> bool:
    normalized_text = _normalize_text_for_match(text)
    if not normalized_text:
        return False

    lead_in_tokens = ("请问", "那个", "你好", "我", "喂", "欸", "诶", "哎", "嗯")
    ignorable_tokens = ("啊", "呀", "哇", "呢", "嘛", "吗")
    wake_tokens = ("爱丽", "爱莉", "艾丽", "艾莉")

    stripped_prefix = True
    while stripped_prefix and normalized_text:
        stripped_prefix = False
        for token in lead_in_tokens:
            if normalized_text.startswith(token):
                normalized_text = normalized_text[len(token) :]
                stripped_prefix = True
                break

    if not normalized_text:
        return False

    matched_wake_token_count = 0
    index = 0
    while index < len(normalized_text):
        matched_token = ""
        for token in wake_tokens:
            if normalized_text.startswith(token, index):
                matched_token = token
                break

        if matched_token:
            matched_wake_token_count += 1
            index += len(matched_token)
            continue

        matched_filler = False
        for token in ignorable_tokens:
            if normalized_text.startswith(token, index):
                index += len(token)
                matched_filler = True
                break

        if matched_filler:
            continue

        return False

    return matched_wake_token_count >= 2


def _is_low_input_level(diagnostics: Dict[str, Any], purpose: Optional[str] = None) -> bool:
    peak = float(diagnostics.get("peak", 0.0) or 0.0)
    rms = float(diagnostics.get("rms", 0.0) or 0.0)
    applied_gain = float(diagnostics.get("applied_gain", 1.0) or 1.0)
    if str(purpose or "").strip().lower() == "wakeword":
        return peak < 0.035 and rms < 0.0014 and applied_gain >= 5.2
    return peak < 0.06 and rms < 0.003 and applied_gain >= 4.2


def _should_reject_transcription(text: str, diagnostics: Dict[str, Any], purpose: Optional[str] = None) -> Tuple[bool, str]:
    cleaned_text = str(text or "").strip()
    if not cleaned_text:
        return False, ""

    wakeword_mode = str(purpose or "").strip().lower() == "wakeword"
    resolved_initial_prompt = str(diagnostics.get("resolved_initial_prompt", "") or "").strip()
    prompt_echo = _looks_like_prompt_echo(cleaned_text, resolved_initial_prompt)
    common_hallucination = bool(COMMON_STT_HALLUCINATION_REGEX.search(cleaned_text))
    low_input_level = _is_low_input_level(diagnostics, purpose=purpose)
    no_speech_prob = float(diagnostics.get("selected_no_speech_prob", diagnostics.get("original_no_speech_prob", 0.0)) or 0.0)
    avg_logprob = float(diagnostics.get("selected_avg_logprob", diagnostics.get("original_avg_logprob", -2.0)) or -2.0)
    compression_ratio = float(
        diagnostics.get("selected_compression_ratio", diagnostics.get("original_compression_ratio", 3.0)) or 3.0
    )
    visible_count = len([character for character in cleaned_text if not character.isspace()])
    cjk_count = _count_cjk_characters(cleaned_text)
    repetitive_hallucination = _looks_like_repetitive_token_hallucination(cleaned_text)
    ambiguous_wakeword_candidate = wakeword_mode and _looks_like_ambiguous_wakeword_candidate(cleaned_text)
    wakeword_phrase_match = _resolve_wakeword_phrase_match(cleaned_text) if wakeword_mode else {}

    diagnostics["prompt_echo_detected"] = prompt_echo
    diagnostics["common_hallucination_detected"] = common_hallucination
    diagnostics["low_input_level"] = low_input_level
    diagnostics["repetitive_hallucination_detected"] = repetitive_hallucination
    diagnostics["ambiguous_wakeword_candidate_detected"] = ambiguous_wakeword_candidate
    diagnostics["stt_purpose"] = str(purpose or "").strip().lower()
    if wakeword_mode:
        diagnostics["wakeword_match_kind"] = str(wakeword_phrase_match.get("kind", "") or "")
        diagnostics["wakeword_match_mode"] = str(wakeword_phrase_match.get("mode", "") or "")
        diagnostics["wakeword_matched_phrase"] = str(wakeword_phrase_match.get("phrase", "") or "")

    if repetitive_hallucination:
        if wakeword_mode:
            return True, "未识别到唤醒词，请重试。"
        return True, "未识别清楚，请重试。"

    if wakeword_mode and prompt_echo:
        wakeword_prompt_echo_softened = False
        wakeword_match_mode = str(wakeword_phrase_match.get("mode", "") or "")
        matched_phrase = str(wakeword_phrase_match.get("phrase", "") or "")
        matched_phrase_visible_count = len([character for character in matched_phrase if not character.isspace()])
        if bool(wakeword_phrase_match.get("accepted", False)) and wakeword_match_mode in {
            "canonical_exact",
            "canonical_suffix",
            "canonical_filler",
            "canonical_command_prefix",
            "canonical_repeated",
        }:
            allowed_visible_count = max(
                4,
                matched_phrase_visible_count + (
                    2 if wakeword_match_mode == "canonical_command_prefix"
                    else 6 if wakeword_match_mode == "canonical_repeated"
                    else 4
                ),
            )
            if visible_count <= allowed_visible_count:
                wakeword_prompt_echo_softened = True

        diagnostics["wakeword_prompt_echo_softened"] = wakeword_prompt_echo_softened
        if not wakeword_prompt_echo_softened:
            return True, "未识别到唤醒词，请重试。"

    if prompt_echo or common_hallucination:
        if low_input_level or no_speech_prob >= 0.8:
            return True, "未识别清楚。当前录音音量过低或噪声过大，请靠近麦克风后重试。"
        return True, "未识别清楚，请重试。"

    if low_input_level and (no_speech_prob >= 0.8 or avg_logprob <= -1.1 or compression_ratio >= 2.6):
        return True, "未识别清楚。当前录音音量过低或环境噪声过大，请靠近麦克风后重试。"

    if wakeword_mode:
        diagnostics["wakeword_candidate_length"] = visible_count
        if str(wakeword_phrase_match.get("kind", "") or "") == "blocked":
            diagnostics["wakeword_blocked_by_lexicon"] = True
            return True, "未识别到唤醒词，请重试。"
        if bool(wakeword_phrase_match.get("accepted", False)):
            diagnostics["wakeword_strict_accept"] = True
            return False, ""
        diagnostics["wakeword_strict_rejected"] = True
        return True, "未识别到唤醒词，请重试。"

    return False, ""


def _score_transcription_result(text: str, raw_result: Dict[str, Any]) -> float:
    cleaned_text = str(text or "").strip()
    avg_logprob = float(raw_result.get("avg_logprob", -2.0) or -2.0)
    no_speech = float(raw_result.get("no_speech_prob", 1.0) or 1.0)
    compression_ratio = float(raw_result.get("compression_ratio", 3.0) or 3.0)
    cjk_count = _count_cjk_characters(cleaned_text)
    visible_count = len([character for character in cleaned_text if not character.isspace()])
    cjk_ratio = (cjk_count / float(max(1, visible_count))) if visible_count else 0.0

    score = 0.0
    score += min(visible_count, 24) * 0.08
    score += cjk_ratio * 2.2
    score += avg_logprob * 1.4
    score -= no_speech * 1.3
    score -= max(0.0, compression_ratio - 2.6) * 0.9

    if CONFIG["stt_language"] == "zh" and cleaned_text and cjk_ratio < 0.18:
        score -= 1.2

    if visible_count < 2:
        score -= 1.0

    return round(score, 4)


def _should_retry_with_enhanced_audio(text: str, raw_result: Dict[str, Any], purpose: Optional[str] = None) -> bool:
    if not CONFIG["stt_retry_with_enhanced_audio"]:
        return False

    cleaned_text = str(text or "").strip()
    visible_count = len([character for character in cleaned_text if not character.isspace()])
    no_speech = float(raw_result.get("no_speech_prob", 1.0) or 1.0)
    avg_logprob = float(raw_result.get("avg_logprob", -2.0) or -2.0)
    compression_ratio = float(raw_result.get("compression_ratio", 3.0) or 3.0)
    wakeword_mode = str(purpose or "").strip().lower() == "wakeword"

    if wakeword_mode:
        return False

    if visible_count < (4 if wakeword_mode else 6):
        return True

    if no_speech > (0.18 if wakeword_mode else 0.28) or avg_logprob < (-0.35 if wakeword_mode else -0.6) or compression_ratio > 2.6:
        return True

    if CONFIG["stt_language"] == "zh":
        cjk_ratio = _count_cjk_characters(cleaned_text) / float(max(1, visible_count))
        if cjk_ratio < 0.25:
            return True

    return False


def _should_retry_with_precise_decode(
    text: str,
    raw_result: Dict[str, Any],
    diagnostics: Optional[Dict[str, Any]] = None,
    purpose: Optional[str] = None,
) -> bool:
    if str(purpose or "").strip().lower() == "wakeword":
        return False

    if max(int(CONFIG.get("stt_beam_size", 1)), int(CONFIG.get("stt_best_of", 1))) <= 1:
        return False

    cleaned_text = str(text or "").strip()
    visible_count = len([character for character in cleaned_text if not character.isspace()])
    no_speech = float(raw_result.get("no_speech_prob", 1.0) or 1.0)
    avg_logprob = float(raw_result.get("avg_logprob", -2.0) or -2.0)
    compression_ratio = float(raw_result.get("compression_ratio", 3.0) or 3.0)
    duration_seconds = float((diagnostics or {}).get("duration_seconds", 0.0) or 0.0)
    score = _score_transcription_result(cleaned_text, raw_result)

    if not cleaned_text:
        return True

    if score < 0.75:
        return True

    if no_speech > 0.42 or avg_logprob < -0.85 or compression_ratio > 2.7:
        return True

    if duration_seconds >= 1.8 and visible_count < 4:
        return True

    if CONFIG["stt_language"] == "zh" and visible_count >= 5:
        cjk_ratio = _count_cjk_characters(cleaned_text) / float(max(1, visible_count))
        if cjk_ratio < 0.22:
            return True

    return False


def _should_retry_wakeword_decode(
    text: str,
    raw_result: Dict[str, Any],
    diagnostics: Optional[Dict[str, Any]] = None,
) -> bool:
    cleaned_text = str(text or "").strip()
    wakeword_phrase_match = _resolve_wakeword_phrase_match(cleaned_text) if cleaned_text else {}
    if bool(wakeword_phrase_match.get("accepted", False)):
        return False

    visible_count = len([character for character in cleaned_text if not character.isspace()])
    no_speech = float(raw_result.get("no_speech_prob", 1.0) or 1.0)
    avg_logprob = float(raw_result.get("avg_logprob", -2.0) or -2.0)
    compression_ratio = float(raw_result.get("compression_ratio", 3.0) or 3.0)
    score = _score_transcription_result(cleaned_text, raw_result)
    duration_seconds = float((diagnostics or {}).get("duration_seconds", 0.0) or 0.0)

    if not cleaned_text:
        return True

    if visible_count <= 1:
        return True

    if score < 0.4:
        return True

    if no_speech > 0.35 or avg_logprob < -0.45 or compression_ratio > 2.25:
        return True

    if duration_seconds >= 0.9 and visible_count <= 2:
        return True

    return False


def is_dashscope_configured() -> bool:
    return bool(str(CONFIG.get("dashscope_api_key", "")).strip())


def _extract_text_from_response_content(content: Any) -> str:
    if isinstance(content, str):
        return content.strip()

    if isinstance(content, list):
        parts: List[str] = []
        for item in content:
            if isinstance(item, str):
                stripped = item.strip()
                if stripped:
                    parts.append(stripped)
                continue

            if not isinstance(item, dict):
                continue

            text = item.get("text")
            if text is None and isinstance(item.get("content"), str):
                text = item.get("content")
            if text is None and isinstance(item.get("transcript"), str):
                text = item.get("transcript")

            stripped = str(text or "").strip()
            if stripped:
                parts.append(stripped)

        return "\n".join(parts).strip()

    if isinstance(content, dict):
        for key in ("text", "content", "transcript"):
            value = content.get(key)
            if isinstance(value, str) and value.strip():
                return value.strip()

        audio = content.get("audio")
        if isinstance(audio, dict):
            transcript = str(audio.get("transcript", "") or "").strip()
            if transcript:
                return transcript

    return str(content or "").strip()


def _record_dashscope_response_diagnostics(
    payload: Dict[str, Any],
    response_text: str,
    diagnostics: Optional[Dict[str, Any]] = None,
) -> None:
    if diagnostics is None or not isinstance(payload, dict):
        return

    diagnostics["response_top_level_keys"] = list(payload.keys())[:8]

    choices = payload.get("choices")
    if isinstance(choices, list):
        diagnostics["response_choices_count"] = len(choices)
        first_choice = choices[0] if choices and isinstance(choices[0], dict) else {}
        message = first_choice.get("message") if isinstance(first_choice, dict) else None
        if isinstance(message, dict):
            diagnostics["response_message_content_type"] = type(message.get("content")).__name__
            diagnostics["response_message_has_audio"] = isinstance(message.get("audio"), dict)

    output = payload.get("output")
    if isinstance(output, dict):
        diagnostics["response_output_keys"] = list(output.keys())[:8]
        output_choices = output.get("choices")
        if isinstance(output_choices, list):
            diagnostics["response_output_choices_count"] = len(output_choices)
        diagnostics["response_output_content_type"] = type(output.get("content")).__name__

    preview = str(response_text or "").strip()
    if preview:
        diagnostics["response_preview"] = preview[:240]


def _extract_dashscope_stt_text(payload: Dict[str, Any]) -> str:
    content = extract_chat_response_content(payload)
    if content:
        return content.strip()

    output = payload.get("output") if isinstance(payload, dict) else None
    if isinstance(output, dict):
        output_choices = output.get("choices")
        if isinstance(output_choices, list):
            nested_content = extract_chat_response_content({"choices": output_choices})
            if nested_content:
                return nested_content.strip()

        for key in ("text", "transcript", "content"):
            value = output.get(key)
            extracted = _extract_text_from_response_content(value)
            if extracted:
                return extracted

    return ""


# --- STT 提供者实现：本地 Whisper / DashScope / 禁用 fallback -----------------------
class LocalWhisperProvider(STTProvider):
    name = "local"

    async def transcribe(
        self,
        audio_data: bytes,
        prompt_override: Optional[str] = None,
        purpose: Optional[str] = None,
    ) -> STTResult:
        try:
            selected_whisper_model, selected_whisper_model_name, init_error = await asyncio.to_thread(
                get_whisper_model_for_purpose,
                purpose,
            )
            if selected_whisper_model is None:
                return STTResult(error=init_error or "Whisper init failed", provider=self.name)

            audio_np, diagnostics, error = await asyncio.to_thread(
                _prepare_audio_for_whisper,
                audio_data,
                purpose,
            )
            diagnostics["provider"] = self.name
            diagnostics["fallback_provider"] = CONFIG["stt_fallback_provider"]
            diagnostics["fallback_used"] = False
            diagnostics["stt_purpose"] = str(purpose or "").strip().lower()
            diagnostics["whisper_model"] = selected_whisper_model_name

            if error:
                return STTResult(
                    error=error,
                    provider=self.name,
                    retry_recommended=is_retryable_audio_message(error),
                    error_code=STT_RETRYABLE_AUDIO_CODE if is_retryable_audio_message(error) else None,
                    diagnostics=diagnostics,
                )

            if diagnostics["stt_purpose"] == "wakeword" and _is_low_input_level(diagnostics, purpose=purpose):
                diagnostics["fast_rejected_before_whisper"] = True
                return STTResult(
                    error="No speech recognized",
                    provider=self.name,
                    error_code=STT_NO_SPEECH_CODE,
                    diagnostics=diagnostics,
                )

            # Clear speech should finish on a cheap first pass; only uncertain results pay for the slower retries.
            primary_audio = await asyncio.to_thread(
                _trim_audio_for_primary_decode,
                audio_np,
                diagnostics["output_sample_rate"],
                diagnostics,
                purpose,
            )
            diagnostics["primary_decode_duration_seconds"] = round(primary_audio.size / float(diagnostics["output_sample_rate"]), 3)
            diagnostics["prompt_override_applied"] = bool(str(prompt_override or "").strip())

            fast_decode_enabled = diagnostics["stt_purpose"] != "wakeword" and (
                int(CONFIG.get("stt_beam_size", 1)) > 1 or int(CONFIG.get("stt_best_of", 1)) > 1
            )
            whisper_options = _build_whisper_options(
                selected_whisper_model,
                prompt_override,
                purpose=purpose,
                fast_decode=fast_decode_enabled,
            )
            precise_whisper_options = whisper_options
            diagnostics["resolved_initial_prompt"] = str(whisper_options.get("initial_prompt", "") or "").strip()
            diagnostics["fast_decode_enabled"] = fast_decode_enabled
            diagnostics["whisper_fp16"] = bool(whisper_options.get("fp16", False))
            diagnostics["whisper_device"] = str(getattr(getattr(selected_whisper_model, "device", None), "type", "cpu"))

            primary_result = await asyncio.to_thread(
                lambda: selected_whisper_model.transcribe(primary_audio, **whisper_options)
            )
            primary_text = _normalize_stt_text(str(primary_result.get("text", "")).strip(), diagnostics)
            primary_score = _score_transcription_result(primary_text, primary_result)
            diagnostics["selected_pass"] = "original"
            diagnostics["original_score"] = primary_score
            diagnostics["original_avg_logprob"] = round(float(primary_result.get("avg_logprob", -2.0) or -2.0), 4)
            diagnostics["original_no_speech_prob"] = round(float(primary_result.get("no_speech_prob", 1.0) or 1.0), 4)
            diagnostics["original_compression_ratio"] = round(float(primary_result.get("compression_ratio", 3.0) or 3.0), 4)

            best_text = primary_text
            best_score = primary_score
            best_pass = "original"
            best_result = primary_result

            if fast_decode_enabled and _should_retry_with_precise_decode(primary_text, primary_result, diagnostics, purpose=purpose):
                diagnostics["precise_decode_attempted"] = True
                precise_whisper_options = _build_whisper_options(
                    selected_whisper_model,
                    prompt_override,
                    purpose=purpose,
                    fast_decode=False,
                )
                precise_result = await asyncio.to_thread(
                    lambda: selected_whisper_model.transcribe(primary_audio, **precise_whisper_options)
                )
                precise_text = _normalize_stt_text(str(precise_result.get("text", "")).strip(), diagnostics)
                precise_score = _score_transcription_result(precise_text, precise_result)

                diagnostics["precise_score"] = precise_score
                diagnostics["precise_avg_logprob"] = round(float(precise_result.get("avg_logprob", -2.0) or -2.0), 4)
                diagnostics["precise_no_speech_prob"] = round(float(precise_result.get("no_speech_prob", 1.0) or 1.0), 4)
                diagnostics["precise_compression_ratio"] = round(float(precise_result.get("compression_ratio", 3.0) or 3.0), 4)

                if precise_score >= best_score + 0.08 or (precise_text and not best_text):
                    best_text = precise_text
                    best_score = precise_score
                    best_pass = "precise"
                    best_result = precise_result
            else:
                diagnostics["precise_decode_attempted"] = False

            if diagnostics["stt_purpose"] == "wakeword" and _should_retry_wakeword_decode(best_text, best_result, diagnostics):
                diagnostics["wakeword_retry_attempted"] = True
                retry_trim_diagnostics: Dict[str, Any] = {}
                retry_audio = await asyncio.to_thread(
                    lambda: _trim_to_speech_region(
                        audio_np,
                        diagnostics["output_sample_rate"],
                        retry_trim_diagnostics,
                        purpose=purpose,
                        conservative=True,
                    )
                )
                if retry_audio is None or getattr(retry_audio, "size", 0) == 0:
                    retry_audio = audio_np

                diagnostics["wakeword_retry_trimmed"] = bool(retry_trim_diagnostics.get("trimmed", False))
                diagnostics["wakeword_retry_trim_start_seconds"] = round(float(retry_trim_diagnostics.get("trim_start_seconds", 0.0) or 0.0), 3)
                diagnostics["wakeword_retry_trim_end_seconds"] = round(float(retry_trim_diagnostics.get("trim_end_seconds", 0.0) or 0.0), 3)
                diagnostics["wakeword_retry_speech_threshold"] = round(float(retry_trim_diagnostics.get("speech_threshold", 0.0) or 0.0), 5)

                wakeword_retry_options = _build_whisper_options(
                    selected_whisper_model,
                    prompt_override,
                    purpose=purpose,
                    fast_decode=False,
                )
                wakeword_retry_options["beam_size"] = max(2, min(3, int(CONFIG.get("stt_beam_size", 2) or 2)))
                wakeword_retry_options["best_of"] = max(2, min(3, int(CONFIG.get("stt_best_of", 2) or 2)))

                wakeword_retry_result = await asyncio.to_thread(
                    lambda: selected_whisper_model.transcribe(retry_audio, **wakeword_retry_options)
                )
                wakeword_retry_text = _normalize_stt_text(str(wakeword_retry_result.get("text", "")).strip(), diagnostics)
                wakeword_retry_score = _score_transcription_result(wakeword_retry_text, wakeword_retry_result)
                wakeword_retry_match = _resolve_wakeword_phrase_match(wakeword_retry_text) if wakeword_retry_text else {}
                current_wakeword_match = _resolve_wakeword_phrase_match(best_text) if best_text else {}

                diagnostics["wakeword_retry_score"] = wakeword_retry_score
                diagnostics["wakeword_retry_avg_logprob"] = round(float(wakeword_retry_result.get("avg_logprob", -2.0) or -2.0), 4)
                diagnostics["wakeword_retry_no_speech_prob"] = round(float(wakeword_retry_result.get("no_speech_prob", 1.0) or 1.0), 4)
                diagnostics["wakeword_retry_compression_ratio"] = round(float(wakeword_retry_result.get("compression_ratio", 3.0) or 3.0), 4)
                diagnostics["wakeword_retry_match_mode"] = str(wakeword_retry_match.get("mode", "") or "")
                diagnostics["wakeword_retry_matched_phrase"] = str(wakeword_retry_match.get("phrase", "") or "")

                retry_strict_accept = bool(wakeword_retry_match.get("accepted", False))
                current_strict_accept = bool(current_wakeword_match.get("accepted", False))
                if (
                    (retry_strict_accept and not current_strict_accept)
                    or wakeword_retry_score >= best_score + 0.08
                    or (wakeword_retry_text and not best_text)
                ):
                    best_text = wakeword_retry_text
                    best_score = wakeword_retry_score
                    best_pass = "wakeword_retry"
                    best_result = wakeword_retry_result
            else:
                diagnostics["wakeword_retry_attempted"] = False

            if _should_retry_with_enhanced_audio(best_text, best_result, purpose=purpose):
                diagnostics["enhanced_attempted"] = True
                try:
                    enhanced_diagnostics = dict(diagnostics)
                    enhanced_audio = await asyncio.to_thread(
                        _enhance_audio_for_whisper,
                        audio_np,
                        diagnostics["output_sample_rate"],
                        enhanced_diagnostics,
                        purpose,
                    )
                    enhanced_result = await asyncio.to_thread(
                        lambda: selected_whisper_model.transcribe(enhanced_audio, **precise_whisper_options)
                    )
                    enhanced_text = _normalize_stt_text(str(enhanced_result.get("text", "")).strip(), diagnostics)
                    enhanced_score = _score_transcription_result(enhanced_text, enhanced_result)

                    diagnostics["enhanced_score"] = enhanced_score
                    diagnostics["enhanced_avg_logprob"] = round(float(enhanced_result.get("avg_logprob", -2.0) or -2.0), 4)
                    diagnostics["enhanced_no_speech_prob"] = round(float(enhanced_result.get("no_speech_prob", 1.0) or 1.0), 4)
                    diagnostics["enhanced_compression_ratio"] = round(float(enhanced_result.get("compression_ratio", 3.0) or 3.0), 4)
                    diagnostics.update({
                        key: value
                        for key, value in enhanced_diagnostics.items()
                        if key in {
                            "trimmed",
                            "speech_threshold",
                            "trim_start_seconds",
                            "trim_end_seconds",
                            "denoise_applied",
                            "denoise_error",
                            "denoise_padding_samples",
                            "noise_frames",
                            "spectral_mask_mean",
                            "enhanced_peak",
                            "enhanced_rms",
                            "enhanced_duration_seconds",
                        }
                    })

                    if enhanced_score >= best_score + 0.1 or (enhanced_text and not best_text):
                        best_text = enhanced_text
                        best_score = enhanced_score
                        best_pass = "enhanced"
                        best_result = enhanced_result
                except Exception as enhancement_exception:
                    diagnostics["enhanced_error"] = str(enhancement_exception)
                    diagnostics["denoise_applied"] = False
            else:
                diagnostics["enhanced_attempted"] = False

            diagnostics["selected_pass"] = best_pass
            diagnostics["selected_score"] = best_score
            diagnostics["selected_avg_logprob"] = round(float(best_result.get("avg_logprob", -2.0) or -2.0), 4)
            diagnostics["selected_no_speech_prob"] = round(float(best_result.get("no_speech_prob", 1.0) or 1.0), 4)
            diagnostics["selected_compression_ratio"] = round(float(best_result.get("compression_ratio", 3.0) or 3.0), 4)
            diagnostics["selected_text_length"] = len(best_text)
            diagnostics["selected_text_preview"] = best_text[:24]
            retry_recommended = best_score < 0.25 or (best_text and _count_cjk_characters(best_text) < max(1, len(best_text.replace(" ", "")) // 4))
            diagnostics["retry_recommended"] = retry_recommended

            should_reject, rejection_error = _should_reject_transcription(best_text, diagnostics, purpose=purpose)
            diagnostics["rejected_transcription"] = should_reject
            if should_reject:
                if diagnostics["stt_purpose"] == "wakeword" and best_text:
                    _record_wakeword_lexicon_observation(
                        best_text,
                        accepted=False,
                        resolved_phrase=str(diagnostics.get("wakeword_matched_phrase", "") or "").strip() or None,
                        resolved_kind=str(diagnostics.get("wakeword_match_kind", "") or "").strip() or None,
                    )
                return STTResult(
                    error=rejection_error,
                    provider=self.name,
                    retry_recommended=True,
                    error_code=STT_RETRYABLE_AUDIO_CODE,
                    diagnostics=diagnostics,
                )

            if best_text:
                if diagnostics["stt_purpose"] == "wakeword":
                    _record_wakeword_lexicon_observation(
                        best_text,
                        accepted=True,
                        resolved_phrase=str(diagnostics.get("wakeword_matched_phrase", "") or "").strip() or None,
                        resolved_kind=str(diagnostics.get("wakeword_match_kind", "") or "").strip() or None,
                    )
                return STTResult(
                    text=best_text,
                    provider=self.name,
                    retry_recommended=retry_recommended,
                    diagnostics=diagnostics,
                )

            return STTResult(
                error="No speech recognized",
                provider=self.name,
                error_code=STT_NO_SPEECH_CODE,
                diagnostics=diagnostics,
            )
        except Exception as exception:
            logging.exception("[STT] Local Whisper recognition failed")
            return STTResult(error=f"STT error: {exception}", provider=self.name)


def _build_dashscope_asr_options(purpose: Optional[str]) -> Dict[str, Any]:
    options: Dict[str, Any] = {"enable_itn": False}
    if _is_wakeword_purpose(purpose):
        options["language"] = "zh"
    return options


class DashScopeSTTProvider(STTProvider):
    name = "dashscope"

    async def transcribe(
        self,
        audio_data: bytes,
        prompt_override: Optional[str] = None,
        purpose: Optional[str] = None,
    ) -> STTResult:
        diagnostics: Dict[str, Any] = {
            "provider": self.name,
            "fallback_provider": CONFIG["stt_fallback_provider"],
            "fallback_used": False,
            "cloud_model": CONFIG["stt_dashscope_model"],
            "stt_purpose": _normalize_stt_purpose(purpose),
        }

        api_key = str(CONFIG.get("dashscope_api_key", "")).strip()
        if not api_key:
            return STTResult(error="DashScope API Key 未配置", provider=self.name, diagnostics=diagnostics)

        audio_base64 = base64.b64encode(audio_data).decode("ascii")
        data_uri = f"data:audio/wav;base64,{audio_base64}"

        asr_options = _build_dashscope_asr_options(purpose)
        if "language" in asr_options:
            diagnostics["forced_language"] = str(asr_options["language"])

        payload = {
            "model": CONFIG["stt_dashscope_model"],
            "messages": [
                {
                    "role": "user",
                    "content": [
                        {"type": "input_audio", "input_audio": {"data": data_uri}},
                    ],
                }
            ],
            "stream": False,
            "asr_options": asr_options,
        }

        headers = {
            "Authorization": f"Bearer {api_key}",
            "Content-Type": "application/json",
        }

        try:
            session = await get_http_session()
            timeout_seconds = max(10, int(CONFIG["stt_dashscope_timeout_seconds"]))
            async with session.post(
                f"{CONFIG['dashscope_base_url']}/chat/completions",
                headers=headers,
                json=payload,
                timeout=timeout_seconds,
            ) as response:
                response_text = await response.text()
                diagnostics["http_status"] = response.status
                diagnostics["request_bytes"] = len(audio_data)

                if response.status != 200:
                    return STTResult(
                        error=f"DashScope STT API error {response.status}: {response_text}",
                        provider=self.name,
                        diagnostics=diagnostics,
                    )

                data = json.loads(response_text)
                _record_dashscope_response_diagnostics(data, response_text, diagnostics)
                text = _normalize_stt_text(_extract_dashscope_stt_text(data), diagnostics)
                diagnostics["response_id"] = str(data.get("id", "") or "")
                diagnostics["retry_recommended"] = False
                diagnostics["selected_text_length"] = len(text)

                if text:
                    return STTResult(text=text, provider=self.name, diagnostics=diagnostics)

                diagnostics["empty_transcript"] = True
                diagnostics["retry_recommended"] = True
                return STTResult(
                    error="DashScope 未返回可用转写结果",
                    provider=self.name,
                    retry_recommended=True,
                    error_code=STT_RETRYABLE_AUDIO_CODE,
                    diagnostics=diagnostics,
                )
        except Exception as exception:
            logging.exception("[STT] DashScope recognition failed")
            return STTResult(error=f"DashScope STT error: {exception}", provider=self.name, diagnostics=diagnostics)


class DisabledFallbackProvider(STTProvider):
    name = "none"

    async def transcribe(
        self,
        audio_data: bytes,
        prompt_override: Optional[str] = None,
        purpose: Optional[str] = None,
    ) -> STTResult:
        del audio_data
        del prompt_override
        del purpose
        return STTResult(error="No fallback STT provider configured", provider=self.name)


def _get_stt_provider(provider_name: str) -> STTProvider:
    normalized = (provider_name or "none").strip().lower()
    if normalized in backend.stt_provider_cache:
        return backend.stt_provider_cache[normalized]

    if normalized == "local":
        provider: STTProvider = LocalWhisperProvider()
    elif normalized == "dashscope":
        provider = DashScopeSTTProvider()
    elif normalized in {"", "none"}:
        provider = DisabledFallbackProvider()
    else:
        provider = DisabledFallbackProvider()

    backend.stt_provider_cache[normalized] = provider
    return provider


async def recognize_speech(
    audio_data: bytes,
    prompt_override: Optional[str] = None,
    purpose: Optional[str] = None,
) -> STTResult:
    """先走主 STT，再视结果与配置决定是否调用 fallback；合并诊断写入 last_stt_diagnostics。"""
    resolved_purpose = _normalize_stt_purpose(purpose, prompt_override=prompt_override)
    primary_provider = _get_stt_provider(CONFIG["stt_provider"])
    fallback_provider = _get_stt_provider(CONFIG["stt_fallback_provider"])

    primary_result = await primary_provider.transcribe(audio_data, prompt_override=prompt_override, purpose=resolved_purpose)
    primary_result.fallback_provider = fallback_provider.name
    primary_result.diagnostics["fallback_provider"] = fallback_provider.name
    primary_result.diagnostics["fallback_used"] = False
    primary_result.diagnostics["fallback_trigger_reason"] = ""
    primary_result.diagnostics["prompt_override_applied"] = bool(str(prompt_override or "").strip())
    primary_result.diagnostics["stt_purpose"] = resolved_purpose

    should_try_fallback = False
    if fallback_provider.name != "none":
        if not primary_result.text:
            should_try_fallback = True
            primary_result.diagnostics["fallback_trigger_reason"] = "empty_primary_result"
        elif primary_result.retry_recommended:
            should_try_fallback = True
            primary_result.diagnostics["fallback_trigger_reason"] = "low_confidence_primary_result"

    if not should_try_fallback:
        backend.last_stt_diagnostics = dict(primary_result.diagnostics)
        return primary_result

    fallback_result = await fallback_provider.transcribe(audio_data, prompt_override=prompt_override, purpose=resolved_purpose)
    fallback_result.fallback_provider = fallback_provider.name
    fallback_result.fallback_used = True
    fallback_result.diagnostics["fallback_provider"] = fallback_provider.name
    fallback_result.diagnostics["fallback_used"] = True
    fallback_result.diagnostics["fallback_trigger_reason"] = primary_result.diagnostics["fallback_trigger_reason"]
    fallback_result.diagnostics["prompt_override_applied"] = bool(str(prompt_override or "").strip())
    fallback_result.diagnostics["stt_purpose"] = resolved_purpose

    if fallback_result.text:
        backend.last_stt_diagnostics = dict(fallback_result.diagnostics)
        return fallback_result

    combined_error = primary_result.error or "STT failed"
    if fallback_result.error:
        combined_error = f"{combined_error}; fallback: {fallback_result.error}"

    primary_result.error = combined_error
    if not primary_result.error_code:
        primary_result.error_code = fallback_result.error_code
    backend.last_stt_diagnostics = dict(primary_result.diagnostics)
    return primary_result


def extract_chat_response_content(payload: Dict[str, Any]) -> str:
    """从 OpenAI 兼容 ``chat/completions`` JSON 抽出 assistant 文本，支持 content 为 str 或 part 列表。"""
    choices = payload.get("choices") if isinstance(payload, dict) else None
    if not isinstance(choices, list) or not choices:
        return ""

    first_choice = choices[0] if isinstance(choices[0], dict) else {}
    message = first_choice.get("message") if isinstance(first_choice, dict) else None
    content = None

    if isinstance(message, dict):
        content = message.get("content")
    elif isinstance(first_choice, dict):
        content = first_choice.get("text")

    extracted = _extract_text_from_response_content(content)
    if extracted:
        return extracted

    if isinstance(message, dict):
        audio = message.get("audio")
        if isinstance(audio, dict):
            transcript = str(audio.get("transcript", "") or "").strip()
            if transcript:
                return transcript

    return ""


def log_chat_provider_latency(
    requested_mode: Optional[str],
    model_id: str,
    history_message_count: int,
    history_char_count: int,
    max_tokens: int,
    elapsed_ms: int,
    status: str,
) -> None:
    normalized_mode = normalize_session_mode(requested_mode)
    log_fn = logging.warning if elapsed_ms >= SLOW_CHAT_PROVIDER_WARNING_MS else logging.info
    log_fn(
        "[ChatLatency] mode=%s model_id=%s history_messages=%d history_chars=%d max_tokens=%d elapsed_ms=%d status=%s",
        normalized_mode,
        str(model_id or "").strip(),
        max(0, int(history_message_count)),
        max(0, int(history_char_count)),
        max(0, int(max_tokens)),
        max(0, int(elapsed_ms)),
        str(status or "").strip(),
    )


async def chat_with_ai(
    user_message: str,
    model_id: Optional[str] = None,
    thread_id: Optional[str] = None,
    user_id: Optional[str] = None,
    extra_system_messages: Optional[List[str]] = None,
    requested_mode: Optional[str] = None,
) -> Tuple[Optional[str], Optional[str], Optional[ChatProfile], Optional[str]]:
    """Send a chat request using the selected profile."""
    import aiohttp  # 导入模块 aiohttp

    profile, config_error = resolve_chat_profile(model_id)
    if config_error:
        return None, config_error, None, infer_chat_error_code(config_error)

    runtime_thread_id = ensure_runtime_thread_id(thread_id)
    temperature, max_tokens = resolve_chat_generation_settings(
        user_message,
        profile,
        requested_mode=requested_mode,
    )
    messages, history_stats = build_chat_messages(
        user_message,
        profile,
        thread_id=runtime_thread_id,
        extra_system_messages=extra_system_messages,
        requested_mode=requested_mode,
        include_history_stats=True,
    )

    payload = {
        "model": profile.model,
        "messages": messages,
        "max_tokens": max_tokens,
        "temperature": temperature,
    }

    headers = {
        "Authorization": f"Bearer {profile.api_key}",
        "Content-Type": "application/json",
    }
    request_started_at = time.perf_counter()
    resolved_model_id = profile.profile_id or model_id or profile.model

    try:
        session = await get_http_session()
        async with session.post(
            f"{profile.api_url}/chat/completions",
            headers=headers,
            json=payload,
        ) as response:
            response_text = await response.text()
            elapsed_ms = int((time.perf_counter() - request_started_at) * 1000)
            log_chat_provider_latency(
                requested_mode,
                resolved_model_id,
                history_stats["history_message_count"],
                history_stats["history_char_count"],
                max_tokens,
                elapsed_ms,
                f"http_{response.status}",
            )
            if response.status != 200:
                error_message = f"API error {response.status}: {response_text}"
                return None, error_message, profile, infer_chat_error_code(error_message)

            data = json.loads(response_text)
            raw_response = extract_chat_response_content(data)
            clean_response = sanitize_model_response(raw_response)
            return clean_response or raw_response, None, profile, None
    except asyncio.TimeoutError:
        elapsed_ms = int((time.perf_counter() - request_started_at) * 1000)
        log_chat_provider_latency(
            requested_mode,
            resolved_model_id,
            history_stats["history_message_count"],
            history_stats["history_char_count"],
            max_tokens,
            elapsed_ms,
            "timeout",
        )
        error_message = "Chat request timed out"
        return None, error_message, profile, "chat_timeout"
    except aiohttp.ClientError as exception:
        elapsed_ms = int((time.perf_counter() - request_started_at) * 1000)
        log_chat_provider_latency(
            requested_mode,
            resolved_model_id,
            history_stats["history_message_count"],
            history_stats["history_char_count"],
            max_tokens,
            elapsed_ms,
            "client_error",
        )
        error_message = f"Chat request failed: {exception}"
        return None, error_message, profile, infer_chat_error_code(error_message)
    except Exception as exception:
        elapsed_ms = int((time.perf_counter() - request_started_at) * 1000)
        log_chat_provider_latency(
            requested_mode,
            resolved_model_id,
            history_stats["history_message_count"],
            history_stats["history_char_count"],
            max_tokens,
            elapsed_ms,
            "exception",
        )
        logging.exception("[Chat] Request failed")
        error_message = str(exception)
        return None, error_message, profile, infer_chat_error_code(error_message)


def build_turn_context(user_message: str, requested_mode: Optional[str]) -> Dict[str, Any]:
    normalized_mode = normalize_session_mode(requested_mode)
    if should_auto_switch_to_coding_mode(user_message, normalized_mode):
        normalized_mode = "coding"
    active_skills = select_active_skill_ids(user_message, normalized_mode)
    extra_system_messages = build_mode_system_messages(user_message, normalized_mode, active_skills)
    if normalized_mode == "coding" and looks_like_code_file_request(user_message):
        extra_system_messages.append(_build_file_generation_policy_system_message())
    route_strategy = resolve_route_strategy(user_message, normalized_mode, active_skills)
    presentation = build_presentation_policy(normalized_mode, active_skills)
    return {
        "mode": normalized_mode,
        "active_skills": active_skills,
        "extra_system_messages": extra_system_messages,
        "route_strategy": route_strategy,
        "presentation": presentation,
    }


def resolve_requested_mode(
    payload: Optional[Dict[str, Any]],
    fallback_mode: Optional[str] = None,
    force_mode: Optional[str] = None,
) -> str:
    data = payload or {}
    if force_mode:
        return normalize_session_mode(force_mode)

    explicit_mode = (
        data.get("modeHint")
        or data.get("mode_hint")
        or data.get("mode")
    )
    if explicit_mode:
        return normalize_session_mode(explicit_mode)

    thread_id = str(data.get("threadId", data.get("thread_id", "")) or "").strip()
    if thread_id:
        session = RUNTIME.get_conversation_session(thread_id)
        if session:
            session_mode = str(session.get("mode", "") or "").strip()
            if session_mode:
                return normalize_session_mode(session_mode)

    return normalize_session_mode(fallback_mode)


async def _execute_command_local(command: str) -> Tuple[bool, str]:
    """Execute a shell command and return stdout/stderr."""
    try:
        process = await asyncio.create_subprocess_shell(
            command,
            stdout=asyncio.subprocess.PIPE,
            stderr=asyncio.subprocess.PIPE,
        )
        stdout, stderr = await process.communicate()

        output = stdout.decode(errors="replace").strip()
        error_output = stderr.decode(errors="replace").strip()

        if process.returncode == 0:
            return True, output or "Command completed."

        return False, error_output or output or f"Command failed with exit code {process.returncode}"
    except Exception as exception:
        logging.exception("[Command] Execution failed")
        return False, str(exception)


async def _open_application_local(app_name: str) -> Tuple[bool, str]:
    """Open an application, file, or registered protocol."""
    try:
        if sys.platform.startswith("win"):
            subprocess.Popen(["cmd", "/c", "start", "", app_name], shell=False)
        else:
            subprocess.Popen([app_name], shell=False)
        return True, f"Opened: {app_name}"
    except Exception as exception:
        logging.exception("[Open] Failed to open application")
        return False, str(exception)


async def _open_url_local(url: str) -> Tuple[bool, str]:
    """Open URL in browser."""
    try:
        normalized_url = url.strip()
        if not normalized_url.startswith(("http://", "https://")):
            normalized_url = "https://" + normalized_url

        opened = webbrowser.open(normalized_url)
        if not opened:
            return False, f"Browser refused to open: {normalized_url}"

        return True, f"Opened: {normalized_url}"
    except Exception as exception:
        logging.exception("[URL] Failed to open url")
        return False, str(exception)


async def _open_folder_local(path: str) -> Tuple[bool, str]:
    """Open folder in file explorer."""
    try:
        normalized_path = os.path.abspath(os.path.expandvars(os.path.expanduser(path.strip())))
        if not os.path.exists(normalized_path):
            return False, f"Folder not found: {normalized_path}"

        if sys.platform.startswith("win"):
            os.startfile(normalized_path)  # type: ignore[attr-defined]
        else:
            subprocess.Popen(["xdg-open", normalized_path], shell=False)
        return True, f"Opened: {normalized_path}"
    except Exception as exception:
        logging.exception("[Folder] Failed to open folder")
        return False, str(exception)


async def _search_files_local(query: str) -> Tuple[bool, str]:
    """Search files and folders by partial name."""
    normalized_query = str(query or "").strip()
    if not normalized_query:
        return False, "Search query is required."

    candidate_roots: List[str] = []
    workspace_root = str(ROOT_DIR.parent)
    user_home = os.path.expanduser("~")
    for candidate in (workspace_root, user_home):
        if candidate and os.path.isdir(candidate) and candidate not in candidate_roots:
            candidate_roots.append(candidate)

    lowered_query = normalized_query.lower()
    matches: List[str] = []
    max_results = 12

    for root in candidate_roots:
        try:
            for current_root, dirnames, filenames in os.walk(root):
                for entry in list(dirnames) + list(filenames):
                    if lowered_query not in entry.lower():
                        continue

                    matches.append(os.path.join(current_root, entry))
                    if len(matches) >= max_results:
                        return True, f"Found {len(matches)} result(s) for '{normalized_query}':\n" + "\n".join(matches)
        except OSError:
            continue

    if not matches:
        return True, f"No files or folders matched '{normalized_query}'."

    return True, f"Found {len(matches)} result(s) for '{normalized_query}':\n" + "\n".join(matches)


def _is_path_within(candidate_path: str, root_path: str) -> bool:
    try:
        normalized_candidate = os.path.abspath(candidate_path)
        normalized_root = os.path.abspath(root_path)
        return os.path.commonpath([normalized_candidate, normalized_root]) == normalized_root
    except (ValueError, OSError):
        return False


def _expand_user_path(path_value: str) -> str:
    expanded = os.path.expandvars(str(path_value or "").strip())
    if expanded == "~":
        return os.path.expanduser("~")
    if expanded.startswith("~/") or expanded.startswith("~\\"):
        return os.path.join(os.path.expanduser("~"), expanded[2:])
    return os.path.expanduser(expanded)


def _resolve_safe_local_write_target_path(path_value: str) -> Tuple[Optional[str], Optional[str]]:
    normalized_input = str(path_value or "").strip().strip("\"'")
    if not normalized_input:
        return None, "Write file path is required."

    expanded_path = _expand_user_path(normalized_input)
    if not os.path.isabs(expanded_path):
        expanded_path = os.path.join(str(ROOT_DIR.parent), expanded_path)

    try:
        normalized_path = os.path.abspath(expanded_path)
    except OSError as exception:
        return None, f"Invalid write target path: {exception}"

    if not os.path.basename(normalized_path):
        return None, f"Write target must include a file name: {normalized_path}"

    blocked_roots: List[str] = []
    if sys.platform.startswith("win"):
        for env_name in ("WINDIR", "ProgramFiles", "ProgramFiles(x86)", "ProgramData"):
            env_value = os.environ.get(env_name, "").strip()
            if env_value:
                blocked_roots.append(env_value)
    else:
        blocked_roots.extend(("/etc", "/usr", "/bin", "/sbin", "/var/lib"))

    for blocked_root in blocked_roots:
        if blocked_root and _is_path_within(normalized_path, blocked_root):
            return None, f"Refusing to write under protected system path: {normalized_path}"

    path_parts = {part.lower() for part in Path(normalized_path).parts if part}
    if ".git" in path_parts:
        return None, f"Refusing to write inside git metadata: {normalized_path}"

    return normalized_path, None


def _load_app_settings_payload() -> Dict[str, Any]:
    try:
        if not APP_SETTINGS_PATH.exists():
            return {}
        payload = json.loads(APP_SETTINGS_PATH.read_text(encoding="utf-8"))
        return payload if isinstance(payload, dict) else {}
    except Exception:
        logging.exception("[Settings] Failed to load app settings for file generation policy")
        return {}


def _coerce_bool(value: Any, default: bool) -> bool:
    if value is None:
        return default
    if isinstance(value, bool):
        return value
    if isinstance(value, (int, float)):
        return bool(value)

    lowered = str(value).strip().lower()
    if lowered in {"1", "true", "yes", "y", "on"}:
        return True
    if lowered in {"0", "false", "no", "n", "off"}:
        return False
    return default


def _load_file_generation_permissions() -> Dict[str, bool]:
    settings_payload = _load_app_settings_payload()
    raw_permissions = settings_payload.get("fileGenerationPermissions", {})
    if not isinstance(raw_permissions, dict):
        raw_permissions = {}

    return {
        "enabled": _coerce_bool(raw_permissions.get("enabled"), DEFAULT_FILE_GENERATION_PERMISSIONS["enabled"]),
        "allowOverwriteExistingFiles": _coerce_bool(
            raw_permissions.get("allowOverwriteExistingFiles"),
            DEFAULT_FILE_GENERATION_PERMISSIONS["allowOverwriteExistingFiles"],
        ),
        "allowMultiFileGeneration": _coerce_bool(
            raw_permissions.get("allowMultiFileGeneration"),
            DEFAULT_FILE_GENERATION_PERMISSIONS["allowMultiFileGeneration"],
        ),
    }


def _build_file_generation_policy_system_message() -> str:
    permissions = _load_file_generation_permissions()
    statements: List[str] = []

    if permissions["enabled"]:
        statements.append("a single new file with a clear path may be materialized directly")
    else:
        statements.append("direct file generation is disabled, so every file materialization requires confirmation first")

    if permissions["allowOverwriteExistingFiles"]:
        statements.append("existing files may be overwritten directly when the path is explicit")
    else:
        statements.append("overwriting an existing file requires confirmation")

    if permissions["allowMultiFileGeneration"]:
        statements.append("multiple files may be materialized in one reply when every path is explicit")
    else:
        statements.append("multiple files in one reply require confirmation")

    return (
        "File generation policy: "
        + "; ".join(statements)
        + ". Always keep WRITEFILE headers exact: path first, editor hint second, raw file content inside the block."
    )


def _normalize_editor_hint(editor_hint: str) -> str:
    raw_value = str(editor_hint or "").strip()
    lowered = raw_value.lower()
    if not lowered or lowered == "auto":
        return "auto"
    if _looks_like_editor_target_path(raw_value):
        return raw_value
    if lowered in {"vscode", "vs code", "visual studio code"}:
        return "vscode"
    if lowered in {"cursor", "cursor editor"}:
        return "cursor"
    if lowered in {"androidstudio", "android studio", "studio"}:
        return "androidstudio"
    return lowered


def _looks_like_editor_target_path(value: str) -> bool:
    raw_value = str(value or "").strip()
    if not raw_value:
        return False

    lowered = raw_value.lower()
    return (
        "\\" in raw_value
        or "/" in raw_value
        or lowered.endswith((".exe", ".cmd", ".bat", ".app"))
    )


def _load_preferred_code_editor_setting() -> str:
    try:
        if not APP_SETTINGS_PATH.exists():
            return "auto"
        data = json.loads(APP_SETTINGS_PATH.read_text(encoding="utf-8"))
    except Exception:
        return "auto"

    return str(data.get("preferredCodeEditor", "auto") or "auto").strip() or "auto"


def _load_preferred_code_editor_hint() -> str:
    return _normalize_editor_hint(_load_preferred_code_editor_setting())


def _infer_editor_family(editor_hint: str) -> str:
    normalized_hint = _normalize_editor_hint(editor_hint)
    if normalized_hint in {"auto", "cursor", "vscode", "androidstudio"}:
        return normalized_hint

    lowered = normalized_hint.lower()
    if "cursor" in lowered:
        return "cursor"
    if any(token in lowered for token in ("code.exe", "code.cmd", "\\code", "/code", "visual studio code", "vscode")):
        return "vscode"
    if "studio" in lowered:
        return "androidstudio"
    return lowered


def _append_editor_command_candidates(candidates: List[List[str]], editor_name: str, normalized_path: str) -> None:
    if not editor_name:
        return

    if _looks_like_editor_target_path(editor_name):
        candidates.append([editor_name, normalized_path])
        return

    if editor_name == "cursor":
        candidates.extend(
            [
                ["cursor", normalized_path],
                ["cursor.exe", normalized_path],
                ["Cursor.exe", normalized_path],
            ]
        )
        return

    if editor_name == "vscode":
        candidates.extend(
            [
                ["code", normalized_path],
                ["code.cmd", normalized_path],
                ["Code.exe", normalized_path],
            ]
        )
        return

    if editor_name == "androidstudio":
        candidates.extend(
            [
                ["studio64.exe", normalized_path],
                ["studio.exe", normalized_path],
                ["android-studio", normalized_path],
            ]
        )
        return

    candidates.append([editor_name, normalized_path])


def _build_editor_command_candidates(path_value: str, editor_hint: str) -> List[List[str]]:
    normalized_path = str(path_value or "").strip()
    lowered_path = normalized_path.lower()
    looks_like_android_project_file = lowered_path.endswith((".kt", ".kts", ".java", ".gradle")) or "app\\src\\" in lowered_path or "app/src/" in lowered_path
    requested_hint = _normalize_editor_hint(editor_hint)
    configured_editor_setting = _load_preferred_code_editor_setting()
    configured_editor_hint = _normalize_editor_hint(configured_editor_setting)
    configured_editor_family = _infer_editor_family(configured_editor_hint)

    preferred_editors: List[str]
    if requested_hint != "auto":
        preferred_editors = []
        requested_family = _infer_editor_family(requested_hint)
        if (
            requested_hint in {"cursor", "vscode", "androidstudio"}
            and _looks_like_editor_target_path(configured_editor_hint)
            and requested_family == configured_editor_family
        ):
            preferred_editors.append(configured_editor_hint)
        preferred_editors.append(requested_hint)
    elif configured_editor_hint != "auto":
        preferred_editors = [configured_editor_hint]
        if _looks_like_editor_target_path(configured_editor_hint) and configured_editor_family in {"cursor", "vscode", "androidstudio"}:
            preferred_editors.append(configured_editor_family)
    elif looks_like_android_project_file:
        preferred_editors = ["androidstudio", "cursor", "vscode"]
    else:
        preferred_editors = ["cursor", "vscode", "androidstudio"]

    candidates: List[List[str]] = []
    for editor_name in preferred_editors:
        _append_editor_command_candidates(candidates, editor_name, normalized_path)

    unique_candidates: List[List[str]] = []
    seen = set()
    for command in candidates:
        signature = tuple(command)
        if signature in seen:
            continue
        seen.add(signature)
        unique_candidates.append(command)

    return unique_candidates


def _open_file_with_default_editor(path_value: str) -> Tuple[bool, str]:
    try:
        normalized_path = str(path_value or "").strip()
        if sys.platform.startswith("win"):
            os.startfile(normalized_path)  # type: ignore[attr-defined]
        elif sys.platform == "darwin":
            subprocess.Popen(["open", normalized_path], shell=False)
        else:
            subprocess.Popen(["xdg-open", normalized_path], shell=False)
        return True, f"Saved file and opened it with the default editor: {normalized_path}"
    except Exception as exception:
        logging.exception("[WriteFile] Failed to open saved file with default editor")
        return False, str(exception)


def _log_write_file_result(
    normalized_path: str,
    *,
    requested_editor: str,
    open_requested: bool,
    open_succeeded: bool,
    failure_reason: str = "",
) -> None:
    logging.info(
        "[WriteFile] path=%s editor=%s open_requested=%s open_succeeded=%s failure=%s",
        normalized_path,
        requested_editor or "auto",
        open_requested,
        open_succeeded,
        failure_reason or "-",
    )


def _read_text_preserve_newlines(path_value: str) -> str:
    with open(path_value, "r", encoding="utf-8", newline="") as handle:
        return handle.read()


def _create_write_file_command_payload(
    path_value: str,
    content: str,
    *,
    editor: str,
    open_in_editor: bool,
    overwrite: bool,
) -> Dict[str, Any]:
    return {
        "path": str(path_value or "").strip(),
        "content": str(content or ""),
        "editor": _normalize_editor_hint(editor),
        "open_in_editor": bool(open_in_editor),
        "overwrite": bool(overwrite),
    }


def _create_write_file_command(payload: Dict[str, Any]):
    command_payload = _create_write_file_command_payload(
        payload.get("path", ""),
        payload.get("content", ""),
        editor=str(payload.get("editor", "auto") or "auto"),
        open_in_editor=bool(payload.get("open_in_editor", True)),
        overwrite=bool(payload.get("overwrite", True)),
    )

    async def write_file_handler(
        _value: str,
        device_id: Optional[str] = None,
        requested_by: Optional[str] = None,
        thread_id: Optional[str] = None,
        *,
        _payload: Dict[str, Any] = command_payload,
    ) -> Tuple[bool, str]:
        return await write_file(
            _payload,
            device_id=device_id,
            requested_by=requested_by,
            thread_id=thread_id,
        )

    return ("write_file", command_payload["path"], write_file_handler, command_payload)


def _extract_requested_file_path(user_message: str) -> str:
    text = str(user_message or "")
    if not text:
        return ""

    patterns = (
        re.compile(r"`([^`\r\n]+\.[A-Za-z0-9_+-]+)`"),
        re.compile(r"([A-Za-z]:[\\/][^\s\"'`<>|?*]+\.[A-Za-z0-9_+-]+)"),
        re.compile(r"((?:[A-Za-z0-9_.\-]+[\\/])*[A-Za-z0-9_.\-]+\.[A-Za-z0-9_+-]+)"),
    )

    for pattern in patterns:
        for match in pattern.finditer(text):
            candidate = str(match.group(1) or "").strip().strip("\"'`<>[](){}，。！？,.;；：:")
            if not candidate:
                continue
            lowered = candidate.lower()
            if lowered.startswith(("http://", "https://")):
                continue
            return candidate.replace("\\\\", "\\")

    return ""


def _infer_requested_editor_hint_from_text(text: str) -> str:
    lowered = str(text or "").strip().lower()
    if "cursor" in lowered:
        return "cursor"
    if "vs code" in lowered or "vscode" in lowered or "visual studio code" in lowered:
        return "vscode"
    if "android studio" in lowered or "androidstudio" in lowered:
        return "androidstudio"
    return "auto"


def _extract_first_fenced_code_block_parts(response_text: str) -> Tuple[str, str]:
    match = re.search(r"```([^\n`]*)\n(.*?)```", str(response_text or ""), re.DOTALL)
    if not match:
        return "", ""

    language_hint = str(match.group(1) or "").strip().lower()
    code_block = _normalize_write_file_content(match.group(0))
    return code_block, language_hint


def _extract_first_fenced_code_block(response_text: str) -> str:
    code_block, _language_hint = _extract_first_fenced_code_block_parts(response_text)
    return code_block


def _infer_extension_from_context(user_message: str, language_hint: str) -> str:
    normalized_hint = str(language_hint or "").strip().lower()
    normalized_message = str(user_message or "").strip().lower()
    alias_to_extension = {
        "py": "py",
        "python": "py",
        "c#": "cs",
        "csharp": "cs",
        "cs": "cs",
        "java": "java",
        "kotlin": "kt",
        "kt": "kt",
        "kts": "kts",
        "javascript": "js",
        "js": "js",
        "typescript": "ts",
        "ts": "ts",
        "tsx": "tsx",
        "jsx": "jsx",
        "go": "go",
        "golang": "go",
        "rust": "rs",
        "rs": "rs",
        "cpp": "cpp",
        "c++": "cpp",
        "cc": "cpp",
        "c": "c",
        "swift": "swift",
        "html": "html",
        "css": "css",
        "scss": "scss",
        "json": "json",
        "yaml": "yaml",
        "yml": "yml",
        "xml": "xml",
        "sql": "sql",
        "bash": "sh",
        "shell": "sh",
        "sh": "sh",
        "powershell": "ps1",
        "ps1": "ps1",
    }

    if normalized_hint in alias_to_extension:
        return alias_to_extension[normalized_hint]

    message_keywords_to_extension = (
        ("python", "py"),
        ("c#", "cs"),
        ("csharp", "cs"),
        ("kotlin", "kt"),
        ("java", "java"),
        ("typescript", "ts"),
        ("javascript", "js"),
        ("rust", "rs"),
        ("golang", "go"),
        ("go ", "go"),
        ("swift", "swift"),
        ("html", "html"),
        ("css", "css"),
        ("json", "json"),
        ("yaml", "yaml"),
        ("xml", "xml"),
        ("sql", "sql"),
        ("bash", "sh"),
        ("shell", "sh"),
        ("powershell", "ps1"),
    )

    for keyword, extension in message_keywords_to_extension:
        if keyword in normalized_message:
            return extension

    return "txt"


def _build_default_file_name(extension: str) -> str:
    normalized_extension = str(extension or "").strip().lower()
    if not normalized_extension:
        normalized_extension = "txt"

    defaults = {
        "py": "main.py",
        "cs": "Program.cs",
        "java": "Main.java",
        "kt": "Main.kt",
        "kts": "main.kts",
        "js": "main.js",
        "ts": "main.ts",
        "tsx": "main.tsx",
        "jsx": "main.jsx",
        "go": "main.go",
        "rs": "main.rs",
        "cpp": "main.cpp",
        "c": "main.c",
        "swift": "main.swift",
        "html": "index.html",
        "css": "styles.css",
        "scss": "styles.scss",
        "json": "data.json",
        "yaml": "data.yaml",
        "yml": "data.yml",
        "xml": "layout.xml",
        "sql": "query.sql",
        "sh": "main.sh",
        "ps1": "main.ps1",
        "txt": "main.txt",
    }
    return defaults.get(normalized_extension, f"main.{normalized_extension}")


def _resolve_requested_or_default_file_path(user_message: str, response_text: str) -> str:
    requested_path = _extract_requested_file_path(user_message)
    if requested_path:
        return requested_path

    code_content, language_hint = _extract_first_fenced_code_block_parts(response_text)
    if not code_content.strip():
        return ""

    extension = _infer_extension_from_context(user_message, language_hint)
    return _build_default_file_name(extension)


def _prepend_file_materialization_note(visible_response: str, note: str) -> str:
    normalized_note = str(note or "").strip()
    normalized_response = sanitize_model_response(visible_response) or ""
    if not normalized_note:
        return normalized_response or "……"
    if not normalized_response:
        return normalized_note
    if normalized_note in normalized_response:
        return normalized_response
    return f"{normalized_note}\n\n{normalized_response}"


def _synthesize_write_file_command_from_response(user_message: str, response_text: str):
    requested_path = _resolve_requested_or_default_file_path(user_message, response_text)
    code_content = _extract_first_fenced_code_block(response_text)
    if not code_content.strip():
        return None
    if not requested_path:
        return None

    payload = _create_write_file_command_payload(
        requested_path,
        code_content,
        editor=_infer_requested_editor_hint_from_text(user_message),
        open_in_editor=True,
        overwrite=True,
    )
    return _create_write_file_command(payload)


async def _ensure_file_request_materialization_response(
    user_message: str,
    response_text: str,
    model_id: Optional[str],
    thread_id: Optional[str],
    user_id: Optional[str],
    turn_context: Dict[str, Any],
) -> Tuple[str, List[Tuple[Any, ...]], Optional[Any], Optional[str], bool]:
    clean_response, parsed_commands = parse_commands(response_text)
    visible_response = clean_response or "……"
    materialization_requested = looks_like_code_file_request(user_message) or looks_like_program_creation_request(user_message)
    if turn_context.get("mode") != "coding" or not materialization_requested:
        return visible_response, parsed_commands, None, None, False

    if any(command[0] == "write_file" for command in parsed_commands):
        return visible_response, parsed_commands, None, None, False

    synthesized_command = _synthesize_write_file_command_from_response(user_message, response_text)
    if synthesized_command is not None:
        synthesized_response = _prepend_file_materialization_note(
            visible_response,
            "已根据上面的代码补成真实文件，并会按当前编辑器设置打开。",
        )
        return synthesized_response, [*parsed_commands, synthesized_command], None, None, True

    repair_messages = list(turn_context.get("extra_system_messages") or [])
    repair_messages.append(
        "Repair instruction: the user requested a real editable file in coding mode. "
        "Reply with a [WRITEFILE:path|editor=...|open=true|overwrite=true] block for the requested file. "
        "Do not merely describe the code."
    )

    repaired_response, repair_error, repair_profile, repair_error_code = await chat_with_ai(
        user_message,
        model_id=model_id,
        thread_id=thread_id,
        user_id=user_id,
        extra_system_messages=repair_messages,
        requested_mode=turn_context.get("mode"),
    )
    if repair_error:
        failure_response = _prepend_file_materialization_note(
            visible_response,
            "这次还没有生成真实文件，我没有把文件假装成已经创建成功。",
        )
        return failure_response, parsed_commands, repair_profile, repair_error_code, False

    repaired_clean_response, repaired_commands = parse_commands(repaired_response)
    repaired_visible_response = _prepend_file_materialization_note(
        repaired_clean_response or "……",
        "已补成真实文件，并准备写入你当前选定的编辑器。",
    )
    if any(command[0] == "write_file" for command in repaired_commands):
        return repaired_visible_response, repaired_commands, repair_profile, repair_error_code, True

    synthesized_repair_command = _synthesize_write_file_command_from_response(user_message, repaired_response)
    if synthesized_repair_command is not None:
        return repaired_visible_response, [*repaired_commands, synthesized_repair_command], repair_profile, repair_error_code, True

    failure_response = _prepend_file_materialization_note(
        repaired_clean_response or visible_response,
        "这次还没有生成真实文件，我不会把它当作已经落盘成功。",
    )
    return failure_response, repaired_commands, repair_profile, repair_error_code, False


async def _write_file_local(payload: Dict[str, Any]) -> Tuple[bool, str]:
    requested_path = str(payload.get("path", "") or "").strip()
    normalized_path, path_error = _resolve_safe_local_write_target_path(requested_path)
    if path_error or not normalized_path:
        logging.warning("[WriteFile] Rejected invalid path. requested=%s error=%s", requested_path, path_error)
        return False, path_error or "Write target path is invalid."

    overwrite = bool(payload.get("overwrite", True))
    if os.path.exists(normalized_path) and not overwrite:
        logging.warning("[WriteFile] Refused overwrite for existing file. path=%s", normalized_path)
        return False, f"File already exists and overwrite=false: {normalized_path}"

    try:
        os.makedirs(os.path.dirname(normalized_path) or ".", exist_ok=True)
        with open(normalized_path, "w", encoding="utf-8", newline="") as handle:
            handle.write(str(payload.get("content", "") or ""))
    except Exception as exception:
        logging.exception("[WriteFile] Failed to save file")
        return False, str(exception)

    expected_content = str(payload.get("content", "") or "")
    try:
        verified_content = _read_text_preserve_newlines(normalized_path)
    except Exception as exception:
        logging.exception("[WriteFile] Verified readback failed")
        return False, f"Saved file but verified readback failed: {exception}"

    if verified_content != expected_content:
        logging.warning("[WriteFile] Verified readback mismatch. path=%s", normalized_path)
        return False, f"Saved file but verified readback mismatched: {normalized_path}"

    saved_message = f"Saved file: {normalized_path}; verified readback ({len(verified_content)} chars)"
    if not bool(payload.get("open_in_editor", True)):
        _log_write_file_result(
            normalized_path,
            requested_editor=_normalize_editor_hint(str(payload.get("editor", "auto") or "auto")),
            open_requested=False,
            open_succeeded=False,
        )
        return True, saved_message

    requested_editor = _normalize_editor_hint(str(payload.get("editor", "auto") or "auto"))
    configured_editor = _load_preferred_code_editor_hint() if requested_editor == "auto" else requested_editor
    has_pinned_editor_selection = configured_editor != "auto"

    for editor_command in _build_editor_command_candidates(normalized_path, str(payload.get("editor", "auto") or "auto")):
        try:
            subprocess.Popen(editor_command, shell=False)
            _log_write_file_result(
                normalized_path,
                requested_editor=requested_editor,
                open_requested=True,
                open_succeeded=True,
            )
            return True, f"{saved_message}; opened in editor via: {editor_command[0]}"
        except FileNotFoundError:
            continue
        except Exception:
            logging.exception("[WriteFile] Failed to open saved file in requested editor candidate")
            continue

    if has_pinned_editor_selection:
        _log_write_file_result(
            normalized_path,
            requested_editor=configured_editor,
            open_requested=True,
            open_succeeded=False,
            failure_reason=f"preferred editor '{configured_editor}' was not available",
        )
        return True, f"{saved_message}; preferred editor '{configured_editor}' was not available for auto-open"

    opened, open_output = _open_file_with_default_editor(normalized_path)
    if opened:
        _log_write_file_result(
            normalized_path,
            requested_editor=requested_editor,
            open_requested=True,
            open_succeeded=True,
        )
        return True, open_output

    _log_write_file_result(
        normalized_path,
        requested_editor=requested_editor,
        open_requested=True,
        open_succeeded=False,
        failure_reason=open_output,
    )
    return True, f"{saved_message}; editor auto-open failed: {open_output}"


async def queue_or_execute_action(
    action_type: str,
    value: str,
    local_handler,
    *,
    payload: Optional[Dict[str, Any]] = None,
    device_id: Optional[str] = None,
    requested_by: Optional[str] = None,
    thread_id: Optional[str] = None,
) -> Tuple[bool, str]:
    if is_executor_enabled():
        resolved_device_id = resolve_executor_device_id(device_id)
        if not resolved_device_id:
            return False, "Executor is enabled but executor_default_device_id is not configured."

        task = RUNTIME.enqueue_executor_task(
            device_id=resolved_device_id,
            action_type=action_type,
            value=value,
            payload=payload,
            requested_by=requested_by,
            thread_id=thread_id,
        )
        return build_executor_queue_result(task, action_type, value)

    return await local_handler(value)


async def execute_command(
    command: str,
    device_id: Optional[str] = None,
    requested_by: Optional[str] = None,
    thread_id: Optional[str] = None,
) -> Tuple[bool, str]:
    """Execute a shell command locally or queue it for the configured remote executor."""
    return await queue_or_execute_action(
        "command",
        command,
        _execute_command_local,
        device_id=device_id,
        requested_by=requested_by,
        thread_id=thread_id,
    )


async def open_application(
    app_name: str,
    device_id: Optional[str] = None,
    requested_by: Optional[str] = None,
    thread_id: Optional[str] = None,
) -> Tuple[bool, str]:
    """Open an application locally or queue it for the configured remote executor."""
    return await queue_or_execute_action(
        "open_application",
        app_name,
        _open_application_local,
        device_id=device_id,
        requested_by=requested_by,
        thread_id=thread_id,
    )


async def open_url(
    url: str,
    device_id: Optional[str] = None,
    requested_by: Optional[str] = None,
    thread_id: Optional[str] = None,
) -> Tuple[bool, str]:
    """Open a URL locally or queue it for the configured remote executor."""
    return await queue_or_execute_action(
        "open_url",
        url,
        _open_url_local,
        device_id=device_id,
        requested_by=requested_by,
        thread_id=thread_id,
    )


async def open_folder(
    path: str,
    device_id: Optional[str] = None,
    requested_by: Optional[str] = None,
    thread_id: Optional[str] = None,
) -> Tuple[bool, str]:
    """Open a folder locally or queue it for the configured remote executor."""
    return await queue_or_execute_action(
        "open_folder",
        path,
        _open_folder_local,
        device_id=device_id,
        requested_by=requested_by,
        thread_id=thread_id,
    )


async def search_files(
    query: str,
    device_id: Optional[str] = None,
    requested_by: Optional[str] = None,
    thread_id: Optional[str] = None,
) -> Tuple[bool, str]:
    """Search files locally or queue the action for the configured remote executor."""
    return await queue_or_execute_action(
        "search_files",
        query,
        _search_files_local,
        device_id=device_id,
        requested_by=requested_by,
        thread_id=thread_id,
    )


async def write_file(
    payload: Dict[str, Any],
    device_id: Optional[str] = None,
    requested_by: Optional[str] = None,
    thread_id: Optional[str] = None,
) -> Tuple[bool, str]:
    """Write a code/text file locally or queue the action for the configured remote executor."""
    normalized_payload = {
        "path": str(payload.get("path", "") or "").strip(),
        "content": str(payload.get("content", "") or ""),
        "editor": str(payload.get("editor", "auto") or "auto").strip() or "auto",
        "open_in_editor": bool(payload.get("open_in_editor", True)),
        "overwrite": bool(payload.get("overwrite", True)),
    }

    async def _local_handler(_ignored_path: str) -> Tuple[bool, str]:
        return await _write_file_local(normalized_payload)

    return await queue_or_execute_action(
        "write_file",
        normalized_payload["path"],
        _local_handler,
        payload=normalized_payload,
        device_id=device_id,
        requested_by=requested_by,
        thread_id=thread_id,
    )


def extract_tagged_commands(text: str, tag: str, handler):
    pattern = re.compile(rf"\[{tag}:(.*?)\]", re.IGNORECASE | re.DOTALL)
    results = []
    cleaned_text = text

    while True:
        match = pattern.search(cleaned_text)
        if not match:
            break

        value = match.group(1).strip()
        results.append((tag.lower(), value, handler))
        cleaned_text = cleaned_text[: match.start()] + cleaned_text[match.end() :]

    return cleaned_text, results


def _parse_write_file_boolean(value: Optional[str], default: bool) -> bool:
    if value is None:
        return default

    lowered = str(value or "").strip().lower()
    if not lowered:
        return default
    if lowered in {"1", "true", "yes", "y", "on"}:
        return True
    if lowered in {"0", "false", "no", "n", "off"}:
        return False
    return default


def _normalize_write_file_content(content: str) -> str:
    normalized_content = str(content or "")
    if normalized_content.startswith("\r\n"):
        normalized_content = normalized_content[2:]
    elif normalized_content.startswith("\n"):
        normalized_content = normalized_content[1:]

    stripped = normalized_content.strip()
    fenced_match = re.fullmatch(r"```[^\n]*\n(.*)\n```", stripped, re.DOTALL)
    if fenced_match:
        return fenced_match.group(1)

    return normalized_content


def _parse_write_file_header(header_text: str) -> Optional[Dict[str, Any]]:
    header = str(header_text or "").strip()
    if not header:
        return None

    segments = [segment.strip() for segment in header.split("|") if segment.strip()]
    if not segments:
        return None

    path_value = segments[0]
    options: Dict[str, str] = {}
    for segment in segments[1:]:
        if "=" in segment:
            key, raw_value = segment.split("=", 1)
            options[key.strip().lower()] = raw_value.strip()
        else:
            options[segment.strip().lower()] = "true"

    editor_hint = str(options.get("editor", "auto") or "auto").strip() or "auto"
    open_in_editor = _parse_write_file_boolean(options.get("open"), True)
    overwrite = _parse_write_file_boolean(options.get("overwrite"), True)
    return {
        "path": path_value,
        "editor": editor_hint,
        "open_in_editor": open_in_editor,
        "overwrite": overwrite,
    }


def extract_write_file_commands(text: str):
    pattern = re.compile(r"\[WRITEFILE:(.*?)\](.*?)\[/WRITEFILE\]", re.IGNORECASE | re.DOTALL)
    results = []
    source_text = text or ""
    cleaned_parts: List[str] = []
    last_end = 0

    for match in pattern.finditer(source_text):
        cleaned_parts.append(source_text[last_end : match.start()])
        header_payload = _parse_write_file_header(match.group(1))
        if not header_payload:
            cleaned_parts.append(match.group(0))
            last_end = match.end()
            continue

        content = _normalize_write_file_content(match.group(2))
        command_payload = _create_write_file_command_payload(
            header_payload["path"],
            content,
            editor=header_payload["editor"],
            open_in_editor=header_payload["open_in_editor"],
            overwrite=header_payload["overwrite"],
        )

        results.append(_create_write_file_command(command_payload))
        last_end = match.end()

    cleaned_parts.append(source_text[last_end:])
    return "".join(cleaned_parts), results


def parse_commands(text: str):
    """解析模型回复中的 [CMD:...]、[OPEN:...]、[WRITEFILE:...] 等标签；返回净文本与待执行协程列表。"""
    remaining = text or ""
    results = []

    remaining, parsed = extract_write_file_commands(remaining)
    results.extend(parsed)
    remaining, parsed = extract_tagged_commands(remaining, "CMD", execute_command)
    results.extend(parsed)
    remaining, parsed = extract_tagged_commands(remaining, "OPEN", open_application)
    results.extend(parsed)
    remaining, parsed = extract_tagged_commands(remaining, "URL", open_url)
    results.extend(parsed)
    remaining, parsed = extract_tagged_commands(remaining, "FOLDER", open_folder)
    results.extend(parsed)
    remaining, parsed = extract_tagged_commands(remaining, "SEARCH", search_files)
    results.extend(parsed)

    return sanitize_model_response(remaining), results


def is_queued_action_output(output: str) -> bool:
    return str(output or "").strip().lower().startswith("queued ")


def _normalize_tool_action_type(command_type: str) -> str:
    normalized_type = str(command_type or "").strip().lower()
    if normalized_type in {"open_application"}:
        return "open"
    if normalized_type in {"open_url"}:
        return "url"
    if normalized_type in {"open_folder"}:
        return "folder"
    if normalized_type in {"search_files"}:
        return "search"
    if normalized_type in {"writefile"}:
        return "write_file"
    return normalized_type


def _evaluate_write_file_materialization(
    command_meta: Dict[str, Any],
    total_write_file_commands: int,
) -> Dict[str, Any]:
    requested_path = str(command_meta.get("path", "") or "").strip()
    normalized_path, path_error = _resolve_safe_local_write_target_path(requested_path)
    if path_error or not normalized_path:
        return {
            "blocked": True,
            "output": f"File generation needs a clearer target path before it can continue: {path_error or requested_path}",
            "normalized_path": requested_path,
        }

    command_meta["path"] = normalized_path
    permissions = _load_file_generation_permissions()
    file_exists = os.path.exists(normalized_path)
    reasons: List[str] = []

    if not permissions["enabled"]:
        reasons.append("direct file generation is disabled")

    if total_write_file_commands > 1 and not permissions["allowMultiFileGeneration"]:
        reasons.append(f"multiple file generation requires confirmation ({total_write_file_commands} files)")

    if file_exists and not permissions["allowOverwriteExistingFiles"]:
        reasons.append("overwrite requires confirmation for existing files")

    if not reasons:
        return {
            "requires_confirmation": False,
            "normalized_path": normalized_path,
        }

    return {
        "requires_confirmation": True,
        "normalized_path": normalized_path,
        "output": "; ".join(reasons) + f": {normalized_path}",
        "summary": f"write_file {normalized_path}",
        "payload": dict(command_meta),
    }


async def execute_parsed_commands(results, mode: Optional[str] = None, thread_id: Optional[str] = None):
    """Execute parsed commands with mode-aware risk controls and collect results."""
    command_results = []
    normalized_mode = normalize_session_mode(mode)
    total_write_file_commands = sum(
        1
        for item in results
        if _normalize_tool_action_type(item[0] if len(item) >= 1 else "") == "write_file"
    )

    for item in results:
        if len(item) >= 4:
            cmd_type, cmd_value, handler, command_meta = item[0], item[1], item[2], item[3]
        else:
            cmd_type, cmd_value, handler = item
            command_meta = {}

        policy = classify_tool_action(cmd_type, cmd_value, normalized_mode)
        normalized_cmd_type = _normalize_tool_action_type(cmd_type)
        result_payload: Dict[str, Any] = {
            "type": cmd_type,
            "value": cmd_value,
            "mode": normalized_mode,
            "risk": policy.get("risk", ""),
            "strategy": policy.get("strategy", ""),
            "requires_confirmation": bool(policy.get("requires_confirmation", False)),
            "queued": False,
            "executed": False,
        }
        if isinstance(command_meta, dict):
            for field_name in ("path", "content", "editor", "open_in_editor", "overwrite"):
                if field_name in command_meta:
                    result_payload[field_name] = command_meta.get(field_name)

        if normalized_cmd_type == "write_file" and policy.get("allow_direct", False):
            write_file_policy = _evaluate_write_file_materialization(command_meta, total_write_file_commands)
            normalized_path = str(write_file_policy.get("normalized_path", "") or "").strip()
            if normalized_path:
                cmd_value = normalized_path
                result_payload["value"] = normalized_path
                result_payload["path"] = normalized_path

            if write_file_policy.get("blocked", False):
                result_payload.update(
                    {
                        "success": False,
                        "approved": False,
                        "executed": False,
                        "queued": False,
                        "requires_confirmation": False,
                        "output": write_file_policy.get("output", "File generation was blocked."),
                    }
                )
                command_results.append(result_payload)
                continue

            if write_file_policy.get("requires_confirmation", False):
                confirmation = create_pending_command_confirmation(
                    str(write_file_policy.get("summary", "") or f"write_file {cmd_value}"),
                    action_type="write_file",
                    payload=dict(write_file_policy.get("payload", {}) or command_meta),
                )
                result_payload.update(
                    {
                        "success": True,
                        "approved": False,
                        "executed": False,
                        "queued": False,
                        "requires_confirmation": True,
                        "request_id": confirmation.request_id,
                        "expires_at_unix": confirmation.expires_at_unix,
                        "output": write_file_policy.get("output", "File generation requires confirmation."),
                    }
                )
                command_results.append(result_payload)
                continue

        if not policy.get("allow_direct", False):
            if result_payload["requires_confirmation"] and str(cmd_type or "").strip().lower() == "cmd":
                confirmation = create_pending_command_confirmation(cmd_value)
                result_payload.update(
                    {
                        "success": True,
                        "approved": False,
                        "executed": False,
                        "request_id": confirmation.request_id,
                        "expires_at_unix": confirmation.expires_at_unix,
                        "queued": False,
                        "output": "命令已进入确认队列，确认后才会执行。",
                    }
                )
            else:
                result_payload.update(
                    {
                        "success": False,
                        "approved": False,
                        "executed": False,
                        "queued": False,
                        "output": str(policy.get("reason", "") or "该动作被当前模式或风险策略拦截。"),
                    }
                )
            command_results.append(result_payload)
            continue

        try:
            success, output = await handler(
                cmd_value,
                requested_by=f"mode:{normalized_mode}",
                thread_id=thread_id,
            )
        except Exception as exception:
            success, output = False, str(exception)

        queued = success and is_queued_action_output(output)
        result_payload.update(
            {
                "success": success,
                "approved": True,
                "executed": bool(success and not queued),
                "queued": queued,
                "output": output,
            }
        )
        command_results.append(result_payload)

    return command_results


def mark_turn_session(thread_id: str, mode: str) -> None:
    current_state = get_control_panel_state()
    RUNTIME.mark_current_session(
        thread_id,
        mode=mode,
        avatar_preset_id=current_state.get("current_avatar_preset_id") or get_current_avatar_preset_id(),
        character_profile_id=current_state.get("current_character_profile_id") or get_current_character_profile_id(),
        task_profile_id=current_state.get("current_task_profile_id") or get_current_task_profile_id(),
        bundle_id=current_state.get("current_bundle_id") or get_current_bundle_id(),
        voice_profile_id=current_state.get("current_voice_profile_id") or get_current_voice_profile_id(),
        session_model_overrides=get_session_model_overrides(thread_id),
    )


def resolve_chat_light_workflow_handler(action_type: str):
    normalized_type = str(action_type or "").strip().lower()
    if normalized_type == "open":
        return open_application
    if normalized_type == "url":
        return open_url
    if normalized_type == "folder":
        return open_folder
    if normalized_type == "search":
        return search_files
    return None


def build_chat_light_workflow_response(
    command_results: List[Dict[str, Any]],
    route_strategy: Optional[str] = None,
) -> str:
    if not command_results:
        return "我这边没有识别到可以直接执行的轻量桌面动作。"

    if str(route_strategy or "").strip().lower() == "coding_safe_action_workflow":
        summaries: List[str] = []
        for command in command_results:
            command_type = str(command.get("type", "") or "").strip() or "action"
            value = str(command.get("value", "") or "").strip()
            if command.get("requires_confirmation", False):
                summaries.append(f"{command_type} {value} 需要你确认后再执行")
            else:
                summaries.append(f"{command_type} {value}")

        return "我来帮你处理这些桌面动作，具体结果以系统提示为准：" + "；".join(summaries) + "。"

    summaries: List[str] = []
    for command in command_results:
        command_type = str(command.get("type", "") or "").strip() or "action"
        value = str(command.get("value", "") or "").strip()
        if command.get("requires_confirmation", False):
            summaries.append(f"{command_type} {value} 需要你确认后再执行")
        elif command.get("queued", False):
            summaries.append(f"{command_type} {value} 已发给桌面端执行")
        elif command.get("success", False):
            summaries.append(f"{command_type} {value} 已处理")
        else:
            summaries.append(f"{command_type} {value} 这次没有成功")

    return "我先帮你处理这几个轻量动作：" + "；".join(summaries) + "。"


async def run_direct_chat_turn(
    user_message: str,
    model_id: Optional[str],
    thread_id: str,
    user_id: Optional[str],
    turn_context: Dict[str, Any],
    *,
    route_label: str,
    source_label: str,
) -> Tuple[Optional[Dict[str, Any]], Optional[str], int, Optional[str]]:
    effective_model_id = resolve_effective_turn_model_id(model_id, thread_id, turn_context)
    response, error, profile, error_code = await chat_with_ai(
        user_message,
        model_id=effective_model_id,
        thread_id=thread_id,
        user_id=user_id,
        extra_system_messages=turn_context.get("extra_system_messages"),
        requested_mode=turn_context.get("mode"),
    )
    if error:
        status = 503 if get_configuration_error(effective_model_id) == error else 500
        return None, error, status, error_code

    should_materialize_file = turn_context.get("mode") == "coding" and (
        looks_like_code_file_request(user_message) or
        looks_like_program_creation_request(user_message)
    )
    if should_materialize_file:
        visible_response, parsed_commands, repaired_profile, repaired_error_code, _repaired = await _ensure_file_request_materialization_response(
            user_message,
            response,
            effective_model_id,
            thread_id,
            user_id,
            turn_context,
        )
        if repaired_profile is not None:
            profile = repaired_profile
        if repaired_error_code is not None:
            error_code = repaired_error_code
    else:
        clean_response, parsed_commands = parse_commands(response)
        visible_response = clean_response or "……"

    resolved_model_id = profile.profile_id if profile else effective_model_id or DEFAULT_CHAT_PROFILE_ID
    persist_conversation_turn(
        resolved_model_id,
        thread_id,
        user_message,
        visible_response,
        user_id=user_id,
        model_id=resolved_model_id,
        source=source_label,
        metadata={
            "provider": profile.provider if profile else "",
            "route": route_label,
            "mode": turn_context.get("mode", "chat"),
            "route_strategy": turn_context.get("route_strategy", ""),
            "active_skills": turn_context.get("active_skills", []),
        },
    )
    command_results = (
        await execute_parsed_commands(
            parsed_commands,
            mode=turn_context.get("mode"),
            thread_id=thread_id,
        )
        if parsed_commands
        else []
    )
    return (
        {
            "response": visible_response,
            "commands": command_results,
            "model_id": resolved_model_id,
            "model_name": profile.name if profile else "",
            "thread_id": thread_id,
            "mode": turn_context.get("mode", "chat"),
            "active_skills": turn_context.get("active_skills", []),
            "route_strategy": turn_context.get("route_strategy", ""),
            "presentation": turn_context.get("presentation", {}),
        },
        None,
        200,
        None,
    )


async def run_chat_light_workflow_turn(
    user_message: str,
    model_id: Optional[str],
    thread_id: str,
    user_id: Optional[str],
    turn_context: Dict[str, Any],
    *,
    route_label: str,
    source_label: str,
) -> Tuple[Optional[Dict[str, Any]], Optional[str], int, Optional[str]]:
    inferred_actions = infer_chat_light_actions(user_message)
    parsed_commands = []
    for action in inferred_actions:
        handler = resolve_chat_light_workflow_handler(action.get("type", ""))
        if handler is None:
            continue
        parsed_commands.append((action.get("type", ""), action.get("value", ""), handler))

    if not parsed_commands:
        return await run_direct_chat_turn(
            user_message,
            model_id,
            thread_id,
            user_id,
            turn_context,
            route_label=route_label,
            source_label=source_label,
        )

    command_results = await execute_parsed_commands(
        parsed_commands,
        mode=turn_context.get("mode"),
        thread_id=thread_id,
    )
    visible_response = build_chat_light_workflow_response(
        command_results,
        route_strategy=turn_context.get("route_strategy"),
    )
    resolved_model_id = resolve_effective_turn_model_id(model_id, thread_id, turn_context)
    persist_conversation_turn(
        resolved_model_id,
        thread_id,
        user_message,
        visible_response,
        user_id=user_id,
        model_id=resolved_model_id,
        source=source_label,
        metadata={
            "route": route_label,
            "mode": turn_context.get("mode", "chat"),
            "route_strategy": turn_context.get("route_strategy", "chat_light_workflow"),
            "active_skills": turn_context.get("active_skills", []),
            "workflow_actions": inferred_actions,
        },
    )
    return (
        {
            "response": visible_response,
            "commands": command_results,
            "model_id": resolved_model_id,
            "model_name": "",
            "thread_id": thread_id,
            "mode": turn_context.get("mode", "chat"),
            "active_skills": turn_context.get("active_skills", []),
            "route_strategy": turn_context.get("route_strategy", "chat_light_workflow"),
            "presentation": turn_context.get("presentation", {}),
        },
        None,
        200,
        None,
    )


async def run_coding_agent_turn(
    user_message: str,
    model_id: Optional[str],
    thread_id: str,
    user_id: Optional[str],
    turn_context: Dict[str, Any],
    *,
    route_label: str,
    source_label: str,
) -> Tuple[Optional[Dict[str, Any]], Optional[str], int, Optional[str]]:
    effective_model_id = resolve_effective_turn_model_id(model_id, thread_id, turn_context)
    agent_status = get_agent_status(model_id=effective_model_id)
    if not agent_status.get("available", False):
        return None, agent_status.get("reason", "Experimental LangGraph agent is unavailable."), 503, "agent_unavailable"

    try:
        result = await AGENT_RUNTIME.run(
            user_message,
            model_id=effective_model_id,
            thread_id=thread_id,
            user_id=user_id,
        )
    except Exception as exception:
        logging.exception("[Agent] Coding turn failed")
        return None, str(exception), 500, "agent_runtime_error"

    assistant_response = sanitize_model_response(result.response) or "……"
    resolved_thread_id = ensure_runtime_thread_id(result.thread_id or thread_id)
    persist_conversation_turn(
        profile_id=result.model_id or effective_model_id or DEFAULT_CHAT_PROFILE_ID,
        thread_id=resolved_thread_id,
        user_message=user_message,
        assistant_message=assistant_response,
        user_id=user_id,
        model_id=result.model_id,
        source=source_label,
        metadata={
            "route": route_label,
            "mode": turn_context.get("mode", "coding"),
            "route_strategy": turn_context.get("route_strategy", "coding_runtime"),
            "active_skills": turn_context.get("active_skills", []),
            "agent_mode": "langgraph",
        },
    )
    return (
        {
            "response": assistant_response,
            "commands": result.commands,
            "model_id": result.model_id,
            "model_name": result.model_name,
            "thread_id": resolved_thread_id,
            "mode": turn_context.get("mode", "coding"),
            "active_skills": turn_context.get("active_skills", []),
            "route_strategy": turn_context.get("route_strategy", "coding_runtime"),
            "presentation": turn_context.get("presentation", {}),
            "agent_mode": "langgraph",
        },
        None,
        200,
        None,
    )


async def process_text_turn(
    user_message: str,
    model_id: Optional[str],
    thread_id: str,
    user_id: Optional[str],
    *,
    requested_mode: str,
    route_label: str,
    source_label: str,
) -> Tuple[Optional[Dict[str, Any]], Dict[str, Any], Optional[str], int, Optional[str]]:
    turn_context = build_turn_context(user_message, requested_mode)
    normalized_requested_mode = normalize_session_mode(requested_mode)
    if turn_context["mode"] != normalized_requested_mode:
        logging.info(
            "[Turn] Auto-switched session mode from %s to %s for message: %s",
            normalized_requested_mode,
            turn_context["mode"],
            str(user_message or "")[:120],
        )
        update_control_panel_state({"current_mode": turn_context["mode"]})
    mark_turn_session(thread_id, turn_context["mode"])

    if turn_context["route_strategy"] == "coding_runtime":
        payload, error, status, error_code = await run_coding_agent_turn(
            user_message,
            model_id,
            thread_id,
            user_id,
            turn_context,
            route_label=route_label,
            source_label=source_label,
        )
        if payload is not None:
            return payload, turn_context, None, status, error_code

        fallback_context = dict(turn_context)
        fallback_context["route_strategy"] = "coding_augmented_chat"
        fallback_context["extra_system_messages"] = list(turn_context.get("extra_system_messages", []))
        fallback_context["extra_system_messages"].append(
            "The coding runtime is unavailable right now. Continue in coding mode without live tool reasoning and be explicit about that limitation."
        )
        direct_payload, direct_error, direct_status, direct_error_code = await run_direct_chat_turn(
            user_message,
            model_id,
            thread_id,
            user_id,
            fallback_context,
            route_label=route_label,
            source_label=f"{source_label}_fallback",
        )
        if direct_payload is not None:
            direct_payload["runtime_fallback_reason"] = error or ""
            return direct_payload, fallback_context, None, direct_status, direct_error_code
        return None, fallback_context, direct_error or error, direct_status, direct_error_code or error_code

    if turn_context["route_strategy"] in {"chat_light_workflow", "coding_safe_action_workflow"}:
        payload, error, status, error_code = await run_chat_light_workflow_turn(
            user_message,
            model_id,
            thread_id,
            user_id,
            turn_context,
            route_label=route_label,
            source_label=f"{source_label}_workflow",
        )
        return payload, turn_context, error, status, error_code

    payload, error, status, error_code = await run_direct_chat_turn(
        user_message,
        model_id,
        thread_id,
        user_id,
        turn_context,
        route_label=route_label,
        source_label=source_label,
    )
    return payload, turn_context, error, status, error_code


async def read_uploaded_audio(
    request: RequestAdapter,
) -> Tuple[Optional[bytes], Optional[str], Optional[str], Optional[str], Optional[str], Optional[str], Dict[str, Any], Optional[str]]:
    try:
        reader = await request.multipart()
    except Exception as exception:
        return None, None, None, None, None, None, {}, f"Invalid multipart request: {exception}"

    audio_data: Optional[bytes] = None
    model_id: Optional[str] = None
    thread_id: Optional[str] = None
    user_id: Optional[str] = None
    stt_prompt: Optional[str] = None
    stt_purpose: Optional[str] = None
    extra_fields: Dict[str, Any] = {}

    while True:
        field = await reader.next()
        if field is None:
            if audio_data is None:
                return None, model_id, thread_id, user_id, stt_prompt, stt_purpose, extra_fields, "No audio data"
            return audio_data, model_id, thread_id, user_id, stt_prompt, stt_purpose, extra_fields, None

        if field.name == "file":
            audio_data = await field.read()
            continue

        if field.name in {"modelId", "model_id"}:
            model_id = (await field.text()).strip() or None
            continue

        if field.name in {"threadId", "thread_id"}:
            thread_id = (await field.text()).strip() or None
            continue

        if field.name in {"userId", "user_id"}:
            user_id = (await field.text()).strip() or None
            continue

        if field.name in {"sttPrompt", "stt_prompt", "initialPrompt", "initial_prompt"}:
            stt_prompt = (await field.text()).strip() or None
            continue

        if field.name in {"sttPurpose", "stt_purpose"}:
            stt_purpose = (await field.text()).strip().lower() or None
            continue

        extra_fields[field.name] = (await field.text()).strip()


def build_panel_bootstrap_payload(session_limit: int = 30, recent_limit: int = 6, message_limit: int = 80) -> Dict[str, Any]:
    state = ensure_active_session_state()
    current_session = get_active_session_summary()
    current_thread_id = str((current_session or {}).get("thread_id", state.get("current_thread_id", "")) or "").strip()
    if current_session is None and current_thread_id:
        current_session = RUNTIME.get_conversation_session(current_thread_id)

    sessions = RUNTIME.list_conversation_sessions(limit=session_limit, offset=0)
    recent_sessions = sessions[: max(1, recent_limit)]
    current_messages = RUNTIME.list_conversation_messages(current_thread_id, limit=message_limit) if current_thread_id else []
    routing = build_routing_state(current_thread_id)
    current_character_profile_id = get_current_character_profile_id(current_thread_id)
    current_role_skill_id = get_current_role_skill_id(current_thread_id)
    current_task_profile_id = get_current_task_profile_id(current_thread_id)
    current_bundle_id = get_current_bundle_id(current_thread_id)
    current_voice_profile_id = get_current_voice_profile_id(current_thread_id)
    current_avatar_preset_id = get_current_avatar_preset_id(current_thread_id)
    default_profile = CHAT_PROFILES.get(routing.get("default_chat_model_id", DEFAULT_CHAT_PROFILE_ID))
    default_agent_profile = CHAT_PROFILES.get(routing.get("default_agent_model_id", DEFAULT_AGENT_CHAT_PROFILE_ID))
    default_coding_profile = CHAT_PROFILES.get(routing.get("default_coding_model_id", DEFAULT_AGENT_CHAT_PROFILE_ID))
    runtime_snapshot = RUNTIME.capabilities_snapshot()

    return {
        "active_thread_id": current_thread_id,
        "current_mode": normalize_session_mode(state.get("current_mode")),
        "current_avatar_preset_id": current_avatar_preset_id,
        "current_character_profile_id": current_character_profile_id,
        "current_role_skill_id": current_role_skill_id,
        "current_task_profile_id": current_task_profile_id,
        "current_bundle_id": current_bundle_id,
        "current_voice_profile_id": current_voice_profile_id,
        "active_panel": str(state.get("active_panel", "conversation") or "conversation"),
        "selected_settings_section": str(state.get("selected_settings_section", "") or "").strip(),
        "expanded_task_id": str(state.get("expanded_task_id", "") or "").strip(),
        "current_session": current_session or {},
        "sessions": sessions,
        "recent_sessions": recent_sessions,
        "current_messages": current_messages,
        "default_model_id": routing.get("default_chat_model_id", DEFAULT_CHAT_PROFILE_ID),
        "default_model_name": default_profile.name if default_profile else "",
        "default_agent_model_id": routing.get("default_agent_model_id", DEFAULT_AGENT_CHAT_PROFILE_ID),
        "default_agent_model_name": default_agent_profile.name if default_agent_profile else "",
        "default_coding_model_id": routing.get("default_coding_model_id", DEFAULT_AGENT_CHAT_PROFILE_ID),
        "default_coding_model_name": default_coding_profile.name if default_coding_profile else "",
        "models": [serialize_chat_profile(profile) for profile in CHAT_PROFILES.values()],
        "avatar_presets": list_avatar_presets(),
        "voice_profiles": list_voice_profiles(),
        "character_profiles": list_character_profiles(),
        "role_skills": list_role_skills(),
        "task_profiles": list_task_profiles(),
        "bundles": list_bundle_profiles(),
        "routing": routing,
        "session_model_overrides": get_session_model_overrides(current_thread_id),
        "executor_devices": runtime_snapshot["executor"]["registered_devices"],
        "tts_runtime": runtime_snapshot["tts"],
        "integration_status": {
            "tts_provider": str(CONFIG.get("tts_provider", "") or "").strip(),
            "stt_provider": str(CONFIG.get("stt_provider", "") or "").strip(),
            "chat_model_count": len(CHAT_PROFILES),
            "executor_enabled": bool(runtime_snapshot["executor"]["enabled"]),
            "executor_default_device_id": str(runtime_snapshot["executor"]["default_device_id"] or "").strip(),
        },
        "applied_role_skill": serialize_role_skill(find_installed_role_skill(current_role_skill_id) or {}),
        "runtime": runtime_snapshot,
    }


def build_lightweight_panel_payload(state: Optional[Dict[str, Any]] = None) -> Dict[str, Any]:
    resolved_state = dict(state or get_control_panel_state())
    current_mode = normalize_session_mode(resolved_state.get("current_mode"))
    active_thread_id = str(resolved_state.get("current_thread_id", "") or "").strip()
    current_avatar_preset_id = str(resolved_state.get("current_avatar_preset_id", "") or "").strip()

    payload = {
        "active_thread_id": active_thread_id,
        "current_mode": current_mode,
        "current_avatar_preset_id": current_avatar_preset_id,
        "active_panel": str(resolved_state.get("active_panel", "conversation") or "conversation"),
        "selected_settings_section": str(resolved_state.get("selected_settings_section", "") or "").strip(),
        "expanded_task_id": str(resolved_state.get("expanded_task_id", "") or "").strip(),
    }

    if active_thread_id:
        payload["current_session"] = {
            "thread_id": active_thread_id,
            "mode": current_mode,
            "avatar_preset_id": current_avatar_preset_id,
        }

    return payload


def classify_control_intent(text: str) -> Dict[str, Any]:
    normalized = str(text or "").strip().lower()
    if not normalized:
        return {"handled": False, "reason": "empty"}

    if "新建对话" in normalized or "新的对话" in normalized or "开个新对话" in normalized:
        return {"handled": True, "command": "start_new_conversation"}
    if "回到当前" in normalized:
        return {"handled": True, "command": "return_to_current"}
    if "历史" in normalized:
        return {"handled": True, "command": "open_history"}
    if "模型管理" in normalized or "模型设置" in normalized:
        return {"handled": True, "command": "open_settings", "section": "models"}
    if _looks_like_integration_settings_request(normalized):
        return {"handled": True, "command": "open_settings", "section": "integration"}
    if "人物" in normalized or "character" in normalized or "persona" in normalized:
        return {"handled": True, "command": "open_settings", "section": "character"}
    if (
        "任务配置" in normalized
        or "任务模型" in normalized
        or (re.search(r"\btask\b", normalized) and not re.search(r"\btask\s+mode\b", normalized))
    ):
        return {"handled": True, "command": "open_settings", "section": "task"}
    if "配套" in normalized or "套件" in normalized or "bundle" in normalized:
        return {"handled": True, "command": "open_settings", "section": "bundle"}
    if "音频设置" in normalized or "麦克风设置" in normalized or "语音设置" in normalized:
        return {"handled": True, "command": "open_settings", "section": "audio"}
    if "设置" in normalized:
        return {"handled": True, "command": "open_settings", "section": ""}
    if "任务" in normalized or ("agent" in normalized and "模式" not in normalized):
        return {"handled": True, "command": "open_tasks"}
    if "陪伴模式" in normalized:
        return {"handled": True, "command": "set_mode", "mode": "companion"}
    if "聊天模式" in normalized:
        return {"handled": True, "command": "set_mode", "mode": "chat"}
    if "编程模式" in normalized or "coding模式" in normalized:
        return {"handled": True, "command": "set_mode", "mode": "coding"}
    if "agent模式" in normalized or "代理模式" in normalized or "执行模式" in normalized:
        return {"handled": True, "command": "set_mode", "mode": "coding"}
    if "上一个对话" in normalized or "上个对话" in normalized or "最近对话" in normalized:
        sessions = RUNTIME.list_conversation_sessions(limit=3, offset=0)
        state = get_control_panel_state()
        current_thread_id = str(state.get("current_thread_id", "") or "").strip()
        for session in sessions:
            session_thread_id = str(session.get("thread_id", "") or "").strip()
            if session_thread_id and session_thread_id != current_thread_id:
                return {"handled": True, "command": "resume_session", "thread_id": session_thread_id}
        return {"handled": False, "reason": "no_alternate_session"}
    if "换皮" in normalized or "皮肤" in normalized or "外观" in normalized:
        for preset in list_avatar_presets():
            preset_name = str(preset.get("name", "") or "").strip().lower()
            if preset_name and preset_name in normalized:
                return {"handled": True, "command": "apply_avatar_preset", "preset_id": preset.get("id", "")}
        return {"handled": True, "command": "open_settings", "section": "avatar"}

    return {"handled": False, "reason": "chat"}


def _looks_like_integration_settings_request(normalized: str) -> bool:
    text = str(normalized or "").strip().lower()
    if not text:
        return False

    if any(keyword in text for keyword in ("接入", "供应商", "integration", "provider")):
        return True

    if any(keyword in text for keyword in ("api key", "apikey", "base url", "endpoint")):
        return True

    if "api" not in text:
        return False

    if any(
        keyword in text
        for keyword in (
            "调用示例",
            "请求示例",
            "示例",
            "example",
            "demo",
            "curl",
            "requests",
            "代码示例",
            "代码",
            "写法",
            "怎么调用",
            "如何调用",
        )
    ):
        return False

    return any(
        keyword in text
        for keyword in (
            "设置",
            "配置",
            "管理",
            "密钥",
            "请求地址",
            "接口地址",
            "地址",
        )
    )


def apply_panel_command(command: str, payload: Optional[Dict[str, Any]] = None) -> Tuple[bool, Dict[str, Any], Optional[str]]:
    normalized_command = str(command or "").strip().lower()
    data = dict(payload or {})
    state = get_control_panel_state()

    if normalized_command == "set_mode":
        next_mode = normalize_session_mode(data.get("mode") or state.get("current_mode"))
        updated_state = update_control_panel_state({"current_mode": next_mode})
        current_thread_id = str(state.get("current_thread_id", "") or "").strip()
        if current_thread_id:
            RUNTIME.update_session_metadata(current_thread_id, {"mode": next_mode, "is_current": True})
        response_state = dict(state)
        response_state.update(updated_state or {})
        response_state["current_mode"] = next_mode
        return True, build_lightweight_panel_payload(response_state), None

    if normalized_command == "set_panel":
        update_control_panel_state({"active_panel": str(data.get("panel", "conversation") or "conversation").strip() or "conversation"})
        return True, build_panel_bootstrap_payload(), None

    if normalized_command == "focus_settings":
        update_control_panel_state(
            {
                "active_panel": "settings",
                "selected_settings_section": str(data.get("section", "") or "").strip(),
            }
        )
        return True, build_panel_bootstrap_payload(), None

    if normalized_command == "open_history":
        update_control_panel_state({"active_panel": "history"})
        return True, build_panel_bootstrap_payload(), None

    if normalized_command == "open_tasks":
        update_control_panel_state({"active_panel": "tasks"})
        if data.get("task_id"):
            update_control_panel_state({"expanded_task_id": str(data.get("task_id") or "").strip()})
        return True, build_panel_bootstrap_payload(), None

    if normalized_command == "open_settings":
        update_control_panel_state(
            {
                "active_panel": "settings",
                "selected_settings_section": str(data.get("section", "") or "").strip(),
            }
        )
        return True, build_panel_bootstrap_payload(), None

    if normalized_command == "start_new_conversation":
        mode = normalize_session_mode(data.get("mode") or state.get("current_mode"))
        start_new_conversation(mode=mode)
        update_control_panel_state({"active_panel": "conversation"})
        return True, build_panel_bootstrap_payload(), None

    if normalized_command == "resume_session":
        thread_id = str(data.get("thread_id") or data.get("threadId") or "").strip()
        if not thread_id:
            return False, build_panel_bootstrap_payload(), "thread_id is required"
        session = RUNTIME.get_conversation_session(thread_id)
        if session is None:
            return False, build_panel_bootstrap_payload(), "会话不存在。"
        RUNTIME.mark_current_session(
            thread_id,
            mode=session.get("mode") or state.get("current_mode"),
            avatar_preset_id=session.get("avatar_preset_id") or state.get("current_avatar_preset_id"),
            display_title=session.get("display_title", ""),
            character_profile_id=session.get("character_profile_id") or state.get("current_character_profile_id", ""),
            task_profile_id=session.get("task_profile_id") or state.get("current_task_profile_id", ""),
            bundle_id=session.get("bundle_id") or state.get("current_bundle_id", ""),
            voice_profile_id=session.get("voice_profile_id") or state.get("current_voice_profile_id", ""),
            session_model_overrides=session.get("session_model_overrides") or {},
        )
        update_control_panel_state({"active_panel": "conversation"})
        return True, build_panel_bootstrap_payload(), None

    if normalized_command == "return_to_current":
        ensure_active_session_state()
        update_control_panel_state({"active_panel": "conversation"})
        return True, build_panel_bootstrap_payload(), None

    if normalized_command == "set_current_character":
        profile_id = str(data.get("character_profile_id") or data.get("characterProfileId") or data.get("profile_id") or "").strip()
        profile, error = apply_character_profile_state(profile_id)
        if error:
            return False, build_panel_bootstrap_payload(), error

        update_control_panel_state({"active_panel": "settings", "selected_settings_section": "character"})
        response_payload = build_panel_bootstrap_payload()
        response_payload["applied_character_profile"] = profile
        return True, response_payload, None

    if normalized_command == "set_current_role_skill":
        skill_id = str(data.get("role_skill_id") or data.get("roleSkillId") or data.get("skill_id") or "").strip()
        skill, error = apply_role_skill_state(
            skill_id,
            bind_to_character_id=str(data.get("bind_to_character_id") or data.get("bindToCharacterId") or "").strip() or None,
            set_as_current_character=parse_bool(data.get("set_as_current_character") or data.get("setAsCurrentCharacter"), False),
        )
        if error:
            return False, build_panel_bootstrap_payload(), error

        update_control_panel_state({"active_panel": "settings", "selected_settings_section": "character"})
        response_payload = build_panel_bootstrap_payload()
        response_payload["applied_role_skill"] = skill
        return True, response_payload, None

    if normalized_command == "set_current_task_profile":
        profile_id = str(data.get("task_profile_id") or data.get("taskProfileId") or data.get("profile_id") or "").strip()
        profile, error = apply_task_profile_state(profile_id)
        if error:
            return False, build_panel_bootstrap_payload(), error

        update_control_panel_state({"active_panel": "settings", "selected_settings_section": "task"})
        response_payload = build_panel_bootstrap_payload()
        response_payload["applied_task_profile"] = profile
        return True, response_payload, None

    if normalized_command == "apply_bundle":
        bundle_id = str(data.get("bundle_id") or data.get("bundleId") or "").strip()
        bundle, error = apply_bundle_profile_state(bundle_id)
        if error:
            return False, build_panel_bootstrap_payload(), error

        update_control_panel_state({"active_panel": "settings", "selected_settings_section": "bundle"})
        response_payload = build_panel_bootstrap_payload()
        response_payload["applied_bundle"] = bundle
        return True, response_payload, None

    if normalized_command == "set_session_model_override":
        scope = str(data.get("scope") or "").strip()
        model_id = str(data.get("model_id") or data.get("modelId") or "").strip() or None
        overrides, error = set_current_session_model_override(scope, model_id)
        if error:
            return False, build_panel_bootstrap_payload(), error

        response_payload = build_panel_bootstrap_payload()
        response_payload["session_model_overrides"] = overrides or {}
        return True, response_payload, None

    if normalized_command == "apply_avatar_preset":
        preset_id = str(data.get("preset_id") or data.get("presetId") or "").strip()
        preset, error = apply_avatar_preset_state(preset_id)
        if error:
            return False, build_panel_bootstrap_payload(), error

        update_control_panel_state({"active_panel": "avatar"})
        response_payload = build_panel_bootstrap_payload()
        response_payload["applied_avatar_preset"] = preset
        return True, response_payload, None

    return False, build_panel_bootstrap_payload(), f"Unsupported panel command: {normalized_command}"


def publish_panel_state_event() -> None:
    try:
        loop = asyncio.get_running_loop()
    except RuntimeError:
        return

    loop.create_task(_broadcast_panel_state_event_async())


async def _broadcast_panel_state_event_async() -> None:
    payload = {"type": "panel_state", "payload": build_panel_bootstrap_payload()}
    avatar_payload = {
        "type": "avatar_state",
        "payload": {
            "active_thread_id": payload["payload"].get("active_thread_id", ""),
            "current_mode": payload["payload"].get("current_mode", "chat"),
            "current_avatar_preset_id": payload["payload"].get("current_avatar_preset_id", ""),
            "active_panel": payload["payload"].get("active_panel", "conversation"),
        },
    }
    await asyncio.gather(
        EVENT_HUB.broadcast_panel(payload),
        EVENT_HUB.broadcast_avatar(avatar_payload),
    )


async def health_check(_request: RequestAdapter) -> Response:
    """聚合进程健康状态：配置路径、Chat/Agent/STT、待确认命令队列等。"""
    routing = build_routing_state()
    default_profile = CHAT_PROFILES.get(routing.get("default_chat_model_id", DEFAULT_CHAT_PROFILE_ID))
    default_agent_profile = CHAT_PROFILES.get(routing.get("default_agent_model_id", DEFAULT_AGENT_CHAT_PROFILE_ID))
    agent_status = get_agent_status()
    pending_confirmations = list_pending_command_confirmations()
    runtime_snapshot = RUNTIME.capabilities_snapshot()
    return JSONResponse(
        {
            "status": "ok",
            "service": "DesktopAI Backend",
            "ready": True,
            "whisper_loaded": backend.whisper_model is not None,
            "chat_configured": is_chat_configured(),
            "config_exists": CONFIG_PATH.exists(),
            "config_path": str(CONFIG_PATH),
            "configuration_error": get_configuration_error(),
            "chat_model": default_profile.model if default_profile else CONFIG["chat_model"],
            "chat_model_id": default_profile.profile_id if default_profile else "",
            "chat_model_name": default_profile.name if default_profile else "",
            "agent_model_id": default_agent_profile.profile_id if default_agent_profile else "",
            "agent_model_name": default_agent_profile.name if default_agent_profile else "",
            "current_character_profile_id": get_current_character_profile_id(),
            "current_role_skill_id": get_current_role_skill_id(),
            "current_task_profile_id": get_current_task_profile_id(),
            "current_bundle_id": get_current_bundle_id(),
            "current_voice_profile_id": get_current_voice_profile_id(),
            "available_chat_models": len(CHAT_PROFILES),
            "whisper_model": backend.loaded_whisper_model_name or CONFIG["whisper_model"],
            "configured_whisper_model": CONFIG["whisper_model"],
            "stt_provider": CONFIG["stt_provider"],
            "stt_fallback_provider": CONFIG["stt_fallback_provider"],
            "dashscope_configured": is_dashscope_configured(),
            "stt_dashscope_model": CONFIG["stt_dashscope_model"],
            "last_stt_diagnostics": backend.last_stt_diagnostics,
            "agent_enabled": agent_status.get("enabled", False),
            "agent_available": agent_status.get("available", False),
            "agent_dependencies_installed": agent_status.get("dependencies_installed", False),
            "agent_reason": agent_status.get("reason", ""),
            "pending_agent_confirmations": len(pending_confirmations),
            "wakeword_whisper_loaded": backend.wakeword_whisper_model is not None,
            "wakeword_whisper_model": backend.loaded_wakeword_whisper_model_name or get_configured_wakeword_whisper_model(),
            "configured_wakeword_whisper_model": get_configured_wakeword_whisper_model(),
            "runtime": runtime_snapshot,
            "runtime_store_ready": runtime_snapshot["storage"]["ready"],
            "runtime_db_path": runtime_snapshot["storage"]["path"],
            "tts_available": runtime_snapshot["tts"]["available"],
            "tts_provider": runtime_snapshot["tts"]["provider"],
            "executor_enabled": runtime_snapshot["executor"]["enabled"],
            "executor_default_device_id": runtime_snapshot["executor"]["default_device_id"],
            "executor_pending_count": runtime_snapshot["executor"]["pending_count"],
        }
    )


async def runtime_capabilities_route(_request: RequestAdapter) -> Response:
    return json_success({"runtime": RUNTIME.capabilities_snapshot()})


async def history_sessions_route(request: RequestAdapter) -> Response:
    try:
        limit = parse_non_negative_query_int(request.query.get("limit"), 30)
        offset = parse_non_negative_query_int(request.query.get("offset"), 0)
    except ValueError:
        return json_error("limit 和 offset 必须是非负整数", status=400)

    sessions = RUNTIME.list_conversation_sessions(limit=limit, offset=offset)
    total = RUNTIME.count_conversation_sessions()
    return json_success(
        {
            "sessions": sessions,
            "limit": limit,
            "offset": offset,
            "total": total,
        }
    )


async def history_messages_route(request: RequestAdapter) -> Response:
    raw_thread_id = str(request.query.get("thread_id") or request.query.get("threadId") or "").strip()
    if not raw_thread_id:
        return json_error("thread_id is required", status=400)
    thread_id = ensure_runtime_thread_id(raw_thread_id)

    try:
        limit = parse_non_negative_query_int(request.query.get("limit"), 0)
    except ValueError:
        return json_error("limit 必须是非负整数", status=400)

    messages = RUNTIME.list_conversation_messages(thread_id=thread_id, limit=limit)
    total = RUNTIME.count_thread_messages(thread_id)
    return json_success(
        {
            "thread_id": thread_id,
            "messages": messages,
            "limit": limit,
            "total": total,
        }
    )


async def tts_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    text = str(data.get("text", "")).strip()
    voice, _include_tts, response_mode, tts_options = parse_tts_request_options(data)
    thread_id = ensure_runtime_thread_id(str(data.get("threadId", data.get("thread_id", ""))).strip() or None)
    user_id = str(data.get("userId", data.get("user_id", ""))).strip() or None
    effective_voice = resolve_effective_tts_voice(voice, thread_id)
    if not text:
        return json_error("text is required", status=400)

    if response_mode == "stream":
        return StreamingResponse(
            generate_tts_stream_events(
                text,
                voice=voice,
                thread_id=thread_id,
                user_id=user_id,
                options=tts_options,
            ),
            media_type="application/x-ndjson",
            headers={
                "Cache-Control": "no-cache",
                "X-Accel-Buffering": "no",
                "X-TTS-Voice": effective_voice,
                "X-TTS-Thread-Id": thread_id,
            },
        )

    try:
        result = await RUNTIME.tts_service.synthesize(
            text,
            voice=effective_voice,
            thread_id=thread_id,
            user_id=user_id,
            options=tts_options,
        )
        result = normalize_tts_audio_result(result)
    except TTSServiceUnavailableError as exception:
        return json_error(str(exception), status=501, code="tts_not_configured")
    except Exception as exception:
        logging.exception("[TTS] Request failed")
        return json_error(str(exception), status=500, code="tts_request_failed")

    if response_mode == "binary":
        return Response(
            content=result.audio_bytes,
            media_type=f"audio/{result.audio_format}",
            headers={
                "X-TTS-Voice": effective_voice,
                "X-TTS-Thread-Id": thread_id,
                "X-TTS-Duration-Seconds": str(result.duration_seconds or ""),
            },
        )

    return json_success(
        {
            **result.to_payload(),
            "thread_id": thread_id,
            "voice": effective_voice,
        }
    )


async def stt_route(request: RequestAdapter) -> Response:
    audio_data, _model_id, _thread_id, _user_id, stt_prompt, stt_purpose, _extra_fields, error = await read_uploaded_audio(request)
    if error:
        return json_error(error, status=400)

    result = await recognize_speech(audio_data, prompt_override=stt_prompt, purpose=stt_purpose)
    if result.error:
        return json_error(result.error, status=stt_error_status(result), code=stt_error_code(result))

    payload: Dict[str, Any] = {
        "text": result.text,
        "stt_provider": result.provider,
        "stt_fallback_provider": result.fallback_provider,
    }
    if CONFIG["stt_debug_enabled"]:
        payload["diagnostics"] = result.diagnostics

    return json_success(payload)


async def chat_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    message = str(data.get("message", "")).strip()
    model_id = str(data.get("modelId", data.get("model_id", ""))).strip() or None
    thread_id = ensure_runtime_thread_id(str(data.get("threadId", data.get("thread_id", ""))).strip() or None)
    user_id = str(data.get("userId", data.get("user_id", ""))).strip() or None
    voice, include_tts, _response_mode, tts_options = parse_tts_request_options(data)
    if not message:
        return json_error("Message is required", status=400)

    current_state = get_control_panel_state()
    requested_mode = resolve_requested_mode(
        data,
        fallback_mode=current_state.get("current_mode"),
    )
    response_payload, _turn_context, error, status, error_code = await process_text_turn(
        message,
        model_id=model_id,
        thread_id=thread_id,
        user_id=user_id,
        requested_mode=requested_mode,
        route_label="/chat",
        source_label="chat",
    )
    if error:
        return json_error(error, status=status, code=error_code)

    spoken_text = attach_spoken_text(response_payload, str(response_payload.get("thread_id", "") or thread_id))
    tts_payload = None
    tts_error = None
    if include_tts:
        tts_payload, tts_error = await synthesize_optional_tts(
            spoken_text,
            voice=voice,
            thread_id=str(response_payload.get("thread_id", "") or thread_id),
            user_id=user_id,
            options=tts_options,
        )

    if tts_payload is not None:
        response_payload["tts"] = tts_payload
    if tts_error:
        response_payload["tts_error"] = tts_error
    publish_panel_state_event()
    return json_success(response_payload)


async def agent_chat_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    message = str(data.get("message", "")).strip()
    model_id = str(data.get("modelId", data.get("model_id", ""))).strip() or None
    thread_id = ensure_runtime_thread_id(str(data.get("threadId", data.get("thread_id", ""))).strip() or None)
    user_id = str(data.get("userId", data.get("user_id", ""))).strip() or None
    voice, include_tts, _response_mode, tts_options = parse_tts_request_options(data)
    if not message:
        return json_error("Message is required", status=400)

    current_state = get_control_panel_state()
    requested_mode = resolve_requested_mode(
        data,
        fallback_mode=current_state.get("current_mode"),
        force_mode="coding",
    )
    response_payload, _turn_context, error, status, error_code = await process_text_turn(
        message,
        model_id=model_id,
        thread_id=thread_id,
        user_id=user_id,
        requested_mode=requested_mode,
        route_label="/agent/chat",
        source_label="agent_chat",
    )
    if error:
        return json_error(error, status=status, code=error_code)

    spoken_text = attach_spoken_text(response_payload, str(response_payload.get("thread_id", "") or thread_id))
    tts_payload = None
    tts_error = None
    if include_tts:
        tts_payload, tts_error = await synthesize_optional_tts(
            spoken_text,
            voice=voice,
            thread_id=str(response_payload.get("thread_id", "") or thread_id),
            user_id=user_id,
            options=tts_options,
        )

    if tts_payload is not None:
        response_payload["tts"] = tts_payload
    if tts_error:
        response_payload["tts_error"] = tts_error
    publish_panel_state_event()
    return json_success(response_payload)


async def one_shot_route(request: RequestAdapter) -> Response:
    audio_data, model_id, thread_id, user_id, _stt_prompt, _stt_purpose, extra_fields, error = await read_uploaded_audio(request)
    if error:
        return json_error(error, status=400)

    thread_id = ensure_runtime_thread_id(thread_id)
    current_state = get_control_panel_state()
    requested_mode = resolve_requested_mode(
        extra_fields,
        fallback_mode=current_state.get("current_mode"),
    )
    voice, include_tts, _response_mode, tts_options = parse_tts_request_options(extra_fields)
    stt_result = await recognize_speech(audio_data)
    if stt_result.error:
        return json_error(
            f"STT error: {stt_result.error}",
            status=stt_error_status(stt_result),
            code=stt_error_code(stt_result),
        )
    if not stt_result.text:
        return json_error("No speech recognized", status=400, code=STT_NO_SPEECH_CODE)

    response_payload, _turn_context, error, status, error_code = await process_text_turn(
        stt_result.text,
        model_id=model_id,
        thread_id=thread_id,
        user_id=user_id,
        requested_mode=requested_mode,
        route_label="/one_shot",
        source_label="one_shot",
    )
    if error:
        return json_error(error, status=status, code=error_code)

    spoken_text = attach_spoken_text(response_payload, str(response_payload.get("thread_id", "") or thread_id))
    tts_payload = None
    tts_error = None
    if include_tts:
        tts_payload, tts_error = await synthesize_optional_tts(
            spoken_text,
            voice=voice,
            thread_id=str(response_payload.get("thread_id", "") or thread_id),
            user_id=user_id,
            options=tts_options,
        )

    response_payload["text"] = stt_result.text
    response_payload["stt_provider"] = stt_result.provider
    response_payload["stt_fallback_provider"] = stt_result.fallback_provider
    response_payload["diagnostics"] = stt_result.diagnostics if CONFIG["stt_debug_enabled"] else None
    if tts_payload is not None:
        response_payload["tts"] = tts_payload
    if tts_error:
        response_payload["tts_error"] = tts_error
    publish_panel_state_event()
    return json_success(response_payload)


async def agent_one_shot_route(request: RequestAdapter) -> Response:
    audio_data, model_id, thread_id, user_id, _stt_prompt, _stt_purpose, extra_fields, error = await read_uploaded_audio(request)
    if error:
        return json_error(error, status=400)

    thread_id = ensure_runtime_thread_id(thread_id)
    current_state = get_control_panel_state()
    requested_mode = resolve_requested_mode(
        extra_fields,
        fallback_mode=current_state.get("current_mode"),
        force_mode="coding",
    )
    voice, include_tts, _response_mode, tts_options = parse_tts_request_options(extra_fields)
    stt_result = await recognize_speech(audio_data)
    if stt_result.error:
        return json_error(
            f"STT error: {stt_result.error}",
            status=stt_error_status(stt_result),
            code=stt_error_code(stt_result),
        )
    if not stt_result.text:
        return json_error("No speech recognized", status=400, code=STT_NO_SPEECH_CODE)

    response_payload, _turn_context, error, status, error_code = await process_text_turn(
        stt_result.text,
        model_id=model_id,
        thread_id=thread_id,
        user_id=user_id,
        requested_mode=requested_mode,
        route_label="/agent/one_shot",
        source_label="agent_one_shot",
    )
    if error:
        return json_error(error, status=status, code=error_code)

    spoken_text = attach_spoken_text(response_payload, str(response_payload.get("thread_id", "") or thread_id))
    tts_payload = None
    tts_error = None
    if include_tts:
        tts_payload, tts_error = await synthesize_optional_tts(
            spoken_text,
            voice=voice,
            thread_id=str(response_payload.get("thread_id", "") or thread_id),
            user_id=user_id,
            options=tts_options,
        )

    response_payload["text"] = stt_result.text
    response_payload["stt_provider"] = stt_result.provider
    response_payload["stt_fallback_provider"] = stt_result.fallback_provider
    response_payload["diagnostics"] = stt_result.diagnostics if CONFIG["stt_debug_enabled"] else None
    if tts_payload is not None:
        response_payload["tts"] = tts_payload
    if tts_error:
        response_payload["tts_error"] = tts_error
    publish_panel_state_event()
    return json_success(response_payload)


async def assistant_turn_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    message = str(data.get("message", "")).strip()
    model_id = str(data.get("modelId", data.get("model_id", ""))).strip() or None
    thread_id = ensure_runtime_thread_id(str(data.get("threadId", data.get("thread_id", ""))).strip() or None)
    user_id = str(data.get("userId", data.get("user_id", ""))).strip() or None
    voice, include_tts, _response_mode, tts_options = parse_tts_request_options(data)
    if not message:
        return json_error("Message is required", status=400)

    current_state = get_control_panel_state()
    requested_mode = resolve_requested_mode(
        data,
        fallback_mode=current_state.get("current_mode"),
    )
    response_payload, _turn_context, error, status, error_code = await process_text_turn(
        message,
        model_id=model_id,
        thread_id=thread_id,
        user_id=user_id,
        requested_mode=requested_mode,
        route_label="/assistant/turn",
        source_label="assistant_turn",
    )
    if error:
        return json_error(error, status=status, code=error_code)

    spoken_text = attach_spoken_text(response_payload, str(response_payload.get("thread_id", "") or thread_id))
    if include_tts:
        tts_payload, tts_error = await synthesize_optional_tts(
            spoken_text,
            voice=voice,
            thread_id=str(response_payload.get("thread_id", "") or thread_id),
            user_id=user_id,
            options=tts_options,
        )
        if tts_payload is not None:
            response_payload["tts"] = tts_payload
        if tts_error:
            response_payload["tts_error"] = tts_error

    publish_panel_state_event()
    return json_success(response_payload)


async def agent_pending_commands_route(_request: RequestAdapter) -> Response:
    return json_success({"pending": list_pending_command_confirmations()})


async def agent_request_command_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    command = str(data.get("command", "")).strip()
    if not command:
        return json_error("command is required", status=400)

    confirmation = create_pending_command_confirmation(command)
    return json_success(
        {
            "request_id": confirmation.request_id,
            "command": confirmation.command,
            "approved": False,
            "executed": False,
            "expires_at_unix": confirmation.expires_at_unix,
        }
    )


async def agent_confirm_command_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    request_id = str(data.get("requestId", data.get("request_id", ""))).strip()
    if not request_id:
        return json_error("requestId is required", status=400)

    confirmation = consume_pending_command_confirmation(request_id)
    if confirmation is None:
        return json_error("Pending command not found or expired", status=404)

    action_type = str(getattr(confirmation, "action_type", "command") or "command").strip().lower()
    if action_type == "write_file":
        success, output = await write_file(dict(getattr(confirmation, "payload", {}) or {}))
    else:
        success, output = await execute_command(confirmation.command)
    return JSONResponse(
        {
            "success": success,
            "request_id": confirmation.request_id,
            "command": confirmation.command,
            "approved": True,
            "executed": True,
            "output": output,
        }
    )


async def agent_reject_command_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    request_id = str(data.get("requestId", data.get("request_id", ""))).strip()
    if not request_id:
        return json_error("requestId is required", status=400)

    confirmation = reject_pending_command_confirmation(request_id)
    if confirmation is None:
        return json_error("Pending command not found or expired", status=404)

    return json_success(
        {
            "request_id": confirmation.request_id,
            "command": confirmation.command,
            "approved": False,
            "executed": False,
            "message": "Pending agent command was rejected.",
        }
    )


async def executor_register_route(request: RequestAdapter) -> Response:
    if not is_executor_enabled():
        return json_error("Executor bridge is disabled.", status=503, code="executor_disabled")

    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    registration_error = verify_executor_registration_token(request, data)
    if registration_error is not None:
        return registration_error

    device_id = str(data.get("deviceId", data.get("device_id", ""))).strip()
    device_token = get_request_token(request, data, "X-Executor-Device-Token", "deviceToken", "device_token")
    display_name = str(data.get("displayName", data.get("display_name", ""))).strip() or device_id
    platform_name = str(data.get("platform", "")).strip() or "windows"
    capabilities = data.get("capabilities") if isinstance(data.get("capabilities"), list) else []
    metadata = data.get("metadata") if isinstance(data.get("metadata"), dict) else {}
    if not device_id:
        return json_error("deviceId is required", status=400)
    if not device_token:
        return json_error("deviceToken is required", status=400)

    device = RUNTIME.register_executor_device(
        device_id=device_id,
        display_name=display_name,
        platform=platform_name,
        token_hash=hash_auth_token(device_token),
        capabilities=[str(item).strip() for item in capabilities if str(item).strip()],
        metadata=metadata,
    )
    if not device:
        return json_error("Failed to register executor device.", status=500, code="executor_register_failed")

    return json_success(
        {
            "device": device,
            "lease_seconds": CONFIG["executor_lease_seconds"],
            "default_device_id": CONFIG["executor_default_device_id"],
        }
    )


async def executor_pending_route(request: RequestAdapter) -> Response:
    if not is_executor_enabled():
        return json_error("Executor bridge is disabled.", status=503, code="executor_disabled")

    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    device, auth_error = authenticate_executor_device(request, data)
    if auth_error is not None:
        return auth_error

    try:
        limit = max(1, min(parse_non_negative_query_int(str(data.get("limit", 10)), 10), 50))
    except ValueError:
        return json_error("limit must be a non-negative integer", status=400)

    tasks = RUNTIME.claim_executor_tasks(
        device_id=device["device_id"],
        limit=limit,
        lease_seconds=CONFIG["executor_lease_seconds"],
    )
    return json_success(
        {
            "device": device,
            "pending": tasks,
            "lease_seconds": CONFIG["executor_lease_seconds"],
        }
    )


async def executor_result_route(request: RequestAdapter) -> Response:
    if not is_executor_enabled():
        return json_error("Executor bridge is disabled.", status=503, code="executor_disabled")

    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    device, auth_error = authenticate_executor_device(request, data)
    if auth_error is not None:
        return auth_error

    request_id = str(data.get("requestId", data.get("request_id", ""))).strip()
    if not request_id:
        return json_error("requestId is required", status=400)

    success = parse_bool(data.get("success"), False)
    output = str(data.get("output", "")).strip()
    result_payload = data.get("result") if isinstance(data.get("result"), dict) else {}
    task = RUNTIME.complete_executor_task(
        request_id=request_id,
        device_id=device["device_id"],
        success=success,
        output=output,
        result=result_payload,
    )
    if not task:
        return json_error("Executor task not found.", status=404, code="executor_task_not_found")

    return json_success({"task": task})


async def executor_devices_route(request: RequestAdapter) -> Response:
    client_token_error = verify_executor_client_token(request)
    if client_token_error is not None:
        return client_token_error

    return json_success(
        {
            "enabled": is_executor_enabled(),
            "default_device_id": CONFIG["executor_default_device_id"],
            "devices": RUNTIME.list_executor_devices(limit=50),
            "pending_count": RUNTIME.count_executor_tasks(status="pending"),
            "claimed_count": RUNTIME.count_executor_tasks(status="claimed"),
        }
    )


async def command_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    client_token_error = verify_executor_client_token(request, data)
    if client_token_error is not None:
        return client_token_error

    command = str(data.get("command", "")).strip()
    if not command:
        return json_error("Command is required", status=400)

    device_id = str(data.get("deviceId", data.get("device_id", ""))).strip() or None
    thread_id = str(data.get("threadId", data.get("thread_id", ""))).strip() or None
    requested_by = str(data.get("requestedBy", data.get("requested_by", ""))).strip() or None

    success, output = await execute_command(
        command,
        device_id=device_id,
        requested_by=requested_by,
        thread_id=thread_id,
    )
    return JSONResponse(
        {
            "success": success,
            "output": output,
            "queued": bool(is_executor_enabled()),
            "device_id": resolve_executor_device_id(device_id) if is_executor_enabled() else "",
        }
    )


async def open_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    client_token_error = verify_executor_client_token(request, data)
    if client_token_error is not None:
        return client_token_error

    app = str(data.get("app", "")).strip()
    if not app:
        return json_error("App name is required", status=400)

    device_id = str(data.get("deviceId", data.get("device_id", ""))).strip() or None
    thread_id = str(data.get("threadId", data.get("thread_id", ""))).strip() or None
    requested_by = str(data.get("requestedBy", data.get("requested_by", ""))).strip() or None

    success, output = await open_application(
        app,
        device_id=device_id,
        requested_by=requested_by,
        thread_id=thread_id,
    )
    return JSONResponse(
        {
            "success": success,
            "output": output,
            "queued": bool(is_executor_enabled()),
            "device_id": resolve_executor_device_id(device_id) if is_executor_enabled() else "",
        }
    )


async def system_info_route(_request: RequestAdapter) -> Response:
    import datetime  # 导入模块 datetime
    import platform  # 导入模块 platform

    routing = build_routing_state()
    default_profile = CHAT_PROFILES.get(routing.get("default_chat_model_id", DEFAULT_CHAT_PROFILE_ID))
    default_agent_profile = CHAT_PROFILES.get(routing.get("default_agent_model_id", DEFAULT_AGENT_CHAT_PROFILE_ID))
    agent_status = get_agent_status()
    pending_confirmations = list_pending_command_confirmations()
    runtime_snapshot = RUNTIME.capabilities_snapshot()
    info = {
        "os": platform.system(),
        "os_version": platform.version(),
        "machine": platform.machine(),
        "processor": platform.processor(),
        "python_version": platform.python_version(),
        "user": os.getenv("USERNAME", os.getenv("USER", "Unknown")),
        "hostname": platform.node(),
        "time": datetime.datetime.now().isoformat(),
        "chat_configured": is_chat_configured(),
        "config_exists": CONFIG_PATH.exists(),
        "config_path": str(CONFIG_PATH),
        "configuration_error": get_configuration_error(),
        "whisper_loaded": backend.whisper_model is not None,
        "whisper_model": backend.loaded_whisper_model_name or CONFIG["whisper_model"],
        "configured_whisper_model": CONFIG["whisper_model"],
        "wakeword_whisper_loaded": backend.wakeword_whisper_model is not None,
        "wakeword_whisper_model": backend.loaded_wakeword_whisper_model_name or get_configured_wakeword_whisper_model(),
        "configured_wakeword_whisper_model": get_configured_wakeword_whisper_model(),
        "chat_model": default_profile.model if default_profile else CONFIG["chat_model"],
        "chat_model_id": default_profile.profile_id if default_profile else "",
        "chat_model_name": default_profile.name if default_profile else "",
        "agent_model_id": default_agent_profile.profile_id if default_agent_profile else "",
        "agent_model_name": default_agent_profile.name if default_agent_profile else "",
        "current_character_profile_id": get_current_character_profile_id(),
        "current_task_profile_id": get_current_task_profile_id(),
        "current_bundle_id": get_current_bundle_id(),
        "current_voice_profile_id": get_current_voice_profile_id(),
        "routing": routing,
        "available_chat_models": [serialize_chat_profile(profile) for profile in CHAT_PROFILES.values()],
        "stt_provider": CONFIG["stt_provider"],
        "stt_fallback_provider": CONFIG["stt_fallback_provider"],
        "dashscope_configured": is_dashscope_configured(),
        "stt_dashscope_model": CONFIG["stt_dashscope_model"],
        "last_stt_diagnostics": backend.last_stt_diagnostics,
        "agent_enabled": agent_status.get("enabled", False),
        "agent_available": agent_status.get("available", False),
        "agent_dependencies_installed": agent_status.get("dependencies_installed", False),
        "agent_reason": agent_status.get("reason", ""),
        "pending_agent_confirmations": pending_confirmations,
        "runtime": runtime_snapshot,
        "executor_enabled": runtime_snapshot["executor"]["enabled"],
        "executor_default_device_id": runtime_snapshot["executor"]["default_device_id"],
        "executor_devices": runtime_snapshot["executor"]["registered_devices"],
        "executor_pending_count": runtime_snapshot["executor"]["pending_count"],
        "executor_claimed_count": runtime_snapshot["executor"]["claimed_count"],
    }
    return JSONResponse(info)


async def chat_models_route(_request: RequestAdapter) -> Response:
    routing = build_routing_state()
    default_profile = CHAT_PROFILES.get(routing.get("default_chat_model_id", DEFAULT_CHAT_PROFILE_ID))
    default_agent_profile = CHAT_PROFILES.get(routing.get("default_agent_model_id", DEFAULT_AGENT_CHAT_PROFILE_ID))
    return json_success(
        {
            "default_model_id": routing.get("default_chat_model_id", DEFAULT_CHAT_PROFILE_ID),
            "default_model_name": default_profile.name if default_profile else "",
            "default_agent_model_id": routing.get("default_agent_model_id", DEFAULT_AGENT_CHAT_PROFILE_ID),
            "default_agent_model_name": default_agent_profile.name if default_agent_profile else "",
            "default_coding_model_id": routing.get("default_coding_model_id", DEFAULT_AGENT_CHAT_PROFILE_ID),
            "routing": routing,
            "models": [serialize_chat_profile(profile) for profile in CHAT_PROFILES.values()],
        }
    )


async def create_chat_model_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    raw_config = load_raw_config_file()
    raw_profiles = raw_config.get("chat_profiles") if isinstance(raw_config.get("chat_profiles"), list) else []
    if not is_supported_chat_provider(data.get("provider", SUPPORTED_CHAT_PROVIDER)):
        return json_error("目前大模型供应商仅支持 OpenAI-compatible 接口。", status=400)
    next_profile = {
        "id": data.get("id"),
        "name": data.get("name"),
        "provider": SUPPORTED_CHAT_PROVIDER,
        "api_url": data.get("api_url"),
        "api_key": data.get("api_key", ""),
        "model": data.get("model"),
        "temperature": parse_float(data.get("temperature"), 0.25),
        "max_tokens": max(1, parse_int(data.get("max_tokens"), 640)),
        "enabled": parse_bool(data.get("enabled"), True),
    }
    parsed_profile = parse_chat_profile(next_profile, len(raw_profiles) + 1)
    if parsed_profile is None or not parsed_profile.api_url or not parsed_profile.model:
        return json_error("模型配置缺少必要字段。", status=400)

    if any(sanitize_identifier(item.get("id") or item.get("name"), "") == parsed_profile.profile_id for item in raw_profiles if isinstance(item, dict)):
        return json_error("模型 id 已存在。", status=409)

    raw_profiles.append(next_profile)
    raw_config["chat_profiles"] = raw_profiles
    if parse_bool(data.get("set_as_default"), False):
        raw_config["default_chat_profile"] = parsed_profile.profile_id
    if parse_bool(data.get("set_as_agent_default"), False):
        raw_config["default_agent_chat_profile"] = parsed_profile.profile_id

    save_config(raw_config)
    reload_runtime_configuration()
    publish_panel_state_event()
    return json_success({"model": serialize_chat_profile(CHAT_PROFILES[parsed_profile.profile_id])}, status=201)


async def update_chat_model_route(request: RequestAdapter, profile_id: str) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    normalized_profile_id = sanitize_identifier(profile_id, "")
    raw_config = load_raw_config_file()
    raw_profiles = raw_config.get("chat_profiles") if isinstance(raw_config.get("chat_profiles"), list) else []

    target_profile = None
    for item in raw_profiles:
        if not isinstance(item, dict):
            continue
        if sanitize_identifier(item.get("id") or item.get("name"), "") == normalized_profile_id:
            target_profile = item
            break

    if target_profile is None:
        return json_error("模型不存在。", status=404)

    for field_name in ("name", "provider", "api_url", "api_key", "model", "enabled", "temperature", "max_tokens"):
        if field_name in data:
            if field_name == "provider":
                if not is_supported_chat_provider(data.get(field_name)):
                    return json_error("目前大模型供应商仅支持 OpenAI-compatible 接口。", status=400)
                target_profile[field_name] = SUPPORTED_CHAT_PROVIDER
            else:
                target_profile[field_name] = data.get(field_name)

    if "set_as_default" in data and parse_bool(data.get("set_as_default"), False):
        raw_config["default_chat_profile"] = normalized_profile_id
    if "set_as_agent_default" in data and parse_bool(data.get("set_as_agent_default"), False):
        raw_config["default_agent_chat_profile"] = normalized_profile_id

    save_config(raw_config)
    reload_runtime_configuration()
    profile = CHAT_PROFILES.get(normalized_profile_id)
    if profile is None:
        return json_error("模型更新后不可用。", status=500)
    publish_panel_state_event()
    return json_success({"model": serialize_chat_profile(profile)})


async def test_chat_model_route(_request: RequestAdapter, profile_id: str) -> Response:
    normalized_profile_id = sanitize_identifier(profile_id, "")
    profile = CHAT_PROFILES.get(normalized_profile_id)
    if profile is None:
        return json_error("模型不存在。", status=404)
    if not profile.enabled:
        return json_error("模型已禁用。", status=400)

    if is_loopback_chat_endpoint(profile.api_url):
        return json_success({"ok": True, "message": "本地兼容服务已跳过远程探测。", "model": serialize_chat_profile(profile)})

    api_key_error = require_chat_api_key(profile)
    if api_key_error:
        return json_error(api_key_error, status=400)

    import aiohttp  # 导入模块 aiohttp

    try:
        session = await get_http_session()
        async with session.get(
            f"{profile.api_url}/models",
            headers={"Authorization": f"Bearer {profile.api_key}"},
        ) as response:
            response_text = await response.text()
            ok = 200 <= response.status < 300
            if not ok:
                return json_error(
                    f"模型探测失败 ({response.status}): {response_text}",
                    status=502,
                )
            return json_success(
                {
                    "ok": True,
                    "message": "模型连接测试成功。",
                    "status": response.status,
                    "model": serialize_chat_profile(profile),
                }
            )
    except aiohttp.ClientError as exception:
        return json_error(f"模型连接失败: {exception}", status=502)


async def character_profiles_route(_request: RequestAdapter) -> Response:
    return json_success(
        {
            "current_character_profile_id": get_current_character_profile_id(),
            "profiles": list_character_profiles(),
        }
    )


async def create_character_profile_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    profile_id = sanitize_identifier(data.get("id") or data.get("name"), "")
    if not profile_id:
        return json_error("人物名称不能为空。", status=400)
    if find_character_profile(profile_id) is not None:
        return json_error("人物 id 已存在。", status=409)
    role_skill_id = sanitize_role_skill_id(data.get("role_skill_id"), "")
    if role_skill_id and find_installed_role_skill(role_skill_id) is None:
        return json_error("未知角色 Skill。", status=400)

    next_profile = {
        "id": profile_id,
        "name": str(data.get("name", profile_id) or profile_id).strip() or profile_id,
        "identity_prompt": str(data.get("identity_prompt", "") or "").strip(),
        "relationship_prompt": str(data.get("relationship_prompt", "") or "").strip(),
        "speech_style_rules": _normalize_text_list(data.get("speech_style_rules")),
        "forbidden_patterns": _normalize_text_list(data.get("forbidden_patterns")),
        "example_dialogues": _normalize_text_list(data.get("example_dialogues")),
        "voice_profile_id": str(data.get("voice_profile_id", get_current_voice_profile_id()) or get_current_voice_profile_id()).strip(),
        "avatar_preset_id": sanitize_identifier(data.get("avatar_preset_id"), "") if data.get("avatar_preset_id") else "",
        "role_skill_id": role_skill_id,
    }

    next_state = {
        "current_character_profile_id": CHARACTER_PROFILE_STATE.get("current_character_profile_id", ""),
        "profiles": list(CHARACTER_PROFILE_STATE.get("profiles", [])) + [next_profile],
    }
    if parse_bool(data.get("set_as_current"), False) or not next_state["current_character_profile_id"]:
        next_state["current_character_profile_id"] = next_profile["id"]

    save_character_profiles_state(next_state)
    reload_runtime_configuration()
    if next_state["current_character_profile_id"] == next_profile["id"]:
        apply_character_profile_state(next_profile["id"])
    publish_panel_state_event()
    return json_success({"profile": serialize_character_profile(find_character_profile(next_profile["id"]) or next_profile)}, status=201)


async def update_character_profile_route(request: RequestAdapter, profile_id: str) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    normalized_profile_id = sanitize_identifier(profile_id, "")
    state = {
        "current_character_profile_id": CHARACTER_PROFILE_STATE.get("current_character_profile_id", ""),
        "profiles": list(CHARACTER_PROFILE_STATE.get("profiles", [])),
    }
    target_profile = None
    for item in state["profiles"]:
        if str(item.get("id", "") or "").strip() == normalized_profile_id:
            target_profile = item
            break

    if target_profile is None:
        return json_error("人物不存在。", status=404)

    for field_name in ("name", "identity_prompt", "relationship_prompt", "voice_profile_id", "avatar_preset_id"):
        if field_name in data:
            target_profile[field_name] = data.get(field_name)
    if "speech_style_rules" in data:
        target_profile["speech_style_rules"] = _normalize_text_list(data.get("speech_style_rules"))
    if "forbidden_patterns" in data:
        target_profile["forbidden_patterns"] = _normalize_text_list(data.get("forbidden_patterns"))
    if "example_dialogues" in data:
        target_profile["example_dialogues"] = _normalize_text_list(data.get("example_dialogues"))
    if "role_skill_id" in data:
        role_skill_id = sanitize_role_skill_id(data.get("role_skill_id"), "")
        if role_skill_id and find_installed_role_skill(role_skill_id) is None:
            return json_error("未知角色 Skill。", status=400)
        target_profile["role_skill_id"] = role_skill_id

    if parse_bool(data.get("set_as_current"), False):
        state["current_character_profile_id"] = normalized_profile_id

    save_character_profiles_state(state)
    reload_runtime_configuration()
    if state["current_character_profile_id"] == normalized_profile_id:
        apply_character_profile_state(normalized_profile_id)
    publish_panel_state_event()
    return json_success({"profile": serialize_character_profile(find_character_profile(normalized_profile_id) or target_profile)})


async def role_skills_route(_request: RequestAdapter) -> Response:
    current_role_skill_id = get_current_role_skill_id()
    return json_success(
        {
            "current_role_skill_id": current_role_skill_id,
            "skills": list_role_skills(),
            "applied_role_skill": serialize_role_skill(find_installed_role_skill(current_role_skill_id) or {}),
        }
    )


async def import_role_skill_route(request: RequestAdapter) -> Response:
    global ROLE_SKILL_STATE
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    source_path = str(data.get("source_path", data.get("sourcePath", "")) or "").strip()
    if not source_path:
        return json_error("source_path 不能为空。", status=400)

    try:
        imported_skill, next_state = import_role_skill(
            source_path,
            skills_root=ROLE_SKILLS_ROOT,
            registry_path=ROLE_SKILLS_PATH,
            set_as_current=parse_bool(data.get("set_as_current", data.get("setAsCurrent")), False),
        )
    except RoleSkillError as exception:
        return json_error(str(exception), status=400)
    except Exception as exception:
        logging.exception("[RoleSkill] Import failed")
        return json_error(f"角色 Skill 导入失败: {exception}", status=500)

    ROLE_SKILL_STATE = next_state
    bind_to_character_id = str(data.get("bind_to_character_id", data.get("bindToCharacterId", "")) or "").strip()
    if bind_to_character_id or parse_bool(data.get("set_as_current", data.get("setAsCurrent")), False):
        applied_skill, error = apply_role_skill_state(
            imported_skill["id"],
            bind_to_character_id=bind_to_character_id or None,
            set_as_current_character=parse_bool(data.get("set_as_current_character", data.get("setAsCurrentCharacter")), False),
        )
        if error:
            return json_error(error, status=400)
        if applied_skill is not None:
            imported_skill = applied_skill

    publish_panel_state_event()
    return json_success(
        {
            "skill": imported_skill,
            "current_role_skill_id": get_current_role_skill_id(),
            "skills": list_role_skills(),
            "state": build_panel_bootstrap_payload(),
        },
        status=201,
    )


async def apply_role_skill_route(request: RequestAdapter, skill_id: str) -> Response:
    try:
        data = await request.json()
    except Exception:
        data = {}

    skill, error = apply_role_skill_state(
        skill_id,
        bind_to_character_id=str(data.get("bind_to_character_id", data.get("bindToCharacterId", "")) or "").strip() or None,
        set_as_current_character=parse_bool(data.get("set_as_current_character", data.get("setAsCurrentCharacter")), False),
    )
    if error:
        return json_error(error, status=404)
    publish_panel_state_event()
    return json_success({"skill": skill, "state": build_panel_bootstrap_payload()})


async def reload_role_skill_route(_request: RequestAdapter, skill_id: str) -> Response:
    global ROLE_SKILL_STATE
    ROLE_SKILL_STATE = scan_installed_role_skills(skills_root=ROLE_SKILLS_ROOT, registry_path=ROLE_SKILLS_PATH)
    normalized_skill_id = sanitize_role_skill_id(skill_id, "")
    skill = find_installed_role_skill(normalized_skill_id)
    if skill is None:
        return json_error("角色 Skill 不存在。", status=404)
    publish_panel_state_event()
    return json_success({"skill": serialize_role_skill(skill), "state": build_panel_bootstrap_payload()})


async def task_profiles_route(_request: RequestAdapter) -> Response:
    return json_success(
        {
            "current_task_profile_id": get_current_task_profile_id(),
            "profiles": list_task_profiles(),
        }
    )


async def create_task_profile_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    profile_id = sanitize_identifier(data.get("id") or data.get("name"), "")
    if not profile_id:
        return json_error("任务名称不能为空。", status=400)
    if find_task_profile(profile_id) is not None:
        return json_error("任务 id 已存在。", status=409)

    next_profile = {
        "id": profile_id,
        "name": str(data.get("name", profile_id) or profile_id).strip() or profile_id,
        "description": str(data.get("description", "") or "").strip(),
        "default_chat_model_id": sanitize_identifier(data.get("default_chat_model_id"), DEFAULT_CHAT_PROFILE_ID)
        if data.get("default_chat_model_id")
        else DEFAULT_CHAT_PROFILE_ID,
        "default_agent_model_id": sanitize_identifier(data.get("default_agent_model_id"), DEFAULT_AGENT_CHAT_PROFILE_ID)
        if data.get("default_agent_model_id")
        else DEFAULT_AGENT_CHAT_PROFILE_ID,
        "default_coding_model_id": sanitize_identifier(
            data.get("default_coding_model_id"),
            sanitize_identifier(data.get("default_agent_model_id"), DEFAULT_AGENT_CHAT_PROFILE_ID) if data.get("default_agent_model_id") else DEFAULT_AGENT_CHAT_PROFILE_ID,
        )
        if data.get("default_coding_model_id")
        else (
            sanitize_identifier(data.get("default_agent_model_id"), DEFAULT_AGENT_CHAT_PROFILE_ID)
            if data.get("default_agent_model_id")
            else DEFAULT_AGENT_CHAT_PROFILE_ID
        ),
        "routing_overrides": _normalize_string_dict(data.get("routing_overrides")),
        "tool_policy": str(data.get("tool_policy", "") or "").strip(),
    }

    next_state = {
        "current_task_profile_id": TASK_PROFILE_STATE.get("current_task_profile_id", ""),
        "profiles": list(TASK_PROFILE_STATE.get("profiles", [])) + [next_profile],
    }
    if parse_bool(data.get("set_as_current"), False) or not next_state["current_task_profile_id"]:
        next_state["current_task_profile_id"] = next_profile["id"]

    save_task_profiles_state(next_state)
    reload_runtime_configuration()
    if next_state["current_task_profile_id"] == next_profile["id"]:
        apply_task_profile_state(next_profile["id"])
    publish_panel_state_event()
    return json_success({"profile": serialize_task_profile(find_task_profile(next_profile["id"]) or next_profile)}, status=201)


async def update_task_profile_route(request: RequestAdapter, profile_id: str) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    normalized_profile_id = sanitize_identifier(profile_id, "")
    state = {
        "current_task_profile_id": TASK_PROFILE_STATE.get("current_task_profile_id", ""),
        "profiles": list(TASK_PROFILE_STATE.get("profiles", [])),
    }
    target_profile = None
    for item in state["profiles"]:
        if str(item.get("id", "") or "").strip() == normalized_profile_id:
            target_profile = item
            break

    if target_profile is None:
        return json_error("任务不存在。", status=404)

    for field_name in ("name", "description", "default_chat_model_id", "default_agent_model_id", "default_coding_model_id", "tool_policy"):
        if field_name in data:
            target_profile[field_name] = data.get(field_name)
    if "routing_overrides" in data:
        target_profile["routing_overrides"] = _normalize_string_dict(data.get("routing_overrides"))
    if parse_bool(data.get("set_as_current"), False):
        state["current_task_profile_id"] = normalized_profile_id

    save_task_profiles_state(state)
    reload_runtime_configuration()
    if state["current_task_profile_id"] == normalized_profile_id:
        apply_task_profile_state(normalized_profile_id)
    publish_panel_state_event()
    return json_success({"profile": serialize_task_profile(find_task_profile(normalized_profile_id) or target_profile)})


async def bundle_profiles_route(_request: RequestAdapter) -> Response:
    return json_success(
        {
            "current_bundle_id": get_current_bundle_id(),
            "bundles": list_bundle_profiles(),
        }
    )


async def create_bundle_profile_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    bundle_id = sanitize_identifier(data.get("id") or data.get("name"), "")
    if not bundle_id:
        return json_error("配套包名称不能为空。", status=400)
    if find_bundle_profile(bundle_id) is not None:
        return json_error("配套包 id 已存在。", status=409)

    character_profile_id = sanitize_identifier(data.get("character_profile_id"), "") if data.get("character_profile_id") else ""
    task_profile_id = sanitize_identifier(data.get("task_profile_id"), "") if data.get("task_profile_id") else ""
    if find_character_profile(character_profile_id) is None:
        return json_error("配套包绑定的人物不存在。", status=400)
    if find_task_profile(task_profile_id) is None:
        return json_error("配套包绑定的任务不存在。", status=400)

    next_bundle = {
        "id": bundle_id,
        "name": str(data.get("name", bundle_id) or bundle_id).strip() or bundle_id,
        "character_profile_id": character_profile_id,
        "task_profile_id": task_profile_id,
        "description": str(data.get("description", "") or "").strip(),
        "tags": _normalize_text_list(data.get("tags")),
    }

    next_state = {
        "current_bundle_id": BUNDLE_STATE.get("current_bundle_id", ""),
        "bundles": list(BUNDLE_STATE.get("bundles", [])) + [next_bundle],
    }
    if parse_bool(data.get("set_as_current"), False) or not next_state["current_bundle_id"]:
        next_state["current_bundle_id"] = next_bundle["id"]

    save_bundle_profiles_state(next_state)
    reload_runtime_configuration()
    if next_state["current_bundle_id"] == next_bundle["id"]:
        apply_bundle_profile_state(next_bundle["id"])
    publish_panel_state_event()
    return json_success({"bundle": serialize_bundle_profile(find_bundle_profile(next_bundle["id"]) or next_bundle)}, status=201)


async def update_bundle_profile_route(request: RequestAdapter, bundle_id: str) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    normalized_bundle_id = sanitize_identifier(bundle_id, "")
    state = {
        "current_bundle_id": BUNDLE_STATE.get("current_bundle_id", ""),
        "bundles": list(BUNDLE_STATE.get("bundles", [])),
    }
    target_bundle = None
    for item in state["bundles"]:
        if str(item.get("id", "") or "").strip() == normalized_bundle_id:
            target_bundle = item
            break

    if target_bundle is None:
        return json_error("配套包不存在。", status=404)

    if "character_profile_id" in data:
        character_profile_id = sanitize_identifier(data.get("character_profile_id"), "") if data.get("character_profile_id") else ""
        if find_character_profile(character_profile_id) is None:
            return json_error("配套包绑定的人物不存在。", status=400)
        target_bundle["character_profile_id"] = character_profile_id
    if "task_profile_id" in data:
        task_profile_id = sanitize_identifier(data.get("task_profile_id"), "") if data.get("task_profile_id") else ""
        if find_task_profile(task_profile_id) is None:
            return json_error("配套包绑定的任务不存在。", status=400)
        target_bundle["task_profile_id"] = task_profile_id
    for field_name in ("name", "description"):
        if field_name in data:
            target_bundle[field_name] = data.get(field_name)
    if "tags" in data:
        target_bundle["tags"] = _normalize_text_list(data.get("tags"))
    if parse_bool(data.get("set_as_current"), False):
        state["current_bundle_id"] = normalized_bundle_id

    save_bundle_profiles_state(state)
    reload_runtime_configuration()
    if state["current_bundle_id"] == normalized_bundle_id:
        apply_bundle_profile_state(normalized_bundle_id)
    publish_panel_state_event()
    return json_success({"bundle": serialize_bundle_profile(find_bundle_profile(normalized_bundle_id) or target_bundle)})


async def apply_bundle_profile_route(_request: RequestAdapter, bundle_id: str) -> Response:
    bundle, error = apply_bundle_profile_state(bundle_id)
    if error:
        return json_error(error, status=404)
    publish_panel_state_event()
    return json_success({"bundle": bundle, "state": build_panel_bootstrap_payload()})


async def avatar_presets_route(_request: RequestAdapter) -> Response:
    return json_success(
        {
            "current_avatar_preset_id": get_current_avatar_preset_id(),
            "presets": list_avatar_presets(),
        }
    )


async def apply_avatar_preset_route(_request: RequestAdapter, preset_id: str) -> Response:
    preset, error = apply_avatar_preset_state(preset_id)
    if error:
        return json_error(error, status=404)
    publish_panel_state_event()
    return json_success({"preset": preset, "state": build_panel_bootstrap_payload()})


async def panel_bootstrap_route(request: RequestAdapter) -> Response:
    try:
        session_limit = parse_non_negative_query_int(request.query.get("limit"), 30)
        recent_limit = parse_non_negative_query_int(request.query.get("recent_limit"), 6)
        message_limit = parse_non_negative_query_int(request.query.get("message_limit"), 80)
    except ValueError:
        return json_error("limit 参数必须是非负整数", status=400)

    return json_success(build_panel_bootstrap_payload(session_limit=session_limit, recent_limit=recent_limit, message_limit=message_limit))


async def panel_commands_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    command = str(data.get("command", "")).strip()
    if not command:
        return json_error("command is required", status=400)

    success, payload, error = apply_panel_command(command, data)
    if not success:
        return json_error(error or "Panel command failed", status=400)
    publish_panel_state_event()
    return json_success(payload)


async def control_intent_route(request: RequestAdapter) -> Response:
    try:
        data = await request.json()
    except Exception as exception:
        return json_error(f"Invalid JSON body: {exception}", status=400)

    text = str(data.get("text", "") or "").strip()
    intent = classify_control_intent(text)
    if not intent.get("handled", False):
        payload = build_panel_bootstrap_payload()
        payload["handled"] = False
        payload["reason"] = intent.get("reason", "chat")
        return json_success(payload)

    command = str(intent.get("command", "")).strip()
    success, payload, error = apply_panel_command(command, intent)
    if not success:
        return json_error(error or "Control intent failed", status=400)
    payload["handled"] = True
    payload["command"] = command
    publish_panel_state_event()
    return json_success(payload)


async def init_route(_request: RequestAdapter) -> Response:
    try:
        runtime_storage = RUNTIME.ensure_store_ready()
        ensure_active_session_state()
        if "local" in {CONFIG["stt_provider"], CONFIG["stt_fallback_provider"]}:
            schedule_whisper_preload()
        schedule_wakeword_whisper_preload()

        return json_success(
            {
                "message": "Backend initialized",
                "whisper_model": backend.loaded_whisper_model_name or CONFIG["whisper_model"],
                "configured_whisper_model": CONFIG["whisper_model"],
                "wakeword_whisper_model": backend.loaded_wakeword_whisper_model_name or get_configured_wakeword_whisper_model(),
                "configured_wakeword_whisper_model": get_configured_wakeword_whisper_model(),
                "whisper_preloading": backend.whisper_model is None and backend.whisper_preload_task is not None,
                "wakeword_preloading": backend.wakeword_whisper_model is None and backend.wakeword_whisper_preload_task is not None,
                "runtime_storage": runtime_storage,
                "tts": RUNTIME.tts_service.capabilities(),
                "panel_state": build_panel_bootstrap_payload(),
            }
        )
    except Exception as exception:
        logging.exception("[Init] Failed")
        return json_error(str(exception), status=500)


def build_fastapi_endpoint(handler):
    async def endpoint(request: Request) -> Response:
        return await handler(RequestAdapter(request), **dict(request.path_params))

    endpoint.__name__ = f"{handler.__name__}_endpoint"
    return endpoint


def create_app() -> FastAPI:
    """构建 FastAPI Application：复用现有业务路由并保留原有 HTTP 协议。"""
    app = FastAPI(
        title="Desktop AI Assistant Backend",
        summary="Unity desktop assistant backend powered by FastAPI and LangGraph.",
        version="0.3.0",
    )

    @app.middleware("http")
    async def enforce_request_size_limit(request: Request, call_next):
        content_length = str(request.headers.get("content-length", "") or "").strip()
        if content_length:
            try:
                if int(content_length) > MAX_REQUEST_SIZE_BYTES:
                    return json_error("Request body too large", status=413, code="request_too_large")
            except ValueError:
                pass

        return await call_next(request)

    @app.on_event("shutdown")
    async def shutdown_event() -> None:
        await close_http_session()

    @app.websocket("/panel/events")
    async def panel_events_socket(websocket: WebSocket) -> None:
        await EVENT_HUB.connect_panel(websocket)
        try:
            await websocket.send_json({"type": "panel_state", "payload": build_panel_bootstrap_payload()})
            while True:
                await websocket.receive_text()
        except WebSocketDisconnect:
            await EVENT_HUB.disconnect(websocket)
        except Exception:
            await EVENT_HUB.disconnect(websocket)

    @app.websocket("/avatar/bridge")
    async def avatar_bridge_socket(websocket: WebSocket) -> None:
        await EVENT_HUB.connect_avatar(websocket)
        try:
            bootstrap = build_panel_bootstrap_payload()
            await websocket.send_json(
                {
                    "type": "avatar_state",
                    "payload": {
                        "active_thread_id": bootstrap.get("active_thread_id", ""),
                        "current_mode": bootstrap.get("current_mode", "chat"),
                        "current_avatar_preset_id": bootstrap.get("current_avatar_preset_id", ""),
                        "active_panel": bootstrap.get("active_panel", "conversation"),
                    },
                }
            )
            while True:
                await websocket.receive_text()
        except WebSocketDisconnect:
            await EVENT_HUB.disconnect(websocket)
        except Exception:
            await EVENT_HUB.disconnect(websocket)

    routes = [
        (["GET"], "/health", health_check),
        (["GET"], "/runtime/capabilities", runtime_capabilities_route),
        (["GET"], "/chat_models", chat_models_route),
        (["POST"], "/chat_models", create_chat_model_route),
        (["PATCH"], "/chat_models/{profile_id}", update_chat_model_route),
        (["POST"], "/chat_models/{profile_id}/test", test_chat_model_route),
        (["GET"], "/character/profiles", character_profiles_route),
        (["POST"], "/character/profiles", create_character_profile_route),
        (["PATCH"], "/character/profiles/{profile_id}", update_character_profile_route),
        (["GET"], "/role/skills", role_skills_route),
        (["POST"], "/role/skills/import", import_role_skill_route),
        (["POST"], "/role/skills/{skill_id}/apply", apply_role_skill_route),
        (["POST"], "/role/skills/{skill_id}/reload", reload_role_skill_route),
        (["GET"], "/task/profiles", task_profiles_route),
        (["POST"], "/task/profiles", create_task_profile_route),
        (["PATCH"], "/task/profiles/{profile_id}", update_task_profile_route),
        (["GET"], "/bundles", bundle_profiles_route),
        (["POST"], "/bundles", create_bundle_profile_route),
        (["PATCH"], "/bundles/{bundle_id}", update_bundle_profile_route),
        (["POST"], "/bundles/{bundle_id}/apply", apply_bundle_profile_route),
        (["GET"], "/history/sessions", history_sessions_route),
        (["GET"], "/history/messages", history_messages_route),
        (["GET"], "/panel/bootstrap", panel_bootstrap_route),
        (["POST"], "/panel/commands", panel_commands_route),
        (["POST"], "/control/intent", control_intent_route),
        (["GET"], "/avatar/presets", avatar_presets_route),
        (["POST"], "/avatar/presets/{preset_id}/apply", apply_avatar_preset_route),
        (["GET"], "/executor/devices", executor_devices_route),
        (["GET"], "/agent/pending_commands", agent_pending_commands_route),
        (["POST"], "/agent/request_command", agent_request_command_route),
        (["POST"], "/executor/register", executor_register_route),
        (["POST"], "/executor/pending", executor_pending_route),
        (["POST"], "/executor/result", executor_result_route),
        (["POST"], "/stt", stt_route),
        (["POST"], "/tts", tts_route),
        (["POST"], "/assistant/turn", assistant_turn_route),
        (["POST"], "/chat", chat_route),
        (["POST"], "/agent/chat", agent_chat_route),
        (["POST"], "/one_shot", one_shot_route),
        (["POST"], "/agent/one_shot", agent_one_shot_route),
        (["POST"], "/agent/confirm_command", agent_confirm_command_route),
        (["POST"], "/agent/reject_command", agent_reject_command_route),
        (["POST"], "/command", command_route),
        (["POST"], "/open", open_route),
        (["GET"], "/system_info", system_info_route),
        (["POST"], "/init", init_route),
    ]

    for methods, path, handler in routes:
        app.add_api_route(
            path,
            build_fastapi_endpoint(handler),
            methods=methods,
            name=handler.__name__,
        )

    return app


def print_startup_banner() -> None:
    """进程启动时打印监听地址、配置路径、Chat/Agent 状态与端点列表（stdout）。"""
    default_profile = CHAT_PROFILES.get(DEFAULT_CHAT_PROFILE_ID)
    default_agent_profile = CHAT_PROFILES.get(DEFAULT_AGENT_CHAT_PROFILE_ID)
    agent_status = get_agent_status()
    chat_summary = (
        f"{default_profile.name} [{default_profile.provider}] ({default_profile.model})"
        if default_profile is not None
        else f"legacy ({CONFIG['chat_model']})"
    )
    agent_summary = (
        f"{default_agent_profile.name} [{default_agent_profile.provider}] ({default_agent_profile.model})"
        if default_agent_profile is not None
        else chat_summary
    )
    print("=" * 56)
    print("Desktop AI Assistant - Python Backend (FastAPI)")
    dashscope_status = f", dashscope={CONFIG['stt_dashscope_model']}" if is_dashscope_configured() else ", dashscope=disabled"
    print(
        f"STT: {CONFIG['stt_provider']} ({CONFIG['whisper_model']}, lang={CONFIG['stt_language']}, "
        f"fallback={CONFIG['stt_fallback_provider']}{dashscope_status}) | Chat: {chat_summary}, Agent: {agent_summary}, "
        f"TTS: {CONFIG['tts_provider']}, Executor: {'enabled' if CONFIG['executor_enabled'] else 'disabled'}, profiles={len(CHAT_PROFILES)}"
    )
    print(f"Wake-word STT model: {get_configured_wakeword_whisper_model()}")
    print("=" * 56)
    print(f"Starting server on http://{CONFIG['host']}:{CONFIG['port']}")
    print(f"FastAPI docs: http://{CONFIG['host']}:{CONFIG['port']}/docs")
    print("Config file:", CONFIG_PATH)
    print("Runtime DB:", RUNTIME.capabilities_snapshot()["storage"]["path"])
    print("Chat configured:", "yes" if is_chat_configured() else "no")
    print(
        "LangGraph agent:",
        "ready" if agent_status.get("available", False) else f"unavailable ({agent_status.get('reason', 'unknown')})",
    )
    if get_configuration_error():
        print("Configuration warning:", get_configuration_error())
    print()
    print("Endpoints:")
    print("  GET  /health")
    print("  GET  /runtime/capabilities")
    print("  GET  /chat_models")
    print("  GET  /docs")
    print("  GET  /history/sessions")
    print("  GET  /history/messages")
    print("  GET  /executor/devices")
    print("  GET  /agent/pending_commands")
    print("  POST /agent/request_command")
    print("  POST /executor/register")
    print("  POST /executor/pending")
    print("  POST /executor/result")
    print("  POST /stt")
    print("  POST /tts")
    print("  POST /assistant/turn")
    print("  POST /chat")
    print("  POST /agent/chat")
    print("  POST /one_shot")
    print("  POST /agent/one_shot")
    print("  POST /agent/confirm_command")
    print("  POST /agent/reject_command")
    print("  POST /command")
    print("  POST /open")
    print("  GET  /system_info")
    print("  POST /init")
    print()


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, format="[%(asctime)s] %(levelname)s %(message)s")
    print_startup_banner()
    app = create_app()
    uvicorn.run(app, host=CONFIG["host"], port=int(CONFIG["port"]))
