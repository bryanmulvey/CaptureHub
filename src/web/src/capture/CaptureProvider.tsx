import { createContext, useContext, type ReactNode } from 'react';
import type { CaptureClient } from './captureClient';

const CaptureContext = createContext<CaptureClient | null>(null);

/** Gives pages the capture client. It must sit inside `NotesProvider`, whose query cache the page refreshes. */
export function CaptureProvider({ client, children }: { client: CaptureClient; children: ReactNode }) {
  return <CaptureContext.Provider value={client}>{children}</CaptureContext.Provider>;
}

export function useCaptureClient(): CaptureClient {
  const client = useContext(CaptureContext);
  if (!client) throw new Error('useCaptureClient must be used inside CaptureProvider');
  return client;
}
