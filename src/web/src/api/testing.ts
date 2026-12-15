import { vi } from 'vitest';

/** Fetch doubles shared by the client tests. */
export const json = (body: unknown, init: ResponseInit = {}) =>
  new Response(JSON.stringify(body), { headers: { 'Content-Type': 'application/json' }, ...init });
export const problem = (status: number, code: string, extra: Record<string, unknown> = {}) =>
  new Response(JSON.stringify({ type: `https://capturehub.local/problems/${code}`, title: code, status, code, traceId: 't', ...extra }), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });

export function recorder(responses: (Response | Error)[]) {
  const calls: { url: string; init: RequestInit }[] = [];
  const queue = [...responses];
  const fetchImpl = vi.fn((url: RequestInfo | URL, init?: RequestInit) => {
    calls.push({ url: typeof url === 'string' ? url : url instanceof URL ? url.href : url.url, init: init ?? {} });
    const next = queue.shift();
    if (!next) throw new Error('unexpected request');
    return next instanceof Error ? Promise.reject(next) : Promise.resolve(next);
  });
  return { calls, fetchImpl: fetchImpl as unknown as typeof fetch };
}

export const headerOf = (call: { init: RequestInit } | undefined, name: string) => new Headers(call?.init.headers).get(name);
export const bodyOf = (call: { init: RequestInit } | undefined): unknown => {
  const body = call?.init.body;
  if (typeof body !== 'string') throw new Error('expected a string body');
  return JSON.parse(body) as unknown;
};
