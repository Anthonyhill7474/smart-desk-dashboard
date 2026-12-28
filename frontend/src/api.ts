export class ApiError extends Error {
  constructor(
    public readonly kind: 'network' | 'http' | 'invalid-response',
    message: string,
  ) {
    super(message);
    this.name = 'ApiError';
  }
}

async function getJson(path: string, resource: string, options: RequestInit): Promise<unknown> {
  let response: Response;
  try {
    response = await fetch(path, options);
  } catch {
    throw new ApiError('network', 'Could not reach the backend.');
  }

  if (!response.ok) {
    throw new ApiError('http', `${resource} request failed (HTTP ${response.status}).`);
  }

  try {
    return await response.json();
  } catch {
    throw new ApiError('invalid-response', `The backend returned an invalid ${resource.toLowerCase()} response.`);
  }
}

export async function getHealth(signal?: AbortSignal): Promise<{ status: 'healthy' }> {
  const body = await getJson('/api/health', 'Health', { signal });
  if (typeof body !== 'object' || body === null || !('status' in body) || body.status !== 'healthy') {
    throw new ApiError('invalid-response', 'The backend returned an invalid health response.');
  }

  return { status: body.status };
}

export type DashboardPage = { id: string; label: string };
export type NavigationSnapshot = { activePageId: string; pages: DashboardPage[] };

function isDashboardPage(page: unknown): page is DashboardPage {
  return typeof page === 'object' && page !== null
    && 'id' in page && typeof page.id === 'string'
    && 'label' in page && typeof page.label === 'string';
}

async function requestNavigation(options: RequestInit): Promise<NavigationSnapshot> {
  const body = await getJson('/api/navigation', 'Navigation', options);
  if (typeof body !== 'object' || body === null
    || !('activePageId' in body) || typeof body.activePageId !== 'string'
    || !('pages' in body) || !Array.isArray(body.pages) || !body.pages.every(isDashboardPage)
    || !body.pages.some(page => page.id === body.activePageId)) {
    throw new ApiError('invalid-response', 'The backend returned an invalid navigation response.');
  }

  return { activePageId: body.activePageId, pages: body.pages };
}

export function getNavigation(signal?: AbortSignal): Promise<NavigationSnapshot> {
  return requestNavigation({ signal });
}

export function selectPage(pageId: string, signal?: AbortSignal): Promise<NavigationSnapshot> {
  return requestNavigation({
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ pageId }),
    signal,
  });
}
