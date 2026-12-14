# Spike 4: IndexedDB durability and failure modes for the offline queue

Task: T01. Status: **PASS in desktop Chromium**. **Not covered:** Firefox (the Playwright Firefox build is not
installed in this environment, so it was not tried), Safari, and any real phone. Mobile behaviour under memory pressure
and storage eviction is unknown until the Android manual test.

Evidence: `tests/E2E/specs/storage-durability.spec.ts` (4 tests) and `src/web/src/storage/errors.test.ts`.

## Results

| Question | Observed |
|---|---|
| Does a 25 MiB blob (the per-file cap) round trip exactly through Dexie? | Yes, SHA-256 identical, also after a page reload |
| Does it survive closing the browser and starting it again? | Yes, with a persistent profile directory |
| Can the service worker write a draft that the page then reads? | Yes: the page read it with the raw IndexedDB API and the text blob was identical (spike 3 test), same `capturehub` database. Reading it with Dexie in the page was not separately tested |
| Is `navigator.storage.persist()` granted? | **No** in headless Chromium on localhost (`persisted` false, `persist()` false). Quota reported 10240 MiB |
| What happens when a write exceeds the quota? | The whole transaction aborts: nothing partial is stored, earlier committed entries are untouched |

## Findings that change the build

1. **Quota failures arrive wrapped.** Dexie reports a quota failure at commit as `AbortError` with `inner` set to the
   real `QuotaExceededError`. A check on `error.name` alone misses it, and the user would see a generic failure instead of
   "storage full". `src/web/src/storage/errors.ts` walks the chain (`inner`, `cause`, legacy code 22) and is unit tested.
2. **Never assume persistence.** Persistent storage was refused, so the queue UI must show the real state, request it
   where supported, and say plainly that the browser may evict (spec 07). The 100 entries and 100 MiB cap is
   application logic: it is checked by summing stored sizes inside the write transaction, because the browser quota is far
   larger and says nothing about the product limit.
3. **Test technique:** Chromium applies `Storage.overrideQuotaForOrigin` only to a database opened after the override,
   so quota tests set the override first and create the database afterwards.

## Not proved

Behaviour when IndexedDB is disabled (private browsing in some browsers), cross-tab write races for the drain loop
(T11 will use Web Locks), and actual device eviction.
