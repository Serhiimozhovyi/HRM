import { HttpClient, HttpContext, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { firstValueFrom } from 'rxjs';
import { UiToastService } from 'ui';
import { provideTestI18n } from '../../../testing/test-providers';
import { AuthService } from '../auth/auth.service';
import { SILENT_ERRORS, errorInterceptor } from './error.interceptor';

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

  it('404 на запуску AI-задачі означає «вимкнено»: зрозуміле українське повідомлення', async () => {
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    http.post('/api/v1/recruiting/vacancies/v1/ai/shortlist', {}).subscribe({ error: () => undefined });
    ctrl.expectOne('/api/v1/recruiting/vacancies/v1/ai/shortlist').flush({ title: 'Not Found' }, { status: 404, statusText: 'Not Found' });
    expect(toast.error).toHaveBeenCalledWith(expect.stringContaining('AI-функція зараз недоступна'), undefined);
  });

  it('503 psych_unavailable / psych_isolation_broken: зрозуміле українське повідомлення замість title', async () => {
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    http.get('/api/v1/psych/dashboard').subscribe({ error: () => undefined });
    ctrl.expectOne('/api/v1/psych/dashboard').flush({ title: 'x', code: 'psych_isolation_broken' }, { status: 503, statusText: 'Service Unavailable' });
    expect(toast.error).toHaveBeenCalledWith(expect.stringContaining('тимчасово недоступна'), expect.stringContaining('ізоляції'));
  });

  it('для службових запитів (SILENT_ERRORS) toast не показує', () => {
    http.get('/api/v1/onboarding/reference', { context: new HttpContext().set(SILENT_ERRORS, true) }).subscribe({ error: () => undefined });
    ctrl.expectOne('/api/v1/onboarding/reference').flush({ title: 'Not Found' }, { status: 404, statusText: 'Not Found' });
    expect(toast.error).not.toHaveBeenCalled();
  });
});
