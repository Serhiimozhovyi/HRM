import { Routes } from '@angular/router';

/** «Працівники» (`/people`): довідник людей області й картка працівника. Дозвіл `manager.team.read` перевіряє `app.routes.ts`. */
export const PEOPLE_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./people-page').then((m) => m.PeoplePage) },
  { path: ':id', loadComponent: () => import('./person-page').then((m) => m.PersonPage) },
];
