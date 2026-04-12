"""
pending shell 命令确认模块（供 Agent 与后端使用）。
================================================================================
职责概述：
  - 当 Agent 需要执行高风险操作（例如 shell 命令）且配置禁止直接执行时，
    通过本模块登记一条「待用户确认」的请求，由 Unity 或其它前端拉取列表，
    用户点确认 / 拒绝后再真正执行或丢弃。
  - 所有条目都有 TTL（生存时间），过期后自动从内存字典中剔除，避免无限堆积。

存储模型：
  - 使用进程内全局字典 ``_PENDING_CONFIRMATIONS``，键为 ``request_id``（十六进制 UUID）。
  - 重启 Python 进程后待确认队列会清空；若需要持久化或分布式，应另行引入数据库 / Redis。

线程安全说明：
  - 当前实现未加锁。若未来在异步或多线程环境下并发读写同一字典，需加 ``asyncio.Lock`` 或 ``threading.Lock``。
"""

import time  # 取 Unix 时间戳，用于判断条目是否过期
import uuid  # 生成全局唯一的 request_id（hex 字符串）
from dataclasses import dataclass, field  # 数据类与默认工厂
from typing import Any, Dict, List, Optional  # 类型标注，提高可读性与静态检查

# 默认一条「待确认」记录最长保留 600 秒（10 分钟）；创建时可传入 ttl_seconds 覆盖
DEFAULT_CONFIRMATION_TTL_SECONDS = 600


@dataclass
class PendingCommandConfirmation:
    """
    描述一条「等待用户确认的 shell 命令」。

    Attributes:
        request_id: 唯一标识，供前端在确认/拒绝 API 中回传。
        command: 拟执行的原始命令字符串（已 strip；创建时会规范化）。
        created_at_unix: 创建时刻的 Unix 时间戳（秒）。
        expires_at_unix: 过期时刻的 Unix 时间戳（秒）；当前时间 >= 该值时条目可被清理。
    """

    request_id: str  # 本条确认请求的唯一 id
    command: str  # 用户确认后拟执行的 shell 命令文本
    created_at_unix: int  # 创建时间（秒）
    expires_at_unix: int  # 过期时间（秒），超过则可被清理
    action_type: str = "command"  # 确认后要执行的动作类型；默认仍为 shell command
    payload: Dict[str, Any] = field(default_factory=dict)  # 动作的结构化参数（例如写文件 payload）


# 内存表：键为 request_id，值为待确认记录；进程重启即清空
_PENDING_CONFIRMATIONS: Dict[str, PendingCommandConfirmation] = {}


def _cleanup_expired_confirmations() -> None:
    """
    就地删除所有已过期条目。

    设计说明：
      - 在每次读/写待确认队列前调用，采用惰性清理，避免定时器或后台线程。
      - 时间复杂度 O(n)，n 为当前字典大小；通常 n 很小。
    """
    now = int(time.time())  # 当前时刻转整数秒，与 expires_at_unix 同单位比较
    # 先算出所有已过期的 request_id 列表，避免遍历字典时直接 pop 导致迭代不安全
    expired_ids = [
        request_id  # 当前遍历到的键
        for request_id, confirmation in _PENDING_CONFIRMATIONS.items()  # 遍历全部待确认项
        if confirmation.expires_at_unix <= now  # 过期条件：过期时刻不晚于当前时刻
    ]

    for request_id in expired_ids:  # 逐个删除已过期条目
        _PENDING_CONFIRMATIONS.pop(request_id, None)  # 不存在则忽略，避免 KeyError


