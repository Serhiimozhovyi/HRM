import { Injectable } from '@angular/core';
import { Subject } from 'rxjs';

/**
 * Наскрізний J-6: дія в кадровій події (особливо її закриття) змінює запит-джерело на сервері. Подія повідомляє тут ідентифікатор запиту,
 * а відкрита картка чи панель цього запиту перечитує себе. Самих даних не передаємо: стан запиту — лише з відповіді сервера.
 */
@Injectable({ providedIn: 'root' })
export class RequestSync {
  private readonly subject = new Subject<string>();
  readonly changed$ = this.subject.asObservable();

  notify(requestId: string): void { this.subject.next(requestId); }
}
