import { HttpClient, provideHttpClient, withInterceptors, withNoXsrfProtection } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { xsrfInterceptor } from './xsrf.interceptor';

describe('xsrfInterceptor', () => {
  let http: HttpClient;
  let ctrl: HttpTestingController;

  beforeEach(() => {
    document.cookie = 'XSRF-TOKEN=tok%3D123; path=/';
    TestBed.configureTestingModule({
      providers: [provideHttpClient(withNoXsrfProtection(), withInterceptors([xsrfInterceptor])), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpClient);
    ctrl = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/';
    ctrl.verify();
  });

  it('додає X-XSRF-TOKEN на небезпечних методах і withCredentials', () => {
    http.post('/api/v1/x', {}).subscribe();
    const req = ctrl.expectOne('/api/v1/x');
    expect(req.request.headers.get('X-XSRF-TOKEN')).toBe('tok=123');
    expect(req.request.withCredentials).toBe(true);
    req.flush({});
  });

  it('не додає заголовок на GET', () => {
    http.get('/api/v1/x').subscribe();
    const req = ctrl.expectOne('/api/v1/x');
    expect(req.request.headers.has('X-XSRF-TOKEN')).toBe(false);
    expect(req.request.withCredentials).toBe(true);
    req.flush({});
  });

  it.each(['https://evil.example/api/v1/x', '//evil.example/api/v1/x', '/other/x', 'api/v1/x'])(
    'не чіпає запит до %s',
    (url) => {
      http.post(url, {}).subscribe();
      const req = ctrl.expectOne(url);
      expect(req.request.headers.has('X-XSRF-TOKEN')).toBe(false);
      expect(req.request.withCredentials).toBe(false);
      req.flush({});
    },
  );

  it('працює для /bff', () => {
    http.post('/bff/x', {}).subscribe();
    const req = ctrl.expectOne('/bff/x');
    expect(req.request.headers.get('X-XSRF-TOKEN')).toBe('tok=123');
    req.flush({});
  });
});
