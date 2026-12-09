import { Routes } from '@angular/router';

export const VACANCY_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./vacancy-list').then((m) => m.VacancyList) },
  { path: ':id', loadComponent: () => import('./vacancy-page').then((m) => m.VacancyPage) },
];
