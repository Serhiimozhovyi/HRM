import { Routes } from '@angular/router';

/**
 * Посилання з листа — `/q#<токен>` (токен у фрагменті не йде на сервер); після підтвердження коду кандидат потрапляє на
 * `/form` (сесія в cookie).
 */
export const routes: Routes = [
  { path: 'q', loadComponent: () => import('./pages/link-page').then((m) => m.LinkPage) },
  { path: 'form', loadComponent: () => import('./pages/form-page').then((m) => m.FormPage) },
  { path: 'bye', loadComponent: () => import('./pages/info-page').then((m) => m.ByePage) },
  { path: '**', loadComponent: () => import('./pages/info-page').then((m) => m.NoLinkPage) },
];
