import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// The build is written into the API's wwwroot so the .NET backend serves the UI (single process).
// `npm run dev` proxies /api to a backend started separately on port 5277.
export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../MetaXtract.Api/wwwroot',
    emptyOutDir: true,
  },
  server: {
    port: 5178,
    proxy: { '/api': 'http://localhost:5277' },
  },
});
