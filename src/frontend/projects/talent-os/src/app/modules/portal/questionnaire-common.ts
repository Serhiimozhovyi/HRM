import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { QuestionnaireTemplate, PortalService } from 'api';
import { QSection } from 'questionnaire';
import { Observable, shareReplay } from 'rxjs';
import { UiBadgeTone } from 'ui';

export type TemplateKind = 'staff' | 'security';

/**
 * Шаблон анкети (підписи полів) для перегляду й виправлень; кадровик і СБ беруть його з різних ендпоінтів (різні дозволи).
 * Версія — та, за якою заповнено анкету (v1 лишаються v1).
 */
@Injectable({ providedIn: 'root' })
export class QuestionnaireTemplates {
  private readonly api = inject(PortalService);
  private readonly cache = new Map<string, Observable<QuestionnaireTemplate>>();

  get(kind: TemplateKind, version?: number): Observable<QuestionnaireTemplate> {
    const key = `${kind}:${version ?? ''}`;
    let t = this.cache.get(key);
    if (!t) {
      const params = version ? { version } : {};
      t = (kind === 'security' ? this.api.getSecurityQuestionnaireTemplate(params) : this.api.getStaffQuestionnaireTemplate(params)).pipe(shareReplay(1));
      this.cache.set(key, t);
    }
    return t;
  }
}

export function sectionsOf(template: QuestionnaireTemplate | null): QSection[] {
  return ((template?.sections ?? []) as QSection[]);
}

export function statusTone(status: string): UiBadgeTone {
  switch (status) {
    case 'verified': case 'transferred_1c': return 'ok';
    case 'submitted': return 'warn';
    case 'opened': return 'accent';
    default: return 'neutral';
  }
}

/** `errors` ProblemDetails (шлях → повідомлення) з відповіді 400; порожньо, якщо це не помилка валідації. */
export function fieldErrors(err: unknown): Record<string, string[]> {
  if (!(err instanceof HttpErrorResponse)) return {};
  const raw = (err.error as { errors?: Record<string, unknown> } | null)?.errors;
  const out: Record<string, string[]> = {};
  for (const [k, v] of Object.entries(raw ?? {})) if (Array.isArray(v)) out[k] = v.filter((m): m is string => typeof m === 'string');
  return out;
}

/** Зберегти Blob як файл (тимчасове посилання), як на сторінці кандидата. */
export function saveBlob(body: unknown, name: string): void {
  const url = URL.createObjectURL(body as Blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  a.click();
  URL.revokeObjectURL(url);
}
