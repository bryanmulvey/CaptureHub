/// <reference lib="webworker" />
import { CaptureHubDb } from '../storage/db';
import { handleShareTarget } from './shareTarget';

declare const self: ServiceWorkerGlobalScope;

const CACHE_PREFIX = 'capturehub-shell-';
const CACHE_NAME = `${CACHE_PREFIX}${__SW_VERSION__}`;
const SHELL = '/index.html';
/** Server routes: the service worker never answers or caches them, so authenticated reads are never stored. */
const SERVER_PREFIXES = ['/api/', '/connect/', '/mcp', '/.well-known/', '/health/'];

const db = new CaptureHubDb();

self.addEventListener('install', (event) => {
  // No automatic skipWaiting: an update waits until the page asks for it, so a user mid-capture is never interrupted.
  event.waitUntil(caches.open(CACHE_NAME).then((cache) => cache.addAll([...__PRECACHE__])));
});

self.addEventListener('activate', (event) => {
  event.waitUntil(
    (async () => {
      for (const key of await caches.keys()) {
        if (key.startsWith(CACHE_PREFIX) && key !== CACHE_NAME) {
          await caches.delete(key);
        }
      }
      await self.clients.claim();
    })(),
  );
});

self.addEventListener('message', (event) => {
  if ((event.data as { type?: unknown } | null)?.type === 'SKIP_WAITING') {
    void self.skipWaiting();
  }
});

function isServerRoute(pathname: string): boolean {
  return SERVER_PREFIXES.some((prefix) => pathname === prefix.replace(/\/$/, '') || pathname.startsWith(prefix));
}

self.addEventListener('fetch', (event) => {
  const request = event.request;
  const url = new URL(request.url);
  if (url.origin !== self.location.origin) {
    return;
  }

  if (request.method === 'POST' && url.pathname === '/share-target') {
    event.respondWith(handleShareTarget(request, db, self.location.origin));
    return;
  }

  if (request.method !== 'GET' || isServerRoute(url.pathname)) {
    return;
  }

  if (request.mode === 'navigate') {
    // Network first so a deployed update shows immediately; the cached shell only covers being offline.
    event.respondWith(
      fetch(request).catch(async () => (await caches.match(SHELL, { cacheName: CACHE_NAME })) ?? Response.error()),
    );
    return;
  }

  if (__PRECACHE__.includes(url.pathname)) {
    event.respondWith(
      caches.match(request, { cacheName: CACHE_NAME }).then((cached) => cached ?? fetch(request)),
    );
  }
});
