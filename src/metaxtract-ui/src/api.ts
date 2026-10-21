// Thin client for the existing /api/database endpoints.

export interface GenerationError {
  table: string;
  stage: string;
  message: string;
  previousFileRetained: boolean;
}

export interface GenerationSummary {
  status: string;
  startedAtUtc: string;
  completedAtUtc: string;
  durationMs: number;
  tableCount: number;
  schemaFilesWritten: number;
  dataFilesWritten: number;
  dataFilesFailed: number;
  warnings: string[];
  errors: GenerationError[];
  /** Present in the last run read from database.json; tableSelection is null for a run over all tables. */
  settings?: { tableSelection?: string[] | null; schemaOnly?: boolean; sanitized?: boolean };
  /** Set on a fresh result; for the last run read from database.json see settings. */
  schemaOnly?: boolean;
  sanitized?: boolean;
}

/** Per-run choices sent with Generate; they override Documentation:SchemaOnly and Sanitization:Enabled for that run only. */
export interface RunOptions {
  /** Structure files only: no sample rows, statistics or row counts. */
  schemaOnly: boolean;
  /** Mask sensitive values and scrub free text. */
  sanitize: boolean;
}

export interface BackendStatus {
  status: string;
  provider: string;
  server: string | null;
  database: string | null;
  outputDirectory: string;
  isGenerating: boolean;
  /** Files planned and handled so far by the running snapshot; null when idle or while reading the catalog. */
  progress: { filesPlanned: number; filesDone: number; startedAtUtc: string } | null;
  hasGeneratedFiles: boolean;
  generatedAtUtc: string | null;
  generationRunId: string | null;
  tableCount: number | null;
  lastGeneration: GenerationSummary | null;
}

export interface GenerationResult extends GenerationSummary {
  runId: string;
  outputDirectory: string;
  /** Tables this run wrote; null when it covered all tables. */
  selectedTables: string[] | null;
  schemaOnly: boolean;
  sanitized: boolean;
}

export interface AvailableTable {
  schema: string;
  name: string;
  fullName: string;
  /** Catalog estimate; 0 when unknown (see rowCountKnown). */
  rowCount: number;
  /** False when the database catalog has no row count for this table. */
  rowCountKnown: boolean;
  columnCount: number;
  /** Has files from an earlier run. */
  documented: boolean;
}

export interface AvailableTables {
  count: number;
  /** Sum of the estimated row counts (tables with an unknown count add 0). */
  totalRows: number;
  tables: AvailableTable[];
}

/** Result of deleting all files of a folder; `failed` lists the paths that could not be deleted. */
export interface DeleteResult {
  deleted: number;
  failed: string[];
}

export interface GeneratedFile {
  path: string;
  kind: 'database' | 'tableSchema' | 'tableData' | 'markdown' | 'aiDocument' | 'uiData' | 'other';
  sizeBytes: number;
  lastModifiedUtc: string;
}

export interface ConnectionDescription {
  provider: string;
  server: string | null;
  port: number | null;
  database: string | null;
  authentication: string;
  userName: string | null;
  encryption: string | null;
  trustServerCertificate: boolean | null;
  readOnly: boolean;
  applicationName: string;
  error: string | null;
}

export interface BackendConfiguration {
  connection: ConnectionDescription;
  extraction: {
    commandTimeoutSeconds: number;
    includeSchemas: string[];
    excludeSchemas: string[];
    exactRowCounts: boolean;
    includeModuleDefinitions: boolean;
    removeStaleFiles: boolean;
    /** Default for Generate (Documentation:SchemaOnly). */
    schemaOnly: boolean;
  };
  sampling: { maxRowsPerTable: number; maxStringLength: number; fullProfileMaxRows: number };
  sanitization: {
    /** Default for Generate (Sanitization:Enabled). */
    enabled: boolean;
    scrubFreeText: boolean;
    maskingKeyConfigured: boolean;
    excludeColumns: number;
    maskColumns: number;
    allowColumns: number;
  };
  security: { userName: string; passwordConfigured: boolean; sessionHours: number };
  outputDirectory: string;
}

export interface GenerateDocsRun {
  /** stopped = ended early (Ctrl+C, an error or its window closed). */
  status: 'running' | 'passed' | 'failed' | 'stopped';
  startedUtc: string | null;
  finishedUtc: string | null;
  /** Problems the checks found (failed), 0 when passed. */
  problems: number | null;
  agent: string | null;
  /** A -CheckOnly run: checked the existing files without generating. */
  checkOnly: boolean;
}

export interface AiDocsStatus {
  catalog: {
    exists: boolean;
    fileCount: number;
    updatedUtc: string | null;
    databaseName: string | null;
    /** Tables documented in the AI catalog (from its database.json). */
    tableCount: number | null;
    outOfDate: boolean;
    directory: string;
    /** Files the prompt asks for the snapshot's tables, and how many of them were written after the snapshot. */
    expectedFiles: number;
    presentFiles: number;
    complete: boolean;
  };
  /** The last Generate-Docs run (its status file), or null when it never ran. */
  run: GenerateDocsRun | null;
  snapshot: { exists: boolean; generatedAtUtc: string | null; database: string | null };
  agents: { command: string; name: string; tested: boolean }[];
  unsupportedAgents: { command: string; name: string }[];
  scriptPath: string | null;
  /** The configured database as a folder name (data/{database}/...); passed to Generate-Docs -Database. */
  databaseFolder: string;
  promptAvailable: boolean;
}

export class ApiError extends Error {
  constructor(
    message: string,
    public readonly status: number,
  ) {
    super(message);
  }
}

