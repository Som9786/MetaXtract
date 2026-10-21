import type { CSSProperties } from 'react';

// Stroke icons (24x24). Styled by `svg` rules in styles.css (currentColor stroke).

const PATHS = {
  db: (
    <>
      <ellipse cx="12" cy="5" rx="8" ry="3" />
      <path d="M4 5v14c0 1.66 3.58 3 8 3s8-1.34 8-3V5M4 12c0 1.66 3.58 3 8 3s8-1.34 8-3" />
    </>
  ),
  grid: (
    <>
      <rect height="7" rx="1.5" width="7" x="3" y="3" />
      <rect height="7" rx="1.5" width="7" x="14" y="3" />
      <rect height="7" rx="1.5" width="7" x="3" y="14" />
      <rect height="7" rx="1.5" width="7" x="14" y="14" />
    </>
  ),
  play: <path d="M7 4l13 8-13 8V4z" />,
  trash: <path d="M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3" />,
  file: (
    <>
      <path d="M6 3h8l5 5v13H6a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z" />
      <path d="M14 3v6h6M8 14h8M8 18h6" />
    </>
  ),
  clock: (
    <>
      <circle cx="12" cy="12" r="9" />
      <path d="M12 7v5l3 2" />
    </>
  ),
  settings: (
    <>
      <path
        d="M9.8 3h4.4l.7 2.6 2.2 1.2 2.5-.8 2.2 3.8-1.8 1.9v2.6l1.8 1.9-2.2 3.8-2.5-.8-2.2 1.2-.7 2.6H9.8l-.7-2.6-2.2-1.2-2.5.8-2.2-3.8 1.8-1.9v-2.6L2.2 9.8 4.4 6l2.5.8 2.2-1.2L9.8 3z"
        transform="translate(0,-1) scale(.98)"
      />
      <circle cx="12" cy="12" r="3" />
    </>
  ),
  alert: (
    <>
      <path d="M12 3L2 21h20L12 3z" />
      <path d="M12 9v5M12 18h.01" />
    </>
  ),
  check: <path d="M4 12l5 5L20 6" />,
  chev: <path d="M9 18l6-6-6-6" />,
  arrow: <path d="M5 12h14m-6-6l6 6-6 6" />,
  copy: (
    <>
      <rect height="12" rx="2" width="12" x="8" y="8" />
      <path d="M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2" />
    </>
  ),
  eye: (
    <>
      <path d="M2 12s3.5-6 10-6 10 6 10 6-3.5 6-10 6-10-6-10-6z" />
      <circle cx="12" cy="12" r="3" />
    </>
  ),
  eyeoff: (
    <>
      <path d="M3 3l18 18M8.3 6.7A12.6 12.6 0 0 1 12 6c6.5 0 10 6 10 6a18 18 0 0 1-3 3.4M15.6 17.4A12.3 12.3 0 0 1 12 18C5.5 18 2 12 2 12a18 18 0 0 1 3-3.6" />
      <path d="M10 10a3 3 0 0 0 4 4" />
    </>
  ),
  down: <path d="M12 3v13M7 11l5 5 5-5M4 19v2h16v-2" />,
  sun: (
    <>
      <circle cx="12" cy="12" r="4" />
      <path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4m11.4 11.4 1.4 1.4M2 12h2m16 0h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4" />
    </>
  ),
  moon: <path d="M20 15a8.5 8.5 0 0 1-11-11 8.5 8.5 0 1 0 11 11z" />,
  help: (
    <>
      <circle cx="12" cy="12" r="9" />
      <path d="M9.5 9a2.6 2.6 0 1 1 4.4 1.9c-1.1 1-1.9 1.2-1.9 3M12 17.5h.01" />
    </>
  ),
  search: (
    <>
      <circle cx="10.5" cy="10.5" r="7" />
      <path d="M16 16l5 5" />
    </>
  ),
  close: <path d="M5 5l14 14M19 5L5 19" />,
  menu: <path d="M4 6h16M4 12h16M4 18h16" />,
  folder: <path d="M3 6a2 2 0 0 1 2-2h5l2 3h7a2 2 0 0 1 2 2v10H3V6z" />,
  lightning: <path d="M13 2L4 13h7l-1 9 10-12h-7l0-8z" />,
  shield: (
    <>
      <path d="M12 2l8 4v6c0 5-3.6 8.3-8 10-4.4-1.7-8-5-8-10V6l8-4z" />
      <path d="M9 12l2 2 4-4" />
    </>
  ),
  lock: (
    <>
      <rect height="10" rx="2" width="14" x="5" y="11" />
      <path d="M8 11V8a4 4 0 0 1 8 0v3" />
    </>
  ),
} as const;

export type IconName = keyof typeof PATHS;

export function Icon({ name, className, style }: { name: IconName; className?: string; style?: CSSProperties }) {
  return (
    <svg viewBox="0 0 24 24" aria-hidden="true" focusable="false" className={className} style={style}>
      {PATHS[name]}
    </svg>
  );
}
