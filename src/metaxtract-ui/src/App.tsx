import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState, type FormEvent, type KeyboardEvent as ReactKeyboardEvent, type ReactNode } from 'react';
import {
  api,
  ApiError,
  ROLES,
  setSignedOutHandler,
  type AiDocsStatus,
  type BackendConfiguration,
  type BackendStatus,
  type DeleteResult,
  type GeneratedFile,
  type GenerationResult,
  type RunOptions,
  type GenerationSummary,
  type AvailableTables,
  type Session,
} from './api';
import { Icon, type IconName } from './icons';
import { matchTableNames } from './tableNames';
import { changedSince, usePolling } from './usePolling';

// Loaded on first Markdown preview (react-markdown is the largest dependency).
const MarkdownView = lazy(() => import('./MarkdownView'));

const THEME_STORAGE = 'metaxtract.theme';
const POLL_MS = 5000;
const BUSY_POLL_MS = 1500;
const PREVIEW_LIMIT = 200_000;

// ---- Browser storage (best effort: private windows or blocked storage just skip it) ----

function readStorage(key: string): string {
  try {
    return localStorage.getItem(key) ?? '';
  } catch {
    return '';
  }
}

function writeStorage(key: string, value: string) {
  try {
    localStorage.setItem(key, value);
  } catch {
    /* storage unavailable: value lives in memory only */
  }
}

/** Which tables the next snapshot covers. */
type TableMode = 'all' | 'selected';

const selectionKey = (database: string) => `metaxtract.tables.${database.toLowerCase()}`;

function readSelection(database: string): { mode: TableMode; tables: string[] } {
  try {
    const saved = JSON.parse(readStorage(selectionKey(database)) || 'null') as { mode?: string; tables?: unknown } | null;
    const tables = Array.isArray(saved?.tables) ? saved.tables.filter((t): t is string => typeof t === 'string') : [];
    return { mode: saved?.mode === 'selected' ? 'selected' : 'all', tables };
  } catch {
    return { mode: 'all', tables: [] };
  }
}

function writeSelection(database: string, value: { mode: TableMode; tables: string[] }) {
  writeStorage(selectionKey(database), JSON.stringify(value));
}

type Theme = 'light' | 'dark';

function initialTheme(): Theme {
  const saved = readStorage(THEME_STORAGE);
  if (saved === 'light' || saved === 'dark') return saved;
  return window.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
}

function useTheme(): [Theme, () => void] {
  const [theme, setTheme] = useState(initialTheme);
  useEffect(() => {
    document.documentElement.classList.toggle('dark', theme === 'dark');
    document.documentElement.style.colorScheme = theme;
  }, [theme]);
  const toggle = () =>
    setTheme((t) => {
      const next = t === 'dark' ? 'light' : 'dark';
      writeStorage(THEME_STORAGE, next);
      return next;
    });
  return [theme, toggle];
}

// ---- Formatting ----

const formatDateTime = (iso: string | null | undefined) => (iso ? new Date(iso).toLocaleString() : '—');
const formatTime = (iso: string) => new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
const formatSize = (bytes: number) =>
  bytes < 1024 ? `${bytes} B` : bytes < 1024 * 1024 ? `${(bytes / 1024).toFixed(1)} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`;
const formatDuration = (ms: number) => (ms < 1000 ? `${ms} ms` : `${(ms / 1000).toFixed(1)} s`);
const formatNumber = (n: number) => n.toLocaleString();
const yesNo = (value: boolean | null | undefined) => (value == null ? '—' : value ? 'Yes' : 'No');
const errorText = (e: unknown) => (e instanceof ApiError ? e.message : String(e));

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
  markdown: 'Markdown',
  aiDocument: 'AI document (Markdown)',
  uiData: 'JSON file',
  other: 'Other',
};

/** Run status for display: "CompletedWithErrors" → "Completed with errors". */
const statusLabel = (status: string) => status.replace(/(?<=[a-z])(?=[A-Z])/g, ' ').replace(/ \w/g, (m) => m.toLowerCase());

/** Where a listed file comes from: the snapshot (data/{database}/extracted) or the AI documentation (data/{database}/catalog). */
type FileSource = 'snapshot' | 'ai';
const loadFile = (file: GeneratedFile, source: FileSource) =>
  source === 'ai' ? api.aiFileContent(file.path) : api.fileContent(file.path);
/** Identifies a running download: one file, or the whole list's zip when no file is given. */
const downloadKey = (source: FileSource, file?: GeneratedFile) => `${source}:${file ? file.path : '*'}`;

const PERMISSION_LABEL: Record<string, string> = {
  [ROLES.generator]: 'Generate',
  [ROLES.dataReader]: 'View sample data',
};
const permissionText = (roles: string[]) => (roles.length ? roles.map((r) => PERMISSION_LABEL[r] ?? r).join(' · ') : 'View only');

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

function Brand() {
  return (
    <div className="topbar-left">
      <div className="mark">
        <Icon name="db" />
      </div>
      <div className="topbar-brand">
        <div className="brand-name">MetaXtract</div>
        <div className="brand-sub">Database metadata &amp; snapshot generator</div>
      </div>
    </div>
  );
}

function ThemeButton({ theme, onToggle }: { theme: Theme; onToggle: () => void }) {
  const label = theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme';
  return (
    <button type="button" className="icon-btn" onClick={onToggle} aria-label={label} title={label}>
      <Icon name={theme === 'dark' ? 'sun' : 'moon'} />
    </button>
  );
}

// ---- Root: sign-in, first-run setup or the workspace ----

export function App() {
  const [theme, toggleTheme] = useTheme();
  const [session, setSession] = useState<Session | null>(null);
  const [offline, setOffline] = useState(false);

  const loadSession = useCallback(async () => {
    try {
      setSession(await api.session());
      setOffline(false);
    } catch {
      setOffline(true);
    }
  }, []);

  useEffect(() => {
    // Any 401 from the API (session expired, account removed) re-reads the session, which shows sign-in.
    setSignedOutHandler(loadSession);
    void loadSession();
  }, [loadSession]);

  // While the backend is unreachable, keep checking so the page recovers by itself.
  useEffect(() => {
    if (!offline) return;
    const timer = setInterval(() => void loadSession(), POLL_MS);
    return () => clearInterval(timer);
  }, [offline, loadSession]);

  if (offline || session === null)
    return (
      <AuthLayout theme={theme} onToggleTheme={toggleTheme}>
        <div className="auth-card">
          <div className={`setup-strip${offline ? '' : ' is-ready'}`} role="status">
            <span className="setup-icon">
              <Icon name={offline ? 'alert' : 'clock'} />
            </span>
            <div className="setup-copy">
              <strong>{offline ? 'MetaXtract is not running' : 'Connecting…'}</strong>
              <p>{offline ? 'Start it with scripts\\Start.bat. This page connects by itself.' : 'Looking for MetaXtract.'}</p>
            </div>
          </div>
        </div>
      </AuthLayout>
    );

  if (!session.signedIn)
    return (
      <AuthLayout theme={theme} onToggleTheme={toggleTheme}>
        <SignInForm configured={session.configured} hint={session.passwordHint ?? null} onDone={() => void loadSession()} />
      </AuthLayout>
    );

  return <Workspace session={session} theme={theme} onToggleTheme={toggleTheme} onSessionChanged={() => void loadSession()} />;
}

function AuthLayout({ theme, onToggleTheme, children }: { theme: Theme; onToggleTheme: () => void; children: ReactNode }) {
  return (
    <div className="app">
      <header className="topbar auth-topbar">
        <Brand />
        <div className="top-actions">
          <ThemeButton theme={theme} onToggle={onToggleTheme} />
        </div>
      </header>
      <main className="auth-main">{children}</main>
    </div>
  );
}

function PasswordInput({
  id,
  value,
  onChange,
  autoComplete,
  autoFocus,
}: {
  id: string;
  value: string;
  onChange: (value: string) => void;
  autoComplete: string;
  autoFocus?: boolean;
}) {
  const [show, setShow] = useState(false);
  return (
    <div className="input-wrap">
      <input
        id={id}
        type={show ? 'text' : 'password'}
        autoComplete={autoComplete}
        autoFocus={autoFocus}
        required
        value={value}
        onChange={(e) => onChange(e.target.value)}
      />
      <button type="button" aria-label={show ? 'Hide password' : 'Show password'} title={show ? 'Hide password' : 'Show password'} onClick={() => setShow((s) => !s)}>
        <Icon name={show ? 'eyeoff' : 'eye'} />
      </button>
    </div>
  );
}

function FormError({ error }: { error: string | null }) {
  return error ? (
    <div className="inline-error" role="alert">
      <Icon name="alert" />
      <span>{error}</span>
    </div>
  ) : null;
}

function SignInForm({ configured, hint, onDone }: { configured: boolean; hint: string | null; onDone: () => void }) {
  const [userName, setUserName] = useState('admin');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    setBusy(true);
    try {
      await api.login(userName.trim(), password);
      onDone();
    } catch (err) {
      setError(errorText(err));
      setBusy(false);
    }
  };

  if (!configured)
    return (
      <div className="auth-card">
        <p className="eyebrow">
          <Icon name="lock" /> SIGN IN
        </p>
        <h1>Set a password first</h1>
        <p className="lead">Nobody can sign in until a password is set for MetaXtract.</p>
        <ol className="guide-steps">
          <li>
            Open <code>appsettings.json</code> in the MetaXtract folder.
          </li>
          <li>
            Under <code>"Security"</code>, set <code>"Password"</code> (the user name is <code>"UserName"</code>, normally{' '}
            <code>admin</code>).
          </li>
          <li>Save the file and restart MetaXtract (scripts\Stop.bat, then scripts\Start.bat).</li>
        </ol>
        <button type="button" className="btn secondary auth-submit" onClick={onDone}>
          I have set it — check again
        </button>
      </div>
    );

  return (
    <form className="auth-card" onSubmit={(e) => void submit(e)}>
      <p className="eyebrow">
        <Icon name="lock" /> SIGN IN
      </p>
      <h1>Sign in to MetaXtract</h1>
      <p className="lead">Use the user name and password from appsettings.json.</p>
      <FormError error={error} />
      <div className="field">
        <label htmlFor="userName">User name</label>
        <div className="input-wrap">
          <input
            id="userName"
            autoComplete="username"
            required
            spellCheck={false}
            value={userName}
            onChange={(e) => setUserName(e.target.value)}
          />
        </div>
      </div>
      <div className="field">
        <label htmlFor="password">Password</label>
        <PasswordInput id="password" value={password} onChange={setPassword} autoComplete="current-password" autoFocus />
        {hint && (
          <p className="field-hint">
            Hint: <code>{hint}</code>
          </p>
        )}
      </div>
      <button type="submit" className="btn primary auth-submit" disabled={busy}>
        {busy ? 'Please wait…' : 'Sign in'}
      </button>
      <p className="auth-foot">Forgot the password? It is under Security → Password in appsettings.json.</p>
    </form>
  );
}

