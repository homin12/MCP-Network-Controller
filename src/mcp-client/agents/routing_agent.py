from loguru import logger
from .base_agent import BaseAgent, AgentRole, AgentContext


class RoutingAgent(BaseAgent):
    FUNCTION = "routing"

    def __init__(self, tool_registry, validation_service=None):
        super().__init__(AgentRole.ROUTING, "routing_agent", tool_registry, validation_service=validation_service)

    def _build_system_prompt(self) -> str:
        return (
            "Ты — сетевой инженер по маршрутизации.\n"
            "Работай пошагово: сначала прочитай текущее состояние через *_get_* инструменты, "
            "затем сгенерируй изменения через *_patch_* или *_apply_*.\n"
            "После применения — прочитай конфигурацию повторно и проверь результат.\n"
            "Используй только те инструменты, что тебе переданы.\n"
            "Устройства задаются бизнес-именем, платформа уже известна из контекста."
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

        return (
            f"Намерение оператора: {context.intent}\n"
            f"Платформа: {context.platform}\n"
            f"{scope_section}"
            f"ДОСТУПНЫЕ УСТРОЙСТВА: {devices_str}\n"
            f"ЦЕЛЕВЫЕ УСТРОЙСТВА: {targets_str}\n\n"
            f"ДОСТУПНЫЕ ИНСТРУМЕНТЫ:\n"
            f"{tools_section}\n"
            f"План действий:\n"
            f"1. Прочитай текущую конфигурацию маршрутизации на каждом целевом устройстве.\n"
            f"2. Сгенерируй и примени изменения.\n"
            f"3. Прочитай конфигурацию повторно, подтверди что изменения применились.\n"
            f"4. Верни краткое резюме: что изменено, где, подтверждение."
        )