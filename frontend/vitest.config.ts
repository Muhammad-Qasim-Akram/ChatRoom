import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

export default defineConfig({
  plugins: [react()],
  test: {
    environment: 'jsdom',
    globals: true,
    include: ['src/**/*.test.{ts,tsx}'],
    // threads pool breaks Linux CI (undici "reading 'bind'" in workers); forks is safe there.
    pool: process.env.CI ? 'forks' : 'threads',
  },
});
