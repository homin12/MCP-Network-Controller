export interface IntentRequest {
  text: string;
  platform: string;
  project_id?: string | null;
}

export interface DeviceInfo {
  name: string;
  type: string;
  status: string;
  console?: number | null;
}

export interface DeviceCommand {
  device: string;
  cli: string;
  tool?: string | null;
  arguments?: Record<string, unknown> | null;
  [key: string]: unknown;
}

export interface ReActStep {
  tool?: string;
  arguments?: Record<string, unknown>;
  result?: unknown;
  [key: string]: unknown;
}

export interface IntentResult {
  status: string;
  intent: string;
  project_id: string;
  platform?: string | null;
  task_type?: string | null;
  react_trace?: ReActStep[] | null;
  result?: Record<string, unknown> | null;
  message?: string | null;
  devices?: DeviceInfo[] | null;
  commands?: DeviceCommand[] | null;
  apply_result?: Record<string, unknown> | null;
  inventory?: Record<string, unknown> | null;
  is_informational?: boolean | null;
  error?: string | null;
}

export interface ApproveRequest {
  request_id: string;
  reason?: string | null;
}

export interface RejectRequest {
  request_id: string;
  reason: string;
}

export interface PendingApproval {
  id: string;

  intent?: string;
  project_id?: string;
  commands_count?: number;
  priority?: string;
  created_at?: string;
  expires_in?: string;
  validation_passed?: boolean;
  has_issues?: boolean;

  status?: string;
  platform?: string;
  task_type?: string;
  summary?: string;
  reason?: string;
  commands?: DeviceCommand[];
  devices?: DeviceInfo[];

  [key: string]: unknown;
}

export interface ApprovalStatus {
  request_id: string;
  status: string;
  reason?: string | null;
  updated_at?: string;
  [key: string]: unknown;
}

export interface HitlCommandRaw {
  tool?: string;
  arguments?: string | Record<string, unknown> | null;
  [key: string]: unknown;
}

export interface ValidationIssue {
  severity: string;
  message: string;
  device?: string | null;
  line?: number | null;
  suggestion?: string | null;
  rule_name?: string | null;
  [key: string]: unknown;
}

export interface ValidationSummary {
  info?: number;
  warning?: number;
  error?: number;
  critical?: number;
  [key: string]: unknown;
}

export interface ValidationResult {
  status?: string;
  issues?: ValidationIssue[];
  summary?: ValidationSummary;
  passed?: boolean;
  timestamp?: string;
  duration_ms?: number;
  [key: string]: unknown;
}

export interface HitlRequestDetail {
  id: string;
  session_id?: string;
  intent?: string;
  project_id?: string;
  commands?: HitlCommandRaw[];
  validation_result?: ValidationResult;
  status?: string;
  priority?: string;
  created_at?: string;
  expires_at?: string;
  approved_at?: string | null;
  rejected_at?: string | null;
  approved_by?: string | null;
  reason?: string | null;
  metadata?: Record<string, unknown>;
  [key: string]: unknown;
}

export interface HitlStatusResponse {
  request_id: string;
  status?: string;
  request?: HitlRequestDetail;
  [key: string]: unknown;
}


export interface SessionSummary {
  session_id: string;
  platform: string;
  project_id: string;
  intent_text: string;
  task_type: string;
  status: string;
  started_at: string;
  finished_at: string | null;
  duration_ms: number;
  tool_call_count: number;
  write_call_count: number;
  validation_count: number;
  hitl_count: number;
  metadata?: string | null;
}

export interface SessionDetail extends SessionSummary {
  user_id?: string | null;
  error_message?: string | null;
}

export interface ToolCallRecord {
  id: number;
  session_id: string;
  step_index: number;
  agent_name: string;
  tool_name: string;
  arguments: string;
  result: string;
  is_write: boolean;
  is_destructive: boolean;
  success: boolean;
  error_message?: string | null;
  started_at: string;
  finished_at?: string | null;
  duration_ms: number;
}

export interface ValidationRecord {
  id: number;
  session_id: string;
  tool_call_id?: number | null;
  tool_name: string;
  passed: boolean;
  issues: string;
  issue_count: number;
  critical_count: number;
  error_count: number;
  skipped: boolean;
  skip_reason?: string | null;
  duration_ms: number;
  created_at: string;
}

export interface HitlDecisionRecord {
  id: number;
  session_id: string;
  tool_call_id?: number | null;
  request_id: string;
  tool_name: string;
  priority: string;
  destructive: boolean;
  validation_skipped: boolean;
  status: string;
  decided_by?: string | null;
  reason?: string | null;
  requested_at: string;
  decided_at?: string | null;
  wait_duration_ms?: number | null;
}

export type CheckpointRecord = Record<string, unknown>;

export interface SessionListResponse {
  sessions: SessionSummary[];
  count: number;
}

export interface SessionDetailResponse {
  session: SessionDetail;
  tool_calls: ToolCallRecord[];
  validations: ValidationRecord[];
  hitl_decisions: HitlDecisionRecord[];
  checkpoints: CheckpointRecord[];
}

export interface HistoryQuery {
  platform?: string | null;
  status?: string | null;
  limit?: number;
  offset?: number;
}