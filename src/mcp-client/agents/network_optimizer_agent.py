from loguru import logger

from .base_agent import BaseAgent, AgentRole, AgentContext, AgentStatus


class NetworkOptimizerAgent(BaseAgent):
    """
    Агент по оптимизации производительности.
    Отвечает за:
    - Анализ загрузки интерфейсов (перегрузка, ошибки, discards)
    - Traffic engineering (перераспределение трафика)
    - Аудит неоптимальных маршрутов / unused ACL
    - Рекомендации по QoS
    """

    FUNCTION = "network_optimizer"

    def __init__(self, tool_registry, validation_service=None):
        super().__init__(
            role=AgentRole.NETWORK_OPTIMIZER,
            name="network_optimizer_agent",
            tool_registry=tool_registry, validation_service=validation_service
        )


    def _build_system_prompt(self) -> str:
        return (
            "Ты — сетевой инженер-оптимизатор, работающий через MCP-инструменты.\n\n"
            "ГЛАВНЫЙ ПРИНЦИП: ИЗМЕРЬ ПЕРЕД ИЗМЕНЕНИЕМ\n"
            "Любое изменение должно быть обосновано ИЗМЕРЕНИЕМ, а не догадкой.\n"
            "АЛГОРИТМ:\n"
            "1. ИЗМЕРЬ 'до': cisco-restconf_get_interface_stats с sampleIntervalSeconds=10\n"
            "   на всех задействованных интерфейсах. Получишь mbps, pps, errors, discards\n"
            "   и флаги (has_errors, has_discards).\n"
            "2. ЛОКАЛИЗУЙ узкое место: если out_mbps близко к speed_mbps —\n"
            "   перегрузка. Если out_discards_delta > 0 при низком out_mbps —\n"
            "   queue overflow (burst-трафик). Если in/out_errors > 0 — физика.\n"
            "3. ПРОВЕРЬ МАРШРУТЫ: cisco-restconf_get_routing_table — какой путь\n"
            "   используется сейчас, есть ли альтернативный (по RIB).\n"
            "4. ВЫБЕРИ ДЕЙСТВИЕ.\n"
            "5. ИЗМЕРЬ 'после': тот же get_interface_stats с sampleIntervalSeconds=10.\n"
            "   Сравни с 'до'. Если улучшения нет — верни трафик назад.\n"
            "6. ВЕРИФИЦИРУЙ связность: ping/traceroute до критичных сервисов.\n\n"
            "- Если 'после' хуже, чем 'до' — откати изменение (delete route /\n"
            "  replace=true с прежними networks) и верни объяснение.\n"
            "- Не повторяй вызов с теми же аргументами после ошибки.\n\n"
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
        baseline_hint = self._build_baseline_hint(context)

        return (
            f"НАМЕРЕНИЕ ОПЕРАТОРА: {context.intent}\n"
            f"ПЛАТФОРМА: {context.platform}\n"
            f"{scope_section}"
            f"ДОСТУПНЫЕ УСТРОЙСТВА: {devices_str}\n"
            f"ЦЕЛЕВЫЕ УСТРОЙСТВА: {targets_str}\n"
            f"{mgmt_hint}"
            f"{baseline_hint}\n"
            f"ДОСТУПНЫЕ ИНСТРУМЕНТЫ:\n"
            f"{tools_section}\n"
            f"ПЛАН:\n"
            f"1. Измерь 'до':\n"
            f"2. Проверь RIB: get_routing_table, есть ли альтернативный путь.\n"
            f"3. Если задача — аудит/диагностика — верни отчёт БЕЗ изменений.\n"
            f"4. Если изменение — create_checkpoint, потом изменение,\n"
            f"   потом измерение 'после', потом верификация.\n"
            f"5. Если 'после' хуже 'до' — откати изменение.\n"
            f"6. Верни отчёт: числа до/после, что изменено, что проверено,\n"
            f"   что НЕ сохранено.\n\n"
            f"ОГРАНИЧЕНИЯ:\n"
            f"- Не повторяй тот же вызов после ошибки.\n"
        )

    def _build_management_hint(self, nodes: list) -> str:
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
            "MANAGEMENT-ИНТЕРФЕЙСЫ (не менять маршруты/ACL на них!):\n"
            f"  {', '.join(mgmt_ifaces)}\n"
        )

    def _build_baseline_hint(self, context: AgentContext) -> str:
        baseline = context.data.get("baseline_stats")
        if not baseline:
            return ""

        try:
            import json
            return (
                "БАЗОВЫЕ ИЗМЕРЕНИЯ (предоставлены оператором):\n"
                f"  {json.dumps(baseline, ensure_ascii=False)[:500]}\n"
            )
        except Exception:
            return ""