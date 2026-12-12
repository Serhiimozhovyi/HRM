import { inject } from '@angular/core';
import { Router, Routes } from '@angular/router';

/** Пряма адреса алерту (сповіщення, «Вхідні») → черга з відкритою панеллю (`?peek=cnb:<id>`). */
const peek = ({ params }: { params: Record<string, string> }) =>
  inject(Router).createUrlTree(['/reports/hr-metrics/alerts'], { queryParams: { peek: `cnb:${params['id']}` } });

export const HR_ALERTS_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./hr-alerts-page').then((m) => m.HrAlertsPage) },
  { path: ':id', redirectTo: peek },
];