def create_pending_command_confirmation(
    command: str,
    ttl_seconds: int = DEFAULT_CONFIRMATION_TTL_SECONDS,
    *,
    action_type: str = "command",
    payload: Optional[Dict[str, Any]] = None,
) -> PendingCommandConfirmation:
    """
    登记一条新的待确认命令，并返回完整记录（含新生成的 request_id）。

    Args:
        command: 用户或 Agent 拟执行的 shell 命令文本。
        ttl_seconds: 该条目可保持「待确认」状态的最长秒数；内部会夹紧下限为 30 秒，
            避免误传 0 导致立即失效。

    Returns:
        新建的 ``PendingCommandConfirmation`` 实例；调用方应把 ``request_id``、
        ``expires_at_unix`` 等字段序列化给前端。

    Side effects:
        向 ``_PENDING_CONFIRMATIONS`` 写入一条记录；会先清理过期项。
    """
    _cleanup_expired_confirmations()  # 写入前先删掉过期项，保持表干净

    now = int(time.time())  # 记录创建时间戳
    # TTL 至少 30 秒，防止误配置导致前端来不及点确认就失效
    safe_ttl = max(30, int(ttl_seconds))
    confirmation = PendingCommandConfirmation(  # 构造数据类实例
        request_id=uuid.uuid4().hex,  # 无连字符的 32 位 hex，便于 URL/JSON 传输
        command=str(command or "").strip(),  # 规范化命令字符串，None 变空再 strip
        created_at_unix=now,  # 写入创建时间
        expires_at_unix=now + safe_ttl,  # 过期时间 = 创建时间 + 有效时长
        action_type=str(action_type or "command").strip() or "command",
        payload=dict(payload or {}),
    )
    _PENDING_CONFIRMATIONS[confirmation.request_id] = confirmation  # 放入全局字典
    return confirmation  # 返回给调用方（含 id 供前端展示）


def consume_pending_command_confirmation(request_id: str) -> Optional[PendingCommandConfirmation]:
    """
    在用户**确认**执行时调用：若 id 有效且未过期，则取出并**移除**该条目。

    Args:
        request_id: 创建时返回的十六进制 UUID 字符串。

    Returns:
        若找到且未在清理阶段被删掉，则返回 ``PendingCommandConfirmation``；
        若不存在、已过期或 id 无效，则返回 ``None``。

    注意:
        ``pop`` 会删除字典项，因此同一 ``request_id`` 只能成功消费一次。
    """
    _cleanup_expired_confirmations()  # 读之前先清过期，避免返回已失效记录
    return _PENDING_CONFIRMATIONS.pop(str(request_id or "").strip(), None)  # 取出并删除；无则 None


def reject_pending_command_confirmation(request_id: str) -> Optional[PendingCommandConfirmation]:
    """
    在用户**拒绝**执行时调用：语义上与 ``consume`` 相同，均为从队列移除。

    单独命名是为了在调用链上表达意图（确认后可能还要执行命令；拒绝则仅丢弃）。
    若未来需要在拒绝时写审计日志，可只在拒绝路径上挂钩子。
    """
    _cleanup_expired_confirmations()  # 与 consume 一致：先惰性清理
    return _PENDING_CONFIRMATIONS.pop(str(request_id or "").strip(), None)  # 同样 pop 移除


def list_pending_command_confirmations() -> List[dict]:
    """
    供 HTTP 接口或调试使用：返回当前所有未过期待确认条目的字典列表。

    Returns:
        每个元素为 ``dataclasses.asdict(PendingCommandConfirmation)``，
        按 ``created_at_unix`` 升序排列（先创建的在前）。

    说明:
        返回的是普通 dict 的可 JSON 序列化结构，便于 ``web.json_response``。
    """
    _cleanup_expired_confirmations()  # 列表里不应包含已过期项
    confirmations = sorted(  # 按创建时间排序，方便前端按队列展示
        _PENDING_CONFIRMATIONS.values(),  # 只取值不取键
        key=lambda confirmation: confirmation.created_at_unix,  # 排序键：创建时间升序
    )

    serialized: List[dict] = []
    for confirmation in confirmations:
        payload = dict(confirmation.payload or {})
        content = payload.pop("content", None)
        if content is not None:
            payload["content_length"] = len(str(content or ""))

        serialized.append(
            {
                "request_id": confirmation.request_id,
                "command": confirmation.command,
                "created_at_unix": confirmation.created_at_unix,
                "expires_at_unix": confirmation.expires_at_unix,
                "action_type": confirmation.action_type,
                "payload": payload,
            }
        )

    return serialized
