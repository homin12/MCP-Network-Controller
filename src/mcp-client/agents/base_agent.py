from abc import ABC, abstractmethod
from typing import Dict, List, Any, Optional
from dataclasses import dataclass, field
from enum import Enum
from uuid import UUID
from loguru import logger
from datetime import datetime, timezone
import json, hashlib
import uuid
from uuid import uuid4
import time
from uuid import uuid4
from history import (
    get_history_repository, ToolCallRecord, ValidationRecord,
    HitlDecisionRecord, EventRecord, CheckpointRecord,
)
from llm.llm_metrics import MetricsLLMClient


class AgentRole(str, Enum):
    """Роли агентов в пайплайне."""
    SUPERVISOR = "supervisor"
    ROUTING = "routing"
    CONFIG = "config"
    VALIDATION = "validation"
    EXECUTE_COMMANDS = "execute_commands" 
    SECURITY = "security"
    NETWORK_OPTIMIZER = "network_optimizer"
    MONITORING = "monitoring"


class AgentStatus(str, Enum):
    """Статусы жизненного цикла."""
    IDLE = "idle"
    BUSY = "busy"
    ERROR = "error"
    STOPPED = "stopped"


@dataclass
class AgentMessage:
    """Сообщение между агентами."""
    id: str = field(default_factory=lambda: str(uuid.uuid4()))
    sender: str = ""
    recipient: str = ""
    content: Dict[str, Any] = field(default_factory=dict)
    message_type: str = "request"
    timestamp: datetime = field(default_factory=datetime.now)
    correlation_id: Optional[str] = None
    requires_response: bool = True
    response: Optional[Dict[str, Any]] = None


@dataclass
class AgentContext:
    """
    Единый разделяемый контекст выполнения транзакции.
    """
    session_id: UUID
    project_id: str
    intent: str
    inventory: Dict[str, Any]
    platform: str
    commands: List[Dict[str, str]] = field(default_factory=list)
    data: Dict[str, Any] = field(default_factory=dict)
    react_trace: List[Dict[str, Any]] = field(default_factory=list)
    
    mcp_client: Any = None
    llm_client: Any = None
    rag_manager: Any = None
    validation_service: Any = None
    hitl_manager: Any = None


