import { Routes } from '@angular/router';
import { permissionGuard } from '../../../core/auth/guards';
import { PERMISSIONS } from '../../../core/permissions';

export const CANDIDATE_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./candidate-list').then((m) => m.CandidateList) },
  {
    path: 'new',
    canActivate: [permissionGuard(PERMISSIONS.candidateWrite)],
    loadComponent: () => import('./candidate-form').then((m) => m.CandidateForm),
  },
  { path: ':id', loadComponent: () => import('./candidate-page').then((m) => m.CandidatePage) },
];
