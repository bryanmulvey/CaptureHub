/** Registers the service worker in production builds only; the dev server must not serve a stale shell. */
export async function registerServiceWorker(): Promise<ServiceWorkerRegistration | undefined> {
  if (!import.meta.env.PROD || !('serviceWorker' in navigator)) {
    return undefined;
  }
  return navigator.serviceWorker.register('/sw.js', { scope: '/', updateViaCache: 'none' });
}
