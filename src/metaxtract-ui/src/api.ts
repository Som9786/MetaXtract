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
}

export interface BackendStatus {
  status: string;
  provider: string;
  server: string | null;
  database: string | null;
  outputDirectory: string;
  isGenerating: boolean;
  hasGeneratedFiles: boolean;
  generatedAtUtc: string | null;
  generationRunId: string | null;
  tableCount: number | null;
  lastGeneration: GenerationSummary | null;
}

export interface GenerationResult extends GenerationSummary {
  runId: string;
  outputDirectory: string;
}

export interface GeneratedFile {
  path: string;
  kind: 'database' | 'tableSchema' | 'tableData' | 'markdown' | 'other';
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
  };
  sampling: { maxRowsPerTable: number; maxStringLength: number; fullProfileMaxRows: number };
  sanitization: {
    scrubFreeText: boolean;
    maskingKeyConfigured: boolean;
    excludeColumns: number;
    maskColumns: number;
    allowColumns: number;
  };
  security: { userCount: number; sessionHours: number };
  outputDirectory: string;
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
  setupRequired: boolean;
}

export interface UserInfo {
  userName: string;
  roles: string[];
  createdUtc: string;
}

export const ROLES = {
  admin: 'MetaXtract.Admin',
  generator: 'MetaXtract.Generator',
  dataReader: 'MetaXtract.DataReader',
} as const;

/** Called when the session has expired, so the app can show the sign-in page again. */
let onSignedOut: () => void = () => {};
export function setSignedOutHandler(handler: () => void) {
  onSignedOut = handler;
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
    throw new ApiError('Backend is not reachable.', 0);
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
      onSignedOut();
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

const DATA_READER_REQUIRED = 'Your account is not allowed to view sample data. Ask someone who manages users to allow it.';

export const api = {
  // Session
  session: () => request<Session>('/api/auth/session'),
  setup: (userName: string, password: string) => request<void>('/api/auth/setup', post({ userName, password })),
  login: (userName: string, password: string) => request<void>('/api/auth/login', post({ userName, password })),
  logout: () => request<void>('/api/auth/logout', post()),
  changePassword: (currentPassword: string, newPassword: string) =>
    request<void>('/api/auth/password', post({ currentPassword, newPassword })),

  // Users (needs the admin role)
  users: () => request<UserInfo[]>('/api/users'),
  addUser: (user: { userName: string; password: string; canGenerate: boolean; canViewData: boolean; canManageUsers: boolean }) =>
    request<UserInfo>('/api/users', post(user)),
  removeUser: (userName: string) => request<void>(`/api/users/${encodeURIComponent(userName)}`, { method: 'DELETE' }),
  resetPassword: (userName: string, newPassword: string) =>
    request<void>(`/api/users/${encodeURIComponent(userName)}/password`, post({ newPassword })),

  // Database documentation
  status: () => request<BackendStatus>('/api/database/status'),
  files: () => request<{ outputDirectory: string; files: GeneratedFile[] }>('/api/database/files'),
  configuration: () => request<BackendConfiguration>('/api/database/configuration'),
  generate: () =>
    request<GenerationResult>('/api/database/generate', post(), 'Your account is not allowed to generate snapshots. Ask someone who manages users.'),
  /** One generated file as a blob; sample-data files need the DataReader permission. */
  fileContent: async (path: string) =>
    (await send(`/api/database/files/content?path=${encodeURIComponent(path)}`, undefined, DATA_READER_REQUIRED)).blob(),
  /** All generated files as one zip; skipped = sample-data files left out for lack of the DataReader permission. */
  archive: async () => {
    const response = await send('/api/database/files/archive');
    const name = /filename="?([^";]+)"?/.exec(response.headers.get('Content-Disposition') ?? '')?.[1] ?? 'metaxtract.zip';
    return { blob: await response.blob(), name, skipped: Number(response.headers.get('X-MetaXtract-Skipped') ?? 0) };
  },
};
