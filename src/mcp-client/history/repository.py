import asyncio
import json
import os
import time
from datetime import datetime, timezone
from typing import Any, Dict, List, Optional
from uuid import UUID, uuid4
import uuid

import asyncpg
from loguru import logger

from .models import (
    SessionRecord, ToolCallRecord, ValidationRecord,
    HitlDecisionRecord, CheckpointRecord, EventRecord, LlmCallRecord
)

_repository: Optional["HistoryRepository"] = None


def get_history_repository() -> Optional["HistoryRepository"]:
    return _repository


class HistoryRepository:
    """
    Async PostgreSQL репозиторий для истории сессий.
    Использует fire-and-forget запись.
    """

    def __init__(self, dsn: str, pool_min: int = 2, pool_max: int = 10):
        self._dsn = dsn
        self._pool_min = pool_min
        self._pool_max = pool_max
        self._pool: Optional[asyncpg.Pool] = None
        self._enabled = False

    async def connect(self) -> None:
        global _repository
        try:
            self._pool = await asyncpg.create_pool(
                dsn=self._dsn,
                min_size=self._pool_min,
                max_size=self._pool_max,
                command_timeout=10,
            )

            async with self._pool.acquire() as conn:
                await conn.fetchval("SELECT 1 FROM sessions LIMIT 1")
            self._enabled = True
            _repository = self
            logger.info("HistoryRepository: connected to PostgreSQL")
        except Exception as e:
            logger.error("HistoryRepository: failed to connect: {}", e)
            self._enabled = False

    async def close(self) -> None:
        if self._pool:
            await self._pool.close()
        self._enabled = False


    def _fire_and_forget(self, coro) -> None:
        """Запускает запись в БД без ожидания. Ошибки только логируются."""
        if not self._enabled:
            return

        async def _wrapper():
            try:
                await coro
            except Exception as e:
                logger.warning("HistoryRepository: write failed: {}", e)

        asyncio.create_task(_wrapper())


    async def create_session(self, session: SessionRecord) -> None:
        if not self._enabled:
            return
        async with self._pool.acquire() as conn:
            await conn.execute(
                """
                INSERT INTO sessions (session_id, platform, project_id,
                    intent_text, task_type, status, started_at, metadata)
                VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
                """,
                session.session_id, session.platform, session.project_id,
                session.intent_text, session.task_type, session.status,
                session.started_at or datetime.now(timezone.utc),
                json.dumps(session.metadata),
            )

    async def update_session(
        self,
        session_id: UUID,
        task_type: Optional[str] = None,
        status: Optional[str] = None,
        error_message: Optional[str] = None,
        duration_ms: Optional[int] = None,
        react_termination_reason: Optional[str] = None,
        react_step_count: Optional[int] = None,
    ) -> None:
        if not self._enabled:
            return

        sets = []
        args: List[Any] = []
        idx = 1

        if task_type is not None:
            sets.append(f"task_type = ${idx}"); args.append(task_type); idx += 1
        if status is not None:
            sets.append(f"status = ${idx}"); args.append(status); idx += 1
            if status != "started":
                sets.append("finished_at = NOW()")
        if error_message is not None:
            sets.append(f"error_message = ${idx}"); args.append(error_message); idx += 1
        if duration_ms is not None:
            sets.append(f"duration_ms = ${idx}"); args.append(duration_ms); idx += 1
        if react_termination_reason is not None:
            sets.append(f"react_termination_reason = ${idx}"); args.append(react_termination_reason); idx += 1
        if react_step_count is not None:
            sets.append(f"react_step_count = ${idx}"); args.append(react_step_count); idx += 1

        if not sets:
            return

        args.append(session_id)
        async with self._pool.acquire() as conn:
            await conn.execute(
                f"UPDATE sessions SET {', '.join(sets)} WHERE session_id = ${idx}",
                *args,
            )

    async def increment_counters(
        self,
        session_id: UUID,
        tool_calls: int = 0,
        write_calls: int = 0,
        validations: int = 0,
        hitl: int = 0,
    ) -> None:
        if not self._enabled:
            return
        async with self._pool.acquire() as conn:
            await conn.execute(
                """
                UPDATE sessions SET
                    tool_call_count  = tool_call_count  + $2,
                    write_call_count = write_call_count + $3,
                    validation_count = validation_count + $4,
                    hitl_count       = hitl_count       + $5
                WHERE session_id = $1
                """,
                session_id, tool_calls, write_calls, validations, hitl,
            )


    async def record_tool_call(self, call: ToolCallRecord) -> Optional[int]:
        if not self._enabled:
            return None
        try:
            async with self._pool.acquire() as conn:
                tool_call_id = await conn.fetchval(
                    """
                    INSERT INTO tool_calls (session_id, step_index, agent_name,
                        tool_name, arguments, result, is_write, is_destructive,
                        success, error_message, duration_ms)
                    VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)
                    RETURNING id
                    """,
                    call.session_id, call.step_index, call.agent_name,
                    call.tool_name,
                    json.dumps(call.arguments),
                    json.dumps(call.result) if call.result is not None else None,
                    call.is_write, call.is_destructive,
                    call.success, call.error_message, call.duration_ms,
                )
                return tool_call_id
        except Exception as e:
            logger.warning("HistoryRepository.record_tool_call: {}", e)
            return None


    async def record_validation(self, v: ValidationRecord) -> None:
        if not self._enabled:
            return
        try:
            issues_json = json.dumps(v.issues)
            critical = sum(1 for i in v.issues if i.get("severity") == "critical")
            errors = sum(1 for i in v.issues if i.get("severity") == "error")

            async with self._pool.acquire() as conn:
                await conn.execute(
                    """
                    INSERT INTO validations (session_id, tool_call_id, tool_name,
                        passed, issues, issue_count, critical_count, error_count,
                        skipped, skip_reason, duration_ms)
                    VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)
                    """,
                    v.session_id, v.tool_call_id, v.tool_name,
                    v.passed, issues_json, len(v.issues), critical, errors,
                    v.skipped, v.skip_reason, v.duration_ms,
                )
        except Exception as e:
            logger.warning("HistoryRepository.record_validation: {}", e)


    async def record_hitl(self, h: HitlDecisionRecord) -> None:
        if not self._enabled:
            return
        try:
            async with self._pool.acquire() as conn:
                await conn.execute(
                    """
                    INSERT INTO hitl_decisions (session_id, tool_call_id,
                        request_id, tool_name, priority, destructive,
                        validation_skipped, status, decided_by, reason,
                        requested_at, decided_at, wait_duration_ms)
                    VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13)
                    """,
                    h.session_id, h.tool_call_id, h.request_id, h.tool_name,
                    h.priority, h.destructive, h.validation_skipped,
                    h.status, h.decided_by, h.reason,
                    h.requested_at or datetime.now(timezone.utc),
                    h.decided_at, h.wait_duration_ms,
                )
        except Exception as e:
            logger.warning("HistoryRepository.record_hitl: {}", e)


    async def record_checkpoint(self, c: CheckpointRecord) -> None:
        if not self._enabled:
            return
        try:
            async with self._pool.acquire() as conn:
                await conn.execute(
                    """
                    INSERT INTO checkpoints (session_id, router_name,
                        checkpoint_name, path, source, size_bytes)
                    VALUES ($1, $2, $3, $4, $5, $6)
                    """,
                    c.session_id, c.router_name, c.checkpoint_name,
                    c.path, c.source, c.size_bytes,
                )
        except Exception as e:
            logger.warning("HistoryRepository.record_checkpoint: {}", e)


    async def record_event(self, e: EventRecord) -> None:
        if not self._enabled:
            return
        try:
            async with self._pool.acquire() as conn:
                await conn.execute(
                    """
                    INSERT INTO events (session_id, event_type, payload)
                    VALUES ($1, $2, $3)
                    """,
                    e.session_id, e.event_type, json.dumps(e.payload),
                )
        except Exception as ex:
            logger.warning("HistoryRepository.record_event: {}", ex)


    async def get_session(self, session_id: UUID) -> Optional[Dict]:
        if not self._enabled:
            return None
        async with self._pool.acquire() as conn:
            row = await conn.fetchrow(
                "SELECT * FROM sessions WHERE session_id = $1", session_id,
            )
            return dict(row) if row else None

    async def get_session_details(self, session_id: UUID) -> Dict:
        if not self._enabled:
            return {}
        async with self._pool.acquire() as conn:
            session = await conn.fetchrow(
                "SELECT * FROM sessions WHERE session_id = $1", session_id,
            )
            if not session:
                return {}

            tool_calls = await conn.fetch(
                "SELECT * FROM tool_calls WHERE session_id = $1 ORDER BY step_index",
                session_id,
            )
            validations = await conn.fetch(
                "SELECT * FROM validations WHERE session_id = $1 ORDER BY created_at",
                session_id,
            )
            hitl = await conn.fetch(
                "SELECT * FROM hitl_decisions WHERE session_id = $1 ORDER BY requested_at",
                session_id,
            )
            checkpoints = await conn.fetch(
                "SELECT * FROM checkpoints WHERE session_id = $1 ORDER BY created_at",
                session_id,
            )

            return {
                "session": dict(session),
                "tool_calls": [dict(r) for r in tool_calls],
                "validations": [dict(r) for r in validations],
                "hitl_decisions": [dict(r) for r in hitl],
                "checkpoints": [dict(r) for r in checkpoints],
            }

    async def list_sessions(
        self,
        platform: Optional[str] = None,
        status: Optional[str] = None,
        limit: int = 50,
        offset: int = 0,
    ) -> List[Dict]:
        if not self._enabled:
            return []

        query = "SELECT * FROM sessions WHERE 1=1"
        args = []
        idx = 1

        if platform:
            query += f" AND platform = ${idx}"; args.append(platform); idx += 1
        if status:
            query += f" AND status = ${idx}"; args.append(status); idx += 1

        query += f" ORDER BY started_at DESC LIMIT ${idx} OFFSET ${idx + 1}"
        args.extend([limit, offset])

        async with self._pool.acquire() as conn:
            rows = await conn.fetch(query, *args)
            return [dict(r) for r in rows]


    async def record_llm_call(self, c: LlmCallRecord) -> None:
        if not self._enabled:
            return
        sid = self._ensure_uuid(c.session_id)
        if sid is None:
            return
        try:
            async with self._pool.acquire() as conn:
                await conn.execute(
                    """
                    INSERT INTO llm_calls (
                        session_id, agent_name, purpose, model, model_version,
                        prompt_tokens, completion_tokens, cost_usd,
                        inference_ms, queue_ms, total_ms,
                        json_valid, json_error, tool_calls_made,
                        tool_name_valid, arguments_valid, validation_errors,
                        temperature, seed
                    ) VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19)
                    """,
                    sid, c.agent_name, c.purpose, c.model, c.model_version,
                    c.prompt_tokens, c.completion_tokens, c.cost_usd,
                    c.inference_ms, c.queue_ms, c.total_ms,
                    c.json_valid, c.json_error, c.tool_calls_made,
                    c.tool_name_valid, c.arguments_valid,
                    json.dumps(c.validation_errors),
                    c.temperature, c.seed,
                )

                await conn.execute(
                    """
                    UPDATE sessions SET
                        llm_call_count = llm_call_count + 1,
                        total_prompt_tokens = total_prompt_tokens + $2,
                        total_completion_tokens = total_completion_tokens + $3,
                        llm_inference_ms_total = llm_inference_ms_total + $4
                    WHERE session_id = $1
                    """,
                    sid,
                    c.prompt_tokens or 0,
                    c.completion_tokens or 0,
                    c.inference_ms or 0,
                )
        except asyncpg.ForeignKeyViolationError:
            logger.warning("record_llm_call: FK violation for session_id={}", sid)
        except Exception as e:
            logger.warning("record_llm_call: {}", e)

    def _ensure_uuid(self, val: Any) -> uuid.UUID | None:
        """Безопасно преобразует значение в uuid.UUID или возвращает None."""
        if val is None:
            return None
        if isinstance(val, uuid.UUID):
            return val
        try:
            return uuid.UUID(str(val).strip())
        except (ValueError, TypeError, AttributeError):
            return None


    def record_llm_call_async(self, c):
        self._fire_and_forget(self.record_llm_call(c))

    def record_session_async(self, session: SessionRecord) -> None:
        self._fire_and_forget(self.create_session(session))

    def update_session_async(self, session_id: UUID, **kwargs) -> None:
        self._fire_and_forget(self.update_session(session_id, **kwargs))

    def increment_counters_async(self, session_id: UUID, **kwargs) -> None:
        self._fire_and_forget(self.increment_counters(session_id, **kwargs))

    def record_tool_call_async(self, call: ToolCallRecord) -> None:
        self._fire_and_forget(self.record_tool_call(call))

    def record_validation_async(self, v: ValidationRecord) -> None:
        self._fire_and_forget(self.record_validation(v))

    def record_hitl_async(self, h: HitlDecisionRecord) -> None:
        self._fire_and_forget(self.record_hitl(h))

    def record_checkpoint_async(self, c: CheckpointRecord) -> None:
        self._fire_and_forget(self.record_checkpoint(c))

    def record_event_async(self, e: EventRecord) -> None:
        self._fire_and_forget(self.record_event(e))