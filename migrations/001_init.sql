CREATE EXTENSION IF NOT EXISTS "uuid-ossp";

CREATE TABLE sessions (
    session_id      UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    user_id         TEXT,
    platform        TEXT NOT NULL,
    project_id      TEXT NOT NULL,
    intent_text     TEXT NOT NULL,
    task_type       TEXT,
    status          TEXT NOT NULL DEFAULT 'started',
    error_message   TEXT,

    started_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    finished_at     TIMESTAMPTZ,
    duration_ms     INTEGER,

    tool_call_count INTEGER DEFAULT 0,
    write_call_count INTEGER DEFAULT 0,
    validation_count INTEGER DEFAULT 0,
    hitl_count      INTEGER DEFAULT 0,

    metadata        JSONB NOT NULL DEFAULT '{}'::jsonb
);

CREATE INDEX idx_sessions_platform     ON sessions(platform);
CREATE INDEX idx_sessions_status       ON sessions(status);
CREATE INDEX idx_sessions_started_at   ON sessions(started_at DESC);
CREATE INDEX idx_sessions_task_type    ON sessions(task_type);
CREATE INDEX idx_sessions_metadata_gin ON sessions USING GIN (metadata);

CREATE TABLE tool_calls (
    id              BIGSERIAL PRIMARY KEY,
    session_id      UUID NOT NULL REFERENCES sessions(session_id) ON DELETE CASCADE,
    step_index      INTEGER NOT NULL,
    agent_name      TEXT NOT NULL,
    tool_name       TEXT NOT NULL,
    arguments       JSONB NOT NULL,
    result          JSONB,
    is_write        BOOLEAN NOT NULL DEFAULT FALSE,
    is_destructive  BOOLEAN NOT NULL DEFAULT FALSE,
    success         BOOLEAN,
    error_message   TEXT,

    started_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    finished_at     TIMESTAMPTZ,
    duration_ms     INTEGER
);

CREATE INDEX idx_tool_calls_session_id  ON tool_calls(session_id, step_index);
CREATE INDEX idx_tool_calls_tool_name   ON tool_calls(tool_name);
CREATE INDEX idx_tool_calls_is_write    ON tool_calls(is_write) WHERE is_write = TRUE;

CREATE TABLE validations (
    id              BIGSERIAL PRIMARY KEY,
    session_id      UUID NOT NULL REFERENCES sessions(session_id) ON DELETE CASCADE,
    tool_call_id    BIGINT REFERENCES tool_calls(id) ON DELETE SET NULL,
    tool_name       TEXT NOT NULL,
    passed          BOOLEAN NOT NULL,
    issues          JSONB NOT NULL DEFAULT '[]'::jsonb,
    issue_count     INTEGER NOT NULL DEFAULT 0,
    critical_count  INTEGER NOT NULL DEFAULT 0,
    error_count     INTEGER NOT NULL DEFAULT 0,
    skipped         BOOLEAN NOT NULL DEFAULT FALSE,
    skip_reason     TEXT,
    duration_ms     INTEGER,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_validations_session_id ON validations(session_id);
CREATE INDEX idx_validations_passed     ON validations(passed);
CREATE INDEX idx_validations_issues_gin ON validations USING GIN (issues);

CREATE TABLE hitl_decisions (
    id              BIGSERIAL PRIMARY KEY,
    session_id      UUID NOT NULL REFERENCES sessions(session_id) ON DELETE CASCADE,
    tool_call_id    BIGINT REFERENCES tool_calls(id) ON DELETE SET NULL,
    request_id      UUID NOT NULL,
    tool_name       TEXT NOT NULL,
    priority        TEXT NOT NULL,
    destructive     BOOLEAN NOT NULL DEFAULT FALSE,
    validation_skipped BOOLEAN NOT NULL DEFAULT FALSE,

    status          TEXT NOT NULL,
    decided_by      TEXT,
    reason          TEXT,
    requested_at    TIMESTAMPTZ NOT NULL,
    decided_at      TIMESTAMPTZ,
    wait_duration_ms INTEGER
);

CREATE INDEX idx_hitl_session_id ON hitl_decisions(session_id);
CREATE INDEX idx_hitl_status     ON hitl_decisions(status);
CREATE INDEX idx_hitl_priority   ON hitl_decisions(priority);

CREATE TABLE checkpoints (
    id              BIGSERIAL PRIMARY KEY,
    session_id      UUID NOT NULL REFERENCES sessions(session_id) ON DELETE CASCADE,
    router_name     TEXT NOT NULL,
    checkpoint_name TEXT NOT NULL,
    path            TEXT NOT NULL,
    source          TEXT NOT NULL,
    size_bytes      BIGINT,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_checkpoints_session_id ON checkpoints(session_id);
CREATE INDEX idx_checkpoints_router     ON checkpoints(router_name);

CREATE TABLE events (
    id              BIGSERIAL PRIMARY KEY,
    session_id      UUID NOT NULL REFERENCES sessions(session_id) ON DELETE CASCADE,
    event_type      TEXT NOT NULL,
    payload         JSONB NOT NULL DEFAULT '{}'::jsonb,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_events_session_id ON events(session_id, created_at);
CREATE INDEX idx_events_type       ON events(event_type);
CREATE INDEX idx_events_payload_gin ON events USING GIN (payload);

CREATE MATERIALIZED VIEW session_summary AS
SELECT
    s.session_id,
    s.platform,
    s.task_type,
    s.status,
    s.started_at,
    s.duration_ms,
    s.tool_call_count,
    s.write_call_count,
    COALESCE((SELECT COUNT(*) FROM validations v WHERE v.session_id = s.session_id AND v.passed = FALSE), 0) AS validation_failures,
    COALESCE((SELECT COUNT(*) FROM hitl_decisions h WHERE h.session_id = s.session_id AND h.status = 'approved'), 0) AS hitl_approved,
    COALESCE((SELECT COUNT(*) FROM hitl_decisions h WHERE h.session_id = s.session_id AND h.status = 'rejected'), 0) AS hitl_rejected
FROM sessions s;

CREATE UNIQUE INDEX idx_session_summary_id ON session_summary(session_id);