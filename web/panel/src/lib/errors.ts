// Errori HTTP tipizzati da ProblemDetails / payload errore del server (SC-14).

export interface ApiErrorOptions {
  status: number;
  message: string;
  code?: string;
  detail?: string;
  retryAfterSeconds?: number;
}

export class ApiError extends Error {
  readonly status: number;
  readonly code?: string;
  readonly detail?: string;
  readonly retryAfterSeconds?: number;

  constructor(options: ApiErrorOptions) {
    super(options.message);
    this.name = 'ApiError';
    this.status = options.status;
    this.code = options.code;
    this.detail = options.detail;
    this.retryAfterSeconds = options.retryAfterSeconds;
  }
}

interface ErrorBodyShape {
  error?: unknown;
  title?: unknown;
  detail?: unknown;
  code?: unknown;
  retryAfterSeconds?: unknown;
}

function asRecord(value: unknown): ErrorBodyShape | null {
  if (typeof value !== 'object' || value === null) {
    return null;
  }
  return value;
}

function readString(value: unknown): string | undefined {
  return typeof value === 'string' && value.trim().length > 0 ? value.trim() : undefined;
}

function readPositiveInt(value: unknown): number | undefined {
  if (typeof value === 'number' && Number.isFinite(value) && value > 0) {
    return Math.ceil(value);
  }
  if (typeof value === 'string') {
    const parsed = Number.parseInt(value.trim(), 10);
    if (Number.isFinite(parsed) && parsed > 0) {
      return parsed;
    }
  }
  return undefined;
}

export function parseApiError(response: Response, body?: unknown): ApiError {
  const record = asRecord(body);
  const detail = readString(record?.detail) ?? readString(record?.error);
  const title = readString(record?.title);
  const code = readString(record?.code);
  const retryAfterSeconds =
    readPositiveInt(record?.retryAfterSeconds) ??
    readPositiveInt(response.headers.get('Retry-After'));

  const message = detail ?? title ?? `HTTP ${String(response.status)}`;
  return new ApiError({
    status: response.status,
    message,
    code,
    detail,
    retryAfterSeconds,
  });
}

export function isCsrfError(status: number, body?: unknown): boolean {
  if (status !== 400 && status !== 403) {
    return false;
  }
  const record = asRecord(body);
  const text = `${readString(record?.error) ?? ''} ${readString(record?.detail) ?? ''} ${
    readString(record?.title) ?? ''
  } ${readString(record?.code) ?? ''}`.toLowerCase();
  return text.includes('csrf') || text.includes('antiforgery');
}
