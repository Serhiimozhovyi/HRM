import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AuthService } from './auth.service';

describe('AuthService', () => {
  let http: HttpTestingController;
  let auth: AuthService;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthService);
  });

  afterEach(() => http.verify());

  it('читає /bff/user і виставляє користувача та дозволи', async () => {
    const p = auth.ensureLoaded();
    http.expectOne('/bff/user').flush({ name: 'Іван', permissions: ['a.b'], scopes: [{ role: 'r', rootDepartmentId: null, scope: 'Own' }] });
    await p;
    expect(auth.isAuthenticated()).toBe(true);
    expect(auth.user()?.name).toBe('Іван');
    expect(auth.hasPermission('a.b')).toBe(true);
    expect(auth.hasPermission('x.y')).toBe(false);
  });

  it('401 означає неавтентифікованого', async () => {
    const p = auth.ensureLoaded();
    http.expectOne('/bff/user').flush(null, { status: 401, statusText: 'Unauthorized' });
    expect(await p).toBeNull();
    expect(auth.isAuthenticated()).toBe(false);
  });

  it('кешує результат між викликами', async () => {
    const p1 = auth.ensureLoaded();
    const p2 = auth.ensureLoaded();
    http.expectOne('/bff/user').flush({ name: 'A', permissions: [], scopes: [] });
    await Promise.all([p1, p2]);
  });
});
