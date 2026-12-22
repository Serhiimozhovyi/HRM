import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { TranslocoService } from '@jsverse/transloco';
import { EngagementService, MyEnpsSurveyDto } from 'api';
import { firstValueFrom } from 'rxjs';
import { UiBadgeTone } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { MANAGER_STYLES, kyivToday, quiet } from '../manager/manager-common';

export { MANAGER_STYLES, kyivToday, quiet };

/** Світлофор: колір позначки; словами його називає `engagement.light.*`. */
export const LIGHT_TONE: Readonly<Record<string, UiBadgeTone>> = { green: 'ok', yellow: 'warn', red: 'bad', grey: 'neutral' };
export const lightTone = (light: string): UiBadgeTone => LIGHT_TONE[light] ?? 'neutral';

/** Текст помилки сервера (українською) або загальний. */
export function problemText(i18n: TranslocoService, e: unknown): string {
  if (e instanceof HttpErrorResponse && e.status === 0) return i18n.translate('errors.network');
  return (e instanceof HttpErrorResponse && (e.error as { title?: string } | null)?.title) || i18n.translate('errors.generic');
}

/** Тогл вимкнено; «підрозділ не знайдено» — теж 404, але це не вимкнена функція. */
export const isOff = (e: unknown): boolean => e instanceof HttpErrorResponse && e.status === 404 && (e.error as { code?: string } | null)?.code !== 'department_not_found';

/** Які частини ввімкнено (тогл вимкнено — сервер відповідає 404) і чи є в мене опитування. */
@Injectable({ providedIn: 'root' })
export class EngagementFeatures {
  private readonly api = inject(EngagementService);
  private readonly auth = inject(AuthService);
  private readonly mine = signal<{ on: boolean; survey: MyEnpsSurveyDto | null } | null>(null);
  readonly enpsOn = computed(() => this.mine()?.on === true);
  readonly survey = computed(() => this.mine()?.survey ?? null);
  readonly kpiOn = signal(false);
  readonly agendaOn = signal(false);
  private pending: Promise<unknown> | null = null;
  private manager: Promise<unknown> | null = null;

  load(): Promise<unknown> {
    this.pending ??= this.refresh();
    return this.pending;
  }

  async refresh(): Promise<void> {
    try { this.mine.set({ on: true, survey: (await firstValueFrom(this.api.getMyEnps({}, quiet()))).survey }); }
    catch (e) { if (isOff(e)) this.mine.set({ on: false, survey: null }); }
  }

  /** Вкладки кабінету: перевіряємо, лише коли кабінет відкрито. */
  loadManager(): Promise<unknown> {
    this.manager ??= Promise.all([
      this.probe(PERMISSIONS.engagementKpiManage, () => firstValueFrom(this.api.listKpiDepartments({}, quiet())), this.kpiOn.set.bind(this.kpiOn)),
      this.probe(PERMISSIONS.engagementAgendaOwn, () => firstValueFrom(this.api.listAgenda({ from: '2026-01-01T00:00:00Z', to: '2026-01-02T00:00:00Z' }, quiet())), this.agendaOn.set.bind(this.agendaOn)),
    ]);
    return this.manager;
  }

  private async probe(permission: string, call: () => Promise<unknown>, set: (on: boolean) => void): Promise<void> {
    if (!this.auth.hasPermission(permission)) return;
    try { await call(); set(true); }
    catch (e) { set(!isOff(e)); }
  }
}

/** Спільні стилі форм у бічних панелях. */
export const FORM_STYLES = `
  .form { display: flex; flex-direction: column; gap: 14px; }
  .two { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; align-items: start; }
  .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
  .error { color: var(--ui-bad); font-size: 13px; margin: 0; }
  .hint { color: var(--ui-mute); font-size: 13px; margin: 0; }
  .push { margin-left: auto; }
`;
