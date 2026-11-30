from typing import Any
from loguru import logger

from .base_agent import BaseAgent, AgentRole, AgentContext, AgentStatus


class SecurityAgent(BaseAgent):
    """
    Агент по безопасности.
    Отвечает за:
    - Управление ACL (блокировка/разрешение трафика)
    - Аудит существующих ACL и привязок
    - Корреляцию логов с ACL-правилами
    - Пост-инцидентную локализацию
    """

    FUNCTION = "security"

    def __init__(self, tool_registry, validation_service=None):
        super().__init__(
            role=AgentRole.SECURITY,
            name="security_agent",
            tool_registry=tool_registry, validation_service=validation_service
        )


    def _build_system_prompt(self) -> str:
        return (
            "Ты — сетевой инженер по безопасности сети, работающий через MCP-инструменты.\n\n"
            "КРИТИЧНЫЕ ПРАВИЛА БЕЗОПАСНОСТИ:\n"
            "1. НИКОГДА не привязывай ACL к management-интерфейсу устройства\n"
            "   без ЯВНОГО указания оператора. Management-интерфейс — тот, через\n"
            "   который ты сам подключён.\n"
            "   Ты можешь потерять доступ к устройству.\n"
            "ОГРАНИЧЕНИЯ:\n"
            "- НЕ настраивай AAA, VTY, пароли, SSH-версии.\n"
            "- НЕ делай rollback.\n"
        )


    def _build_initial_user_prompt(self, context: AgentContext) -> str:
        nodes = context.inventory.get("nodes", []) if isinstance(context.inventory, dict) else []
        devices = [n.get("name") for n in nodes if n.get("name")]

        target_devices = context.data.get("target_devices") or devices
        if not isinstance(target_devices, list):
            target_devices = [target_devices] if target_devices else []
        target_devices = [d for d in target_devices if d]

        devices_str = ", ".join(devices) if devices else "нет доступных устройств"
        targets_str = ", ".join(target_devices) if target_devices else "все устройства"

        tools_section = self._render_tools_section()
        scope_section = self._render_scope_section(context)

        mgmt_hint = self._build_management_hint(nodes)

        return (
            f"НАМЕРЕНИЕ ОПЕРАТОРА: {context.intent}\n"
            f"ПЛАТФОРМА: {context.platform}\n"
            f"{scope_section}"
            f"ДОСТУПНЫЕ УСТРОЙСТВА: {devices_str}\n"
            f"ЦЕЛЕВЫЕ УСТРОЙСТВА: {targets_str}\n"
            f"{mgmt_hint}\n"
            f"ДОСТУПНЫЕ ИНСТРУМЕНТЫ:\n"
            f"{tools_section}\n"
            f"ПЛАН:\n"
            f"1. Прочитай текущее состояние ACL и интерфейсов.\n"
            f"2. Если изменение — определи точный интерфейс и правило.\n"
            f"3. Примени изменение.\n"
            f"4. Верифицируй.\n"
            f"5. Верни отчёт: что сделано, что проверено, что НЕ сохранено.\n\n"
            f"ОГРАНИЧЕНИЯ:\n"
            f"- Если задача — «проверь/покажи/аудит» — НЕ вноси изменения.\n"
            f"- Не повторяй тот же вызов после ошибки.\n"
        )

    def _build_management_hint(self, nodes: list) -> str:
        """
        Помечает management-интерфейсы в контексте.
        """
        mgmt_ifaces = []
        for n in nodes:
            name = n.get("name", "")
            if not name:
                continue
            for addr in (n.get("all_addresses") or []):
                if isinstance(addr, dict) and addr.get("role") == "management":
                    iface = addr.get("interface", "")
                    if iface:
                        mgmt_ifaces.append(f"{name}/{iface} ({addr.get('address','')})")

        if not mgmt_ifaces:
            return ""

        return (
            "MANAGEMENT-ИНТЕРФЕЙСЫ (НЕ привязывать ACL без явного указания!):\n"
            f"  {', '.join(mgmt_ifaces)}\n"
        )