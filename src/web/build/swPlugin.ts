import { createHash } from 'node:crypto';
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve, sep } from 'node:path';
import { build, type Plugin } from 'vite';

interface Options {
  /** Service worker source, relative to the Vite root. */
  entry: string;
  /** File name written to the output directory root. */
  fileName: string;
}

function listFiles(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const full = join(dir, name);
    return statSync(full).isDirectory() ? listFiles(full) : [full];
  });
}

/**
 * Compiles the service worker as its own bundle after the app build, and bakes in a versioned precache list.
 * The version is a hash of every precached file, so any change to the shell or assets produces a new cache and an
 * update the browser can detect; unchanged builds produce an identical worker (byte-stable updates).
 */
export function serviceWorkerPlugin({ entry, fileName }: Options): Plugin {
  let root = '';
  let outDir = '';
  return {
    name: 'capturehub-service-worker',
    apply: 'build',
    configResolved(config) {
      root = config.root;
      outDir = resolve(config.root, config.build.outDir);
    },
    async closeBundle() {
      const files = listFiles(outDir)
        .map((file) => relative(outDir, file).split(sep).join('/'))
        .filter((file) => file !== fileName && !file.endsWith('.map'))
        .sort();
      const hash = createHash('sha256');
      for (const file of files) {
        hash.update(file).update(readFileSync(join(outDir, file)));
      }
      const precache = files.map((file) => `/${file}`);

      await build({
        configFile: false,
        root,
        publicDir: false,
        logLevel: 'warn',
        define: {
          __SW_VERSION__: JSON.stringify(hash.digest('hex').slice(0, 16)),
          __PRECACHE__: JSON.stringify(precache),
        },
        build: {
          outDir,
          emptyOutDir: false,
          sourcemap: false,
          minify: true,
          lib: { entry: resolve(root, entry), formats: ['iife'], name: 'CaptureHubServiceWorker', fileName: () => fileName },
        },
      });
    },
  };
}
