import { useQuery, type UseQueryResult } from '@tanstack/react-query';
import { createContext, useContext, type ReactNode } from 'react';
import type { Tag, TagFailure, TagsClient } from './tagsClient';

const TagsContext = createContext<TagsClient | null>(null);

/** Gives pages the tags client. It must sit inside `NotesProvider`, whose query cache holds the tag list. */
export function TagsProvider({ client, children }: { client: TagsClient; children: ReactNode }) {
  return <TagsContext.Provider value={client}>{children}</TagsContext.Provider>;
}

export function useTagsClient(): TagsClient {
  const client = useContext(TagsContext);
  if (!client) throw new Error('useTagsClient must be used inside TagsProvider');
  return client;
}

export class TagsLoadFailure extends Error {
  constructor(readonly failure: TagFailure) {
    super(failure.kind);
  }
}

/** The signed-in owner's whole tag tree, in tree order. */
export const TAGS_KEY = ['tags'] as const;

export function useTagList(): UseQueryResult<Tag[]> {
  const client = useTagsClient();
  return useQuery({
    queryKey: TAGS_KEY,
    queryFn: async () => {
      const result = await client.listAll();
      if (!result.ok) throw new TagsLoadFailure(result.failure);
      return result.value;
    },
  });
}

export function tagFailureOf(error: unknown): TagFailure {
  return error instanceof TagsLoadFailure ? error.failure : { kind: 'network' };
}
