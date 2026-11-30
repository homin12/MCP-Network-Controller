from loguru import logger
from .base_agent import BaseAgent, AgentRole, AgentContext


class ExecuteCommandsAgent(BaseAgent):
    FUNCTION = "execute"

    def __init__(self, tool_registry, validation_service=None):
        super().__init__(AgentRole.EXECUTE_COMMANDS, "execute_agent", tool_registry, validation_service=validation_service)

    def _build_system_prompt(self) -> str:
        return (
            "Ты выполняешь read-only запросы: show-команды, чтение состояния, ping.\n"
            "Никаких изменений конфигурации.\n"
            "Используй ТОЛЬКО инструменты, переданные в этой сессии. "
            "Не придумывай имена инструментов и их аргументы.\n"
            "Устройства задаются бизнес-именем; платформа уже известна из контекста."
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
            f"НАМЕРЕНИЕ ОПЕРАТОРА: {context.intent}\n"
            f"ПЛАТФОРМА: {context.platform}\n"
            f"{scope_section}"
            f"ДОСТУПНЫЕ УСТРОЙСТВА: {devices_str}\n"
            f"ЦЕЛЕВЫЕ УСТРОЙСТВА: {targets_str}\n\n"
            f"ДОСТУПНЫЕ ИНСТРУМЕНТЫ (используй ТОЛЬКО их):\n"
            f"{tools_section}\n"
            f"ПОРЯДОК РАБОТЫ:\n"
            f"1. Для каждого целевого устройства прочитай его состояние (конфигурацию, "
            f"интерфейсы или операционные данные) через подходящий инструмент из списка выше.\n"
            f"2. Проанализируй полученные данные.\n"
            f"3. Верни краткое резюме согласно намерению пользователя.\n\n"
            f"ОГРАНИЧЕНИЯ:\n"
            f"- Не повторяй вызов, если результат уже получен.\n"
            f"- Если инструмент вернул ошибку — не повторяй тот же вызов, "
            f"попробуй другой доступный инструмент или заверши с объяснением.\n"
        )