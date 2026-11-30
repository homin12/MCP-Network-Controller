from datetime import datetime
from typing import Optional, Any, Literal
from hitl.models import PendingApproval, ApprovalResponse, ApprovalRequest
from pydantic import BaseModel, Field
from uuid import UUID

class ApproveRequest(BaseModel):
    request_id: str
    reason: Optional[str] = None

class RejectRequest(BaseModel):
    request_id: str
    reason: str

class ToolItem(BaseModel):
    name: str = Field(..., description="Уникальное имя инструмента")
    description: str | None = Field(default=None, description="Описание назначения инструмента")
    schema_data: dict[str, Any] = Field(
        default_factory=dict, 
        alias="schema", 
        description="JSON-схема входных параметров"
    )

class ToolsListResponse(BaseModel):
    tools: list[ToolItem] = Field(default_factory=list, description="Список доступных MCP инструментов")


class PendingApprovalsResponse(BaseModel):
    pending: list[PendingApproval] = Field(
        default_factory=list, 
        description="Список сценариев, ожидающих подтверждения"
    )
    count: int = Field(..., description="Общее количество ожидающих запросов")


class HitlActionResponse(BaseModel):
    status: Literal["success"] = Field(..., description="Статус выполнения API-запроса")
    request_id: str | UUID = Field(..., description="ID обработанного запроса")
    response: ApprovalResponse = Field(..., description="Детали решения из HITL-менеджера")


class ApprovalStatusResponse(BaseModel):
    request_id: str = Field(..., description="ID запроса на утверждение")
    status: str = Field(..., description="Текущий статус заявки (например: pending, approved, rejected)")
    request: ApprovalRequest | None = Field(
        default=None, 
        description="Метаданные и параметры запроса, если доступны"
    )

JsonDict = dict[str, Any] | str
JsonList = list[Any] | str

class SessionRecord(BaseModel):
    session_id: UUID = Field(..., description="Уникальный ID сессии")
    user_id: str | None = Field(default=None, description="Кто инициировал сессию")
    platform: str = Field(..., description="Платформа (gns3 | cisco-restconf)")
    project_id: str = Field(..., description="ID проекта")
    intent_text: str = Field(..., description="Текст запроса intent от оператора")
    task_type: str | None = Field(default=None, description="Тип задачи (routing | config | security | ...)")
    status: str = Field(..., description="Статус (started | success | error | rejected | cancelled)")
    error_message: str | None = Field(default=None, description="Сообщение об ошибке")

    started_at: datetime = Field(..., description="Время старта сессии")
    finished_at: datetime | None = Field(default=None, description="Время завершения сессии")
    duration_ms: int | None = Field(default=None, description="Длительность выполнения в мс")

    tool_call_count: int = Field(default=0, description="Общее количество вызовов инструментов")
    write_call_count: int = Field(default=0, description="Количество изменяющих вызовов")
    validation_count: int = Field(default=0, description="Количество проверок валидации")
    hitl_count: int = Field(default=0, description="Количество запросов HITL")

    metadata: JsonDict = Field(default_factory=dict, description="Метаданные (inventory, baseline и др.)")


class SessionListResponse(BaseModel):
    sessions: list[SessionRecord] = Field(default_factory=list, description="Список сессий")
    count: int | None = Field(default=None, description="Количество возвращенных сессий")
    note: str | None = Field(default=None, description="Примечание, если история отключена")

