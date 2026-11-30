from loguru import logger

from .base_agent import BaseAgent, AgentRole, AgentContext


class ConfigAgent(BaseAgent):
    FUNCTION = "config"

    def __init__(self, tool_registry, validation_service=None):
        super().__init__(AgentRole.CONFIG, "config_agent", tool_registry,validation_service=validation_service)

    def _build_system_prompt(self) -> str:
        return (
            "Ты — сетевой инженер, работающий через MCP-инструменты.\n\n"
            "КРИТИЧЕСКИ ВАЖНО:\n"
            "- Ты НЕ пишешь команды текстом в ответе. Ты вызываешь инструменты.\n"
            "- На каждом шаге ты обязан либо вызвать инструмент, либо дать "
            "финальный ответ ТОЛЬКО после того, как изменение применено и проверено.\n"
            "- Каждая команда в массиве 'commands' должна быть ОДНОЙ атомарной "
            "строкой Cisco IOS. НЕ используй \\n внутри cli.\n"
            "- Если задача требует изменения конфигурации — сначала прочитай текущее "
            "состояние через *_get_*, затем примени изменение через *_apply_* или *_patch_*, "
            "затем снова прочитай и подтверди результат.\n"
            "- Устройства и их IP уже известны системе — не придумывай их.\n"
            "- Не отказывайся от задачи и не объясняй, что не можешь — просто вызови "
            "подходящий инструмент.\n"
        )

    def _build_initial_user_prompt(self, context: AgentContext) -> str:
        nodes = context.inventory.get("nodes", []) if isinstance(context.inventory, dict) else []
        devices = [n.get("name") for n in nodes if n.get("name")]
        target_devices = context.data.get("target_devices") or devices
        if not isinstance(target_devices, list):
            target_devices = [target_devices] if target_devices else []
        target_devices = [d for d in target_devices if d]

        tools_section = self._render_tools_section()
        scope_section = self._render_scope_section(context)

        return (
            f"НАМЕРЕНИЕ ОПЕРАТОРА: {context.intent}\n"
            f"ПЛАТФОРМА: {context.platform}\n"
            f"{scope_section}"
            f"ЦЕЛЕВЫЕ УСТРОЙСТВА: {', '.join(target_devices) or 'все'}\n\n"
            f"ДОСТУПНЫЕ ИНСТРУМЕНТЫ (используй ТОЛЬКО их):\n"
            f"{tools_section}\n"
            f"ПОРЯДОК РАБОТЫ:\n"
            f"1. Сначала прочитай текущее состояние каждого целевого устройства "
            f"через read-инструмент из списка.\n"
            f"2. Определи команды или изменения и примени их через инструменты "
            f"из списка.\n"
            f"3. Прочитай состояние повторно и подтверди, что изменения применились.\n"
            f"4. Верни краткое резюме.\n\n"
            f"ОГРАНИЧЕНИЯ:\n"
            f"- Не повторяй вызов с теми же аргументами после ошибки — "
            f"измени подход или заверши с объяснением.\n"
        )