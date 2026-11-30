from typing import Dict, Any, Optional
from loguru import logger
import time
from .base_agent import AgentContext
from .supervisor_agent import SupervisorAgent
from .routing_agent import RoutingAgent
from .config_generator_agent import ConfigAgent
from .execute_commands_agent import ExecuteCommandsAgent
from tools.tool_registry import ToolRegistry, build_default_registry
from .security_agent import SecurityAgent
from .network_optimizer_agent import NetworkOptimizerAgent
from .monitoring_agent import MonitoringAgent
from uuid import UUID
from observability.metrics import metrics
from history import get_history_repository


class AgentOrchestrator:
    """
    Инициализирует конвейер состояний и инжектирует инфраструктурные сервисы.
    """
    
    def __init__(self,
                 mcp_client=None,
                 llm_client=None,
                 rag_manager=None,
                 validation_service=None,
                 hitl_manager=None,
                 tool_registry: Optional[ToolRegistry] = None):

        self.mcp_client = mcp_client
        self.llm_client = llm_client
        self.rag_manager = rag_manager
        self.validation_service = validation_service
        self.hitl_manager = hitl_manager
        self.tool_registry = tool_registry or build_default_registry()

        self.supervisor = SupervisorAgent(
            llm_client=llm_client,
            tool_registry=self.tool_registry,
        )

        common = dict(
            tool_registry=self.tool_registry,
            validation_service=validation_service,
        )

        self.agents = {
            "routing": RoutingAgent(**common),
            "config": ConfigAgent(**common),
            "execute_commands": ExecuteCommandsAgent(**common),
            "security": SecurityAgent(**common),
            "network_optimizer": NetworkOptimizerAgent(**common),
            "monitoring": MonitoringAgent(**common)
        }

        for role_name, agent_instance in self.agents.items():
            self.supervisor.register_agent(role_name, agent_instance)

        self._initialized = False
        logger.info(
            "AgentOrchestrator: {} agents, validation_service={}",
            len(self.agents),
            "ON" if validation_service else "OFF",
        )

    async def initialize(self):
        logger.info("Initializing AgentOrchestrator...")
        try:
            if hasattr(self.supervisor, "initialize"):
                await self.supervisor.initialize()
            for name, agent in self.agents.items():
                if hasattr(agent, "initialize"):
                    await agent.initialize()
                logger.info(f"Agent '{name}' is ready")
            self._initialized = True
        except Exception as e:
            logger.error(f"Init error: {e}")
            self._initialized = False
            raise

    async def process_intent(
        self,
        intent: str,
        project_id: str,
        platform: str,
        inventory: Dict[str, Any],
        session_id: UUID,
    ) -> Dict[str, Any]:
        started_ts = time.time()

        if not self._initialized:
            await self.initialize()

        context = AgentContext(
            session_id=session_id,
            project_id=project_id,
            intent=intent,
            inventory=inventory,
            platform=platform,
            mcp_client=self.mcp_client,
            llm_client=self.llm_client,
            rag_manager=self.rag_manager,
            validation_service=self.validation_service,
            hitl_manager=self.hitl_manager,
        )

        try:
            context = await self.supervisor.process(context)
            duration_ms = int((time.time() - started_ts) * 1000)

            is_success = "error" not in context.data
            result_block = context.data.get("result") or {}
            result_status = (
                result_block.get("status")
                if isinstance(result_block, dict) else None
            )

            if "error" in context.data:
                final_status = "error"
            elif result_status in ("rejected", "cancelled"):
                final_status = result_status
            elif is_success:
                final_status = "success"
            else:
                final_status = "unknown"

            task_type = context.data.get("task_type", "unknown")

            apply_result = None
            for step in context.react_trace:
                tool = step.get("tool", "")
                if "apply_config" in tool or "patch_config" in tool:
                    apply_result = step.get("result")
                    break

            history = get_history_repository()
            if history:
                history.update_session_async(
                    session_id=session_id,
                    status=final_status,
                    task_type=task_type,
                    duration_ms=duration_ms,
                    react_termination_reason=context.data.get("react_termination_reason"),
                    react_step_count=len(context.react_trace),
                )

            try:
                metrics.sessions_total.labels(
                    platform=platform,
                    status=final_status,
                    termination_reason=context.data.get("react_termination_reason", "unknown"),
                ).inc()

                metrics.session_duration.labels(
                    platform=platform,
                    task_type=task_type,
                ).observe(duration_ms / 1000.0)

                metrics.react_steps.labels(
                    agent=context.data.get("last_agent", "unknown"),
                    function=task_type,
                ).observe(len(context.react_trace))
            except Exception as e:
                logger.warning("Metrics recording failed: {}", e)

            return {
                "status": "success" if is_success else "error",
                "intent": intent,
                "project_id": project_id,
                "platform": platform,
                "task_type": task_type,
                "duration_ms": duration_ms,
                "commands": context.commands,
                "react_trace": context.react_trace,
                "apply_result": apply_result,
                "result": result_block,
                "error": context.data.get("error"),
            }

        except Exception as e:
            duration_ms = int((time.time() - started_ts) * 1000)
            logger.exception("Orchestrator error: {}", e)

            history = get_history_repository()
            if history:
                history.update_session_async(
                    session_id=session_id,
                    status="error",
                    error_message=str(e),
                    duration_ms=duration_ms,
                )

            return {
                "status": "error",
                "intent": intent,
                "project_id": project_id,
                "platform": platform,
                "error": str(e),
                "react_trace": context.react_trace if context else [],
            }

    async def get_status(self):
        return {
            "initialized": self._initialized,
            "supervisor": self.supervisor.get_status(),
            "agents": {name: agent.get_status() for name, agent in self.agents.items()},
        }

    async def close(self):
        if hasattr(self.supervisor, "close"):
            await self.supervisor.close()
        for name, agent in self.agents.items():
            if hasattr(agent, "close"):
                await agent.close()
        self._initialized = False