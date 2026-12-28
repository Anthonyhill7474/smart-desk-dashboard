import react from '@vitejs/plugin-react';
import { defineConfig, loadEnv } from 'vite';

export default defineConfig(({ mode }) => {
  const { BACKEND_URL } = loadEnv(mode, '.', 'BACKEND_');

  return {
    plugins: [react()],
    server: {
      host: '127.0.0.1',
      port: 5173,
      strictPort: true,
      proxy: {
        '^/api(?:/|\\?|$)': { target: BACKEND_URL || 'http://127.0.0.1:5080', ws: true },
      },
    },
    preview: { proxy: {} },
  };
});
