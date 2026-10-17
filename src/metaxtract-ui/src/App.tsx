import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import {
  api,
  ApiError,
  type BackendConfiguration,
  type BackendStatus,
  type GeneratedFile,
  type GenerationResult,
  type GenerationSummary,
} from './api';
import { Icon, type IconName } from './icons';

const KEY_STORAGE = 'metaxtract.apiKey';
const THEME_STORAGE = 'metaxtract.theme';
const POLL_MS = 5000;
const PREVIEW_LIMIT = 200_000;

// ---- Browser storage (best effort: private windows or blocked storage just skip it) ----

function readStorage(storage: () => Storage, key: string): string {
  try {
    return storage().getItem(key) ?? '';
  } catch {
    return '';
  }
}

function writeStorage(storage: () => Storage, key: string, value: string) {
  try {
    if (value) storage().setItem(key, value);
    else storage().removeItem(key);
  } catch {
    /* storage unavailable: value lives in memory only */
  }
}

const session = () => sessionStorage;
const local = () => localStorage;

function initialTheme(): 'light' | 'dark' {
  const saved = readStorage(local, THEME_STORAGE);
  if (saved === 'light' || saved === 'dark') return saved;
  return window.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
}

// ---- Formatting ----

const formatDateTime = (iso: string | null | undefined) => (iso ? new Date(iso).toLocaleString() : '—');
const formatTime = (iso: string) => new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
const formatSize = (bytes: number) =>
  bytes < 1024 ? `${bytes} B` : bytes < 1024 * 1024 ? `${(bytes / 1024).toFixed(1)} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`;
const formatDuration = (ms: number) => (ms < 1000 ? `${ms} ms` : `${(ms / 1000).toFixed(1)} s`);
const formatNumber = (n: number) => n.toLocaleString();
const yesNo = (value: boolean | null | undefined) => (value == null ? '—' : value ? 'Yes' : 'No');

function formatRelativeDay(iso: string): string {
  const date = new Date(iso);
  const today = new Date();
  const days = Math.round(
    (new Date(today.getFullYear(), today.getMonth(), today.getDate()).getTime() -
      new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime()) /
      86_400_000,
  );
  if (days === 0) return 'Today';
  if (days === 1) return 'Yesterday';
  return date.toLocaleDateString();
}

const PROVIDER_LABEL: Record<string, string> = { SqlServer: 'SQL Server', PostgreSql: 'PostgreSQL' };
const providerLabel = (p: string | undefined) => (p ? (PROVIDER_LABEL[p] ?? p) : '—');

const KIND_LABEL: Record<GeneratedFile['kind'], string> = {
  database: 'Database overview',
  tableSchema: 'Table schema',
  tableData: 'Sample data',
  markdown: 'AI documentation',
  other: 'Other',
};

const fileName = (path: string) => path.slice(path.lastIndexOf('/') + 1);

function saveBlob(blob: Blob, name: string) {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1500);
}

async function copyText(text: string): Promise<boolean> {
  try {
    if (navigator.clipboard && window.isSecureContext) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    /* fall back below */
  }
  const ta = document.createElement('textarea');
  ta.value = text;
  ta.style.position = 'fixed';
  ta.style.left = '-9999px';
  document.body.appendChild(ta);
  ta.select();
  let ok = false;
  try {
    ok = document.execCommand('copy');
  } catch {
    ok = false;
  }
  ta.remove();
  return ok;
}

// ---- App ----

type Section = 'overview' | 'generate' | 'files';
type Dialog = { kind: 'guide' } | { kind: 'configuration' } | { kind: 'preview'; file: GeneratedFile } | null;

const SECTION_LABEL: Record<Section, string> = { overview: 'Overview', generate: 'Generate snapshot', files: 'Generated files' };

