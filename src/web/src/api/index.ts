import type { components, operations, paths } from './schema';

/** Types generated from contracts/openapi.yaml. Regenerate with `npm run api:types`; CI fails on drift. */
export type { components, operations, paths };
export type Schemas = components['schemas'];
