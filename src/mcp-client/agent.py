import json
from typing import Dict, List, Any, Optional, Literal
from loguru import logger

from mcp_client import create_mcp_client
from llm.llm_factory import LLMClient, create_llm_client
from rag import RAGManager
from validator.validator_service import ValidationService
from hitl.manager import HITLManager
from agents import AgentOrchestrator
from tools.tool_registry import build_default_registry
from inventory import create_inventory_provider
import time
from uuid import uuid4
from history import (
    get_history_repository, SessionRecord, EventRecord,
)


class NetworkAgent: 
        
    def __init__(self, config: Dict[str, Any]):
        self.config = config
        self.mcp_client: Optional[Any] = None
        self.project_id = config.get("project_id", "")
        self._initialized = False
        
        # Конфигурация RAG.
        rag_config = config.get("rag", {})
        self.rag_enabled = rag_config.get("enabled", True)
        self.rag_manager: Optional[RAGManager] = None
        self.rag_config_cached = rag_config  

        self.llm_client: LLMClient = create_llm_client(config.get("llm", {}))

        # Конфигурация Human-in-the-Loop.
        hitl_config = config.get("hitl", {})
        self.hitl_enabled = hitl_config.get("enabled", True)
        self.hitl_manager = HITLManager(
            approval_timeout=hitl_config.get("timeout", 300),
            auto_approve_if_validated=hitl_config.get("auto_approve", False)
        )

        # Конфигурация Batfish.
        val_config = config.get("validation", {})
        self.validation_enabled = val_config.get("enabled", True)
        
        self.validation_service = ValidationService(
            batfish_host=val_config.get("batfish_host", "http://batfish:9996/v2"),
            network_name=val_config.get("network_name", "gns3_telecom_network"),
            batfish_enabled=self.validation_enabled
        )
        self._validation_initialized = False
        self.orchestrator: Optional[AgentOrchestrator] = None

        logger.info("NetworkAgent has been successfully created.")


    async def initialize(self):
        logger.info("Initializing Batfish...")
        
        if self.validation_enabled and hasattr(self, "validation_service"):
            try:
                await self.validation_service.initialize()
                self._validation_initialized = True
                logger.info("Batfish has been successfully initialized.")
            except Exception as e:
                logger.error(f"Batfish validator startup error: {e}")
                self.validation_enabled = False
                self._validation_initialized = False
        else:
            logger.info("Validation disabled, skipping")

        logger.info("RAG Initialization...")
        
        if self.rag_enabled and not self.rag_manager:
            try:
                force_rebuild = self.rag_config_cached.get("force_rebuild", False)
                self.rag_manager = RAGManager(
                    persist_directory=self.rag_config_cached.get("persist_directory", "./rag_data"),
                    collection_name=self.rag_config_cached.get("collection_name", "network_commands"),
                    project_id=self.project_id,
                    auto_load=True,
                    force_rebuild=force_rebuild
                )
                info = self.rag_manager.get_collection_info()
                logger.info(f"RAG base connected. Records in the index: {info.get('count', 0)}")
            except Exception as e:
                logger.error(f"RAG init error: {e}")
                self.rag_manager = None
                self.rag_enabled = False
        else:
            logger.info("RAG is disabled")

        logger.info("Connecting to MCP server...")
        
        mcp_config = self.config.get("mcp", {})
        self.mcp_client = create_mcp_client(mcp_config)
        await self.mcp_client.connect()
        
        logger.info(f"MCP client connected to {mcp_config.get('server_url')}")
        logger.info("MCP Tool Manifest:")
        for name, tool in self.mcp_client.tools.items():
            logger.info(f"  - {name}: {tool.description}")

        logger.info("Initializing the multi-agent core...")
        
        self.orchestrator = AgentOrchestrator(
            mcp_client=self.mcp_client,
            llm_client=self.llm_client,
            rag_manager=self.rag_manager,
            hitl_manager=self.hitl_manager,
            validation_service=self.validation_service if self.validation_enabled else None,
            tool_registry=build_default_registry()
        )
        
        await self.orchestrator.initialize()
        
        status = await self.orchestrator.get_status()
        logger.info("Agent status in the system:")
        logger.info(f"   Supervisor: {status['supervisor']['status']}")
        for name, agent_status in status['agents'].items():
            logger.info(f"   - {name}: {agent_status['status']}")

        try:
            from observability.metrics import metrics
            if self.rag_manager:
                info = self.rag_manager.get_collection_info()
                metrics.update_rag_collection_size(info.get('count', 0))
            metrics.update_mcp_servers(1)
        except ImportError:
            pass

        self._initialized = True
        
        return self

    
    async def process_intent(
        self, intent_text: str, platform: str, project_id: Optional[str] = None
    ) -> Dict[str, Any]:
        if not self._initialized:
            await self.initialize()

        pid = project_id or self.project_id
        if not pid:
            raise ValueError("Project ID не указан")
        if not platform:
            raise ValueError("Platform не указана")

        session_id = uuid4()
        history = get_history_repository()
        started_ts = time.time()

        if history:
            try:
                await history.create_session(SessionRecord(
                    session_id=session_id,
                    platform=platform,
                    project_id=pid,
                    intent_text=intent_text,
                    metadata={"source": "api"},
                ))
                history.record_event_async(EventRecord(
                    session_id=session_id,
                    event_type="intent_received",
                    payload={"intent": intent_text, "platform": platform},
                ))
            except Exception as e:
                logger.warning("Failed to create session in DB: {}", e)
                history = None

        try:
            inventory = await self._get_inventory(pid, platform)
            nodes = inventory.get("nodes", [])
            logger.info(
                "Inventory [{}]: {} devices (source={}, warning={})",
                platform, len(nodes),
                inventory.get("source", "unknown"),
                inventory.get("warning") or "—",
            )
            for node in nodes[:5]:
                logger.info("   - Node: {} | Status: {}", node.get("name"), node.get("status"))
        except Exception as e:
            logger.error("Failed to collect inventory for platform '{}': {}", platform, e)
            return {
                "status": "error",
                "intent": intent_text,
                "project_id": pid,
                "platform": platform,
                "error": f"Inventory collection failed: {e}",
            }

        logger.info("Delegating the task to the multi-agent core...")
        try:
            result = await self.orchestrator.process_intent(
                intent=intent_text,
                project_id=pid,
                platform=platform,
                inventory=inventory,
                session_id=session_id
            )

            duration_ms = int((time.time() - started_ts) * 1000)
            if history:
                history.update_session_async(
                    session_id=session_id,
                    status=result.get("status", "unknown"),
                    task_type=result.get("task_type"),
                    duration_ms=duration_ms,
                )


            react_trace = result.get("react_trace", [])
            apply_calls = [
                s for s in react_trace
                if "apply_config" in s.get("tool", "")
                or "patch_config" in s.get("tool", "")
                or "configure" in s.get("tool", "")
            ]
            total_cli_commands = sum(
                len(s.get("arguments", {}).get("commands", []))
                for s in apply_calls
            )

            mas_status = result.get("status", "unknown")
            cmds_count = len(result.get("commands", []) or [])
            logger.info("   Task completed with status: [{}]", mas_status.upper())
            logger.info("   Classified task type: {}", result.get("task_type", "unknown"))
            logger.info("Number of AI CLI commands: {}", total_cli_commands)
            logger.info("Number of tool calls: {}", len(react_trace))
            return result
        except Exception as e:
            duration_ms = int((time.time() - started_ts) * 1000)
            if history:
                history.update_session_async(
                    session_id=session_id,
                    status="error",
                    error_message=str(e),
                    duration_ms=duration_ms,
                )
            logger.exception("Unexpected exception in the pipeline: {}", e)
            return {
                "status": "error",
                "intent": intent_text,
                "project_id": pid,
                "platform": platform,
                "error": str(e),
            }
    
    
    async def _get_inventory(self, project_id: str, platform: str) -> Dict[str, Any]:
        """
        Платформо-зависимый сбор инвентаря.
        Возвращает dict в формате {"nodes": [...], "node_count": N, ...},
        который ожидает SupervisorAgent.
        """
        provider = create_inventory_provider(platform, self.config)
        result = await provider.get_inventory(self.mcp_client, project_id)
        return result.to_legacy_dict()

    
    async def close(self):
        logger.info("Closing Network Agent...")
        
        if self.orchestrator:
            await self.orchestrator.close()
        
        if self.mcp_client:
            await self.mcp_client.close()
        
        if self.validation_enabled and self.validation_service:
            await self.validation_service.close()
                
        self._initialized = False