export function App() {
  const [status, setStatus] = useState<BackendStatus | null>(null);
  const [online, setOnline] = useState<boolean | null>(null);
  const [files, setFiles] = useState<GeneratedFile[]>([]);
  const [config, setConfig] = useState<BackendConfiguration | null>(null);
  const [apiKey, setApiKey] = useState(() => readStorage(session, KEY_STORAGE));
  const [running, setRunning] = useState(false);
  const [result, setResult] = useState<GenerationResult | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [theme, setTheme] = useState(initialTheme);
  const [section, setSection] = useState<Section>('overview');
  const [menuOpen, setMenuOpen] = useState(false);
  const [dialog, setDialog] = useState<Dialog>(null);
  const [toast, setToast] = useState<string | null>(null);
  const toastTimer = useRef<number | undefined>(undefined);

  const showToast = useCallback((message: string) => {
    setToast(message);
    window.clearTimeout(toastTimer.current);
    toastTimer.current = window.setTimeout(() => setToast(null), 3200);
  }, []);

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

  // Configuration only changes when the backend restarts: load it whenever the backend (re)appears.
  useEffect(() => {
    if (online !== true) return;
    let cancelled = false;
    api
      .configuration()
      .then((c) => !cancelled && setConfig(c))
      .catch(() => !cancelled && setConfig(null));
    return () => {
      cancelled = true;
    };
  }, [online]);

  useEffect(() => {
    document.documentElement.classList.toggle('dark', theme === 'dark');
    document.documentElement.style.colorScheme = theme;
  }, [theme]);

  const busy = running || status?.isGenerating === true;
  const keysConfigured = status?.apiKeyConfigured === true;
  const canGenerate = online === true && keysConfigured && !busy && apiKey.trim().length > 0;
  const summary: GenerationSummary | null = result ?? status?.lastGeneration ?? null;

  const generate = async () => {
    setRunning(true);
    setError(null);
    setResult(null);
    try {
      const r = await api.generate(apiKey.trim());
      setResult(r);
      showToast(r.status === 'Succeeded' ? `Snapshot generated: ${r.tableCount} tables.` : `Snapshot finished: ${r.status}.`);
    } catch (e) {
      setError(e instanceof ApiError ? e.message : String(e));
    } finally {
      setRunning(false);
      void refresh();
    }
  };

  const navigate = (target: Section) => {
    setSection(target);
    setMenuOpen(false);
    document.getElementById(target)?.scrollIntoView({ behavior: 'smooth', block: target === 'overview' ? 'start' : 'center' });
  };

  const toggleTheme = () => {
    const next = theme === 'dark' ? 'light' : 'dark';
    setTheme(next);
    writeStorage(local, THEME_STORAGE, next);
  };

  const downloadFile = async (file: GeneratedFile) => {
    try {
      saveBlob(await api.fileContent(file.path, apiKey.trim() || undefined), fileName(file.path));
    } catch (e) {
      showToast(e instanceof ApiError ? e.message : String(e));
    }
  };

  const downloadAll = async () => {
    try {
      const { blob, name, skipped } = await api.archive(apiKey.trim() || undefined);
      saveBlob(blob, name);
      showToast(
        skipped > 0
          ? `Downloaded zip without ${skipped} sample-data file${skipped === 1 ? '' : 's'} (needs a DataReader key).`
          : 'Downloaded all files as a zip.',
      );
    } catch (e) {
      showToast(e instanceof ApiError ? e.message : String(e));
    }
  };

  const copyPath = async (path: string) => showToast((await copyText(path)) ? 'Copied to clipboard' : 'Select and copy the path manually.');

  return (
    <div className="app">
      <aside className={`sidebar${menuOpen ? ' open' : ''}`} aria-label="Navigation">
        <div className="brand">
          <div className="mark">
            <Icon name="db" />
          </div>
          <div>
            <div className="brand-name">MetaXtract</div>
            <div className="brand-sub">Extract. Understand. Document.</div>
          </div>
        </div>
        <div className="navlabel">WORKSPACE</div>
        <NavItem icon="grid" label="Overview" active={section === 'overview'} onClick={() => navigate('overview')} />
        <NavItem icon="play" label="Generate snapshot" active={section === 'generate'} onClick={() => navigate('generate')} />
        <NavItem
          icon="folder"
          label="Generated files"
          active={section === 'files'}
          onClick={() => navigate('files')}
          count={files.length || undefined}
        />
        <div className="sideline" />
        <div className="navlabel">PREFERENCES</div>
        <NavItem icon="settings" label="Configuration" onClick={() => setDialog({ kind: 'configuration' })} />
        <NavItem icon="help" label="Setup help" onClick={() => setDialog({ kind: 'guide' })} />
        <div className="side-bottom">
          <div className="theme-row">
            <span>Appearance</span>
            <button
              type="button"
              className="icon-btn"
              onClick={toggleTheme}
              aria-label={theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme'}
              title={theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme'}
            >
              <Icon name={theme === 'dark' ? 'sun' : 'moon'} />
            </button>
          </div>
        </div>
      </aside>
      {menuOpen && <div className="scrim" onClick={() => setMenuOpen(false)} />}

      <div className="workspace">
        <header className="topbar">
          <button type="button" className="icon-btn mobile-nav" aria-label="Open navigation" onClick={() => setMenuOpen((o) => !o)}>
            <Icon name="menu" />
          </button>
          <div className="crumb">
            <span>Workspace</span>
            <Icon name="chev" style={{ height: 14, width: 14, color: 'var(--muted)' }} />
            <strong>{SECTION_LABEL[section]}</strong>
          </div>
          <div className="top-actions">
            <StatusPill online={online} busy={busy} />
          </div>
        </header>

        <main className="main" id="overview">
          <div className="intro">
            <div>
              <p className="eyebrow">
                <Icon name="lightning" style={{ width: 14, height: 14 }} /> DATABASE SNAPSHOTS
              </p>
              <h1>Database snapshot workspace</h1>
              <p className="lead">Extract metadata and sanitized sample data into AI-ready files.</p>
            </div>
          </div>

          <Metrics status={status} files={files} />

          <div className="columns">
            <div>
              <GenerateCard
                online={online}
                keysConfigured={keysConfigured}
                busy={busy}
                canGenerate={canGenerate}
                hasFiles={status?.hasGeneratedFiles === true}
                apiKey={apiKey}
                error={error}
                onKeyChange={(value) => {
                  setApiKey(value);
                  writeStorage(session, KEY_STORAGE, value);
                }}
                onGenerate={() => void generate()}
                onHelp={() => setDialog({ kind: 'guide' })}
              />
              {summary && <RunCard summary={summary} isNew={result !== null} runId={result?.runId ?? status?.generationRunId ?? null} />}
            </div>
            <div>
              <ConnectionCard
                status={status}
                config={config}
                onDetails={() => setDialog({ kind: 'configuration' })}
                onCopy={(p) => void copyPath(p)}
              />
              <FilesCard
                files={files}
                onPreview={(file) => setDialog({ kind: 'preview', file })}
                onDownload={(file) => void downloadFile(file)}
                onDownloadAll={() => void downloadAll()}
              />
            </div>
          </div>
        </main>
      </div>

      {dialog?.kind === 'guide' && <GuideDialog onClose={() => setDialog(null)} onCopy={(t) => void copyPath(t)} />}
      {dialog?.kind === 'configuration' && <ConfigurationDialog config={config} online={online} onClose={() => setDialog(null)} />}
      {dialog?.kind === 'preview' && (
        <PreviewDialog
          file={dialog.file}
          apiKey={apiKey.trim() || undefined}
          onClose={() => setDialog(null)}
          onDownload={() => void downloadFile(dialog.file)}
        />
      )}
      {toast && (
        <div className="toast" role="status">
          {toast}
        </div>
      )}
    </div>
  );
}

// ---- Layout pieces ----

function NavItem({
  icon,
  label,
  active,
  count,
  onClick,
}: {
  icon: IconName;
  label: string;
  active?: boolean;
  count?: number;
  onClick: () => void;
}) {
  return (
    <button type="button" className={`navitem${active ? ' active' : ''}`} aria-current={active ? 'true' : undefined} onClick={onClick}>
      <Icon name={icon} />
      {label}
      {count !== undefined && <span className="number">{count}</span>}
    </button>
  );
}

function StatusPill({ online, busy }: { online: boolean | null; busy: boolean }) {
  const [cls, text] =
    online === null
      ? ['', 'Checking backend…']
      : !online
        ? ['offline', 'Backend offline']
        : busy
          ? ['busy', 'Generating…']
          : ['online', 'Backend connected'];
  return (
    <span className={`status-pill ${cls}`} role="status">
      <span className="dot" />
      {text}
    </span>
  );
}

function Metrics({ status, files }: { status: BackendStatus | null; files: GeneratedFile[] }) {
  const json = files.filter((f) => f.kind !== 'markdown').length;
  const md = files.length - json;
  const last = status?.generatedAtUtc;
  const lastStatus = status?.lastGeneration?.status;
  return (
    <section aria-label="Database summary" className="metrics">
      <Metric
        icon="grid"
        tone="green"
        tag="Structure"
        name="Tables documented"
        value={status?.tableCount != null ? formatNumber(status.tableCount) : '—'}
        desc={status?.tableCount != null ? (status.database ?? 'Current snapshot') : 'Awaiting first snapshot'}
      />
      <Metric
        icon="file"
        tag="Outputs"
        name="Generated files"
        value={formatNumber(files.length)}
        desc={files.length ? `${json} JSON · ${md} Markdown` : 'JSON and Markdown'}
      />
      <Metric
        icon="clock"
        tone="orange"
        tag="Activity"
        name="Last generated"
        value={last ? formatTime(last) : 'Never'}
        smaller
        desc={last ? `${formatRelativeDay(last)}${lastStatus ? ` · ${lastStatus}` : ''}` : 'No recent run'}
      />
    </section>
  );
}

function Metric({
  icon,
  tone,
  tag,
  name,
  value,
  desc,
  smaller,
}: {
  icon: IconName;
  tone?: 'green' | 'orange';
  tag: string;
  name: string;
  value: string;
  desc: string;
  smaller?: boolean;
}) {
  return (
    <div className="metric">
      <div className="metric-top">
        <div className={`metric-icon${tone ? ` ${tone}` : ''}`}>
          <Icon name={icon} />
        </div>
        <span className="metric-tag">{tag}</span>
      </div>
      <div className="metric-name">{name}</div>
      <div className={`metric-val${smaller ? ' smaller' : ''}`} title={value}>
        {value}
      </div>
      <div className="metric-desc" title={desc}>
        {desc}
      </div>
    </div>
  );
}

// ---- Generate ----

function GenerateCard(props: {
  online: boolean | null;
  keysConfigured: boolean;
  busy: boolean;
  canGenerate: boolean;
  hasFiles: boolean;
  apiKey: string;
  error: string | null;
  onKeyChange: (value: string) => void;
  onGenerate: () => void;
  onHelp: () => void;
}) {
  const { online, keysConfigured, busy, canGenerate, hasFiles, apiKey, error } = props;
  const [showKey, setShowKey] = useState(false);

  const [ready, title, text] =
    online === null
      ? [false, 'Checking backend…', 'Looking for the MetaXtract backend.']
      : !online
        ? [false, 'Backend is offline', 'Start MetaXtract with Start.bat, then this page connects automatically.']
        : busy
          ? [true, 'Generating snapshot…', 'Reading the catalog and sanitized samples. This can take a minute.']
          : !keysConfigured
            ? [false, 'API key configuration needed', 'Add a key with the MetaXtract.Generator role to Security:ApiKeys in appsettings.json.']
            : !apiKey.trim()
              ? [false, 'Enter your API key', 'Needed to generate. It is kept only for this browser session.']
              : [true, 'Ready to generate', 'Existing files are kept if the database cannot be read.'];

  const label = busy ? 'Generating…' : hasFiles ? 'Regenerate snapshot' : 'Generate snapshot';

  return (
    <section className="card" id="generate" aria-labelledby="generate-title">
      <div className="card-head">
        <div>
          <h2 id="generate-title">Generate snapshot</h2>
          <p className="hint">Create metadata and sanitized sample-data files.</p>
        </div>
      </div>
      <div className="card-body">
        <div aria-live="polite" className={`setup-strip${ready ? ' is-ready' : ''}`} role="status">
          <span className="setup-icon">
            <Icon name={ready ? 'check' : 'alert'} />
          </span>
          <div className="setup-copy">
            <strong>{title}</strong>
            <p>{text}</p>
          </div>
          {!ready && (
            <button type="button" className="text-action" onClick={props.onHelp}>
              Setup help <Icon name="arrow" />
            </button>
          )}
        </div>
        <div className="field">
          <label htmlFor="apiKey">Generator API key</label>
          <div className="input-wrap">
            <input
              id="apiKey"
              type={showKey ? 'text' : 'password'}
              autoComplete="off"
              spellCheck={false}
              placeholder="Enter your X-API-Key"
              aria-describedby="keyHelp"
              value={apiKey}
              onChange={(e) => props.onKeyChange(e.target.value)}
              onKeyDown={(e) => e.key === 'Enter' && canGenerate && props.onGenerate()}
            />
            <button
              type="button"
              aria-label={showKey ? 'Hide API key' : 'Show API key'}
              title={showKey ? 'Hide API key' : 'Show API key'}
              onClick={() => setShowKey((s) => !s)}
            >
              <Icon name={showKey ? 'eyeoff' : 'eye'} />
            </button>
          </div>
          <div className="fieldsmall" id="keyHelp">
            Needs the MetaXtract.Generator role. A key with the DataReader role also unlocks sample-data previews.
          </div>
        </div>
        {error && (
          <div className="inline-error" role="alert">
            <Icon name="alert" />
            <span>{error}</span>
          </div>
        )}
        <div className="section-footer">
          <span className="foot-info">
            <Icon name="shield" /> Read-only access. Sample values are sanitized before they are written.
          </span>
          <button type="button" className="btn primary" disabled={!canGenerate} onClick={props.onGenerate}>
            <Icon name="play" />
            <span>{label}</span>
          </button>
        </div>
      </div>
    </section>
  );
}

function RunCard({ summary, isNew, runId }: { summary: GenerationSummary; isNew: boolean; runId: string | null }) {
  const ok = summary.status === 'Succeeded';
  const issues = summary.errors.length + summary.warnings.length;
  return (
    <section className="card" aria-labelledby="run-title">
      <div className="card-head">
        <div>
          <h2 id="run-title">{isNew ? 'Generation result' : 'Last run'}</h2>
          <p className="hint">
            {formatDateTime(summary.completedAtUtc)}
            {runId && <> · <code>{runId}</code></>}
          </p>
        </div>
        <span className={`run-badge${ok ? ' ok' : ''}`}>{summary.status}</span>
      </div>
      <div className="card-body">
        <dl className="details-grid three">
          <Detail label="Tables" value={formatNumber(summary.tableCount)} />
          <Detail label="Schema files" value={formatNumber(summary.schemaFilesWritten)} />
          <Detail label="Data files" value={formatNumber(summary.dataFilesWritten)} />
          <Detail label="Data files failed" value={formatNumber(summary.dataFilesFailed)} />
          <Detail label="Duration" value={formatDuration(summary.durationMs)} />
          <Detail label="Issues" value={formatNumber(issues)} />
        </dl>
        {summary.errors.length > 0 && (
          <details className="issues error" open={isNew}>
            <summary>
              {summary.errors.length} error{summary.errors.length === 1 ? '' : 's'}
            </summary>
            <ul>
              {summary.errors.map((e, i) => (
                <li key={i}>
                  <strong>{e.table}</strong> ({e.stage}): {e.message}
                  {e.previousFileRetained && <em> Previous file kept.</em>}
                </li>
              ))}
            </ul>
          </details>
        )}
        {summary.warnings.length > 0 && (
          <details className="issues warn">
            <summary>
              {summary.warnings.length} warning{summary.warnings.length === 1 ? '' : 's'}
            </summary>
            <ul>
              {summary.warnings.map((w, i) => (
                <li key={i}>{w}</li>
              ))}
            </ul>
          </details>
        )}
      </div>
    </section>
  );
}

// ---- Connection ----

function ConnectionCard({
  status,
  config,
  onDetails,
  onCopy,
}: {
  status: BackendStatus | null;
  config: BackendConfiguration | null;
  onDetails: () => void;
  onCopy: (path: string) => void;
}) {
  const c = config?.connection;
  const server = c?.server ?? status?.server;
  const output = config?.outputDirectory ?? status?.outputDirectory;
  return (
    <section className="card" id="source" aria-labelledby="source-title">
      <div className="card-head">
        <div>
          <h2 id="source-title">Database connection</h2>
          <p className="hint">Current settings (read-only)</p>
        </div>
        <button type="button" className="text-action" onClick={onDetails}>
          All settings <Icon name="arrow" />
        </button>
      </div>
      <div className="card-body">
        <div className="source-top">
          <div className="source-icon">
            <Icon name="db" />
          </div>
          <div className="source-name">
            <strong title={status?.database ?? undefined}>{status?.database ?? '—'}</strong>
            <span>
              {providerLabel(status?.provider)} · {server ?? '—'}
              {c?.port ? `:${c.port}` : ''}
            </span>
          </div>
        </div>
        {c?.error && (
          <div className="inline-error" role="alert">
            <Icon name="alert" />
            <span>Connection string could not be read: {c.error}</span>
          </div>
        )}
        <dl className="details-grid">
          <Detail label="Authentication" value={c ? c.authentication + (c.userName ? ` (${c.userName})` : '') : '—'} />
          <Detail label="Encryption" value={c?.encryption ?? '—'} />
          <Detail label="Access" value={c ? (c.readOnly ? 'Read-only' : 'Read/write') : '—'} />
          <Detail label="Timeout" value={config ? `${config.extraction.commandTimeoutSeconds} s` : '—'} />
        </dl>
        <div className="output-head">
          <span>Output folder</span>
        </div>
        <div className="path-box">
          <code title={output ?? undefined}>{output ?? '—'}</code>
          {output && (
            <button type="button" aria-label="Copy output path" title="Copy output path" onClick={() => onCopy(output)}>
              <Icon name="copy" />
            </button>
          )}
        </div>
      </div>
    </section>
  );
}

function Detail({ label, value, mono }: { label: string; value: ReactNode; mono?: boolean }) {
  return (
    <div>
      <dt className="data-label">{label}</dt>
      <dd className={`data-value${mono ? ' mono' : ''}`}>{value}</dd>
    </div>
  );
}

// ---- Files ----

function FilesCard({
  files,
  onPreview,
  onDownload,
  onDownloadAll,
}: {
  files: GeneratedFile[];
  onPreview: (file: GeneratedFile) => void;
  onDownload: (file: GeneratedFile) => void;
  onDownloadAll: () => void;
}) {
  const [search, setSearch] = useState('');
  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    return q ? files.filter((f) => f.path.toLowerCase().includes(q) || KIND_LABEL[f.kind].toLowerCase().includes(q)) : files;
  }, [files, search]);

  return (
    <section className="card" id="files" aria-labelledby="files-title">
      <div className="file-head">
        <div>
          <h2 id="files-title">Generated files</h2>
          <p className="hint">Review and download your snapshot output</p>
        </div>
      </div>
      {files.length === 0 ? (
        <div className="empty-state">
          <div className="empty-illustration">
            <Icon name="folder" />
          </div>
          <h3>No files yet</h3>
          <p>Generated JSON and Markdown files will appear here.</p>
        </div>
      ) : (
        <div className="file-list">
          <div className="file-toolbar">
            <div className="file-search">
              <Icon name="search" />
              <input
                aria-label="Search generated files"
                placeholder="Search files..."
                value={search}
                onChange={(e) => setSearch(e.target.value)}
              />
            </div>
          </div>
          {filtered.length === 0 ? (
            <p className="no-match">No files match that search.</p>
          ) : (
            <ul className="file-rows">
              {filtered.map((f) => (
                <li className="file-row" key={f.path}>
                  <span className={`file-type ${f.kind === 'markdown' ? 'md' : ''}`}>{f.kind === 'markdown' ? 'MD' : 'JSON'}</span>
                  <div className="file-main">
                    <b title={f.path}>{fileName(f.path)}</b>
                    <span>
                      {KIND_LABEL[f.kind]}
                      {f.kind === 'tableData' && <Icon name="lock" className="inline-icon" />}
                      {f.path.includes('/') && <> · {f.path.slice(0, f.path.lastIndexOf('/'))}</>} · {formatDateTime(f.lastModifiedUtc)}
                    </span>
                  </div>
                  <span className="file-size">{formatSize(f.sizeBytes)}</span>
                  <button
                    type="button"
                    className="icon-btn"
                    title={`Preview ${fileName(f.path)}`}
                    aria-label={`Preview ${fileName(f.path)}`}
                    onClick={() => onPreview(f)}
                  >
                    <Icon name="eye" />
                  </button>
                  <button
                    type="button"
                    className="icon-btn"
                    title={`Download ${fileName(f.path)}`}
                    aria-label={`Download ${fileName(f.path)}`}
                    onClick={() => onDownload(f)}
                  >
                    <Icon name="down" />
                  </button>
                </li>
              ))}
            </ul>
          )}
          <div className="mini-foot">
            <span>
              Showing {filtered.length} of {files.length} files
            </span>
            <button type="button" onClick={onDownloadAll}>
              Download all <Icon name="down" />
            </button>
          </div>
        </div>
      )}
    </section>
  );
}

