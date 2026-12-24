/** The version of the site: the folder that stamp-site.ps1 put its files into. Empty in a site without one. */
export const version = new URL(import.meta.url).pathname.match(/\/(v-[0-9a-f]+)\/[^/]*$/)?.[1] ?? '';