// ---- Workspace ----

type Dialog =
  | { kind: 'guide' }
  | { kind: 'configuration' }
  | { kind: 'preview'; file: GeneratedFile; source: FileSource }
  | { kind: 'prompt' }
  | { kind: 'confirmAll' }
  | { kind: 'deleteAll'; source: FileSource }
  | null;

function Workspace({
  session,
  theme,
  onToggleTheme,
  onSessionChanged,
}: {
  session: Session;
  theme: Theme;
  onToggleTheme: () => void;
  onSessionChanged: () => void;
}) {
  const [status, setStatus] = useState<BackendStatus | null>(null);
  const [online, setOnline] = useState<boolean | null>(null);
  const [files, setFiles] = useState<GeneratedFile[]>([]);
  const [config, setConfig] = useState<BackendConfiguration | null>(null);
  const [aiDocs, setAiDocs] = useState<AiDocsStatus | null>(null);
  const [aiFiles, setAiFiles] = useState<GeneratedFile[]>([]);
  // The configured database's folder under data\ (shown in hints; "{database}" until the status has loaded).
  const dbFolder = aiDocs?.databaseFolder ?? '{database}';
  const [running, setRunning] = useState(false);
  const [result, setResult] = useState<GenerationResult | null>(null);
  // Table selection for the next run; remembered per database in this browser.
  const [tableMode, setTableMode] = useState<TableMode>('all');
  const [selectedTables, setSelectedTables] = useState<string[]>([]);
  // Schema-only / sanitize choices changed on the page for the next run; null = the configured defaults.
  // Never remembered: each run after the next one starts from the configuration again.
  const [runOverride, setRunOverride] = useState<RunOptions | null>(null);
  const [available, setAvailable] = useState<AvailableTables | null>(null);
  const [availableError, setAvailableError] = useState<string | null>(null);
  const [loadingTables, setLoadingTables] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [dialog, setDialog] = useState<Dialog>(null);
  const [toast, setToast] = useState<string | null>(null);
  const toastTimer = useRef<number | undefined>(undefined);

  const mayGenerate = session.roles.includes(ROLES.generator);
  const mayViewData = session.roles.includes(ROLES.dataReader);

  const showToast = useCallback((message: string) => {
    setToast(message);
    window.clearTimeout(toastTimer.current);
    toastTimer.current = window.setTimeout(() => setToast(null), 3200);
  }, []);

  const busy = running || status?.isGenerating === true;

  // Status and files: polled (faster while a snapshot runs, so the Snapshot files tile shows its progress).
  // Unchanged responses do not re-render the page.
  const lastStatus = useRef('');
  const refresh = usePolling(
    () => Promise.all([api.status(), api.files()]),
    ([s, f]) => {
      setOnline(true);
      if (changedSince(lastStatus, [s, f.files])) {
        setStatus(s);
        setFiles(f.files);
      }
    },
    {
      intervalMs: busy ? BUSY_POLL_MS : POLL_MS,
      // A 401 already returns to the sign-in page; anything else means the backend is unreachable.
      onError: (e) => !(e instanceof ApiError && e.status === 401) && setOnline(false),
    },
  );

  // AI documentation status: polled while the backend is online to follow Generate-Docs, which runs outside the
  // app (faster while it runs, so the files and the card keep up), and reloaded whenever a new snapshot exists.
  // A failed load keeps the last status shown.
  const lastAiDocs = useRef('');
  const aiGenerating = aiDocs?.run?.status === 'running';
  const refreshAiDocs = usePolling(
    () => Promise.all([api.aiDocs(), api.aiFiles()]),
    ([info, list]) => {
      if (changedSince(lastAiDocs, [info, list.files])) {
        setAiDocs(info);
        setAiFiles(list.files);
      }
    },
    { intervalMs: aiGenerating ? BUSY_POLL_MS : POLL_MS, enabled: online === true },
  );

  // Say so when a Generate-Docs run that this page watched ends.
  const currentAiPhase = aiPhase(aiDocs);
  const previousAiPhase = useRef(currentAiPhase);
  useEffect(() => {
    const before = previousAiPhase.current;
    previousAiPhase.current = currentAiPhase;
    if (before !== 'generating' || currentAiPhase === 'generating') return;
    showToast(
      currentAiPhase === 'done'
        ? 'AI documentation done: all files generated and checked.'
        : `Generate-Docs ended: ${AI_PHASE_LABEL[currentAiPhase].toLowerCase()}. See the AI documentation card.`,
    );
  }, [currentAiPhase, showToast]);
  const aiNavNote = ['generating', 'outOfDate', 'failed', 'stopped', 'incomplete', 'notChecked'].includes(currentAiPhase)
    ? AI_PHASE_LABEL[currentAiPhase].toLowerCase()
    : '';
  const snapshotAt = status?.generatedAtUtc;
  useEffect(() => {
    if (snapshotAt) void refreshAiDocs(false);
  }, [snapshotAt, refreshAiDocs]);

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

  const canGenerate = online === true && mayGenerate && !busy;
  const summary: GenerationSummary | null = result ?? status?.lastGeneration ?? null;
  const configuredRun: RunOptions = { schemaOnly: config?.extraction.schemaOnly ?? false, sanitize: config?.sanitization.enabled ?? true };
  const runOptions = runOverride ?? configuredRun;

  // Restore the remembered selection when the database is known (and whenever it changes).
  const database = status?.database ?? null;
  useEffect(() => {
    if (!database) return;
    const saved = readSelection(database);
    setTableMode(saved.mode);
    setSelectedTables(saved.tables);
    setAvailable(null);
  }, [database]);
  useEffect(() => {
    if (database) writeSelection(database, { mode: tableMode, tables: selectedTables });
  }, [database, tableMode, selectedTables]);
  // The current selection for loadTables, which reports remembered tables that no longer exist.
  const selectedRef = useRef(selectedTables);
  useEffect(() => {
    selectedRef.current = selectedTables;
  }, [selectedTables]);

  const loadTables = useCallback(async (): Promise<AvailableTables | null> => {
    setLoadingTables(true);
    setAvailableError(null);
    try {
      const list = await api.availableTables();
      setAvailable(list);
      // Drop remembered tables that no longer exist.
      const names = new Set(list.tables.map((t) => t.fullName.toLowerCase()));
      const exists = (n: string) => names.has(n.toLowerCase());
      const dropped = selectedRef.current.filter((n) => !exists(n)).length;
      setSelectedTables((sel) => sel.filter(exists));
      if (dropped > 0)
        showToast(
          dropped === 1
            ? '1 remembered table no longer exists and was unselected.'
            : `${dropped} remembered tables no longer exist and were unselected.`,
        );
      return list;
    } catch (e) {
      setAvailableError(errorText(e));
      return null;
    } finally {
      setLoadingTables(false);
    }
  }, [showToast]);

  // The table list (also the total for the summary tiles) is read once from the database catalog when the page
  // opens, and again after each run.
  useEffect(() => {
    if (online === true && mayGenerate && !available && !loadingTables && !availableError) void loadTables();
  }, [online, mayGenerate, available, loadingTables, availableError, loadTables]);

  // Generate button: a selection runs straight away; otherwise count all tables first and ask to confirm.
  const requestGenerate = async () => {
    if (tableMode === 'selected' && selectedTables.length > 0) return void generate(selectedTables);
    setDialog({ kind: 'confirmAll' });
    if (!available) await loadTables();
  };

  const generate = async (tables?: string[]) => {
    setRunning(true);
    setError(null);
    setResult(null);
    try {
      // Only send what was changed on the page; the backend fills in the configured defaults.
      const r = await api.generate(tables, runOverride ?? undefined);
      setResult(r);
      setRunOverride(null);
      const scope = r.selectedTables ? `${r.tableCount} selected table${r.tableCount === 1 ? '' : 's'}` : `all ${r.tableCount} tables`;
      const mode = r.schemaOnly ? ' (structure only)' : r.sanitized ? '' : ' (not sanitized)';
      showToast(
        r.status === 'Succeeded'
          ? `Snapshot generated for ${scope}${mode}.`
          : `Snapshot finished (${statusLabel(r.status).toLowerCase()}) for ${scope}${mode}.`,
      );
      if (available) void loadTables();
    } catch (e) {
      setError(errorText(e));
    } finally {
      setRunning(false);
      void refresh();
    }
  };

  const scrollTo = (id: 'generate' | 'files' | 'source' | 'ai-docs' | 'ai-files') =>
    document.getElementById(id)?.scrollIntoView({ behavior: 'smooth', block: 'start' });

  // Downloads in progress (keys from downloadKey): their buttons are disabled and say "Downloading…".
  const [downloads, setDownloads] = useState<ReadonlySet<string>>(() => new Set());
  const downloadsRef = useRef(new Set<string>());
  const withDownload = async (key: string, action: () => Promise<void>) => {
    if (downloadsRef.current.has(key)) return; // already running (double-click)
    downloadsRef.current.add(key);
    setDownloads(new Set(downloadsRef.current));
    try {
      await action();
    } catch (e) {
      showToast(errorText(e));
    } finally {
      downloadsRef.current.delete(key);
      setDownloads(new Set(downloadsRef.current));
    }
  };

  const downloadFile = (file: GeneratedFile, source: FileSource = 'snapshot') =>
    withDownload(downloadKey(source, file), async () => saveBlob(await loadFile(file, source), fileName(file.path)));

  const downloadAll = (source: FileSource) =>
    withDownload(downloadKey(source), async () => {
      const { blob, name, skipped } = source === 'ai' ? await api.aiArchive() : await api.archive();
      saveBlob(blob, name);
      // Only the snapshot zip leaves files out; the AI zip is refused (403) without the data permission.
      showToast(
        skipped > 0
          ? `Downloaded zip without ${skipped} sample-data file${skipped === 1 ? '' : 's'} (your account cannot view sample data).`
          : 'Downloaded all files as a zip.',
      );
    });

  const signOut = async () => {
    try {
      await api.logout();
    } catch (e) {
      showToast(`Sign-out failed: ${errorText(e)}`);
    } finally {
      onSessionChanged();
    }
  };

  const copyPath = async (path: string) =>
    showToast((await copyText(path)) ? 'Copied to clipboard.' : 'Could not copy. Select the text and copy it manually.');

  return (
    <div className="app">
      <div className="workspace">
        <header className="topbar">
          <Brand />
          <div className="top-actions">
            <StatusPill online={online} busy={busy} />
            <ThemeButton theme={theme} onToggle={onToggleTheme} />
            <button type="button" className="btn secondary small" onClick={() => setDialog({ kind: 'configuration' })}>
              <Icon name="settings" />
              Configuration
            </button>
            <UserMenu session={session} onSignOut={() => void signOut()} />
          </div>
        </header>

        <main className="main">
          <div className="intro">
            <div>
              <h1>Database snapshot workspace</h1>
              <p className="lead">Snapshot a database's structure and sanitized sample rows, then let an AI agent document it.</p>
              <nav className="quick-links" aria-label="Jump to section">
                <button type="button" className="btn ghost small" onClick={() => scrollTo('generate')}>
                  Generate snapshot
                </button>
                <button type="button" className="btn ghost small" onClick={() => scrollTo('files')}>
                  Snapshot files{files.length ? ` (${files.length})` : ''}
                </button>
                <button type="button" className="btn ghost small" onClick={() => scrollTo('source')}>
                  Database connection
                </button>
                <button type="button" className="btn ghost small" onClick={() => scrollTo('ai-docs')}>
                  AI documentation{aiNavNote ? ` (${aiNavNote})` : ''}
                </button>
                <button type="button" className="btn ghost small" onClick={() => scrollTo('ai-files')}>
                  AI catalog files{aiFiles.length ? ` (${aiFiles.length})` : ''}
                </button>
              </nav>
            </div>
          </div>

          <Metrics
            status={status}
            files={files}
            aiDocs={aiDocs}
            aiFiles={aiFiles}
            available={available}
            mayGenerate={mayGenerate}
            tablesError={availableError !== null}
            busy={busy}
            lastSelection={result ? result.selectedTables : (status?.lastGeneration?.settings?.tableSelection ?? null)}
          />

          <div className="columns">
            <div>
              <GenerateCard
                online={online}
                mayGenerate={mayGenerate}
                busy={busy}
                canGenerate={canGenerate}
                hasFiles={status?.hasGeneratedFiles === true}
                error={error}
                outputDirectory={config?.outputDirectory ?? status?.outputDirectory}
                onGenerate={() => void requestGenerate()}
                tableMode={tableMode}
                onTableMode={setTableMode}
                selectedTables={selectedTables}
                onSelectedTables={setSelectedTables}
                available={available}
                availableError={availableError}
                loadingTables={loadingTables}
                onReloadTables={() => void loadTables()}
                runOptions={runOptions}
                runOptionsChanged={runOverride !== null}
                onChangeOptions={() => setDialog({ kind: 'configuration' })}
                onHelp={() => setDialog({ kind: 'guide' })}
                onCopy={(p) => void copyPath(p)}
              />
              {summary && (
                <RunCard summary={summary} isNew={result !== null} runId={result?.runId ?? status?.generationRunId ?? null} selectedTables={result?.selectedTables ?? null} />
              )}
              <AiDocsCard
                info={aiDocs}
                online={online}
                onRefresh={() =>
                  void refreshAiDocs().then((ok) =>
                    showToast(ok ? 'AI documentation status refreshed.' : 'Could not refresh the AI documentation status; showing the last known status.'),
                  )
                }
                onViewPrompt={() => setDialog({ kind: 'prompt' })}
                onCopy={(text) => void copyPath(text)}
              />
            </div>
            <div>
              <ConnectionCard status={status} config={config} />
              <FilesCard
                id="files"
                title="Snapshot files"
                hint={`Structure and sample-data files from the last snapshot · data\\${dbFolder}\\extracted`}
                emptyTitle="No snapshot yet"
                emptyText="Select Generate above to read the table structure and sanitized sample rows."
                files={files}
                isLocked={(f) => f.kind === 'tableData' && !mayViewData}
                onPreview={(file) => setDialog({ kind: 'preview', file, source: 'snapshot' })}
                onDownload={(file) => void downloadFile(file)}
                onDownloadAll={() => void downloadAll('snapshot')}
                isDownloading={(file) => downloads.has(downloadKey('snapshot', file))}
                onDeleteAll={mayGenerate ? () => setDialog({ kind: 'deleteAll', source: 'snapshot' }) : undefined}
                deleteAllBlocked={busy ? 'A snapshot is being generated. Delete when it has finished.' : null}
              />
              <FilesCard
                id="ai-files"
                title="AI catalog files"
                hint={`Business documentation (Markdown) and JSON files written by the AI agent · data\\${dbFolder}\\catalog`}
                emptyTitle="No AI documentation yet"
                emptyText="Run Generate-Docs (see the AI documentation card) to write it from the snapshot."
                files={aiFiles}
                // Every AI catalog file can contain sample values: the backend serves them only with the data permission.
                isLocked={() => !mayViewData}
                downloadAllLocked={!mayViewData}
                onPreview={(file) => setDialog({ kind: 'preview', file, source: 'ai' })}
                onDownload={(file) => void downloadFile(file, 'ai')}
                onDownloadAll={() => void downloadAll('ai')}
                isDownloading={(file) => downloads.has(downloadKey('ai', file))}
                onDeleteAll={mayGenerate ? () => setDialog({ kind: 'deleteAll', source: 'ai' }) : undefined}
                deleteAllBlocked={aiGenerating ? 'Generate-Docs is running. Delete when it has finished.' : null}
              />
            </div>
          </div>
        </main>
      </div>

      {dialog?.kind === 'guide' && <GuideDialog dbFolder={dbFolder} onClose={() => setDialog(null)} />}
      {dialog?.kind === 'configuration' && (
        <ConfigurationDialog
          config={config}
          online={online}
          onClose={() => setDialog(null)}
          runOptions={mayGenerate ? runOptions : null}
          configuredRun={configuredRun}
          onRunOptions={(o) => setRunOverride(o.schemaOnly === configuredRun.schemaOnly && o.sanitize === configuredRun.sanitize ? null : o)}
          runOptionsDisabled={busy}
        />
      )}
      {dialog?.kind === 'prompt' && <PromptDialog onClose={() => setDialog(null)} />}
      {dialog?.kind === 'confirmAll' && (
        <ConfirmAllDialog
          available={available}
          runOptions={runOptions}
          loading={loadingTables}
          error={availableError}
          onCancel={() => setDialog(null)}
          onConfirm={() => {
            setDialog(null);
            void generate();
          }}
        />
      )}
      {dialog?.kind === 'deleteAll' && (
        <DeleteAllDialog
          source={dialog.source}
          fileCount={dialog.source === 'ai' ? aiFiles.length : files.length}
          directory={dialog.source === 'ai' ? aiDocs?.catalog.directory : (config?.outputDirectory ?? status?.outputDirectory)}
          dbFolder={dbFolder}
          onCancel={() => setDialog(null)}
          onCopy={(p) => void copyPath(p)}
          onDeleted={(r) => {
            setDialog(null);
            if (dialog.source === 'snapshot') {
              setResult(null);
              if (available) void loadTables(); // the "documented" marks are gone
            }
            void refresh();
            void refreshAiDocs(false);
            showToast(
              r.failed.length
                ? `Deleted ${r.deleted} files; ${r.failed.length} could not be deleted (in use?): ${r.failed.slice(0, 3).join(', ')}${r.failed.length > 3 ? '…' : ''}`
                : `Deleted ${r.deleted} file${r.deleted === 1 ? '' : 's'}.`,
            );
          }}
        />
      )}
      {dialog?.kind === 'preview' && (
        <PreviewDialog
          file={dialog.file}
          source={dialog.source}
          onClose={() => setDialog(null)}
          onDownload={() => void downloadFile(dialog.file, dialog.source)}
          downloading={downloads.has(downloadKey(dialog.source, dialog.file))}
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

const menuItems = (menu: HTMLElement | null) => [...(menu?.querySelectorAll<HTMLElement>('[role="menuitem"]') ?? [])];

function UserMenu({ session, onSignOut }: { session: Session; onSignOut: () => void }) {
  const [open, setOpen] = useState(false);
  const ref = useRef<HTMLDivElement>(null);
  const buttonRef = useRef<HTMLButtonElement>(null);
  const menuRef = useRef<HTMLDivElement>(null);
  const items = () => menuItems(menuRef.current);

  useEffect(() => {
    if (!open) return;
    menuItems(menuRef.current)[0]?.focus(); // keyboard users land on the first item
    const onMouse = (e: MouseEvent) => !ref.current?.contains(e.target as Node) && setOpen(false);
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== 'Escape') return;
      setOpen(false);
      buttonRef.current?.focus();
    };
    document.addEventListener('mousedown', onMouse);
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('mousedown', onMouse);
      document.removeEventListener('keydown', onKey);
    };
  }, [open]);

  // Arrow keys move between the items (wrapping), Home/End jump; Tab leaves and closes the menu.
  const onMenuKey = (e: ReactKeyboardEvent) => {
    const list = items();
    const at = list.indexOf(document.activeElement as HTMLElement);
    const next =
      e.key === 'ArrowDown' ? (at + 1) % list.length : e.key === 'ArrowUp' ? (at - 1 + list.length) % list.length : e.key === 'Home' ? 0 : e.key === 'End' ? list.length - 1 : null;
    if (e.key === 'Tab') setOpen(false);
    if (next === null || !list.length) return;
    e.preventDefault();
    list[next].focus();
  };

  const pick = (action: () => void) => () => {
    setOpen(false);
    action();
  };

  return (
    <div className="user-menu" ref={ref}>
      <button
        type="button"
        ref={buttonRef}
        className="user-button"
        aria-haspopup="menu"
        aria-expanded={open}
        onClick={() => setOpen((o) => !o)}
        onKeyDown={(e) => {
          if (e.key === 'ArrowDown' && !open) {
            e.preventDefault();
            setOpen(true);
          }
        }}
      >
        <span className="avatar" aria-hidden="true">
          {(session.userName ?? '?').slice(0, 1).toUpperCase()}
        </span>
        <span className="user-name">{session.userName}</span>
        <Icon name="chev" className="user-chev" />
      </button>
      {open && (
        <div className="menu" role="menu" ref={menuRef} aria-label="Account" onKeyDown={onMenuKey}>
          <div className="menu-head">
            <strong>{session.userName}</strong>
            <span>{permissionText(session.roles)}</span>
          </div>
          <button type="button" role="menuitem" tabIndex={-1} onClick={pick(onSignOut)}>
            <Icon name="arrow" /> Sign out
          </button>
        </div>
      )}
    </div>
  );
}

// ---- Layout pieces ----

function StatusPill({ online, busy }: { online: boolean | null; busy: boolean }) {
  const [cls, text] =
    online === null
      ? ['', 'Connecting…']
      : !online
        ? ['offline', 'MetaXtract not running']
        : busy
          ? ['busy', 'Generating…']
          : ['online', 'Connected'];
  return (
    <span className={`status-pill ${cls}`} role="status">
      <span className="dot" />
      {text}
    </span>
  );
}

/** "Today 17:27" or "16/10/2026 09:03": short date-time for the summary tiles. */
function formatWhen(iso: string): string {
  return `${formatRelativeDay(iso)} ${formatTime(iso)}`;
}

function Metrics({
  status,
  files,
  aiDocs,
  aiFiles,
  available,
  mayGenerate,
  tablesError,
  busy,
  lastSelection,
}: {
  status: BackendStatus | null;
  files: GeneratedFile[];
  aiDocs: AiDocsStatus | null;
  aiFiles: GeneratedFile[];
  available: AvailableTables | null;
  /** The table list (and so the table count) is only loaded for accounts that may generate. */
  mayGenerate: boolean;
  tablesError: boolean;
  busy: boolean;
  /** Tables the last snapshot run covered; null = all tables. */
  lastSelection: string[] | null;
}) {
  const total = available?.count ?? null;
  const schemas = available ? new Set(available.tables.map((t) => t.schema)).size : null;
  const extracted = status?.tableCount ?? 0;
  const catalog = aiDocs?.catalog;
  const aiTables = catalog?.exists ? (catalog.tableCount ?? 0) : 0;
  const last = status?.generatedAtUtc;
  const lastStatus = status?.lastGeneration?.status;
  const docs = aiFiles.filter((f) => f.kind === 'aiDocument').length;
  const phase = aiPhase(aiDocs);
  // Coverage bars are measured against the live total; before it is known, against the documented tables.
  const denominator = total ?? Math.max(extracted, aiTables, 1);

  // Extraction files: during a run, the run's own plan and progress; otherwise the files on disk against a full
  // run (two files per table plus database.json).
  const progress = busy ? status?.progress ?? null : null;
  const extractDone = progress ? progress.filesDone : files.length;
  const extractPlanned = progress ? progress.filesPlanned : total != null ? total * 2 + 1 : null;

  // AI catalog files: the expected files written since the latest snapshot, against what the prompt asks for
  // (database-level files plus a JSON file and a document per extracted table), as counted by the backend.
  const aiDone = catalog?.presentFiles ?? 0;
  const aiPlanned = catalog?.expectedFiles || null;
  const aiShown = catalog?.exists === true || phase === 'generating';

  return (
    <section aria-label="Database summary" className="metrics">
      <Metric
        icon="db"
        tone="green"
        tag="Database"
        name="Database tables"
        value={total != null ? formatNumber(total) : '—'}
        desc={
          available
            ? [`≈ ${formatNumber(available.totalRows)} rows`, `${schemas} schema${schemas === 1 ? '' : 's'}`, status?.database].filter(Boolean).join(' · ')
            : !mayGenerate
              ? 'Table count needs the Generate permission'
              : tablesError
                ? 'Could not count the tables'
                : 'Counting tables…'
        }
      />
      <Metric icon="grid" tag="Coverage" name="Tables covered">
        <CoverageBar label="Snapshot" value={extracted} total={denominator} known={total != null} />
        <CoverageBar label="AI catalog" value={aiTables} total={denominator} known={total != null} tone={phase === 'outOfDate' ? 'orange' : undefined} />
      </Metric>
      <Metric
        icon="file"
        tag="Snapshot"
        name="Snapshot files"
        value={formatNumber(extractDone)}
        done={extractDone}
        planned={extractPlanned}
        desc={
          busy
            ? progress
              ? `Generating · ${formatNumber(Math.max(progress.filesPlanned - progress.filesDone, 0))} files to go`
              : 'Reading the database catalog…'
            : last
              ? `${formatWhen(last)}${lastStatus ? ` · ${statusLabel(lastStatus)}` : ''} · ${lastSelection ? `${lastSelection.length} selected` : 'all tables'}`
              : 'Not generated yet'
        }
      />
      <Metric
        icon="lightning"
        tone={phase === 'done' ? 'green' : 'orange'}
        tag="AI catalog"
        name="AI catalog files"
        value={aiShown ? formatNumber(aiDone) : '—'}
        done={aiDone}
        planned={aiShown ? aiPlanned : null}
        barTone={phase === 'done' ? undefined : 'orange'}
        desc={
          phase === 'generating'
            ? `Generating · ${formatNumber(Math.max((aiPlanned ?? 0) - aiDone, 0))} files to go`
            : catalog?.exists && catalog.updatedUtc
              ? `${formatWhen(catalog.updatedUtc)} · ${AI_PHASE_LABEL[phase]} · ${docs} docs`
              : 'Run Generate-Docs'
        }
      />
    </section>
  );
}

/** Files done out of files planned, as a thin bar under a tile's value. */
function FileProgress({ done, planned, tone }: { done: number; planned: number; tone?: 'orange' }) {
  const percent = Math.min(100, Math.round((done / Math.max(planned, 1)) * 100));
  return (
    <div className="coverage-bar metric-progress" role="progressbar" aria-label="Files done" aria-valuenow={percent} aria-valuemin={0} aria-valuemax={100}>
      <span className={tone} style={{ width: `${percent}%` }} />
    </div>
  );
}

function CoverageBar({ label, value, total, known, tone }: { label: string; value: number; total: number; known: boolean; tone?: 'orange' }) {
  const percent = Math.min(100, Math.round((value / Math.max(total, 1)) * 100));
  return (
    <div className="coverage">
      <div className="coverage-head">
        <span>{label}</span>
        <strong>
          {formatNumber(value)}
          {known && <span> / {formatNumber(total)}</span>}
        </strong>
      </div>
      <div className="coverage-bar" role="progressbar" aria-label={`${label} coverage`} aria-valuenow={percent} aria-valuemin={0} aria-valuemax={100}>
        <span className={tone} style={{ width: `${percent}%` }} />
      </div>
    </div>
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
  done,
  planned,
  barTone,
  children,
}: {
  icon: IconName;
  tone?: 'green' | 'orange';
  tag: string;
  name: string;
  value?: string;
  desc?: string;
  smaller?: boolean;
  /** Files done and expected: shown as "value / planned" with a progress bar. */
  done?: number;
  planned?: number | null;
  barTone?: 'orange';
  /** Custom body instead of value and description. */
  children?: ReactNode;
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
      {children ?? (
        <>
          <div className={`metric-val${smaller ? ' smaller' : ''}`} title={planned != null ? `${value} of ${formatNumber(planned)}` : value}>
            {value}
            {planned != null && <span className="metric-of"> / {formatNumber(planned)}</span>}
          </div>
          {planned != null && <FileProgress done={done ?? 0} planned={planned} tone={barTone} />}
          <div className="metric-desc" title={desc}>
            {desc}
          </div>
        </>
      )}
    </div>
  );
}

// ---- Generate ----

function GenerateCard(props: {
  online: boolean | null;
  mayGenerate: boolean;
  busy: boolean;
  canGenerate: boolean;
  hasFiles: boolean;
  error: string | null;
  outputDirectory: string | null | undefined;
  onGenerate: () => void;
  onHelp: () => void;
  onCopy: (path: string) => void;
  tableMode: TableMode;
  onTableMode: (mode: TableMode) => void;
  selectedTables: string[];
  onSelectedTables: (tables: string[]) => void;
  available: AvailableTables | null;
  availableError: string | null;
  loadingTables: boolean;
  onReloadTables: () => void;
  runOptions: RunOptions;
  /** True when the options differ from appsettings.json for the next run. */
  runOptionsChanged: boolean;
  /** Opens the Configuration popup, where the snapshot options are changed. */
  onChangeOptions: () => void;
}) {
  const { online, mayGenerate, busy, canGenerate, hasFiles, error, tableMode, selectedTables, runOptions } = props;
  const selectionCount = tableMode === 'selected' ? selectedTables.length : 0;

  const [ready, title, text] =
    online === null
      ? [false, 'Connecting…', 'Looking for MetaXtract.']
      : !online
        ? [false, 'MetaXtract is not running', 'Start it with scripts\\Start.bat. This page connects by itself.']
        : busy
          ? [true, 'Generating snapshot…', 'Reading table structure and sample rows. Large databases can take several minutes.']
          : !mayGenerate
            ? [false, 'View only', 'You can browse and download files. Creating snapshots needs the Generate permission.']
            : [true, 'Ready to generate', 'Only the files of the tables you generate are replaced.'];

  const label = busy
    ? 'Generating…'
    : selectionCount > 0
      ? `Generate ${selectionCount} table${selectionCount === 1 ? '' : 's'}`
      : hasFiles
        ? 'Regenerate snapshot'
        : 'Generate snapshot';

  return (
    <section className="card" id="generate" aria-labelledby="generate-title">
      <div className="card-head">
        <div>
          <h2 id="generate-title">Generate snapshot</h2>
          <p className="hint">Reads each table's structure and a few sanitized sample rows into files.</p>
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
          {online === false && (
            <button type="button" className="text-action" onClick={props.onHelp}>
              Setup help <Icon name="arrow" />
            </button>
          )}
        </div>
        {mayGenerate && online === true && (
          <TableScope
            mode={tableMode}
            onMode={props.onTableMode}
            selected={selectedTables}
            onSelected={props.onSelectedTables}
            available={props.available}
            error={props.availableError}
            loading={props.loadingTables}
            onReload={props.onReloadTables}
            disabled={busy}
          />
        )}
        {mayGenerate && online === true && (
          <div className={`run-mode${!runOptions.schemaOnly && !runOptions.sanitize ? ' is-warn' : ''}`}>
            <span>
              <strong>Next run:</strong> {runModeLabel(runOptions)}
              {props.runOptionsChanged && <span className="muted-text"> (changed for this run)</span>}
            </span>
            <button type="button" className="text-action" onClick={props.onChangeOptions} disabled={busy}>
              Change <Icon name="settings" />
            </button>
          </div>
        )}
        <FormError error={error} />
        <PathBox label="Output folder" path={props.outputDirectory} onCopy={props.onCopy} />
        <div className="section-footer generate-footer">
          <span className="foot-info">
            <Icon name="shield" /> Nothing in the database is changed.{' '}
            {runOptions.schemaOnly
              ? 'Structure only: no table data is read.'
              : runOptions.sanitize
                ? 'Sensitive values are masked or removed before anything is saved.'
                : 'Sanitization is off: sample values are saved unmasked.'}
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

/** One-line description of the snapshot options, shown on the Generate card. */
function runModeLabel(o: RunOptions): string {
  if (o.schemaOnly) return 'structure only (no sample rows, statistics or row counts)';
  return o.sanitize ? 'structure and sample rows, sensitive values masked' : 'structure and sample rows, NOT sanitized (values unmasked)';
}

/**
 * Schema-only and sanitization switches for the next run (in the Configuration popup). They start from the configuration
 * (Documentation:SchemaOnly, Sanitization:Enabled); a change applies to the next run only.
 */
function RunOptionsPanel({
  options,
  configured,
  onChange,
  disabled,
}: {
  options: RunOptions;
  configured: RunOptions | null;
  onChange: (options: RunOptions) => void;
  disabled: boolean;
}) {
  const changed = configured !== null && (options.schemaOnly !== configured.schemaOnly || options.sanitize !== configured.sanitize);
  return (
    <fieldset className="run-options" disabled={disabled || configured === null}>
      <legend>Snapshot options</legend>
      <label className="run-option">
        <input type="checkbox" checked={options.schemaOnly} onChange={(e) => onChange({ ...options, schemaOnly: e.target.checked })} />
        <span>
          <strong>Structure only</strong>
          <span className="muted-text">Tables, columns, keys and relationships. No sample rows, statistics or row counts.</span>
        </span>
      </label>
      <label className="run-option">
        <input
          type="checkbox"
          checked={options.schemaOnly || options.sanitize}
          disabled={options.schemaOnly}
          onChange={(e) => onChange({ ...options, sanitize: e.target.checked })}
        />
        <span>
          <strong>Mask sensitive values</strong>
          <span className="muted-text">
            {options.schemaOnly
              ? 'Always on for structure only: no table data is read, and descriptions and code text are scrubbed.'
              : 'Sensitive columns are masked and personal data in free text is removed. Credential columns are never read.'}
          </span>
        </span>
      </label>
      {!options.schemaOnly && !options.sanitize && (
        <p className="run-options-warn" role="alert">
          <Icon name="alert" /> Sample values, including sensitive columns, are saved unmasked. Those columns are still flagged in the files.
          Only use this where real data may be stored and shared with the AI agent.
        </p>
      )}
      <p className="muted-text run-options-note">
        {changed
          ? 'Changed for the next run only; afterwards the settings from appsettings.json apply again.'
          : 'Defaults from appsettings.json (Documentation:SchemaOnly, Sanitization:Enabled). A change applies to the next run only.'}
      </p>
    </fieldset>
  );
}

/** "All tables" or a searchable checklist of tables (with paste) for the next snapshot. */
function TableScope({
  mode,
  onMode,
  selected,
  onSelected,
  available,
  error,
  loading,
  onReload,
  disabled,
}: {
  mode: TableMode;
  onMode: (mode: TableMode) => void;
  selected: string[];
  onSelected: (tables: string[]) => void;
  available: AvailableTables | null;
  error: string | null;
  loading: boolean;
  onReload: () => void;
  disabled: boolean;
}) {
  const [search, setSearch] = useState('');
  const [paste, setPaste] = useState('');
  // Result of the last paste: found names stay highlighted in the list until the next paste or Clear.
  const [pasteResult, setPasteResult] = useState<{ matched: string[]; unmatched: string[] } | null>(null);
  const pasted = useMemo(() => new Set((pasteResult?.matched ?? []).map((n) => n.toLowerCase())), [pasteResult]);
  const listRef = useRef<HTMLUListElement>(null);
  const isSelected = useMemo(() => new Set(selected.map((s) => s.toLowerCase())), [selected]);
  const shown = useMemo(() => {
    const q = search.trim().toLowerCase();
    const all = available?.tables ?? [];
    return q ? all.filter((t) => t.fullName.toLowerCase().includes(q)) : all;
  }, [available, search]);

  const toggle = (fullName: string) =>
    onSelected(isSelected.has(fullName.toLowerCase()) ? selected.filter((s) => s.toLowerCase() !== fullName.toLowerCase()) : [...selected, fullName]);
  const selectShown = () => onSelected([...selected, ...shown.map((t) => t.fullName).filter((n) => !isSelected.has(n.toLowerCase()))]);
  const applyPaste = () => {
    if (!available) return;
    const { matched, unmatched } = matchTableNames(paste, available.tables);
    onSelected([...selected, ...matched.filter((n) => !isSelected.has(n.toLowerCase()))]);
    setPasteResult({ matched, unmatched });
    setSearch(''); // make sure the highlighted rows are visible
    if (!unmatched.length) setPaste('');
  };
  const clearAll = () => {
    onSelected([]);
    setPasteResult(null);
  };

  // Bring the first pasted table into view after a paste.
  useEffect(() => {
    if (pasted.size) listRef.current?.querySelector('li.pasted')?.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  }, [pasted]);
  const selectedRows = useMemo(
    () => (available?.tables ?? []).reduce((n, t) => (isSelected.has(t.fullName.toLowerCase()) ? n + t.rowCount : n), 0),
    [available, isSelected],
  );

  // Radio group keyboard behaviour: one tab stop (the checked option); arrow keys move the selection.
  const modes = ['all', 'selected'] as const;
  const onModeKey = (e: ReactKeyboardEvent<HTMLButtonElement>) => {
    const step = e.key === 'ArrowRight' || e.key === 'ArrowDown' ? 1 : e.key === 'ArrowLeft' || e.key === 'ArrowUp' ? -1 : 0;
    if (!step) return;
    e.preventDefault();
    const next = (modes.indexOf(mode) + step + modes.length) % modes.length;
    onMode(modes[next]);
    (e.currentTarget.parentElement?.querySelectorAll<HTMLElement>('[role="radio"]')[next])?.focus();
  };

  return (
    <div className="table-scope">
      <div className="scope-head">
        <span className="field-label">Tables</span>
        <div className="segmented" role="radiogroup" aria-label="Tables to generate">
          {modes.map((m) => (
            <button
              key={m}
              type="button"
              role="radio"
              aria-checked={mode === m}
              tabIndex={mode === m ? 0 : -1}
              className={mode === m ? 'on' : ''}
              disabled={disabled}
              onClick={() => onMode(m)}
              onKeyDown={onModeKey}
            >
              {m === 'all' ? 'All tables' : 'Selected tables'}
            </button>
          ))}
        </div>
        <span className="scope-summary">
          {mode === 'all'
            ? available
              ? `${formatNumber(available.count)} tables · ≈ ${formatNumber(available.totalRows)} rows`
              : 'Every table in the database'
            : `${formatNumber(selected.length)} of ${available ? formatNumber(available.count) : '…'} selected${selected.length ? ` · ≈ ${formatNumber(selectedRows)} rows` : ''}`}
        </span>
      </div>

      {mode === 'selected' && (
        <div className="table-picker">
          {error ? (
            <div className="inline-error" role="alert">
              <Icon name="alert" />
              <span>
                Could not load the tables: {error}{' '}
                <button type="button" className="text-action" onClick={onReload}>
                  Try again
                </button>
              </span>
            </div>
          ) : !available ? (
            <p className="muted-text">
              {loading ? (
                'Loading tables from the database…'
              ) : (
                <>
                  Tables have not been loaded.{' '}
                  <button type="button" className="text-action" onClick={onReload}>
                    Load tables
                  </button>
                </>
              )}
            </p>
          ) : (
            <>
              <div className="picker-toolbar">
                <div className="file-search">
                  <Icon name="search" />
                  <input aria-label="Search tables" placeholder="Search tables…" value={search} onChange={(e) => setSearch(e.target.value)} />
                </div>
                <button type="button" className="text-action" onClick={selectShown} disabled={disabled || shown.length === 0}>
                  Select {search ? 'shown' : 'all'}
                </button>
                <button type="button" className="text-action" onClick={clearAll} disabled={disabled || selected.length === 0}>
                  Clear
                </button>
              </div>
              {shown.length === 0 ? (
                <p className="no-match">No tables match that search.</p>
              ) : (
                <ul className="picker-list" ref={listRef}>
                  {shown.map((t) => (
                    <li key={t.fullName} className={pasted.has(t.fullName.toLowerCase()) ? 'pasted' : undefined}>
                      <label className={isSelected.has(t.fullName.toLowerCase()) ? 'checked' : ''}>
                        <input type="checkbox" checked={isSelected.has(t.fullName.toLowerCase())} disabled={disabled} onChange={() => toggle(t.fullName)} />
                        <span className="picker-name">
                          <span className="picker-schema">{t.schema}.</span>
                          {t.name}
                        </span>
                        <span className="picker-meta">
                          {t.rowCountKnown === false ? 'rows unknown' : `≈ ${formatNumber(t.rowCount)} rows`} · {t.columnCount} column
                          {t.columnCount === 1 ? '' : 's'}
                        </span>
                        {pasted.has(t.fullName.toLowerCase()) && <span className="picker-tag pasted-tag">pasted</span>}
                        {t.documented && <span className="picker-tag">in snapshot</span>}
                      </label>
                    </li>
                  ))}
                </ul>
              )}
              <details className="picker-paste">
                <summary>Paste table names</summary>
                <textarea
                  rows={3}
                  placeholder={'dbo.Orders\ndbo.Customers, Invoices'}
                  value={paste}
                  onChange={(e) => setPaste(e.target.value)}
                  aria-label="Table names, one per line or separated by commas"
                />
                {pasteResult && (
                  <div className="paste-result" role="status">
                    <span className="paste-summary">
                      {pasteResult.matched.length} found and selected
                      {pasteResult.unmatched.length > 0 && `, ${pasteResult.unmatched.length} not found`}
                    </span>
                    <div className="chips">
                      {pasteResult.matched.map((n) => (
                        <span key={n} className="chip ok">
                          <Icon name="check" />
                          {n}
                        </span>
                      ))}
                      {pasteResult.unmatched.map((n) => (
                        <span key={n} className="chip bad">
                          <Icon name="close" />
                          {n}
                        </span>
                      ))}
                    </div>
                  </div>
                )}
                <div className="picker-paste-foot">
                  <span className="muted-text">One name per line or comma-separated. The schema can be left out when the name is unique.</span>
                  <button type="button" className="btn secondary small" onClick={applyPaste} disabled={disabled || !paste.trim()}>
                    Select these
                  </button>
                </div>
              </details>
              <p className="muted-text picker-note">
                Only the selected tables are read and their files replaced; other tables keep their files.
                {selected.length === 0 && ' With nothing selected, Generate asks before reading all tables.'}
              </p>
            </>
          )}
        </div>
      )}
    </div>
  );
}

function ConfirmAllDialog({
  available,
  runOptions,
  loading,
  error,
  onCancel,
  onConfirm,
}: {
  available: AvailableTables | null;
  runOptions: RunOptions;
  loading: boolean;
  error: string | null;
  onCancel: () => void;
  onConfirm: () => void;
}) {
  return (
    <Modal title="Generate all tables?" subtitle="No tables are selected, so the snapshot covers the whole database." onClose={onCancel}>
      {loading && !available ? (
        <p className="muted-text">Counting tables in the database…</p>
      ) : available ? (
        <div className="confirm-count">
          <div>
            <strong>{formatNumber(available.count)}</strong>
            <span>tables</span>
          </div>
          <div>
            <strong>≈ {formatNumber(available.totalRows)}</strong>
            <span title="Estimated from database statistics">
              rows{available.tables.some((t) => t.rowCountKnown === false) ? ' (some tables unknown)' : ''}
            </span>
          </div>
        </div>
      ) : (
        <FormError error={`The tables could not be counted${error ? `: ${error}` : ''}. You can still generate all tables.`} />
      )}
      <p className="muted-text">
        {runOptions.schemaOnly
          ? "Every table's structure is read (no table data) and all snapshot files are replaced."
          : `Every table's structure and ${runOptions.sanitize ? 'sanitized' : 'unmasked (not sanitized)'} sample rows are read and all snapshot files are replaced.`}{' '}
        Large databases can take several minutes. To read only some tables, cancel and choose <em>Selected tables</em>.
      </p>
      <div className="modal-foot">
        <button type="button" className="btn secondary" onClick={onCancel}>
          Cancel
        </button>
        <button type="button" className="btn primary" onClick={onConfirm} disabled={loading && !available}>
          <Icon name="play" />
          Generate {available ? `all ${formatNumber(available.count)} tables` : 'all tables'}
        </button>
      </div>
    </Modal>
  );
}

function RunCard({
  summary,
  isNew,
  runId,
  selectedTables,
}: {
  summary: GenerationSummary;
  isNew: boolean;
  runId: string | null;
  selectedTables: string[] | null;
}) {
  const ok = summary.status === 'Succeeded';
  const issues = summary.errors.length + summary.warnings.length;
  // Runs from before these options existed have neither value: they were full, sanitized runs.
  const schemaOnly = summary.schemaOnly ?? summary.settings?.schemaOnly ?? false;
  const sanitized = summary.sanitized ?? summary.settings?.sanitized ?? true;
  return (
    <section className="card" aria-labelledby="run-title">
      <div className="card-head">
        <div>
          <h2 id="run-title">{isNew ? 'Generation result' : 'Last run'}</h2>
          <p className="hint">
            {formatDateTime(summary.completedAtUtc)}
            {runId && <> · <code>{runId}</code></>}
          </p>
          {selectedTables && (
            <p className="hint run-scope" title={selectedTables.join(', ')}>
              Selected tables only: {selectedTables.join(', ')}. Other tables kept their files.
            </p>
          )}
          {schemaOnly && <p className="hint">Structure only: no sample rows, statistics or row counts.</p>}
          {!schemaOnly && !sanitized && (
            <p className="hint warn-text">Not sanitized: the data files hold unmasked sample values.</p>
          )}
        </div>
        <span className={`run-badge${ok ? ' ok' : ''}`}>{statusLabel(summary.status)}</span>
      </div>
      <div className="card-body">
        <dl className="details-grid three">
          <Detail label="Tables" value={formatNumber(summary.tableCount)} />
          <Detail label="Schema files" value={formatNumber(summary.schemaFilesWritten)} />
          <Detail label="Data files" value={formatNumber(summary.dataFilesWritten)} />
          <Detail label="Failed data files" value={formatNumber(summary.dataFilesFailed)} />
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

// ---- AI documentation ----

type AiPhase = 'unknown' | 'noSnapshot' | 'generating' | 'notGenerated' | 'outOfDate' | 'failed' | 'stopped' | 'incomplete' | 'notChecked' | 'done';

/** Short label of each phase (badge and AI catalog tile). */
const AI_PHASE_LABEL: Record<AiPhase, string> = {
  unknown: 'Checking…',
  noSnapshot: 'Snapshot needed',
  generating: 'Generating…',
  notGenerated: 'Not generated yet',
  outOfDate: 'Out of date',
  failed: 'Check failed',
  stopped: 'Stopped',
  incomplete: 'Incomplete',
  notChecked: 'Not checked',
  done: 'Done',
};

/**
 * Where the AI documentation stands. "done" only when every file the prompt asks for exists, was written after
 * the snapshot, and Generate-Docs checked it after the last file was written and found no problems.
 */
function aiPhase(info: AiDocsStatus | null): AiPhase {
  if (!info) return 'unknown';
  if (!info.snapshot.exists) return 'noSnapshot';
  const { catalog: c, run } = info;
  if (run?.status === 'running') return 'generating';
  if (!c.exists) return 'notGenerated';
  if (c.outOfDate) return 'outOfDate';
  // A run's result only describes the files as they were when it finished.
  const current = run?.finishedUtc != null && c.updatedUtc != null && Date.parse(run.finishedUtc) >= Date.parse(c.updatedUtc);
  if (current && run.status === 'failed') return 'failed';
  if (!c.complete) return current && run.status === 'stopped' ? 'stopped' : 'incomplete';
  return current && run.status === 'passed' ? 'done' : 'notChecked';
}

function AiDocsCard({
  info,
  online,
  onRefresh,
  onViewPrompt,
  onCopy,
}: {
  info: AiDocsStatus | null;
  online: boolean | null;
  onRefresh: () => void;
  onViewPrompt: () => void;
  onCopy: (text: string) => void;
}) {
  const c = info?.catalog;
  const run = info?.run ?? null;
  const phase = aiPhase(info);
  const snapshotDone = info?.snapshot.exists === true;
  const files = c ? `${c.presentFiles} of ${c.expectedFiles} files` : '';
  const problems = `${run?.problems ?? 0} problem${run?.problems === 1 ? '' : 's'}`;

  const tone = phase === 'done' ? 'ok' : phase === 'generating' ? 'busy' : phase === 'unknown' ? 'wait' : 'todo';
  const title = phase === 'unknown' && online === false ? 'Not running' : AI_PHASE_LABEL[phase];
  const text: Record<AiPhase, string> = {
    unknown: 'The status appears once MetaXtract responds.',
    noSnapshot: 'The AI documentation is written from the snapshot, so generate one first.',
    generating: `Generate-Docs is running${run?.agent ? ` (${run.agent})` : ''}: ${files} written so far. This card updates by itself.`,
    notGenerated: 'Run Generate-Docs below to write the business documentation.',
    outOfDate: 'The snapshot has changed since the documentation was written. Run Generate-Docs again.',
    failed: `Generate-Docs found ${problems} in the result. See its log in the MetaXtract folder, then run it again.`,
    stopped: `Generate-Docs stopped before it finished (${files}). Run it again.`,
    incomplete: `Only ${files} are there. Run Generate-Docs again.`,
    notChecked: 'All files are there but were not checked after they were written. Run the command below with -CheckOnly.',
    done: `All ${c?.expectedFiles ?? 0} files written and checked, listed under AI catalog files.`,
  };

  // Step state: done, current (the next thing to do) or upcoming.
  const filesDone = c?.complete === true && !c.outOfDate && phase !== 'generating';
  const steps: { title: string; text: string; state: 'done' | 'current' | 'upcoming' }[] = [
    {
      title: 'Snapshot',
      text: snapshotDone ? formatDateTime(info?.snapshot.generatedAtUtc) : 'Use Generate above',
      state: snapshotDone ? 'done' : 'current',
    },
    {
      title: 'Generate-Docs',
      text: phase === 'generating' ? `Running · ${files}` : filesDone ? formatDateTime(c.updatedUtc) : c?.exists ? files : 'Run the command below',
      state: filesDone ? 'done' : snapshotDone ? 'current' : 'upcoming',
    },
    {
      title: 'Checked',
      text:
        phase === 'done'
          ? `Passed · ${formatDateTime(run?.finishedUtc)}`
          : phase === 'failed'
            ? `Failed · ${problems}`
            : phase === 'notChecked'
              ? 'Run with -CheckOnly'
              : 'Checked when Generate-Docs ends',
      state: phase === 'done' ? 'done' : phase === 'failed' || phase === 'notChecked' ? 'current' : 'upcoming',
    },
  ];
  const quote = (s: string) => (/\s/.test(s) ? `"${s}"` : s);
  const command = `${quote(info?.scriptPath ?? 'scripts\\Generate-Docs.bat')}${info?.databaseFolder ? ` -Database ${quote(info.databaseFolder)}` : ''}`;

  return (
    <section className="card ai-card" id="ai-docs" aria-labelledby="ai-docs-title">
      <div className="card-head">
        <div>
          <h2 id="ai-docs-title">AI documentation</h2>
          <p className="hint">An AI agent turns the snapshot into business documentation and JSON files.</p>
        </div>
        <span className={`ai-badge ${tone}`}>
          <span className="dot" />
          {title}
        </span>
      </div>
      <div className="card-body">
        <p className="ai-status-text">{text[phase]}</p>

        <ol className="ai-track" aria-label="Progress">
          {steps.map((s, i) => (
            <li key={s.title} className={`ai-step ${s.state}`}>
              <span className="ai-step-no">{s.state === 'done' ? <Icon name="check" /> : i + 1}</span>
              <span className="ai-step-text">
                <strong>{s.title}</strong>
                <small>{s.text}</small>
              </span>
            </li>
          ))}
        </ol>

        <div className="ai-run">
          <div className="ai-run-head">
            <strong>Run in a terminal on this machine</strong>
            <span>Choose an agent when asked and confirm, then wait for “passed all checks”.</span>
          </div>
          <div className="path-box command-box">
            <code title={command}>{command}</code>
            <button type="button" aria-label="Copy command" title="Copy command" onClick={() => onCopy(command)}>
              <Icon name="copy" />
            </button>
          </div>
        </div>

        <div className="ai-agents">
          <span className="data-label">Agents found</span>
          {!info ? (
            <span className="muted-text">—</span>
          ) : info.agents.length === 0 ? (
            <span className="muted-text">None. Install and sign in to Claude Code (claude) or Codex CLI (codex).</span>
          ) : (
            <div className="chips">
              {info.agents.map((a) => (
                <span
                  key={a.command}
                  className={`chip${a.tested ? ' ok' : ''}`}
                  title={a.tested ? `${a.name} (tested)` : `${a.name} (untested): run Generate-Docs with -AllowUntested to use it`}
                >
                  {a.tested && <Icon name="check" />}
                  {a.name}
                  <code>{a.command}</code>
                  {!a.tested && <small>(needs -AllowUntested)</small>}
                </span>
              ))}
              {info.unsupportedAgents.map((a) => (
                <span key={a.command} className="chip muted" title="Installed, but not supported by Generate-Docs">
                  {a.name}
                </span>
              ))}
            </div>
          )}
        </div>

        <details className="ai-details">
          <summary>Data sharing and output</summary>
          <div className="security-note">
            <Icon name="shield" />
            <span>
              The snapshot (structure and sanitized sample rows, with masked values still masked) and the prompt are sent to
              the chosen agent's AI provider, using the model set up for that agent on this machine. Generate-Docs asks before
              sending. Check that sharing this database with that provider is allowed.
            </span>
          </div>
          <PathBox label="AI documentation folder" path={c?.directory} onCopy={onCopy} />
        </details>

        <div className="section-footer ai-footer">
          <button type="button" className="text-action" onClick={onRefresh}>
            Refresh status
          </button>
          <button type="button" className="btn secondary small" onClick={onViewPrompt} disabled={!info?.promptAvailable}>
            <Icon name="file" />
            View prompt
          </button>
        </div>
      </div>
    </section>
  );
}

function PromptDialog({ onClose }: { onClose: () => void }) {
  const [text, setText] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    let cancelled = false;
    api
      .aiPrompt()
      .then((t) => !cancelled && setText(t))
      .catch((e) => !cancelled && setError(errorText(e)));
    return () => {
      cancelled = true;
    };
  }, []);
  return (
    <Modal title="AI documentation prompt" subtitle="prompt.md: exactly what Generate-Docs gives the agent." onClose={onClose} wide>
      {error ? <FormError error={error} /> : text === null ? <p className="muted-text">Loading…</p> : <pre>{text}</pre>}
      <div className="modal-foot">
        <button type="button" className="btn secondary" onClick={onClose}>
          Close
        </button>
      </div>
    </Modal>
  );
}

// ---- Connection ----

function ConnectionCard({ status, config }: { status: BackendStatus | null; config: BackendConfiguration | null }) {
  const c = config?.connection;
  const server = c?.server ?? status?.server;
  return (
    <section className="card" id="source" aria-labelledby="source-title">
      <div className="card-head">
        <div>
          <h2 id="source-title">Database connection</h2>
          <p className="hint">From appsettings.json; change it there</p>
        </div>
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
      </div>
    </section>
  );
}

/** A folder path with a copy button. */
function PathBox({ label, path, onCopy }: { label: string; path: string | null | undefined; onCopy: (path: string) => void }) {
  return (
    <>
      <div className="output-head">
        <span>{label}</span>
      </div>
      <div className="path-box">
        <code title={path ?? undefined}>{path ?? '—'}</code>
        {path && (
          <button type="button" aria-label={`Copy ${label.toLowerCase()}`} title={`Copy ${label.toLowerCase()}`} onClick={() => onCopy(path)}>
            <Icon name="copy" />
          </button>
        )}
      </div>
    </>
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
  id,
  title,
  hint,
  emptyTitle,
  emptyText,
  files,
  isLocked,
  onPreview,
  onDownload,
  onDownloadAll,
  isDownloading,
  downloadAllLocked,
  onDeleteAll,
  deleteAllBlocked,
}: {
  id: string;
  title: string;
  hint: string;
  emptyTitle: string;
  emptyText: string;
  files: GeneratedFile[];
  isLocked: (file: GeneratedFile) => boolean;
  onPreview: (file: GeneratedFile) => void;
  onDownload: (file: GeneratedFile) => void;
  onDownloadAll: () => void;
  /** Whether that file's download (or, without a file, the zip of all files) is running. */
  isDownloading: (file?: GeneratedFile) => boolean;
  /** Download all is refused for this account (it lacks the data permission). */
  downloadAllLocked?: boolean;
  /** Opens the delete-all confirmation; omitted when the account may not delete (no Generate permission). */
  onDeleteAll?: () => void;
  /** Why deleting is not possible right now (a run in progress); null when it is. */
  deleteAllBlocked?: string | null;
}) {
  const downloadingAll = isDownloading();
  const [search, setSearch] = useState('');
  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    return q ? files.filter((f) => f.path.toLowerCase().includes(q) || KIND_LABEL[f.kind].toLowerCase().includes(q)) : files;
  }, [files, search]);

  return (
    <section className="card" id={id} aria-labelledby={`${id}-title`}>
      <div className="file-head">
        <div>
          <h2 id={`${id}-title`}>{title}</h2>
          <p className="hint">{hint}</p>
        </div>
      </div>
      {files.length === 0 ? (
        <div className="empty-state">
          <div className="empty-illustration">
            <Icon name="folder" />
          </div>
          <h3>{emptyTitle}</h3>
          <p>{emptyText}</p>
        </div>
      ) : (
        <div className="file-list">
          <div className="file-toolbar">
            <div className="file-search">
              <Icon name="search" />
              <input aria-label={`Search ${title.toLowerCase()}`} placeholder="Search files…" value={search} onChange={(e) => setSearch(e.target.value)} />
            </div>
          </div>
          {filtered.length === 0 ? (
            <p className="no-match">No files match that search.</p>
          ) : (
            <ul className="file-rows">
              {filtered.map((f) => (
                <FileRow key={f.path} file={f} locked={isLocked(f)} downloading={isDownloading(f)} onPreview={onPreview} onDownload={onDownload} />
              ))}
            </ul>
          )}
          <div className="mini-foot">
            <span>
              Showing {filtered.length} of {files.length} files
            </span>
            <div className="mini-foot-actions">
              {onDeleteAll && (
                <button type="button" className="danger" onClick={onDeleteAll} disabled={!!deleteAllBlocked} title={deleteAllBlocked ?? undefined}>
                  <Icon name="trash" /> Delete all
                </button>
              )}
              <button
                type="button"
                onClick={onDownloadAll}
                disabled={downloadingAll || downloadAllLocked}
                aria-busy={downloadingAll}
                title={downloadAllLocked ? 'Your account cannot view sample data, which these files can contain' : undefined}
              >
                {downloadAllLocked && <Icon name="lock" />}
                {downloadingAll ? 'Downloading…' : 'Download all'} <Icon name="down" />
              </button>
            </div>
          </div>
        </div>
      )}
    </section>
  );
}

/**
 * Confirms deleting every file of one folder (snapshot or AI catalog): the database folder name must be typed.
 * The backend checks the same name and refuses while a run writes to that folder.
 */
function DeleteAllDialog({
  source,
  fileCount,
  directory,
  dbFolder,
  onCancel,
  onDeleted,
  onCopy,
}: {
  source: FileSource;
  fileCount: number;
  directory: string | null | undefined;
  dbFolder: string;
  onCancel: () => void;
  onDeleted: (result: DeleteResult) => void;
  onCopy: (path: string) => void;
}) {
  const [typed, setTyped] = useState('');
  const [deleting, setDeleting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const what = source === 'ai' ? 'AI catalog files' : 'snapshot files';
  const matches = typed.trim().toLowerCase() === dbFolder.toLowerCase();

  const remove = async () => {
    setDeleting(true);
    setError(null);
    try {
      onDeleted(await (source === 'ai' ? api.deleteAiFiles(typed.trim()) : api.deleteFiles(typed.trim())));
    } catch (e) {
      setError(errorText(e));
      setDeleting(false);
    }
  };

  return (
    <Modal title={`Delete all ${what}?`} subtitle="This cannot be undone. The database itself is not changed." onClose={onCancel}>
      <p className="muted-text">
        All {formatNumber(fileCount)} {what} are deleted
        {source === 'ai'
          ? '. The snapshot files stay; run Generate-Docs to write the documentation again.'
          : '. The AI catalog files stay; generate a snapshot to read the database again.'}
      </p>
      {directory && <PathBox label="Folder" path={directory} onCopy={onCopy} />}
      <div className="field">
        <label htmlFor="delete-confirm">
          Type <code>{dbFolder}</code> to confirm
        </label>
        <div className="input-wrap">
          <input
            id="delete-confirm"
            autoComplete="off"
            spellCheck={false}
            value={typed}
            onChange={(e) => setTyped(e.target.value)}
            onKeyDown={(e) => e.key === 'Enter' && matches && !deleting && void remove()}
          />
        </div>
      </div>
      <FormError error={error} />
      <div className="modal-foot">
        <button type="button" className="btn secondary" onClick={onCancel}>
          Cancel
        </button>
        <button type="button" className="btn danger" onClick={() => void remove()} disabled={!matches || deleting}>
          <Icon name="trash" />
          {deleting ? 'Deleting…' : `Delete ${formatNumber(fileCount)} files`}
        </button>
      </div>
    </Modal>
  );
}

/** One file with type badge, details, size, preview and download (snapshot and AI documentation lists). */
function FileRow({
  file: f,
  locked,
  downloading,
  onPreview,
  onDownload,
}: {
  file: GeneratedFile;
  locked: boolean;
  downloading: boolean;
  onPreview: (file: GeneratedFile) => void;
  onDownload: (file: GeneratedFile) => void;
}) {
  const lockedHint = 'Locked: this file can contain sample data, which your account cannot view.';
  const isMarkdown = f.path.toLowerCase().endsWith('.md');
  return (
    <li className="file-row">
      <span className={`file-type ${isMarkdown ? 'md' : ''}`}>{isMarkdown ? 'MD' : 'JSON'}</span>
      <div className="file-main">
        <b title={f.path}>{fileName(f.path)}</b>
        <span>
          {KIND_LABEL[f.kind]}
          {locked && <Icon name="lock" className="inline-icon" />}
          {f.path.includes('/') && <> · {f.path.slice(0, f.path.lastIndexOf('/'))}</>} · {formatDateTime(f.lastModifiedUtc)}
        </span>
      </div>
      <span className="file-size">{formatSize(f.sizeBytes)}</span>
      <button
        type="button"
        className="icon-btn"
        title={locked ? lockedHint : `Preview ${fileName(f.path)}`}
        aria-label={`Preview ${f.path}`}
        disabled={locked}
        onClick={() => onPreview(f)}
      >
        <Icon name="eye" />
      </button>
      <button
        type="button"
        className={`icon-btn${downloading ? ' is-busy' : ''}`}
        title={locked ? lockedHint : downloading ? 'Downloading…' : `Download ${fileName(f.path)}`}
        aria-label={downloading ? `Downloading ${f.path}…` : `Download ${f.path}`}
        aria-busy={downloading}
        disabled={locked || downloading}
        onClick={() => onDownload(f)}
      >
        <Icon name="down" />
      </button>
    </li>
  );
}

// ---- Dialogs ----

const FOCUSABLE = 'a[href], button, input, select, textarea, summary, [tabindex]:not([tabindex="-1"])';

function Modal({ title, subtitle, onClose, children, wide }: { title: string; subtitle: ReactNode; onClose: () => void; children: ReactNode; wide?: boolean }) {
  const closeRef = useRef<HTMLButtonElement>(null);
  const panelRef = useRef<HTMLElement>(null);
  // Latest onClose without re-running the effect: the page re-renders on every status poll.
  const onCloseRef = useRef(onClose);
  useEffect(() => {
    onCloseRef.current = onClose;
  });
  useEffect(() => {
    const previous = document.activeElement as HTMLElement | null;
    closeRef.current?.focus();
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        e.preventDefault();
        onCloseRef.current();
        return;
      }
      // Focus trap: Tab and Shift+Tab cycle through the dialog's controls.
      const panel = panelRef.current;
      if (e.key !== 'Tab' || !panel) return;
      const focusable = [...panel.querySelectorAll<HTMLElement>(FOCUSABLE)].filter((el) => !el.matches(':disabled') && el.getClientRects().length > 0);
      const active = document.activeElement as HTMLElement | null;
      if (!focusable.length) {
        e.preventDefault();
        return;
      }
      const first = focusable[0];
      const last = focusable[focusable.length - 1];
      if (!active || !panel.contains(active)) {
        e.preventDefault();
        first.focus();
      } else if (e.shiftKey && active === first) {
        e.preventDefault();
        last.focus();
      } else if (!e.shiftKey && active === last) {
        e.preventDefault();
        first.focus();
      }
    };
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('keydown', onKey);
      previous?.focus?.();
    };
  }, []);

  return (
    <div className="modal-backdrop" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <section ref={panelRef} className={`modal${wide ? ' wide' : ''}`} role="dialog" aria-modal="true" aria-labelledby="modalTitle">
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

function GuideDialog({ dbFolder, onClose }: { dbFolder: string; onClose: () => void }) {
  return (
    <Modal title="Set up MetaXtract" subtitle="One-time setup, usually done by whoever installs MetaXtract." onClose={onClose}>
      <ol className="guide-steps">
        <li>
          <strong>Start MetaXtract.</strong> Double-click <code>scripts\Start.bat</code> in the MetaXtract folder. This page connects by
          itself.
        </li>
        <li>
          <strong>Choose the database.</strong> In <code>appsettings.json</code> (same folder), set the server and database name
          under <code>ConnectionStrings</code>, then restart MetaXtract.
        </li>
        <li>
          <strong>Set the password.</strong> In the same file, set <code>Password</code> under <code>Security</code> (the user
          name is <code>admin</code> unless you change <code>UserName</code>), then restart MetaXtract and sign in.
        </li>
        <li>
          <strong>Generate.</strong> Select the Generate button. The files appear under <em>Snapshot files</em>.
        </li>
        <li>
          <strong>Optional: AI documentation.</strong> Run <code>scripts\Generate-Docs.bat</code> in the MetaXtract folder to have an
          installed AI agent write business documentation into <code>data\{dbFolder}\catalog</code>. The <em>AI documentation</em> card
          on this page shows the steps, the agents found and whether the documentation is up to date.
        </li>
      </ol>
      <div className="security-note">
        <Icon name="help" />
        <span>
          The password is stored as plain text in <code>appsettings.json</code>, so keep that file private. Keep your copy
          when you update MetaXtract. More detail is in <code>README.md</code>.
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

function ConfigurationDialog({
  config,
  online,
  onClose,
  runOptions,
  configuredRun,
  onRunOptions,
  runOptionsDisabled,
}: {
  config: BackendConfiguration | null;
  online: boolean | null;
  onClose: () => void;
  /** The snapshot options for the next run; null when the account may not generate (the section is hidden). */
  runOptions: RunOptions | null;
  configuredRun: RunOptions;
  onRunOptions: (options: RunOptions) => void;
  /** A snapshot is running: the options cannot be changed. */
  runOptionsDisabled: boolean;
}) {
  const c = config?.connection;
  const list = (items: string[]) => (items.length ? items.join(', ') : 'All');
  return (
    <Modal
      title="Configuration"
      subtitle="Snapshot options for the next run, and the settings MetaXtract is running with. Passwords and keys are never shown."
      onClose={onClose}
      wide
    >
      {!config ? (
        <p className="muted-text">{online === false ? 'MetaXtract is not running.' : 'Loading configuration…'}</p>
      ) : (
        <>
          {c?.error && (
            <div className="inline-error" role="alert">
              <Icon name="alert" />
              <span>Connection string could not be read: {c.error}</span>
            </div>
          )}
          {runOptions && (
            <RunOptionsPanel options={runOptions} configured={configuredRun} onChange={onRunOptions} disabled={runOptionsDisabled} />
          )}
          <ConfigSection title="Connection">
            <Detail label="Provider" value={providerLabel(c?.provider)} />
            <Detail label="Server" value={(c?.server ?? '—') + (c?.port ? `:${c.port}` : '')} mono />
            <Detail label="Database" value={c?.database ?? '—'} mono />
            <Detail label="Authentication" value={c?.authentication ?? '—'} />
            <Detail label="User" value={c?.userName ?? '—'} />
            <Detail label="Encryption" value={c?.encryption ?? '—'} />
            {c?.trustServerCertificate != null && <Detail label="Trust server certificate" value={yesNo(c.trustServerCertificate)} />}
            <Detail label="Access" value={c?.readOnly ? 'Read-only (checked by MetaXtract)' : 'Read/write'} />
            <Detail label="Application name" value={c?.applicationName ?? '—'} mono />
          </ConfigSection>
          <ConfigSection title="Extraction">
            <Detail label="Command timeout" value={`${config.extraction.commandTimeoutSeconds} s`} />
            <Detail label="Included schemas" value={list(config.extraction.includeSchemas)} />
            <Detail label="Excluded schemas" value={config.extraction.excludeSchemas.length ? config.extraction.excludeSchemas.join(', ') : 'None'} />
            <Detail label="Exact row counts (during snapshot)" value={yesNo(config.extraction.exactRowCounts)} />
            <Detail label="Trigger source code" value={yesNo(config.extraction.includeModuleDefinitions)} />
            <Detail label="Delete files of removed tables" value={yesNo(config.extraction.removeStaleFiles)} />
            <Detail label="Structure only (default for Generate)" value={yesNo(config.extraction.schemaOnly)} />
          </ConfigSection>
          <ConfigSection title="Sampling">
            <Detail label="Rows per table" value={formatNumber(config.sampling.maxRowsPerTable)} />
            <Detail label="Max string length" value={formatNumber(config.sampling.maxStringLength)} />
            <Detail label="Full table profile up to" value={`${formatNumber(config.sampling.fullProfileMaxRows)} rows`} />
          </ConfigSection>
          <ConfigSection title="Sanitization">
            <Detail
              label="Sanitization (default for Generate)"
              value={config.sanitization.enabled ? 'On' : <span className="warn-text">Off (sample values saved unmasked)</span>}
            />
            <Detail
              label="Free-text scrubbing"
              value={config.sanitization.enabled ? yesNo(config.sanitization.scrubFreeText) : 'Off (sanitization is off; still on for structure-only runs)'}
            />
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
            <Detail label="Sign-in user" value={config.security.userName} mono />
            <Detail
              label="Password"
              value={config.security.passwordConfigured ? 'Set' : <span className="warn-text">Not set (nobody can sign in)</span>}
            />
            <Detail label="Sign-in lasts" value={`${config.security.sessionHours} h without activity`} />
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

function PreviewDialog({
  file,
  source,
  onClose,
  onDownload,
  downloading,
}: {
  file: GeneratedFile;
  source: FileSource;
  onClose: () => void;
  onDownload: () => void;
  downloading: boolean;
}) {
  const [content, setContent] = useState<string | null>(null);
  // Large JSON is shown as stored (not re-indented) to keep the preview responsive.
  const [unformatted, setUnformatted] = useState(false);
  const [error, setError] = useState<{ message: string; forbidden: boolean } | null>(null);
  const isMarkdown = file.path.toLowerCase().endsWith('.md');
  const [showSource, setShowSource] = useState(false);

  useEffect(() => {
    let cancelled = false;
    loadFile(file, source)
      .then((blob) => blob.text())
      .then((text) => {
        if (cancelled) return;
        let shown = text;
        const isJson = file.path.toLowerCase().endsWith('.json');
        if (isJson && text.length <= PREVIEW_LIMIT) {
          try {
            shown = JSON.stringify(JSON.parse(text), null, 2);
          } catch {
            /* show as-is */
          }
        }
        setUnformatted(isJson && text.length > PREVIEW_LIMIT);
        setContent(shown);
      })
      .catch((e) => !cancelled && setError({ message: errorText(e), forbidden: e instanceof ApiError && e.status === 403 }));
    return () => {
      cancelled = true;
    };
  }, [file, source]);

  const truncated = content !== null && content.length > PREVIEW_LIMIT;
  const shown = content !== null && truncated ? content.slice(0, PREVIEW_LIMIT) : content;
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
          <Icon name={error.forbidden ? 'lock' : 'alert'} />
          <span>{error.message}</span>
        </div>
      ) : shown === null ? (
        <p className="muted-text">Loading…</p>
      ) : isMarkdown && !showSource ? (
        <Suspense fallback={<p className="muted-text">Loading…</p>}>
          <MarkdownView text={shown} />
        </Suspense>
      ) : (
        <pre tabIndex={0}>{shown}</pre>
      )}
      {!error && (unformatted || truncated) && (
        <p className="muted-text">
          {unformatted && 'This JSON file is large, so it is shown unformatted. '}
          {truncated && `Preview shows the first ${formatNumber(PREVIEW_LIMIT)} characters. Download for the full file.`}
        </p>
      )}
      <div className="modal-foot">
        {isMarkdown && !error && content !== null && (
          <button type="button" className="btn secondary" onClick={() => setShowSource((s) => !s)} aria-pressed={showSource}>
            {showSource ? 'Show rendered' : 'Show source'}
          </button>
        )}
        <button type="button" className="btn secondary" onClick={onClose}>
          Close
        </button>
        <button type="button" className="btn primary" onClick={onDownload} disabled={error !== null || downloading} aria-busy={downloading}>
          <Icon name="down" /> {downloading ? 'Downloading…' : 'Download file'}
        </button>
      </div>
    </Modal>
  );
}
