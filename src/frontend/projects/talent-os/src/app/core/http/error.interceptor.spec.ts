import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { UiToastService } from 'ui';
import { provideTestI18n } from '../../../testing/test-providers';
import { AuthService } from '../auth/auth.service';
import { errorInterceptor } from './error.interceptor';

describe('errorInterceptor', () => {
  const redirectToLogin = vi.fn();
  const toast = { error: vi.fn() };
  let http: HttpClient;
  let ctrl: HttpTestingController;

  beforeEach(() => {
    redirectToLogin.mockClear();
    toast.error.mockClear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([errorInterceptor])),
        provideHttpClientTesting(),
        provideTestI18n(),
        { provide: AuthService, useValue: { redirectToLogin } },
        { provide: UiToastService, useValue: toast },
        { provide: Router, useValue: { url: '/recruiting/requisitions?status=draft' } },
      ],
    });
    http = TestBed.inject(HttpClient);
    ctrl = TestBed.inject(HttpTestingController);
  });

  it('на 401 повертає користувача на поточну сторінку застосунку (router.url)', () => {
    http.get('/api/v1/x').subscribe({ error: () => undefined });
    ctrl.expectOne('/api/v1/x').flush({}, { status: 401, statusText: 'Unauthorized' });
    expect(redirectToLogin).toHaveBeenCalledWith('/recruiting/requisitions?status=draft');
    expect(toast.error).not.toHaveBeenCalled();
  });

  it('на інших помилках показує title з ProblemDetails', () => {
    http.get('/api/v1/x').subscribe({ error: () => undefined });
    ctrl.expectOne('/api/v1/x').flush({ title: 'Помилка' }, { status: 409, statusText: 'Conflict' });
    expect(toast.error).toHaveBeenCalledWith('Помилка', undefined);
    expect(redirectToLogin).not.toHaveBeenCalled();
  });
});
