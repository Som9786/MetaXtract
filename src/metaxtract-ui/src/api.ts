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

export class ApiError extends Error {
  constructor(
    message: string,
    public readonly status: number,
  ) {
    super(message);
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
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
    if (response.status === 401) message = 'API key missing or invalid.';
    if (response.status === 403) message = 'This API key does not have the MetaXtract.Generator role.';
    throw new ApiError(message, response.status);
  }
  return (await response.json()) as T;
}

export const api = {
  status: () => request<BackendStatus>('/api/database/status'),
  files: () => request<{ outputDirectory: string; files: GeneratedFile[] }>('/api/database/files'),
  generate: (apiKey: string) =>
    request<GenerationResult>('/api/database/generate', {
      method: 'POST',
      headers: { 'X-API-Key': apiKey },
    }),
};
