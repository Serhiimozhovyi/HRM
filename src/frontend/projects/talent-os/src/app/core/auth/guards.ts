import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthService } from './auth.service';

/** Пускає лише автентифікованих; інших відправляє на /bff/login з поверненням. */
export const authGuard: CanActivateFn = async (_route, state) => {
  const auth = inject(AuthService);
  if (await auth.ensureLoaded()) return true;
  auth.redirectToLogin(state.url);
  return false;
};

/**
 * Дозвіл для маршруту (зручність UI — рішення приймає бекенд).
 * Без дозволу — на /forbidden.
 */
export function permissionGuard(permission: string): CanActivateFn {
  return async (route, state) => {
    const auth = inject(AuthService);
    const router = inject(Router);
    if (!(await auth.ensureLoaded())) {
      auth.redirectToLogin(state.url);
      return false;
    }
    return auth.hasPermission(permission) ? true : router.parseUrl('/forbidden');
  };
}
