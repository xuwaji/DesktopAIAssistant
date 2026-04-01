"""
DesktopAgentRuntime：基于 LangChain / LangGraph 的「工具调用型」对话运行时。
================================================================================
职责：
  - 按 ``backend_config.json`` 里选中的 ``ChatProfile``（须为 openai_compatible）构造 ``ChatOpenAI``，
    与 ``agent_tools.build_desktop_tools`` 产出的工具列表一起交给 ``create_agent``。
  - 维护 ``InMemorySaver`` 检查点，使同一 ``thread_id`` 下多轮对话可延续上下文。
  - 将 Agent 返回的 message 列表压平为：最终回复字符串 + 工具调用轨迹（供 Unity 展示）。

可选依赖与降级：
  - langchain / langgraph / langchain_openai 任一导入失败时，``IMPORT_ERROR`` 非空，
    ``get_status`` 会报告 ``dependencies_installed: False``，后端 ``/health`` 中 agent 区域会反映不可用。
"""

import json  # 解析工具返回的 JSON、序列化参数展示
import logging  # 预留与原版一致（当前文件未直接使用日志）
import re  # 规范化 profile id 字符串
import uuid  # 无 thread_id 时生成新会话 id
from dataclasses import dataclass  # 结果数据类
from typing import Any, Callable, Dict, List, Optional, Tuple  # 类型标注

from agent_tools import build_desktop_tools  # 构造可注入 Agent 的工具列表

# 延迟导入失败时记录异常，避免整个站点无法 import；各 API 会查询 get_status。
IMPORT_ERROR: Optional[Exception] = None  # 非 None 表示 LangChain 等未装好

try:
    from langchain.agents import create_agent  # 创建带工具的 Agent 图
    from langchain_core.messages import AIMessage, ToolMessage  # 消息类型用于解析结果
    from langchain_openai import ChatOpenAI  # OpenAI 兼容 HTTP 客户端封装
    from langgraph.checkpoint.memory import InMemorySaver  # 进程内对话检查点
except Exception as exception:
    IMPORT_ERROR = exception  # 记下首个导入异常
    create_agent = None  # 占位，后续调用前应检查 IMPORT_ERROR
    ChatOpenAI = None
    AIMessage = None
    ToolMessage = None
    InMemorySaver = None


# Agent 专用系统提示（与直连 chat 的 SYSTEM_PROMPT 独立，更强调工具与安全边界）。
AGENT_SYSTEM_PROMPT = """你是爱莉希雅桌面助手的 Agent 版本。

你的职责：
- 先理解用户意图，再决定是否需要调用工具。
- 能直接回答时，直接回答，不要为了调用工具而调用工具。
- 当需要操作电脑时，优先使用最安全、最具体的工具。
- 不要编造工具执行结果；如果工具失败，要明确说明失败原因。
- 不要输出内部推理或链路细节。
- 回复保持简短、自然、偏口语化。

工具使用规则：
- 打开应用优先使用 open_application。
- 打开网址优先使用 open_url。
- 打开本地目录优先使用 open_folder。
- 搜索文件优先使用 search_files。
- execute_command 是最后手段；当需要确认时，要明确告诉用户需要确认后才能执行。
- 永远不要尝试删除文件、格式化磁盘、修改系统安全配置或执行其他明显破坏性命令。
"""


def _normalize_identifier(value: Optional[str], fallback: str) -> str:
    """与 backend_server.sanitize_identifier 类似：仅保留安全 slug 字符，用于 profile id 比较。"""
    normalized = re.sub(r"[^a-zA-Z0-9_-]+", "-", str(value or "").strip()).strip("-").lower()  # 非安全字符变连字符并小写
    return normalized or fallback  # 空则用 fallback


