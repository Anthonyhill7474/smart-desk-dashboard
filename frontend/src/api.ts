export class ApiError extends Error {
  constructor(
    public readonly kind: 'network' | 'http' | 'invalid-response',
    message: string,
  ) {
    super(message);
    this.name = 'ApiError';
  }
}

export async function getHealth(signal?: AbortSignal): Promise<{ status: 'healthy' }> {
  let response: Response;
  try {
    response = await fetch('/api/health', { signal });
  } catch {
    throw new ApiError('network', 'Could not reach the backend.');
  }

  if (!response.ok) {
    throw new ApiError('http', `Health request failed (HTTP ${response.status}).`);
  }

  let body: unknown;
  try {
    body = await response.json();
  } catch {
    throw new ApiError('invalid-response', 'The backend returned an invalid health response.');
  }

  if (typeof body !== 'object' || body === null || !('status' in body) || body.status !== 'healthy') {
    throw new ApiError('invalid-response', 'The backend returned an invalid health response.');
  }

  return { status: body.status };
}
