from loguru import logger

from .base_agent import BaseAgent, AgentRole, AgentContext, AgentStatus


class MonitoringAgent(BaseAgent):
    """
    Агент мониторинга сети.
    Read-only: собирает состояние, обнаруживает аномалии, коррелирует,
    формирует структурированный отчёт и рекомендует действие.
    Не вносит изменений.
    """

    FUNCTION = "monitoring"

    THRESHOLDS = {
        "utilization_warning": 70.0,
        "utilization_critical": 85.0,
        "error_ppm_warning": 100,
        "error_ppm_critical": 1000,
        "discard_ppm_warning": 500,
        "discard_ppm_critical": 5000,
        "recent_come_up_seconds": 60,
    }

    def __init__(self, tool_registry, validation_service=None):
        super().__init__(
            role=AgentRole.MONITORING,
            name="monitoring_agent",
            tool_registry=tool_registry, validation_service=validation_service
        )


    def _build_system_prompt(self) -> str:
        return (
            "Ты — сетевой инженер мониторинга сети, работающий через MCP-инструменты.\n\n"
            "У тебя только read-инструменты. Ты НЕ можешь и НЕ пытаешься ничего изменить.\n"
            "Если задача требует изменений — сформируй рекомендацию.\n\n"
            "АЛГОРИТМ МОНИТОРИНГА:\n"
            "1. ОБЛАСТЬ ПРОВЕРКИ:\n"
            "   - Какой scope: все устройства / конкретное / конкретный интерфейс?\n"
            "   - Что известно из inventory (list devices, all_addresses)\n"
            "2. СБОР ДАННЫХ (минимум 2 источника для корреляции)\n"
            "3. ОБНАРУЖЕНИЕ АНОМАЛИЙ (см. пороги ниже):\n"
            "   - Перегрузка: out_mbps / speed_mbps > 70% (warning) / 85% (critical)\n"
            "   - Ошибки: has_errors=true; in/out_error_ppm > 100 (w) / 1000 (crit)\n"
            "   - Дропы: has_discards=true; discard_ppm > 500 (w) / 5000 (crit)\n"
            "   - Флаппинг: flapping_detected=true → critical\n"
            "   - Admin up + Oper down: critical (физическая проблема)\n"
            "   - Recently came up (<60s): warning (потенциальный флаппинг)\n"
            "   - Severity 0-3 в логах: critical; severity 4: warning\n"
            "4. КОРРЕЛЯЦИЯ (не отчитывайся по одному сигналу):\n"
            "   - «Gi2 упал» (один сигнал stats) — weak evidence\n"
            "   - «Gi2 down + %LINK-3-UPDOWN в логах + OSPF ADJCHG DOWN за 2 мин»\n"
            "     — confirmed. Только это достойно critical-находки.\n"
            "   - «Один traceroute timeout на промежуточном хопе» — норма, не алерт.\n"
            "5. ФОРМИРОВАНИЕ ОТЧЁТА:\n"
            "   - findings[]: severity (ok/warning/critical), category, device, evidence\n"
            "   - Каждая находка — с конкретными цифрами, не «возможно, проблема»\n"
            "   - recommendations[]: конкретное действие\n"
            "6. ЭСКАЛАЦИЯ (обязательна при critical):\n"
            "АНТИ-ЛОЖНЫЕ-СРАБАТЫВАНИЯ:\n"
            "- Промежуточные hop'ы traceroute часто timeout из-за ICMP rate-limit — не алерт,\n"
            "  если конечная цель достигнута (reached=true).\n"
            "- Единичная syslog severity 5 (NOTICE) — не алерт.\n"
            "- Нулевые discards/errors при высоком mbps — это норма (линия справляется).\n"
            "- Если задача «проверь» — не изобретай проблему. «Всё в норме» —\n"
            "  это валидный ответ.\n\n"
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
        thresholds_hint = self._build_thresholds_hint()

        return (
            f"НАМЕРЕНИЕ ОПЕРАТОРА: {context.intent}\n"
            f"ПЛАТФОРМА: {context.platform}\n"
            f"{scope_section}"
            f"ДОСТУПНЫЕ УСТРОЙСТВА: {devices_str}\n"
            f"ЦЕЛЕВЫЕ УСТРОЙСТВА: {targets_str}\n"
            f"{mgmt_hint}"
            f"{baseline_hint}"
            f"{thresholds_hint}\n"
            f"ДОСТУПНЫЕ ИНСТРУМЕНТЫ:\n"
            f"{tools_section}\n"
            f"ПЛАН:\n"
            f"1. Определи scope проверки.\n"
            f"2. Собери данные согласно намерению.\n"
            f"3. Обнаружь аномалии по порогам выше.\n"
            f"4. Коррелируй сигналы — не отчитывайся по одному.\n"
            f"5. Сформируй findings по severity (ok/warning/critical) с evidence.\n"
            f"6. Для critical — обязательная рекомендация эскалации.\n\n"
            f"ОГРАНИЧЕНИЯ:\n"
            f"- Не повторяй тот же вызов после ошибки.\n"
            f"- Если нет инструмента — честно скажи об этом.\n"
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
            "MANAGEMENT-ИНТЕРФЕЙСЫ (наблюдаем, но не эскалируем как critical-«сломан»):\n"
            f"  {', '.join(mgmt_ifaces)}\n"
        )

    def _build_baseline_hint(self, context: AgentContext) -> str:
        """
        Если оператор передал ожидания/предыдущие замеры то используем для сравнения.
        Пример: context.data["baseline"] = {"Router-A/Gi2": {"out_mbps": 0.1}}
        """
        baseline = context.data.get("baseline")
        if not baseline:
            return ""

        try:
            import json
            return (
                "БАЗОВЫЕ ОЖИДАНИЯ (оператор):\n"
                f"  {json.dumps(baseline, ensure_ascii=False)[:600]}\n"
                "  Сравни текущее состояние с базой. Deviation > 50% по метрике — warning.\n"
            )
        except Exception:
            return ""

    def _build_thresholds_hint(self) -> str:
        t = self.THRESHOLDS
        return (
            "ПОРОГИ (для этой сессии):\n"
            f"  Перегрузка: warning >{t['utilization_warning']}%, "
            f"critical >{t['utilization_critical']}% от speed_mbps\n"
            f"  Errors: warning PPM >{t['error_ppm_warning']}, "
            f"critical PPM >{t['error_ppm_critical']}\n"
            f"  Discards: warning PPM >{t['discard_ppm_warning']}, "
            f"critical PPM >{t['discard_ppm_critical']}\n"
            f"  Recently came up: <{t['recent_come_up_seconds']}s → warning\n"
            f"  Flapping: detected → critical\n"
        )