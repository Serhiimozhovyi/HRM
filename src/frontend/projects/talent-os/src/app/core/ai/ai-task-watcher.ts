import { Injectable, inject } from '@angular/core';
import { Observable, filter, map, merge, timer } from 'rxjs';
import { AiTaskEvent, RealtimeService } from '../realtime/realtime.service';

export const AI_FALLBACK_POLL_MS = 10_000;

/**
 * «Щось змінилося — перечитай»: події SignalR для потрібної задачі/предмета, перепідключення, а коли хаб
 * недоступний — запасне опитування, поки задача активна. Сам стан завжди читається через REST.
 */
@Injectable({ providedIn: 'root' })
export class AiTaskWatcher {
  private readonly realtime = inject(RealtimeService);

  watch(match: (e: AiTaskEvent) => boolean, isActive: () => boolean): Observable<void> {
    return merge(
      this.realtime.aiTaskUpdated$.pipe(filter(match)),
      this.realtime.reconnected$,
      timer(AI_FALLBACK_POLL_MS, AI_FALLBACK_POLL_MS).pipe(filter(() => !this.realtime.connected() && isActive())),
    ).pipe(map(() => undefined));
  }
}

/** Задача ще виконується (queued/claimed). */
export const isActiveStatus = (status: string | null | undefined): boolean => status === 'queued' || status === 'claimed';