// ---- Dialogs ----

function Modal({ title, subtitle, onClose, children, wide }: { title: string; subtitle: ReactNode; onClose: () => void; children: ReactNode; wide?: boolean }) {
  const closeRef = useRef<HTMLButtonElement>(null);
  // Latest onClose without re-running the effect: the page re-renders on every status poll.
  const onCloseRef = useRef(onClose);
  onCloseRef.current = onClose;
  useEffect(() => {
    const previous = document.activeElement as HTMLElement | null;
    closeRef.current?.focus();
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && onCloseRef.current();
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('keydown', onKey);
      previous?.focus?.();
    };
  }, []);

  return (
    <div className="modal-backdrop" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <section className={`modal${wide ? ' wide' : ''}`} role="dialog" aria-modal="true" aria-labelledby="modalTitle">
        <div className="modal-head">
          <div>
            <h2 id="modalTitle">{title}</h2>
            <p>{subtitle}</p>
          </div>
          <button type="button" ref={closeRef} className="icon-btn" aria-label="Close dialog" onClick={onClose}>
            <Icon name="close" />
          </button>
        </div>
        <div className="modal-body">{children}</div>
      </section>
    </div>
  );
}

function GuideDialog({ onClose, onCopy }: { onClose: () => void; onCopy: (text: string) => void }) {
  return (
    <Modal title="Set up MetaXtract" subtitle="Get from a fresh install to your first snapshot." onClose={onClose}>
      <ol className="guide-steps">
        <li>
          <strong>Start the backend.</strong> Run <code>Start.bat</code> in the package folder (in the source repository:{' '}
          <code>scripts\Start.bat</code>). This page connects automatically.
        </li>
        <li>
          <strong>Point it at your database.</strong> Set <code>Database:ConnectionStrings</code> in <code>appsettings.json</code>{' '}
          and restart. Windows authentication is recommended.
        </li>
        <li>
          <strong>Add an API key.</strong> Put the SHA-256 hash of a key with the <code>MetaXtract.Generator</code> role in{' '}
          <code>Security:ApiKeys</code>. Add <code>MetaXtract.DataReader</code> to preview sample data.
        </li>
        <li>
          <strong>Generate.</strong> Enter the key itself (not the hash) on this page and select Generate snapshot.
        </li>
      </ol>
      <div className="code-block">
        <span>Start.bat</span>
        <button type="button" onClick={() => onCopy('Start.bat')}>
          Copy
        </button>
      </div>
      <div className="security-note">
        <Icon name="help" />
        <span>
          The full steps, including the PowerShell command that computes the key hash, are in <code>README.md</code> next to{' '}
          <code>MetaXtract.Api.exe</code>.
        </span>
      </div>
      <div className="modal-foot">
        <button type="button" className="btn primary" onClick={onClose}>
          Got it
        </button>
      </div>
    </Modal>
  );
}

