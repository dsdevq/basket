import {defineConfig} from 'vitest/config';

export default defineConfig({
  test: {
    // The gate also runs on shared hosts under heavy load. There a page spec's first test, about 1 s on an idle
    // machine, took up to 30 s, past Vitest's 5 s default. The limit only catches a test that never finishes,
    // so it sits well above that.
    testTimeout: 60_000,
  },
});
