import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// ChatRoom frontend build configuration (replaces Create React App).
// Output goes to dist/; source maps are disabled via GENERATE_SOURCEMAP=false
// in the build script and via sourcemap: false here.
export default defineConfig({
  plugins: [react()],
  root: '.',
  build: {
    outDir: 'dist',
    sourcemap: false,
  },
  server: {
    port: 3000,
  },
});