function ConfigurationDialog({ config, online, onClose }: { config: BackendConfiguration | null; online: boolean | null; onClose: () => void }) {
  const c = config?.connection;
  const list = (items: string[]) => (items.length ? items.join(', ') : 'All');
  return (
    <Modal
      title="Configuration"
      subtitle="Effective backend settings. Passwords and keys are never shown."
      onClose={onClose}
      wide
    >
      {!config ? (
        <p className="muted-text">{online === false ? 'The backend is offline.' : 'Loading configuration…'}</p>
      ) : (
        <>
          {c?.error && (
            <div className="inline-error" role="alert">
              <Icon name="alert" />
              <span>Connection string could not be read: {c.error}</span>
            </div>
          )}
          <ConfigSection title="Connection">
            <Detail label="Provider" value={providerLabel(c?.provider)} />
            <Detail label="Server" value={(c?.server ?? '—') + (c?.port ? `:${c.port}` : '')} mono />
            <Detail label="Database" value={c?.database ?? '—'} mono />
            <Detail label="Authentication" value={c?.authentication ?? '—'} />
            <Detail label="User" value={c?.userName ?? '—'} />
            <Detail label="Encryption" value={c?.encryption ?? '—'} />
            {c?.trustServerCertificate != null && <Detail label="Trust server certificate" value={yesNo(c.trustServerCertificate)} />}
            <Detail label="Access" value={c?.readOnly ? 'Read-only (enforced)' : 'Read/write'} />
            <Detail label="Application name" value={c?.applicationName ?? '—'} mono />
          </ConfigSection>
          <ConfigSection title="Extraction">
            <Detail label="Command timeout" value={`${config.extraction.commandTimeoutSeconds} s`} />
            <Detail label="Included schemas" value={list(config.extraction.includeSchemas)} />
            <Detail label="Excluded schemas" value={config.extraction.excludeSchemas.length ? config.extraction.excludeSchemas.join(', ') : 'None'} />
            <Detail label="Exact row counts" value={yesNo(config.extraction.exactRowCounts)} />
            <Detail label="Trigger source code" value={yesNo(config.extraction.includeModuleDefinitions)} />
            <Detail label="Remove stale files" value={yesNo(config.extraction.removeStaleFiles)} />
          </ConfigSection>
          <ConfigSection title="Sampling">
            <Detail label="Rows per table" value={formatNumber(config.sampling.maxRowsPerTable)} />
            <Detail label="Max string length" value={formatNumber(config.sampling.maxStringLength)} />
            <Detail label="Full profile up to" value={`${formatNumber(config.sampling.fullProfileMaxRows)} rows`} />
          </ConfigSection>
          <ConfigSection title="Sanitization">
            <Detail label="Free-text scrubbing" value={yesNo(config.sanitization.scrubFreeText)} />
            <Detail
              label="Masking key"
              value={config.sanitization.maskingKeyConfigured ? 'Configured' : <span className="warn-text">Not set (tokens change per run)</span>}
            />
            <Detail
              label="Column rules"
              value={`${config.sanitization.excludeColumns} excluded · ${config.sanitization.maskColumns} masked · ${config.sanitization.allowColumns} allowed`}
            />
          </ConfigSection>
          <ConfigSection title="Security">
            <Detail
              label="API keys"
              value={config.security.apiKeyCount ? `${config.security.apiKeyCount} configured` : <span className="warn-text">None configured</span>}
            />
            <Detail label="Metadata requires key" value={yesNo(config.security.requireAuthForMetadata)} />
          </ConfigSection>
          <div className="output-head config-output">
            <span>Output folder</span>
          </div>
          <div className="path-box">
            <code title={config.outputDirectory}>{config.outputDirectory}</code>
          </div>
          <div className="security-note config-note">
            <Icon name="settings" />
            <span>
              To change these, edit <code>appsettings.json</code> next to <code>MetaXtract.Api.exe</code> (in development:{' '}
              <code>src/MetaXtract.Api</code>) and restart MetaXtract.
            </span>
          </div>
        </>
      )}
      <div className="modal-foot">
        <button type="button" className="btn secondary" onClick={onClose}>
          Close
        </button>
      </div>
    </Modal>
  );
}

