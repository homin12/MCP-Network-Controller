import time
from typing import Any, Dict, List, Optional, Type
from uuid import UUID

from loguru import logger
from pydantic import BaseModel

from history import get_history_repository
from history.models import LlmCallRecord
from observability.metrics import metrics


class MetricsLLMClient:
    """
    Декоратор над LLMClient: перехватывает вызовы, собирает метрики,
    пишет в PostgreSQL (fire-and-forget) и Prometheus.
    """

    def __init__(self, inner, session_id: UUID, agent_name: str):
        self._inner = inner
        self._session_id = session_id
        self._agent_name = agent_name

    @property
    def _model_name(self) -> str:
        model = getattr(self._inner, "model", None)
        if isinstance(model, str) and model:
            return model

        for attr in ("model_name", "_model", "deployment_name"):
            val = getattr(self._inner, attr, None)
            if isinstance(val, str) and val:
                return val

        return "unknown"
        
    async def generate_structured(
        self,
        prompt: str,
        response_model: Type[BaseModel],
        system_prompt: Optional[str] = None,
    ) -> BaseModel:
        return await self._wrap(
            purpose="generate",
            coro=self._inner.generate_structured(prompt, response_model, system_prompt),
            response_model=response_model,
        )

    async def generate_structured_with_rag(
        self,
        prompt: str,
        response_model: Type[BaseModel],
        system_prompt: Optional[str] = None,
        rag_context=None,
    ) -> BaseModel:
        return await self._wrap(
            purpose="generate",
            coro=self._inner.generate_structured_with_rag(
                prompt, response_model, system_prompt, rag_context,
            ),
            response_model=response_model,
        )

    async def chat_with_tools(
        self,
        messages: List[Dict[str, Any]],
        tools: List[Dict[str, Any]],
        temperature: float = 0.0,
    ) -> Dict[str, Any]:
        return await self._wrap(
            purpose="chat_with_tools",
            coro=self._inner.chat_with_tools(messages, tools, temperature),
            allowed_tools={t["function"]["name"] for t in tools},
            temperature=temperature,
        )


    async def _wrap(self, *, purpose, coro, response_model=None,
                    allowed_tools=None, temperature=None):
        repo = get_history_repository()
        started = time.time()
        result = None
        error = None
        json_valid = True
        tool_calls_made = 0
        tool_name_valid = True
        arguments_valid = True
        validation_errors = []
        prompt_tokens = None
        completion_tokens = None

        try:
            result = await coro
            return result
        except Exception as e:
            error = str(e)
            json_valid = False
            raise
        finally:
            duration_ms = int((time.time() - started) * 1000)

            result_dict: dict = {}
            if result is not None:
                if hasattr(result, "model_dump"):
                    try:
                        result_dict = result.model_dump()
                    except Exception:
                        result_dict = {}
                elif hasattr(result, "dict"):
                    try:
                        result_dict = result.dict()
                    except Exception:
                        result_dict = {}
                elif isinstance(result, dict):
                    result_dict = result

            prompt_tokens = (
                result_dict.get("prompt_eval_count")
                or result_dict.get("prompt_tokens")
            )
            completion_tokens = (
                result_dict.get("eval_count")
                or result_dict.get("completion_tokens")
            )

            msg = result_dict.get("message") or {}
            tool_calls = msg.get("tool_calls") or []
            tool_calls_made = len(tool_calls)

            for tc in tool_calls:
                fn = tc.get("function") or {}
                name = fn.get("name", "")
                if allowed_tools is not None and name not in allowed_tools:
                    tool_name_valid = False
                    validation_errors.append(f"hallucinated tool: {name}")
                args = fn.get("arguments")
                if args is not None and not isinstance(args, dict):
                    arguments_valid = False
                    validation_errors.append(
                        f"tool '{name}' arguments не dict: {type(args).__name__}"
                    )

            if repo:
                repo.record_llm_call_async(LlmCallRecord(
                    session_id=self._session_id,
                    agent_name=self._agent_name,
                    purpose=purpose,
                    model=self._model_name,
                    prompt_tokens=prompt_tokens,
                    completion_tokens=completion_tokens,
                    inference_ms=duration_ms,
                    json_valid=json_valid,
                    json_error=error,
                    tool_calls_made=tool_calls_made,
                    tool_name_valid=tool_name_valid,
                    arguments_valid=arguments_valid,
                    validation_errors=validation_errors,
                    temperature=temperature,
                ))

            try:
                metrics.llm_calls_total.labels(
                    agent=self._agent_name,
                    purpose=purpose,
                    model=self._model_name,
                    json_valid=str(json_valid).lower(),
                ).inc()
                metrics.llm_inference_duration.labels(
                    agent=self._agent_name,
                    purpose=purpose,
                ).observe(duration_ms / 1000.0)
                if prompt_tokens:
                    metrics.llm_tokens_total.labels(
                        agent=self._agent_name,
                        kind="prompt",
                    ).inc(prompt_tokens)
                if completion_tokens:
                    metrics.llm_tokens_total.labels(
                        agent=self._agent_name,
                        kind="completion",
                    ).inc(completion_tokens)
            except Exception as e:
                logger.warning("Metrics LLM failed: {}", e)