def _looks_like_placeholder_api_key(value: str) -> bool:
    """空串或 YOUR_*_API_KEY 形式视为占位，Agent 不应顶着假 Key 去连远端。"""
    normalized = str(value or "").strip()  # 去空白
    if not normalized:  # 空串视为占位
        return True

    upper = normalized.upper()  # 大写比较前缀后缀
    return upper.startswith("YOUR_") and upper.endswith("_API_KEY")  # 模板 Key 模式


def _content_to_text(content: Any) -> str:
    """
    将 LangChain message.content 规范为纯文本。
    OpenAI 兼容接口可能返回 str 或 content part 列表（含 text / content 键的字典）。
    """
    if isinstance(content, str):  # 已是字符串
        return content.strip()  # 去首尾空白

    if isinstance(content, list):  # 多段内容列表
        parts: List[str] = []  # 收集每段文本
        for item in content:  # 逐项处理
            if isinstance(item, str):  # 列表元素是裸字符串
                stripped = item.strip()
                if stripped:  # 非空才追加
                    parts.append(stripped)
                continue

            if not isinstance(item, dict):  # 非 dict 跳过
                continue

            text = item.get("text")  # 常见键 text
            if text is None and isinstance(item.get("content"), str):  # 兼容 content 键
                text = item.get("content")

            stripped = str(text or "").strip()  # 转字符串并 strip
            if stripped:
                parts.append(stripped)

        return "\n".join(parts).strip()  # 多段用换行拼接

    return str(content or "").strip()  # 其它类型统一 str


def _format_tool_value(tool_name: str, args: Any) -> str:
    """将 tool call 参数格式化为短字符串，便于在 commands 列表里展示。"""
    if isinstance(args, dict):  # 参数字典
        if len(args) == 1:  # 单键时只展示值更短
            return str(next(iter(args.values())))
        return json.dumps(args, ensure_ascii=False)  # 多键则整包 JSON

    if args is None:  # 无参数
        return tool_name

    return str(args)  # 其它类型直接 str


@dataclass
class AgentInvocationResult:
    """单次 ``run`` 的汇总结果，供 HTTP 层序列化给 Unity。"""
    response: str  # 模型最终自然语言回复
    commands: List[Dict[str, Any]]  # 工具调用及结果列表
    model_id: str  # 使用的 profile id
    model_name: str  # 使用的 profile 显示名
    thread_id: str  # LangGraph 线程 id，多轮复用


