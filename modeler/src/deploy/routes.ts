// Free of Node and browser APIs: `vite.config.ts` imports it for the default base path.
import contractJson from '../../engine-contract.json';

/** Where the API is and what the form calls its one part; the .NET tests compare them with the endpoints. */
interface ApiPaths {
  deployments: string;
  me: string;
  filePart: string;
}

/** Where the page reaches the API: a same-origin path the dev server and the production proxy forward (D2). */
export const ENGINE_API_BASE_DEFAULT = '/engine-api';

/** The base the setting names; a blank or absent setting is the default, so an empty value cannot make the base the whole origin. */
export function engineApiBase(configured: string | undefined): string {
  const value = configured?.trim() ?? '';
  return value === '' ? ENGINE_API_BASE_DEFAULT : value;
}

/** A base path without the slashes that end it, so `/engine-api/` and `/engine-api` are the same base. */
export function withoutTrailingSlashes(base: string): string {
  return base.replace(/\/+$/, '');
}

const api: ApiPaths = contractJson.api;

/** Paths below the base, and the name of the form's file part: the contract's, which the .NET tests check against the API. */
export const routes = {
  DEPLOYMENTS: api.deployments,
  ME: api.me,
  FILE_FIELD: api.filePart,
} as const;
