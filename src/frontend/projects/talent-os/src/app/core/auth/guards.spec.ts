import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, RouterStateSnapshot, UrlTree, provideRouter } from '@angular/router';
import { provideFakeAuth } from '../../../testing/test-providers';
import { AuthService } from './auth.service';
import { authGuard, permissionGuard } from './guards';

const route = {} as ActivatedRouteSnapshot;
const state = { url: '/recruiting/requisitions' } as RouterStateSnapshot;

describe('guards', () => {
  it('permissionGuard пускає з дозволом', async () => {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideFakeAuth(['a.read'])] });
    const result = await TestBed.runInInjectionContext(() => permissionGuard('a.read')(route, state));
    expect(result).toBe(true);
  });

  it('permissionGuard без дозволу веде на /forbidden', async () => {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideFakeAuth([])] });
    const result = await TestBed.runInInjectionContext(() => permissionGuard('a.read')(route, state));
    expect(result).toBeInstanceOf(UrlTree);
    expect((result as UrlTree).toString()).toBe('/forbidden');
  });

  it('неавтентифікований перенаправляється на вхід з returnUrl', async () => {
    const redirect = vi.fn();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: AuthService, useValue: { ensureLoaded: () => Promise.resolve(null), redirectToLogin: redirect } },
      ],
    });
    expect(await TestBed.runInInjectionContext(() => authGuard(route, state))).toBe(false);
    expect(redirect).toHaveBeenCalledWith('/recruiting/requisitions');
  });
});
