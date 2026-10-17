import { useCallback, useEffect, useState } from 'react';
import { api, ApiError, type BackendStatus, type GeneratedFile, type GenerationResult, type GenerationSummary } from './api';

const KEY_STORAGE = 'dbgen.apiKey';
const POLL_MS = 5000;

function readStoredKey(): string {
  try {
    return sessionStorage.getItem(KEY_STORAGE) ?? '';
  } catch {
    return '';
  }
}

function storeKey(value: string) {
  try {
    if (value) sessionStorage.setItem(KEY_STORAGE, value);
    else sessionStorage.removeItem(KEY_STORAGE);
  } catch {
    /* storage unavailable: key lives in memory only */
  }
}

const formatDate = (iso: string | null | undefined) => (iso ? new Date(iso).toLocaleString() : '—');
const formatSize = (bytes: number) => (bytes < 1024 ? `${bytes} B` : `${(bytes / 1024).toFixed(1)} KB`);
const formatDuration = (ms: number) => (ms < 1000 ? `${ms} ms` : `${(ms / 1000).toFixed(1)} s`);

const KIND_LABEL: Record<GeneratedFile['kind'], string> = {
  database: 'Database overview',
  tableSchema: 'Table schema',
  tableData: 'Sample data',
  markdown: 'Markdown (AI docs)',
  other: 'Other',
};

export function App() {
  const [status, setStatus] = useState<BackendStatus | null>(null);
  const [online, setOnline] = useState<boolean | null>(null);
  const [files, setFiles] = useState<GeneratedFile[]>([]);
  const [apiKey, setApiKey] = useState(readStoredKey);
  const [running, setRunning] = useState(false);
  const [result, setResult] = useState<GenerationResult | null>(null);
  const [error, setError] = useState<string | null>(null);

  const refresh = useCallback(async () => {
    try {
      const [s, f] = await Promise.all([api.status(), api.files()]);
      setStatus(s);
      setFiles(f.files);
      setOnline(true);
    } catch {
      setOnline(false);
    }
  }, []);

  useEffect(() => {
    void refresh();
    const timer = setInterval(() => void refresh(), POLL_MS);
    return () => clearInterval(timer);
  }, [refresh]);

  const generate = async () => {
    setRunning(true);
    setError(null);
    setResult(null);
    try {
      setResult(await api.generate(apiKey.trim()));
    } catch (e) {
      setError(e instanceof ApiError ? e.message : String(e));
    } finally {
      setRunning(false);
      void refresh();
    }
  };

  const busy = running || status?.isGenerating === true;
  const canGenerate = online === true && !busy && apiKey.trim().length > 0;
  const summary: GenerationSummary | null = result ?? status?.lastGeneration ?? null;

  return (
    <main className="page">
      <header className="header">
        <div>
          <h1>MetaXtract</h1>
          <p className="subtitle">Database Metadata &amp; Snapshot Generator</p>
          <p className="tagline">Extract. Understand. Document.</p>
        </div>
        <StatusPill online={online} busy={busy} />
      </header>

      <section className="card">
        <h2>Backend</h2>
        {online === false && <p className="alert error">Backend is not reachable. Start it with Start.bat.</p>}
        <dl className="grid">
          <Field label="Provider" value={status?.provider} />
          <Field label="Server" value={status?.server} />
          <Field label="Database" value={status?.database} />
          <Field label="Tables documented" value={status?.tableCount?.toString()} />
          <Field label="Last generated" value={formatDate(status?.generatedAtUtc)} />
          <Field label="Run ID" value={status?.generationRunId} mono />
          <Field label="Output directory" value={status?.outputDirectory} mono wide />
        </dl>
      </section>

      <section className="card">
        <h2>{status?.hasGeneratedFiles ? 'Regenerate files' : 'Generate files'}</h2>
        <p className="muted">
          Reads the database catalog and up to the configured number of sanitized sample rows per table, then
          rewrites the JSON files. If the database cannot be read, existing files are kept.
        </p>
        <div className="actions">
          <label className="key">
            <span>API key</span>
            <input
              type="password"
              autoComplete="off"
              placeholder="X-API-Key with the MetaXtract.Generator role"
              value={apiKey}
              onChange={(e) => {
                setApiKey(e.target.value);
                storeKey(e.target.value);
              }}
            />
          </label>
          <button type="button" className="primary" disabled={!canGenerate} onClick={() => void generate()}>
            {busy ? 'Generating…' : status?.hasGeneratedFiles ? 'Regenerate' : 'Generate'}
          </button>
        </div>
        {status && !status.apiKeyConfigured && (
          <p className="alert warn">No API keys are configured on the backend (Security:ApiKeys), so generation will be rejected.</p>
        )}
        {error && <p className="alert error">{error}</p>}
      </section>

      {summary && <ResultCard summary={summary} isNew={result !== null} />}

      <section className="card">
        <h2>
          Generated files <span className="count">{files.length}</span>
        </h2>
        {files.length === 0 ? (
          <p className="muted">No files yet.</p>
        ) : (
          <table>
            <thead>
              <tr>
                <th>File</th>
                <th>Type</th>
                <th className="num">Size</th>
                <th>Modified</th>
              </tr>
            </thead>
            <tbody>
              {files.map((f) => (
                <tr key={f.path}>
                  <td className="mono">{f.path}</td>
                  <td>
                    <span className={`tag ${f.kind}`}>{KIND_LABEL[f.kind]}</span>
                  </td>
                  <td className="num">{formatSize(f.sizeBytes)}</td>
                  <td>{formatDate(f.lastModifiedUtc)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
    </main>
  );
}

function StatusPill({ online, busy }: { online: boolean | null; busy: boolean }) {
  const [cls, text] =
    online === null ? ['pending', 'Checking…'] : !online ? ['offline', 'Offline'] : busy ? ['busy', 'Generating'] : ['online', 'Online'];
  return <span className={`pill ${cls}`}>{text}</span>;
}

function Field({ label, value, mono, wide }: { label: string; value?: string | null; mono?: boolean; wide?: boolean }) {
  return (
    <div className={wide ? 'wide' : undefined}>
      <dt>{label}</dt>
      <dd className={mono ? 'mono' : undefined}>{value || '—'}</dd>
    </div>
  );
}

function ResultCard({ summary, isNew }: { summary: GenerationSummary; isNew: boolean }) {
  const ok = summary.status === 'Succeeded';
  return (
    <section className="card">
      <h2>
        {isNew ? 'Generation result' : 'Last generation'}{' '}
        <span className={`pill ${ok ? 'online' : 'warn'}`}>{summary.status}</span>
      </h2>
      <dl className="grid">
        <Field label="Completed" value={formatDate(summary.completedAtUtc)} />
        <Field label="Duration" value={formatDuration(summary.durationMs)} />
        <Field label="Tables" value={String(summary.tableCount)} />
        <Field label="Schema files written" value={String(summary.schemaFilesWritten)} />
        <Field label="Data files written" value={String(summary.dataFilesWritten)} />
        <Field label="Data files failed" value={String(summary.dataFilesFailed)} />
      </dl>
      {summary.errors.length > 0 && (
        <>
          <h3>Errors</h3>
          <ul className="list error">
            {summary.errors.map((e, i) => (
              <li key={i}>
                <strong>{e.table}</strong> ({e.stage}): {e.message}
                {e.previousFileRetained && <em> — previous file kept</em>}
              </li>
            ))}
          </ul>
        </>
      )}
      {summary.warnings.length > 0 && (
        <>
          <h3>Warnings</h3>
          <ul className="list warn">
            {summary.warnings.map((w, i) => (
              <li key={i}>{w}</li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}
