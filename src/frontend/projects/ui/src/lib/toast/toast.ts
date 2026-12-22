import { ChangeDetectionStrategy, Component, Injectable, inject, signal } from '@angular/core';
import { UiIcon } from '../icon/icon';

export type UiToastTone = 'info' | 'ok' | 'error';

export interface UiToast {
  id: number;
  tone: UiToastTone;
  title: string;
  message?: string;
}

/** Скільки сповіщень видно одночасно: довша стопка закриває вміст сторінки. */
const MAX_TOASTS = 4;

@Injectable({ providedIn: 'root' })
export class UiToastService {
  private nextId = 0;
  private readonly _toasts = signal<UiToast[]>([]);
  readonly toasts = this._toasts.asReadonly();

  show(toast: Omit<UiToast, 'id'>, durationMs = 6000): number {
    const id = this.nextId++;
    // Таке саме сповіщення не множимо: нове замінює попереднє.
    this._toasts.update((list) => [
      ...list.filter((t) => t.tone !== toast.tone || t.title !== toast.title || t.message !== toast.message), { ...toast, id },
    ].slice(-MAX_TOASTS));
    if (durationMs > 0) setTimeout(() => this.dismiss(id), durationMs);
    return id;
  }

  info(title: string, message?: string) { return this.show({ tone: 'info', title, message }); }
  success(title: string, message?: string) { return this.show({ tone: 'ok', title, message }); }
  error(title: string, message?: string) { return this.show({ tone: 'error', title, message }, 8000); }

  dismiss(id: number): void {
    this._toasts.update((list) => list.filter((t) => t.id !== id));
  }
}

/** Розмістити один раз в оболонці. */
@Component({
  selector: 'ui-toast-host',
  imports: [UiIcon],
  template: `
    <div class="host" role="region" aria-label="Сповіщення" aria-live="polite">
      @for (t of service.toasts(); track t.id) {
        <div class="toast" [class]="'toast ' + t.tone" [attr.role]="t.tone === 'error' ? 'alert' : 'status'">
          <ui-icon [name]="t.tone === 'error' ? 'alert' : t.tone === 'ok' ? 'circle-check' : 'info'" />
          <div class="body">
            <strong>{{ t.title }}</strong>
            @if (t.message) { <span>{{ t.message }}</span> }
          </div>
          <button type="button" class="close" aria-label="Закрити" (click)="service.dismiss(t.id)">
            <ui-icon name="x" [size]="14" />
          </button>
        </div>
      }
    </div>
  `,
  styleUrl: './toast.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UiToastHost {
  protected readonly service = inject(UiToastService);
}