export interface Session {
  signedIn: boolean;
  userName: string | null;
  roles: string[];
  /** False while Security:Password is empty: nobody can sign in. */
  configured: boolean;
  /** Security:PasswordHint, shown on the sign-in page; null when not set. */
  passwordHint?: string | null;
}

export const ROLES = {
  generator: 'MetaXtract.Generator',
  dataReader: 'MetaXtract.DataReader',
} as const;

/** Called when the session has expired, so the app can show the sign-in page again. */
let onSignedOut: () => void | Promise<void> = () => {};
export function setSignedOutHandler(handler: () => void | Promise<void>) {
  onSignedOut = handler;
}

// Several requests fail with 401 together when the session ends (the page polls in parallel): the handler
// runs once for all of them.
let signingOut: Promise<void> | null = null;
function signedOut() {
  signingOut ??= Promise.resolve()
    .then(() => onSignedOut())
    .catch(() => {})
    .finally(() => {
      signingOut = null;
    });
}

async function send(path: string, init?: RequestInit, forbidden = 'You are not allowed to do this.'): Promise<Response> {
  let response: Response;
  try {
    response = await fetch(path, {
      ...init,
      credentials: 'same-origin',
      headers: { Accept: 'application/json', ...(init?.body ? { 'Content-Type': 'application/json' } : {}), ...init?.headers },
    });
  } catch {
    throw new ApiError('MetaXtract is not reachable. Check that it is running (scripts\\Start.bat).', 0);
  }
  if (!response.ok) {
    let message = `${response.status} ${response.statusText}`;
    try {
      const problem = (await response.json()) as { title?: string; detail?: string };
      message = problem.detail ?? problem.title ?? message;
    } catch {
      /* non-JSON error body */
    }
    if (response.status === 401 && !path.startsWith('/api/auth/')) {
      message = 'Your session has ended. Please sign in again.';
      signedOut();
    }
    if (response.status === 403) message = forbidden;
    throw new ApiError(message, response.status);
  }
  return response;
}

async function request<T>(path: string, init?: RequestInit, forbidden?: string): Promise<T> {
  const response = await send(path, init, forbidden);
  return response.status === 204 ? (undefined as T) : ((await response.json()) as T);
}

const post = (body?: unknown): RequestInit => ({ method: 'POST', body: body === undefined ? undefined : JSON.stringify(body) });

const DATA_READER_REQUIRED = 'Your account is not allowed to view sample data.';
const AI_FILE_FORBIDDEN =
  'Your account is not allowed to open this AI catalog file. AI catalog files can contain sample values, which need the View sample data permission.';

export const api = {
  // Session
  session: () => request<Session>('/api/auth/session'),
  login: (userName: string, password: string) => request<void>('/api/auth/login', post({ userName, password })),
  logout: () => request<void>('/api/auth/logout', post()),

  // Database documentation
  status: () => request<BackendStatus>('/api/database/status'),
  files: () => request<{ outputDirectory: string; files: GeneratedFile[] }>('/api/database/files'),
  configuration: () => request<BackendConfiguration>('/api/database/configuration'),
  aiDocs: () => request<AiDocsStatus>('/api/ai-docs'),
  aiPrompt: async () => (await send('/api/ai-docs/prompt')).text(),
  aiFiles: () => request<{ directory: string; files: GeneratedFile[] }>('/api/ai-docs/files'),
  /** One AI catalog file; every AI catalog file (JSON and Markdown) can contain sample values and needs the DataReader permission. */
  aiFileContent: async (path: string) =>
    (await send(`/api/ai-docs/files/content?path=${encodeURIComponent(path)}`, undefined, AI_FILE_FORBIDDEN)).blob(),
  /**
   * Generates all tables, or only `tables` (schema.table) when given; other tables' files are kept. `options`
   * overrides the configured schema-only and sanitization settings for this run only.
   */
  generate: (tables?: string[], options?: RunOptions) =>
    request<GenerationResult>(
      '/api/database/generate',
      post({ ...(tables?.length ? { tables } : {}), ...options }),
      'Your account is not allowed to generate snapshots.',
    ),
  /** Deletes all snapshot files; `confirm` must be the database folder name. Needs the Generator permission. */
  deleteFiles: (confirm: string) =>
    request<DeleteResult>(`/api/database/files?confirm=${encodeURIComponent(confirm)}`, { method: 'DELETE' }, 'Your account is not allowed to delete files.'),
  /** Deletes all AI documentation files; `confirm` must be the database folder name. Needs the Generator permission. */
  deleteAiFiles: (confirm: string) =>
    request<DeleteResult>(`/api/ai-docs/files?confirm=${encodeURIComponent(confirm)}`, { method: 'DELETE' }, 'Your account is not allowed to delete files.'),
  /** Tables that can be generated, read live from the database catalog (needs the Generator permission). */
  availableTables: () => request<AvailableTables>('/api/database/tables/available', undefined, 'Your account is not allowed to generate snapshots.'),
  /** One generated file as a blob; sample-data files need the DataReader permission. */
  fileContent: async (path: string) =>
    (await send(`/api/database/files/content?path=${encodeURIComponent(path)}`, undefined, DATA_READER_REQUIRED)).blob(),
  /** All generated files as one zip; skipped = sample-data files left out for lack of the DataReader permission. */
  archive: () => downloadZip('/api/database/files/archive'),
  /** All AI catalog files as one zip; needs the DataReader permission (403 otherwise). */
  aiArchive: () => downloadZip('/api/ai-docs/files/archive'),
};

async function downloadZip(path: string) {
  const response = await send(path);
  const name = /filename="?([^";]+)"?/.exec(response.headers.get('Content-Disposition') ?? '')?.[1] ?? 'metaxtract.zip';
  return { blob: await response.blob(), name, skipped: Number(response.headers.get('X-MetaXtract-Skipped') ?? 0) };
}
