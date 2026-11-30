CREATE TABLE llm_calls (
    id                  BIGSERIAL PRIMARY KEY,
    session_id          UUID NOT NULL REFERENCES sessions(session_id) ON DELETE CASCADE,
    agent_name          TEXT NOT NULL,
    purpose             TEXT NOT NULL,
    model               TEXT NOT NULL,
    model_version       TEXT,

    prompt_tokens       INTEGER,
    completion_tokens   INTEGER,
    total_tokens        INTEGER GENERATED ALWAYS AS
                            (COALESCE(prompt_tokens, 0) + COALESCE(completion_tokens, 0)) STORED,
    cost_usd            NUMERIC(10, 6),

    inference_ms        INTEGER,
    queue_ms            INTEGER,
    total_ms            INTEGER,

    json_valid          BOOLEAN,
    json_error          TEXT,
    tool_calls_made     INTEGER DEFAULT 0,
    tool_name_valid     BOOLEAN,
    arguments_valid     BOOLEAN,
    validation_errors   JSONB DEFAULT '[]'::jsonb,

    temperature         NUMERIC(3, 2),
    seed                BIGINT,

    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_llm_calls_session_id ON llm_calls(session_id);
CREATE INDEX idx_llm_calls_agent      ON llm_calls(agent_name, purpose);
CREATE INDEX idx_llm_calls_model      ON llm_calls(model);
CREATE INDEX idx_llm_calls_json_valid ON llm_calls(json_valid) WHERE json_valid = FALSE;

ALTER TABLE sessions
    ADD COLUMN react_termination_reason TEXT,
    ADD COLUMN react_step_count INTEGER DEFAULT 0,
    ADD COLUMN agent_handoff_count INTEGER DEFAULT 0,
    ADD COLUMN llm_call_count INTEGER DEFAULT 0,
    ADD COLUMN total_prompt_tokens BIGINT DEFAULT 0,
    ADD COLUMN total_completion_tokens BIGINT DEFAULT 0,
    ADD COLUMN llm_inference_ms_total BIGINT DEFAULT 0,
    ADD COLUMN validation_blocked_count INTEGER DEFAULT 0,
    ADD COLUMN post_apply_verifications INTEGER DEFAULT 0,
    ADD COLUMN post_apply_passed INTEGER DEFAULT 0,
    ADD COLUMN post_apply_failed INTEGER DEFAULT 0;


ALTER TABLE validations
    ADD COLUMN outcome TEXT,
    ADD COLUMN post_apply_result JSONB;


CREATE TABLE test_cases (
    id              BIGSERIAL PRIMARY KEY,
    name            TEXT NOT NULL UNIQUE,
    platform        TEXT NOT NULL,
    intent_text     TEXT NOT NULL,
    expected_commands JSONB,
    expected_devices TEXT[],
    expected_config_state JSONB, 
    difficulty      TEXT,
    category        TEXT,
    notes           TEXT,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE test_runs (
    id              BIGSERIAL PRIMARY KEY,
    test_case_id    BIGINT NOT NULL REFERENCES test_cases(id),
    session_id      UUID REFERENCES sessions(session_id),

    baseline_type   TEXT NOT NULL,
    operator_name   TEXT,
    tools_version   TEXT,

    started_at      TIMESTAMPTZ NOT NULL,
    finished_at     TIMESTAMPTZ,
    duration_ms     INTEGER,

    success         BOOLEAN,
    error_message   TEXT,

    command_match_score NUMERIC(5, 2),
    config_match_score  NUMERIC(5, 2),
    manual_retries      INTEGER DEFAULT 0,

    metadata        JSONB DEFAULT '{}'::jsonb
);

CREATE INDEX idx_test_runs_test_case ON test_runs(test_case_id);
CREATE INDEX idx_test_runs_baseline  ON test_runs(baseline_type);