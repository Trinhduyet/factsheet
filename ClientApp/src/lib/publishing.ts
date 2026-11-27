export type Release = {
  releaseVersion: string;
  designVersion: string | null;
  datasetVersions: Record<string, string>;
  publishedAt: string | null;
  publishedBy: string | null;
};

export type Version = { version: string; createdAt: string | null };
export type ValidationResult = { valid: boolean; errors: string[] };

export function versionLabel(item: Version, activeVersion: string | null | undefined) {
  const active = item.version === activeVersion ? " (active)" : "";
  const created = item.createdAt ? ` · ${new Date(item.createdAt).toLocaleString()}` : "";
  return `${item.version}${active}${created}`;
}

export class PublishingError extends Error {
  constructor(message: string, readonly status: number) {
    super(message);
  }
}

export async function publishingRequest<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, {
    cache: "no-store",
    ...init,
    headers: { ...(init?.body instanceof FormData ? {} : { "Content-Type": "application/json" }), ...init?.headers },
  });
  if (!response.ok) {
    const body = await response.json().catch(() => null) as {
      errors?: string[] | Record<string, string[]>;
      detail?: string;
      message?: string;
    } | null;
    const errors = Array.isArray(body?.errors) ? body.errors : Object.values(body?.errors ?? {}).flat();
    throw new PublishingError(errors.join(" ") || body?.detail || body?.message || `Request failed (${response.status}).`, response.status);
  }
  if (response.status === 204) return undefined as T;
  return response.json() as Promise<T>;
}

export function jsonRequest(method: "POST" | "PUT", body: unknown): RequestInit {
  return { method, body: JSON.stringify(body) };
}

export function releaseUrl(companyCode: string) {
  return `/api/releases/${encodeURIComponent(companyCode)}`;
}
