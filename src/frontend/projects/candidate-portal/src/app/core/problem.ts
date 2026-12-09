import { HttpErrorResponse } from '@angular/common/http';

/** ProblemDetails бекенду: `title` — готове українське повідомлення, `errors` — помилки полів за шляхом. */
export interface Problem {
  status: number;
  title: string | null;
  code: string | null;
  errors: Record<string, string[]>;
}

export function problemOf(err: unknown): Problem {
  if (!(err instanceof HttpErrorResponse)) return { status: 0, title: null, code: null, errors: {} };
  const body = (err.error ?? {}) as { title?: unknown; code?: unknown; errors?: unknown };
  const errors: Record<string, string[]> = {};
  if (body.errors && typeof body.errors === 'object') {
    for (const [path, messages] of Object.entries(body.errors as Record<string, unknown>)) {
      if (Array.isArray(messages)) errors[path] = messages.filter((m): m is string => typeof m === 'string');
    }
  }
  return {
    status: err.status,
    title: typeof body.title === 'string' ? body.title : null,
    code: typeof body.code === 'string' ? body.code : null,
    errors,
  };
}
