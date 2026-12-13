import { inject } from '@angular/core';
import { Router, Routes } from '@angular/router';
import { permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

/** Пряма адреса пункту → черга з відкритою панеллю (`/development?peek=<черга>:<id>`). */
const peek = (role: string) => ({ params }: { params: Record<string, string> }) =>
  inject(Router).createUrlTree(['/development'], { queryParams: { peek: `${role}:${params['id']}` } });

export const DEVELOPMENT_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./development-work').then((m) => m.DevelopmentWork) },
  { path: 'training-types', canActivate: [permissionGuard(PERMISSIONS.learningCatalogManage)], loadComponent: () => import('./training-types').then((m) => m.TrainingTypes) },
  { path: 'requests/:id', redirectTo: peek('learningRequests') },
  { path: 'trigger-runs/:id', redirectTo: peek('learningRuns') },
  { path: 'idps/:id', redirectTo: peek('learningPlans') },
];
