import { Injectable, inject } from '@angular/core';
import { Route, Router } from '@angular/router';
import { HrEventsFeatures } from '../hr-events/hr-events-features';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { ControlFeatures } from '../hr-control/control-features';
import { ManagerScope } from '../manager/manager-common';
import { OnboardingFeatures } from '../onboarding/onboarding-features';

/** Куди веде пункт черги: відкритий екран, ще не відкритий розділ або вимкнена функція. */
export type InboxTarget = { state: 'open'; url: string } | { state: 'closed' } | { state: 'off' };

/** Лише внутрішні посилання застосунку: зовнішні й протокольно-відносні не відкриваємо. */
export function safeInternal(link: string | null | undefined): string | null {
  return link && link.startsWith('/') && !link.startsWith('//') ? link : null;
}

function segments(url: string): string[] {
  return url.split(/[?#]/)[0].split('/').filter(Boolean);
}

/** Чи покриває шаблон маршруту (`recruiting/applications/:id`) початок адреси. Ледачі дочірні маршрути приймаємо за префіксом. */
function matches(route: Route, segs: readonly string[]): boolean {
  if (route.path === undefined || route.path === '**' || route.redirectTo !== undefined) return false;
  const pat = route.path.split('/').filter(Boolean);
  if (pat.length === 0) return false;
  if (pat.length > segs.length) return false;
  if (!pat.every((p, i) => p.startsWith(':') || p === segs[i])) return false;
  // Точний збіг або є дочірні маршрути (ледачі чи вкладені), які розберуть решту адреси.
  return pat.length === segs.length || !!route.loadChildren || !!route.children;
}

/**
 * Одна конфігурація маршрутів для рядків головної й «Вхідних» (F-201, F-305).
 * Пункт будь-якого з семи джерел (Recruiting, Onboarding, HrAdmin, Development, Veterans, Reports, Processes) веде
 * на свій екран, лише якщо такий маршрут зареєстровано в застосунку і функцію модуля не вимкнено.
 * Право на екран перевіряє охоронець маршруту, а дані — бекенд; тут лише UX.
 */
@Injectable({ providedIn: 'root' })
export class InboxRoutes {
  private readonly router = inject(Router);
  private readonly onboarding = inject(OnboardingFeatures);
  private readonly control = inject(ControlFeatures);
  private readonly hrRequests = inject(HrRequestsFeatures);
  private readonly hrEvents = inject(HrEventsFeatures);
  private readonly manager = inject(ManagerScope);

  /** Префікс адреси → «функцію модуля вимкнено» (відомий стан тогла). */
  private readonly toggles: readonly [string, () => boolean][] = [
    ['onboarding', () => !this.onboarding.moduleOn()],
    ['my', () => !this.onboarding.cabinetOn()],
    ['hr-control', () => !this.control.moduleOn()],
    ['hr-requests', () => !this.hrRequests.moduleOn()],
    ['hr-events', () => !this.hrEvents.moduleOn()],
    ['manager', () => this.manager.off()],
  ];

  resolve(link: string | null | undefined): InboxTarget {
    const url = safeInternal(link);
    if (!url) return { state: 'closed' };
    const segs = segments(url);
    if (!this.registered(segs)) return { state: 'closed' };
    const off = this.toggles.find(([p]) => segs[0] === p);
    if (off && off[1]()) return { state: 'off' };
    return { state: 'open', url };
  }

  private registered(segs: readonly string[]): boolean {
    if (segs.length === 0) return false;
    // Маршрути застосунку живуть під оболонкою (path '' з дітьми) або на верхньому рівні.
    const top = this.router.config;
    const shellChildren = top.filter((r) => r.path === '' && r.children).flatMap((r) => r.children ?? []);
    return [...shellChildren, ...top].some((r) => matches(r, segs));
  }
}
