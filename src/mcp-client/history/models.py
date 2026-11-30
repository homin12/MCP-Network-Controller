from dataclasses import dataclass, field
from datetime import datetime
from typing import Any, Dict, Optional
from uuid import UUID


@dataclass
class SessionRecord:
    session_id: UUID
    platform: str
    project_id: str
    intent_text: str
    task_type: Optional[str] = None
    status: str = "started"
    error_message: Optional[str] = None
    started_at: Optional[datetime] = None
    finished_at: Optional[datetime] = None
    duration_ms: Optional[int] = None
    metadata: Dict[str, Any] = field(default_factory=dict)


@dataclass
class ToolCallRecord:
    session_id: UUID
    step_index: int
    agent_name: str
    tool_name: str
    arguments: Dict[str, Any]
    result: Optional[Dict[str, Any]] = None
    is_write: bool = False
    is_destructive: bool = False
    success: Optional[bool] = None
    error_message: Optional[str] = None
    duration_ms: Optional[int] = None


@dataclass
class ValidationRecord:
    session_id: UUID
    tool_call_id: Optional[int]
    tool_name: str
    passed: bool
    issues: list = field(default_factory=list)
    skipped: bool = False
    skip_reason: Optional[str] = None
    duration_ms: Optional[int] = None


@dataclass
class HitlDecisionRecord:
    session_id: UUID
    tool_call_id: Optional[int]
    request_id: UUID
    tool_name: str
    priority: str
    destructive: bool
    validation_skipped: bool
    status: str
    decided_by: Optional[str] = None
    reason: Optional[str] = None
    requested_at: Optional[datetime] = None
    decided_at: Optional[datetime] = None
    wait_duration_ms: Optional[int] = None


@dataclass
class CheckpointRecord:
    session_id: UUID
    router_name: str
    checkpoint_name: str
    path: str
    source: str
    size_bytes: Optional[int] = None


@dataclass
class EventRecord:
    session_id: UUID
    event_type: str
    payload: Dict[str, Any] = field(default_factory=dict)


@dataclass
class LlmCallRecord:
    session_id: UUID
    agent_name: str
    purpose: str
    model: str
    model_version: Optional[str] = None
    prompt_tokens: Optional[int] = None
    completion_tokens: Optional[int] = None
    cost_usd: Optional[float] = None
    inference_ms: Optional[int] = None
    queue_ms: Optional[int] = None
    total_ms: Optional[int] = None
    json_valid: Optional[bool] = None
    json_error: Optional[str] = None
    tool_calls_made: int = 0
    tool_name_valid: Optional[bool] = None
    arguments_valid: Optional[bool] = None
    validation_errors: list = field(default_factory=list)
    temperature: Optional[float] = None
    seed: Optional[int] = None