import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createContext, useContext, useState, type ReactNode } from 'react';
import type { NotesClient } from './notesClient';

const NotesContext = createContext<NotesClient | null>(null);

/** Gives pages the notes client and a query cache that lives as long as the signed-in app (a new one per router, so tests never share). */
export function NotesProvider({ client, children }: { client: NotesClient; children: ReactNode }) {
  const [queryClient] = useState(() => new QueryClient({ defaultOptions: { queries: { retry: false, refetchOnWindowFocus: false, staleTime: 0 } } }));
  return (
    <QueryClientProvider client={queryClient}>
      <NotesContext.Provider value={client}>{children}</NotesContext.Provider>
    </QueryClientProvider>
  );
}

export function useNotesClient(): NotesClient {
  const client = useContext(NotesContext);
  if (!client) throw new Error('useNotesClient must be used inside NotesProvider');
  return client;
}
