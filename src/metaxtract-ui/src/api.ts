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
  apiKeyConfigured: boolean;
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
  security: { apiKeyCount: number; requireAuthForMetadata: boolean };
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

const keyHeader = (apiKey?: string): Record<string, string> => (apiKey ? { 'X-API-Key': apiKey } : {});

async function send(path: string, init: RequestInit | undefined, forbidden: string): Promise<Response> {
  let response: Response;
  try {
    response = await fetch(path, { ...init, headers: { Accept: 'application/json', ...init?.headers } });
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
    if (response.status === 401) message = 'The API key is missing or wrong. Check that you pasted the key itself, not the fingerprint from appsettings.json.';
    if (response.status === 403) message = forbidden;
    throw new ApiError(message, response.status);
  }
  return response;
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await send(path, init, 'This key is not allowed to generate snapshots. Create a key in Setup help.');
  return (await response.json()) as T;
}

const DATA_READER_REQUIRED = 'Sample data is protected. Enter a key that was created with "Also allow viewing sample data".';

export const api = {
  status: () => request<BackendStatus>('/api/database/status'),
  files: () => request<{ outputDirectory: string; files: GeneratedFile[] }>('/api/database/files'),
  configuration: () => request<BackendConfiguration>('/api/database/configuration'),
  generate: (apiKey: string) =>
    request<GenerationResult>('/api/database/generate', {
      method: 'POST',
      headers: keyHeader(apiKey),
    }),
  /** One generated file as a blob; sample-data files need a DataReader key. */
  fileContent: async (path: string, apiKey?: string) => {
    const response = await send(
      `/api/database/files/content?path=${encodeURIComponent(path)}`,
      { headers: keyHeader(apiKey) },
      DATA_READER_REQUIRED,
    );
    return response.blob();
  },
  /** All generated files as one zip; skipped = sample-data files left out for lack of a DataReader key. */
  archive: async (apiKey?: string) => {
    const response = await send('/api/database/files/archive', { headers: keyHeader(apiKey) }, DATA_READER_REQUIRED);
    const name = /filename="?([^";]+)"?/.exec(response.headers.get('Content-Disposition') ?? '')?.[1] ?? 'metaxtract.zip';
    return { blob: await response.blob(), name, skipped: Number(response.headers.get('X-MetaXtract-Skipped') ?? 0) };
  },
};
