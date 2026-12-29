import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

const api = 'http://127.0.0.1:5080';

export default defineConfig({
  plugins: [react()],
  server: {
    host: '127.0.0.1',
    proxy: { '/api': api, '/health': api, '/hubs': { target: api, ws: true } },
  },
  test: { environment: 'jsdom', setupFiles: 'src/testing.tsx' },
});
