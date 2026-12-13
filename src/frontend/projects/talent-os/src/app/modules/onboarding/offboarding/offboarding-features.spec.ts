import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { OffboardingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth } from '../../../../testing/test-providers';
import { OffboardingFeatures } from './offboarding-features';

describe('OffboardingFeatures — «Мій вихід» без справи', () => {
  beforeEach(() => sessionStorage.clear());
  afterEach(() => sessionStorage.clear());

  function setup(getMyExit: ReturnType<typeof vi.fn>) {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({ providers: [provideFakeAuth(['offboarding.my-exit']),
      { provide: OffboardingService, useValue: { getMyExit, getExitReference: vi.fn() } }] });
    return TestBed.inject(OffboardingFeatures);
  }

  it('404 — тихо «немає», і повторне завантаження сторінки не запитує знову', async () => {
    const getMyExit = vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 })));
    const first = setup(getMyExit);
    await first.load();
    expect(first.hasMyExit()).toBe(false);
    expect(first.moduleOn()).toBe(true);
    const second = setup(getMyExit);
    await second.load();
    expect(getMyExit).toHaveBeenCalledTimes(1);
    expect(second.hasMyExit()).toBe(false);
  });

  it('refresh() перевіряє знову (справу могли щойно відкрити)', async () => {
    const getMyExit = vi.fn()
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 404 })))
      .mockReturnValueOnce(of({}));
    const f = setup(getMyExit);
    await f.load();
    await f.refresh();
    expect(getMyExit).toHaveBeenCalledTimes(2);
    expect(f.hasMyExit()).toBe(true);
  });
});