class ToolCallRecord(BaseModel):
    id: int = Field(..., description="ID записи вызова")
    session_id: UUID = Field(..., description="ID сессии")
    step_index: int = Field(..., description="Порядковый номер шага в ReAct-цикле")
    agent_name: str = Field(..., description="Имя агента (config_agent | routing_agent | ...)")
    tool_name: str = Field(..., description="Имя MCP-инструмента (gns3_apply_config | ...)")
    arguments: JsonDict = Field(..., description="Входные аргументы инструмента")
    result: JsonDict | JsonList | None = Field(default=None, description="Результат выполнения MCP")
    is_write: bool = Field(default=False, description="Является ли вызов изменяющим")
    is_destructive: bool = Field(default=False, description="Является ли вызов деструктивным")
    success: bool | None = Field(default=None, description="Успешность (null — не завершено)")
    error_message: str | None = Field(default=None, description="Текст ошибки")

    started_at: datetime = Field(..., description="Время начала вызова")
    finished_at: datetime | None = Field(default=None, description="Время завершения вызова")
    duration_ms: int | None = Field(default=None, description="Длительность вызова в мс")


class ValidationRecord(BaseModel):
    id: int = Field(..., description="ID проверки валидации")
    session_id: UUID = Field(..., description="ID сессии")
    tool_call_id: int | None = Field(default=None, description="ID связанного вызова инструмента")
    tool_name: str = Field(..., description="Имя валидируемого write-инструмента")
    passed: bool = Field(..., description="Пройдена ли валидация Batfish")
    issues: JsonList = Field(default_factory=list, description="Список найденных проблем [{severity, message, device, suggestion}]")
    issue_count: int = Field(default=0, description="Общее число проблем")
    critical_count: int = Field(default=0, description="Число критических проблем")
    error_count: int = Field(default=0, description="Число ошибок")
    skipped: bool = Field(default=False, description="Была ли валидация пропущена")
    skip_reason: str | None = Field(default=None, description="Причина пропуска валидации")
    duration_ms: int | None = Field(default=None, description="Длительность проверки в мс")
    created_at: datetime = Field(..., description="Время создания записи")


class HitlDecisionRecord(BaseModel):
    id: int = Field(..., description="ID записи HITL-решения")
    session_id: UUID = Field(..., description="ID сессии")
    tool_call_id: int | None = Field(default=None, description="ID связанного вызова инструмента")
    request_id: UUID = Field(..., description="ID запроса из HITLManager")
    tool_name: str = Field(..., description="Имя инструмента, требующего подтверждения")
    priority: str = Field(..., description="Приоритет (medium | high | critical)")
    destructive: bool = Field(default=False, description="Деструктивная операция")
    validation_skipped: bool = Field(default=False, description="Пропущена ли предварительная валидация")

    status: str = Field(..., description="Решение (approved | rejected | expired | cancelled)")
    decided_by: str | None = Field(default=None, description="ID оператора, принявшего решение")
    reason: str | None = Field(default=None, description="Причина отклонения или утверждения")
    requested_at: datetime = Field(..., description="Время запроса подтверждения")
    decided_at: datetime | None = Field(default=None, description="Время принятия решения")
    wait_duration_ms: int | None = Field(default=None, description="Время ожидания решения в мс")


class CheckpointRecord(BaseModel):
    id: int = Field(..., description="ID чекпоинта")
    session_id: UUID = Field(..., description="ID сессии")
    router_name: str = Field(..., description="Имя маршрутизатора")
    checkpoint_name: str = Field(..., description="Имя точки сохранения")
    path: str = Field(..., description="Путь к файлу чекпоинта")
    source: str = Field(..., description="Источник (manual | archive)")
    size_bytes: int | None = Field(default=None, description="Размер файла в байтах")
    created_at: datetime = Field(..., description="Время создания чекпоинта")


class SessionDetailsResponse(BaseModel):
    session: SessionRecord = Field(..., description="Основные данные сессии")
    tool_calls: list[ToolCallRecord] = Field(default_factory=list, description="Шаги ReAct и вызовы MCP")
    validations: list[ValidationRecord] = Field(default_factory=list, description="Результаты валидации Batfish")
    hitl_decisions: list[HitlDecisionRecord] = Field(default_factory=list, description="Решения Human-in-the-Loop")
    checkpoints: list[CheckpointRecord] = Field(default_factory=list, description="Созданные чекпоинты конфигураций")