import { Injectable, computed, inject, signal } from '@angular/core';
import { AiTasksService, AiTypeAvailabilityDto } from 'api';
import { firstValueFrom } from 'rxjs';

export const AI_TYPES = {
  resumeParse: 'recruiting.resume-parse',
  shortlist: 'recruiting.shortlist',
  interviewQuestions: 'recruiting.interview-questions',
  interviewReview: 'recruiting.interview-review',
} as const;

export type AiAvailabilityStatus = 'available' | 'disabled' | 'not_approved';

/**
 * Які типи AI-задач доступні зараз (тогли + юридичний замок). Бекенд не віддає цього в `/bff/user` (відхилення від TDD, записано в «Зміни після рев'ю»),
 * тому окремий легкий запит `GET /ai/availability`. Кнопки AI показуються лише за `available`;
 * `not_approved` — підказка «потрібен висновок юриста». Невідомо (ще не завантажено, помилка) = недоступно.
 */
@Injectable({ providedIn: 'root' })
export class AiAvailability {
  private readonly api = inject(AiTasksService);
  private readonly items = signal<AiTypeAvailabilityDto[]>([]);
  private readonly _loaded = signal(false);
  private pending: Promise<void> | null = null;

  readonly loaded = this._loaded.asReadonly();
  readonly any = computed(() => this.items().some((i) => i.status === 'available'));

  /** Завантажує один раз; `refresh()` — примусово (після 404/409 від бекенду). */
  load(): Promise<void> {
    this.pending ??= this.fetch();
    return this.pending;
  }

  refresh(): Promise<void> {
    this.pending = this.fetch();
    return this.pending;
  }

  /** Стан типу для предмета: запис саме для предмета, інакше загальний запис типу. */
  status(type: string, subjectType?: string): AiAvailabilityStatus {
    const list = this.items();
    const exact = subjectType ? list.find((i) => i.type === type && i.subjectType === subjectType) : undefined;
    const found = exact ?? list.find((i) => i.type === type && !i.subjectType);
    return (found?.status as AiAvailabilityStatus | undefined) ?? 'disabled';
  }

  isAvailable(type: string, subjectType?: string): boolean {
    return this.status(type, subjectType) === 'available';
  }

  private async fetch(): Promise<void> {
    try {
      const res = await firstValueFrom(this.api.getAiAvailability());
      this.items.set(res.types);
    } catch {
      this.items.set([]);
    } finally {
      this._loaded.set(true);
    }
  }
}
