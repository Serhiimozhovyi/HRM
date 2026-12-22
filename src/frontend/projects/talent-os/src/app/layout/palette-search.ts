import { HttpContext } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { TranslocoService } from '@jsverse/transloco';
import { ManagerCabinetService, OffboardingService, OnboardingService, RecruitingService, VacancyDto } from 'api';
import type { UiIconName } from 'ui';
import { Observable, catchError, map, of, shareReplay } from 'rxjs';
import { AuthService } from '../core/auth/auth.service';
import { SILENT_ERRORS } from '../core/http/error.interceptor';
import { PERMISSIONS } from '../core/permissions';
import { ManagerScope } from '../modules/manager/manager-common';
import { layoutVariants, matches } from './keyboard-layout';

export interface PaletteItem {
  id: string;
  label: string;
  hint?: string;
  icon: UiIconName;
  url: string;
  keys?: string[];
  /** Додаткова дія перед переходом. */
  before?: () => void;
}

/** Група результатів; `null` в `items` — ще шукаємо, `failed` — запит не вдався. */
export interface PaletteGroup { key: string; items: PaletteItem[] | null; failed?: boolean }

const LIMIT = 5;

/**
 * Пошук записів для Ctrl+K: кандидати, вакансії, люди команди, справи прийому й звільнення. Лише те, що користувач і так бачить у своїх списках:
 * область видимості застосовує сервер. Психологічна служба, військовий облік і ветерани в спільний пошук не входять.
 */
@Injectable({ providedIn: 'root' })
export class PaletteSearch {
  private readonly auth = inject(AuthService);
  private readonly recruiting = inject(RecruitingService);
  private readonly cabinet = inject(ManagerCabinetService);
  private readonly onboarding = inject(OnboardingService);
  private readonly offboarding = inject(OffboardingService);
  private readonly scope = inject(ManagerScope);
  private readonly i18n = inject(TranslocoService);
  private vacancies: Observable<VacancyDto[]> | null = null;

  /** Нове відкриття пошуку: список вакансій перечитуємо. */
  reset(): void { this.vacancies = null; }

  sources(query: string): Observable<PaletteGroup>[] {
    const has = (p: string) => this.auth.hasPermission(p);
    const quiet = new HttpContext().set(SILENT_ERRORS, true);
    // На сервер іде найімовірніша розкладка: латинський набір без @ і цифр найчастіше — забута розкладка, тож шукаємо й кирилицею.
    const variants = layoutVariants(query);
    const cyr = /[а-яіїєґ]/i.test(query) || /[@\d]/.test(query) ? query.trim() : (variants[1] ?? query.trim());
    const guard = (key: string, src: Observable<PaletteItem[]>): Observable<PaletteGroup> =>
      src.pipe(map((items) => ({ key, items })), catchError(() => of({ key, items: [], failed: true })));
    const out: Observable<PaletteGroup>[] = [];

    if (has(PERMISSIONS.candidateRead)) {
      const find = (search: string) => this.recruiting.listCandidates({ search, limit: LIMIT }, quiet).pipe(map((p) => p.items.map((c): PaletteItem => ({
        id: `c-${c.id}`, label: c.fullName, hint: [c.city, c.phones[0] ?? c.email].filter(Boolean).join(' · '), icon: 'users', url: `/recruiting/candidates/${c.id}`,
      }))));
      out.push(guard('candidates', find(cyr)));
    }
    if (has(PERMISSIONS.vacancyRead)) {
      this.vacancies ??= this.recruiting.listVacancies({}, quiet).pipe(shareReplay(1));
      out.push(guard('vacancies', this.vacancies.pipe(map((l) => l.filter((v) => matches(`${v.title} ${v.departmentName}`, query)).slice(0, LIMIT).map((v): PaletteItem => ({
        id: `v-${v.id}`, label: v.title, hint: v.departmentName, icon: 'briefcase', url: `/recruiting/vacancies/${v.id}`,
      }))))));
    }
    if (has(PERMISSIONS.managerTeamRead) && has(PERMISSIONS.managerCabinetRead) && !this.scope.off()) {
      out.push(guard('people', this.cabinet.getManagerTeam({ q: cyr }, quiet).pipe(map((t) => t.people.slice(0, LIMIT).map((p): PaletteItem => ({
        id: `p-${p.personId}`, label: p.fullName, hint: `${p.positionName} · ${p.departmentName}`, icon: 'user-check', url: '/manager/team',
        before: () => this.scope.findPerson.set({ name: p.fullName }),
      }))))));
    }
    if (has(PERMISSIONS.onboardingCaseRead)) {
      out.push(guard('onboarding', this.onboarding.listOnboardingCases({ q: cyr, limit: LIMIT }, quiet).pipe(map((p) => p.items.map((c): PaletteItem => ({
        id: `o-${c.id}`, label: c.newcomerName, hint: `${c.positionName} · ${this.i18n.translate(`onboarding.status.${c.status}`)}`, icon: 'user-plus', url: `/onboarding/${c.id}`,
      }))))));
    }
    if (has(PERMISSIONS.offboardingCaseRead)) {
      out.push(guard('offboarding', this.offboarding.listExitCases({ q: cyr, limit: LIMIT }, quiet).pipe(map((p) => p.items.map((c): PaletteItem => ({
        id: `x-${c.id}`, label: c.leaverName, hint: `${c.positionName} · ${this.i18n.translate(`offboarding.status.${c.status}`)}`, icon: 'log-out', url: `/offboarding/${c.id}`,
      }))))));
    }
    return out;
  }

  label(key: string): string { return this.i18n.translate(`palette.groups.${key}`); }
}
