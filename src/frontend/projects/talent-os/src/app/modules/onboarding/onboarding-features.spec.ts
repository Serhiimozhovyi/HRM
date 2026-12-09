import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { OnboardingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth } from '../../../testing/test-providers';
import { reference } from '../../../testing/onboarding-fixtures';
import { OnboardingFeatures } from './onboarding-features';

const notFound = () => throwError(() => new HttpErrorResponse({ status: 404 }));

function setup(permissions: string[], api: Partial<Record<keyof OnboardingService, unknown>>) {
  TestBed.configureTestingModule({ providers: [provideFakeAuth(permissions), { provide: OnboardingService, useValue: api }] });
  return TestBed.inject(OnboardingFeatures);
}

describe('OnboardingFeatures', () => {
  it('кадровик: прапорці береться з довідника', async () => {
    const f = setup(['onboarding.case.read'], { getOnboardingReference: () => of(reference({ probationEnabled: false, welcomeAutoSend: true })) });
    await f.load();
    expect(f.moduleOn()).toBe(true);
    expect(f.probationOn()).toBe(false);
    expect(f.welcomeAutoSend()).toBe(true);
  });

  it('вимкнений модуль (404) ховає все', async () => {
    const f = setup(['onboarding.case.read', 'onboarding.my-plan'], { getOnboardingReference: notFound });
    await f.load();
    expect(f.moduleOn()).toBe(false);
    expect(f.cabinetOn()).toBe(false);
    expect(f.probationOn()).toBe(false);
  });

  it('новачок: 404 на /my вимикає кабінет, наставник бачить підопічних', async () => {
    const off = setup(['onboarding.my-plan'], { getMyOnboardingPlan: notFound, listMyMentees: () => of([]) });
    await off.load();
    expect(off.cabinetOn()).toBe(false);
    expect(off.moduleOn()).toBe(true);

    TestBed.resetTestingModule();
    const on = setup(['onboarding.my-plan'], { getMyOnboardingPlan: () => of({ hasPlan: false }), listMyMentees: () => of([{ caseId: 'c' }]) });
    await on.load();
    expect(on.cabinetOn()).toBe(true);
    expect(on.hasMentees()).toBe(true);
  });

  it('виконавець: пробний запит черги, без дозволів — нічого не питає', async () => {
    const list = vi.fn(() => of({ items: [], nextCursor: null }));
    const f = setup(['onboarding.task.execute'], { listOnboardingTasks: list });
    await f.load();
    expect(list).toHaveBeenCalled();

    TestBed.resetTestingModule();
    const ref = vi.fn();
    const none = setup([], { getOnboardingReference: ref });
    await none.load();
    expect(ref).not.toHaveBeenCalled();
    expect(none.moduleOn()).toBe(true);
  });
});