class DesktopAgentRuntime:
    """
    按 ChatProfile 懒加载并缓存 LangGraph Agent 实例（每个 profile_id 一个 agent）。
    """

    def __init__(
        self,
        config: Dict[str, Any],
        chat_profiles: Dict[str, Any],
        default_chat_profile_id: str,
        remote_dispatcher: Optional[Callable[..., Dict[str, Any]]] = None,
    ) -> None:
        self._config = config  # 全局配置字典引用
        self._chat_profiles = chat_profiles  # id -> ChatProfile
        self._default_chat_profile_id = default_chat_profile_id  # 未指定 model_id 时用
        self._agents: Dict[str, Any] = {}  # profile_id -> 已构建的 agent 实例缓存
        self._remote_dispatcher = remote_dispatcher

    def set_remote_dispatcher(self, dispatcher: Optional[Callable[..., Dict[str, Any]]]) -> None:
        self._remote_dispatcher = dispatcher
        self._agents.clear()

    def get_status(self, model_id: Optional[str] = None) -> Dict[str, Any]:
        """
        返回 Agent 是否可被调用。原因字段 reason 供前端展示。
        检查顺序：总开关 -> 依赖 -> profile 存在性/enabled/provider/api_key。
        """
        if not bool(self._config.get("agent_enabled", True)):  # 总开关关闭
            return {
                "enabled": False,
                "available": False,
                "dependencies_installed": IMPORT_ERROR is None,
                "reason": "Experimental LangGraph agent is disabled in backend_config.json.",
            }

        if IMPORT_ERROR is not None:  # 依赖导入失败
            return {
                "enabled": True,
                "available": False,
                "dependencies_installed": False,
                "reason": "Missing agent dependencies. Install langchain, langgraph, and langchain-openai.",
            }

        profile, error = self._resolve_profile(model_id)  # 校验 profile
        if error:  # profile 不可用
            return {
                "enabled": True,
                "available": False,
                "dependencies_installed": True,
                "reason": error,
            }

        return {
            "enabled": True,
            "available": True,
            "dependencies_installed": True,
            "reason": "",
            "model_id": profile.profile_id,
            "model_name": profile.name,
        }

    async def run(
        self,
        message: str,
        model_id: Optional[str] = None,
        thread_id: Optional[str] = None,
        user_id: Optional[str] = None,
    ) -> AgentInvocationResult:
        """
        执行一轮 Agent 对话：内部 ``agent.ainvoke``，解析 messages 得到文本回复与工具轨迹。
        """
        status = self.get_status(model_id=model_id)  # 先检查是否可跑
        if not status.get("available"):  # 不可用则抛错给 HTTP 层转 503 等
            raise RuntimeError(status.get("reason") or "Experimental LangGraph agent is unavailable.")

        profile, error = self._resolve_profile(model_id)  # 再取具体 profile
        if error or profile is None:  # 无有效 profile
            raise RuntimeError(error or "No agent profile selected.")

        agent = self._agents.get(profile.profile_id)  # 查缓存
        if agent is None:  # 未缓存则创建
            agent = self._create_agent(profile)  # 构建 LangGraph agent
            self._agents[profile.profile_id] = agent  # 写入缓存

        resolved_thread_id = str(thread_id or uuid.uuid4().hex)  # 线程 id：传入或新建
        invoke_config: Dict[str, Any] = {"configurable": {"thread_id": resolved_thread_id}}  # LangGraph 配置
        if user_id:  # 可选用户维度
            invoke_config["configurable"]["user_id"] = str(user_id)

        result = await agent.ainvoke(  # 异步调用整条图
            {"messages": [{"role": "user", "content": str(message or "").strip()}]},
            config=invoke_config,
        )

        messages = result.get("messages") if isinstance(result, dict) else None  # 取出消息列表
        if not isinstance(messages, list):  # 非列表则当空
            messages = []

        return AgentInvocationResult(
            response=self._extract_response(messages),
            commands=self._extract_commands(messages),
            model_id=profile.profile_id,
            model_name=profile.name,
            thread_id=resolved_thread_id,
        )

    def _resolve_profile(self, model_id: Optional[str]) -> Tuple[Optional[Any], Optional[str]]:
        """
        解析要使用的 ChatProfile；仅允许 openai_compatible（因 ChatOpenAI 走 OpenAI 兼容端点）。
        """
        selected_profile_id = _normalize_identifier(model_id, "") if model_id else self._default_chat_profile_id  # 算有效 id
        profile = self._chat_profiles.get(selected_profile_id)  # 查表
        if profile is None:  # 不存在
            return None, f"Unknown agent model profile: {model_id}"

        if not getattr(profile, "enabled", False):  # 被禁用
            return None, f"Selected agent model is disabled: {profile.name}"

        provider = str(getattr(profile, "provider", "")).strip().lower()  # 提供方小写
        if provider not in {"openai_compatible", "openai-compatible"}:  # 当前只支持兼容 OpenAI 的 HTTP
            return None, f"Agent only supports openai_compatible profiles for now. Current provider: {provider or 'unknown'}"

        api_url = str(getattr(profile, "api_url", "")).strip()  # base url
        api_key = str(getattr(profile, "api_key", "")).strip()  # 密钥
        if not api_url:  # 缺 url 无法请求
            return None, f"Selected profile is missing api_url: {profile.name}"
        if _looks_like_placeholder_api_key(api_key):  # 占位 key 拒绝
            return None, f"Selected profile is missing a usable API key: {profile.name}"

        return profile, None  # 校验通过

    def _create_agent(self, profile: Any):
        """
        组合 ChatOpenAI + tools + system_prompt + InMemorySaver，调用 langchain 的 create_agent。
        """
        agent_timeout_seconds = max(
            30,
            int(
                self._config.get(
                    "agent_request_timeout_seconds",
                    self._config.get("request_timeout_seconds", 60),
                )
            ),
        )  # 超时至少 30 秒，优先 agent 专用配置
        model = ChatOpenAI(
            model=profile.model,
            api_key=profile.api_key,
            base_url=profile.api_url,
            temperature=float(getattr(profile, "temperature", 0.7) or 0.7),
            timeout=agent_timeout_seconds,
            max_retries=0,
            stream_usage=False,
        )  # 构造 LLM 客户端

        tools = build_desktop_tools(
            allow_shell_commands=bool(self._config.get("agent_allow_shell_commands", False)),
            remote_dispatcher=self._remote_dispatcher,
        )  # 按配置决定是否允许直接 shell

        return create_agent(
            model=model,
            tools=tools,
            system_prompt=AGENT_SYSTEM_PROMPT,
            checkpointer=InMemorySaver(),
        )  # 返回可 ainvoke 的 agent

    def _extract_response(self, messages: List[Any]) -> str:
        """从后往前找最后一条 AI 消息的正文。"""
        for message in reversed(messages):  # 最新消息在后
            if AIMessage is not None and isinstance(message, AIMessage):  # LangChain AIMessage 类型
                content = _content_to_text(getattr(message, "content", ""))
                if content:
                    return content

            if getattr(message, "type", "") == "ai":  # 部分实现用 type 字段
                content = _content_to_text(getattr(message, "content", ""))
                if content:
                    return content

        return ""  # 无 AI 正文

    def _extract_commands(self, messages: List[Any]) -> List[Dict[str, Any]]:
        """
        将 tool_calls 与 ToolMessage 对齐，解析 JSON payload 得到统一结构的命令列表。
        """
        pending_calls: Dict[str, Dict[str, Any]] = {}  # tool_call_id -> 预览信息
        commands: List[Dict[str, Any]] = []  # 输出列表

        for message in messages:  # 顺序扫描全消息
            tool_calls = getattr(message, "tool_calls", None)  # AI 消息上的调用列表
            if isinstance(tool_calls, list):
                for tool_call in tool_calls:
                    if not isinstance(tool_call, dict):
                        continue

                    tool_call_id = str(tool_call.get("id", ""))
                    tool_name = str(tool_call.get("name", "tool")).strip() or "tool"
                    pending_calls[tool_call_id] = {
                        "type": f"tool:{tool_name}",
                        "value": _format_tool_value(tool_name, tool_call.get("args")),
                    }

            is_tool_message = (
                ToolMessage is not None and isinstance(message, ToolMessage)
            ) or getattr(message, "type", "") == "tool"

            if not is_tool_message:
                continue

            raw_content = _content_to_text(getattr(message, "content", ""))
            parsed_content: Dict[str, Any] = {}
            try:
                loaded = json.loads(raw_content)
                if isinstance(loaded, dict):
                    parsed_content = loaded
            except Exception:
                parsed_content = {}

            tool_call_id = str(getattr(message, "tool_call_id", ""))
            tool_name = str(parsed_content.get("tool") or getattr(message, "name", "tool")).strip() or "tool"
            pending = pending_calls.get(tool_call_id, {})
            output = str(parsed_content.get("output") or raw_content).strip()

            commands.append(
                {
                    "type": pending.get("type", f"tool:{tool_name}"),
                    "value": pending.get("value", str(parsed_content.get("value") or tool_name)),
                    "success": bool(parsed_content.get("success", True)),
                    "output": output,
                    "blocked": bool(parsed_content.get("blocked", False)),
                    "requires_confirmation": bool(parsed_content.get("requires_confirmation", False)),
                    "request_id": str(parsed_content.get("request_id", "")).strip(),
                    "expires_at_unix": int(parsed_content.get("expires_at_unix", 0) or 0),
                }
            )

        return commands
