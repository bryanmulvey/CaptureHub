import type { Schemas } from '../api';
import { createTransport, failureOf, fail, ok, type ApiFailure, type ApiResult } from '../api/client';
import type { CsrfStore } from '../api/csrf';

export type CaptureResult = Schemas['CaptureResult'];
export type CaptureFailure = ApiFailure;
export type CaptureOutcome<T> = ApiResult<T>;

/** What the capture form sends. Absent fields are left out of the request, not sent empty. */
export interface CaptureInput {
  text: string;
  title?: string;
  url?: string;
  tagIds?: string[];
}

export interface CaptureClient {
  /**
   * Sends one capture. `clientMutationId` is the durable identity of the attempt: sending the same ID with the same content again
   * returns the original result instead of saving a second note (spec 06), so a retry after a lost response is safe.
   */
  capture: (input: CaptureInput, clientMutationId: string) => Promise<CaptureOutcome<CaptureResult>>;
}

export function createCaptureClient(fetchImpl?: typeof fetch, csrf?: CsrfStore): CaptureClient {
  const { write, guard } = createTransport(fetchImpl, csrf);

  return {
    capture: (input, clientMutationId) =>
      guard(async () => {
        const response = await write('POST', '/capture', { body: { clientMutationId, ...input } });
        // 201 for the first response and for a replay of it.
        return response.status === 201 ? ok((await response.json()) as CaptureResult) : fail(await failureOf(response));
      }),
  };
}
