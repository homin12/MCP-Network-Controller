from enum import Enum
from typing import Dict, List, Any, Optional
from loguru import logger
from pydantic import BaseModel, Field
from llm.llm_metrics import MetricsLLMClient
from .base_agent import BaseAgent, AgentRole, AgentContext, AgentStatus
from history import get_history_repository, EventRecord


class TaskType(str, Enum):
    INFORMATIONAL = "informational"
    ROUTING = "routing"
    CONFIG = "config"
    VALIDATION = "validation"
    EXECUTE_COMMANDS = "execute_commands"
    SECURITY = "security"
    OPTIMIZATION = "optimization"
    MIXED = "mixed"
    MONITORING = "monitoring"


class IntentAnalysis(BaseModel):
    task_type: TaskType = Field(description="Тип сетевой задачи")
    target_devices: List[str] = Field(default_factory=list)
    requires_config: bool = Field(default=False)
    requires_validation: bool = Field(default=False)
    reasoning: str = Field(description="Логическое обоснование")


class SupervisorAgent(BaseAgent):
    """Классифицирует намерение и маршрутизирует к специализированному агенту."""

    FUNCTION = "supervisor"

    def __init__(self, llm_client=None, tool_registry=None, validation_service=None):
        super().__init__(
            role=AgentRole.SUPERVISOR,
            name="supervisor_agent",
            tool_registry=tool_registry, validation_service=validation_service
        )
        self.llm_client = llm_client
        self._agents: Dict[str, BaseAgent] = {}
        self._initialized = False
        self._analysis_timeout = 600


    def register_agent(self, role_key: str, agent: BaseAgent) -> None:
        """Регистрирует специализированного агента по ключу роли."""
        self._agents[role_key] = agent
        self._logger.info(f"Agent registered: {role_key} -> {agent.name}")


    def _build_system_prompt(self) -> str:
        return ""

    def _build_initial_user_prompt(self, context: AgentContext) -> str:
        return ""


    async def initialize(self) -> None:
        for name, agent in self._agents.items():
            if hasattr(agent, "initialize"):
                await agent.initialize()
        self._initialized = True
        self._logger.info(
            f"Supervisor is ready. Agents registered:{len(self._agents)}"
        )


    async def process(self, context: AgentContext) -> AgentContext:
        self.status = AgentStatus.BUSY

        try:
            analysis = await self._analyze_intent_with_timeout(
                context.intent, context.inventory, context.session_id
            )

            if not analysis:
                context.data["error"] = "Классификация намерения вернула пустой результат"
                self.status = AgentStatus.IDLE
                return context

            context.data.update({
                "task_type": analysis.task_type.value,
                "target_devices": analysis.target_devices,
                "requires_config": analysis.requires_config,
                "requires_validation": analysis.requires_validation,
                "reasoning": analysis.reasoning,
            })

            history = get_history_repository()
            if history:
                history.update_session_async(
                    session_id=context.session_id,
                    task_type=analysis.task_type.value,
                )
                history.record_event_async(EventRecord(
                    session_id=context.session_id,
                    event_type="classified",
                    payload={
                        "task_type": analysis.task_type.value,
                        "target_devices": analysis.target_devices,
                        "reasoning": analysis.reasoning,
                    },
                ))

            self._logger.info(
                f"Intent classified: task={analysis.task_type.value}, "
                f"platform={context.platform}, devices={analysis.target_devices}"
            )

            if analysis.task_type == TaskType.INFORMATIONAL:
                return self._handle_informational(context)

            role_key = self._task_to_agent_key(analysis.task_type)
            if role_key not in self._agents:
                context.data["error"] = (
                    f"Агент '{role_key}' не зарегистрирован. "
                    f"Доступные: {list(self._agents.keys())}"
                )
                self.status = AgentStatus.ERROR
                return context

            agent = self._agents[role_key]
            self._logger.info(f"Delegating to agent: {agent.name}")
            context = await agent.process(context)

            self.status = AgentStatus.IDLE
            return context

        except Exception as e:
            self._logger.exception(f"Supervisor Error: {e}")
            self.status = AgentStatus.ERROR
            context.data["error"] = str(e)
            return context

    def _task_to_agent_key(self, task: TaskType) -> str:
        return {
            TaskType.ROUTING: "routing",
            TaskType.CONFIG: "config",
            TaskType.EXECUTE_COMMANDS: "execute_commands",
            TaskType.SECURITY: "security",
            TaskType.OPTIMIZATION: "network_optimizer",
            TaskType.VALIDATION: "config",
            TaskType.MONITORING: "monitoring",
        }.get(task, "config")

    def _handle_informational(self, context: AgentContext) -> AgentContext:
        nodes = context.inventory.get("nodes", []) if isinstance(context.inventory, dict) else []
        context.data["result"] = {
            "type": "informational",
            "devices": [
                {"name": n.get("name"), "status": n.get("status"), "type": n.get("type", "router")}
                for n in nodes
            ],
            "count": len(nodes),
        }
        self.status = AgentStatus.IDLE
        return context


    async def _analyze_intent_with_timeout(
        self, intent: str, inventory: Dict[str, Any], session_id
    ) -> Optional[IntentAnalysis]:
        import asyncio
        try:
            return await asyncio.wait_for(
                self._analyze_intent(intent, inventory, session_id),
                timeout=self._analysis_timeout,
            )
        except asyncio.TimeoutError:
            self._logger.error(f"Classification timeout ({self._analysis_timeout}с)")
            return None

    async def _analyze_intent(
        self, intent: str, inventory: Dict[str, Any], session_id
    ) -> Optional[IntentAnalysis]:
        nodes = inventory.get("nodes", []) if isinstance(inventory, dict) else []
        devices = [n.get("name") for n in nodes if n.get("name")]
        devices_str = ", ".join(devices) if devices else "нет устройств"

        prompt = f"""
Проанализируй запрос сетевого оператора и определи ТИП ЗАДАЧИ.

ЗАПРОС: "{intent}"
ДОСТУПНЫЕ УСТРОЙСТВА: [{devices_str}]

КАТЕГОРИИ:
1. "informational" — запрос информации (покажи, какие устройства, список, статус)
2. "execute_commands" — выполнение show-команд (show ip interface, show running-config)
3. "routing" — настройка протоколов маршрутизации (OSPF, BGP, статические маршруты)
4. "config" — изменение конфигурации интерфейсов, VLAN, системных параметров
5. "security" — ACL, firewall, VPN
6. "optimization" — QoS, балансировка, traffic engineering
7. "monitoring" — наблюдение, проверка состояния, аудит, диагностика без изменений
   (проверь, покажи статус, найди проблему, есть ли аномалии, что не так)
8. "mixed" — комплексный запрос

Верни JSON с полями: task_type, target_devices, requires_config, requires_validation, reasoning.
"""
        try:
            if self.llm_client:
                instrumented = MetricsLLMClient(
                    inner=self.llm_client,
                    session_id=session_id,
                    agent_name="supervisor_agent",
                )
                return await instrumented.generate_structured(
                    prompt=prompt,
                    response_model=IntentAnalysis,
                    system_prompt="Ты — диспетчер сетевых задач. Отвечай строго JSON.",
                )
            return None
        except Exception as e:
            self._logger.error(f"LLM classification error: {e}")
            return None

    async def close(self) -> None:
        for name, agent in self._agents.items():
            if hasattr(agent, "close"):
                await agent.close()
        self._initialized = False
        self._logger.info("Supervisor is closed")