function ConfigSection({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="config-section">
      <h3>{title}</h3>
      <dl className="details-grid">{children}</dl>
    </section>
  );
}

function PreviewDialog({ file, apiKey, onClose, onDownload }: { file: GeneratedFile; apiKey?: string; onClose: () => void; onDownload: () => void }) {
  const [content, setContent] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    api
      .fileContent(file.path, apiKey)
      .then((blob) => blob.text())
      .then((text) => {
        if (cancelled) return;
        let shown = text;
        if (file.path.endsWith('.json') && text.length <= PREVIEW_LIMIT) {
          try {
            shown = JSON.stringify(JSON.parse(text), null, 2);
          } catch {
            /* show as-is */
          }
        }
        setContent(shown);
      })
      .catch((e) => !cancelled && setError(e instanceof ApiError ? e.message : String(e)));
    return () => {
      cancelled = true;
    };
  }, [file.path, apiKey]);

  const truncated = content !== null && content.length > PREVIEW_LIMIT;
  return (
    <Modal
      title={fileName(file.path)}
      subtitle={
        <>
          {KIND_LABEL[file.kind]} · {formatSize(file.sizeBytes)} · {formatDateTime(file.lastModifiedUtc)}
        </>
      }
      onClose={onClose}
      wide
    >
      {error ? (
        <div className="inline-error" role="alert">
          <Icon name={file.kind === 'tableData' ? 'lock' : 'alert'} />
          <span>{error}</span>
        </div>
      ) : content === null ? (
        <p className="muted-text">Loading…</p>
      ) : (
        <>
          <pre>{truncated ? content.slice(0, PREVIEW_LIMIT) : content}</pre>
          {truncated && <p className="muted-text">Preview shows the first {formatNumber(PREVIEW_LIMIT)} characters. Download for the full file.</p>}
        </>
      )}
      <div className="modal-foot">
        <button type="button" className="btn secondary" onClick={onClose}>
          Close
        </button>
        <button type="button" className="btn primary" onClick={onDownload} disabled={error !== null}>
          <Icon name="down" /> Download file
        </button>
      </div>
    </Modal>
  );
}