class BaseAgent(ABC):   
    FUNCTION: str = ""
    WRITE_TOOLS = {"restconf_patch_config", 
                   "gns3_apply_config", 
                   "gns3_put_config", 
                   "restconf_delete_config",
                   "cisco-restconf_configure_interface",
                   "cisco-restconf_configure_static_route",
                   "cisco-restconf_configure_ospf",
                   "cisco-restconf_manage_acl",}
    DESTRUCTIVE_TOOLS = {
            "cli_rollback_checkpoint",
    }
    def __init__(self, role: AgentRole, name: str, tool_registry,
        validation_service=None,):
        self.agent_id = str(uuid.uuid4())[:8]
        self.role = role
        self.name = name
        self.status = AgentStatus.IDLE
        self._tool_registry = tool_registry
        self._validation_service = validation_service
        self._logger = logger.bind(agent=self.name, role=self.role.value)
    
    @abstractmethod
    async def process(self, context: AgentContext) -> AgentContext:
        """
        Принимает контекст, выполняет логику специализации, обогащает контекст и возвращает его.
        """
        pass
    
    async def initialize(self):
        """Асинхронная подготовка ресурсов воркера."""
        pass
    
    async def close(self):
        pass
    
    def get_status(self) -> Dict[str, Any]:
        """Возвращает телеметрию состояния агента для Prometheus."""
        return {
            "id": self.agent_id,
            "name": self.name,
            "role": self.role.value,
            "status": self.status.value
        }

    @abstractmethod
    def _build_system_prompt(self) -> str:
        """Системный промпт агента — специфика функции."""
        ...

    @abstractmethod
    def _build_initial_user_prompt(self, context: AgentContext) -> str:
        """Начальный user-промпт с контекстом намерения и инвентаря."""
        ...

    def _hash_tool_call(self, tool_name: str, tool_args: dict) -> str:
        payload = json.dumps({"t": tool_name, "a": tool_args},
                            sort_keys=True, ensure_ascii=False)
        return hashlib.sha1(payload.encode()).hexdigest()

    async def process(self, context: AgentContext) -> AgentContext:
        self.status = AgentStatus.BUSY

        allowed_names = self._tool_registry.resolve(self.FUNCTION, context.platform)
        if not allowed_names:
            context.data["error"] = (
                f"For function '{self.FUNCTION}' on platform "
                f"'{context.platform}' no instruments"
            )
            self.status = AgentStatus.ERROR
            return context

        allowed_tools = self._filter_tools(context.mcp_client, allowed_names)
        if not allowed_tools:
            context.data["error"] = (
                f"There no  {allowed_names} tools on a MCP server"
            )
            self.status = AgentStatus.ERROR
            return context

        instrumented_llm = MetricsLLMClient(
            inner=context.llm_client,
            session_id=context.session_id,
            agent_name=self.name,
        )

        self._last_allowed_tools = allowed_tools
        self._last_allowed_names = allowed_names

        self._logger.info(
            "ReAct start: platform={}, function={}, tools={}",
            context.platform, self.FUNCTION,
            [t["function"]["name"] for t in allowed_tools],
        )

        rag_section = await self._retrieve_rag_context(context)

        user_prompt = self._build_initial_user_prompt(context)
        if rag_section:
            user_prompt = (
                f"{user_prompt}\n\n"
                f"РЕЛЕВАНТНЫЙ КОНТЕКСТ ИЗ БАЗЫ ЗНАНИЙ\n"
                f"{rag_section}\n"
            )

        messages = [
            {"role": "system", "content": self._build_system_prompt()},
            {"role": "user",   "content": self._build_initial_user_prompt(context)},
        ]

        previous_calls: dict[str, int] = {}
        previous_errors: set[str] = set()

        max_steps = 10
        for step in range(1, max_steps + 1):
            response = await instrumented_llm.chat_with_tools(
                messages=messages, tools=allowed_tools, temperature=0.0,
            )
            message = response["message"]
            messages.append(message)

            tool_calls = message.get("tool_calls") or []
            if not tool_calls:
                context.data["react_termination_reason"] = "completed"
                context.data["result"] = {
                    "agent": self.name,
                    "function": self.FUNCTION,
                    "platform": context.platform,
                    "status": "completed",
                    "summary": message.get("content", ""),
                    "steps": step,
                }
                self._logger.info("ReAct finished at step {}", step)
                self.status = AgentStatus.IDLE
                return context

            for tc in tool_calls:
                history = get_history_repository()
                tool_call_started = time.time()
                call_step_index = len(context.react_trace) + 1
            
                tool_name = tc["function"]["name"]
                tool_args = tc["function"]["arguments"]
                tool_call_id = tc.get("id", "")

                call_hash = self._hash_tool_call(tool_name, tool_args)

                if call_hash in previous_errors:
                    self._logger.warning(
                        "Step {} -- repeated call {} with the same arguments "
                        "after an error — blocking",
                        step, tool_name,
                    )
                    messages.append({
                        "role": "tool",
                        "tool_call_id": tool_call_id,
                        "name": tool_name,
                        "content": json.dumps({
                            "error": "Этот вызов уже выполнялся и завершился ошибкой. "
                                    "Повтор с теми же аргументами запрещён. "
                                    "Измени аргументы (например, разбей cli на атомарные "
                                    "команды без \\n) или заверши с объяснением.",
                            "blocked": True
                        }, ensure_ascii=False),
                    })
                    continue

                previous_calls[call_hash] = previous_calls.get(call_hash, 0) + 1

                if tool_name not in allowed_names:
                    messages.append({
                        "role": "tool",
                        "tool_call_id": tool_call_id,
                        "name": tool_name,
                        "content": json.dumps({
                            "error": f"Tool '{tool_name}' недоступен для функции "
                                    f"'{self.FUNCTION}' на платформе '{context.platform}'. "
                                    f"Доступны: {allowed_names}"
                        }),
                    })
                    continue

                is_write = tool_name in self.WRITE_TOOLS
                is_destructive = tool_name in self.DESTRUCTIVE_TOOLS

                validation_outcome = None
                if is_write and self._validation_service is not None:
                    validation_outcome = await self._validate_proposed_change(
                        context, tool_name, tool_args
                    )

                    if validation_outcome is None:
                        context.data.setdefault("validation_warnings", []).append(
                            f"Validation skipped for '{tool_name}' "
                            f"on platform '{context.platform}'"
                        )
                        self._logger.warning(
                            "Validation skipped for {} on {}",
                            tool_name, context.platform,
                        )
                    elif not validation_outcome.passed:
                        self._logger.warning(
                            "Validation FAILED for {} on {}: {} issues",
                            tool_name, context.platform, len(validation_outcome.issues),
                        )
                        context.data["last_validation"] = validation_outcome.model_dump()
                        messages.append({
                            "role": "tool",
                            "tool_call_id": tool_call_id,
                            "name": tool_name,
                            "content": json.dumps({
                                "error": "Validation failed — change NOT applied",
                                "issues": [
                                    {
                                        "severity": i.severity.value,
                                        "message": i.message,
                                        "device": i.device,
                                        "suggestion": i.suggestion,
                                    }
                                    for i in validation_outcome.issues
                                ],
                                "hint": "Batfish обнаружил проблемы в proposed config. "
                                        "Исправь команды и повтори вызов. "
                                        "НЕ повторяй тот же вызов без изменений.",
                            }, ensure_ascii=False),
                        })
                        context.react_trace.append({
                            "step": step,
                            "tool": tool_name,
                            "arguments": tool_args,
                            "result": {"validation_blocked": True},
                        })
                        continue
                    else:
                        context.data["last_validation"] = validation_outcome.model_dump()
                        self._logger.info(
                            "Validation passed for {} ({} issues, none critical)",
                            tool_name, len(validation_outcome.issues),
                        )

                if (is_write or is_destructive) and context.hitl_manager:
                    approved = await self._request_hitl_approval(context, tool_name, tool_args)
                    if not approved:
                        context.data["react_termination_reason"] = "hitl_rejected"
                        context.data["result"] = {
                            "agent": self.name,
                            "function": self.FUNCTION,
                            "platform": context.platform,
                            "status": "rejected",
                            "summary": f"Операция '{tool_name}' отклонена или HITL недоступен.",
                            "steps": step,
                        }
                        self.status = AgentStatus.IDLE
                        return context

                self._logger.info("Step {} -> {}({})", step, tool_name, tool_args)
                try:
                    result = await context.mcp_client.call_tool(tool_name, tool_args)

                    if tool_name == "cli_create_checkpoint" and not (isinstance(result, dict) and "error" in result):
                        if history:
                            router_name = tool_args.get("routerName", "")
                            result_data = result if isinstance(result, dict) else {}
                            history.record_checkpoint_async(CheckpointRecord(
                                session_id=context.session_id,
                                router_name=router_name,
                                checkpoint_name=result_data.get("checkpoint_name", ""),
                                path=result_data.get("path", ""),
                                source=result_data.get("source", "manual"),
                                size_bytes=result_data.get("size_bytes"),
                            ))

                    if is_write and not (isinstance(result, dict) and result.get("error")):
                        verified = await self._post_apply_verify(context, tool_name, tool_args, result)
                        if verified is not None:
                            result["post_apply_verified"] = verified
                            if verified and context.data.get("last_validation", {}).get("passed") is False:
                                outcome = "true_positive"
                            elif verified:
                                outcome = "true_negative"
                            else:
                                outcome = "false_negative"

                            history = get_history_repository()
                            if history and context.data.get("last_validation_id"):
                                history._fire_and_forget(history._pool.execute(
                                    "UPDATE validations SET outcome = $1 WHERE id = $2",
                                    outcome,
                                    context.data["last_validation_id"],
                                ))
                except Exception as e:
                    result = {"error": f"MCP tool call failed: {e}"}

                duration_ms = int((time.time() - tool_call_started) * 1000)

                if history:
                    tool_call_id = None
                    if hasattr(history, "record_tool_call"):
                        try:
                            import asyncio
                            tool_call_id = await history.record_tool_call(ToolCallRecord(
                                session_id=context.session_id,
                                step_index=call_step_index,
                                agent_name=self.name,
                                tool_name=tool_name,
                                arguments=tool_args,
                                result=result if isinstance(result, dict) else {"raw": str(result)},
                                is_write=is_write,
                                is_destructive=is_destructive,
                                success=not (isinstance(result, dict) and "error" in result),
                                duration_ms=duration_ms,
                            ))
                        except Exception as e:
                            self._logger.warning("history.record_tool_call failed: {}", e)

                    history.increment_counters_async(
                        session_id=context.session_id,
                        tool_calls=1,
                        write_calls=1 if is_write else 0,
                    )

                context.react_trace.append({
                    "step": step,
                    "tool": tool_name,
                    "arguments": tool_args,
                    "result": result,
                })

                messages.append({
                    "role": "tool",
                    "tool_call_id": tool_call_id,
                    "name": tool_name,
                    "content": json.dumps(result, ensure_ascii=False)
                        if isinstance(result, (dict, list)) else str(result),
                })

        context.data["react_termination_reason"] = "max_steps_exceeded"
        context.data["result"] = {
            "agent": self.name,
            "status": "limit_exceeded",
            "summary": f"Достигнут лимит шагов ({max_steps}).",
        }
        self._logger.warning("ReAct exceeded max_steps={}", max_steps)
        self.status = AgentStatus.IDLE
        return context


    def _filter_tools(self, mcp_client, allowed_names: List[str]) -> List[Dict[str, Any]]:
        """Из манифеста MCP оставляет только разрешённые инструменты."""
        if not mcp_client:
            self._logger.warning("_filter_tools: mcp_client is None")
            return []
        all_tools = getattr(mcp_client, "tools", {}) or {}
        self._logger.debug(
            "Available MCP tools: {}, allowed: {}",
            list(all_tools.keys()), allowed_names,
        )
        result = []
        for name in allowed_names:
            tool = all_tools.get(name)
            if not tool:
                continue
            result.append({
                "type": "function",
                "function": {
                    "name": name,
                    "description": getattr(tool, "description", ""),
                    "parameters": getattr(tool, "input_schema", {}) or {},
                },
            })
        return result
    

    async def _request_hitl_approval(
        self, context: AgentContext, tool_name: str, tool_args: Dict
    ) -> bool:
        history = get_history_repository()
        request_id = uuid4()
        requested_at = datetime.now(timezone.utc)

        try:
            is_destructive = tool_name in self.DESTRUCTIVE_TOOLS
            priority = "critical" if is_destructive else "medium"

            response = await context.hitl_manager.request_approval(
                intent=context.intent,
                project_id=context.project_id,
                commands=[{
                    "tool": tool_name,
                    "arguments": json.dumps(tool_args, ensure_ascii=False),
                }],
                validation_result=context.data.get("last_validation"),
                priority=priority,
                metadata={
                    "destructive": is_destructive,
                    "validation_skipped": bool(
                        context.data.get("validation_warnings")
                    ),
                },
            )

            decided_at = datetime.now(timezone.utc)
            wait_ms = int((decided_at - requested_at).total_seconds() * 1000)

            if history:
                history.record_hitl_async(HitlDecisionRecord(
                    session_id=context.session_id,
                    tool_call_id=None,
                    request_id=request_id,
                    tool_name=tool_name,
                    priority=priority,
                    destructive=is_destructive,
                    validation_skipped=bool(context.data.get("validation_warnings")),
                    status=response.status.value,
                    reason=response.reason,
                    requested_at=requested_at,
                    decided_at=decided_at,
                    wait_duration_ms=wait_ms,
                ))
                history.increment_counters_async(
                    session_id=context.session_id, hitl=1,
                )

            return response.status.value == "approved"
        except Exception as e:
            self._logger.error("HITL failure: {}", e)
            return False


    def _render_tools_section(self) -> str:
        tools = getattr(self, "_last_allowed_tools", []) or []
        if not tools:
            return "  (нет доступных инструментов)"

        lines = []
        for t in tools:
            fn = t.get("function", {})
            name = fn.get("name", "?")
            desc = (fn.get("description") or "").strip()
            params = fn.get("parameters", {}) or {}
            required = params.get("required", []) or []
            props = params.get("properties", {}) or {}

            line = f"  - {name}"
            if desc:
                line += f" — {desc}"
            if props:
                line += f"\n      параметры: {', '.join(props.keys())}"
            if required:
                line += f" (обязательные: {', '.join(required)})"
            lines.append(line)

        return "\n".join(lines)


    def _tool_uses_param(self, param_name: str) -> bool:
        """
        Проверяет, объявлен ли параметр param_name хотя бы в одном
        из разрешённых MCP-инструментов. Источник правды — манифест tools/list.
        """
        tools = getattr(self, "_last_allowed_tools", []) or []
        for t in tools:
            params = (t.get("function") or {}).get("parameters") or {}
            props = params.get("properties") or {}
            if param_name in props:
                return True
        return False


    def _render_scope_section(self, context: AgentContext) -> str:
        """
        Возвращает блок 'PROJECT ID: ...' только если он применим к платформе.
        Иначе — пустая строка.
        """
        if not self._tool_uses_param("projectId"):
            return ""

        value = (context.project_id or "").strip()
        if not value:
            return (
                "PROJECT ID: (не задан; передай явно, если инструмент требует projectId)\n"
            )
        return f"PROJECT ID: {value}\n"

    async def _validate_proposed_change(
        self, context: AgentContext, tool_name: str, tool_args: Dict
    ):
        """
        Возвращает ValidationResult или None, если валидация недоступна
        для данного (tool, platform).
        """
        history = get_history_repository()
        started = time.time()
        result = None

        try:
            proposed = await self._compute_proposed_state(context, tool_name, tool_args)
            if proposed is None:
                if history:
                    history.record_validation_async(ValidationRecord(
                        session_id=context.session_id,
                        tool_call_id=None,
                        tool_name=tool_name,
                        passed=True,
                        skipped=True,
                        skip_reason=f"No state merge available for {tool_name}",
                    ))
                return None

            result =  await self._validation_service.validate_configurations(
                device_configs=proposed,
                project_id=context.project_id,
                check_types=["syntax"],
            )
        
            duration_ms = int((time.time() - started) * 1000)

            if history:
                history.record_validation_async(ValidationRecord(
                    session_id=context.session_id,
                    tool_call_id=None,
                    tool_name=tool_name,
                    passed=result.passed,
                    issues=[i.model_dump() for i in result.issues],
                    duration_ms=duration_ms,
                ))
                history.increment_counters_async(
                    session_id=context.session_id, validations=1,
                )

            return result
        except Exception as e:
            self._logger.warning("Validation failed with exception: {}", e)
            return None

    async def _compute_proposed_state(
            self, context: AgentContext, tool_name: str, tool_args: Dict
        ) -> Optional[Dict[str, str]]:
            """
            Возвращает {device_name: config_text} = текущая конфигурация + proposed changes.
            None — если не удалось получить текущее состояние.
            """
            if tool_name == "gns3_apply_config":
                return await self._compute_gns3_proposed(context, tool_args)

            return None

    async def _compute_gns3_proposed(
            self, context: AgentContext, tool_args: Dict
    ) -> Optional[Dict[str, str]]:
        commands = tool_args.get("commands") or []
        if not commands:
            return None

        project_id = tool_args.get("projectId") or context.project_id
        if not project_id:
            return None

        by_device: Dict[str, List[str]] = {}
        for cmd in commands:
            device = cmd.get("device")
            cli = cmd.get("cli", "")
            if not device or not cli:
                continue
            for line in cli.replace("\r\n", "\n").replace("\r", "\n").split("\n"):
                line = line.strip()
                if line:
                    by_device.setdefault(device, []).append(line)

        if not by_device:
            return None

        proposed: Dict[str, str] = {}
        for device in by_device:
            config = await self._read_gns3_device_config(context, project_id, device)
            if config is None:
                self._logger.warning(
                    "Failed to read configuration {}, validation skipped", device
                )
                return None
            proposed[device] = config

        for device, cmds in by_device.items():
            proposed[device] = (
                proposed[device].rstrip()
                + "\n!\n! Proposed changes:\n"
                + "\n".join(cmds)
                + "\n!\nend\n"
            )

        self._logger.info(
            "Validation: proposed state for {} devices ({})",
            len(proposed), ", ".join(proposed.keys()),
        )
        return proposed


    async def _read_gns3_device_config(
        self, context: AgentContext, project_id: str, device_name: str
    ) -> Optional[str]:
        """
        Читает running-config устройства через gns3_get_device_config.
        Возвращает None при ошибке.
        """
        try:
            raw = await context.mcp_client.call_tool(
                "gns3_get_device_config",
                {"projectId": project_id, "routerName": device_name},
            )
        except Exception as e:
            self._logger.warning(
                "gns3_get_device_config failed for {}: {}", device_name, e
            )
            return None

        if isinstance(raw, dict):
            if "config" in raw and isinstance(raw["config"], str):
                return raw["config"]
            content = raw.get("content")
            if isinstance(content, list):
                for item in content:
                    if item.get("type") == "text":
                        try:
                            parsed = json.loads(item["text"])
                            config = parsed.get("config")
                            if isinstance(config, str):
                                return config
                        except Exception:
                            pass
        return None

    
    async def _post_apply_verify(
        self, context, tool_name: str, tool_args: Dict, apply_result: Dict,
    ) -> Optional[bool]:
        """
        Возвращает True (config совпадает с ожидаемым), False (не совпадает),
        None (не удалось проверить).
        """
        if tool_name != "gns3_apply_config":
            return None

        project_id = tool_args.get("projectId") or context.project_id
        commands = tool_args.get("commands", [])
        if not commands:
            return None

        by_device: Dict[str, List[str]] = {}
        for cmd in commands:
            device = cmd.get("device")
            cli = cmd.get("cli", "")
            if not device or not cli:
                continue
            by_device.setdefault(device, []).append(cli)

        if not by_device:
            return None

        all_matched = True
        for device, cmds in by_device.items():
            try:
                raw = await context.mcp_client.call_tool(
                    "gns3_get_device_config",
                    {"projectId": project_id, "routerName": device},
                )
            except Exception:
                return None

            config = self._extract_config_text(raw)
            if config is None:
                return None

            config_norm = self._normalize(config)
            for cmd in cmds:
                cmd_norm = self._normalize(cmd)
                tokens = [t for t in cmd_norm.split() if len(t) > 3]
                if not tokens:
                    continue
                matched = all(tok in config_norm for tok in tokens[:2])
                if not matched:
                    all_matched = False
                    self._logger.warning(
                        "post-apply: command '{}' not found in {} "
                        "(tokens={}, config_preview={})",
                        cmd, device, tokens[:2], config_norm[:200],
                    )
                    break

        history = get_history_repository()
        if history:
            history._fire_and_forget(history._pool.execute(
                """
                UPDATE sessions SET
                    post_apply_verifications = post_apply_verifications + 1,
                    post_apply_passed = post_apply_passed + $2,
                    post_apply_failed = post_apply_failed + $3
                WHERE session_id = $1
                """,
                context.session_id,
                1 if all_matched else 0,
                0 if all_matched else 1,
            ))

        return all_matched

    def _normalize(self, s: str) -> str:
        """lower, collapse spaces, remove punctuation noise."""
        import re
        return re.sub(r"\s+", " ", s.lower().strip())

    def _extract_config_text(self, raw) -> Optional[str]:
        if isinstance(raw, dict):
            if "config" in raw and isinstance(raw["config"], str):
                return raw["config"]
            content = raw.get("content")
            if isinstance(content, list):
                for item in content:
                    if item.get("type") == "text":
                        try:
                            import json
                            parsed = json.loads(item["text"])
                            if "config" in parsed and isinstance(parsed["config"], str):
                                return parsed["config"]
                        except Exception:
                            pass
        return None


    async def _retrieve_rag_context(self, context: AgentContext) -> Optional[str]:
        """
        Достаёт релевантные документы из RAG и форматирует их в секцию промпта.
        Возвращает None, если RAG недоступен или документов нет.
        """
        rag = getattr(context, "rag_manager", None)
        if rag is None:
            self._logger.debug("RAG: rag_manager is missing, skipping")
            return None

        nodes = context.inventory.get("nodes", []) if isinstance(context.inventory, dict) else []
        devices = [n.get("name") for n in nodes if n.get("name")]

        try:
            rag_ctx = rag.get_context_for_command_generation(
                intent=context.intent,
                devices=devices,
                platform=context.platform,
            )
        except Exception as e:
            self._logger.warning("RAG retrieval failed: {}", e)
            return None

        if not rag_ctx or not rag_ctx.documents:
            self._logger.info(
                "RAG: query='{}', platform={}, docs=0 — nothing found",
                context.intent[:60], context.platform,
            )
            return None

        self._logger.info(
            "RAG: query='{}', platform={}, docs={}, confidence={:.2f}, ids={}",
            context.intent[:60],
            context.platform,
            len(rag_ctx.documents),
            rag_ctx.confidence,
            [d.id for d in rag_ctx.documents],
        )

        context.data["rag_docs"] = [d.id for d in rag_ctx.documents]
        context.data["rag_confidence"] = rag_ctx.confidence

        try:
            from observability.metrics import metrics
            level = "high" if rag_ctx.confidence > 0.7 else (
                "medium" if rag_ctx.confidence > 0.4 else "low"
            )
            metrics.rag_hits.labels(confidence_level=level).inc()
        except Exception:
            pass

        return self._format_rag_documents(rag_ctx.documents)


    def _format_rag_documents(self, documents) -> str:
        """Форматирует документы RAG в человекочитаемую секцию промпта."""
        parts = []
        for i, doc in enumerate(documents, 1):
            meta = doc.metadata or {}
            category = meta.get("category", "")
            platform = meta.get("platform", "")
            feature = meta.get("feature", "")
            severity = meta.get("severity", "")

            tag_parts = [p for p in [category, platform, feature, severity] if p]
            tag = f"[{' / '.join(tag_parts)}] " if tag_parts else ""

            parts.append(f"{i}. {tag}{doc.content.strip()}")

        return "\n\n".join(parts)