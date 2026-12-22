import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal } from '@angular/core';
import { HttpContext } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { FormerEmployeeDto, RecruitingService } from 'api';
import { UiIcon } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';
import { PERMISSIONS } from '../../../core/permissions';

/**
 * «Раніше працював у компанії, зверніться до HRBP» (Q-72). Рекрутер бачить лише факт; посилання на справу звільнення сервер віддає тільки
 * тому, хто може її відкрити. Тогл вимкнено, збігу чи доступу немає — нічого не показуємо.
 */
@Component({
  selector: 'app-former-employee-note',
  imports: [RouterLink, TranslocoPipe, UiIcon],
  template: `
    @if (info()?.isFormer) {
      <p class="note" role="note" data-test="former-employee">
        <ui-icon name="info" [size]="16" />
        <span>{{ (info()?.exitCaseId ? 'candidates.former.hrbp' : 'candidates.former.text') | transloco }}</span>
        @if (info()?.exitCaseId; as id) { <a [routerLink]="['/offboarding', id]" data-test="former-exit-case">{{ 'candidates.former.open' | transloco }}</a> }
      </p>
    }
  `,
  styles: `.note { display: flex; gap: 8px; align-items: center; margin: 0 0 16px; padding: 10px 12px; font-size: 13px; background: var(--ui-bg-2); border: 1px solid var(--ui-line); border-radius: var(--ui-r); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class FormerEmployeeNote {
  readonly candidateId = input.required<string>();
  private readonly api = inject(RecruitingService);
  private readonly auth = inject(AuthService);
  /** Керівник найму позначки не бачить: сервер відповів би 403. */
  private readonly allowed = computed(() => this.auth.hasPermission(PERMISSIONS.candidateWrite) || this.auth.hasPermission(PERMISSIONS.offboardingReasonRead));
  protected readonly info = signal<FormerEmployeeDto | null>(null);

  constructor() {
    effect((onCleanup) => {
      const id = this.candidateId();
      this.info.set(null);
      if (!this.allowed()) return;
      const sub = this.api.getFormerEmployee({ id }, new HttpContext().set(SILENT_ERRORS, true)).subscribe({ next: (i) => this.info.set(i), error: () => undefined });
      onCleanup(() => sub.unsubscribe());
    });
  }
}
